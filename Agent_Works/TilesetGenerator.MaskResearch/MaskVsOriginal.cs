using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;

namespace TilesetGenerator.MaskResearch;

// Сопоставление outline_src.png с оригиналами Tiles_0/Tiles_1:
// CONTENT ↔ видимые пиксели, ALPHA(#F777F9) ↔ прозрачные, OUTLINE(#000000) ↔ тёмная обводка.
public static class MaskVsOriginal
{
    public static void Run(string outDir)
    {
        string maskPath = @"D:\projects\TrueMiner\Assets\Resources\TerrariaTiles_Sprites\outline_transfer\outline_src.png";
        string[] atlases =
        {
            @"D:\projects\TrueMiner\Assets\Resources\TerrariaTiles_Sprites\original\Tiles_0.png",
            @"D:\projects\TrueMiner\Assets\Resources\TerrariaTiles_Sprites\original\Tiles_1.png",
        };

        using var mask = new Bitmap(maskPath);
        int w = mask.Width, h = mask.Height;

        // точные метки
        var isContent = new bool[w, h];
        var isAlpha = new bool[w, h];
        var isOutline = new bool[w, h];
        var smoothed = new List<(int x, int y, uint argb)>();
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var c = mask.GetPixel(x, y);
                uint rgb = ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
                if (rgb == 0xFF0000) isContent[x, y] = true;
                else if (rgb == 0xF777F9) isAlpha[x, y] = true;
                else if (rgb == 0x000000) isOutline[x, y] = true;
                else smoothed.Add((x, y, rgb));
            }
        Console.WriteLine($"smoothed pixels: {smoothed.Count}");
        foreach (var s in smoothed.Take(20)) Console.WriteLine($"  ({s.x},{s.y}) #{s.argb:X6}");
        // классифицируем сглаженные к ближайшей метке по евклидову расстоянию в RGB
        int[][] labels = { new[] { 255, 0, 0 }, new[] { 0, 0, 0 }, new[] { 247, 119, 249 } };
        var smoothedAssign = new Dictionary<string, int> { { "content", 0 }, { "outline", 0 }, { "alpha", 0 } };
        foreach (var (x, y, argb) in smoothed)
        {
            int r = (int)((argb >> 16) & 0xFF), g = (int)((argb >> 8) & 0xFF), b = (int)(argb & 0xFF);
            int best = 0; double bestD = double.MaxValue;
            for (int i = 0; i < labels.Length; i++)
            {
                double d = Math.Pow(r - labels[i][0], 2) + Math.Pow(g - labels[i][1], 2) + Math.Pow(b - labels[i][2], 2);
                if (d < bestD) { bestD = d; best = i; }
            }
            if (best == 0) { isContent[x, y] = true; smoothedAssign["content"]++; }
            else if (best == 1) { isOutline[x, y] = true; smoothedAssign["outline"]++; }
            else { isAlpha[x, y] = true; smoothedAssign["alpha"]++; }
        }
        Console.WriteLine($"smoothed assignment: content={smoothedAssign["content"]}, outline={smoothedAssign["outline"]}, alpha={smoothedAssign["alpha"]}");

        Console.WriteLine($"mask counts: content={Count(isContent)} outline={Count(isOutline)} alpha={Count(isAlpha)} total={w * h}");

        foreach (var atlasPath in atlases)
        {
            using var atlas = new Bitmap(atlasPath);
            Console.WriteLine($"\n--- {Path.GetFileName(atlasPath)} ({atlas.Width}x{atlas.Height}) ---");
            int contentOpaque = 0, contentTransparent = 0, alphaOpaque = 0, alphaTransparent = 0;
            int outlineOpaque = 0, outlineTransparent = 0;
            var outlineColors = new Dictionary<uint, int>();
            var contentColors = new Dictionary<uint, int>();
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    var c = atlas.GetPixel(x, y);
                    bool opaque = c.A > 8;
                    uint rgb = ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
                    if (isContent[x, y])
                    {
                        if (opaque) { contentOpaque++; contentColors.TryGetValue(rgb, out var n1); contentColors[rgb] = n1 + 1; }
                        else contentTransparent++;
                    }
                    if (isAlpha[x, y])
                    {
                        if (opaque) alphaOpaque++; else alphaTransparent++;
                    }
                    if (isOutline[x, y])
                    {
                        if (opaque) { outlineOpaque++; outlineColors.TryGetValue(rgb, out var n2); outlineColors[rgb] = n2 + 1; }
                        else outlineTransparent++;
                    }
                }
            Console.WriteLine($"CONTENT: opaque={contentOpaque} transparent={contentTransparent}");
            Console.WriteLine($"ALPHA:   opaque={alphaOpaque} transparent={alphaTransparent}  (ожидается 0 непрозрачных)");
            Console.WriteLine($"OUTLINE: opaque={outlineOpaque} transparent={outlineTransparent}");
            Console.WriteLine("OUTLINE colors in atlas: " + string.Join(", ", outlineColors.OrderByDescending(k => k.Value).Take(5).Select(kv => $"#{kv.Key:X6}={kv.Value}")));
            Console.WriteLine("CONTENT distinct colors: " + contentColors.Count + " -> " +
                string.Join(", ", contentColors.OrderByDescending(k => k.Value).Take(8).Select(kv => $"#{kv.Key:X6}={kv.Value}")));

            // Сколько пикселей Outline совпадает с тёмной обводкой (#1E130C) и т.п.
            int outlineDark = outlineColors.Where(kv => kv.Key == 0x1E130C).Sum(kv => kv.Value);
            Console.WriteLine($"OUTLINE pixels colored #1E130C: {outlineDark} of {outlineOpaque}");
        }
    }

    static int Count(bool[,] m) { int c = 0; foreach (var b in m) if (b) c++; return c; }
}