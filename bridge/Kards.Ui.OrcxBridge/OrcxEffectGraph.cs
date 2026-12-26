using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Kards.Ui.OrcxBridge;

/// <summary>节点图上的简单条件（编译为该 step 的 if: { lhs, op, rhs }）。</summary>
public sealed class OrcxGraphCondition
{
    public string Lhs { get; set; } = "";
    public string Op { get; set; } = "==";
    public string Rhs { get; set; } = "";
}

/// <summary>
/// 节点图节点。
/// Kind = "action"：调用一个动作（编译为一步 step，Args 为引脚字面值，连接到 bind 节点的引脚自动生成 bind + $v:&lt;pin&gt;）。
/// Kind = "bind"  ：取值表达式（如 $select(side=any;type=unit;count=1;pick=player)），连接到 action 引脚时绑定为 $v:&lt;pin&gt;。
/// Kind = "const" ：字面常量（连接到 action 引脚时直接作为该引脚值）。
/// </summary>
public sealed class OrcxGraphNode
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "action";
    public string Op { get; set; } = "";
    public string Title { get; set; } = "";
    public Dictionary<string, string> Args { get; set; } = new(StringComparer.Ordinal);
    public OrcxGraphCondition? Condition { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
}

/// <summary>节点图连线：从取值节点（bind/const）的输出端口连到动作节点的引脚。</summary>
public sealed class OrcxGraphEdge
{
    public string FromNodeId { get; set; } = "";
    public string FromPort { get; set; } = "value";
    public string ToNodeId { get; set; } = "";
    public string ToPort { get; set; } = "";
}

/// <summary>
/// 混合节点图模型（Studio 节点图视图的后端表示）。与 v5 结构化效果 steps 互转；
/// 无法无损表达的效果（body 语句、复杂 if、未知字段）标记 IsRepresentable=false 并保留原效果，绝不静默丢字段。
/// </summary>
public sealed class OrcxEffectGraph
{
    public string On { get; set; } = "deploy";
    public bool OncePerTurn { get; set; }
    public bool IsRepresentable { get; set; } = true;
    public string? UnrepresentableReason { get; set; }
    public JsonObject? EffectIf { get; set; }
    public JsonArray? Static { get; set; }
    public JsonObject? UnknownFields { get; set; }
    public List<OrcxGraphNode> Nodes { get; } = new();
    public List<OrcxGraphEdge> Edges { get; } = new();
}

/// <summary>节点图编译结果：可写回 OrcxDiyDocument.SetEffectSteps 的 steps 与诊断警告。</summary>
public sealed record OrcxGraphCompileResult(JsonArray Steps, IReadOnlyList<string> Warnings);

/// <summary>v5 结构化效果 steps ↔ 混合节点图 的编译/解析/预览（Trae 后端，Studio 节点图视图直接调用）。</summary>
public static class OrcxEffectGraphCompiler
{
    // ── 图 → steps ─────────────────────────────────────────────

    public static OrcxGraphCompileResult Compile(OrcxEffectGraph graph)
    {
        if (!graph.IsRepresentable)
        {
            throw new InvalidOperationException("该效果无法无损转成节点图：" + graph.UnrepresentableReason);
        }
        var warnings = new List<string>();
        var steps = new JsonArray();

        foreach (var node in graph.Nodes)
        {
            if (!string.Equals(node.Kind, "action", StringComparison.OrdinalIgnoreCase)) { continue; }
            if (string.IsNullOrWhiteSpace(node.Op))
            {
                warnings.Add($"节点 {node.Id} 尚未选择动作 op，已跳过。");
                continue;
            }

            var args = new JsonObject();
            var bind = new JsonObject();

            foreach (var kv in node.Args)
            {
                if (kv.Key.StartsWith("if.", StringComparison.Ordinal)) { continue; }
                args[kv.Key] = ParseLiteralOrRef(kv.Value);
            }

            foreach (var edge in graph.Edges)
            {
                if (!string.Equals(edge.ToNodeId, node.Id, StringComparison.Ordinal)) { continue; }
                if (string.IsNullOrWhiteSpace(edge.ToPort)) { continue; }
                var src = graph.Nodes.FirstOrDefault(n => string.Equals(n.Id, edge.FromNodeId, StringComparison.Ordinal));
                if (src is null) { continue; }

                if (string.Equals(src.Kind, "bind", StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrWhiteSpace(src.Op)) { warnings.Add($"取值节点 {src.Id} 为空，引脚 {edge.ToPort} 未绑定。"); continue; }
                    bind[edge.ToPort] = src.Op;
                    args[edge.ToPort] = "$v:" + edge.ToPort;
                }
                else if (string.Equals(src.Kind, "const", StringComparison.OrdinalIgnoreCase))
                {
                    args[edge.ToPort] = ParseLiteralOrRef(src.Op);
                }
                else
                {
                    warnings.Add($"节点 {node.Id} 的引脚 {edge.ToPort} 连到了非取值节点 {src.Id}（动作节点不能直接作为值输入），已忽略。");
                }
            }

            var step = new JsonObject { ["op"] = node.Op };
            if (bind.Count > 0) { step["bind"] = bind; }
            step["args"] = args;
            if (node.Condition is { } cond && !string.IsNullOrWhiteSpace(cond.Lhs))
            {
                step["if"] = new JsonObject
                {
                    ["lhs"] = cond.Lhs,
                    ["op"] = string.IsNullOrWhiteSpace(cond.Op) ? "==" : cond.Op,
                    ["rhs"] = ParseLiteralOrRef(cond.Rhs),
                };
            }
            steps.Add(step);
        }

        return new OrcxGraphCompileResult(steps, warnings);
    }

    /// <summary>把节点图编译成完整 effect 对象（保留 on/oncePerTurn/if/static/未知字段）。</summary>
    public static JsonObject CompileToEffect(OrcxEffectGraph graph)
    {
        var compiled = Compile(graph);
        var effect = new JsonObject
        {
            ["on"] = string.IsNullOrWhiteSpace(graph.On) ? "deploy" : graph.On,
            ["steps"] = compiled.Steps,
        };
        if (graph.OncePerTurn) { effect["oncePerTurn"] = true; }
        if (graph.EffectIf is not null) { effect["if"] = graph.EffectIf.DeepClone(); }
        if (graph.Static is not null) { effect["static"] = graph.Static.DeepClone(); }
        if (graph.UnknownFields is not null)
        {
            foreach (var kv in graph.UnknownFields) { effect[kv.Key] = kv.Value?.DeepClone(); }
        }
        return effect;
    }

    // ── effect → 图 ─────────────────────────────────────────────

    public static OrcxEffectGraph FromEffect(JsonNode? effect)
    {
        var graph = new OrcxEffectGraph();
        if (effect is null) { graph.On = "deploy"; return graph; }
        if (effect is not JsonObject obj)
        {
            graph.IsRepresentable = false;
            graph.UnrepresentableReason = "effect 不是对象。";
            return graph;
        }

        graph.On = obj["on"]?.ToString() ?? "deploy";
        graph.OncePerTurn = obj["oncePerTurn"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        graph.EffectIf = obj["if"] is JsonObject eif ? eif.DeepClone().AsObject() : null;
        graph.Static = obj["static"] is JsonArray st ? st.DeepClone().AsArray() : null;

        foreach (var kv in obj)
        {
            if (kv.Key is "on" or "steps" or "body" or "if" or "static" or "oncePerTurn" or "textZh") { continue; }
            graph.UnknownFields ??= new JsonObject();
            graph.UnknownFields[kv.Key] = kv.Value?.DeepClone();
        }

        if (obj.ContainsKey("body"))
        {
            graph.IsRepresentable = false;
            graph.UnrepresentableReason = "该效果使用 orc 语句 body；节点图不能无损改写它（保留原 body，请用代码视图或表单视图编辑）。";
            return graph;
        }
        if (obj["steps"] is not JsonArray steps)
        {
            graph.IsRepresentable = false;
            graph.UnrepresentableReason = "该效果没有 steps，无法转成节点图。";
            return graph;
        }

        var idx = 0;
        foreach (var item in steps)
        {
            idx++;
            if (item is not JsonObject step || step["op"] is not JsonValue opv || string.IsNullOrWhiteSpace(opv.ToString()))
            {
                graph.IsRepresentable = false;
                graph.UnrepresentableReason = $"第 {idx} 步缺少 op，无法转成节点图。";
                return graph;
            }
            foreach (var kv in step)
            {
                if (kv.Key is "op" or "args" or "bind" or "if") { continue; }
                graph.IsRepresentable = false;
                graph.UnrepresentableReason = $"第 {idx} 步包含节点图未支持的字段 \"{kv.Key}\"，为避免丢字段已保留原 steps。";
                return graph;
            }

            var nodeId = "n" + idx.ToString(CultureInfo.InvariantCulture);
            var node = new OrcxGraphNode { Id = nodeId, Kind = "action", Op = opv.ToString() };

            if (step["args"] is JsonObject args)
            {
                foreach (var kv in args) { node.Args[kv.Key] = StringifyValue(kv.Value); }
            }
            if (step["bind"] is JsonObject bind)
            {
                foreach (var kv in bind)
                {
                    var expr = StringifyValue(kv.Value);
                    var bindId = nodeId + "_bind_" + kv.Key;
                    graph.Nodes.Add(new OrcxGraphNode { Id = bindId, Kind = "bind", Op = expr, Title = kv.Key });
                    graph.Edges.Add(new OrcxGraphEdge { FromNodeId = bindId, FromPort = "value", ToNodeId = nodeId, ToPort = kv.Key });
                    node.Args[kv.Key] = "$v:" + kv.Key;
                }
            }
            if (step["if"] is { } ifNode)
            {
                if (ifNode is JsonObject ifObj && ifObj["lhs"] is not null && ifObj["op"] is not null && ifObj["rhs"] is not null && ifObj.Count == 3)
                {
                    node.Condition = new OrcxGraphCondition
                    {
                        Lhs = StringifyValue(ifObj["lhs"]),
                        Op = StringifyValue(ifObj["op"]),
                        Rhs = StringifyValue(ifObj["rhs"]),
                    };
                }
                else
                {
                    graph.IsRepresentable = false;
                    graph.UnrepresentableReason = $"第 {idx} 步使用复杂 if 条件（all/any/not），节点图暂不支持，已保留原 steps。";
                    return graph;
                }
            }
            graph.Nodes.Add(node);
        }
        return graph;
    }

    // ── 代码预览 ────────────────────────────────────────────────

    /// <summary>生成只读 orc 风格预览（含触发、条件与绑定说明），供节点图视图展示。</summary>
    public static string ToOrcPreview(OrcxEffectGraph graph)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"// 触发：{graph.On}{(graph.OncePerTurn ? "（每回合一次）" : "")}");
        if (!graph.IsRepresentable)
        {
            sb.AppendLine("// [不可无损转图] " + graph.UnrepresentableReason);
            return sb.ToString();
        }
        if (graph.EffectIf is not null) { sb.AppendLine("// 触发条件（effect.if，原样保留）：" + graph.EffectIf.ToJsonString()); }
        var stepNo = 0;
        foreach (var node in graph.Nodes)
        {
            if (!string.Equals(node.Kind, "action", StringComparison.OrdinalIgnoreCase)) { continue; }
            stepNo++;
            var parts = new List<string>();
            foreach (var kv in node.Args)
            {
                if (kv.Key.StartsWith("if.", StringComparison.Ordinal)) { continue; }
                parts.Add($"{kv.Key}={kv.Value}");
            }
            foreach (var edge in graph.Edges)
            {
                if (!string.Equals(edge.ToNodeId, node.Id, StringComparison.Ordinal)) { continue; }
                var src = graph.Nodes.FirstOrDefault(n => string.Equals(n.Id, edge.FromNodeId, StringComparison.Ordinal));
                if (src is null) { continue; }
                if (string.Equals(src.Kind, "bind", StringComparison.OrdinalIgnoreCase))
                {
                    parts.Add($"{edge.ToPort}=$v:{edge.ToPort}  // 取值：{src.Op}");
                }
            }
            var cond = node.Condition is { } c && !string.IsNullOrWhiteSpace(c.Lhs) ? $"  若 {c.Lhs} {c.Op} {c.Rhs}" : "";
            sb.AppendLine($"{stepNo}. {node.Op}({string.Join(", ", parts)}){cond}");
        }
        return sb.ToString();
    }

    // ── 校验（配合动作目录）─────────────────────────────────────

    /// <summary>校验节点图与动作目录是否一致（未知 op、缺必填引脚、未知引脚），返回问题列表。</summary>
    public static IReadOnlyList<string> Validate(OrcxEffectGraph graph, IReadOnlyList<OrcxActionInfo> catalog)
    {
        var issues = new List<string>();
        if (!graph.IsRepresentable)
        {
            issues.Add("该效果不可无损转成节点图：" + graph.UnrepresentableReason);
            return issues;
        }
        var byOp = catalog.ToDictionary(a => a.Op, StringComparer.Ordinal);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in graph.Nodes)
        {
            if (string.IsNullOrWhiteSpace(node.Id) || !seenIds.Add(node.Id)) { issues.Add($"节点 Id 为空或重复：{node.Id}"); }
            if (string.Equals(node.Kind, "action", StringComparison.OrdinalIgnoreCase))
            {
                if (!byOp.TryGetValue(node.Op ?? "", out var info))
                {
                    issues.Add($"节点 {node.Id}：未知动作 \"{node.Op}\"（不在当前动作目录中）。");
                    continue;
                }
                foreach (var pin in info.Pins)
                {
                    var filled = node.Args.TryGetValue(pin.Name, out var v) && !string.IsNullOrWhiteSpace(v)
                                 || graph.Edges.Any(e => e.ToNodeId == node.Id && e.ToPort == pin.Name);
                    if (pin.Required && !filled) { issues.Add($"节点 {node.Id}（{info.Title}）：缺少必填引脚 \"{pin.Label}\"（{pin.Name}）。"); }
                }
                var known = info.Pins.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
                foreach (var key in node.Args.Keys)
                {
                    if (!known.Contains(key)) { issues.Add($"节点 {node.Id}（{info.Title}）：未知引脚 \"{key}\"。"); }
                }
            }
            else if (string.Equals(node.Kind, "bind", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(node.Op)) { issues.Add($"取值节点 {node.Id} 表达式为空。"); }
            }
        }
        foreach (var edge in graph.Edges)
        {
            if (!graph.Nodes.Any(n => n.Id == edge.FromNodeId)) { issues.Add($"连线引用了不存在的起点节点 {edge.FromNodeId}。"); }
            if (!graph.Nodes.Any(n => n.Id == edge.ToNodeId)) { issues.Add($"连线引用了不存在的终点节点 {edge.ToNodeId}。"); }
        }
        return issues;
    }

    // ── 内部工具 ────────────────────────────────────────────────

    private static string StringifyValue(JsonNode? node)
    {
        if (node is null) { return "null"; }
        if (node is JsonValue v)
        {
            if (v.TryGetValue<string>(out var s)) { return s; }
            return v.ToJsonString();
        }
        return node.ToJsonString();
    }

    private static JsonNode? ParseLiteralOrRef(string? raw)
    {
        var t = raw?.Trim() ?? "";
        if (t.Length == 0) { return JsonValue.Create(""); }
        if (t == "true") { return JsonValue.Create(true); }
        if (t == "false") { return JsonValue.Create(false); }
        if (t == "null") { return null; }
        if (long.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) { return JsonValue.Create(l); }
        if (t.Length >= 2 && t[0] == '"' && t[^1] == '"') { return JsonValue.Create(t[1..^1]); }
        return JsonValue.Create(t);
    }
}
