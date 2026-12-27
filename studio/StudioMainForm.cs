using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Kards.Ui.OrcxBridge;

namespace OrC.Studio;

/// <summary>
/// OpenEngine 版 DIY Studio 骨架（WinForms 深色桌面工作台）。
/// 文档唯一真源 = 编辑器中的 JSON 文本；表单视图与结构视图都通过 OrcxDiyDocument 非破坏读写。
/// </summary>
public sealed partial class StudioMainForm : Form
{
    private static readonly Color Bg = Color.FromArgb(24, 29, 34);
    private static readonly Color PanelBg = Color.FromArgb(35, 42, 49);
    private static readonly Color EditorBg = Color.FromArgb(21, 25, 30);
    private static readonly Color Fg = Color.FromArgb(232, 226, 208);
    private static readonly Color Gold = Color.FromArgb(246, 187, 79);
    private static readonly Color Dim = Color.FromArgb(165, 175, 165);

    private readonly OrcxV5ContentService _service;
    private readonly string? _initialProjectDir;
    private readonly string? _initialFile;

    private OrcxProjectInfo? _currentProject;
    private string? _currentFilePath;
    private bool _dirty;
    private bool _loading;
    private readonly List<OrcxSourceFileItem> _sourceItems = new();
    private readonly List<OrcxActionInfo> _actions = new();

    private readonly StudioCombo _sourceBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };

    private readonly Label _projectLabel = new() { Dock = DockStyle.Top, Height = 44, ForeColor = Gold, Padding = new Padding(4) };
    private readonly RichTextBox _editor = new()
    {
        Dock = DockStyle.Fill, Font = new Font("Consolas", 10f), WordWrap = false, AcceptsTab = true,
        BackColor = EditorBg, ForeColor = Fg, ScrollBars = RichTextBoxScrollBars.Both, DetectUrls = false,
    };
    private readonly ListBox _errorList = new() { Dock = DockStyle.Bottom, Height = 104 };
    private readonly Label _statusLabel = new() { Dock = DockStyle.Bottom, Height = 26, ForeColor = Gold, Padding = new Padding(6, 5, 0, 0) };
    private readonly StudioTabs _centerTabs = new() { Dock = DockStyle.Fill };

    // 表单控件
    private readonly Dictionary<string, Control> _formFields = new();
    private readonly TextBox _formBody = new() { Multiline = true, Dock = DockStyle.Fill, Font = new Font("Consolas", 10f) };
    private readonly TextBox _structureBox = new()
    {
        Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Both, WordWrap = false,
        Font = new Font("Consolas", 9.5f), BackColor = EditorBg, ForeColor = Fg,
    };

    // 右栏目录
    private readonly TextBox _actionFilter = new() { Dock = DockStyle.Top };
    private readonly ListBox _actionList = new() { Dock = DockStyle.Fill };
    private readonly ListBox _triggerList = new() { Dock = DockStyle.Fill };

    private static readonly Icon EngineIcon = new(
        typeof(StudioMainForm).Assembly.GetManifestResourceStream("OpenEngine.ico")!, 32, 32);

    public StudioMainForm(string? initialProjectDir = null, string? initialFile = null)
    {
        Icon = EngineIcon;
        _initialProjectDir = initialProjectDir;
        _initialFile = initialFile;
        var basePack = OrcxV5ContentService.ResolveBasePackRoot();
        _service = new OrcxV5ContentService(basePack);

        Text = "OrC DIY Studio — OpenEngine 创作工作台（代码 · 表单 · 结构）";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(1180, 740);
        Size = new Size(1440, 880);
        BackColor = Bg;
        ForeColor = Fg;

        Font=new Font("Microsoft YaHei UI",9.25f);
        BuildLayout();
        StyleInputs(Controls);
        ApplyTheme(Controls);
        ConnectViews();
        SetupIdeFeatures();

        _editor.TextChanged += (_, _) => { if (!_loading && !_highlighting) { _dirty = true; UpdateTitle(); } };
        _editor.SelectionChanged += (_, _) =>
        {
            if (_loading || _highlighting || !_editor.Visible) { return; }
            var line = _editor.GetLineFromCharIndex(_editor.SelectionStart) + 1;
            _statusLabel.Text = $"行 {line}  |  {(_currentFilePath is null ? "未打开文件" : Path.GetFileName(_currentFilePath))}  |  {(_dirty ? "未保存" : "已同步")}";

        };
        _errorList.DoubleClick += (_, _) => JumpFromSelectedError();
        _actionList.DoubleClick += (_, _) => InsertSelectedAction();
        _triggerList.DoubleClick += (_, _) => CopySelectedTrigger();

        Shown += async (_, _) => await (startup=InitializeWorkspaceAsync());
        FormClosing += (_, e) =>
        {
            if ((_dirty || drafts.Count>0) && MessageBox.Show(this, "存在未保存标签页，确定放弃所有修改并退出吗？", "未保存修改", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                e.Cancel = true;
            }
        };
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(root);

        root.Controls.Add(CommandBar(),0,0);

        // 三栏主体：TableLayoutPanel 固定左右列宽，避免 WinForms SplitContainer 初始化宽度陷阱
        columns = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, BackColor = Bg, Margin = new Padding(0) };
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 306));
        root.Controls.Add(columns, 0, 1);

        var leftTop = new Panel { Dock = DockStyle.Top, Height = 74, BackColor = Bg };
        var sourceTitle = new Label { Text = "  资源库", Dock = DockStyle.Top, Height = 36, ForeColor = Accent,TextAlign=ContentAlignment.MiddleLeft };
        _sourceBox.Width = 250;
        _sourceBox.Top = 28;
        leftTop.Controls.Add(_sourceBox);
        leftTop.Controls.Add(sourceTitle);
        var leftPanel = new Panel { Dock = DockStyle.Fill,Padding=new Padding(10),BackColor=EditorBg };
        leftPanel.Controls.Add(tree);
        leftPanel.Controls.Add(_projectLabel);
        leftPanel.Controls.Add(leftTop);
        columns.Controls.Add(leftPanel, 0, 0);

        _sourceBox.SelectedIndexChanged += (_, _) => SafeRun(RefreshFileList);
        // 中栏：代码 / 表单 / 结构 三视图
        _centerTabs.TabPages.Add(BuildCodeTab());
        _centerTabs.TabPages.Add(BuildFormTab());
        _centerTabs.TabPages.Add(BuildGraph());
        _centerTabs.TabPages.Add(BuildStructureTab());
        _centerTabs.SelectedIndexChanged += (_, _) =>
        {
            if (_centerTabs.SelectedIndex == 1) { LoadFormFromCode(); }
            else if (_centerTabs.SelectedIndex == 2) { LoadGraph(0); }
            else if (_centerTabs.SelectedIndex == 3) { RefreshStructurePreview(); }
        };
        var workspace=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty};
        workspace.Controls.Add(_centerTabs);workspace.Controls.Add(docBar);
        columns.Controls.Add(workspace, 1, 0);

        // 右栏：动作目录与触发时机
        var rightTabs = new StudioTabs { Dock = DockStyle.Fill };
        rightTabs.TabPages.Add(BuildPreview());
        var actTab = new TabPage("动作目录") { BackColor = Bg };
        actTab.Controls.Add(_actionList);
        actTab.Controls.Add(_actionFilter);
        _actionFilter.PlaceholderText = "搜索动作中文名 / op…";
        _actionFilter.TextChanged += (_, _) => RenderActionList();
        rightTabs.TabPages.Add(actTab);
        var trigTab = new TabPage("触发时机") { BackColor = Bg };
        trigTab.Controls.Add(_triggerList);
        rightTabs.TabPages.Add(trigTab);
        var side=new Panel{Dock=DockStyle.Fill};
        side.Controls.Add(rightTabs);side.Controls.Add(inspector);
        columns.Controls.Add(side,2,0);
        SetupWorkspace();

        // 触发时机初始化（静态目录）
        _triggerList.DataSource = OrcxV5ContentService.GetTriggerCatalog().ToList();
        _triggerList.DisplayMember = "Value";
        _triggerList.DrawMode = DrawMode.OwnerDrawFixed;
        _triggerList.ItemHeight = 28;
        _triggerList.DrawItem += (_, e) =>
        {
            if (e.Index < 0 || e.Index >= _triggerList.Items.Count) { return; }
            e.DrawBackground();
            var t = (OrcxTriggerInfo)_triggerList.Items[e.Index];
            using var b = new SolidBrush(e.State.HasFlag(DrawItemState.Selected) ? Color.FromArgb(60, 80, 66) : EditorBg);
            e.Graphics.FillRectangle(b, e.Bounds);
            TextRenderer.DrawText(e.Graphics, $"{t.Value}  {t.Label}", Font, e.Bounds, Fg, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
        };

        // Ctrl+S 保存
        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.S) { e.SuppressKeyPress = true; SafeRun(SaveCurrent); }
        };
    }

    private TabPage BuildCodeTab()
    {
        var tab = new TabPage("源码") { BackColor = Bg };
        var hint = new Label
        {
            Dock = DockStyle.Top, Height = 24, ForeColor = Dim, Padding = new Padding(8, 5, 0, 0),
            Text = "IDE：Ctrl+Space 补全 · Tab 接受 / 占位符跳转 · Ctrl+F 查找替换 · Ctrl+/ 切换注释 · Ctrl+S 保存",
        };
        var p = new Panel { Dock = DockStyle.Fill };
        _codePanel = p;
        p.Controls.Add(_editor);
        p.Controls.Add(_errorList);
        p.Controls.Add(_completionList);
        Controls.Add(_statusLabel);
        _statusLabel.BringToFront();
        tab.Controls.Add(p);
        tab.Controls.Add(hint);
        return tab;
    }

    private TabPage BuildFormTab()
    {
        var tab = new TabPage("属性") { BackColor = Bg };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 6, Padding = new Padding(10) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 106));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        for (var r = 0; r < 6; r++) { layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / 6f)); }

        (string Key, string Label, string[]? Choices)[] specs =
        [
            ("name", "卡名", null), ("type", "类型", new[] { "unit", "order", "counter" }),
            ("cost", "部署费用", null), ("opCost", "行动费", null),
            ("attack", "攻击力", null), ("defense", "防御力", null),
            ("faction", "阵营", null), ("rarity", "稀有度", new[] { "Standard", "Limited", "Special", "Elite" }),
            ("unitTypes", "兵种(逗号分隔)", null), ("keywords", "词条(逗号分隔)", null),
            ("text", "卡面文本", null), ("flavor", "背景 flavor", null),
        ];
        for (var i = 0; i < specs.Length; i++)
        {
            var (key, label, choices) = specs[i];
            var col = (i % 2) * 2;
            var row = i / 2;
            var lbl = new Label { Text = label, Padding=new Padding(0,10,0,0),Dock = DockStyle.Fill, TextAlign = ContentAlignment.TopLeft, ForeColor = Dim };
            Control input = choices is null
                ? new TextBox { Dock = DockStyle.Fill }
                : new StudioCombo { Dock = DockStyle.Fill, DropDownStyle = choices[0] is "unit" or "Standard" ? ComboBoxStyle.DropDownList : ComboBoxStyle.DropDown };
            if (input is ComboBox cb) { cb.Items.AddRange(choices!); }
            layout.Controls.Add(lbl, col, row);
            var field=new Panel{Dock=DockStyle.Top,Height=40,Padding=new Padding(8,7,8,4),BackColor=EditorBg};
            field.Controls.Add(input);
            layout.Controls.Add(field,col+1,row);
            _formFields[key] = input;
        }

        var bodyPanel = new Panel { Dock = DockStyle.Bottom, Height = 140, BackColor = Bg, Padding = new Padding(8) };
        var bodyLbl = new Label { Text = "首个效果方法体（新版 Orc 语句，如 Std.Damage(target: enemyHq, amount: 2)）：", Dock = DockStyle.Top, Height = 30, ForeColor = Gold };
        _formBody.BackColor = EditorBg;
        _formBody.ForeColor = Fg;
        bodyPanel.Controls.Add(_formBody);
        bodyPanel.Controls.Add(bodyLbl);

        var applyBtn = new CommandButton { Text = "把表单无损应用回代码视图（保留注释/其它方法/未知字段）", Dock = DockStyle.Bottom, Height = 42, BackColor = Color.FromArgb(47, 66, 72), ForeColor = Fg, FlatStyle = FlatStyle.Flat };
        applyBtn.Text="应用并查看源码";
        applyBtn.Click += (_, _) => SafeRun(ApplyFormToCode);

        tab.Controls.Add(layout);
        tab.Controls.Add(bodyPanel);
        tab.Controls.Add(applyBtn);
        return tab;
    }

    private TabPage BuildStructureTab()
    {
        var tab = new TabPage("结构") { BackColor = Bg };
        var note = new Label
        {
            Dock = DockStyle.Top, Height = 46, ForeColor = Gold, Padding = new Padding(8, 8, 8, 0),
            Text = "结构预览：新版 Orc 源码直接显示字段、触发方法与节点图对应的 Orc 代码；旧 JSON .orcard 仍可查看结构树。",
        };
        tab.Controls.Add(_structureBox);
        tab.Controls.Add(note);
        return tab;
    }

    private void StyleInputs(Control.ControlCollection controls)
    {
        foreach (Control c in controls)
        {
            switch (c)
            {
                case TextBox tb: tb.BackColor = EditorBg; tb.ForeColor = Fg; break;
                case ComboBox cb: cb.BackColor = PanelBg; cb.ForeColor = Fg; break;
                case ListBox lb: lb.BackColor = EditorBg; lb.ForeColor = Fg; break;
            }
            if (c.Controls.Count > 0) { StyleInputs(c.Controls); }
        }
    }

    /// <summary>仅自检使用：创建隐藏窗口句柄并执行来源初始化与布局，不 Show 任何可见窗口。</summary>
    public void SmokeInitialize()
    {
        _ = Handle;
        InitializeSources();
        RefreshActionCatalog();
        OpenInitialFile();
        PerformLayout();
        VerifyIdeSmoke();
    }

    private void InitializeSources()
    {
        if (!string.IsNullOrWhiteSpace(_initialProjectDir) && Directory.Exists(_initialProjectDir))
        {
            try { _currentProject = _service.OpenProject(_initialProjectDir!); } catch (Exception ex) { Warn("打开初始工程失败", ex); }
        }
        RefreshSourceSelector();
    }
    private void OpenInitialFile()
    {
        if (!string.IsNullOrWhiteSpace(_initialFile) && File.Exists(_initialFile)) { OpenFile(_initialFile!); }
    }

    private void RefreshSourceSelector()
    {
        _loading = true;
        try
        {
            _sourceBox.Items.Clear();
            _sourceBox.Items.Add("我的散卡");
            foreach (var p in _service.ListProjects()) { _sourceBox.Items.Add(new SourceEntry("工程", p)); }
            foreach (var pack in _service.ListInstalledPacks())
            {
                var dir = Directory.EnumerateDirectories(_service.InstalledPacksDir).FirstOrDefault(d => Path.GetFileName(d).Equals(pack, StringComparison.OrdinalIgnoreCase));
                if (dir is not null) { _sourceBox.Items.Add(new SourceEntry("已装卡包", dir)); }
            }
            _sourceBox.Items.Add("官方卡模板（只读）");
            var target = 0;
            if (_currentProject is not null)
            {
                for (var i = 0; i < _sourceBox.Items.Count; i++)
                {
                    if (_sourceBox.Items[i] is SourceEntry { Project: { } p } && p.RootPath.Equals(_currentProject.RootPath, StringComparison.OrdinalIgnoreCase)) { target = i; break; }
                }
            }
            _sourceBox.SelectedIndex = target;
        }
        finally { _loading = false; }
        RefreshFileList();
    }

    private void RefreshFileList()
    {
        if (_sourceBox.SelectedItem is null) { return; }
        _loading = true;
        try
        {
            _sourceItems.Clear();

            var sel = _sourceBox.SelectedItem;
            if (sel is string s && s == "我的散卡")
            {
                _currentProject = null;
                AddItems(_service.ListSourceFiles(_service.UserCardsDir));
                _projectLabel.Text = "来源：我的散卡（" + _service.UserCardsDir + "）";
            }
            else if (sel is SourceEntry { Kind: "工程" } se && se.Project is { } proj)
            {
                _currentProject = proj;
                AddItems(_service.ListSourceFiles(proj.RootPath));
                _projectLabel.Text = $"工程：{proj.Name} v{proj.Version}  [{(proj.Enabled ? "已启用" : "已停用")}]  {proj.Id}";
            }
            else if (sel is SourceEntry { Kind: "已装卡包" } pe && pe.PackDir is { } pd)
            {
                _currentProject = null;
                AddItems(_service.ListSourceFiles(pd));
                _projectLabel.Text = "已安装卡包（只读，可复制到工程）：" + pd;
            }
            else
            {
                _currentProject = null;
                foreach (var f in _service.ListBaseOrcardFiles().OrderBy(x => x, StringComparer.Ordinal))
                {
                    var item = new OrcxSourceFileItem(Path.GetFileName(f), f, "orcard", "官方");
                    _sourceItems.Add(item);

                }
                _projectLabel.Text = "官方卡模板（只读；可用代码另存或复制到工程后改）";
            }
        }
        finally { _loading = false; RebuildTree(); }
    }

    private void AddItems(IReadOnlyList<OrcxSourceFileItem> items)
    {
        foreach (var item in items.OrderBy(i => i.RelativePath, StringComparer.Ordinal))
        {
            _sourceItems.Add(item);

        }
    }

    private sealed record SourceEntry(string Kind, object Payload)
    {
        public OrcxProjectInfo? Project => Payload as OrcxProjectInfo;
        public string? PackDir => Payload as string;
        public override string ToString() => Kind == "工程" ? $"{Project!.Name} ({Project.Id})" : $"{Kind}: {Path.GetFileName(PackDir ?? "")}";
    }

    private void OpenFile(string path)
    {
        if(!File.Exists(path)){Note("文件已移动或删除");return;}
        if(_currentFilePath==path && _dirty)return;
        var pending=drafts.GetValueOrDefault(path);
        var raw=pending?.Source??File.ReadAllText(path);
        if(!Stash())return;
        _loading = true;
        try
        {
            _graphs.Clear();_graphDirty=_formDirty=false;
            _centerTabs.SelectedIndex=0;
            _currentFilePath = path;
            activeProject=projects.TryGetValue(path,out var owner)?owner:_currentProject;
            if(catalogRoot!=activeProject?.RootPath)RefreshActionCatalog();
            var autoConverted = false;
            var convertWarnings = 0;
            if (pending==null && raw.TrimStart('\uFEFF', ' ', '\t', '\r', '\n').StartsWith("{")
                && path.EndsWith(".orcard", StringComparison.OrdinalIgnoreCase))
            {
                // 旧版 JSON .orcard 在打开时自动转成 Orc 源码视图，不再要求用户先修 JSON 才能用表单/节点图。
                try
                {
                    var converted = _service.ConvertJsonToOrcSource(raw, out var convertDiags, activeProject?.RootPath);
                    if (!string.IsNullOrWhiteSpace(converted) && OrcxOrcDocument.IsOrcSource(converted))
                    {
                        raw = converted;
                        autoConverted = true;
                        convertWarnings = convertDiags.Count(d => d.Severity == "warning");
                    }
                }
                catch { /* 无法转换时保留原 JSON 兼容编辑 */ }
            }
            _editor.Text = raw;
            if(pending==null)RestoreLayout(path);
            else foreach(var pair in pending.Layout)_graphs[pair.Key]=pair.Value;
            _editor.SelectionStart = 0;
            _errorList.Items.Clear();_errorList.Visible=false;
            var readOnly = _service.IsReadOnlySourcePath(path);
            _editor.ReadOnly = readOnly;
            _canvas.Enabled=!readOnly;
            _dirty = pending!=null || autoConverted && !readOnly;
            drafts.Remove(path);projects[path]=activeProject;
            var mode = autoConverted
                ? "旧版 JSON 已自动转为 Orc 源码（保存后写为 Orc）" + (convertWarnings > 0 ? $"，{convertWarnings} 条转换警告" : "")
                : IsOrcMode ? "新版 Orc 源码" : "旧版 JSON .orcard（可点「转为 Orc 源码」）";
            _statusLabel.Text = readOnly ? $"只读来源（{mode}）：修改后请「新建工程」并粘贴或另存到散卡。" : $"已打开（{mode}）：{path}";
        }
        catch (Exception ex) { Warn("打开文件失败", ex); }
        finally { _loading = false; }
        UpdateTitle();
        RenderTabs();
        if(pending!=null){
            _centerTabs.SelectedIndex=pending.View;
            if(pending.View==2 && pending.Effect>0)LoadGraph(pending.Effect);
        }
        _highlightTimer.Stop();_highlightTimer.Start();
    }

    private void ValidateCurrent()
    {
        ValidateCurrentDetailed();
    }

    private void SaveCurrent()
    {
        if(!Flush())return;
        if (_currentFilePath is null) { WarnText("请先打开一个文件。"); return; }
        if (_editor.ReadOnly || _service.IsReadOnlySourcePath(_currentFilePath))
        {
            WarnText("该来源为只读（官方模板或已安装卡包）。请新建工程后在工程内新建卡/Mod。");
            return;
        }
        try
        {
            _service.SaveSourceText(_currentFilePath, _editor.Text, allowDraftOnError: false, projectDirHint: activeProject?.RootPath);
            SaveLayout(_currentFilePath);
            _dirty = false;
            ShowErrors(Array.Empty<string>());
            Note("已通过保存校验 · "+Path.GetFileName(_currentFilePath));
            UpdateTitle();
        }
        catch (Exception ex)
        {
            ValidateCurrent();
            Warn("保存被拒绝（存在编译错误）", ex);
        }
    }

    private void ShowErrors(IReadOnlyList<string> errors)
    {
        _errorList.Items.Clear();
        foreach (var e in errors) { _errorList.Items.Add(e); }
        _errorList.Visible=errors.Count>0;
    }

    private void JumpFromSelectedError()
    {
        if (_errorList.SelectedItem is not string msg) { return; }
        var m = Regex.Match(msg, @"第\s*(\d+)\s*行");
        var line = m.Success ? int.Parse(m.Groups[1].Value) - 1 : 0;
        if (line < 0 || !m.Success) { return; }
        var lines = _editor.Lines;
        line = Math.Min(line, Math.Max(0, lines.Length - 1));
        _centerTabs.SelectedIndex=0;
        var start = Math.Max(0,_editor.GetFirstCharIndexFromLine(line));
        _editor.SelectionStart = Math.Min(start, _editor.TextLength);
        _editor.SelectionLength = lines.Length>line?lines[line].Length:0;
        _editor.Focus();
        _editor.ScrollToCaret();
    }

    private void LoadFormFromCode()
    {
        _sync=true;
        try
        {
            if (IsOrcMode)
            {
                var orc = OrcxOrcDocument.Parse(_editor.Text);
                SetFormValue("name", orc.GetHeadText("name"));
                SetFormValue("type", orc.CardType);
                SetFormValue("cost", orc.GetHeadInt("cost", 0).ToString());
                SetFormValue("opCost", orc.GetHeadInt("opCost", 0).ToString());
                SetFormValue("attack", orc.GetHeadInt("attack", 0).ToString());
                SetFormValue("defense", orc.GetHeadInt("defense", 0).ToString());
                SetFormValue("faction", orc.GetHeadText("faction"));
                SetFormValue("rarity", orc.GetHeadText("rarity", "Standard"));
                SetFormValue("unitTypes", string.Join(", ", orc.GetUnitTypes()));
                SetFormValue("keywords", string.Join(", ", orc.GetKeywords()));
                SetFormValue("text", orc.GetHeadText("text"));
                SetFormValue("flavor", orc.GetHeadText("flavor"));
                _formBody.Text = orc.GetEffectBody(0);
                _formBody.ReadOnly = _editor.ReadOnly;
                foreach (var c in _formFields.Values) { c.Enabled = !_editor.ReadOnly; }
                SnapshotForm();
                _statusLabel.Text = "新版 Orc 源码：表单/节点图修改会局部写回并保留注释与其它代码";
                return;
            }
            var d = OrcxDiyDocument.Parse(_editor.Text);
            SetFormValue("name", d.GetHeadText("name"));
            SetFormValue("type", d.GetHeadText("type", "unit"));
            SetFormValue("cost", d.GetHeadText("cost", "0"));
            SetFormValue("opCost", d.GetHeadText("opCost", "0"));
            SetFormValue("attack", d.GetHeadText("attack", "0"));
            SetFormValue("defense", d.GetHeadText("defense", "0"));
            SetFormValue("faction", d.GetHeadText("faction"));
            SetFormValue("rarity", d.GetHeadText("rarity", "Standard"));
            if (d.Root["head"] is JsonObject h)
            {
                SetFormValue("unitTypes", h["unitTypes"] is JsonArray ut ? string.Join(", ", ut.Select(x => x?.ToString() ?? "").Where(x => x.Length > 0)) : "");
                SetFormValue("keywords", h["keywords"] is JsonArray kw ? string.Join(", ", kw.Select(x => x?.ToString() ?? "").Where(x => x.Length > 0)) : "");
            }
            SetFormValue("text", d.GetHeadText("text"));
            SetFormValue("flavor", d.GetHeadText("flavor"));
            _formBody.Text = d.GetFirstBody();
            _formBody.ReadOnly=_editor.ReadOnly||d.GetEffectAt(0)?["steps"]!=null;
            foreach(var c in _formFields.Values)c.Enabled=!_editor.ReadOnly;
            SnapshotForm();
            _statusLabel.Text = _formBody.ReadOnly?"结构化效果请在节点图编辑":"表单修改在切换或保存时同步";
        }
        catch (Exception ex)
        {
            _statusLabel.Text = "当前源码暂时无法载入表单：" + ex.Message;
        }
        finally{_sync=false;}
    }

    private void ApplyFormToCode()
    {
        if(Flush())_centerTabs.SelectedIndex=0;
    }

    private string GetFormText(string key) => _formFields[key] is ComboBox cb ? cb.Text : ((TextBox)_formFields[key]).Text;
    private void SetFormValue(string key, string val)
    {
        if (_formFields[key] is ComboBox cb) { cb.Text = val; } else { _formFields[key].Text = val; }
    }

    private void RefreshActionCatalog()
    {
        var root=(_currentFilePath==null?_currentProject:activeProject)?.RootPath;
        var actions=_service.GetActionCatalog(root);
        catalogRoot=root;
        _actions.Clear();
        _actions.AddRange(actions);
        RenderActionList();
    }

    private void RenderActionList()
    {
        var q = _actionFilter.Text.Trim();
        _actionList.DrawMode = DrawMode.OwnerDrawFixed;
        _actionList.ItemHeight = 26;
        if (!_actionDrawHooked) { _actionList.DrawItem += DrawActionItem; _actionDrawHooked = true; }
        _actionList.BeginUpdate();
        _actionList.Items.Clear();
        foreach (var a in _actions)
        {
            if (q.Length > 0 && !a.Title.Contains(q, StringComparison.OrdinalIgnoreCase) && !a.Op.Contains(q, StringComparison.OrdinalIgnoreCase)) { continue; }
            _actionList.Items.Add(a);
        }
        _actionList.EndUpdate();
    }

    private bool _actionDrawHooked;

    private void DrawActionItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _actionList.Items.Count) { return; }
        e.DrawBackground();
        using var b = new SolidBrush(e.State.HasFlag(DrawItemState.Selected) ? Color.FromArgb(60, 80, 66) : EditorBg);
        e.Graphics.FillRectangle(b, e.Bounds);
        var a = (OrcxActionInfo)_actionList.Items[e.Index];
        TextRenderer.DrawText(e.Graphics, $"{a.Title}  [{a.Op}]", Font, e.Bounds, Fg, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
    }

    private void InsertSelectedAction()
    {
        if (_actionList.SelectedItem is not OrcxActionInfo a) { return; }
        if(_centerTabs.SelectedIndex==2){_canvas.Add("action",a.Op);return;}
        string text;
        if (IsOrcMode)
        {
            var pins = a.Pins.Where(p => p.Required).Select(p => $"{p.Name}: {PlaceholderFor(a.Op, p, true)}").ToArray();
            text = $"{OrcxOrcDocument.OpToCallName(a.Op)}({string.Join(", ", pins)});";
        }
        else
        {
            var pins = a.Pins.Where(p => p.Required).Select(p => $"{p.Label}: {PlaceholderFor(a.Op, p, false)}").ToArray();
            text = pins.Length > 0 ? $"{a.Title}({string.Join(", ", pins)})" : a.Title;
        }
        _centerTabs.SelectedIndex = 0;
        if(_centerTabs.SelectedIndex!=0||_editor.ReadOnly)return;
        _editor.SelectionLength = 0;
        _editor.SelectedText = text + Environment.NewLine;
        _editor.Focus();
    }

    private static string PlaceholderFor(string op, OrcxActionPinInfo p, bool orcMode = false)
        => orcMode ? OrcxOrcIde.DefaultOrcArg(op, p) : OrcxOrcIde.DefaultPinValue(op, p);

    private void CopySelectedTrigger()
    {
        if (_triggerList.SelectedItem is OrcxTriggerInfo t)
        {
            Clipboard.SetText(t.Value);
            _statusLabel.Text = $"已复制触发时机值：{t.Value}（{t.Label}）";
        }
    }

    private void NewProjectDialog()
    {
        using var f = new Form { Text = "新建 v5 卡包工程", Width = 460, Height = 230, StartPosition = FormStartPosition.CenterParent, BackColor = Bg, ForeColor = Fg, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false };
        var idBox = new TextBox { Left = 130, Top = 24, Width = 280, Text = "my.diy.pack" };
        var nameBox = new TextBox { Left = 130, Top = 64, Width = 280, Text = "我的 DIY 卡包" };
        var ok = new Button { Text = "创建", DialogResult = DialogResult.OK, Left = 240, Top = 120, Width = 80, BackColor = Color.FromArgb(47, 66, 72), ForeColor = Fg };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Left = 330, Top = 120, Width = 80, BackColor = PanelBg, ForeColor = Fg };
        f.Controls.AddRange(new Control[] { new Label { Text = "包 ID（英文/点号）", Left = 20, Top = 28, Width = 110 }, idBox, new Label { Text = "显示名称", Left = 20, Top = 68, Width = 100 }, nameBox, ok, cancel });
        f.AcceptButton = ok; f.CancelButton = cancel;
        if (f.ShowDialog(this) != DialogResult.OK) { return; }
        _currentProject = _service.CreateProject(idBox.Text.Trim(), nameBox.Text.Trim());
        RefreshSourceSelector();
        RefreshActionCatalog();
    }

    private void OpenProjectDirDialog()
    {
        using var dlg = new FolderBrowserDialog { Description = "选择包含 project.orcdiy.json 的工程目录（或新工程空目录）" };
        if (dlg.ShowDialog(this) != DialogResult.OK) { return; }
        _currentProject = File.Exists(Path.Combine(dlg.SelectedPath, "project.orcdiy.json"))
            ? _service.OpenProject(dlg.SelectedPath)
            : _service.CreateProject("diy." + Path.GetFileName(dlg.SelectedPath).ToLowerInvariant(), Path.GetFileName(dlg.SelectedPath), customProjectDir: dlg.SelectedPath);
        RefreshSourceSelector();
        RefreshActionCatalog();
    }

    private void NewCardInCurrent()
    {
        var templates = _service.ListCardTemplates();
        using var f = new Form
        {
            Text = "新建卡（选择母版）", Width = 500, Height = 248, StartPosition = FormStartPosition.CenterScreen,
            BackColor = Bg, ForeColor = Fg, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
        };
        var idLabel = new Label { Text = "新卡 ID（英文/数字/下划线）：", Left = 20, Top = 16, Width = 440, ForeColor = Dim };
        var idBox = new TextBox { Left = 20, Top = 40, Width = 445, Text = "my_card_" + Guid.NewGuid().ToString("N")[..4], BackColor = EditorBg, ForeColor = Fg };
        var tplLabel = new Label { Text = "母版：", Left = 20, Top = 78, Width = 440, ForeColor = Dim };
        var tplBox = new ComboBox { Left = 20, Top = 102, Width = 445, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = EditorBg, ForeColor = Fg };
        foreach (var t in templates) { tplBox.Items.Add(t); }
        tplBox.DisplayMember = "Title";
        if (tplBox.Items.Count > 0) { tplBox.SelectedIndex = 0; }
        var descLabel = new Label { Left = 20, Top = 134, Width = 445, Height = 28, ForeColor = Gold };
        void SyncDesc()
        {
            descLabel.Text = tplBox.SelectedItem is OrcxCardTemplateInfo info ? info.Description : "";
        }
        tplBox.SelectedIndexChanged += (_, _) => SyncDesc();
        SyncDesc();
        var ok = new Button { Text = "创建", DialogResult = DialogResult.OK, Left = 292, Top = 172, Width = 84, BackColor = Color.FromArgb(47, 66, 72), ForeColor = Fg, FlatStyle = FlatStyle.Flat };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Left = 382, Top = 172, Width = 84, BackColor = PanelBg, ForeColor = Fg, FlatStyle = FlatStyle.Flat };
        f.Controls.AddRange(new Control[] { idLabel, idBox, tplLabel, tplBox, descLabel, ok, cancel });
        f.AcceptButton = ok;
        f.CancelButton = cancel;
        f.Shown += (_, _) => { idBox.Focus(); idBox.SelectAll(); };
        if (f.ShowDialog(this) != DialogResult.OK) { return; }
        var id = idBox.Text.Trim();
        if (id.Length == 0) { WarnText("新卡 ID 不能为空。"); return; }
        var template = tplBox.SelectedItem as OrcxCardTemplateInfo ?? templates.FirstOrDefault();
        var root = _currentProject?.RootPath ?? _service.UserCardsDir;
        string path;
        try
        {
            var source = _service.BuildCardTemplateSource(id, template?.Key);
            path = _service.CreateCardInSource(root, id, source);
        }
        catch (Exception ex)
        {
            try
            {
                var log = Path.Combine(Path.GetTempPath(), "OrC-Studio-newcard.log");
                File.AppendAllText(log, $"[{DateTime.Now:O}] root={root} id={id} user={Environment.UserName} cwd={Environment.CurrentDirectory}\n{ex}\n\n");
            }
            catch { }
            if (ex is UnauthorizedAccessException)
            {
                WarnText("新建卡失败：当前进程无法写入\n" + root
                    + "\n\n当前环境可能对工作区内的 OrC.Studio.exe 施加了写入沙箱限制。\n"
                    + "请关闭本窗口，改用工作区根目录的「启动Studio.cmd」启动 Studio（通过 dotnet 宿主运行，可正常写入）。\n\n原始错误："
                    + ex.Message);
            }
            else
            {
                Warn("新建卡失败", ex);
            }
            return;
        }
        RefreshFileList();
        OpenFile(path);
    }

    private void NewModInCurrent()
    {
        if (_currentProject is null) { WarnText("请先选择或新建一个工程，再在工程内新建 Mod。"); return; }
        var name = Prompt("新建 Mod 模板", "输入 Mod 名称（英文）：", "my_mod");
        if (string.IsNullOrWhiteSpace(name)) { return; }
        _service.CreateModTemplate(_currentProject.RootPath, name.Trim(), "action");
        RefreshFileList();
    }

    private void CheckWholeProject()
    {
        if (_currentProject is null) { WarnText("当前未选择工程。"); return; }
        var r = _service.CheckProject(_currentProject.RootPath);
        ShowErrors(r.Errors);
        _statusLabel.Text = r.Ok ? $"✔ 整包校验通过（{r.CardCount} 张卡，{r.ModScriptCount} 个 Mod 脚本）" : $"✘ 整包校验失败（{r.Errors.Count} 项）";
    }

    private void PackCurrentDialog()
    {
        var owner=_currentFilePath==null?_currentProject:activeProject;
        using var dlg = new SaveFileDialog { Filter = "OrC 卡包 (*.orcpak)|*.orcpak", FileName = (owner?.Id ?? "my_diy_cards") + ".orcpak" };
        if (dlg.ShowDialog(this) != DialogResult.OK) { return; }
        if (_dirty) { WarnText("请先 Ctrl+S 保存当前修改再打包（打包只读取磁盘文件）。"); return; }
        if (owner is not null)
        {
            _service.PackProject(owner.RootPath, dlg.FileName);
        }
        else
        {
            var files = _service.ListSourceFiles(_service.UserCardsDir).Where(i => i.Kind.Contains("orcard", StringComparison.OrdinalIgnoreCase) || i.FullPath.EndsWith(".orcard", StringComparison.OrdinalIgnoreCase)).Select(i => i.FullPath).ToArray();
            if (files.Length == 0) { WarnText("我的散卡里没有可打包的 .orcard 文件。"); return; }
            var id=Path.GetFileNameWithoutExtension(dlg.FileName).ToLowerInvariant();
            var cards=_service.ListCards().Where(c=>files.Contains(c.SourcePath,StringComparer.OrdinalIgnoreCase)).ToArray();
            var include=cards.Any(c=>FaceAlbum.Exists(c.CardId,null))
                ? MessageBox.Show(this,"将这些散卡的本机异画一并发布？选择“否”只发布基础卡面。","散卡打包",MessageBoxButtons.YesNoCancel)
                : DialogResult.No;
            if(include==DialogResult.Cancel)return;
            FaceEditor.PackLoose(_service,cards,files,dlg.FileName,id,include==DialogResult.Yes);
        }
        _statusLabel.Text = "已导出卡包：" + dlg.FileName;
    }

    private void InstallOrcpackDialog()
    {
        using var dlg = new OpenFileDialog { Filter = "OrC 卡包 (*.orcpak)|*.orcpak" };
        if (dlg.ShowDialog(this) != DialogResult.OK) { return; }
        _service.ImportOrcpack(dlg.FileName);
        RefreshSourceSelector();
        _statusLabel.Text = "卡包已安装到本地（优先级高于工程，低于散卡）。";
    }

    private void UnpackToProjectDialog()
    {
        using var open = new OpenFileDialog { Filter = "OrC 卡包 (*.orcpak)|*.orcpak" };
        if (open.ShowDialog(this) != DialogResult.OK) { return; }
        using var folder = new FolderBrowserDialog { Description = "选择新工程父目录（将在其中创建独立工程目录）" };
        if (folder.ShowDialog(this) != DialogResult.OK) { return; }
        var target = Path.Combine(folder.SelectedPath, "unpacked_" + Path.GetFileNameWithoutExtension(open.FileName).Replace('.', '_'));
        var info = _service.UnpackOrcpackToProject(open.FileName, target, overwrite: false);
        _currentProject = info;
        RefreshSourceSelector();
        _statusLabel.Text = "已解包为工程：" + target;
    }

    private void LaunchTrialDialog()
    {
        EnsureSaved();
        if (!OrcxTrialLauncher.TryLocateClientExe(out var clientExe))
        {
            WarnText(ClientExeMissingMessage);
            return;
        }
        var deckText = Prompt("一键试打（走游戏 --trial 接缝）",
            "输入玩家试打牌组 cardId（英文逗号分隔；留空则自动取当前卡的 id 并凑满 20 张）：", "");
        if (string.IsNullOrEmpty(deckText) && _currentFilePath is not null && _currentFilePath.EndsWith(".orcard", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var id = CurrentCardId();
                if (id.Length > 0) { deckText = id; }
            }
            catch { }
        }
        var customIds = (deckText ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (customIds.Count == 0) { WarnText("请输入至少一个 cardId 后再试打。"); return; }
        var pool = _service.GetCardPool().Select(c => c.CardId).ToArray();
        var filler = pool.Where(x => !customIds.Contains(x, StringComparer.Ordinal)).Take(Math.Max(0, 20 - customIds.Count)).ToArray();
        var deck = customIds.Concat(filler).ToArray();

        var buildChoice = MessageBox.Show(this, "是否先将当前启用工程/散卡/Mod 构建为 Runtime 规则包用于试打？\n「是」= 含 DIY 卡与 Mod 的完整规则包；「否」= 仅官方基础规则包（不含自定义卡）。", "构建试打规则包", MessageBoxButtons.YesNoCancel);
        if (buildChoice == DialogResult.Cancel) { return; }
        try
        {
            var runtimeDir = buildChoice == DialogResult.Yes ? _service.BuildRuntimePack() : _service.BasePackRoot;
            var psi = OrcxTrialLauncher.BuildTrialProcessStartInfo(clientExe, runtimeDir, deck, null, firstSeat: 0);
            Process.Start(psi);
            _statusLabel.Text = "已拉起游戏试打进程（--trial CLI 接缝由游戏端 Program.cs 实现）。";
        }
        catch (Exception ex) { Warn("启动试打失败", ex); }
    }

    private void SafeRun(Action action)
    {
        try { action(); } catch (Exception ex) { Warn("操作未完成", ex); }
    }

    private void Warn(string title, Exception ex) => MessageBox.Show(this, ex.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    private void WarnText(string msg) => MessageBox.Show(this, msg, "DIY Studio", MessageBoxButtons.OK, MessageBoxIcon.Information);

    private static string Prompt(string title, string label, string initial)
    {
        using var f = new Form
        {
            Text = title, Width = 440, Height = 170, StartPosition = FormStartPosition.CenterScreen,
            BackColor = Bg, ForeColor = Fg, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
        };
        var tb = new TextBox { Left = 20, Top = 48, Width = 385, Text = initial, BackColor = EditorBg, ForeColor = Fg };
        var ok = new Button { Text = "确定", DialogResult = DialogResult.OK, Left = 240, Top = 88, Width = 80, BackColor = Color.FromArgb(47, 66, 72), ForeColor = Fg };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Left = 325, Top = 88, Width = 80, BackColor = PanelBg, ForeColor = Fg };
        f.Controls.AddRange(new Control[] { new Label { Text = label, Left = 20, Top = 18, Width = 400 }, tb, ok, cancel });
        f.AcceptButton = ok;
        f.CancelButton = cancel;
        return f.ShowDialog() == DialogResult.OK ? tb.Text : "";
    }

    private void UpdateTitle()
    {
        UpdateTabMark();
        Text = $"OrC DIY Studio{(_dirty ? " *" : "")} — " + (_currentFilePath is null ? "OpenEngine 创作工作台" : Path.GetFileName(_currentFilePath));
    }
}
