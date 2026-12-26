using System.Text;
using System.Text.Json.Nodes;
using Kards.Ui.OrcxBridge;

namespace OrC.Studio;

public sealed partial class StudioMainForm
{
    private string? _pendingOrcSource;

    private bool IsOrcMode
    {
        get
        {
            // 空文件/纯空白也按新版 Orc 处理，避免被旧 JSON 校验拦住而无法打开表单和节点图。
            var trimmed = _editor.Text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            return trimmed.Length == 0 || trimmed[0] != '{';
        }
    }

    private bool TryGetDiyDocument(out OrcxDiyDocument? doc, out string error)
    {
        doc = null;
        error = "";
        if (IsOrcMode)
        {
            // 容错解析：不要求整卡先编译通过，只要源码里有头部/方法即可打开表单和节点图。
            doc = OrcxOrcDocument.Parse(_editor.Text).ToTolerantDiyDocument();
            return true;
        }
        try
        {
            doc = OrcxDiyDocument.Parse(_editor.Text);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private string CurrentCardId()
    {
        try
        {
            if (IsOrcMode)
            {
                var id = OrcxOrcDocument.Parse(_editor.Text).GetHeadText("id");
                if (id.Length > 0) { return id; }
                var compiled = _service.CompileOrcSource(_editor.Text, activeProject?.RootPath);
                return compiled.Card?.Head.Id ?? "";
            }
            return OrcxDiyDocument.Parse(_editor.Text).GetHeadText("id");
        }
        catch
        {
            return "";
        }
    }

    private void ApplyFormToOrc(OrcxOrcDocument orc)
    {
        if (!_formDirty) { return; }
        foreach (var k in _formFields.Keys)
        {
            var value = GetFormText(k);
            if (value == _original.GetValueOrDefault(k)) { continue; }
            if (k is "cost" or "opCost" or "attack" or "defense")
            {
                if (!int.TryParse(value, out var n) || n < 0) { throw new InvalidDataException(k + " 必须是非负整数"); }
                orc.SetHeadInt(k, n);
            }
            else if (k == "keywords")
            {
                orc.SetKeywords(value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }
            else if (k == "unitTypes")
            {
                orc.SetUnitTypes(value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }
            else if (k == "type")
            {
                orc.SetCardType(value);
            }
            else
            {
                orc.SetHeadText(k, value);
            }
        }
        if (_formBody.Text != _original.GetValueOrDefault("body"))
        {
            orc.SetEffectBody(0, _formBody.Text);
        }
    }

    private void ApplyGraphToOrc(OrcxOrcDocument orc)
    {
        if (!_graphDirty) { return; }
        if (_canvas.Graph.Nodes.Any(n => n.Kind != "action" && !_canvas.Graph.Edges.Any(e => e.FromNodeId == n.Id)))
        {
            throw new InvalidDataException("请连接或移除未使用的数据节点");
        }
        var errors = OrcxEffectGraphCompiler.Validate(_canvas.Graph, _actions);
        if (errors.Count > 0) { throw new InvalidDataException(errors[0]); }
        var warnings = OrcxEffectGraphCompiler.Compile(_canvas.Graph).Warnings;
        if (warnings.Count > 0) { throw new InvalidDataException(warnings[0]); }
        var effect = OrcxEffectGraphCompiler.CompileToEffect(_canvas.Graph, _actions);
        if (!orc.SetEffectFromJson(_effect, effect, out var diagnostics))
        {
            var first = diagnostics.FirstOrDefault(d => d.Severity == "error")?.Message ?? "节点图无法写入 Orc 源码";
            throw new InvalidDataException(first);
        }
    }

    private OrcxDiyDocument BuildOrcDraft(out string newSource)
    {
        var orc = OrcxOrcDocument.Parse(_editor.Text);
        ApplyFormToOrc(orc);
        ApplyGraphToOrc(orc);
        newSource = orc.ToSource();
        var compiled = _service.CompileOrcSource(newSource, activeProject?.RootPath);
        if (!compiled.Ok || compiled.Document is null)
        {
            var first = compiled.Diagnostics.FirstOrDefault(d => d.Severity == "error")?.Message ?? "Orc 源码编译失败";
            throw new InvalidDataException(first);
        }
        return compiled.Document;
    }

    private bool FlushOrc()
    {
        if (!_formDirty && !_graphDirty) { return true; }
        try
        {
            if (_editor.ReadOnly) { throw new InvalidDataException("只读来源"); }
            var orc = OrcxOrcDocument.Parse(_editor.Text);
            ApplyFormToOrc(orc);
            ApplyGraphToOrc(orc);
            var newSource = orc.ToSource();
            if (_graphDirty) { RememberGraph(orc.ToTolerantDiyDocument()); }
            if (_formDirty) { SnapshotForm(); }
            _graphDirty = false;
            _editor.Text = newSource;
            Note("已同步到 Orc 源码，Ctrl+S 保存");
            return true;
        }
        catch (Exception ex)
        {
            Note("已保留当前编辑 · " + ex.Message);
            return false;
        }
    }

    private void RefreshStructurePreview()
    {
        if (!IsOrcMode)
        {
            _structureBox.Text = OrcxDiyStructurePreview.Build(_editor.Text);
            return;
        }
        var orc = OrcxOrcDocument.Parse(_editor.Text);
        var sb = new StringBuilder();
        sb.AppendLine($"Orc 卡牌结构（{orc.CardType}）");
        foreach (var key in new[] { "id", "name", "faction", "rarity", "cost", "opCost", "attack", "defense", "unitTypes", "keywords", "text", "flavor" })
        {
            var value = key switch
            {
                "cost" or "opCost" or "attack" or "defense" => orc.GetHeadInt(key).ToString(),
                "unitTypes" => string.Join(", ", orc.GetUnitTypes()),
                "keywords" => string.Join(", ", orc.GetKeywords()),
                _ => orc.GetHeadText(key),
            };
            if (value.Length > 0) { sb.AppendLine($"  {key}: {value}"); }
        }
        if (orc.EffectCount == 0)
        {
            sb.AppendLine("  效果方法：无（可直接切到节点图添加动作，应用后自动写入 void Deploy() 等 Orc 方法）");
            _structureBox.Text = sb.ToString();
            return;
        }
        for (var i = 0; i < orc.Methods.Count; i++)
        {
            var m = orc.Methods[i];
            var attrs = (m.OncePerTurn ? " [OncePerTurn]" : "") + (m.IsStatic ? " [StaticEffect]" : "");
            sb.AppendLine();
            sb.AppendLine($"方法 {i + 1} · 触发 {m.Trigger} · {m.MethodName}(){attrs}");
            var body = orc.GetEffectBody(m.Index);
            if (body.Length == 0)
            {
                sb.AppendLine("  （空方法体）");
                continue;
            }
            foreach (var line in body.Split('\n')) { sb.AppendLine("  " + line); }
            var graph = orc.GetEffectGraphTolerant(i, _actions);
            if (graph.IsRepresentable)
            {
                sb.AppendLine("  ── 节点图可表达 ──");
                foreach (var line in OrcxEffectGraphCompiler.ToOrcPreview(graph, _actions).Split('\n'))
                {
                    if (line.Length > 0) { sb.AppendLine("  " + line); }
                }
            }
            else if (!string.IsNullOrEmpty(graph.UnrepresentableReason))
            {
                sb.AppendLine("  ── 仅代码可编辑：" + graph.UnrepresentableReason + " ──");
            }
        }
        _structureBox.Text = sb.ToString();
    }

    private void ConvertCurrentJsonToOrc()
    {
        if (!Flush()) { return; }
        if (IsOrcMode) { WarnText("当前文件已经是新版 Orc 源码。"); return; }
        if (_editor.ReadOnly || (_currentFilePath is not null && _service.IsReadOnlySourcePath(_currentFilePath)))
        {
            WarnText("只读来源不能直接转换，请先复制到我的散卡或工程。");
            return;
        }
        var source = _service.ConvertJsonToOrcSource(_editor.Text, out var diagnostics, activeProject?.RootPath);
        var errors = diagnostics.Where(d => d.Severity == "error").ToList();
        if (errors.Count > 0)
        {
            ShowErrors(errors.Select(d => $"第 {d.Line} 行 [{d.Code}] {d.Message}").ToList());
            _statusLabel.Text = $"✘ 无法无损转为 Orc 源码（{errors.Count} 项，详见错误列表）";
            return;
        }
        _editor.Text = source;
        _dirty = true;
        UpdateTitle();
        ShowErrors(diagnostics.Where(d => d.Severity == "warning").Select(d => $"第 {d.Line} 行 [warning] {d.Message}").ToList());
        _statusLabel.Text = "已转为新版 Orc 源码，Ctrl+S 保存";
    }

    private void ValidateCurrentDetailed()
    {
        if (!Flush()) { return; }
        if (_currentFilePath is null) { return; }
        var diagnostics = _service.ValidateSourceTextDetailed(_currentFilePath, _editor.Text, activeProject?.RootPath);
        var lines = diagnostics.Select(d =>
            (d.Severity == "warning" ? "⚠ " : "") +
            (d.Line > 0 ? $"第 {d.Line} 行 " : "") +
            $"[{d.Code}] {d.Message}").ToList();
        ShowErrors(lines);
        var failure=diagnostics.FirstOrDefault(d=>d.Severity!="warning"&&d.Line>0);
        if(failure!=null){
            _errorList.SelectedIndex=Array.IndexOf(diagnostics.ToArray(),failure);
            JumpFromSelectedError();
        }
        var errors = diagnostics.Count(d => d.Severity != "warning");
        var warnings = diagnostics.Count(d => d.Severity == "warning");
        _statusLabel.Text = errors == 0
            ? (warnings == 0 ? "✔ 编译/脚本校验通过" : $"✔ 校验通过（{warnings} 条警告）")
            : $"✘ 校验未通过（{errors} 项，双击可跳行）";
    }
}
