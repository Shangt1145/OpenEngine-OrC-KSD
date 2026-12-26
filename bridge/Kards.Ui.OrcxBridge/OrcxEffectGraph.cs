using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Orc.OrcToolchain;
using Orc.Orcx;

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
/// Kind = "action"  ：调用一个动作（编译为一步 step，Args 为引脚字面值，连接到 bind 节点的引脚自动生成 bind + $v:&lt;pin&gt;）。
/// Kind = "bind"    ：取值表达式（如 $select(side=any;type=unit;count=1;pick=player)），连接到 action 引脚时绑定为 $v:&lt;pin&gt;。
/// Kind = "const"   ：字面常量（连接到 action 引脚时直接作为该引脚值）。
/// Kind = "subgraph"：共享子图引用（Op = 子图 id，Args/连线提供子图输入；编译前由 <see cref="OrcxEffectGraphCompiler.ExpandSubgraphs"/> 展开）。
/// </summary>
public sealed class OrcxGraphNode
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "action";
    public string Op { get; set; } = "";
    public string Title { get; set; } = "";
    public Dictionary<string, string> Args { get; set; } = new(StringComparer.Ordinal);
    public OrcxGraphCondition? Condition { get; set; }

    /// <summary>复杂 if 条件（all/any/not 等）原样保留；设置后编译时优先于 <see cref="Condition"/>。</summary>
    public JsonObject? RawCondition { get; set; }

    /// <summary>该 step 上节点图未识别的额外字段，编译时原样写回，绝不丢失。</summary>
    public JsonObject? ExtraFields { get; set; }

    /// <summary>源节点定位：body 文本中该动作所在行（1 起）；steps 来源为 null。</summary>
    public int? SourceLine { get; set; }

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
/// 混合节点图模型（Studio 节点图视图的后端表示）。与 v5 结构化效果 steps / orc 语句 body 互转；
/// 无法无损表达的效果（解析失败的 body、复杂 if、未知 step 字段）标记 IsRepresentable=false 并保留原效果，绝不静默丢字段。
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
    public string? TextZh { get; set; }

    /// <summary>效果原始写法："body"（orc 语句）/ "steps"（结构化）/ "static"（纯静态）。</summary>
    public string SourceFormat { get; set; } = "steps";

    /// <summary>原始 body 文本（SourceFormat=body 时）。图未改动时回写原样返回，保留注释与排版。</summary>
    public string? OriginalBody { get; set; }

    /// <summary>解析图时的原始 steps 深拷贝，用于判断图是否被改动。</summary>
    public JsonArray? OriginalSteps { get; set; }

    public List<OrcxGraphNode> Nodes { get; } = new();
    public List<OrcxGraphEdge> Edges { get; } = new();

    /// <summary>
    /// 分组/文件夹（只改变组织方式，不参与编译；合并/解组前后编译结果完全一致）。
    /// 支持嵌套（ParentId）与自动跨边界引脚（<see cref="OrcxEffectGraphGroups.GetBoundaryPins"/>）。
    /// </summary>
    public List<OrcxGraphGroup> Groups { get; } = new();
}

/// <summary>节点图编译结果：可写回 OrcxDiyDocument.SetEffectSteps 的 steps 与诊断警告。</summary>
public sealed record OrcxGraphCompileResult(JsonArray Steps, IReadOnlyList<string> Warnings);

/// <summary>
/// v5 结构化效果 steps / orc 语句 body ↔ 混合节点图 的编译/解析/预览/校验（Trae 后端，Studio 节点图视图直接调用）。
/// 传入动作目录（<c>OrcxV5ContentService.GetActionCatalog()</c>）后：
///   - 现有 orc body 效果也能解析成节点图并生成可用的 orc 代码预览；
///   - CompileToEffect 对原为 body 的效果优先回写 body（未改动时原样返回保留注释），否则回写 steps；
///   - ToOrcPreview 输出中文动作标题 + 引脚标签 的 orc 语句。
/// </summary>
public static partial class OrcxEffectGraphCompiler
{
    // ── 图 → steps / effect ─────────────────────────────────────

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
            if (string.Equals(node.Kind, "subgraph", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"节点 {node.Id} 引用了共享子图 \"{node.Op}\"，但未提供共享子图库，已跳过。");
                continue;
            }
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
                    // 投影后的 bind 节点用 Title 保留原 bind 键名（当 bind 键与 args 引脚名不一致时，边可投影到真实参数引脚）。
                    var bindKey = string.IsNullOrWhiteSpace(src.Title) ? edge.ToPort : src.Title;
                    bind[bindKey] = src.Op;
                    // 若某个参数已引用 $v:<bindKey>（如 args.target = "$v:t"），沿用该引用，不额外生成同名的参数键
                    var alreadyReferenced = node.Args.Any(kv =>
                        string.Equals(kv.Value, "$v:" + bindKey, StringComparison.Ordinal));
                    if (!alreadyReferenced) { args[edge.ToPort] = "$v:" + bindKey; }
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
            if (node.RawCondition is not null)
            {
                step["if"] = node.RawCondition.DeepClone();
            }
            else if (node.Condition is { } cond && !string.IsNullOrWhiteSpace(cond.Lhs))
            {
                step["if"] = new JsonObject
                {
                    ["lhs"] = cond.Lhs,
                    ["op"] = string.IsNullOrWhiteSpace(cond.Op) ? "==" : cond.Op,
                    ["rhs"] = ParseLiteralOrRef(cond.Rhs),
                };
            }
            if (node.ExtraFields is not null)
            {
                foreach (var kv in node.ExtraFields)
                {
                    if (kv.Key is "op" or "args" or "bind" or "if") { continue; }
                    step[kv.Key] = kv.Value?.DeepClone();
                }
            }
            steps.Add(step);
        }

        return new OrcxGraphCompileResult(steps, warnings);
    }

    /// <summary>一条 bind 投影：bind 节点及其键名，投影到目标动作节点的真实参数引脚（若存在）。</summary>
    public sealed record OrcxBindProjection(string BindNodeId, string BindKey, string ActionNodeId, string? ArgKey);

    /// <summary>
    /// 评估 bind 键与 args 名不一致时的投影关系：args 里以 "$v:&lt;bindKey&gt;" 引用的引脚名即真实参数引脚。
    /// 不修改原图；供 Studio 在连线上显示 bind 键与目标参数的对应关系。
    /// </summary>
    public static IReadOnlyList<OrcxBindProjection> GetBindProjections(OrcxEffectGraph graph)
    {
        var list = new List<OrcxBindProjection>();
        foreach (var edge in graph.Edges)
        {
            var src = graph.Nodes.FirstOrDefault(n => string.Equals(n.Id, edge.FromNodeId, StringComparison.Ordinal));
            var dst = graph.Nodes.FirstOrDefault(n => string.Equals(n.Id, edge.ToNodeId, StringComparison.Ordinal));
            if (src is null || dst is null || !string.Equals(src.Kind, "bind", StringComparison.OrdinalIgnoreCase)) { continue; }
            var bindKey = string.IsNullOrWhiteSpace(src.Title) ? edge.ToPort : src.Title;
            var argKey = dst.Args.FirstOrDefault(kv => string.Equals(kv.Value, "$v:" + bindKey, StringComparison.Ordinal)).Key;
            list.Add(new OrcxBindProjection(src.Id, bindKey, dst.Id, string.IsNullOrEmpty(argKey) ? null : argKey));
        }
        return list;
    }

    /// <summary>
    /// 返回投影后的图副本：bind 节点 Title 保留 bind 键名，边 ToPort 指向 args 中实际引用 "$v:&lt;bindKey&gt;" 的参数引脚；
    /// 编译结果与原图完全一致（bind 键名仍保持原样）。无 bind 边时直接返回克隆。
    /// </summary>
    public static OrcxEffectGraph ProjectBindEdgesToArgPins(OrcxEffectGraph graph)
    {
        var clone = OrcxEffectGraphSerializer.Clone(graph);
        foreach (var edge in clone.Edges)
        {
            var src = clone.Nodes.FirstOrDefault(n => string.Equals(n.Id, edge.FromNodeId, StringComparison.Ordinal));
            var dst = clone.Nodes.FirstOrDefault(n => string.Equals(n.Id, edge.ToNodeId, StringComparison.Ordinal));
            if (src is null || dst is null || !string.Equals(src.Kind, "bind", StringComparison.OrdinalIgnoreCase)) { continue; }
            var bindKey = string.IsNullOrWhiteSpace(src.Title) ? edge.ToPort : src.Title;
            src.Title = bindKey;
            var argKey = dst.Args.FirstOrDefault(kv => string.Equals(kv.Value, "$v:" + bindKey, StringComparison.Ordinal)).Key;
            if (!string.IsNullOrEmpty(argKey)) { edge.ToPort = argKey; }
        }
        return clone;
    }

    /// <summary>编译节点图；若提供共享子图库，会先展开 Kind=subgraph 的引用节点（分组只影响组织，不参与编译）。</summary>
    public static OrcxGraphCompileResult Compile(OrcxEffectGraph graph, OrcxSharedSubgraphLibrary? library)
    {
        if (library is null || !graph.Nodes.Any(n => string.Equals(n.Kind, "subgraph", StringComparison.OrdinalIgnoreCase)))
        {
            return Compile(graph);
        }
        return Compile(ExpandSubgraphs(graph, library));
    }

    /// <summary>把节点图编译成完整 effect 对象（始终输出 steps 形式；保留 on/oncePerTurn/if/static/textZh/未知字段）。</summary>
    public static JsonObject CompileToEffect(OrcxEffectGraph graph) => CompileToEffect(graph, catalog: null, library: null);

    /// <summary>
    /// 把节点图编译成完整 effect 对象。传入动作目录且原效果是 orc body 时优先回写 body
    /// （图未改动时原样返回 <see cref="OrcxEffectGraph.OriginalBody"/>；改动了则用动作目录格式化为新 body；
    /// 无法格式化为 body 时回退 steps）。
    /// </summary>
    public static JsonObject CompileToEffect(OrcxEffectGraph graph, IReadOnlyList<OrcxActionInfo>? catalog)
        => CompileToEffect(graph, catalog, library: null);

    /// <summary>编译成完整 effect；提供共享子图库时会先展开 subgraph 引用节点再回写（其余规则同两参重载）。</summary>
    public static JsonObject CompileToEffect(OrcxEffectGraph graph, IReadOnlyList<OrcxActionInfo>? catalog, OrcxSharedSubgraphLibrary? library)
    {
        var effective = library is not null && graph.Nodes.Any(n => string.Equals(n.Kind, "subgraph", StringComparison.OrdinalIgnoreCase))
            ? ExpandSubgraphs(graph, library)
            : graph;
        return CompileToEffectCore(effective, catalog);
    }

    private static JsonObject CompileToEffectCore(OrcxEffectGraph graph, IReadOnlyList<OrcxActionInfo>? catalog)
    {
        var compiled = Compile(graph);
        var effect = new JsonObject
        {
            ["on"] = string.IsNullOrWhiteSpace(graph.On) ? "deploy" : graph.On,
        };

        string? body = null;
        if (string.Equals(graph.SourceFormat, "body", StringComparison.OrdinalIgnoreCase))
        {
            if (graph.OriginalBody is not null && graph.OriginalSteps is not null && JsonNode.DeepEquals(compiled.Steps, graph.OriginalSteps))
            {
                body = graph.OriginalBody;
            }
            else if (catalog is not null)
            {
                var formatted = OrcBodyCodec.Format(compiled.Steps, ToEngineCatalog(catalog));
                if (formatted.Ok) { body = formatted.Body; }
            }
        }

        if (body is not null)
        {
            effect["body"] = body;
        }
        else if (string.Equals(graph.SourceFormat, "static", StringComparison.OrdinalIgnoreCase)
                 && compiled.Steps.Count == 0 && graph.Static is not null)
        {
            // 纯静态效果：不写空 steps，仅保留 static
        }
        else
        {
            effect["steps"] = compiled.Steps;
        }

        if (graph.OncePerTurn) { effect["oncePerTurn"] = true; }
        if (graph.EffectIf is not null) { effect["if"] = graph.EffectIf.DeepClone(); }
        if (graph.Static is not null) { effect["static"] = graph.Static.DeepClone(); }
        if (!string.IsNullOrEmpty(graph.TextZh)) { effect["textZh"] = graph.TextZh; }
        if (graph.UnknownFields is not null)
        {
            foreach (var kv in graph.UnknownFields) { effect[kv.Key] = kv.Value?.DeepClone(); }
        }
        return effect;
    }

    // ── effect → 图 ─────────────────────────────────────────────

    /// <summary>不解析 body（遇到 orc 语句效果会标记为不可转图）。需要解析 body 请用带动作目录的重载。</summary>
    public static OrcxEffectGraph FromEffect(JsonNode? effect) => FromEffect(effect, catalog: null);

    /// <summary>
    /// 把 effect 解析为节点图。传入动作目录后可解析 orc 语句 body（走引擎 OrcBodyCodec 同一套解析规则）。
    /// 不可无损表达时 IsRepresentable=false 并给出原因，原效果内容不改动。
    /// </summary>
    public static OrcxEffectGraph FromEffect(JsonNode? effect, IReadOnlyList<OrcxActionInfo>? catalog)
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
        graph.TextZh = obj["textZh"] is JsonValue tv && tv.TryGetValue<string>(out var tz) ? tz : null;

        foreach (var kv in obj)
        {
            if (kv.Key is "on" or "steps" or "body" or "if" or "static" or "oncePerTurn" or "textZh") { continue; }
            graph.UnknownFields ??= new JsonObject();
            graph.UnknownFields[kv.Key] = kv.Value?.DeepClone();
        }

        var hasBody = obj.ContainsKey("body");
        var hasSteps = obj["steps"] is JsonArray;
        if (hasBody && hasSteps)
        {
            graph.IsRepresentable = false;
            graph.UnrepresentableReason = "该效果同时存在 body 与 steps（编译器互斥），已保留原效果。";
            return graph;
        }

        if (hasBody)
        {
            var bodyText = obj["body"]?.ToString() ?? "";
            if (string.IsNullOrWhiteSpace(bodyText))
            {
                if (graph.Static is { Count: > 0 })
                {
                    graph.SourceFormat = "static";
                    return graph;
                }
                graph.IsRepresentable = false;
                graph.UnrepresentableReason = "该效果 body 为空且没有 static，无法转成节点图。";
                return graph;
            }
            if (catalog is null)
            {
                graph.IsRepresentable = false;
                graph.UnrepresentableReason = "该效果使用 orc 语句 body；传入动作目录（OrcxV5ContentService.GetActionCatalog()）即可无损转成节点图。";
                return graph;
            }

            var engineCatalog = ToEngineCatalog(catalog);
            var parsed = OrcBodyCodec.Parse(bodyText, engineCatalog);
            if (!parsed.Ok)
            {
                // 新版 Orc 源码方法体（Std.Damage(target: enemyHq, amount: 2)）走 OrcLanguageCompiler 解析，
                // 旧版“动作标题(引脚: 值)” body 仍走 OrcBodyCodec。
                if (TryParseOrcBody(bodyText, engineCatalog, out var orcSteps, out var orcError))
                {
                    if (!TryBuildFromSteps(graph, orcSteps)) { return graph; }
                    AssignBodySourceLines(graph, bodyText);
                    graph.SourceFormat = "body-orc";
                    graph.OriginalBody = bodyText;
                    graph.OriginalSteps = orcSteps.DeepClone().AsArray();
                    return graph;
                }
                var detail = string.Join("；", parsed.Errors.Select(e => $"第 {e.Line} 行 [{e.Code}] {e.Message}"));
                if (!string.IsNullOrEmpty(orcError)) { detail += "；" + orcError; }
                graph.IsRepresentable = false;
                graph.UnrepresentableReason = "orc 语句解析失败，无法无损转成节点图：" + detail;
                return graph;
            }

            var bodySteps = parsed.Steps;
            if (!TryBuildFromSteps(graph, bodySteps)) { return graph; }
            AssignBodySourceLines(graph, bodyText);
            graph.SourceFormat = "body";
            graph.OriginalBody = bodyText;
            graph.OriginalSteps = bodySteps.DeepClone().AsArray();
            return graph;
        }

        if (hasSteps)
        {
            var steps = obj["steps"]!.AsArray();
            if (!TryBuildFromSteps(graph, steps)) { return graph; }
            graph.SourceFormat = "steps";
            graph.OriginalSteps = steps.DeepClone().AsArray();
            return graph;
        }

        if (graph.Static is { Count: > 0 })
        {
            graph.SourceFormat = "static";
            return graph;
        }

        graph.IsRepresentable = false;
        graph.UnrepresentableReason = "该效果没有 steps / body / static，无法转成节点图。";
        return graph;
    }

    private static bool TryParseOrcBody(string bodyText, OrcActionCatalog catalog, out JsonArray steps, out string error)
    {
        steps = new JsonArray();
        error = "";
        var source = "using Kards.Core;\n\n"
            + "UnitCard.id = \"__graph_body\";\n"
            + "UnitCard.name = \"__graph_body\";\n"
            + "UnitCard.faction = \"Germany\";\n"
            + "UnitCard.rarity = \"Standard\";\n"
            + "UnitCard.cost = 0;\n"
            + "UnitCard.operationCost = 0;\n"
            + "UnitCard.attack = 0;\n"
            + "UnitCard.defense = 1;\n"
            + "UnitCard.unitTypes = [\"infantry\"];\n"
            + "UnitCard.keywords = [];\n"
            + "UnitCard.text = \"\";\n\n"
            + "void Deploy()\n{\n" + bodyText + "\n}\n";
        var result = OrcLanguageCompiler.Compile(source, catalog);
        if (!result.Ok || result.Card is null)
        {
            error = result.Errors.Count > 0
                ? string.Join("；", result.Errors.Select(e => $"[{e.Code}] {e.Message}"))
                : "新版 Orc 语句解析失败";
            return false;
        }
        var doc = OrcxOrcDocument.ToDiyDocument(result.Card);
        if (doc.GetEffectAt(0)?["steps"] is JsonArray parsed && parsed.Count > 0)
        {
            steps = parsed.DeepClone().AsArray();
            return true;
        }
        error = "方法体没有可转换为节点图的动作语句";
        return false;
    }

    private static bool TryBuildFromSteps(OrcxEffectGraph graph, JsonArray steps)
    {
        var idx = 0;
        foreach (var item in steps)
        {
            idx++;
            if (item is not JsonObject step || step["op"] is not JsonValue opv || string.IsNullOrWhiteSpace(opv.ToString()))
            {
                graph.IsRepresentable = false;
                graph.UnrepresentableReason = $"第 {idx} 步缺少 op，无法转成节点图。";
                return false;
            }

            var nodeId = "n" + idx.ToString(CultureInfo.InvariantCulture);
            var node = new OrcxGraphNode { Id = nodeId, Kind = "action", Op = opv.ToString() };

            // step 上节点图未识别的额外字段原样挂到节点，编译时写回，绝不丢失。
            foreach (var kv in step)
            {
                if (kv.Key is "op" or "args" or "bind" or "if") { continue; }
                node.ExtraFields ??= new JsonObject();
                node.ExtraFields[kv.Key] = kv.Value?.DeepClone();
            }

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
                    // 不再把 bind 键名塞进 Args：参数本身已用 "$v:<键名>" 引用时由参数保留；未引用时由 Compile 补齐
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
                else if (ifNode is JsonObject complexIf)
                {
                    // 复杂 if（all/any/not 或带额外键）原样保留在 RawCondition，编译时原样写回。
                    node.RawCondition = complexIf.DeepClone().AsObject();
                }
                else
                {
                    graph.IsRepresentable = false;
                    graph.UnrepresentableReason = $"第 {idx} 步的 if 条件不是对象，无法转成节点图。";
                    return false;
                }
            }
            graph.Nodes.Add(node);
        }
        return true;
    }

    /// <summary>把 body 文本中每个动作语句所在行号（1 起）记到对应 action 节点，供「源节点定位」跳行。</summary>
    private static void AssignBodySourceLines(OrcxEffectGraph graph, string bodyText)
    {
        var lines = new List<int>();
        var rawLines = bodyText.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < rawLines.Length; i++)
        {
            var t = rawLines[i].Trim();
            if (t.Length == 0 || t.StartsWith("//", StringComparison.Ordinal)) { continue; }
            lines.Add(i + 1);
        }
        var k = 0;
        foreach (var node in graph.Nodes)
        {
            if (!string.Equals(node.Kind, "action", StringComparison.OrdinalIgnoreCase)) { continue; }
            if (k < lines.Count) { node.SourceLine = lines[k]; }
            k++;
        }
    }

    // ── 代码预览 ────────────────────────────────────────────────

    /// <summary>生成只读 op 风格预览（无动作目录时）。</summary>
    public static string ToOrcPreview(OrcxEffectGraph graph) => ToOrcPreview(graph, catalog: null, library: null);

    /// <summary>
    /// 生成只读 orc 风格预览。传入动作目录后按「动作中文标题(引脚标签: 值)」输出，可直接作为 orc body 参考。
    /// </summary>
    public static string ToOrcPreview(OrcxEffectGraph graph, IReadOnlyList<OrcxActionInfo>? catalog)
        => ToOrcPreview(graph, catalog, library: null);

    /// <summary>生成只读 orc 预览；提供共享子图库时会先展开 subgraph 引用节点再输出。</summary>
    public static string ToOrcPreview(OrcxEffectGraph graph, IReadOnlyList<OrcxActionInfo>? catalog, OrcxSharedSubgraphLibrary? library)
    {
        var effective = library is not null && graph.Nodes.Any(n => string.Equals(n.Kind, "subgraph", StringComparison.OrdinalIgnoreCase))
            ? ExpandSubgraphs(graph, library)
            : graph;
        return ToOrcPreviewCore(effective, catalog);
    }

    private static string ToOrcPreviewCore(OrcxEffectGraph graph, IReadOnlyList<OrcxActionInfo>? catalog)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"// 触发：{graph.On}{(graph.OncePerTurn ? "（每回合一次）" : "")}");
        if (!graph.IsRepresentable)
        {
            sb.AppendLine("// [不可无损转图] " + graph.UnrepresentableReason);
            return sb.ToString();
        }
        if (graph.EffectIf is not null) { sb.AppendLine("// 触发条件（effect.if，原样保留）：" + graph.EffectIf.ToJsonString()); }

        var byOp = catalog?.ToDictionary(a => a.Op, StringComparer.Ordinal);
        var stepNo = 0;
        foreach (var node in graph.Nodes)
        {
            if (!string.Equals(node.Kind, "action", StringComparison.OrdinalIgnoreCase)) { continue; }
            stepNo++;

            var bindNotes = new List<string>();
            var boundPins = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var edge in graph.Edges)
            {
                if (!string.Equals(edge.ToNodeId, node.Id, StringComparison.Ordinal)) { continue; }
                var src = graph.Nodes.FirstOrDefault(n => string.Equals(n.Id, edge.FromNodeId, StringComparison.Ordinal));
                if (src is null) { continue; }
                if (string.Equals(src.Kind, "bind", StringComparison.OrdinalIgnoreCase))
                {
                    boundPins[edge.ToPort] = "$v:" + edge.ToPort;
                    bindNotes.Add($"{edge.ToPort} = {src.Op}");
                }
            }

            var cond = node.RawCondition is not null
                ? $"  // 若 {node.RawCondition.ToJsonString()}"
                : node.Condition is { } c && !string.IsNullOrWhiteSpace(c.Lhs) ? $"  // 若 {c.Lhs} {c.Op} {c.Rhs}" : "";
            if (byOp is not null && byOp.TryGetValue(node.Op ?? "", out var info))
            {
                var parts = new List<string>();
                var emitted = new HashSet<string>(StringComparer.Ordinal);
                foreach (var pin in info.Pins)
                {
                    if (boundPins.TryGetValue(pin.Name, out var bound))
                    {
                        parts.Add($"{FormatPinLabel(pin.Name, pin.Label)}: {bound}");
                        emitted.Add(pin.Name);
                    }
                    else if (node.Args.TryGetValue(pin.Name, out var raw))
                    {
                        parts.Add($"{FormatPinLabel(pin.Name, pin.Label)}: {FormatPreviewValue(raw)}");
                        emitted.Add(pin.Name);
                    }
                }
                foreach (var kv in node.Args)
                {
                    if (emitted.Contains(kv.Key) || kv.Key.StartsWith("if.", StringComparison.Ordinal)) { continue; }
                    parts.Add($"{kv.Key}: {FormatPreviewValue(kv.Value)}");
                }
                var bindComment = bindNotes.Count > 0 ? "  // 绑定：" + string.Join("；", bindNotes) : "";
                sb.AppendLine($"{stepNo}. {info.Title}({string.Join(", ", parts)}){cond}{bindComment}");
            }
            else
            {
                var parts = new List<string>();
                foreach (var kv in node.Args)
                {
                    if (kv.Key.StartsWith("if.", StringComparison.Ordinal)) { continue; }
                    parts.Add($"{kv.Key}={kv.Value}");
                }
                var bindComment = bindNotes.Count > 0 ? "  // 绑定：" + string.Join("；", bindNotes) : "";
                sb.AppendLine($"{stepNo}. {node.Op}({string.Join(", ", parts)}){cond}{bindComment}");
            }
        }
        return sb.ToString();
    }

    // ── 校验（配合动作目录）─────────────────────────────────────

    /// <summary>校验节点图与动作目录是否一致（未知 op、缺必填引脚、未知引脚、坏连线），返回问题列表（字符串版，保留旧签名）。</summary>
    public static IReadOnlyList<string> Validate(OrcxEffectGraph graph, IReadOnlyList<OrcxActionInfo> catalog)
        => Validate(graph, catalog, library: null);

    /// <summary>校验节点图（含共享子图引用与分组）；返回问题列表（字符串版，保留旧签名）。</summary>
    public static IReadOnlyList<string> Validate(OrcxEffectGraph graph, IReadOnlyList<OrcxActionInfo> catalog, OrcxSharedSubgraphLibrary? library)
        => Diagnose(graph, catalog, library).Select(d => d.Message).ToArray();

    // ── 内部工具 ────────────────────────────────────────────────

    private static OrcActionCatalog ToEngineCatalog(IReadOnlyList<OrcxActionInfo> catalog)
        => OrcActionCatalog.FromActions(catalog.Select(a => new OrcCatalogAction(
            a.Op,
            a.Title,
            a.Pins.Select(p => new OrcxPin(p.Name, p.Label, p.Type, p.Required)).ToArray(),
            a.PackId ?? "")).ToArray());

    private static string FormatPinLabel(string name, string label)
        => string.IsNullOrWhiteSpace(label) || label.Contains(':') || label.Contains(',') ? name : label;

    private static string FormatPreviewValue(string? raw)
    {
        var t = raw ?? "";
        if (t.Length == 0) { return "\"\""; }
        if (t is "true" or "false") { return t; }
        if (long.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) { return t; }
        if (t.StartsWith("$", StringComparison.Ordinal)) { return t; }
        var needsQuote = t.Contains(',')
                         || (t.Contains(')') && !t.Contains('('))
                         || !string.Equals(t, t.Trim(), StringComparison.Ordinal);
        return needsQuote ? "\"" + t + "\"" : t;
    }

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
