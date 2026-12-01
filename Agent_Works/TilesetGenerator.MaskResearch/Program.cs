using System.Drawing;
using System.Drawing.Imaging;
using System.Text;
using System.Text.Json;

namespace TilesetGenerator.MaskResearch;

// ============================================================================
// Исследование outline_src.png и оригинальных атласов Tiles_0/Tiles_1.
// Задача: выяснить точные цветовые метки CONTENT / ALPHA / OUTLINE,
// проверить сглаженные цвета, соответствие сетке 18 px, толщину Outline.
// ============================================================================
class Program
{
    static void Main(string[] args)
    {
        string outlineSrc = @"D:\projects\TrueMiner\Assets\Resources\TerrariaTiles_Sprites\outline_transfer\outline_src.png";
        string tiles0 = @"D:\projects\TrueMiner\Assets\Resources\TerrariaTiles_Sprites\original\Tiles_0.png";
        string tiles1 = @"D:\projects\TrueMiner\Assets\Resources\TerrariaTiles_Sprites\original\Tiles_1.png";
        string outDir = args.Length > 0 ? args[0] : @"D:\projects\TrueMiner\Agent_Works\Tileset_Generator_Work\M1_1_Outline_Alpha_Presets";
        Directory.CreateDirectory(Path.Combine(outDir, "Visuals"));
        Directory.CreateDirectory(Path.Combine(outDir, "Data"));

        Console.WriteLine("=== outline_src.png ===");
        AnalyzeMask(outlineSrc, Path.Combine(outDir, "Visuals"), Path.Combine(outDir, "Data"));

        Console.WriteLine("\n=== Tiles_0.png ===");
        AnalyzeAtlas(tiles0, "Tiles_0", Path.Combine(outDir, "Data"));

        Console.WriteLine("\n=== Tiles_1.png ===");
        AnalyzeAtlas(tiles1, "Tiles_1", Path.Combine(outDir, "Data"));

        Console.WriteLine("\n=== Сопоставление маски с оригиналами ===");
        MaskVsOriginal.Run(outDir);
    }

    // -------------------- outline_src.png --------------------
    static void AnalyzeMask(string path, string visualsDir, string dataDir)
    {
        using var bmp = new Bitmap(path);
        int w = bmp.Width, h = bmp.Height;
        Console.WriteLine($"size={w}x{h} pixelFormat={bmp.PixelFormat}");

        var histogram = new Dictionary<uint, int>(); // ARGB packed
        var alphaHist = new Dictionary<int, int>();
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var c = bmp.GetPixel(x, y);
                uint key = ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
                histogram.TryGetValue(key, out var n); histogram[key] = n + 1;
                alphaHist.TryGetValue(c.A, out var an); alphaHist[c.A] = an + 1;
            }

        Console.WriteLine($"distinct RGBA: {histogram.Count}");
        Console.WriteLine("top-12 colors (A,R,G,B) count:");
        foreach (var kv in histogram.OrderByDescending(k => k.Value).Take(12))
        {
            uint k = kv.Key;
            byte a = (byte)(k >> 24), r = (byte)(k >> 16), g = (byte)(k >> 8), b = (byte)k;
            Console.WriteLine($"  A={a,3} R={r,3} G={g,3} B={b,3}  #{r:X2}{g:X2}{b:X2}  n={kv.Value}");
        }
        Console.WriteLine("alpha values: " + string.Join(", ", alphaHist.OrderBy(k => k.Key).Select(kv => $"{kv.Key}={kv.Value}")));

        // Точные метки: ищем насыщенные цвета
        var contentCandidates = histogram.Where(kv =>
        {
            uint k = kv.Key; byte a = (byte)(k >> 24), r = (byte)(k >> 16), g = (byte)(k >> 8), b = (byte)k;
            return a > 200 && r > 200 && g < 80 && b < 80;
        }).OrderByDescending(kv => kv.Value).ToList();
        var alphaCandidates = histogram.Where(kv =>
        {
            uint k = kv.Key; byte a = (byte)(k >> 24), r = (byte)(k >> 16), g = (byte)(k >> 8), b = (byte)k;
            return a > 200 && r > 200 && g < 140 && b > 200;
        }).OrderByDescending(kv => kv.Value).ToList();
        var outlineCandidates = histogram.Where(kv =>
        {
            uint k = kv.Key; byte a = (byte)(k >> 24), r = (byte)(k >> 16), g = (byte)(k >> 8), b = (byte)k;
            return a > 8 && r < 40 && g < 40 && b < 40;
        }).OrderByDescending(kv => kv.Value).ToList();

        Console.WriteLine("CONTENT candidates (red, opaque): " + string.Join(", ", contentCandidates.Take(5).Select(kv => $"#{((byte)(kv.Key >> 16)):X2}{((byte)(kv.Key >> 8)):X2}{((byte)kv.Key):X2}={kv.Value}")));
        Console.WriteLine("ALPHA candidates (magenta, opaque): " + string.Join(", ", alphaCandidates.Take(5).Select(kv => $"#{((byte)(kv.Key >> 16)):X2}{((byte)(kv.Key >> 8)):X2}{((byte)kv.Key):X2}={kv.Value}")));
        Console.WriteLine("OUTLINE candidates (black/near-black): " + string.Join(", ", outlineCandidates.Take(5).Select(kv => $"#{((byte)(kv.Key >> 16)):X2}{((byte)(kv.Key >> 8)):X2}{((byte)kv.Key):X2}={kv.Value}")));

        // Строим маски по точным найденным цветам (по уникальным значениям, не по порогам)
        var contentColors = new HashSet<uint>(contentCandidates.Select(kv => kv.Key));
        var alphaColors = new HashSet<uint>(alphaCandidates.Select(kv => kv.Key));
        var outlineColors = new HashSet<uint>(outlineCandidates.Select(kv => kv.Key));

        var content = new bool[w, h];
        var alpha = new bool[w, h];
        var outline = new bool[w, h];
        int unknown = 0;
        var unknownColors = new Dictionary<uint, int>();
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var c = bmp.GetPixel(x, y);
                uint key = ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
                if (contentColors.Contains(key)) content[x, y] = true;
                else if (alphaColors.Contains(key)) alpha[x, y] = true;
                else if (outlineColors.Contains(key)) outline[x, y] = true;
                else
                {
                    unknown++;
                    unknownColors.TryGetValue(key, out var n); unknownColors[key] = n + 1;
                }
            }

        int cCnt = Count(content), aCnt = Count(alpha), oCnt = Count(outline);
        Console.WriteLine($"CONTENT={cCnt}  ALPHA={aCnt}  OUTLINE={oCnt}  UNKNOWN={unknown}  total={w * h}");
        if (unknown > 0)
            Console.WriteLine("unknown colors: " + string.Join(", ", unknownColors.OrderByDescending(k => k.Value).Take(10).Select(kv => $"A={kv.Key >> 24:X2}#{((kv.Key >> 16) & 0xFF):X2}{((kv.Key >> 8) & 0xFF):X2}{kv.Key & 0xFF:X2}={kv.Value}")));

        // Сетка: размеры и шаг
        Console.WriteLine($"grid: width/18={w / 18.0:F2} height/18={h / 18.0:F2}");
        // проверка: пустые колонки/строки между ячейками (padding 2px)
        int padCols = 0, padRows = 0;
        for (int x = 0; x < w; x++)
        {
            bool any = false;
            for (int y = 0; y < h && !any; y++) if (content[x, y] || alpha[x, y] || outline[x, y]) any = true;
            if (!any) padCols++;
        }
        for (int y = 0; y < h; y++)
        {
            bool any = false;
            for (int x = 0; x < w && !any; x++) if (content[x, y] || alpha[x, y] || outline[x, y]) any = true;
            if (!any) padRows++;
        }
        Console.WriteLine($"полностью пустых столбцов={padCols}, строк={padRows}");

        // Толщина Outline: расстояние от outline-пикселя до content (4-соседство, BFS)
        var distContent = Distance(content, w, h);
        var distAlpha = Distance(alpha, w, h);
        var thickness = new Dictionary<int, int>();
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (!outline[x, y]) continue;
                int d = distContent[x, y];
                thickness.TryGetValue(d, out var n); thickness[d] = n + 1;
            }
        Console.WriteLine("Outline: расстояние до ближайшего CONTENT (px→кол-во): " + string.Join(", ", thickness.OrderBy(k => k.Key).Select(kv => $"{kv.Key}→{kv.Value}")));

        // Визуализация
        SaveMask(Path.Combine(visualsDir, "mask_content.png"), content, w, h, Color.Red);
        SaveMask(Path.Combine(visualsDir, "mask_outline.png"), outline, w, h, Color.Black);
        SaveMask(Path.Combine(visualsDir, "mask_alpha.png"), alpha, w, h, Color.Magenta);
        SaveCombined(Path.Combine(visualsDir, "mask_combined.png"), content, outline, alpha, w, h);
        // Увеличенный фрагмент первого кадра (как выглядит в оригинале)
        SaveCrop(Path.Combine(visualsDir, "mask_original_cell0.png"), bmp, 0, 0, 18, 18, 8);
        SaveCrop(Path.Combine(visualsDir, "mask_combined_cell0.png"), BuildCombinedBitmap(content, outline, alpha, w, h), 0, 0, 18, 18, 8);

        // JSON
        var json = new
        {
            file = path,
            width = w,
            height = h,
            pixelFormat = bmp.PixelFormat.ToString(),
            distinctColors = histogram.Count,
            alphaValues = alphaHist.OrderBy(k => k.Key).ToDictionary(k => k.Key.ToString(), k => k.Value),
            labels = new
            {
                content = contentCandidates.Select(kv => new { argb = $"#{kv.Key:X8}", count = kv.Value }).ToList(),
                alpha = alphaCandidates.Select(kv => new { argb = $"#{kv.Key:X8}", count = kv.Value }).ToList(),
                outline = outlineCandidates.Select(kv => new { argb = $"#{kv.Key:X8}", count = kv.Value }).ToList(),
            },
            counts = new { content = cCnt, alpha = aCnt, outline = oCnt, unknown, total = w * h },
            unknownColors = unknownColors.OrderByDescending(k => k.Value).Take(20).Select(kv => new { argb = $"#{kv.Key:X8}", count = kv.Value }).ToList(),
            grid = new { widthSlash18 = w / 18.0, heightSlash18 = h / 18.0, emptyColumns = padCols, emptyRows = padRows },
            outlineDistanceToContent = thickness.OrderBy(k => k.Key).ToDictionary(k => k.Key.ToString(), k => k.Value),
        };
        File.WriteAllText(Path.Combine(dataDir, "outline_src_research.json"), JsonSerializer.Serialize(json, new JsonSerializerOptions { WriteIndented = true }));
    }

    static int[,] Distance(bool[,] target, int w, int h)
    {
        var dist = new int[w, h];
        for (int x = 0; x < w; x++) for (int y = 0; y < h; y++) dist[x, y] = -1;
        var q = new Queue<(int x, int y)>();
        for (int x = 0; x < w; x++)
            for (int y = 0; y < h; y++)
                if (target[x, y]) { dist[x, y] = 0; q.Enqueue((x, y)); }
        while (q.Count > 0)
        {
            var (cx, cy) = q.Dequeue();
            foreach (var (dx, dy) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1) })
            {
                int nx = cx + dx, ny = cy + dy;
                if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                if (dist[nx, ny] >= 0) continue;
                dist[nx, ny] = dist[cx, cy] + 1;
                q.Enqueue((nx, ny));
            }
        }
        return dist;
    }

    static int Count(bool[,] m) { int c = 0; foreach (var b in m) if (b) c++; return c; }

    static void SaveMask(string path, bool[,] mask, int w, int h, Color color)
    {
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                bmp.SetPixel(x, y, mask[x, y] ? color : Color.Transparent);
        bmp.Save(path, ImageFormat.Png);
    }

    static Bitmap BuildCombinedBitmap(bool[,] content, bool[,] outline, bool[,] alpha, int w, int h)
    {
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                Color c = Color.Transparent;
                if (content[x, y]) c = Color.FromArgb(255, 220, 60, 60);      // CONTENT — красный
                else if (outline[x, y]) c = Color.FromArgb(255, 20, 20, 20);  // OUTLINE — чёрный
                else if (alpha[x, y]) c = Color.FromArgb(255, 220, 60, 220);  // ALPHA — фиолетовый
                bmp.SetPixel(x, y, c);
            }
        return bmp;
    }

    static void SaveCombined(string path, bool[,] content, bool[,] outline, bool[,] alpha, int w, int h)
    {
        using var bmp = BuildCombinedBitmap(content, outline, alpha, w, h);
        bmp.Save(path, ImageFormat.Png);
    }

    static void SaveCrop(string path, Bitmap src, int x, int y, int cw, int ch, int scale)
    {
        using var crop = new Bitmap(cw, ch, PixelFormat.Format32bppArgb);
        for (int yy = 0; yy < ch; yy++)
            for (int xx = 0; xx < cw; xx++)
                crop.SetPixel(xx, yy, src.GetPixel(x + xx, y + yy));
        using var scaled = new Bitmap(cw * scale, ch * scale, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(scaled))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
            g.Clear(Color.FromArgb(255, 40, 40, 48));
            g.DrawImage(crop, 0, 0, scaled.Width, scaled.Height);
        }
        scaled.Save(path, ImageFormat.Png);
    }

    // -------------------- Атласы --------------------
    static void AnalyzeAtlas(string path, string name, string dataDir)
    {
        using var bmp = new Bitmap(path);
        int w = bmp.Width, h = bmp.Height;
        Console.WriteLine($"size={w}x{h} pixelFormat={bmp.PixelFormat}");

        var histogram = new Dictionary<uint, int>();
        int transparent = 0, semi = 0, opaque = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var c = bmp.GetPixel(x, y);
                if (c.A == 0) transparent++;
                else if (c.A < 255) semi++;
                else opaque++;
                if (c.A > 0)
                {
                    uint key = ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
                    histogram.TryGetValue(key, out var n); histogram[key] = n + 1;
                }
            }
        Console.WriteLine($"transparent={transparent} semi={semi} opaque={opaque} distinctVisibleRGB={histogram.Count}");
        Console.WriteLine("top-10 colors:");
        foreach (var kv in histogram.OrderByDescending(k => k.Value).Take(10))
            Console.WriteLine($"  #{((kv.Key >> 16) & 0xFF):X2}{((kv.Key >> 8) & 0xFF):X2}{kv.Key & 0xFF:X2} n={kv.Value}");

        // сетка
        if (w % 18 == 0 && h % 18 == 0) Console.WriteLine($"grid: {w / 18} x {h / 18} ячеек по 18 px");
        else Console.WriteLine($"grid: ширина/18={w / 18.0:F2}, высота/18={h / 18.0:F2} (не кратно)");
        if (w == 287 && h == 269) Console.WriteLine("совпадает с дампом tiles_0_dump (287x269)");

        var json = new
        {
            file = path, name, width = w, height = h,
            pixelFormat = bmp.PixelFormat.ToString(),
            transparentPx = transparent, semiTransparentPx = semi, opaquePx = opaque,
            distinctVisibleColors = histogram.Count,
            topColors = histogram.OrderByDescending(k => k.Value).Take(20)
                .Select(kv => new { rgb = $"#{((kv.Key >> 16) & 0xFF):X2}{((kv.Key >> 8) & 0xFF):X2}{kv.Key & 0xFF:X2}", count = kv.Value }).ToList(),
        };
        File.WriteAllText(Path.Combine(dataDir, $"atlas_{name}_research.json"), JsonSerializer.Serialize(json, new JsonSerializerOptions { WriteIndented = true }));
    }
}