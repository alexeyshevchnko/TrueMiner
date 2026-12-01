using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json;

// Генератор сравнительных листов: оригинал | 3 пресета, увеличение 8x, для ключевых кадров.
public static class ComparisonSheets
{
    public static void Run(string m1Dir, string atlasPath, string outPath)
    {
        using var orig = new Bitmap(atlasPath);
        string[] presets = { "Atlas_11_Smooth.png", "Atlas_27_Rocky.png", "Atlas_42_Fantasy.png" };
        var imgs = presets.Select(p => new Bitmap(Path.Combine(m1Dir, p))).ToArray();

        // 8 ключевых кадров из задания
        var picks = new (int index, int fx, int fy, string label)[]
        {
            (10,  180, 0,   "full_block"),
            (1,   18,  0,   "top_surface"),
            (0,   0,   0,   "side_edge_left"),
            (33,  18,  36,  "bottom_edge"),
            (49,  18,  54,  "outer_corner_TL"),
            (6,   108, 0,   "diagonal_corner_complex"),
            (13,  234, 0,   "merge_dirt_stone"),
            (182, 108, 252, "max_details"),
        };

        int scale = 8, cell = 16 * scale, pad = 8, labelH = 22;
        int colGap = 34; // чтобы подписи колонок не обрезались
        int cols = 4; // original + 3 presets
        int rows = picks.Length;
        int W = cols * cell + (cols - 1) * colGap + 2 * pad;
        int H = rows * (cell + labelH * 2 + pad) + pad;

        using var sheet = new Bitmap(W, H, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(sheet);
        g.Clear(Color.FromArgb(255, 28, 28, 32));
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        using var font = new Font("Consolas", 10f, FontStyle.Bold);
        using var white = new SolidBrush(Color.White);
        using var accent = new SolidBrush(Color.FromArgb(255, 255, 210, 90));

        string[] colNames = { "ORIGINAL (Terraria)", "1. Smooth", "2. Rocky", "3. Fantasy" };

        for (int r = 0; r < rows; r++)
        {
            var (idx, fx, fy, label) = picks[r];
            int dy = pad + r * (cell + labelH * 2 + pad);
            int drawY = dy + labelH;

            // подпись кадра над строкой
            g.DrawString($"frame {idx}  {label}", font, accent, pad, dy + 2);

            for (int c = 0; c < cols; c++)
            {
                int dx = pad + c * (cell + colGap);
                var src = new Rectangle(fx, fy, 16, 16);
                var dst = new Rectangle(dx, drawY, cell, cell);
                if (c == 0) g.DrawImage(orig, dst, src, GraphicsUnit.Pixel);
                else g.DrawImage(imgs[c - 1], dst, src, GraphicsUnit.Pixel);
                g.DrawString(colNames[c], font, white, dx, drawY + cell + 2);
            }
        }
        sheet.Save(outPath, ImageFormat.Png);
        foreach (var i in imgs) i.Dispose();
    }
}
