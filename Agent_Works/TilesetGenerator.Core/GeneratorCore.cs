using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json;

namespace TilesetGenerator;

// ============================================================================
// Ядро генератора: извлечение слоёв, шаблон материала, процедурный рендер,
// переопределения кадров, самопроверка. Оригинальные пиксели Terraria
// используются ТОЛЬКО для извлечения геометрии (масок) — цвета берутся
// исключительно из шаблона материала.
// ============================================================================
public static class GeneratorCore
{
    public const int Stride = 18;
    public const int FrameSize = 16;
    public const int AtlasW = 287;
    public const int AtlasH = 269;

    // ---------------- Слои кадра ----------------
    public class FrameLayers
    {
        public int Index, Row, Col, FrameX, FrameY;
        public string Role = "";
        public bool[,] Silhouette = new bool[FrameSize, FrameSize];
        public bool[,] Outline = new bool[FrameSize, FrameSize];
        public bool[,] Material = new bool[FrameSize, FrameSize];
        public bool[,] Details = new bool[FrameSize, FrameSize];
        public bool[,] LightEdge = new bool[FrameSize, FrameSize];
        public int SilhouettePx, OutlinePx, MaterialPx, DetailsPx, LightEdgePx;

        // ---- M1.1: точные маски из outline_src.png ----
        /// <summary>CONTENT (#FF0000): здесь генерируется вся графика материала.</summary>
        public bool[,] ContentMask = new bool[FrameSize, FrameSize];
        /// <summary>OUTLINE (#000000): защищённая область контура, геометрия из маски.</summary>
        public bool[,] OutlineMask = new bool[FrameSize, FrameSize];
        /// <summary>ALPHA (#F777F9): прозрачные пиксели (A = 0).</summary>
        public bool[,] AlphaMask = new bool[FrameSize, FrameSize];
        public int ContentPx, MaskOutlinePx, AlphaPx;
        public bool HasMasks => ContentPx + MaskOutlinePx + AlphaPx > 0;

        public override string ToString() =>
            $"#{Index:D3}  ({FrameX,3},{FrameY,3})  {Role}";
    }

    // ---------------- Извлечение слоёв (как в Layer_Analysis, валидировано) ----------------
    public static List<FrameLayers> LoadAtlas(string atlasPath)
    {
        using var bmp = new Bitmap(atlasPath);
        int W = bmp.Width, H = bmp.Height;
        var rect = new Rectangle(0, 0, W, H);
        var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        int stride = data.Stride;
        byte[] bytes = new byte[stride * H];
        System.Runtime.InteropServices.Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
        bmp.UnlockBits(data);

        bool[,] opaque = new bool[W, H];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
                opaque[x, y] = bytes[y * stride + x * 4 + 3] > 8;

        // роли кадров (опционально)
        var roles = new Dictionary<int, string>();
        try
        {
            var rolesPath = Path.Combine(AppContext.BaseDirectory, "data", "frame_classification.json");
            if (!File.Exists(rolesPath)) rolesPath = Path.Combine(Environment.CurrentDirectory, "data", "frame_classification.json");
            if (File.Exists(rolesPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(rolesPath));
                foreach (var e in doc.RootElement.EnumerateArray())
                    roles[e.GetProperty("index").GetInt32()] = e.GetProperty("role").GetString() ?? "";
            }
        }
        catch { /* роли не критичны */ }

        int cols = (W + Stride - 1) / Stride;
        int rows = (H + Stride - 1) / Stride;
        var frames = new List<FrameLayers>();
        int idx = 0;
        for (int ry = 0; ry < rows; ry++)
            for (int cx = 0; cx < cols; cx++)
            {
                int tx = cx * Stride, ty = ry * Stride;
                int fw = Math.Min(FrameSize, W - tx), fh = Math.Min(FrameSize, H - ty);
                bool any = false;
                for (int y = 0; y < fh && !any; y++)
                    for (int x = 0; x < fw && !any; x++)
                        if (opaque[tx + x, ty + y]) any = true;
                if (!any) continue;

                var f = new FrameLayers { Index = idx, Row = ry, Col = cx, FrameX = tx, FrameY = ty };
                roles.TryGetValue(idx, out var role); f.Role = role ?? "";

                for (int y = 0; y < fh; y++)
                    for (int x = 0; x < fw; x++)
                        f.Silhouette[x, y] = opaque[tx + x, ty + y];

                // interior: все 8 соседей непрозрачны
                for (int y = 0; y < fh; y++)
                    for (int x = 0; x < fw; x++)
                    {
                        if (!f.Silhouette[x, y]) continue;
                        var c = GetColor(bytes, stride, tx + x, ty + y);
                        int lum = (c.R + c.G + c.B) / 3;
                        bool interior = true;
                        for (int dy = -1; dy <= 1 && interior; dy++)
                            for (int dx = -1; dx <= 1 && interior; dx++)
                            {
                                int nx = x + dx, ny = y + dy;
                                if (nx < 0 || ny < 0 || nx >= fw || ny >= fh || !f.Silhouette[nx, ny]) interior = false;
                            }
                        if (!interior) { f.Material[x, y] = true; continue; }
                        if (lum < 70) f.Outline[x, y] = true;
                        else if (lum > 210) f.LightEdge[x, y] = true;
                        else if (LocalContrast(bytes, stride, tx, ty, x, y, fw, fh, f.Silhouette) >= 40) f.Details[x, y] = true;
                        else f.Material[x, y] = true;
                    }

                f.SilhouettePx = Count(f.Silhouette, fw, fh);
                f.OutlinePx = Count(f.Outline, fw, fh);
                f.MaterialPx = Count(f.Material, fw, fh);
                f.DetailsPx = Count(f.Details, fw, fh);
                f.LightEdgePx = Count(f.LightEdge, fw, fh);
                frames.Add(f);
                idx++;
            }
        return frames;
    }

    static Color GetColor(byte[] bytes, int stride, int x, int y)
    {
        int i = y * stride + x * 4;
        return Color.FromArgb(bytes[i + 3], bytes[i + 2], bytes[i + 1], bytes[i]);
    }

    static int LocalContrast(byte[] bytes, int stride, int tx, int ty, int x, int y, int fw, int fh, bool[,] sil)
    {
        var c = GetColor(bytes, stride, tx + x, ty + y);
        int lum = (c.R + c.G + c.B) / 3;
        int minL = lum, maxL = lum;
        for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dy == 0) continue;
                int nx = x + dx, ny = y + dy;
                if (nx < 0 || ny < 0 || nx >= fw || ny >= fh || !sil[nx, ny]) continue;
                var nc = GetColor(bytes, stride, tx + nx, ty + ny);
                int nl = (nc.R + nc.G + nc.B) / 3;
                if (nl < minL) minL = nl;
                if (nl > maxL) maxL = nl;
            }
        return maxL - minL;
    }

    static int Count(bool[,] m, int w, int h)
    {
        int c = 0;
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) if (m[x, y]) c++;
        return c;
    }

    // ========================================================================
    // M1.1: загрузка атласа по точной маске outline_src.png.
    // Точные метки: #FF0000 = CONTENT, #F777F9 = ALPHA, #000000 = OUTLINE.
    // Сглаженные пиксели относятся к ближайшей метке (евклидово расстояние RGB).
    // ========================================================================
    public const int MaskLabelContent = 0xFF0000;
    public const int MaskLabelAlpha = 0xF777F9;
    public const int MaskLabelOutline = 0x000000;

    public static void ClassifyMaskPixel(Color c, out int label)
    {
        int rgb = (c.R << 16) | (c.G << 8) | c.B;
        if (rgb == MaskLabelContent) { label = 0; return; }
        if (rgb == MaskLabelAlpha) { label = 2; return; }
        if (rgb == MaskLabelOutline) { label = 1; return; }
        // сглаженный/нестандартный: ближайшая метка
        double d0 = Sqr(c.R - 255) + Sqr(c.G - 0) + Sqr(c.B - 0);
        double d1 = Sqr(c.R - 0) + Sqr(c.G - 0) + Sqr(c.B - 0);
        double d2 = Sqr(c.R - 247) + Sqr(c.G - 119) + Sqr(c.B - 249);
        label = d0 <= d1 && d0 <= d2 ? 0 : (d1 <= d2 ? 1 : 2);
    }

    static double Sqr(double v) => v * v;

    public static List<FrameLayers> LoadMaskedAtlas(string atlasPath, string maskPath, string? rolesPath = null)
    {
        using var atlas = new Bitmap(atlasPath);
        using var mask = new Bitmap(maskPath);
        if (atlas.Width != mask.Width || atlas.Height != mask.Height)
            throw new InvalidOperationException(
                $"Атлас {atlas.Width}x{atlas.Height} и маска {mask.Width}x{mask.Height} должны совпадать по размеру");

        int W = atlas.Width, H = atlas.Height;

        // классификация маски
        var label = new int[W, H]; // 0 content, 1 outline, 2 alpha
        var exact = 0; var smoothed = 0;
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                var c = mask.GetPixel(x, y);
                int rgb = (c.R << 16) | (c.G << 8) | c.B;
                if (rgb == MaskLabelContent || rgb == MaskLabelAlpha || rgb == MaskLabelOutline) exact++;
                else smoothed++;
                ClassifyMaskPixel(c, out label[x, y]);
            }

        var roles = new Dictionary<int, string>();
        if (!string.IsNullOrEmpty(rolesPath) && File.Exists(rolesPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(rolesPath));
                foreach (var e in doc.RootElement.EnumerateArray())
                    roles[e.GetProperty("index").GetInt32()] = e.GetProperty("role").GetString() ?? "";
            }
            catch { }
        }

        int cols = W / Stride, rows = H / Stride;
        var frames = new List<FrameLayers>();
        int idx = 0;
        for (int ry = 0; ry < rows; ry++)
            for (int cx = 0; cx < cols; cx++)
            {
                int tx = cx * Stride, ty = ry * Stride;
                var f = new FrameLayers { Index = idx, Row = ry, Col = cx, FrameX = tx, FrameY = ty };
                roles.TryGetValue(idx, out var role); f.Role = role ?? "";

                for (int y = 0; y < FrameSize; y++)
                    for (int x = 0; x < FrameSize; x++)
                    {
                        int lbl = label[tx + x, ty + y];
                        f.ContentMask[x, y] = lbl == 0;
                        f.OutlineMask[x, y] = lbl == 1;
                        f.AlphaMask[x, y] = lbl == 2;
                    }

                f.ContentPx = CountOf(f.ContentMask);
                f.MaskOutlinePx = CountOf(f.OutlineMask);
                f.AlphaPx = CountOf(f.AlphaMask);

                // совместимость со старыми полями (визуализация слоёв)
                f.Silhouette = f.ContentMask.Clone() as bool[,] ?? new bool[FrameSize, FrameSize];
                for (int y = 0; y < FrameSize; y++)
                    for (int x = 0; x < FrameSize; x++)
                        if (f.OutlineMask[x, y]) f.Silhouette[x, y] = true;
                f.Outline = f.OutlineMask.Clone() as bool[,] ?? new bool[FrameSize, FrameSize];
                f.Material = f.ContentMask.Clone() as bool[,] ?? new bool[FrameSize, FrameSize];
                f.SilhouettePx = f.ContentPx + f.MaskOutlinePx;
                f.OutlinePx = f.MaskOutlinePx;
                f.MaterialPx = f.ContentPx;
                frames.Add(f);
                idx++;
            }
        System.Diagnostics.Debug.WriteLine($"mask classify: exact={exact} smoothed={smoothed}");
        return frames;
    }

    static int CountOf(bool[,] m)
    {
        int c = 0;
        foreach (var b in m) if (b) c++;
        return c;
    }

    // ---------------- Шаблон материала ----------------
    public class MaterialTemplate
    {
        public string Name = "Smooth Ground";
        public string Style = "Smooth";            // Smooth | Rocky | Fantasy
        public Color MaterialBase = Color.FromArgb(255, 107, 143, 90);
        public Color MaterialLight = Color.FromArgb(255, 140, 180, 120);
        public Color MaterialDark = Color.FromArgb(255, 70, 100, 58);
        public Color OutlineColor = Color.FromArgb(255, 28, 40, 24);
        public Color DetailA = Color.FromArgb(255, 55, 80, 45);
        public Color DetailB = Color.FromArgb(255, 160, 195, 140);
        public Color LightEdgeColor = Color.FromArgb(255, 220, 240, 210);
        public int TextureScale = 5;               // размер ячейки фактуры, px
        public int Intensity = 35;                 // 0..100 — амплитуда вариации
        public int OutlineThickness = 1;           // 1..3 — толщина обводки (дилатация маски)
        public int Seed = 1;
        public bool OutlineEnabled = true;
        public bool DetailsEnabled = true;
        public bool LightEdgeEnabled = false;

        // ---- M1.1 ----
        /// <summary>"Noise" (плавный градиент) или "Palette" (квантование по палитре).</summary>
        public string MaterialMode = "Noise";
        /// <summary>Палитра (по возрастанию яркости), используется в режиме Palette.</summary>
        public List<Color> Palette = new();
        /// <summary>Использовать точные маски Content/Outline/Alpha из outline_src.png.</summary>
        public bool UseMaskOutline = false;
        /// <summary>Альфа непрозрачных пикселей (0..255).</summary>
        public int OpaqueAlpha = 255;
        /// <summary>Разрешить использование оригинальных цветов (только для эталонных пресетов).</summary>
        public bool AllowOriginalColors = false;
        public MaterialTemplate Clone() => (MaterialTemplate)MemberwiseClone();
    }

    // ---------------- Индивидуальное переопределение кадра ----------------
    public class FrameOverride
    {
        public bool UseOutlineColor; public Color OutlineColor;
        public bool UseMaterialColor; public Color MaterialColor;
        public bool? OutlineEnabled; public bool? DetailsEnabled; public bool? LightEdgeEnabled;
        public int SeedShift;
        public bool IsEmpty => !UseOutlineColor && !UseMaterialColor && OutlineEnabled == null && DetailsEnabled == null && LightEdgeEnabled == null && SeedShift == 0;
    }

    // ---------------- Детерминированный хеш ----------------
    static int Hash(int x, int y, int seed)
    {
        unchecked
        {
            uint h = (uint)(x * 374761393 + y * 668265263 + seed * 1442695041);
            h = (h ^ (h >> 13)) * 1274126177u;
            return (int)(h ^ (h >> 16)) & 0x7FFFFFFF;
        }
    }

    // Value-noise: билинейная интерполяция хешей решётки scale
    static double ValueNoise(int x, int y, int scale, int seed)
    {
        int gx = x / scale, gy = y / scale;
        double fx = (double)(x % scale) / scale, fy = (double)(y % scale) / scale;
        double h00 = Hash(gx, gy, seed) / (double)int.MaxValue;
        double h10 = Hash(gx + 1, gy, seed) / (double)int.MaxValue;
        double h01 = Hash(gx, gy + 1, seed) / (double)int.MaxValue;
        double h11 = Hash(gx + 1, gy + 1, seed) / (double)int.MaxValue;
        double a = h00 + (h10 - h00) * fx;
        double b = h01 + (h11 - h01) * fx;
        return a + (b - a) * fy;
    }

    static Color Lerp(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromArgb(255,
            (int)Math.Round(a.R + (b.R - a.R) * t),
            (int)Math.Round(a.G + (b.G - a.G) * t),
            (int)Math.Round(a.B + (b.B - a.B) * t));
    }

    static Color Shift(Color c, int delta) => Color.FromArgb(255,
        Math.Clamp(c.R + delta, 0, 255), Math.Clamp(c.G + delta, 0, 255), Math.Clamp(c.B + delta, 0, 255));

    // ---------------- Рендер одного кадра ----------------
    // Маска обводки с учётом толщины: дилатация исходной Outline-маски внутри силуэта.
    static bool[,] OutlineWithThickness(FrameLayers f, int thickness)
    {
        var result = new bool[FrameSize, FrameSize];
        for (int y = 0; y < FrameSize; y++)
            for (int x = 0; x < FrameSize; x++)
            {
                if (!f.Silhouette[x, y]) continue;
                if (f.Outline[x, y]) { result[x, y] = true; continue; }
                if (thickness <= 1) continue;
                // ищем Outline в радиусе (thickness-1)
                bool near = false;
                for (int dy = -(thickness - 1); dy <= thickness - 1 && !near; dy++)
                    for (int dx = -(thickness - 1); dx <= thickness - 1 && !near; dx++)
                    {
                        if (Math.Abs(dx) + Math.Abs(dy) > thickness - 1) continue;
                        int nx = x + dx, ny = y + dy;
                        if (nx >= 0 && ny >= 0 && nx < FrameSize && ny < FrameSize && f.Outline[nx, ny]) near = true;
                    }
                result[x, y] = near;
            }
        return result;
    }

    public static Bitmap RenderFrame(FrameLayers f, MaterialTemplate t, FrameOverride? ov)
    {
        ov ??= new FrameOverride();
        bool outlineOn = ov.OutlineEnabled ?? t.OutlineEnabled;
        bool detailsOn = ov.DetailsEnabled ?? t.DetailsEnabled;
        bool lightOn = ov.LightEdgeEnabled ?? t.LightEdgeEnabled;
        Color outlineCol = ov.UseOutlineColor ? ov.OutlineColor : t.OutlineColor;
        Color matBase = ov.UseMaterialColor ? ov.MaterialColor : t.MaterialBase;
        Color matLight = ov.UseMaterialColor ? Shift(ov.MaterialColor, +35) : t.MaterialLight;
        Color matDark = ov.UseMaterialColor ? Shift(ov.MaterialColor, -35) : t.MaterialDark;
        int seed = t.Seed + ov.SeedShift;
        int cellId = (f.FrameX / Stride) * 1000 + (f.FrameY / Stride);
        byte opaqueA = (byte)Math.Clamp(t.OpaqueAlpha, 0, 255);

        // ===== M1.1: строгий путь по точным маскам =====
        if (f.HasMasks && t.UseMaskOutline)
        {
            var bmpMasked = new Bitmap(FrameSize, FrameSize, PixelFormat.Format32bppArgb);
            for (int y = 0; y < FrameSize; y++)
                for (int x = 0; x < FrameSize; x++)
                {
                    // ALPHA — прозрачность, без цвета-заглушки
                    if (f.AlphaMask[x, y]) { bmpMasked.SetPixel(x, y, Color.FromArgb(0, 0, 0, 0)); continue; }
                    // OUTLINE — защищённая область: только цвет Outline, никаких эффектов материала
                    if (outlineOn && f.OutlineMask[x, y])
                    {
                        bmpMasked.SetPixel(x, y, Color.FromArgb(opaqueA, outlineCol.R, outlineCol.G, outlineCol.B));
                        continue;
                    }
                    // CONTENT — вся графика материала
                    if (f.ContentMask[x, y])
                    {
                        var c = MaterialPixel(f, t, ov, matBase, matLight, matDark, seed, cellId, x, y);
                        bmpMasked.SetPixel(x, y, Color.FromArgb(opaqueA, c.R, c.G, c.B));
                        continue;
                    }
                    // всё остальное — прозрачно
                    bmpMasked.SetPixel(x, y, Color.FromArgb(0, 0, 0, 0));
                }
            return bmpMasked;
        }

        var outlineMask = outlineOn ? OutlineWithThickness(f, Math.Clamp(t.OutlineThickness, 1, 3)) : f.Outline;

        var bmp = new Bitmap(FrameSize, FrameSize, PixelFormat.Format32bppArgb);
        for (int y = 0; y < FrameSize; y++)
            for (int x = 0; x < FrameSize; x++)
            {
                if (!f.Silhouette[x, y]) { bmp.SetPixel(x, y, Color.Transparent); continue; }

                // 1) Outline — поверх всего (с учётом толщины)
                if (outlineOn && outlineMask[x, y])
                {
                    int v = Hash(cellId * 31 + x, y, seed) % 9 - 4;
                    bmp.SetPixel(x, y, Shift(outlineCol, v));
                    continue;
                }
                // 2) LightEdge
                if (lightOn && f.LightEdge[x, y])
                {
                    bmp.SetPixel(x, y, t.LightEdgeColor);
                    continue;
                }
                // 3) Details
                if (detailsOn && f.Details[x, y])
                {
                    int h = Hash(cellId * 17 + x * 3, y * 3, seed);
                    bmp.SetPixel(x, y, (h % 2 == 0) ? t.DetailA : t.DetailB);
                    continue;
                }
                // 4) Material — процедурная фактура по стилю
                bmp.SetPixel(x, y, MaterialPixel(f, t, ov, matBase, matLight, matDark, seed, cellId, x, y));
            }
        return bmp;
    }

    static Color MaterialPixel(FrameLayers f, MaterialTemplate t, FrameOverride ov,
        Color matBase, Color matLight, Color matDark, int seed, int cellId, int x, int y)
    {
        // Мировые координаты для непрерывности фактуры между кадрами
        int wx = f.FrameX + x, wy = f.FrameY + y;

        // ===== M1.1: режим палитры (квантование шума по списку цветов) =====
        if (t.MaterialMode == "Palette" && t.Palette.Count > 0)
        {
            int cs = Math.Max(1, t.TextureScale);
            double p1 = ValueNoise(wx, wy, cs, seed);
            double p2 = ValueNoise(wx, wy, Math.Max(2, cs * 2), seed + 17);
            double v = 0.6 * p1 + 0.4 * p2;
            double ampP = t.Intensity / 100.0;
            v = 0.5 + (v - 0.5) * (0.4 + ampP * 1.6);
            int pi = (int)Math.Round(Math.Clamp(v, 0, 0.9999) * t.Palette.Count);
            if (pi >= t.Palette.Count) pi = t.Palette.Count - 1;
            return t.Palette[pi];
        }

        double n = ValueNoise(wx, wy, Math.Max(2, t.TextureScale), seed);
        double amp = t.Intensity / 100.0;
        Color baseCol = matBase;

        switch (t.Style)
        {
            case "Rocky":
            {
                // Крупные пятна света/тени + камешки
                double n2 = ValueNoise(wx, wy, Math.Max(6, t.TextureScale * 2), seed + 77);
                baseCol = Lerp(matDark, matLight, 0.5 + (n - 0.5) * amp + (n2 - 0.5) * amp * 0.6);
                // камешки: детерминированные точки
                int h = Hash(wx, wy, seed + 913);
                if (h % 23 == 0) return Shift(t.DetailA, (h % 7) - 3);
                if (h % 41 == 0) return Shift(matLight, -18);
                return baseCol;
            }
            case "Fantasy":
            {
                // Плавные переливы + «кристаллы» на решётке
                double n2 = ValueNoise(wx, wy, Math.Max(8, t.TextureScale * 3), seed + 555);
                baseCol = Lerp(matDark, matLight, 0.5 + (n - 0.5) * amp * 0.7 + (n2 - 0.5) * amp * 0.5);
                // кристаллы: в центре некоторых ячеек TextureScale
                int cs = Math.Max(4, t.TextureScale);
                int cx = wx / cs, cy = wy / cs;
                int hCell = Hash(cx, cy, seed + 4242);
                int lx = wx % cs, ly = wy % cs;
                if (hCell % 3 == 0)
                {
                    int half = cs / 2;
                    int d = Math.Abs(lx - half) + Math.Abs(ly - half);
                    if (d == 0) return t.LightEdgeColor;
                    if (d == 1) return t.DetailB;
                    if (d == 2 && cs >= 6) return t.DetailA;
                }
                // мерцающие точки
                int h = Hash(wx, wy, seed + 31);
                if (h % 61 == 0) return Shift(t.DetailB, 25);
                return baseCol;
            }
            default: // Smooth
            {
                double n2 = ValueNoise(wx, wy, Math.Max(10, t.TextureScale * 2), seed + 123);
                Color c = Lerp(matDark, matLight, 0.5 + (n - 0.5) * amp + (n2 - 0.5) * amp * 0.4);
                int h = Hash(wx, wy, seed + 5);
                if (h % 37 == 0) return Shift(c, -14);   // редкие тёмные зёрна
                if (h % 53 == 0) return Shift(c, +14);   // редкие светлые зёрна
                return c;
            }
        }
    }

    // ---------------- Рендер всего атласа ----------------
    public static Bitmap RenderAtlas(System.Collections.Generic.IReadOnlyList<FrameLayers> frames, MaterialTemplate t, Dictionary<int, FrameOverride> overrides)
        => RenderAtlas(frames, t, overrides, AtlasW, AtlasH);

    public static Bitmap RenderAtlas(System.Collections.Generic.IReadOnlyList<FrameLayers> frames, MaterialTemplate t, Dictionary<int, FrameOverride> overrides, int width, int height)
    {
        var atlas = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(atlas);
        g.Clear(Color.Transparent);
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        foreach (var f in frames)
        {
            overrides.TryGetValue(f.Index, out var ov);
            using var frame = RenderFrame(f, t, ov);
            g.DrawImage(frame, new Rectangle(f.FrameX, f.FrameY, FrameSize, FrameSize),
                new Rectangle(0, 0, FrameSize, FrameSize), GraphicsUnit.Pixel);
        }
        return atlas;
    }

    // ---------------- Пресеты ----------------
    public static List<MaterialTemplate> DefaultPresets() => new()
    {
        new MaterialTemplate
        {
            Name = "1. Smooth Ground (гладкая стилизованная)",
            Style = "Smooth",
            MaterialBase = Color.FromArgb(255, 107, 143, 90),
            MaterialLight = Color.FromArgb(255, 143, 182, 122),
            MaterialDark = Color.FromArgb(255, 70, 100, 58),
            OutlineColor = Color.FromArgb(255, 28, 40, 24),
            DetailA = Color.FromArgb(255, 55, 80, 45),
            DetailB = Color.FromArgb(255, 162, 196, 141),
            LightEdgeColor = Color.FromArgb(255, 222, 240, 210),
            TextureScale = 5, Intensity = 35, Seed = 11, UseMaskOutline = true,
            OutlineEnabled = true, DetailsEnabled = true, LightEdgeEnabled = false,
        },
        new MaterialTemplate
        {
            Name = "2. Rocky Ground (реалистичная каменистая)",
            Style = "Rocky",
            MaterialBase = Color.FromArgb(255, 92, 108, 130),
            MaterialLight = Color.FromArgb(255, 138, 154, 178),
            MaterialDark = Color.FromArgb(255, 55, 66, 84),
            OutlineColor = Color.FromArgb(255, 22, 28, 38),
            DetailA = Color.FromArgb(255, 40, 50, 66),
            DetailB = Color.FromArgb(255, 155, 170, 192),
            LightEdgeColor = Color.FromArgb(255, 205, 218, 235),
            TextureScale = 4, Intensity = 55, Seed = 27, UseMaskOutline = true,
            OutlineEnabled = true, DetailsEnabled = true, LightEdgeEnabled = false,
        },
        new MaterialTemplate
        {
            Name = "3. Fantasy Ground (фантазийная с включениями)",
            Style = "Fantasy",
            MaterialBase = Color.FromArgb(255, 124, 84, 148),
            MaterialLight = Color.FromArgb(255, 168, 126, 190),
            MaterialDark = Color.FromArgb(255, 74, 48, 92),
            OutlineColor = Color.FromArgb(255, 34, 22, 44),
            DetailA = Color.FromArgb(255, 52, 150, 140),
            DetailB = Color.FromArgb(255, 110, 220, 200),
            LightEdgeColor = Color.FromArgb(255, 235, 255, 250),
            TextureScale = 6, Intensity = 45, Seed = 42, UseMaskOutline = true,
            OutlineEnabled = true, DetailsEnabled = true, LightEdgeEnabled = true,
        },
        // ===== M1.1: эталонные пресеты через общий конвейер (маски + палитра) =====
        new MaterialTemplate
        {
            Name = "4. Terraria Original Dirt (эталон Tiles_0)",
            Style = "Palette",
            MaterialMode = "Palette",
            UseMaskOutline = true,
            AllowOriginalColors = true,
            Palette = new List<Color>
            {
                Color.FromArgb(255, 0x1E, 0x13, 0x0C), // #1E130C
                Color.FromArgb(255, 0x49, 0x39, 0x3F), // #49393F
                Color.FromArgb(255, 0x72, 0x51, 0x38), // #725138
                Color.FromArgb(255, 0x97, 0x6B, 0x4B), // #976B4B
                Color.FromArgb(255, 0xA9, 0x7D, 0x5D), // #A97D5D
                Color.FromArgb(255, 0xAC, 0x7A, 0x66), // #AC7A66
                Color.FromArgb(255, 0xBF, 0x8F, 0x6F), // #BF8F6F
            },
            MaterialBase = Color.FromArgb(255, 0x97, 0x6B, 0x4B),
            MaterialLight = Color.FromArgb(255, 0xBF, 0x8F, 0x6F),
            MaterialDark = Color.FromArgb(255, 0x72, 0x51, 0x38),
            OutlineColor = Color.FromArgb(255, 0x1E, 0x13, 0x0C),
            DetailA = Color.FromArgb(255, 0x49, 0x39, 0x3F),
            DetailB = Color.FromArgb(255, 0xA9, 0x7D, 0x5D),
            LightEdgeColor = Color.FromArgb(255, 0xBF, 0x8F, 0x6F),
            TextureScale = 4, Intensity = 50, Seed = 19,
            OutlineEnabled = true, DetailsEnabled = false, LightEdgeEnabled = false,
            OpaqueAlpha = 255,
        },
        new MaterialTemplate
        {
            Name = "5. Terraria Original Stone (эталон Tiles_1)",
            Style = "Palette",
            MaterialMode = "Palette",
            UseMaskOutline = true,
            AllowOriginalColors = true,
            Palette = new List<Color>
            {
                Color.FromArgb(255, 0x1E, 0x13, 0x0C), // #1E130C
                Color.FromArgb(255, 0x17, 0x17, 0x17), // #171717
                Color.FromArgb(255, 0x40, 0x40, 0x40), // #404040
                Color.FromArgb(255, 0x72, 0x51, 0x38), // #725138
                Color.FromArgb(255, 0x63, 0x63, 0x63), // #636363
                Color.FromArgb(255, 0x97, 0x6B, 0x4B), // #976B4B
                Color.FromArgb(255, 0x80, 0x80, 0x80), // #808080
                Color.FromArgb(255, 0xA5, 0xA5, 0xA5), // #A5A5A5
                Color.FromArgb(255, 0xCB, 0xCB, 0xCB), // #CBCBCB
            },
            MaterialBase = Color.FromArgb(255, 0x80, 0x80, 0x80),
            MaterialLight = Color.FromArgb(255, 0xCB, 0xCB, 0xCB),
            MaterialDark = Color.FromArgb(255, 0x40, 0x40, 0x40),
            OutlineColor = Color.FromArgb(255, 0x17, 0x17, 0x17),
            DetailA = Color.FromArgb(255, 0x63, 0x63, 0x63),
            DetailB = Color.FromArgb(255, 0xA5, 0xA5, 0xA5),
            LightEdgeColor = Color.FromArgb(255, 0xCB, 0xCB, 0xCB),
            TextureScale = 1, Intensity = 50, Seed = 40,
            OutlineEnabled = true, DetailsEnabled = false, LightEdgeEnabled = false,
            OpaqueAlpha = 255,
        },
    };
}


