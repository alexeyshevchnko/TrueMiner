using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TilesetGenerator;
using TilesetGenerator.Web.Components;

// ============================================================================
// Локальный веб-редактор тайлсета (Blazor Server). M1.1:
// точные маски Content/Outline/Alpha из outline_src.png, эталонные пресеты.
// Привязка только к 127.0.0.1, без внешних сервисов и CDN.
// ============================================================================

const string BindUrl = "http://127.0.0.1:5080";

static string FindDataFile(string name)
{
    foreach (var root in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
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
    var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
    for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
    {
        if (dir.Name == "Agent_Works")
        {
            var m11 = Path.Combine(dir.FullName, "Tileset_Generator_Work", "M1_1_Outline_Alpha_Presets");
            Directory.CreateDirectory(m11);
            return m11;
        }
    }
    var fallback = Path.Combine(Directory.GetCurrentDirectory(), "export");
    Directory.CreateDirectory(fallback);
    return fallback;
}

// ---------------- CLI-режим экспорта ----------------
if (args.Length >= 2 && args[0] == "--export")
{
    string outDir = args[1];
    Directory.CreateDirectory(outDir);
    using var cliSession = new GeneratorSession();
    var t0 = FindDataFile("Tiles_0.png");
    var mask = FindDataFile("outline_src.png");
    var roles = FindDataFile("frame_classification.json");
    if (!string.IsNullOrEmpty(t0) && !string.IsNullOrEmpty(mask))
        cliSession.LoadMaskedAtlas(t0, mask, roles);
    else
        cliSession.LoadAtlas(FindDataFile("tiles_0_dump.png"));

    foreach (var preset in GeneratorCore.DefaultPresets())
    {
        string path = cliSession.ExportPreset(outDir, preset);
        var val = cliSession.Validate(preset);
        Console.WriteLine($"{preset.Name}: {path}");
        Console.WriteLine($"  geometry={val.GeometryMismatch} colorHits={val.OriginalColorHits} transparent={val.TransparentPx} exportMismatch={val.ExportReloadMismatch}");
    }
    return 0;
}

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
    WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot"),
});
builder.WebHost.UseUrls(BindUrl);
builder.WebHost.UseStaticWebAssets();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddSingleton<GeneratorSession>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseStaticFiles();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

// ---------------- Загрузка при старте ----------------
var session = app.Services.GetRequiredService<GeneratorSession>();
var tiles0 = FindDataFile("Tiles_0.png");
var maskPath = FindDataFile("outline_src.png");
var rolesPath = FindDataFile("frame_classification.json");
if (!string.IsNullOrEmpty(tiles0) && !string.IsNullOrEmpty(maskPath))
{
    session.LoadMaskedAtlas(tiles0, maskPath, rolesPath);
    session.SetTemplate(GeneratorCore.DefaultPresets()[0].Clone());
    Console.WriteLine($"M1.1: кадров {session.Frames.Count}, атлас {session.AtlasWidth}x{session.AtlasHeight}, маска: {maskPath}");
}
else
{
    var dump = FindDataFile("tiles_0_dump.png");
    if (!string.IsNullOrEmpty(dump))
    {
        session.LoadAtlas(dump);
        Console.WriteLine("M1.1: маска не найдена — legacy-режим");
    }
    else Console.WriteLine("ВНИМАНИЕ: атлас не найден");
}

// ---------------- HTTP: PNG и файловые операции ----------------
app.MapGet("/api/frame/{index:int}.png", (int index, GeneratorSession s) =>
{
    if (s.GetFrame(index) is null) return Results.NotFound();
    return Results.Bytes(s.GetFramePng(index), "image/png");
});

app.MapGet("/api/original/{index:int}.png", (int index, GeneratorSession s) =>
{
    if (s.GetFrame(index) is null) return Results.NotFound();
    return Results.Bytes(s.GetOriginalFramePng(index), "image/png");
});

// Маски: content | outline | alpha | all
app.MapGet("/api/mask/{index:int}.png", (int index, string? mode, GeneratorSession s) =>
{
    if (s.GetFrame(index) is null) return Results.NotFound();
    return Results.Bytes(s.GetMaskPng(index, mode ?? "all"), "image/png");
});

// Совместимость со старым редактором слоёв
app.MapGet("/api/layers/{index:int}.png", (int index, string? mode, GeneratorSession s) =>
{
    if (s.GetFrame(index) is null) return Results.NotFound();
    return Results.Bytes(s.GetLayerPng(index, mode ?? "content,outline,alpha"), "image/png");
});

app.MapGet("/api/atlas.png", (GeneratorSession s, bool? download) =>
{
    var bytes = s.GetAtlasPng();
    return download == true
        ? Results.File(bytes, "image/png", $"tileset_atlas_{s.Revision}.png")
        : Results.Bytes(bytes, "image/png");
});

app.MapGet("/api/original/atlas.png", (GeneratorSession s) =>
{
    var bytes = s.GetOriginalAtlasPng();
    if (bytes.Length == 0) return Results.NotFound();
    return Results.Bytes(bytes, "image/png");
});

app.MapGet("/api/presets", () =>
{
    var presets = GeneratorCore.DefaultPresets().Select((p, i) => new
    {
        index = i,
        name = p.Name,
        style = p.Style,
        mode = p.MaterialMode,
        useMaskOutline = p.UseMaskOutline,
        palette = p.Palette.Select(c => $"#{c.R:X2}{c.G:X2}{c.B:X2}").ToList(),
        outline = $"#{p.OutlineColor.R:X2}{p.OutlineColor.G:X2}{p.OutlineColor.B:X2}",
        textureScale = p.TextureScale,
        intensity = p.Intensity,
        seed = p.Seed,
        allowOriginalColors = p.AllowOriginalColors,
    }).ToList();
    return Results.Json(presets);
});

app.MapPost("/api/selftest", (GeneratorSession s) => Results.Json(s.Validate()));

// M1.1: автотесты защиты Outline/альфы/детерминизма
app.MapPost("/api/selftests", (GeneratorSession s) =>
    Results.Json(GeneratorSelfTests.Run(s)));

// Сравнение с эталоном Tiles_0/Tiles_1
app.MapPost("/api/compare/{presetIndex:int}", (int presetIndex, GeneratorSession s) =>
{
    var presets = GeneratorCore.DefaultPresets();
    if (presetIndex < 0 || presetIndex >= presets.Count) return Results.BadRequest();
    var preset = presets[presetIndex].Clone();
    string? originalPath = preset.Name.Contains("Dirt") ? FindDataFile("Tiles_0.png")
        : preset.Name.Contains("Stone") ? FindDataFile("Tiles_1.png") : null;
    if (originalPath == null) return Results.BadRequest(new { error = "preset is not original" });
    var cmp = s.CompareToOriginal(originalPath, preset);
    string dir = FindWorksDir();
    string diffName = $"diff_{presetIndex}_{DateTime.Now:HHmmss}.png";
    string diffPath = Path.Combine(dir, diffName);
    s.DiffMap?.Save(diffPath, System.Drawing.Imaging.ImageFormat.Png);
    return Results.Json(new
    {
        cmp.OriginalPath, cmp.Width, cmp.Height, cmp.TotalPx, cmp.MatchedPx, cmp.DiffPx,
        cmp.MatchPct, cmp.OriginalSha256, cmp.GeneratedSha256,
        diffUrl = $"/api/diff/{diffName}",
    });
});

app.MapGet("/api/diff/{name}", (string name) =>
{
    if (name.Contains("..") || name.Contains('/') || name.Contains('\\')) return Results.BadRequest();
    string path = Path.Combine(FindWorksDir(), name);
    if (!File.Exists(path)) return Results.NotFound();
    return Results.File(path, "image/png");
});

app.MapPost("/api/export", (GeneratorSession s) =>
{
    string dir = FindWorksDir();
    string path = s.ExportAtlas(dir, "Atlas_web_current.png");
    return Results.Json(new { path });
});

app.MapPost("/api/export/presets", (GeneratorSession s) =>
{
    string dir = FindWorksDir();
    var paths = new List<object>();
    foreach (var preset in GeneratorCore.DefaultPresets())
    {
        string path = s.ExportPreset(dir, preset);
        var val = s.Validate(preset);
        paths.Add(new { preset = preset.Name, path, geometry = val.GeometryMismatch, colorHits = val.OriginalColorHits });
    }
    return Results.Json(paths);
});

// ---------------- Автооткрытие браузера ----------------
if (!args.Contains("--no-browser"))
{
    try
    {
        Process.Start(new ProcessStartInfo { FileName = BindUrl, UseShellExecute = true });
    }
    catch (Exception ex) { Console.WriteLine("Не удалось открыть браузер: " + ex.Message); }
}

app.Run();
return 0;