using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;

namespace TilesetGenerator;

/// <summary>Автотесты M1.1: защита Outline, альфа-канал, детерминизм, пресеты.</summary>
public static class GeneratorSelfTests
{
    public sealed class TestResult
    {
        public string Name { get; set; } = "";
        public bool Ok { get; set; }
        public string Details { get; set; } = "";
    }

    public static List<TestResult> Run(GeneratorSession s)
    {
        var results = new List<TestResult>();
        if (!s.IsLoaded)
        {
            results.Add(new TestResult { Name = "Загрузка", Ok = false, Details = "атлас не загружен" });
            return results;
        }

        var baseTpl = s.Template;
        var frames = s.Frames;
        var probe = frames.First(f => f.HasMasks);

        // 1–4: Outline не зависит от материала, текстуры, освещения, шума
        var variant = baseTpl.Clone();
        variant.MaterialBase = Color.FromArgb(255, 10, 200, 90);
        variant.MaterialLight = Color.FromArgb(255, 30, 255, 120);
        variant.MaterialDark = Color.FromArgb(255, 5, 120, 40);
        variant.MaterialMode = "Noise";
        variant.Palette = new List<Color>();
        variant.TextureScale = 9;
        variant.Intensity = 90;
        variant.LightEdgeColor = Color.FromArgb(255, 255, 255, 0);
        variant.Seed = 777;
        var a1 = GeneratorCore.RenderFrame(probe, baseTpl, null);
        var a2 = GeneratorCore.RenderFrame(probe, variant, null);
        int outlineDiff = 0, contentDiff = 0;
        for (int y = 0; y < GeneratorCore.FrameSize; y++)
            for (int x = 0; x < GeneratorCore.FrameSize; x++)
            {
                if (probe.OutlineMask[x, y])
                {
                    if (a1.GetPixel(x, y) != a2.GetPixel(x, y)) outlineDiff++;
                }
                else if (probe.ContentMask[x, y])
                {
                    if (a1.GetPixel(x, y) != a2.GetPixel(x, y)) contentDiff++;
                }
            }
        results.Add(new TestResult
        {
            Name = "1. Outline не изменяется при изменении параметров материала",
            Ok = outlineDiff == 0,
            Details = $"изменённых Outline-пикселей: {outlineDiff}; CONTENT изменился на {contentDiff} px"
        });

        // 5: CONTENT/OUTLINE не выходят за маски; ALPHA = 0
        int outside = 0, alphaNotZero = 0, blackInsteadOfAlpha = 0, opaqueWrong = 0;
        var rendered = GeneratorCore.RenderFrame(probe, baseTpl, null);
        for (int y = 0; y < GeneratorCore.FrameSize; y++)
            for (int x = 0; x < GeneratorCore.FrameSize; x++)
            {
                var c = rendered.GetPixel(x, y);
                bool expectedOpaque = probe.ContentMask[x, y] || probe.OutlineMask[x, y];
                if (c.A > 0 && !expectedOpaque) outside++;
                if (probe.AlphaMask[x, y] && c.A != 0) alphaNotZero++;
                if (probe.AlphaMask[x, y] && c.A > 0 && c.R == 0 && c.G == 0 && c.B == 0) blackInsteadOfAlpha++;
                if (expectedOpaque && c.A == 0) opaqueWrong++;
            }
        results.Add(new TestResult
        {
            Name = "5. CONTENT не выходит за ContentMask",
            Ok = outside == 0 && opaqueWrong == 0,
            Details = $"пикселей вне масок: {outside}; потерянных непрозрачных: {opaqueWrong}"
        });
        results.Add(new TestResult
        {
            Name = "6. Прозрачные области имеют A = 0",
            Ok = alphaNotZero == 0,
            Details = $"ALPHA-пикселей с A≠0: {alphaNotZero}"
        });
        results.Add(new TestResult
        {
            Name = "7. Чёрный не используется вместо прозрачности",
            Ok = blackInsteadOfAlpha == 0,
            Details = $"непрозрачных чёрных в ALPHA-зоне: {blackInsteadOfAlpha}"
        });

        // 8: экспорт сохраняет RGBA
        var atlas = GeneratorCore.RenderAtlas(frames, baseTpl, new Dictionary<int, GeneratorCore.FrameOverride>(), s.AtlasWidth, s.AtlasHeight);
        string tmp = Path.Combine(Path.GetTempPath(), "selftest_" + Guid.NewGuid().ToString("N") + ".png");
        atlas.Save(tmp, ImageFormat.Png);
        bool rgba;
        int transparentLoaded = 0;
        using (var rel = new Bitmap(tmp))
        {
            rgba = rel.PixelFormat is PixelFormat.Format32bppArgb or PixelFormat.Format32bppPArgb;
            for (int y = 0; y < rel.Height; y++)
                for (int x = 0; x < rel.Width; x++)
                    if (rel.GetPixel(x, y).A == 0) transparentLoaded++;
        }
        File.Delete(tmp);
        atlas.Dispose();
        results.Add(new TestResult
        {
            Name = "8. Экспорт сохраняет RGBA и прозрачность",
            Ok = rgba && transparentLoaded > 0,
            Details = $"формат RGBA={rgba}, прозрачных после перезагрузки: {transparentLoaded}"
        });

        // 9: переключение пресетов корректно меняет параметры
        var presets = GeneratorCore.DefaultPresets();
        var p1 = presets[0].Clone();
        var p4 = presets.First(p => p.Name.Contains("Original Dirt")).Clone();
        bool presetsDiffer = p1.Style != p4.Style || p1.Palette.Count != p4.Palette.Count;
        var at1 = GeneratorCore.RenderAtlas(frames, p1, new Dictionary<int, GeneratorCore.FrameOverride>(), s.AtlasWidth, s.AtlasHeight);
        var at2 = GeneratorCore.RenderAtlas(frames, p4, new Dictionary<int, GeneratorCore.FrameOverride>(), s.AtlasWidth, s.AtlasHeight);
        bool atlasDiffers = false;
        for (int y = 0; y < Math.Min(at1.Height, at2.Height) && !atlasDiffers; y++)
            for (int x = 0; x < Math.Min(at1.Width, at2.Width) && !atlasDiffers; x++)
                if (at1.GetPixel(x, y) != at2.GetPixel(x, y)) atlasDiffers = true;
        at1.Dispose(); at2.Dispose();
        results.Add(new TestResult
        {
            Name = "9. Переключение пресетов меняет параметры и результат",
            Ok = presetsDiffer && atlasDiffers,
            Details = $"параметры различаются={presetsDiffer}, атлас различается={atlasDiffers}"
        });

        // 10: повторный рендер идентичен
        var r1 = GeneratorCore.RenderAtlas(frames, baseTpl, new Dictionary<int, GeneratorCore.FrameOverride>(), s.AtlasWidth, s.AtlasHeight);
        var r2 = GeneratorCore.RenderAtlas(frames, baseTpl, new Dictionary<int, GeneratorCore.FrameOverride>(), s.AtlasWidth, s.AtlasHeight);
        int sameDiff = 0;
        for (int y = 0; y < r1.Height; y++)
            for (int x = 0; x < r1.Width; x++)
                if (r1.GetPixel(x, y) != r2.GetPixel(x, y)) sameDiff++;
        r1.Dispose(); r2.Dispose();
        results.Add(new TestResult
        {
            Name = "10. Повторный рендер идентичен",
            Ok = sameDiff == 0,
            Details = $"различий: {sameDiff}"
        });

        return results;
    }
}