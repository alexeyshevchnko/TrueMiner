using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;
using TilesetGenerator;

// ============================================================================
// M1.1 harness: сравнение эталонных пресетов с Tiles_0/Tiles_1,
// подбор параметров (seed/scale/intensity), автотесты, дифф-карты.
// ============================================================================
class Program
{
    static void Main(string[] args)
    {
        string outDir = args.Length > 0 ? args[0]
            : @"D:\projects\TrueMiner\Agent_Works\Tileset_Generator_Work\M1_1_Outline_Alpha_Presets";
        Directory.CreateDirectory(Path.Combine(outDir, "Data"));
        Directory.CreateDirectory(Path.Combine(outDir, "Visuals"));
        Directory.CreateDirectory(Path.Combine(outDir, "Compare"));

        string mask = @"D:\projects\TrueMiner\Assets\Resources\TerrariaTiles_Sprites\outline_transfer\outline_src.png";
        string roles = @"D:\projects\TrueMiner\Agent_Works\TilesetGenerator\data\frame_classification.json";
        var targets = new[]
        {
            (name: "Tiles_0", original: @"D:\projects\TrueMiner\Assets\Resources\TerrariaTiles_Sprites\original\Tiles_0.png", presetIdx: 3),
            (name: "Tiles_1", original: @"D:\projects\TrueMiner\Assets\Resources\TerrariaTiles_Sprites\original\Tiles_1.png", presetIdx: 4),
        };

        var report = new List<object>();
        foreach (var t in targets)
        {
            using var session = new GeneratorSession();
            session.LoadMaskedAtlas(t.original, mask, roles);
            Console.WriteLine($"{t.name}: frames={session.Frames.Count}, atlas={session.AtlasWidth}x{session.AtlasHeight}, masks={session.UsesMasks}");

            var preset = GeneratorCore.DefaultPresets()[t.presetIdx].Clone();
            var best = new { seed = preset.Seed, scale = preset.TextureScale, intensity = preset.Intensity, pct = -1.0 };
            var bestTpl = preset.Clone();

            // Подбор параметров: seed × scale × intensity
            foreach (int scale in new[] { 1, 2, 3, 4 })
                foreach (int intensity in new[] { 50, 70, 85, 100 })
                    foreach (int seed in Enumerable.Range(1, 40))
                    {
                        var tpl = preset.Clone();
                        tpl.TextureScale = scale;
                        tpl.Intensity = intensity;
                        tpl.Seed = seed;
                        var cmp = session.CompareToOriginal(t.original, tpl);
                        session.DiffMap?.Dispose();
                        if (cmp.MatchPct > best.pct)
                        {
                            best = new { seed, scale, intensity, pct = cmp.MatchPct };
                            bestTpl = tpl;
                        }
                    }

            Console.WriteLine($"  best: seed={best.seed} scale={best.scale} intensity={best.intensity} match={best.pct:F4}%");

            var final = session.CompareToOriginal(t.original, bestTpl);
            string genPath = Path.Combine(outDir, "Compare", $"{t.name}_generated.png");
            using (var gen = GeneratorCore.RenderAtlas(session.Frames, bestTpl, new Dictionary<int, GeneratorCore.FrameOverride>(), session.AtlasWidth, session.AtlasHeight))
                gen.Save(genPath, ImageFormat.Png);
            string diffPath = Path.Combine(outDir, "Compare", $"{t.name}_diff.png");
            session.DiffMap?.Save(diffPath, ImageFormat.Png);

            // Сохраняем best-пресет в JSON для последующего применения
            var presetJson = new
            {
                name = bestTpl.Name,
                style = bestTpl.Style,
                palette = bestTpl.Palette.Select(c => $"#{c.R:X2}{c.G:X2}{c.B:X2}").ToList(),
                outlineColor = $"#{bestTpl.OutlineColor.R:X2}{bestTpl.OutlineColor.G:X2}{bestTpl.OutlineColor.B:X2}",
                textureScale = bestTpl.TextureScale,
                intensity = bestTpl.Intensity,
                seed = bestTpl.Seed,
                bestMatchPct = best.pct,
            };
            File.WriteAllText(Path.Combine(outDir, "Data", $"preset_{t.name}_best.json"),
                JsonSerializer.Serialize(presetJson, new JsonSerializerOptions { WriteIndented = true }));

            report.Add(new
            {
                target = t.name,
                original = t.original,
                generated = genPath,
                diff = diffPath,
                width = final.Width, height = final.Height,
                totalPx = final.TotalPx,
                matchedPx = final.MatchedPx,
                diffPx = final.DiffPx,
                matchPct = final.MatchPct,
                originalSha256 = final.OriginalSha256,
                generatedSha256 = final.GeneratedSha256,
                best = new { best.seed, best.scale, best.intensity, best.pct },
                preset = presetJson,
            });
        }

        File.WriteAllText(Path.Combine(outDir, "Data", "original_presets_comparison.json"),
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("Сравнение записано.");

        // Автотесты на эталонном пресете Dirt
        using var testSession = new GeneratorSession();
        testSession.LoadMaskedAtlas(targets[0].original, mask, roles);
        testSession.SetTemplate(GeneratorCore.DefaultPresets()[3].Clone());
        var tests = GeneratorSelfTests.Run(testSession);
        Console.WriteLine("\nАвтотесты:");
        foreach (var r in tests)
            Console.WriteLine($"  [{(r.Ok ? "OK" : "FAIL")}] {r.Name} — {r.Details}");
        File.WriteAllText(Path.Combine(outDir, "Data", "selftests.json"),
            JsonSerializer.Serialize(tests, new JsonSerializerOptions { WriteIndented = true }));

        // Проверка масок: сохранение трёх масок для визуализации
        var probe = testSession.Frames.First(f => f.HasMasks);
        SaveMask(Path.Combine(outDir, "Visuals", "frame0_content.png"), probe.ContentMask, Color.FromArgb(255, 220, 60, 60));
        SaveMask(Path.Combine(outDir, "Visuals", "frame0_outline.png"), probe.OutlineMask, Color.FromArgb(255, 20, 20, 20));
        SaveMask(Path.Combine(outDir, "Visuals", "frame0_alpha.png"), probe.AlphaMask, Color.FromArgb(255, 220, 60, 220));
        SaveCombined(Path.Combine(outDir, "Visuals", "frame0_all.png"), probe);
        SaveScaled(Path.Combine(outDir, "Visuals", "frame0_original.png"),
            testSession.GetOriginalFramePng(0), 8);
        SaveScaled(Path.Combine(outDir, "Visuals", "frame0_generated.png"),
            testSession.GetFramePng(0), 8);
    }

    static void SaveMask(string path, bool[,] mask, Color color)
    {
        int w = mask.GetLength(0), h = mask.GetLength(1);
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                bmp.SetPixel(x, y, mask[x, y] ? color : Color.Transparent);
        bmp.Save(path, ImageFormat.Png);
    }

    static void SaveCombined(string path, GeneratorCore.FrameLayers f)
    {
        int w = GeneratorCore.FrameSize, h = GeneratorCore.FrameSize;
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                Color c = Color.Transparent;
                if (f.ContentMask[x, y]) c = Color.FromArgb(255, 220, 60, 60);
                else if (f.OutlineMask[x, y]) c = Color.FromArgb(255, 20, 20, 20);
                else if (f.AlphaMask[x, y]) c = Color.FromArgb(255, 220, 60, 220);
                bmp.SetPixel(x, y, c);
            }
        bmp.Save(path, ImageFormat.Png);
    }

    static void SaveScaled(string path, byte[] png, int scale)
    {
        using var ms = new MemoryStream(png);
        using var src = new Bitmap(ms);
        using var scaled = new Bitmap(src.Width * scale, src.Height * scale, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(scaled))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
            g.Clear(Color.FromArgb(255, 30, 30, 36));
            g.DrawImage(src, 0, 0, scaled.Width, scaled.Height);
        }
        scaled.Save(path, ImageFormat.Png);
    }
}