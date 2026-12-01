// Texture Array Intersection Tool — инструмент генерации текстуры через пересечение
// и вычитание массивов текстур. Меню: Tools → Texture Array Intersection.
//
// Итоговая логика: Result = Intersection(Include Textures) − Intersection(Exclude Textures)
// Если Exclude Textures пустой: Result = Intersection(Include Textures)
//
// Размер результата определяется исключительно по первому массиву Include Textures:
//   Width  = Max(Width всех текстур Include)
//   Height = Max(Height всех текстур Include)
// Второй массив никак не влияет на размер результата.
//
// Правило определения присутствующего пикселя (Alpha Threshold Color):
//   Пиксель присутствует, если Alpha пикселя > Alpha выбранного цвета.
//   Если Alpha пикселя <= Alpha выбранного цвета — пиксель прозрачный и не участвует.
//   RGB компоненты выбранного цвета не участвуют в обработке.
//   Alpha выбранного цвета определяет только порог участия. Он не изменяет
//   альфа-канал исходных пикселей, записываемых в результат.
//
// Правила пересечения:
//   1. Сравнение по одинаковым координатам X и Y.
//   2. Пиксель общий, если на одной координате он присутствует во всех текстурах массива.
//   3. Сравнение RGBA — точное.
//   4. Пиксели с альфа <= порога не участвуют.
//   5. Координата за пределами текстуры считается прозрачной.
//   6. Без масштабирования и растягивания.
//   7. В результат записывается исходное RGBA-значение совпавшего пикселя.
//
// Исходные текстуры не изменяются, их импортные настройки не затрагиваются.
// Текстуры с выключенным Read/Write читаются с диска во временную текстуру.

using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using P = System.IO.Path;

public class TextureArrayIntersectionWindow : EditorWindow
{
    private const string MenuPath = "Tools/Texture Array Intersection";

    // === Массивы исходных текстур ===
    private readonly List<Texture2D> includeTextures = new List<Texture2D>();
    private readonly List<Texture2D> excludeTextures = new List<Texture2D>();

    private ReorderableList includeList;
    private ReorderableList excludeList;

    // === Параметры ===
    private Color alphaThresholdColor = new Color(1f, 1f, 1f, 0f); // белый, альфа 0 (по умолчанию)

    private string outputPath = "Assets/Resources/Terrain/Generated/TerrainTexture.png";

    // === Результат ===
    private Texture2D resultTexture;
    private Vector2 scroll;
    private bool hasResult;
    private int resultW, resultH;
    private int lastMatchedCount, lastExcludedCount;

    private string statusMessage;
    private MessageType statusType = MessageType.Info;

    [MenuItem(MenuPath)]
    public static void ShowWindow() => GetWindow<TextureArrayIntersectionWindow>("Texture Array Intersection");

    private void OnEnable()
    {
        BuildList(ref includeList, includeTextures, "Include Textures (пересечение)");
        BuildList(ref excludeList, excludeTextures, "Exclude Textures (вычитание)");
    }

    private void OnDisable() => ReleaseResult();

    // === Настройка ReorderableList: добавление, удаление, изменение порядка ===
    private static void BuildList(ref ReorderableList list, List<Texture2D> textures, string header)
    {
        list = new ReorderableList(textures, typeof(Texture2D), true, true, true, true);
        list.drawHeaderCallback = rect => EditorGUI.LabelField(rect, header);
        list.drawElementCallback = (rect, index, active, focused) =>
        {
            if (index < 0 || index >= textures.Count) return;
            rect = EditorGUI.IndentedRect(rect);
            rect.height = EditorGUIUtility.singleLineHeight;
            textures[index] = (Texture2D)EditorGUI.ObjectField(rect, textures[index], typeof(Texture2D), false);
        };
        list.onAddCallback = l => textures.Add(null);
        list.onRemoveCallback = l =>
        {
            if (l.index >= 0 && l.index < textures.Count)
                textures.RemoveAt(l.index);
        };
        list.elementHeight = EditorGUIUtility.singleLineHeight + 4;
    }

    private void OnGUI()
    {
        scroll = EditorGUILayout.BeginScrollView(scroll);

        EditorGUILayout.LabelField("Генерация текстуры: пересечение и вычитание массивов", EditorStyles.boldLabel);
        EditorGUILayout.HelpBox(
            "Result = Intersection(Include) − Intersection(Exclude).\n" +
            "Размер результата определяется по первому массиву Include Textures.",
            MessageType.Info);

        EditorGUILayout.Space();

        // === Параметр 1: Include Textures ===
        EditorGUILayout.LabelField("Include Textures", EditorStyles.boldLabel);
        includeList.DoLayoutList();
        EditorGUILayout.LabelField($"Количество: {includeTextures.Count}", EditorStyles.miniLabel);

        EditorGUILayout.Space();

        // === Параметр 2: Exclude Textures ===
        EditorGUILayout.LabelField("Exclude Textures", EditorStyles.boldLabel);
        excludeList.DoLayoutList();
        EditorGUILayout.LabelField($"Количество: {excludeTextures.Count} (может быть пустым)", EditorStyles.miniLabel);

        EditorGUILayout.Space();

        // === Параметр 3: Alpha Threshold Color ===
        EditorGUILayout.LabelField("Alpha Threshold Color", EditorStyles.boldLabel);
        alphaThresholdColor = EditorGUILayout.ColorField(
            new GUIContent("Alpha Threshold Color"), alphaThresholdColor, true, true, false);

        byte thresholdAlpha = (byte)Mathf.RoundToInt(Mathf.Clamp01(alphaThresholdColor.a) * 255f);
        var swatchRect = EditorGUILayout.GetControlRect(GUILayout.Height(18));
        EditorGUI.DrawRect(new Rect(swatchRect.x, swatchRect.y, 18, 18), alphaThresholdColor);
        EditorGUI.LabelField(
            new Rect(swatchRect.x + 24, swatchRect.y, swatchRect.width - 24, swatchRect.height),
            $"Выбранный цвет: R={Mathf.RoundToInt(alphaThresholdColor.r * 255)} G={Mathf.RoundToInt(alphaThresholdColor.g * 255)} " +
            $"B={Mathf.RoundToInt(alphaThresholdColor.b * 255)} A={thresholdAlpha} (порог = {thresholdAlpha}/255, участвуют пиксели с альфа > {thresholdAlpha})",
            EditorStyles.miniLabel);

        EditorGUILayout.HelpBox(
            "Пиксель участвует в алгоритме, если его альфа-канал > альфы выбранного цвета. " +
            "RGB компоненты выбранного цвета игнорируются. Альфа исходных пикселей в результате не изменяется.",
            MessageType.None);

        EditorGUILayout.Space();

        // === Параметр 4: Output Path ===
        EditorGUILayout.LabelField("Output Path", EditorStyles.boldLabel);
        using (new EditorGUILayout.HorizontalScope())
        {
            outputPath = EditorGUILayout.TextField(outputPath);
            if (GUILayout.Button("Выбрать путь...", GUILayout.Width(120)))
            {
                string startDir = P.GetDirectoryName(outputPath);
                if (string.IsNullOrEmpty(startDir) || !Directory.Exists(startDir)) startDir = "Assets";
                string startName = P.GetFileName(outputPath);
                string selected = EditorUtility.SaveFilePanel("Сохранить текстуру как", startDir, startName, "png");
                if (!string.IsNullOrEmpty(selected))
                    outputPath = MakeProjectRelative(selected);
            }
        }

        EditorGUILayout.Space();

        // === Кнопка Generate ===
        bool canGenerate = HasValidIncludeTexture();
        using (new EditorGUILayout.HorizontalScope())
        {
            using (new EditorGUI.DisabledScope(!canGenerate))
                if (GUILayout.Button("Generate", GUILayout.Height(30))) RunGenerate();
            if (!canGenerate)
                EditorGUILayout.LabelField("Нужна хотя бы одна корректная текстура в Include.", EditorStyles.miniLabel);
        }

        EditorGUILayout.Space();

        // === Статус ===
        if (!string.IsNullOrEmpty(statusMessage))
            EditorGUILayout.HelpBox(statusMessage, statusType);

        EditorGUILayout.Space();

        // === Результат: размер и предпросмотр ===
        EditorGUILayout.LabelField("Результат", EditorStyles.boldLabel);
        if (hasResult && resultTexture != null)
        {
            EditorGUILayout.LabelField($"Итоговый размер текстуры: {resultW} × {resultH}", EditorStyles.boldLabel);
            EditorGUILayout.LabelField($"Совпавших пикселей после Include: {lastMatchedCount}, удалено Exclude: {lastExcludedCount}", EditorStyles.miniLabel);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Предварительный просмотр", EditorStyles.boldLabel);
            var previewRect = GUILayoutUtility.GetRect(240, 240, GUILayout.ExpandWidth(true));
            EditorGUI.DrawPreviewTexture(previewRect, resultTexture, null, ScaleMode.ScaleToFit);

            if (GUILayout.Button("Очистить предпросмотр")) ReleaseResult();
        }
        else
        {
            EditorGUILayout.HelpBox("Нажмите Generate для создания и отображения результата.", MessageType.Info);
        }

        EditorGUILayout.EndScrollView();
    }

    private bool HasValidIncludeTexture()
    {
        foreach (var t in includeTextures) if (t != null) return true;
        return false;
    }

    private static string MakeProjectRelative(string absolutePath)
    {
        string proj = P.GetFullPath(Directory.GetParent(Application.dataPath).FullName);
        string abs = P.GetFullPath(absolutePath);
        if (abs.StartsWith(proj, StringComparison.OrdinalIgnoreCase))
        {
            string rel = abs.Substring(proj.Length).TrimStart(P.DirectorySeparatorChar, P.AltDirectorySeparatorChar);
            return rel.Replace(P.DirectorySeparatorChar, '/');
        }
        return absolutePath;
    }

    // === Генерация ===
    private void RunGenerate()
    {
        statusMessage = null;
        ReleaseResult();

        // Валидация Include: пустой массив или некорректные текстуры — ошибка.
        var validInclude = new List<Texture2D>();
        foreach (var t in includeTextures)
        {
            if (t == null)
            {
                SetStatus("Include Textures содержит пустой элемент. Удалите его или назначьте текстуру.", MessageType.Error);
                return;
            }
            validInclude.Add(t);
        }
        if (validInclude.Count == 0)
        {
            SetStatus("Include Textures пустой. Добавьте хотя бы одну корректную текстуру.", MessageType.Error);
            return;
        }

        // Валидация Exclude (пустой массив допустим — этап C пропускается).
        var validExclude = new List<Texture2D>();
        foreach (var t in excludeTextures)
        {
            if (t == null)
            {
                SetStatus("Exclude Textures содержит пустой элемент. Удалите его или назначьте текстуру.", MessageType.Error);
                return;
            }
            validExclude.Add(t);
        }

        byte thresholdAlpha = (byte)Mathf.RoundToInt(Mathf.Clamp01(alphaThresholdColor.a) * 255f);

        // Размер результата — только по первому массиву Include.
        int maxW = 0, maxH = 0;
        foreach (var t in validInclude)
        {
            if (t.width > maxW) maxW = t.width;
            if (t.height > maxH) maxH = t.height;
        }
        if (maxW <= 0 || maxH <= 0)
        {
            SetStatus("Не удалось определить размер результата по Include Textures.", MessageType.Error);
            return;
        }

        // Чтение пикселей Include.
        var includePixels = new List<Color32[]>();
        var includeSizes = new List<Vector2Int>();
        foreach (var t in validInclude)
        {
            if (!TryReadPixels(t, out Color32[] px))
            {
                SetStatus($"Не удалось прочитать текстуру «{t.name}». Включите Read/Write в импорт-настройках или проверьте файл на диске.", MessageType.Error);
                return;
            }
            includePixels.Add(px);
            includeSizes.Add(new Vector2Int(t.width, t.height));
        }

        // Чтение пикселей Exclude.
        var excludePixels = new List<Color32[]>();
        var excludeSizes = new List<Vector2Int>();
        foreach (var t in validExclude)
        {
            if (!TryReadPixels(t, out Color32[] px))
            {
                SetStatus($"Не удалось прочитать текстуру «{t.name}». Включите Read/Write в импорт-настройках или проверьте файл на диске.", MessageType.Error);
                return;
            }
            excludePixels.Add(px);
            excludeSizes.Add(new Vector2Int(t.width, t.height));
        }

        try
        {
            // === Этап A: пустая текстура, полностью прозрачная ===
            Color32[] result = new Color32[maxW * maxH];
            var transparent = new Color32(0, 0, 0, 0);
            for (int i = 0; i < result.Length; i++) result[i] = transparent;

            // === Этап B: пересечение первого массива (Include) ===
            int matched = ComputeIntersection(includePixels, includeSizes, maxW, maxH, thresholdAlpha, result);
            lastMatchedCount = matched;

            // === Этап C: пересечение второго массива (Exclude) и вычитание ===
            int excluded = 0;
            if (excludePixels.Count > 0)
            {
                Color32[] excludeMask = new Color32[maxW * maxH];
                for (int i = 0; i < excludeMask.Length; i++) excludeMask[i] = transparent;

                ComputeIntersection(excludePixels, excludeSizes, maxW, maxH, thresholdAlpha, excludeMask);

                // Удаление: пиксель результата совпадает с общим пикселем Exclude по RGBA — стираем.
                for (int i = 0; i < result.Length; i++)
                {
                    ref Color32 r = ref result[i];
                    Color32 e = excludeMask[i];
                    if (r.r == e.r && r.g == e.g && r.b == e.b && r.a == e.a)
                    {
                        r = transparent;
                        excluded++;
                    }
                }
            }
            lastExcludedCount = excluded;

            // === Итоговая текстура и предпросмотр ===
            resultTexture = new Texture2D(maxW, maxH, TextureFormat.RGBA32, false, true);
            resultTexture.SetPixels32(result);
            resultTexture.Apply(false, false);
            resultW = maxW;
            resultH = maxH;
            hasResult = true;

            // === Сохранение ===
            SaveResult(resultTexture);
        }
        finally
        {
            // Временные массивы освобождаются сборщиком; временные текстуры
            // уничтожаются внутри TryReadPixels. Явной очистки не требуется.
        }
    }

    /// <summary>
    /// Пересечение массива текстур. Пиксель попадает в выходной массив, если он
    /// присутствует во всех текстурах массива на одной координате и имеет одинаковое RGBA.
    /// При одной текстуре — все пиксели, прошедшие альфа-порог, без дополнительного сравнения.
    /// Координата за пределами текстуры считается прозрачной (не участвует).
    /// </summary>
    private static int ComputeIntersection(List<Color32[]> pixels, List<Vector2Int> sizes,
        int maxW, int maxH, byte thresholdAlpha, Color32[] output)
    {
        int count = pixels.Count;
        int matched = 0;

        // Одна текстура — без сравнения, только альфа-порог.
        if (count == 1)
        {
            var px = pixels[0];
            int w = sizes[0].x, h = sizes[0].y;
            int limitW = Math.Min(w, maxW), limitH = Math.Min(h, maxH);
            for (int y = 0; y < limitH; y++)
            {
                int src = y * w, dst = y * maxW;
                for (int x = 0; x < limitW; x++)
                {
                    Color32 c = px[src + x];
                    if (c.a > thresholdAlpha)
                    {
                        output[dst + x] = c;
                        matched++;
                    }
                }
            }
            return matched;
        }

        // Несколько текстур — точное совпадение RGBA во всех.
        for (int y = 0; y < maxH; y++)
        {
            for (int x = 0; x < maxW; x++)
            {
                Color32 first = default;
                bool hasFirst = false, allPresent = true, allMatch = true;

                for (int t = 0; t < count; t++)
                {
                    var px = pixels[t];
                    int w = sizes[t].x, h = sizes[t].y;
                    if (x >= w || y >= h) { allPresent = false; break; } // вне границ = прозрачный

                    Color32 c = px[y * w + x];
                    if (c.a <= thresholdAlpha) { allPresent = false; break; }

                    if (!hasFirst) { first = c; hasFirst = true; }
                    else if (c.r != first.r || c.g != first.g || c.b != first.b || c.a != first.a)
                    { allMatch = false; break; }
                }

                if (allPresent && allMatch)
                {
                    output[y * maxW + x] = first;
                    matched++;
                }
            }
        }
        return matched;
    }

    /// <summary>
    /// Чтение пикселей текстуры. Read/Write включён — читаем напрямую,
    /// иначе загружаем исходный файл с диска во временную текстуру
    /// (ассет и его импорт-настройки не изменяются).
    /// </summary>
    private static bool TryReadPixels(Texture2D t, out Color32[] pixels)
    {
        pixels = null;
        if (t == null) return false;

        if (t.isReadable) { pixels = t.GetPixels32(); return true; }

        string path = AssetDatabase.GetAssetPath(t);
        if (string.IsNullOrEmpty(path)) return false;
        string abs = P.GetFullPath(path);
        if (!File.Exists(abs)) return false;

        var tmp = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
        try
        {
            if (!tmp.LoadImage(File.ReadAllBytes(abs), false)) return false;
            pixels = tmp.GetPixels32();
            return true;
        }
        finally { UnityEngine.Object.DestroyImmediate(tmp); }
    }

    private void SaveResult(Texture2D tex)
    {
        if (string.IsNullOrEmpty(outputPath))
        {
            SetStatus("Output Path не указан.", MessageType.Error);
            return;
        }

        // Абсолютный путь из project-relative или абсолютного ввода.
        string absPath;
        if (outputPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) || outputPath.StartsWith("Assets\\", StringComparison.OrdinalIgnoreCase))
            absPath = P.GetFullPath(P.Combine(Application.dataPath, outputPath.Substring(7).Replace('/', P.DirectorySeparatorChar)));
        else
            absPath = P.GetFullPath(outputPath);

        // Подтверждение перезаписи существующего файла.
        if (File.Exists(absPath))
        {
            if (!EditorUtility.DisplayDialog(
                "Подтверждение перезаписи",
                $"Файл уже существует:\n{absPath}\n\nПерезаписать?",
                "Да", "Нет"))
            {
                SetStatus("Сохранение отменено — файл не перезаписан. Результат доступен в предпросмотре.", MessageType.Warning);
                return;
            }
        }

        // Создание папки назначения при необходимости.
        string dir = P.GetDirectoryName(absPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);

        try
        {
            // PNG с сохранением альфа-канала.
            byte[] png = tex.EncodeToPNG();
            File.WriteAllBytes(absPath, png);

            // Обновление AssetDatabase — текстура сразу появляется в Unity.
            bool insideAssets = absPath.StartsWith(P.GetFullPath(Application.dataPath), StringComparison.OrdinalIgnoreCase);
            if (insideAssets)
            {
                string relPath = MakeProjectRelative(absPath);
                AssetDatabase.ImportAsset(relPath, ImportAssetOptions.ForceUpdate);
            }
            AssetDatabase.Refresh();

            SetStatus($"Готово. Размер: {resultW} × {resultH}. Сохранено: {outputPath}", MessageType.Info);
        }
        catch (Exception ex)
        {
            SetStatus($"Ошибка сохранения: {ex.Message}", MessageType.Error);
        }
    }

    private void SetStatus(string message, MessageType type)
    {
        statusMessage = message;
        statusType = type;
        if (type == MessageType.Error) Debug.LogError($"[Texture Array Intersection] {message}");
        else if (type == MessageType.Warning) Debug.LogWarning($"[Texture Array Intersection] {message}");
        else Debug.Log($"[Texture Array Intersection] {message}");
        Repaint();
    }

    private void ReleaseResult()
    {
        if (resultTexture != null) { UnityEngine.Object.DestroyImmediate(resultTexture); resultTexture = null; }
        hasResult = false;
        lastMatchedCount = 0;
        lastExcludedCount = 0;
    }
}
