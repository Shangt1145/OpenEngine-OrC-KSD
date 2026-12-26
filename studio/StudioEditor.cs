using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Kards.Ui.OrcxBridge;

namespace OrC.Studio;

/// <summary>代码编辑器 IDE 功能：语法高亮、上下文补全（Ctrl+Space/输入触发）、Tab 占位符跳转、智能缩进、注释切换、查找替换。</summary>
public sealed partial class StudioMainForm
{
    private readonly ListBox _completionList = new()
    {
        Visible = false, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 22, IntegralHeight = false,
        BorderStyle = BorderStyle.FixedSingle, BackColor = Color.FromArgb(28, 34, 40), ForeColor = Fg,
        Font = new Font("Consolas", 9.5f), TabStop = false,
    };
    private readonly List<OrcxCompletionItem> _completionItems = new();
    private readonly List<OrcxSnippetPlaceholder> _snippetPlaceholders = new();
    private readonly System.Windows.Forms.Timer _highlightTimer = new() { Interval = 120 };
    private Panel? _codePanel;
    private Form? _findDialog;
    private List<string>? _staticOpsCache;
    private int _snippetIndex = -1;
    private int _snippetLastLength;
    private bool _suppressSnippetAdjust;
    private bool _highlighting;
    private bool _completionOpen;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref NativePoint lParam);

    private const int WM_SETREDRAW = 0x000B;
    private const int EM_GETSCROLLPOS = 0x04DD;
    private const int EM_SETSCROLLPOS = 0x04DE;

    private void SetupIdeFeatures()
    {
        _completionList.DrawItem += CompletionDrawItem;
        _completionList.MouseDown += (_, e) =>
        {
            var idx = _completionList.IndexFromPoint(e.Location);
            if (idx >= 0 && idx < _completionItems.Count)
            {
                _completionList.SelectedIndex = idx;
                AcceptCompletion();
            }
            _editor.Focus();
        };
        _editor.KeyDown += EditorKeyDown;
        _editor.KeyUp += EditorKeyUp;
        _editor.TextChanged += EditorTextChangedIde;
        _highlightTimer.Tick += (_, _) => { _highlightTimer.Stop(); HighlightEditorNow(); };
    }

    private void EditorTextChangedIde(object? sender, EventArgs e)
    {
        if (_highlighting) { return; }
        if (!_suppressSnippetAdjust && _snippetPlaceholders.Count > 0)
        {
            var delta = _editor.TextLength - _snippetLastLength;
            if (delta != 0)
            {
                var caret = _editor.SelectionStart;
                for (var i = 0; i < _snippetPlaceholders.Count; i++)
                {
                    var p = _snippetPlaceholders[i];
                    if (p.Offset >= caret) { _snippetPlaceholders[i] = p with { Offset = p.Offset + delta }; }
                }
            }
            _snippetLastLength = _editor.TextLength;
        }
        if (!_loading)
        {
            _highlightTimer.Stop();
            _highlightTimer.Start();
        }
    }

    private void EditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Control && e.KeyCode == Keys.Space)
        {
            UpdateCompletion(force: true);
            e.SuppressKeyPress = true;
            e.Handled = true;
            return;
        }
        if (e.Control && e.KeyCode == Keys.F)
        {
            ShowFindReplace();
            e.SuppressKeyPress = true;
            e.Handled = true;
            return;
        }
        if (e.Control && e.KeyCode == Keys.OemQuestion)
        {
            ToggleLineComment();
            e.SuppressKeyPress = true;
            e.Handled = true;
            return;
        }
        if (_completionOpen)
        {
            if (e.KeyCode is Keys.Down or Keys.Up or Keys.PageDown or Keys.PageUp)
            {
                if (_completionItems.Count > 0)
                {
                    var idx = _completionList.SelectedIndex;
                    idx = e.KeyCode switch
                    {
                        Keys.Down => Math.Min(_completionItems.Count - 1, idx + 1),
                        Keys.Up => Math.Max(0, idx - 1),
                        Keys.PageDown => Math.Min(_completionItems.Count - 1, idx + 8),
                        _ => Math.Max(0, idx - 8),
                    };
                    _completionList.SelectedIndex = idx;
                }
                e.SuppressKeyPress = true;
                e.Handled = true;
                return;
            }
            if (e.KeyCode is Keys.Enter or Keys.Tab)
            {
                AcceptCompletion();
                e.SuppressKeyPress = true;
                e.Handled = true;
                return;
            }
            if (e.KeyCode == Keys.Escape)
            {
                HideCompletion();
                e.SuppressKeyPress = true;
                e.Handled = true;
                return;
            }
        }
        if (e.KeyCode == Keys.Escape)
        {
            _snippetPlaceholders.Clear();
            _snippetIndex = -1;
            return;
        }
        if (e.KeyCode == Keys.Tab && !e.Control && !e.Alt)
        {
            if (_snippetPlaceholders.Count > 0)
            {
                NextSnippetPlaceholder();
            }
            else if (!_editor.ReadOnly)
            {
                _editor.SelectedText = "    ";
            }
            e.SuppressKeyPress = true;
            e.Handled = true;
            return;
        }
        if (e.KeyCode == Keys.Enter && !e.Control && !e.Alt && !e.Shift && !_editor.ReadOnly)
        {
            if (_editor.SelectionLength > 0) { _editor.SelectedText = ""; }
            var caret = _editor.SelectionStart;
            var line = _editor.GetLineFromCharIndex(caret);
            var lineStart = _editor.GetFirstCharIndexFromLine(line);
            var lineText = lineStart >= 0 ? _editor.Text.Substring(lineStart, caret - lineStart) : "";
            var indent = new string(lineText.TakeWhile(c => c == ' ' || c == '\t').ToArray());
            if (lineText.TrimEnd().EndsWith('{')) { indent += "    "; }
            _editor.SelectedText = Environment.NewLine + indent;
            e.SuppressKeyPress = true;
            e.Handled = true;
        }
    }

    private void EditorKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Control || e.Alt) { return; }
        if (_editor.SelectionLength > 0)
        {
            HideCompletion();
            return;
        }
        if (e.KeyCode is Keys.Escape)
        {
            HideCompletion();
            return;
        }
        var caret = _editor.SelectionStart;
        if (caret > 0)
        {
            var ch = _editor.Text[caret - 1];
            if (char.IsLetterOrDigit(ch) || ch is '_' or '.' or '{' or '[' or ':' or '-')
            {
                UpdateCompletion();
                return;
            }
        }
        if (e.KeyCode is Keys.Back or Keys.Delete)
        {
            UpdateCompletion();
            return;
        }
        if (e.KeyCode is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End)
        {
            HideCompletion();
        }
    }

    private bool IsOrcxScriptFile => _currentFilePath?.EndsWith(".orcx", StringComparison.OrdinalIgnoreCase) == true;

    private IReadOnlyList<string> StaticOps()
        => _staticOpsCache ??= _service.GetStaticOps().ToList();

    private IReadOnlyList<string> KnownExtraKeywords()
    {
        var keys = new List<string>();
        var modsDir = _currentProject?.ModsDir;
        if (string.IsNullOrEmpty(modsDir) || !Directory.Exists(modsDir)) { return keys; }
        try
        {
            foreach (var file in Directory.EnumerateFiles(modsDir, "*.orcx", SearchOption.AllDirectories))
            {
                var text = File.ReadAllText(file);
                foreach (Match m in Regex.Matches(text, @"(?:AddKeyword|RegisterKeyword)\s*\(\s*(?:(?:op|key|name|id)\s*:\s*)?[""']([A-Za-z_][A-Za-z0-9_]*)[""']"))
                {
                    if (!keys.Contains(m.Groups[1].Value, StringComparer.OrdinalIgnoreCase)) { keys.Add(m.Groups[1].Value); }
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return keys;
    }

    private void UpdateCompletion(bool force = false)
    {
        if (_editor.ReadOnly || (_loading && !force) || _centerTabs.SelectedIndex != 0 || _codePanel is null)
        {
            HideCompletion();
            return;
        }
        var text = _editor.Text;
        var caret = Math.Clamp(_editor.SelectionStart, 0, text.Length);
        var isJson = !IsOrcMode && !IsOrcxScriptFile;
        if (isJson)
        {
            HideCompletion();
            return;
        }
        var orcMode = !IsOrcxScriptFile;
        var prefixLen = 0;
        while (caret - prefixLen - 1 >= 0 && (char.IsLetterOrDigit(text[caret - prefixLen - 1]) || text[caret - prefixLen - 1] == '_'))
        {
            prefixLen++;
        }
        var lastChar = caret > 0 ? text[caret - 1] : '\0';
        if (!force && !_completionOpen && prefixLen == 0 && lastChar is not ('.' or '{' or '['))
        {
            HideCompletion();
            return;
        }
        var items = OrcxOrcIde.GetCompletions(
            text, caret, orcMode, _actions,
            orcMode ? OrcxV5ContentService.GetTriggerCatalog() : null,
            orcMode ? StaticOps() : null,
            orcMode ? KnownExtraKeywords() : null);
        if (items.Count == 0)
        {
            HideCompletion();
            return;
        }
        _completionItems.Clear();
        _completionItems.AddRange(items);
        _completionList.BeginUpdate();
        _completionList.Items.Clear();
        foreach (var item in _completionItems) { _completionList.Items.Add(item); }
        _completionList.EndUpdate();
        _completionList.SelectedIndex = 0;
        PositionCompletionPopup();
        _completionList.Visible = true;
        _completionOpen = true;
        _completionList.BringToFront();
    }

    private void PositionCompletionPopup()
    {
        if (_codePanel is null) { return; }
        var count = _completionItems.Count;
        var height = Math.Min(240, Math.Max(24, count * _completionList.ItemHeight + 4));
        var width = 390;
        var pt = _editor.GetPositionFromCharIndex(_editor.SelectionStart);
        var screen = _editor.PointToScreen(pt);
        var panelPt = _codePanel.PointToClient(screen);
        var x = Math.Min(Math.Max(0, panelPt.X), Math.Max(0, _codePanel.ClientSize.Width - width));
        var y = panelPt.Y + _editor.Font.Height + 4;
        if (y + height > _codePanel.ClientSize.Height) { y = Math.Max(0, panelPt.Y - height - 2); }
        _completionList.Bounds = new Rectangle(x, y, width, height);
    }

    private void HideCompletion()
    {
        _completionOpen = false;
        if (_completionList.Visible) { _completionList.Visible = false; }
    }

    private void AcceptCompletion()
    {
        if (_completionList.SelectedIndex < 0 || _completionList.SelectedIndex >= _completionItems.Count)
        {
            HideCompletion();
            return;
        }
        var item = _completionItems[_completionList.SelectedIndex];
        HideCompletion();
        var start = Math.Clamp(item.ReplaceStart, 0, _editor.TextLength);
        var len = Math.Clamp(item.ReplaceLength, 0, _editor.TextLength - start);
        var snippet = OrcxOrcIde.ExpandSnippet(item.InsertText);
        _suppressSnippetAdjust = true;
        _editor.Select(start, len);
        _editor.SelectedText = snippet.Text;
        _snippetPlaceholders.Clear();
        foreach (var p in snippet.Placeholders)
        {
            _snippetPlaceholders.Add(new OrcxSnippetPlaceholder(start + p.Offset, p.Length));
        }
        if (_snippetPlaceholders.Count > 0)
        {
            _snippetIndex = 0;
            SelectSnippetPlaceholder(0);
        }
        else
        {
            _snippetIndex = -1;
            _editor.SelectionStart = start + snippet.Text.Length;
            _editor.SelectionLength = 0;
        }
        _snippetLastLength = _editor.TextLength;
        _suppressSnippetAdjust = false;
        _editor.Focus();
        if (item.InsertText.EndsWith('.'))
        {
            BeginInvoke(() => { if (!IsDisposed && _editor.Focused) { UpdateCompletion(force: true); } });
        }
    }

    private void SelectSnippetPlaceholder(int index)
    {
        if (index < 0 || index >= _snippetPlaceholders.Count)
        {
            _snippetPlaceholders.Clear();
            _snippetIndex = -1;
            return;
        }
        var p = _snippetPlaceholders[index];
        var start = Math.Clamp(p.Offset, 0, _editor.TextLength);
        var len = Math.Clamp(p.Length, 0, _editor.TextLength - start);
        _editor.Select(start, len);
        _editor.ScrollToCaret();
        _snippetIndex = index;
        _snippetLastLength = _editor.TextLength;
    }

    private void NextSnippetPlaceholder()
    {
        if (_snippetPlaceholders.Count == 0) { return; }
        if (_snippetIndex + 1 < _snippetPlaceholders.Count)
        {
            SelectSnippetPlaceholder(_snippetIndex + 1);
        }
        else
        {
            _snippetPlaceholders.Clear();
            _snippetIndex = -1;
        }
    }

    private void CompletionDrawItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _completionItems.Count) { return; }
        var item = _completionItems[e.Index];
        var selected = (e.State & DrawItemState.Selected) != 0;
        using var bg = new SolidBrush(selected ? Color.FromArgb(52, 74, 66) : Color.FromArgb(28, 34, 40));
        e.Graphics.FillRectangle(bg, e.Bounds);
        var labelRect = new Rectangle(e.Bounds.X + 6, e.Bounds.Y, 150, e.Bounds.Height);
        var detailRect = new Rectangle(e.Bounds.X + 160, e.Bounds.Y, e.Bounds.Width - 164, e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, item.Label, _completionList.Font, labelRect, KindColor(item.Kind),
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(e.Graphics, item.Detail, _completionList.Font, detailRect, Dim,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
    }

    private static Color KindColor(string kind) => kind switch
    {
        "Property" => Color.FromArgb(156, 220, 254),
        "Keyword" => Color.FromArgb(197, 134, 192),
        "Attribute" => Color.FromArgb(215, 186, 125),
        "Action" => Color.FromArgb(78, 201, 176),
        "Selector" => Color.FromArgb(181, 206, 168),
        "Builtin" => Color.FromArgb(216, 160, 223),
        "Snippet" => Gold,
        _ => Fg,
    };

    // ── 语法高亮 ────────────────────────────────────────────────

    private void HighlightEditorNow()
    {
        if (_highlighting || _editor.IsDisposed || _editor.TextLength == 0 || _editor.TextLength > 200_000) { return; }
        var handle = _editor.Handle;
        var savedStart = _editor.SelectionStart;
        var savedLen = _editor.SelectionLength;
        var scroll = new NativePoint();
        SendMessage(handle, EM_GETSCROLLPOS, IntPtr.Zero, ref scroll);
        SendMessage(handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
        _highlighting = true;
        try
        {
            var text = _editor.Text;
            var orcMode = !IsOrcxScriptFile && IsOrcMode;
            var tokens = OrcxOrcIde.Tokenize(text, orcMode, _actions);
            _editor.SelectAll();
            _editor.SelectionColor = Fg;
            foreach (var token in tokens)
            {
                if (token.Start < 0 || token.Length <= 0 || token.Start + token.Length > _editor.TextLength) { continue; }
                _editor.Select(token.Start, token.Length);
                _editor.SelectionColor = TokenColor(token.Kind);
            }
            _editor.Select(Math.Min(savedStart, _editor.TextLength), Math.Min(savedLen, _editor.TextLength));
        }
        finally
        {
            SendMessage(handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
            SendMessage(handle, EM_SETSCROLLPOS, IntPtr.Zero, ref scroll);
            _editor.Invalidate();
            _highlighting = false;
        }
    }

    private static Color TokenColor(string kind) => kind switch
    {
        "Comment" => Color.FromArgb(106, 153, 85),
        "String" => Color.FromArgb(206, 145, 120),
        "Number" => Color.FromArgb(181, 206, 168),
        "Keyword" => Color.FromArgb(197, 134, 192),
        "CardType" => Color.FromArgb(220, 220, 170),
        "Property" => Color.FromArgb(156, 220, 254),
        "Action" => Color.FromArgb(78, 201, 176),
        "Attribute" => Color.FromArgb(215, 186, 125),
        "Builtin" => Color.FromArgb(216, 160, 223),
        "Selector" => Color.FromArgb(181, 206, 168),
        _ => Fg,
    };

    // ── 注释切换 / 查找替换 ─────────────────────────────────────

    private void ToggleLineComment()
    {
        if (_editor.ReadOnly || _editor.TextLength == 0) { return; }
        if (!IsOrcMode && !IsOrcxScriptFile)
        {
            Note("JSON 不支持注释；新版 Orc / .orcx 文件可用 Ctrl+/ 切换注释。");
            return;
        }
        var text = _editor.Text;
        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var startLine = _editor.GetLineFromCharIndex(_editor.SelectionStart);
        var endPos = _editor.SelectionStart + Math.Max(0, _editor.SelectionLength - 1);
        var endLine = _editor.GetLineFromCharIndex(Math.Max(_editor.SelectionStart, endPos));
        startLine = Math.Clamp(startLine, 0, lines.Length - 1);
        endLine = Math.Clamp(endLine, startLine, lines.Length - 1);
        var allCommented = true;
        for (var i = startLine; i <= endLine; i++)
        {
            if (!lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal)) { allCommented = false; break; }
        }
        for (var i = startLine; i <= endLine; i++)
        {
            var line = lines[i];
            var indentLen = 0;
            while (indentLen < line.Length && (line[indentLen] == ' ' || line[indentLen] == '\t')) { indentLen++; }
            if (allCommented)
            {
                var rest = line[indentLen..];
                if (rest.StartsWith("// ", StringComparison.Ordinal)) { rest = rest[3..]; }
                else if (rest.StartsWith("//", StringComparison.Ordinal)) { rest = rest[2..]; }
                lines[i] = line[..indentLen] + rest;
            }
            else
            {
                lines[i] = line[..indentLen] + "// " + line[indentLen..];
            }
        }
        var caret = _editor.SelectionStart;
        _suppressSnippetAdjust = true;
        _editor.Text = string.Join(newline, lines);
        _editor.SelectionStart = Math.Min(caret, _editor.TextLength);
        _editor.SelectionLength = 0;
        _suppressSnippetAdjust = false;
    }

    private void ShowFindReplace()
    {
        if (_findDialog is { IsDisposed: false })
        {
            _findDialog.Activate();
            return;
        }
        var dlg = new Form
        {
            Text = "查找 / 替换", Width = 440, Height = 190, StartPosition = FormStartPosition.Manual,
            Location = new Point(Left + 100, Top + 90), BackColor = PanelBg, ForeColor = Fg,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
        };
        var findBox = new TextBox { Left = 100, Top = 16, Width = 310, Text = _editor.SelectedText };
        var replaceBox = new TextBox { Left = 100, Top = 52, Width = 310 };
        var matchCase = new CheckBox { Text = "区分大小写", Left = 100, Top = 86, AutoSize = true, ForeColor = Fg };
        var findBtn = new Button { Text = "查找下一个", Left = 100, Top = 118, Width = 96, BackColor = Color.FromArgb(45, 54, 62), ForeColor = Fg, FlatStyle = FlatStyle.Flat };
        var replaceBtn = new Button { Text = "替换", Left = 202, Top = 118, Width = 70, BackColor = Color.FromArgb(45, 54, 62), ForeColor = Fg, FlatStyle = FlatStyle.Flat };
        var allBtn = new Button { Text = "全部替换", Left = 278, Top = 118, Width = 90, BackColor = Color.FromArgb(47, 66, 72), ForeColor = Fg, FlatStyle = FlatStyle.Flat };
        dlg.Controls.AddRange(new Control[]
        {
            new Label { Text = "查找", Left = 16, Top = 20, AutoSize = true, ForeColor = Dim }, findBox,
            new Label { Text = "替换为", Left = 16, Top = 56, AutoSize = true, ForeColor = Dim }, replaceBox,
            matchCase, findBtn, replaceBtn, allBtn,
        });

        bool FindNext()
        {
            var needle = findBox.Text;
            if (needle.Length == 0) { return false; }
            var comparison = matchCase.Checked ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            var start = _editor.SelectionStart + _editor.SelectionLength;
            var idx = _editor.Text.IndexOf(needle, Math.Min(start, _editor.TextLength), comparison);
            if (idx < 0) { idx = _editor.Text.IndexOf(needle, 0, comparison); }
            if (idx < 0) { Note("未找到：" + needle); return false; }
            _editor.Select(idx, needle.Length);
            _editor.ScrollToCaret();
            _editor.Focus();
            return true;
        }

        findBtn.Click += (_, _) => FindNext();
        replaceBtn.Click += (_, _) =>
        {
            var needle = findBox.Text;
            var comparison = matchCase.Checked ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            if (needle.Length > 0 && _editor.SelectionLength == needle.Length
                && string.Equals(_editor.SelectedText, needle, comparison))
            {
                _editor.SelectedText = replaceBox.Text;
            }
            FindNext();
        };
        allBtn.Click += (_, _) =>
        {
            var needle = findBox.Text;
            if (needle.Length == 0) { return; }
            var comparison = matchCase.Checked ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            var text = _editor.Text;
            var sb = new StringBuilder(text.Length);
            var count = 0;
            var pos = 0;
            while (pos < text.Length)
            {
                var idx = text.IndexOf(needle, pos, comparison);
                if (idx < 0) { sb.Append(text, pos, text.Length - pos); break; }
                sb.Append(text, pos, idx - pos);
                sb.Append(replaceBox.Text);
                pos = idx + needle.Length;
                count++;
            }
            if (count > 0)
            {
                _suppressSnippetAdjust = true;
                _editor.Text = sb.ToString();
                _suppressSnippetAdjust = false;
                Note($"已替换 {count} 处");
            }
            else
            {
                Note("未找到：" + needle);
            }
        };

        _findDialog = dlg;
        dlg.FormClosed += (_, _) => _findDialog = null;
        dlg.Show(this);
    }

    /// <summary>自检：高亮、点号补全、keywords 补全、动作片段占位符跳转；结束后恢复编辑器状态。</summary>
    private void VerifyIdeSmoke()
    {
        var savedText = _editor.Text;
        var savedStart = _editor.SelectionStart;
        var savedLen = _editor.SelectionLength;
        var savedDirty = _dirty;
        var savedLoading = _loading;
        var savedReadOnly = _editor.ReadOnly;
        _loading = true;
        try
        {
            _centerTabs.SelectedIndex = 0;
            HideCompletion();
            _editor.ReadOnly = false;
            _editor.Text = "using Kards.Core;\n\nUnitCard.";
            _editor.SelectionStart = _editor.TextLength;
            _editor.SelectionLength = 0;
            HighlightEditorNow();
            if (OrcxOrcIde.Tokenize(_editor.Text, true, _actions).Count == 0)
            {
                throw new InvalidOperationException("语法高亮未产生 token");
            }
            UpdateCompletion(force: true);
            if (!_completionOpen)
            {
                throw new InvalidOperationException($"点号补全未弹出：tab={_centerTabs.SelectedIndex} panel={_codePanel is not null} ro={_editor.ReadOnly} orc={IsOrcMode} items={_completionItems.Count} text={_editor.Text.Replace("\n", "\\n")}");
            }
            var nameIdx = _completionItems.FindIndex(i => i.Label == "name");
            if (nameIdx < 0) { throw new InvalidOperationException("UnitCard. 补全缺少 name"); }
            _completionList.SelectedIndex = nameIdx;
            AcceptCompletion();
            if (!_editor.Text.Contains("UnitCard.name = \"\";", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("补全结果不正确：" + _editor.Text);
            }

            _editor.Text = "using Kards.Core;\n\nUnitCard.keywords = [ { gu";
            _editor.SelectionStart = _editor.TextLength;
            _editor.SelectionLength = 0;
            UpdateCompletion(force: true);
            var guardIdx = _completionItems.FindIndex(i => i.Label == "guard");
            if (guardIdx < 0) { throw new InvalidOperationException("keywords 补全缺少 guard"); }
            _completionList.SelectedIndex = guardIdx;
            AcceptCompletion();
            if (!_editor.Text.Contains("{ guard }", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("keywords 补全结果不正确：" + _editor.Text);
            }

            _editor.Text = "using Kards.Core;\n\n";
            _editor.SelectionStart = _editor.TextLength;
            _editor.SelectionLength = 0;
            UpdateCompletion(force: true);
            var dmgIdx = _completionItems.FindIndex(i => i.Label == "Std.Damage");
            if (dmgIdx < 0) { throw new InvalidOperationException("动作补全缺少 Std.Damage"); }
            _completionList.SelectedIndex = dmgIdx;
            AcceptCompletion();
            if (_snippetPlaceholders.Count < 2)
            {
                throw new InvalidOperationException("动作片段未生成占位符：" + _editor.Text);
            }
            var firstStart = _editor.SelectionStart;
            NextSnippetPlaceholder();
            if (_editor.SelectionStart == firstStart)
            {
                throw new InvalidOperationException("Tab 占位符未跳转到下一处");
            }
        }
        finally
        {
            HideCompletion();
            _snippetPlaceholders.Clear();
            _snippetIndex = -1;
            _editor.Text = savedText;
            _editor.SelectionStart = Math.Min(savedStart, _editor.TextLength);
            _editor.SelectionLength = Math.Min(savedLen, _editor.TextLength - _editor.SelectionStart);
            _editor.ReadOnly = savedReadOnly;
            _dirty = savedDirty;
            _loading = savedLoading;
        }
    }
}
