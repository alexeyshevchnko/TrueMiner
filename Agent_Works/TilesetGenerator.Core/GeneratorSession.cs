using System.Drawing;
using System.Drawing.Imaging;
using System.Security.Cryptography;

namespace TilesetGenerator;

// ============================================================================
// Состояние генератора (общее для WinForms и Web) + потокобезопасный кэш PNG.
// M1.1: поддержка точных масок Content/Outline/Alpha из outline_src.png.
// Bitmap-объекты живут только внутри вызова и освобождаются; кэшируются байты PNG.
// ============================================================================
public sealed class GeneratorSession : IDisposable
{
    private readonly object _sync = new();
    private readonly Dictionary<string, byte[]> _pngCache = new();
    private readonly HashSet<int> _originalColors = new();
    private List<GeneratorCore.FrameLayers> _frames = new();
    private Bitmap? _originalAtlas;
    private int _revision;

    public string AtlasPath { get; private set; } = "";
    public string MaskPath { get; private set; } = "";
    public bool UsesMasks { get; private set; }
    public int AtlasWidth { get; private set; } = GeneratorCore.AtlasW;
    public int AtlasHeight { get; private set; } = GeneratorCore.AtlasH;
    public GeneratorCore.MaterialTemplate Template { get; private set; } = GeneratorCore.DefaultPresets()[0];
    public Dictionary<int, GeneratorCore.FrameOverride> Overrides { get; } = new();
    public int Revision => _revision;
    public bool IsLoaded => _frames.Count > 0;
    public IReadOnlyList<GeneratorCore.FrameLayers> Frames => _frames;
    public int SelectedIndex { get; set; }

    // ---------------- Загрузка ----------------
    public void LoadAtlas(string path)
    {
        lock (_sync)
        {
            var frames = GeneratorCore.LoadAtlas(path);
            LoadInternal(path, frames, null, false, GeneratorCore.AtlasW, GeneratorCore.AtlasH);
        }
    }

    /// <summary>M1.1: атлас + точная маска outline_src.png.</summary>
    public void LoadMaskedAtlas(string atlasPath, string maskPath, string? rolesPath = null)
    {
        lock (_sync)
        {
            var frames = GeneratorCore.LoadMaskedAtlas(atlasPath, maskPath, rolesPath);
            using var maskBmp = new Bitmap(maskPath);
            LoadInternal(atlasPath, frames, maskPath, true, maskBmp.Width, maskBmp.Height);
        }
    }

    private void LoadInternal(string atlasPath, List<GeneratorCore.FrameLayers> frames,
        string? maskPath, bool usesMasks, int width, int height)
    {
        var bmp = new Bitmap(atlasPath);
        var colors = new HashSet<int>();
        for (int y = 0; y < bmp.Height; y++)
            for (int x = 0; x < bmp.Width; x++)
            {
                var c = bmp.GetPixel(x, y);
                if (c.A > 8) colors.Add(c.R << 16 | c.G << 8 | c.B);
            }
        _originalAtlas?.Dispose();
        _originalAtlas = bmp;
        _frames = frames;
        _originalColors.Clear();
        foreach (var c in colors) _originalColors.Add(c);
        AtlasPath = atlasPath;
        MaskPath = maskPath ?? "";
        UsesMasks = usesMasks;
        AtlasWidth = width;
        AtlasHeight = height;
        Overrides.Clear();
        SelectedIndex = 0;
        BumpRevisionLocked();
    }

    public GeneratorCore.FrameLayers? GetFrame(int index)
        => _frames.FirstOrDefault(f => f.Index == index);

    public void SetTemplate(GeneratorCore.MaterialTemplate template)
    {
        lock (_sync)
        {
            Template = template;
            BumpRevisionLocked();
        }
    }

    public void SetOverride(int index, GeneratorCore.FrameOverride? ov)
    {
        lock (_sync)
        {
            if (ov == null || ov.IsEmpty) Overrides.Remove(index);
            else Overrides[index] = ov;
            BumpRevisionLocked();
        }
    }

    public void ResetOverrides()
    {
        lock (_sync)
        {
            Overrides.Clear();
            BumpRevisionLocked();
        }
    }

    private void BumpRevisionLocked()
    {
        _revision++;
        _pngCache.Clear();
    }

    // ---------------- PNG ----------------
    static byte[] EncodePng(Bitmap bmp)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    public byte[] GetFramePng(int index)
    {
        lock (_sync)
        {
            string key = $"f:{_revision}:{index}";
            if (_pngCache.TryGetValue(key, out var cached)) return cached;
            var f = GetFrame(index) ?? throw new ArgumentOutOfRangeException(nameof(index));
            Overrides.TryGetValue(index, out var ov);
            using var bmp = GeneratorCore.RenderFrame(f, Template, ov);
            var png = EncodePng(bmp);
            _pngCache[key] = png;
            return png;
        }
    }

    public byte[] GetOriginalFramePng(int index)
    {
        lock (_sync)
        {
            string key = $"o:{_revision}:{index}";
            if (_pngCache.TryGetValue(key, out var cached)) return cached;
            var f = GetFrame(index) ?? throw new ArgumentOutOfRangeException(nameof(index));
            if (_originalAtlas == null) throw new InvalidOperationException("Атлас не загружен");
            using var bmp = new Bitmap(GeneratorCore.FrameSize, GeneratorCore.FrameSize, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
                g.DrawImage(_originalAtlas, new Rectangle(0, 0, GeneratorCore.FrameSize, GeneratorCore.FrameSize),
                    new Rectangle(f.FrameX, f.FrameY, GeneratorCore.FrameSize, GeneratorCore.FrameSize), GraphicsUnit.Pixel);
            var png = EncodePng(bmp);
            _pngCache[key] = png;
            return png;
        }
    }

    /// <summary>Раскраска масок: mode = content|outline|alpha|all (можно несколько через запятую).</summary>
    public byte[] GetMaskPng(int index, string mode)
    {
        lock (_sync)
        {
            string key = $"m:{_revision}:{index}:{mode}";
            if (_pngCache.TryGetValue(key, out var cached)) return cached;
            var f = GetFrame(index) ?? throw new ArgumentOutOfRangeException(nameof(index));
            using var bmp = new Bitmap(GeneratorCore.FrameSize, GeneratorCore.FrameSize, PixelFormat.Format32bppArgb);
            for (int y = 0; y < GeneratorCore.FrameSize; y++)
                for (int x = 0; x < GeneratorCore.FrameSize; x++)
                {
                    Color c = Color.Transparent;
                    if (f.ContentMask[x, y] && (mode.Contains("content") || mode.Contains("all")))
                        c = Color.FromArgb(255, 220, 60, 60);   // CONTENT — красный
                    else if (f.OutlineMask[x, y] && (mode.Contains("outline") || mode.Contains("all")))
                        c = Color.FromArgb(255, 20, 20, 20);    // OUTLINE — чёрный
                    else if (f.AlphaMask[x, y] && (mode.Contains("alpha") || mode.Contains("all")))
                        c = Color.FromArgb(255, 220, 60, 220);  // ALPHA — фиолетовый
                    bmp.SetPixel(x, y, c);
                }
            var png = EncodePng(bmp);
            _pngCache[key] = png;
            return png;
        }
    }

    // Совместимость со старым API редактора слоёв
    public byte[] GetLayerPng(int index, string mode)
    {
        lock (_sync)
        {
            string key = $"l:{_revision}:{index}:{mode}";
            if (_pngCache.TryGetValue(key, out var cached)) return cached;
            var f = GetFrame(index) ?? throw new ArgumentOutOfRangeException(nameof(index));
            using var bmp = new Bitmap(GeneratorCore.FrameSize, GeneratorCore.FrameSize, PixelFormat.Format32bppArgb);
            for (int y = 0; y < GeneratorCore.FrameSize; y++)
                for (int x = 0; x < GeneratorCore.FrameSize; x++)
                {
                    Color c = Color.Transparent;
                    if (f.ContentMask[x, y]) c = Color.FromArgb(255, 220, 60, 60);
                    if (mode.Contains("out") && f.OutlineMask[x, y]) c = Color.FromArgb(255, 20, 20, 20);
                    if (mode.Contains("alpha") && f.AlphaMask[x, y]) c = Color.FromArgb(255, 220, 60, 220);
                    if (mode.Contains("sil") && f.Silhouette[x, y] && !f.ContentMask[x, y] && !f.OutlineMask[x, y])
                        c = Color.FromArgb(120, 160, 255);
                    bmp.SetPixel(x, y, c);
                }
            var png = EncodePng(bmp);
            _pngCache[key] = png;
            return png;
        }
    }

    public byte[] GetAtlasPng()
    {
        lock (_sync)
        {
            string key = $"a:{_revision}";
            if (_pngCache.TryGetValue(key, out var cached)) return cached;
            using var bmp = GeneratorCore.RenderAtlas(_frames, Template, Overrides, AtlasWidth, AtlasHeight);
            var png = EncodePng(bmp);
            _pngCache[key] = png;
            return png;
        }
    }

    public byte[] GetAtlasPng(GeneratorCore.MaterialTemplate template)
    {
        lock (_sync)
        {
            using var bmp = GeneratorCore.RenderAtlas(_frames, template, Overrides, AtlasWidth, AtlasHeight);
            return EncodePng(bmp);
        }
    }

    public byte[] GetOriginalAtlasPng()
    {
        lock (_sync)
        {
            if (_originalAtlas == null) return Array.Empty<byte>();
            return EncodePng(_originalAtlas);
        }
    }

    // ---------------- Экспорт ----------------
    public string ExportAtlas(string dir, string fileName)
    {
        lock (_sync)
        {
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, fileName);
            using var bmp = GeneratorCore.RenderAtlas(_frames, Template, Overrides, AtlasWidth, AtlasHeight);
            bmp.Save(path, ImageFormat.Png);
            return path;
        }
    }

    public string ExportPreset(string dir, GeneratorCore.MaterialTemplate template)
    {
        lock (_sync)
        {
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"Atlas_{template.Seed}_{template.Style}.png");
            using var bmp = GeneratorCore.RenderAtlas(_frames, template, Overrides, AtlasWidth, AtlasHeight);
            bmp.Save(path, ImageFormat.Png);
            return path;
        }
    }

    // ---------------- Проверка ----------------
    public ValidationResult Validate()
    {
        lock (_sync) return ValidateLocked();
    }

    public ValidationResult Validate(GeneratorCore.MaterialTemplate template)
    {
        lock (_sync)
        {
            using var bmp = GeneratorCore.RenderAtlas(_frames, template, Overrides, AtlasWidth, AtlasHeight);
            return ValidateBitmapLocked(bmp, template);
        }
    }

    private ValidationResult ValidateLocked()
    {
        using var bmp = GeneratorCore.RenderAtlas(_frames, Template, Overrides, AtlasWidth, AtlasHeight);
        return ValidateBitmapLocked(bmp, Template);
    }

    private ValidationResult ValidateBitmapLocked(Bitmap atlas, GeneratorCore.MaterialTemplate tpl)
    {
        int geometry = 0, colorHits = 0, exportMismatch = 0, opaque = 0, transparent = 0;
        bool colorCheckAllowed = !tpl.AllowOriginalColors;
        foreach (var f in _frames)
            for (int y = 0; y < GeneratorCore.FrameSize; y++)
                for (int x = 0; x < GeneratorCore.FrameSize; x++)
                {
                    var c = atlas.GetPixel(f.FrameX + x, f.FrameY + y);
                    bool opaqueGen = c.A > 0;
                    bool expected = f.ContentMask[x, y] || f.OutlineMask[x, y];
                    if (opaqueGen != expected) geometry++;
                    if (opaqueGen)
                    {
                        opaque++;
                        if (colorCheckAllowed && _originalColors.Contains(c.R << 16 | c.G << 8 | c.B)) colorHits++;
                    }
                    else transparent++;
                }
        // экспорт/перезагрузка: RGBA и байтовая точность
        string tmp = Path.Combine(Path.GetTempPath(), "tg_val_" + Guid.NewGuid().ToString("N") + ".png");
        atlas.Save(tmp, ImageFormat.Png);
        using (var rel = new Bitmap(tmp))
        {
            if (rel.PixelFormat != PixelFormat.Format32bppArgb && rel.PixelFormat != PixelFormat.Format32bppPArgb)
                exportMismatch += 1000000; // нет RGBA
            for (int y = 0; y < atlas.Height; y++)
                for (int x = 0; x < atlas.Width; x++)
                    if (atlas.GetPixel(x, y) != rel.GetPixel(x, y)) exportMismatch++;
        }
        File.Delete(tmp);
        return new ValidationResult
        {
            PresetName = tpl.Name,
            Frames = _frames.Count,
            OpaquePx = opaque,
            TransparentPx = transparent,
            GeometryMismatch = geometry,
            OriginalColorHits = colorHits,
            OriginalColorsAllowed = !colorCheckAllowed,
            ExportReloadMismatch = exportMismatch,
        };
    }

    // ---------------- Сравнение с эталоном (Tiles_0/Tiles_1) ----------------
    public ComparisonResult CompareToOriginal(string originalPath, GeneratorCore.MaterialTemplate tpl)
    {
        lock (_sync)
        {
            using var original = new Bitmap(originalPath);
            using var generated = GeneratorCore.RenderAtlas(_frames, tpl, Overrides, original.Width, original.Height);
            int w = Math.Min(original.Width, generated.Width), h = Math.Min(original.Height, generated.Height);
            int matched = 0, total = w * h, diff = 0;
            var diffMap = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    var a = original.GetPixel(x, y);
                    var b = generated.GetPixel(x, y);
                    bool same = a.A == b.A && a.R == b.R && a.G == b.G && a.B == b.B;
                    if (same) { matched++; diffMap.SetPixel(x, y, Color.Transparent); }
                    else { diff++; diffMap.SetPixel(x, y, a.A > 0 ? Color.FromArgb(255, 255, 0, 0) : Color.FromArgb(255, 0, 128, 255)); }
                }
            string tmpGen = Path.Combine(Path.GetTempPath(), "tg_gen_" + Guid.NewGuid().ToString("N") + ".png");
            generated.Save(tmpGen, ImageFormat.Png);
            var result = new ComparisonResult
            {
                OriginalPath = originalPath,
                Width = w,
                Height = h,
                TotalPx = total,
                MatchedPx = matched,
                DiffPx = diff,
                MatchPct = Math.Round(100.0 * matched / total, 4),
                OriginalSha256 = Sha256(originalPath),
                GeneratedSha256 = Sha256(tmpGen),
            };
            DiffMap = diffMap;
            File.Delete(tmpGen);
            return result;
        }
    }

    public Bitmap? DiffMap { get; private set; }

    static string Sha256(string path)
    {
        using var sha = SHA256.Create();
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _originalAtlas?.Dispose();
            _originalAtlas = null;
            DiffMap?.Dispose();
            DiffMap = null;
        }
    }
}

public sealed class ValidationResult
{
    public string PresetName { get; set; } = "";
    public int Frames { get; set; }
    public int OpaquePx { get; set; }
    public int TransparentPx { get; set; }
    public int GeometryMismatch { get; set; }
    public int OriginalColorHits { get; set; }
    public bool OriginalColorsAllowed { get; set; }
    public int ExportReloadMismatch { get; set; }
    public bool Ok => GeometryMismatch == 0 && (OriginalColorHits == 0 || OriginalColorsAllowed) && ExportReloadMismatch == 0;
}

public sealed class ComparisonResult
{
    public string OriginalPath { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public int TotalPx { get; set; }
    public int MatchedPx { get; set; }
    public int DiffPx { get; set; }
    public double MatchPct { get; set; }
    public string OriginalSha256 { get; set; } = "";
    public string GeneratedSha256 { get; set; } = "";
}