using System.Text.Json.Nodes;

namespace Kards.Ui.OrcxBridge;

/// <summary>
/// 结构化节点图诊断：比字符串版 <see cref="OrcxEffectGraphCompiler.Validate(OrcxEffectGraph, IReadOnlyList{OrcxActionInfo})"/>
/// 多带 NodeId / StepIndex / SourceLine / GroupId，供 Studio 点击错误直接定位到源节点并跳行。
/// </summary>
public sealed record OrcxGraphDiagnostic(
    string Severity, string Code, string Message,
    string? NodeId = null, int? StepIndex = null, int? SourceLine = null, string? GroupId = null);

/// <summary>节点图步骤定位条目：编译出的第 StepIndex 步（0 起）对应哪个节点/坐标/源行/绑定取值节点。</summary>
public sealed record OrcxGraphStepLocation(
    int StepIndex, string NodeId, string Op, string? Title,
    float X, float Y, int? SourceLine, IReadOnlyList<string> BindNodeIds);

public static partial class OrcxEffectGraphCompiler
{
    // ── 结构化诊断 ──────────────────────────────────────────────

    /// <summary>
    /// 校验节点图（动作目录 + 共享子图库 + 分组），返回带节点/步骤/源行定位的结构化诊断。
    /// 共享子图会先尝试展开；展开失败（缺失/循环/缺输入）时给出错误并继续校验原图其余部分。
    /// </summary>
    public static IReadOnlyList<OrcxGraphDiagnostic> Diagnose(
        OrcxEffectGraph graph, IReadOnlyList<OrcxActionInfo> catalog, OrcxSharedSubgraphLibrary? library = null)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(catalog);
        var diags = new List<OrcxGraphDiagnostic>();
        if (!graph.IsRepresentable)
        {
            diags.Add(new OrcxGraphDiagnostic("error", "graph.unrepresentable", "该效果不可无损转成节点图：" + graph.UnrepresentableReason));
            return diags;
        }

        var hasSubgraphNodes = graph.Nodes.Any(IsSubgraphNode);
        OrcxEffectGraph effective = graph;
        if (hasSubgraphNodes)
        {
            if (library is null)
            {
                foreach (var sn in graph.Nodes.Where(IsSubgraphNode))
                {
                    diags.Add(new OrcxGraphDiagnostic(
                        "error", "subgraph.missing",
                        $"节点 {sn.Id} 引用了共享子图 \"{sn.Op}\"，但未提供共享子图库。",
                        NodeId: sn.Id, SourceLine: sn.SourceLine));
                }
            }
            else
            {
                try
                {
                    effective = ExpandSubgraphs(graph, library);
                }
                catch (InvalidOperationException ex)
                {
                    diags.Add(new OrcxGraphDiagnostic("error", "subgraph.expandFailed", ex.Message));
                }
            }
        }

        var stepIndexByNode = new Dictionary<string, int>(StringComparer.Ordinal);
        var stepIndex = 0;
        foreach (var n in effective.Nodes)
        {
            if (IsActionNode(n) && !string.IsNullOrWhiteSpace(n.Op))
            {
                stepIndexByNode[n.Id] = stepIndex++;
            }
        }

        var byOp = catalog.ToDictionary(a => a.Op, StringComparer.Ordinal);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in effective.Nodes)
        {
            if (IsSubgraphNode(node)) { continue; }
            var callerId = MapToCallerNodeId(graph, node.Id);
            int? nodeStep = stepIndexByNode.TryGetValue(node.Id, out var si) ? si : null;
            if (nodeStep is null && (IsBindNode(node) || IsConstNode(node)))
            {
                // 取值节点定位到它喂给的第一个动作步骤
                foreach (var edge in effective.Edges)
                {
                    if (!string.Equals(edge.FromNodeId, node.Id, StringComparison.Ordinal)) { continue; }
                    if (stepIndexByNode.TryGetValue(edge.ToNodeId, out var targetStep))
                    {
                        nodeStep = targetStep;
                        break;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(node.Id) || !seenIds.Add(node.Id))
            {
                diags.Add(new OrcxGraphDiagnostic("error", "node.duplicateId", $"节点 Id 为空或重复：{node.Id}", NodeId: callerId, StepIndex: nodeStep, SourceLine: node.SourceLine));
            }

            if (IsActionNode(node))
            {
                if (!byOp.TryGetValue(node.Op ?? "", out var info))
                {
                    diags.Add(new OrcxGraphDiagnostic(
                        "error", "node.unknownOp",
                        $"节点 {callerId}：未知动作 \"{node.Op}\"（不在当前动作目录中）。",
                        NodeId: callerId, StepIndex: nodeStep, SourceLine: node.SourceLine));
                    continue;
                }
                foreach (var pin in info.Pins)
                {
                    var filled = node.Args.TryGetValue(pin.Name, out var v) && !string.IsNullOrWhiteSpace(v)
                                 || effective.Edges.Any(e => e.ToNodeId == node.Id && e.ToPort == pin.Name
                                                             && effective.Nodes.Any(src => src.Id == e.FromNodeId
                                                                                           && (IsBindNode(src) || IsConstNode(src))));
                    if (pin.Required && !filled)
                    {
                        diags.Add(new OrcxGraphDiagnostic(
                            "error", "pin.missingRequired",
                            $"节点 {callerId}（{info.Title}/{info.Op}）：缺少必填引脚 \"{pin.Label}\"（{pin.Name}）。",
                            NodeId: callerId, StepIndex: nodeStep, SourceLine: node.SourceLine));
                    }
                }
                var known = info.Pins.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
                foreach (var key in node.Args.Keys)
                {
                    if (!known.Contains(key))
                    {
                        diags.Add(new OrcxGraphDiagnostic(
                            "error", "pin.unknown",
                            $"节点 {callerId}（{info.Title}/{info.Op}）：未知引脚 \"{key}\"。",
                            NodeId: callerId, StepIndex: nodeStep, SourceLine: node.SourceLine));
                    }
                }
            }
            else if (IsBindNode(node))
            {
                if (string.IsNullOrWhiteSpace(node.Op))
                {
                    diags.Add(new OrcxGraphDiagnostic(
                        "error", "bind.empty", $"取值节点 {callerId} 表达式为空。",
                        NodeId: callerId, StepIndex: nodeStep, SourceLine: node.SourceLine));
                }
            }

            if (node.RawCondition is { Count: 0 })
            {
                diags.Add(new OrcxGraphDiagnostic(
                    "error", "condition.empty", $"节点 {callerId} 的 if 条件为空。",
                    NodeId: callerId, StepIndex: nodeStep, SourceLine: node.SourceLine));
            }
        }

        foreach (var edge in effective.Edges)
        {
            if (!effective.Nodes.Any(n => n.Id == edge.FromNodeId))
            {
                diags.Add(new OrcxGraphDiagnostic("error", "edge.dangling", $"连线引用了不存在的起点节点 {edge.FromNodeId}。"));
            }
            if (!effective.Nodes.Any(n => n.Id == edge.ToNodeId))
            {
                diags.Add(new OrcxGraphDiagnostic("error", "edge.dangling", $"连线引用了不存在的终点节点 {edge.ToNodeId}。"));
            }
        }

        foreach (var issue in OrcxEffectGraphGroups.ValidateGroups(graph))
        {
            diags.Add(new OrcxGraphDiagnostic("error", "group.invalid", issue));
        }

        return diags;
    }

    private static string MapToCallerNodeId(OrcxEffectGraph original, string effectiveNodeId)
    {
        foreach (var n in original.Nodes.OrderByDescending(n => n.Id.Length))
        {
            if (string.Equals(effectiveNodeId, n.Id, StringComparison.Ordinal)) { return n.Id; }
            if (effectiveNodeId.StartsWith(n.Id + "_", StringComparison.Ordinal)) { return n.Id; }
        }
        return effectiveNodeId;
    }

    // ── 源节点定位 / step ↔ 节点映射 ─────────────────────────────

    /// <summary>按编译顺序列出每个 step 对应的源节点、坐标、源行与绑定取值节点（只统计会编译成 step 的动作节点）。</summary>
    public static IReadOnlyList<OrcxGraphStepLocation> MapSteps(OrcxEffectGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var result = new List<OrcxGraphStepLocation>();
        var index = 0;
        foreach (var node in graph.Nodes)
        {
            if (!IsActionNode(node) || string.IsNullOrWhiteSpace(node.Op)) { continue; }
            var bindIds = new List<string>();
            foreach (var edge in graph.Edges)
            {
                if (!string.Equals(edge.ToNodeId, node.Id, StringComparison.Ordinal)) { continue; }
                var src = graph.Nodes.FirstOrDefault(n => string.Equals(n.Id, edge.FromNodeId, StringComparison.Ordinal));
                if (src is null) { continue; }
                if ((IsBindNode(src) || IsConstNode(src)) && !bindIds.Contains(src.Id, StringComparer.Ordinal))
                {
                    bindIds.Add(src.Id);
                }
            }
            result.Add(new OrcxGraphStepLocation(
                index, node.Id, node.Op,
                string.IsNullOrWhiteSpace(node.Title) ? null : node.Title,
                node.X, node.Y, node.SourceLine, bindIds));
            index++;
        }
        return result;
    }

    /// <summary>节点 → 编译步骤序号（0 起）；bind/const 节点返回它喂给的第一个动作步骤；找不到返回 null。</summary>
    public static int? FindStepIndexForNode(OrcxEffectGraph graph, string nodeId)
    {
        var map = MapSteps(graph);
        var direct = map.FirstOrDefault(s => string.Equals(s.NodeId, nodeId, StringComparison.Ordinal));
        if (direct is not null) { return direct.StepIndex; }
        var viaBind = map.FirstOrDefault(s => s.BindNodeIds.Contains(nodeId, StringComparer.Ordinal));
        return viaBind?.StepIndex;
    }

    /// <summary>编译步骤序号（0 起）→ 源节点 id；越界返回 null。</summary>
    public static string? FindNodeIdForStep(OrcxEffectGraph graph, int stepIndex)
        => MapSteps(graph).FirstOrDefault(s => s.StepIndex == stepIndex)?.NodeId;

    /// <summary>编译步骤序号（0 起）→ 完整定位条目；越界返回 null。</summary>
    public static OrcxGraphStepLocation? LocateStep(OrcxEffectGraph graph, int stepIndex)
        => MapSteps(graph).FirstOrDefault(s => s.StepIndex == stepIndex);

    /// <summary>源节点定位：按 body 行号（1 起）找到对应动作节点；找不到返回 null。</summary>
    public static OrcxGraphNode? FindNodeAtSourceLine(OrcxEffectGraph graph, int line)
        => graph.Nodes.FirstOrDefault(n => IsActionNode(n) && n.SourceLine == line);

    /// <summary>源节点定位：节点 id → 源 body 行号（1 起）；bind/const 节点取它喂给的第一个动作节点；无源行返回 null。</summary>
    public static int? FindSourceLineForNode(OrcxEffectGraph graph, string nodeId)
    {
        var node = graph.Nodes.FirstOrDefault(n => string.Equals(n.Id, nodeId, StringComparison.Ordinal));
        if (node is null) { return null; }
        if (node.SourceLine is not null) { return node.SourceLine; }
        foreach (var edge in graph.Edges)
        {
            if (!string.Equals(edge.FromNodeId, nodeId, StringComparison.Ordinal)) { continue; }
            var target = graph.Nodes.FirstOrDefault(n => string.Equals(n.Id, edge.ToNodeId, StringComparison.Ordinal));
            if (target?.SourceLine is not null) { return target.SourceLine; }
        }
        return null;
    }
}
