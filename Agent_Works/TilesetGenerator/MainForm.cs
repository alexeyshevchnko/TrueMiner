using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text;
using System.Text.Json;

namespace TilesetGenerator;

public class MainForm : Form
{
    List<GeneratorCore.FrameLayers> _frames = new();
    Dictionary<int, GeneratorCore.FrameOverride> _overrides = new();
    GeneratorCore.MaterialTemplate _tpl = new();
    Bitmap? _originalAtlas;
    string _atlasPath = "";
    Bitmap? _generatedAtlas;
    Bitmap? _selectedOriginal, _selectedGenerated;
    bool _updating = false;

    // controls
    ListBox _frameList = new();
    PictureBox _picOriginal = new();
    PictureBox _picGenerated = new();
    PictureBox _picAtlas = new();
    ComboBox _cmbPreset = new();
    ComboBox _cmbPreviewMode = new();
    NumericUpDown _numScale = new(), _numIntensity = new(), _numSeed = new(), _numOutlineThickness = new();
    CheckBox _chkOutline = new(), _chkDetails = new(), _chkLightEdge = new();
    Button _btnMatBase = new(), _btnMatLight = new(), _btnMatDark = new(), _btnOutline = new(), _btnDetA = new(), _btnDetB = new(), _btnLE = new();
    CheckBox _chkViewSil = new(), _chkViewOut = new(), _chkViewMat = new(), _chkViewDet = new(), _chkViewLE = new();
    CheckBox _chkOverride = new();
    CheckBox _chkOvOutline = new(), _chkOvDetails = new(), _chkOvLE = new();
    Button _btnOvOutlineColor = new(), _btnOvMatColor = new(), _btnOvReset = new();
    NumericUpDown _numOvSeedShift = new();
    Label _lblStatus = new();
    Label _lblFrameInfo = new();

    public static string FindAgentWorksRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
            if (dir.Name == "Agent_Works") return dir.FullName;
        dir = new DirectoryInfo(Environment.CurrentDirectory);
        for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
            if (dir.Name == "Agent_Works") return dir.FullName;
        return AppContext.BaseDirectory;
    }

    static string FindDataFile(string name)
    {
        foreach (var root in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory, FindAgentWorksRoot() })
        {
            var dir = new DirectoryInfo(root);
            for (int i = 0; i < 6 && dir != null; i++, dir = dir.Parent)
            {
                var p = Path.Combine(dir.FullName, "data", name);
                if (File.Exists(p)) return p;
            }
        }
        return "";
    }

    public MainForm()
    {
        Text = "Tileset Generator M1 — многослойная генерация Tiles_0";
        MinimumSize = new Size(1150, 720);
        Size = new Size(1200, 760);
        StartPosition = FormStartPosition.CenterScreen;
        BuildUi();
        Load += (_, _) => LoadAtlas(FindDataFile("tiles_0_dump.png"));
    }

    void BuildUi()
    {
        // ---- левая колонка: список кадров ----
        var left = new Panel { Dock = DockStyle.Left, Width = 300 };
        _frameList.Dock = DockStyle.Fill;
        _frameList.Font = new Font("Consolas", 9f);
        _frameList.IntegralHeight = false;
        _frameList.SelectedIndexChanged += (_, _) => OnFrameSelected();
        left.Controls.Add(_frameList);

        // ---- правая колонка: настройки ----
        var right = new Panel { Dock = DockStyle.Right, Width = 360, AutoScroll = true };
        int y = 8;
        void Add(Control c, int h = -1)
        {
            int height = h > 0 ? h : c.Height;
            c.SetBounds(12, y, 336, height);
            right.Controls.Add(c);
            y += height + 4;
        }
        void AddLbl(string text) { Add(new Label { Text = text, Font = new Font("Segoe UI", 9f, FontStyle.Bold), ForeColor = Color.FromArgb(60, 60, 90), AutoSize = false, Height = 18, TextAlign = ContentAlignment.MiddleLeft }, 20); }

        AddLbl("ПРЕСЕТ ОФОРМЛЕНИЯ");
        _cmbPreset.DropDownStyle = ComboBoxStyle.DropDownList;
        foreach (var p in GeneratorCore.DefaultPresets()) _cmbPreset.Items.Add(p.Name);
        _cmbPreset.SelectedIndexChanged += (_, _) => ApplyPreset();
        Add(_cmbPreset, 24);

        AddLbl("МАТЕРИАЛ (общий шаблон тайлсета)");
        Add(ColorRow("Материал: база", _btnMatBase, () => _tpl.MaterialBase, c => { _tpl.MaterialBase = c; RefreshAll(); }));
        Add(ColorRow("Материал: свет", _btnMatLight, () => _tpl.MaterialLight, c => { _tpl.MaterialLight = c; RefreshAll(); }));
        Add(ColorRow("Материал: тень", _btnMatDark, () => _tpl.MaterialDark, c => { _tpl.MaterialDark = c; RefreshAll(); }));
        Add(ColorRow("Обводка", _btnOutline, () => _tpl.OutlineColor, c => { _tpl.OutlineColor = c; RefreshAll(); }));
        Add(ColorRow("Детали A", _btnDetA, () => _tpl.DetailA, c => { _tpl.DetailA = c; RefreshAll(); }));
        Add(ColorRow("Детали B", _btnDetB, () => _tpl.DetailB, c => { _tpl.DetailB = c; RefreshAll(); }));
        Add(ColorRow("Свет (LightEdge)", _btnLE, () => _tpl.LightEdgeColor, c => { _tpl.LightEdgeColor = c; RefreshAll(); }));

        AddLbl("ФАКТУРА");
        Add(NumericRow("Масштаб фактуры (px):", _numScale, 2, 16, _tpl.TextureScale, v => { _tpl.TextureScale = (int)v; RefreshAll(); }));
        Add(NumericRow("Интенсивность (0-100):", _numIntensity, 0, 100, _tpl.Intensity, v => { _tpl.Intensity = (int)v; RefreshAll(); }));
        Add(NumericRow("Толщина обводки (1-3):", _numOutlineThickness, 1, 3, _tpl.OutlineThickness, v => { _tpl.OutlineThickness = (int)v; RefreshAll(); }));
        Add(NumericRow("Seed:", _numSeed, 0, 9999, _tpl.Seed, v => { _tpl.Seed = (int)v; RefreshAll(); }));

        AddLbl("СЛОИ В ГЕНЕРАЦИИ");
        Add(CheckRow("Обводка (Outline)", _chkOutline, _tpl.OutlineEnabled, v => { _tpl.OutlineEnabled = v; RefreshAll(); }));
        Add(CheckRow("Детали (Details)", _chkDetails, _tpl.DetailsEnabled, v => { _tpl.DetailsEnabled = v; RefreshAll(); }));
        Add(CheckRow("Свет (LightEdge)", _chkLightEdge, _tpl.LightEdgeEnabled, v => { _tpl.LightEdgeEnabled = v; RefreshAll(); }));

        AddLbl("СЛОИ В ПРЕВЬУ (раскраска масок)");
        Add(ViewRow("Silhouette", _chkViewSil, Color.FromArgb(120, 160, 255)));
        Add(ViewRow("Outline", _chkViewOut, Color.FromArgb(255, 80, 80)));
        Add(ViewRow("Material", _chkViewMat, Color.FromArgb(90, 220, 120)));
        Add(ViewRow("Details", _chkViewDet, Color.FromArgb(255, 220, 60)));
        Add(ViewRow("LightEdge", _chkViewLE, Color.FromArgb(255, 140, 255)));

        AddLbl("ИНДИВИДУАЛЬНЫЕ НАСТРОЙКИ КАДРА");
        _chkOverride.Text = "Переопределить выбранный кадр";
        _chkOverride.CheckedChanged += (_, _) => { UpdateOverrideFromUi(); RefreshAll(); };
        Add(_chkOverride, 22);
        Add(CheckRow("  Outline вкл.", _chkOvOutline, true, _ => UpdateOverrideFromUi()));
        Add(CheckRow("  Details вкл.", _chkOvDetails, true, _ => UpdateOverrideFromUi()));
        Add(CheckRow("  LightEdge вкл.", _chkOvLE, true, _ => UpdateOverrideFromUi()));
        Add(ColorRow("  Свой цвет обводки", _btnOvOutlineColor, () => _overrides.TryGetValue(SelIndex(), out var o) && o.UseOutlineColor ? o.OutlineColor : Color.Gray, c => { var o = GetOrAddOverride(); o.UseOutlineColor = true; o.OutlineColor = c; UpdateOverrideUiState(); RefreshAll(); }));
        Add(ColorRow("  Свой цвет материала", _btnOvMatColor, () => _overrides.TryGetValue(SelIndex(), out var o2) && o2.UseMaterialColor ? o2.MaterialColor : Color.Gray, c => { var o = GetOrAddOverride(); o.UseMaterialColor = true; o.MaterialColor = c; UpdateOverrideUiState(); RefreshAll(); }));
        Add(NumericRow("  Seed-сдвиг:", _numOvSeedShift, 0, 999, 0, _ => UpdateOverrideFromUi()));
        _btnOvReset.Text = "Сбросить переопределение кадра";
        _btnOvReset.Click += (_, _) => { _overrides.Remove(SelIndex()); UpdateOverrideUiState(); RefreshAll(); };
        Add(_btnOvReset, 26);

        AddLbl("ЭКСПОРТ И ПРОВЕРКА");
        Add(ActionButton("Экспорт текущего кадра (PNG)", ExportFrame));
        Add(ActionButton("Экспорт атласа текущего пресета", () => ExportAtlas(_tpl)));
        Add(ActionButton("Экспорт ВСЕХ 3 пресетов + отчёт", ExportAllPresets));
        Add(ActionButton("Самопроверка (183 кадра)", RunSelfTest));

        right.Controls.Add(_lblStatus = new Label { Text = "Готово." });
        // позиционируем статус вручную
        _lblStatus.SetBounds(12, y + 4, 336, 60);

        // ---- центр: превью ----
        var center = new Panel { Dock = DockStyle.Fill };
        var top = new Panel { Dock = DockStyle.Top, Height = 330 };
        var bottom = new Panel { Dock = DockStyle.Fill };

        _lblFrameInfo = new Label { Dock = DockStyle.Top, Height = 20, Font = new Font("Consolas", 9f, FontStyle.Bold), Text = "Кадр: —" };
        var previewPanel = new Panel { Dock = DockStyle.Fill };
        _picOriginal.SizeMode = PictureBoxSizeMode.Zoom;
        _picOriginal.BorderStyle = BorderStyle.FixedSingle;
        _picGenerated.SizeMode = PictureBoxSizeMode.Zoom;
        _picGenerated.BorderStyle = BorderStyle.FixedSingle;
        _picOriginal.SetBounds(8, 26, 240, 240);
        _picGenerated.SetBounds(256, 26, 240, 240);
        var modeLabel = new Label { Text = "Режим превью:" };
        modeLabel.SetBounds(8, 4, 90, 20);
        _cmbPreviewMode.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbPreviewMode.Items.AddRange(new object[] { "Результат генерации", "Раскраска слоёв", "Оригинал" });
        _cmbPreviewMode.SelectedIndex = 0;
        _cmbPreviewMode.SelectedIndexChanged += (_, _) => UpdateFramePreview();
        _cmbPreviewMode.SetBounds(760, 10, 170, 24);
        previewPanel.Controls.AddRange(new Control[] { _picOriginal, _picGenerated, modeLabel, _cmbPreviewMode });
        top.Controls.Add(_lblFrameInfo);
        top.Controls.Add(previewPanel);
        _lblFrameInfo.BringToFront();

        _picAtlas.BorderStyle = BorderStyle.FixedSingle;
        _picAtlas.SizeMode = PictureBoxSizeMode.Zoom;
        _picAtlas.Dock = DockStyle.Fill;
        _picAtlas.Cursor = Cursors.Cross;
        _picAtlas.MouseClick += PicAtlas_Click;
        bottom.Controls.Add(_picAtlas);
        var atlasLabel = new Label { Dock = DockStyle.Top, Height = 18, Text = "Атлас (клик по кадру — выбрать):", Font = new Font("Segoe UI", 9f) };
        bottom.Controls.Add(atlasLabel);
        atlasLabel.BringToFront();

        center.Controls.Add(bottom);
        center.Controls.Add(top);

        Controls.Add(center);
        Controls.Add(right);
        Controls.Add(left);
    }

    // helpers for control rows
    Control ColorRow(string label, Button btn, Func<Color> get, Action<Color> set)
    {
        var p = new Panel { Height = 26 };
        var l = new Label { Text = label, AutoSize = true, Left = 0, Top = 4 };
        btn.Width = 60; btn.Height = 22; btn.Left = 200; btn.Top = 2;
        btn.FlatStyle = FlatStyle.Flat;
        btn.BackColor = get();
        btn.Click += (_, _) =>
        {
            using var dlg = new ColorDialog { Color = get(), FullOpen = true };
            if (dlg.ShowDialog(this) == DialogResult.OK) { set(dlg.Color); btn.BackColor = dlg.Color; }
        };
        p.Controls.Add(l); p.Controls.Add(btn);
        return p;
    }

    Control NumericRow(string label, NumericUpDown num, int min, int max, int val, Action<decimal> onChanged)
    {
        var p = new Panel { Height = 28 };
        var l = new Label { Text = label, AutoSize = true, Left = 0, Top = 6 };
        num.Minimum = min; num.Maximum = max; num.Value = val;
        num.Left = 240; num.Top = 4; num.Width = 80;
        num.ValueChanged += (_, _) => { if (!_updating) onChanged(num.Value); };
        p.Controls.Add(l); p.Controls.Add(num);
        return p;
    }

    Control CheckRow(string label, CheckBox chk, bool val, Action<bool> onChanged)
    {
        var p = new Panel { Height = 24 };
        chk.Text = label; chk.Checked = val; chk.Left = 8; chk.Top = 2; chk.Width = 300;
        chk.CheckedChanged += (_, _) => { if (!_updating) onChanged(chk.Checked); };
        p.Controls.Add(chk);
        return p;
    }

    Control ViewRow(string label, CheckBox chk, Color color)
    {
        var p = new Panel { Height = 24 };
        chk.Text = label; chk.Checked = false; chk.Left = 8; chk.Top = 2; chk.Width = 240;
        chk.ForeColor = Color.FromArgb(255, Math.Max(0, color.R - 60), Math.Max(0, color.G - 60), Math.Max(0, color.B - 60));
        chk.CheckedChanged += (_, _) => UpdateFramePreview();
        p.Controls.Add(chk);
        return p;
    }

    Control ActionButton(string text, Action onClick)
    {
        var b = new Button { Text = text, Width = 336, Height = 28, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(6, 0, 0, 0) };
        b.Click += (_, _) => onClick();
        return b;
    }

    int SelIndex() => _frameList.SelectedIndex >= 0 ? ((GeneratorCore.FrameLayers)_frameList.SelectedItem!).Index : -1;
    GeneratorCore.FrameOverride GetOrAddOverride()
    {
        int i = SelIndex();
        if (!_overrides.TryGetValue(i, out var o)) { o = new GeneratorCore.FrameOverride(); _overrides[i] = o; }
        return o;
    }

    void ApplyPreset()
    {
        var presets = GeneratorCore.DefaultPresets();
        if (_cmbPreset.SelectedIndex < 0) return;
        _updating = true;
        _tpl = presets[_cmbPreset.SelectedIndex].Clone();
        _numScale.Value = _tpl.TextureScale;
        _numIntensity.Value = _tpl.Intensity;
        _numOutlineThickness.Value = _tpl.OutlineThickness;
        _numSeed.Value = _tpl.Seed;
        _chkOutline.Checked = _tpl.OutlineEnabled;
        _chkDetails.Checked = _tpl.DetailsEnabled;
        _chkLightEdge.Checked = _tpl.LightEdgeEnabled;
        _btnMatBase.BackColor = _tpl.MaterialBase;
        _btnMatLight.BackColor = _tpl.MaterialLight;
        _btnMatDark.BackColor = _tpl.MaterialDark;
        _btnOutline.BackColor = _tpl.OutlineColor;
        _btnDetA.BackColor = _tpl.DetailA;
        _btnDetB.BackColor = _tpl.DetailB;
        _btnLE.BackColor = _tpl.LightEdgeColor;
        _updating = false;
        RefreshAll();
    }

    void UpdateOverrideFromUi()
    {
        if (_updating) return;
        int i = SelIndex();
        if (i < 0) return;
        if (!_chkOverride.Checked) { _overrides.Remove(i); return; }
        var o = GetOrAddOverride();
        o.OutlineEnabled = _chkOvOutline.Checked;
        o.DetailsEnabled = _chkOvDetails.Checked;
        o.LightEdgeEnabled = _chkOvLE.Checked;
        o.SeedShift = (int)_numOvSeedShift.Value;
    }

    void UpdateOverrideUiState()
    {
        _updating = true;
        try
        {
            bool has = _overrides.TryGetValue(SelIndex(), out var o) && o != null && !o.IsEmpty;
            _chkOverride.Checked = has;
            if (has && o != null)
            {
                _chkOvOutline.Checked = o.OutlineEnabled ?? true;
                _chkOvDetails.Checked = o.DetailsEnabled ?? true;
                _chkOvLE.Checked = o.LightEdgeEnabled ?? true;
                _numOvSeedShift.Value = o.SeedShift;
            }
        }
        finally { _updating = false; }
    }

    void LoadAtlas(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            MessageBox.Show(this, "Не найден data/tiles_0_dump.png рядом с программой.\nУкажите файл вручную.", "Файл не найден", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        _atlasPath = path;
        _frames = GeneratorCore.LoadAtlas(path);
        _originalAtlas = new Bitmap(path);
        _frameList.BeginUpdate();
        _frameList.Items.Clear();
        foreach (var f in _frames) _frameList.Items.Add(f);
        _frameList.EndUpdate();
        if (_frameList.Items.Count > 0) _frameList.SelectedIndex = 0;
        _cmbPreset.SelectedIndex = 0; // применит пресет и RefreshAll
        _lblStatus.Text = $"Загружено кадров: {_frames.Count} из {_atlasPath}";
    }

    void RefreshAll()
    {
        if (_frames.Count == 0) return;
        var old = _generatedAtlas;
        _generatedAtlas = GeneratorCore.RenderAtlas(_frames, _tpl, _overrides);
        old?.Dispose();
        _picAtlas.Image = _generatedAtlas;
        UpdateFramePreview();
        _lblStatus.Text = $"Пресет: {_tpl.Name} | кадров: {_frames.Count} | переопределений: {_overrides.Count}";
    }

    void OnFrameSelected()
    {
        int i = SelIndex();
        if (i < 0) return;
        var f = _frames.First(x => x.Index == i);
        _lblFrameInfo.Text = $"Кадр {f.Index}  (frameX={f.FrameX}, frameY={f.FrameY})  роль: {f.Role}  слои: sil={f.SilhouettePx} out={f.OutlinePx} mat={f.MaterialPx} det={f.DetailsPx} le={f.LightEdgePx}";
        var old = _selectedOriginal;
        // вырезаем оригинал из исходного атласа
        _selectedOriginal = new Bitmap(GeneratorCore.FrameSize, GeneratorCore.FrameSize, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(_selectedOriginal))
            g.DrawImage(_originalAtlas!, new Rectangle(0, 0, 16, 16), new Rectangle(f.FrameX, f.FrameY, 16, 16), GraphicsUnit.Pixel);
        old?.Dispose();
        _picOriginal.Image = _selectedOriginal;
        UpdateOverrideUiState();
        UpdateFramePreview();
    }

    void UpdateFramePreview()
    {
        int i = SelIndex();
        if (i < 0 || _frames.Count == 0) return;
        var f = _frames.First(x => x.Index == i);
        var old = _selectedGenerated;
        if (_cmbPreviewMode.SelectedIndex == 2)
        {
            _picGenerated.Image = _selectedOriginal;
            old?.Dispose();
            return;
        }
        if (_cmbPreviewMode.SelectedIndex == 1)
        {
            // раскраска слоёв извлечённых масок
            _selectedGenerated = new Bitmap(16, 16, PixelFormat.Format32bppArgb);
            for (int y = 0; y < 16; y++)
                for (int x = 0; x < 16; x++)
                {
                    Color c = Color.Transparent;
                    if (_chkViewSil.Checked && f.Silhouette[x, y]) c = Color.FromArgb(120, 160, 255);
                    if (_chkViewOut.Checked && f.Outline[x, y]) c = Color.FromArgb(255, 80, 80);
                    if (_chkViewMat.Checked && f.Material[x, y]) c = Color.FromArgb(90, 220, 120);
                    if (_chkViewDet.Checked && f.Details[x, y]) c = Color.FromArgb(255, 220, 60);
                    if (_chkViewLE.Checked && f.LightEdge[x, y]) c = Color.FromArgb(255, 140, 255);
                    _selectedGenerated.SetPixel(x, y, c);
                }
        }
        else
        {
            _overrides.TryGetValue(f.Index, out var ov);
            _selectedGenerated = GeneratorCore.RenderFrame(f, _tpl, ov);
        }
        _picGenerated.Image = _selectedGenerated;
        old?.Dispose();
    }

    void PicAtlas_Click(object? sender, MouseEventArgs e)
    {
        if (_generatedAtlas == null || _picAtlas.Image == null) return;
        // переводим координаты клика в координаты атласа (SizeMode.Zoom)
        double scale = Math.Min((double)_picAtlas.Width / _generatedAtlas.Width, (double)_picAtlas.Height / _generatedAtlas.Height);
        int drawnW = (int)(_generatedAtlas.Width * scale), drawnH = (int)(_generatedAtlas.Height * scale);
        int offX = (_picAtlas.Width - drawnW) / 2, offY = (_picAtlas.Height - drawnH) / 2;
        int ax = (int)((e.X - offX) / scale), ay = (int)((e.Y - offY) / scale);
        if (ax < 0 || ay < 0 || ax >= _generatedAtlas.Width || ay >= _generatedAtlas.Height) return;
        int col = Math.Min(ax / GeneratorCore.Stride, 15), row = Math.Min(ay / GeneratorCore.Stride, 14);
        var f = _frames.FirstOrDefault(x => x.Col == col && x.Row == row);
        if (f == null) { _lblStatus.Text = $"Ячейка ({col},{row}) пуста."; return; }
        _frameList.SelectedIndex = _frameList.Items.IndexOf(f);
    }

    // ---------------- Экспорт ----------------
    string ReportDir()
    {
        var root = FindAgentWorksRoot();
        return Path.Combine(root, "Tileset_Generator_Work", "M1");
    }

    void ExportFrame()
    {
        int i = SelIndex();
        if (i < 0 || _generatedAtlas == null) return;
        var f = _frames.First(x => x.Index == i);
        using var sfd = new SaveFileDialog { Filter = "PNG|*.png", FileName = $"frame_{f.Index:D3}.png", InitialDirectory = ReportDir() };
        if (sfd.ShowDialog(this) == DialogResult.OK)
        {
            _overrides.TryGetValue(f.Index, out var ov);
            using var bmp = GeneratorCore.RenderFrame(f, _tpl, ov);
            bmp.Save(sfd.FileName, ImageFormat.Png);
            _lblStatus.Text = "Кадр сохранён: " + sfd.FileName;
        }
    }

    void ExportAtlas(GeneratorCore.MaterialTemplate tpl)
    {
        if (_frames.Count == 0) return;
        var dir = ReportDir();
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, $"Atlas_{MakeSafe(tpl.Name)}.png");
        using var atlas = GeneratorCore.RenderAtlas(_frames, tpl, _overrides);
        atlas.Save(file, ImageFormat.Png);
        _lblStatus.Text = "Атлас сохранён: " + file;
        MessageBox.Show(this, "Атлас сохранён:\n" + file, "Экспорт", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    static string MakeSafe(string s)
    {
        var sb = new StringBuilder();
        foreach (var ch in s) sb.Append(char.IsLetterOrDigit(ch) ? ch : '_');
        return sb.ToString();
    }

    void ExportAllPresets()
    {
        var dir = ReportDir();
        Directory.CreateDirectory(dir);
        var log = new StringBuilder();
        foreach (var tpl in GeneratorCore.DefaultPresets())
        {
            string file = Path.Combine(dir, $"Atlas_{tpl.Seed}_{tpl.Style}.png");
            using var atlas = GeneratorCore.RenderAtlas(_frames, tpl, _overrides);
            atlas.Save(file, ImageFormat.Png);
            var check = SelfCheck(atlas);
            log.AppendLine($"{tpl.Name}: {file}");
            log.AppendLine($"   геометрия: {check.GeometryMismatch} несовп. пикселей; оригинальные цвета: {check.OriginalColorHits}; размер: {atlas.Width}x{atlas.Height}");
        }
        System.IO.File.WriteAllText(Path.Combine(dir, "export_log.txt"), log.ToString());
        _lblStatus.Text = "3 пресета экспортированы в " + dir;
        MessageBox.Show(this, log.ToString(), "Экспорт 3 пресетов", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    // ---------------- Самопроверка ----------------
    (int GeometryMismatch, int OriginalColorHits, int TransparencyMismatch, int ExportMismatch) SelfCheck(Bitmap generatedAtlas)
    {
        // 1) геометрия и прозрачность: alpha>0 <=> silhouette
        int geomMismatch = 0;
        foreach (var f in _frames)
            for (int y = 0; y < 16; y++)
                for (int x = 0; x < 16; x++)
                {
                    var c = generatedAtlas.GetPixel(f.FrameX + x, f.FrameY + y);
                    bool genOpaque = c.A > 0;
                    if (genOpaque != f.Silhouette[x, y]) geomMismatch++;
                }
        // 2) оригинальные цвета
        var origColors = new HashSet<int>();
        if (_originalAtlas != null)
            for (int y = 0; y < _originalAtlas.Height; y++)
                for (int x = 0; x < _originalAtlas.Width; x++)
                {
                    var c = _originalAtlas.GetPixel(x, y);
                    if (c.A > 8) origColors.Add(c.R << 16 | c.G << 8 | c.B);
                }
        int colorHits = 0;
        for (int y = 0; y < generatedAtlas.Height; y++)
            for (int x = 0; x < generatedAtlas.Width; x++)
            {
                var c = generatedAtlas.GetPixel(x, y);
                if (c.A > 8 && origColors.Contains(c.R << 16 | c.G << 8 | c.B)) colorHits++;
            }
        // 3) экспорт-перезагрузка
        string tmp = Path.Combine(Path.GetTempPath(), "tg_check_" + Guid.NewGuid().ToString("N") + ".png");
        generatedAtlas.Save(tmp, ImageFormat.Png);
        int exportMismatch = 0;
        using (var reloaded = new Bitmap(tmp))
            for (int y = 0; y < generatedAtlas.Height; y++)
                for (int x = 0; x < generatedAtlas.Width; x++)
                    if (generatedAtlas.GetPixel(x, y) != reloaded.GetPixel(x, y)) exportMismatch++;
        File.Delete(tmp);
        return (geomMismatch, colorHits, 0, exportMismatch);
    }

    void RunSelfTest()
    {
        if (_generatedAtlas == null) return;
        var r = SelfCheck(_generatedAtlas);
        string msg = $"Проверка текущего пресета:\n" +
                     $"Геометрия силуэтов (183 кадра): несовпадений {r.GeometryMismatch}\n" +
                     $"Оригинальные цвета Terraria: использовано {r.OriginalColorHits} пикселей\n" +
                     $"Экспорт/перезагрузка PNG: расхождений {r.ExportMismatch}";
        _lblStatus.Text = msg.Replace('\n', ' ');
        MessageBox.Show(this, msg, "Самопроверка", MessageBoxButtons.OK,
            r.GeometryMismatch == 0 && r.OriginalColorHits == 0 && r.ExportMismatch == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _originalAtlas?.Dispose();
        _generatedAtlas?.Dispose();
        base.OnFormClosed(e);
    }
}
