using System.Drawing.Imaging;
using System.Text;
using System.Text.Json;

namespace TilesetGenerator;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // CLI-режим: --export <outDir> — без GUI, для автотестов и пакетного экспорта
        if (args.Length >= 2 && args[0] == "--export")
        {
            RunCliExport(args[1]);
            return;
        }
        // Диагностика раскладки: --ui-dump
        if (args.Length >= 1 && args[0] == "--ui-dump")
        {
            ApplicationConfiguration.Initialize();
            var f = new MainForm();
            f.Show();
            Application.DoEvents();
            System.Threading.Thread.Sleep(400);
            var sb = new System.Text.StringBuilder();
            DumpControls(f, sb, 0);
            f.Close();
            File.WriteAllText(Path.Combine(FindWorksDir(), "ui_dump.txt"), sb.ToString());
            Console.WriteLine(sb.ToString());
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }

    static void RunCliExport(string outDir)
    {
        Directory.CreateDirectory(outDir);
        var dataPath = FindDataFile("tiles_0_dump.png");
        if (string.IsNullOrEmpty(dataPath))
        {
            Console.Error.WriteLine("Не найден data/tiles_0_dump.png");
            Environment.ExitCode = 2;
            return;
        }
        var frames = GeneratorCore.LoadAtlas(dataPath);
        Console.WriteLine($"Кадров: {frames.Count}");
        using var orig = new Bitmap(dataPath);

        var origColors = new HashSet<int>();
        for (int y = 0; y < orig.Height; y++)
            for (int x = 0; x < orig.Width; x++)
            {
                var c = orig.GetPixel(x, y);
                if (c.A > 8) origColors.Add(c.R << 16 | c.G << 8 | c.B);
            }

        // эталонная сумма слоёв
        int silTotal = frames.Sum(f => f.SilhouettePx);
        int layerTotal = frames.Sum(f => f.OutlinePx + f.MaterialPx + f.DetailsPx + f.LightEdgePx);

        var report = new StringBuilder();
        var json = new List<object>();
        report.AppendLine("M1 self-check — CLI export");
        report.AppendLine($"frames={frames.Count}");
        report.AppendLine($"silhouettePx={silTotal}  layersPx(Outline+Material+Details+LightEdge)={layerTotal}  delta={silTotal - layerTotal}");
        report.AppendLine();

        foreach (var tpl in GeneratorCore.DefaultPresets())
        {
            var atlas = GeneratorCore.RenderAtlas(frames, tpl, new Dictionary<int, GeneratorCore.FrameOverride>());
            string safe = tpl.Style.Replace(' ', '_');
            string path = Path.Combine(outDir, $"Atlas_{tpl.Seed}_{safe}.png");
            atlas.Save(path, ImageFormat.Png);

            int geomMismatch = 0, transparencyMismatch = 0, colorHits = 0, opaqueCount = 0;
            var grayLevels = new HashSet<int>();
            foreach (var f in frames)
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        var c = atlas.GetPixel(f.FrameX + x, f.FrameY + y);
                        bool genOpaque = c.A > 0;
                        if (genOpaque != f.Silhouette[x, y]) geomMismatch++;
                        if (genOpaque && c.A < 255) transparencyMismatch++;
                        if (genOpaque)
                        {
                            opaqueCount++;
                            if (origColors.Contains(c.R << 16 | c.G << 8 | c.B)) colorHits++;
                            grayLevels.Add(c.R * 31 * 31 + c.G * 31 + c.B);
                        }
                    }
            // экспорт/перезагрузка
            string tmp = Path.Combine(outDir, "_reload_tmp.png");
            atlas.Save(tmp, ImageFormat.Png);
            int exportMismatch = 0;
            using (var rel = new Bitmap(tmp))
                for (int y = 0; y < atlas.Height; y++)
                    for (int x = 0; x < atlas.Width; x++)
                        if (atlas.GetPixel(x, y) != rel.GetPixel(x, y)) exportMismatch++;
            File.Delete(tmp);

            report.AppendLine($"[{tpl.Name}]");
            report.AppendLine($"  file={path}");
            report.AppendLine($"  size={atlas.Width}x{atlas.Height} stride={GeneratorCore.Stride} frame={GeneratorCore.FrameSize}");
            report.AppendLine($"  geometryMismatch={geomMismatch}");
            report.AppendLine($"  semiTransparentOpaquePx={transparencyMismatch}");
            report.AppendLine($"  originalTerrariaColorHits={colorHits} of {opaqueCount} opaque px");
            report.AppendLine($"  distinctColors={grayLevels.Count}");
            report.AppendLine($"  exportReloadMismatch={exportMismatch}");
            report.AppendLine();

            json.Add(new
            {
                preset = tpl.Name, style = tpl.Style, seed = tpl.Seed,
                file = Path.GetFileName(path),
                size = $"{atlas.Width}x{atlas.Height}",
                geometryMismatch = geomMismatch,
                semiTransparentOpaquePx = transparencyMismatch,
                originalTerrariaColorHits = colorHits,
                opaquePx = opaqueCount,
                distinctColors = grayLevels.Count,
                exportReloadMismatch = exportMismatch,
            });
            atlas.Dispose();
        }

        // Проверка переопределений: изменим один кадр и убедимся, что изменился только он
        var presets = GeneratorCore.DefaultPresets();
        var tpl0 = presets[0];
        var baseAtlas = GeneratorCore.RenderAtlas(frames, tpl0, new Dictionary<int, GeneratorCore.FrameOverride>());
        var ov = new Dictionary<int, GeneratorCore.FrameOverride>
        {
            [13] = new GeneratorCore.FrameOverride { UseMaterialColor = true, MaterialColor = Color.FromArgb(255, 255, 0, 200), UseOutlineColor = true, OutlineColor = Color.FromArgb(255, 0, 255, 255) }
        };
        var ovAtlas = GeneratorCore.RenderAtlas(frames, tpl0, ov);
        int changedFrames = 0;
        foreach (var f in frames)
        {
            bool changed = false;
            for (int y = 0; y < 16 && !changed; y++)
                for (int x = 0; x < 16 && !changed; x++)
                    if (baseAtlas.GetPixel(f.FrameX + x, f.FrameY + y) != ovAtlas.GetPixel(f.FrameX + x, f.FrameY + y)) changed = true;
            if (changed) changedFrames++;
        }
        string ovPath = Path.Combine(outDir, "Atlas_override_demo.png");
        ovAtlas.Save(ovPath, ImageFormat.Png);
        report.AppendLine($"Override test: changed frames = {changedFrames} (expected 1)");
        report.AppendLine($"Override atlas: {ovPath}");

        // Проверка переключения слоёв
        var noOutline = tpl0.Clone(); noOutline.OutlineEnabled = false;
        var noDetails = tpl0.Clone(); noDetails.DetailsEnabled = false;
        var noOutlineAtlas = GeneratorCore.RenderAtlas(frames, noOutline, new Dictionary<int, GeneratorCore.FrameOverride>());
        var noDetailsAtlas = GeneratorCore.RenderAtlas(frames, noDetails, new Dictionary<int, GeneratorCore.FrameOverride>());
        noOutlineAtlas.Save(Path.Combine(outDir, "Atlas_toggle_noOutline.png"), ImageFormat.Png);
        noDetailsAtlas.Save(Path.Combine(outDir, "Atlas_toggle_noDetails.png"), ImageFormat.Png);
        int geomNoOutline = CheckGeometry(frames, noOutlineAtlas);
        int geomNoDetails = CheckGeometry(frames, noDetailsAtlas);
        report.AppendLine($"Toggle layers: noOutline geometryMismatch={geomNoOutline}, noDetails geometryMismatch={geomNoDetails}");

        baseAtlas.Dispose(); ovAtlas.Dispose(); noOutlineAtlas.Dispose(); noDetailsAtlas.Dispose();

        // Сравнительный лист: оригинал | 3 пресета (увеличение 8x)
        string cmpPath = Path.Combine(outDir, "Variants_Comparison.png");
        ComparisonSheets.Run(outDir, dataPath, cmpPath);
        report.AppendLine($"Comparison sheet: {cmpPath}");

        File.WriteAllText(Path.Combine(outDir, "cli_check.txt"), report.ToString());
        File.WriteAllText(Path.Combine(outDir, "cli_check.json"),
            JsonSerializer.Serialize(new { frames = frames.Count, silhouettePx = silTotal, layersPx = layerTotal, presets = json, overrideChangedFrames = changedFrames }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(report.ToString());
    }

    static int CheckGeometry(List<GeneratorCore.FrameLayers> frames, Bitmap atlas)
    {
        int m = 0;
        foreach (var f in frames)
            for (int y = 0; y < 16; y++)
                for (int x = 0; x < 16; x++)
                    if ((atlas.GetPixel(f.FrameX + x, f.FrameY + y).A > 0) != f.Silhouette[x, y]) m++;
        return m;
    }

    static string FindDataFile(string name)
    {
        foreach (var root in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            var dir = new DirectoryInfo(root);
            for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
            {
                var p = Path.Combine(dir.FullName, "data", name);
                if (File.Exists(p)) return p;
            }
        }
        return "";
    }

    static string FindWorksDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
        {
            if (dir.Name == "Agent_Works")
            {
                var m1 = Path.Combine(dir.FullName, "Tileset_Generator_Work", "M1");
                Directory.CreateDirectory(m1);
                return m1;
            }
        }
        return AppContext.BaseDirectory;
    }

    static void DumpControls(Control parent, System.Text.StringBuilder sb, int depth)
    {
        foreach (Control c in parent.Controls)
        {
            sb.AppendLine(new string(' ', depth * 2) + c.GetType().Name + "  dock=" + c.Dock +
                "  bounds=" + c.Bounds + "  visible=" + c.Visible + "  text=" + (c.Text.Length > 40 ? c.Text[..40] : c.Text));
            if (depth < 2) DumpControls(c, sb, depth + 1);
        }
    }
}
