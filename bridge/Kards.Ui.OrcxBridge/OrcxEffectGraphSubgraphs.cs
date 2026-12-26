using System.Globalization;
using System.Text.Json.Nodes;

namespace Kards.Ui.OrcxBridge;

/// <summary>共享子图的输入引脚（子图定义内用 <c>$in:&lt;Name&gt;</c> 占位）。</summary>
public sealed class OrcxSharedSubgraphInput
{
    public string Name { get; set; } = "";
    public string Label { get; set; } = "";
    public string? DefaultValue { get; set; }

    /// <summary>绑定为 steps.bind 时的键名（为空时用 Name）。从分组提取时保留原 bind 键，保证合并/解组前后 steps 完全一致。</summary>
    public string? BindKey { get; set; }
}

/// <summary>共享子图定义：可被多张卡/多个效果引用的可复用节点片段（编辑一次，所有引用处编译时同步生效）。</summary>
public sealed class OrcxSharedSubgraph
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public List<OrcxSharedSubgraphInput> Inputs { get; set; } = new();
    public OrcxEffectGraph Graph { get; set; } = new();
}

/// <summary>共享子图库（可保存到工程 orc/graphs.shared.json 或工作区根 graphs.shared.json 供跨卡共享）。</summary>
public sealed class OrcxSharedSubgraphLibrary
{
    public List<OrcxSharedSubgraph> Subgraphs { get; } = new();

    public OrcxSharedSubgraph? Find(string id)
        => Subgraphs.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));

    /// <summary>添加或替换同 id 的共享子图定义（保持原顺序）。</summary>
    public void Add(OrcxSharedSubgraph subgraph)
    {
        ArgumentNullException.ThrowIfNull(subgraph);
        if (string.IsNullOrWhiteSpace(subgraph.Id)) { throw new InvalidOperationException("共享子图 id 不能为空。"); }
        var idx = Subgraphs.FindIndex(s => string.Equals(s.Id, subgraph.Id, StringComparison.Ordinal));
        if (idx >= 0) { Subgraphs[idx] = subgraph; }
        else { Subgraphs.Add(subgraph); }
    }

    public bool Remove(string id)
    {
        var idx = Subgraphs.FindIndex(s => string.Equals(s.Id, id, StringComparison.Ordinal));
        if (idx < 0) { return false; }
        Subgraphs.RemoveAt(idx);
        return true;
    }

    public string ToJson(bool indented = true)
    {
        var arr = new JsonArray();
        foreach (var sg in Subgraphs)
        {
            var inputs = new JsonArray();
            foreach (var input in sg.Inputs)
            {
                inputs.Add(new JsonObject
                {
                    ["name"] = input.Name,
                    ["label"] = input.Label,
                    ["defaultValue"] = input.DefaultValue,
                    ["bindKey"] = input.BindKey,
                });
            }
            arr.Add(new JsonObject
            {
                ["id"] = sg.Id,
                ["title"] = sg.Title,
                ["description"] = sg.Description,
                ["inputs"] = inputs,
                ["graph"] = OrcxEffectGraphSerializer.ToJson(sg.Graph),
            });
        }
        var root = new JsonObject { ["format"] = "orcx-shared-graphs/1", ["subgraphs"] = arr };
        return root.ToJsonString(new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = indented,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
        });
    }

    public static OrcxSharedSubgraphLibrary Parse(string json)
    {
        var root = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException("共享子图库 JSON 根必须是对象。");
        var lib = new OrcxSharedSubgraphLibrary();
        if (root["subgraphs"] is not JsonArray arr) { return lib; }
        foreach (var item in arr)
        {
            if (item is not JsonObject so) { continue; }
            var sg = new OrcxSharedSubgraph
            {
                Id = so["id"]?.ToString() ?? "",
                Title = so["title"]?.ToString() ?? "",
                Description = so["description"]?.ToString(),
                Graph = so["graph"] is JsonObject go ? OrcxEffectGraphSerializer.FromJson(go) : new OrcxEffectGraph(),
            };
            if (so["inputs"] is JsonArray inputs)
            {
                foreach (var ii in inputs)
                {
                    if (ii is not JsonObject io) { continue; }
                    sg.Inputs.Add(new OrcxSharedSubgraphInput
                    {
                        Name = io["name"]?.ToString() ?? "",
                        Label = io["label"]?.ToString() ?? "",
                        DefaultValue = io["defaultValue"]?.ToString(),
                        BindKey = io["bindKey"]?.ToString(),
                    });
                }
            }
            if (!string.IsNullOrWhiteSpace(sg.Id)) { lib.Add(sg); }
        }
        return lib;
    }

    public void SaveFile(string path)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) { Directory.CreateDirectory(dir); }
        File.WriteAllText(full, ToJson(indented: true), new System.Text.UTF8Encoding(false));
    }

    public static OrcxSharedSubgraphLibrary LoadFile(string path)
        => File.Exists(path) ? Parse(File.ReadAllText(path)) : new OrcxSharedSubgraphLibrary();

    public OrcxSharedSubgraphLibrary Clone() => Parse(ToJson());
}

public static partial class OrcxEffectGraphCompiler
{
    private static bool IsActionNode(OrcxGraphNode n) => string.Equals(n.Kind, "action", StringComparison.OrdinalIgnoreCase);
    private static bool IsBindNode(OrcxGraphNode n) => string.Equals(n.Kind, "bind", StringComparison.OrdinalIgnoreCase);
    private static bool IsConstNode(OrcxGraphNode n) => string.Equals(n.Kind, "const", StringComparison.OrdinalIgnoreCase);
    private static bool IsSubgraphNode(OrcxGraphNode n) => string.Equals(n.Kind, "subgraph", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 展开节点图中的全部共享子图引用（Kind=subgraph），返回展开后的新图（不改动传入的图）。
    /// 输入绑定：调用节点的 Args[输入名] 或从 bind/const 节点连到该节点的连线；定义内用 <c>$in:&lt;输入名&gt;</c> 占位。
    /// 子图缺失/循环引用/输入未提供时抛 <see cref="InvalidOperationException"/>。
    /// </summary>
    public static OrcxEffectGraph ExpandSubgraphs(OrcxEffectGraph graph, OrcxSharedSubgraphLibrary? library)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var result = OrcxEffectGraphSerializer.Clone(graph);
        if (!result.Nodes.Any(IsSubgraphNode)) { return result; }
        if (library is null)
        {
            throw new InvalidOperationException("节点图包含共享子图引用，但未提供共享子图库。");
        }
        var stack = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            var node = result.Nodes.FirstOrDefault(IsSubgraphNode);
            if (node is null) { break; }
            ExpandSubgraphNode(result, node, library, stack);
        }
        return result;
    }

    private static void ExpandSubgraphNode(OrcxEffectGraph target, OrcxGraphNode node, OrcxSharedSubgraphLibrary library, HashSet<string> stack)
    {
        var def = library.Find(node.Op ?? "")
                  ?? throw new InvalidOperationException($"节点 {node.Id} 引用的共享子图 \"{node.Op}\" 不存在。");
        if (!stack.Add(def.Id))
        {
            throw new InvalidOperationException($"共享子图循环引用：{string.Join(" -> ", stack)} -> {def.Id}");
        }
        try
        {
            // 1) 解析调用方提供的输入：Args 字面值 / 默认值 / 连线来源（bind 表达式或 const 字面值）
            var literals = new Dictionary<string, string>(StringComparer.Ordinal);
            var binds = new Dictionary<string, (string SourceNodeId, string Expr, string BindKey)>(StringComparer.Ordinal);
            foreach (var input in def.Inputs)
            {
                if (node.Args.TryGetValue(input.Name, out var raw) && !string.IsNullOrEmpty(raw))
                {
                    literals[input.Name] = raw;
                }
                else if (input.DefaultValue is not null)
                {
                    literals[input.Name] = input.DefaultValue;
                }
            }
            foreach (var edge in target.Edges)
            {
                if (!string.Equals(edge.ToNodeId, node.Id, StringComparison.Ordinal)) { continue; }
                if (string.IsNullOrWhiteSpace(edge.ToPort)) { continue; }
                var src = target.Nodes.FirstOrDefault(n => string.Equals(n.Id, edge.FromNodeId, StringComparison.Ordinal));
                if (src is null) { continue; }
                if (IsBindNode(src))
                {
                    var bindKey = def.Inputs.FirstOrDefault(i => string.Equals(i.Name, edge.ToPort, StringComparison.Ordinal))?.BindKey;
                    binds[edge.ToPort] = (src.Id, src.Op, string.IsNullOrEmpty(bindKey) ? edge.ToPort : bindKey!);
                    literals.Remove(edge.ToPort);
                }
                else if (IsConstNode(src))
                {
                    literals[edge.ToPort] = src.Op;
                    binds.Remove(edge.ToPort);
                }
            }

            // 2) 克隆定义节点/内部连线，id 以调用节点 id 为前缀保证唯一
            var usedIds = target.Nodes.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
            var idMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var clonedNodes = new List<OrcxGraphNode>();
            foreach (var dn in def.Graph.Nodes)
            {
                var clone = CloneGraphNode(dn);
                clone.Id = UniqueGraphId(node.Id + "_" + dn.Id, usedIds);
                idMap[dn.Id] = clone.Id;
                clonedNodes.Add(clone);
            }
            var clonedEdges = new List<OrcxGraphEdge>();
            foreach (var de in def.Graph.Edges)
            {
                if (!idMap.TryGetValue(de.FromNodeId, out var from) || !idMap.TryGetValue(de.ToNodeId, out var to)) { continue; }
                clonedEdges.Add(new OrcxGraphEdge
                {
                    FromNodeId = from,
                    FromPort = de.FromPort,
                    ToNodeId = to,
                    ToPort = de.ToPort,
                });
            }

            // 3) 替换 $in: 占位（bind 表达式输入：动作引脚用 $v:<pin> + 连线绑定；其余内联）
            foreach (var clone in clonedNodes)
            {
                SubstituteSubgraphInputs(clone, literals, binds, clonedEdges);
            }

            // 4) 调用节点的条件应用到展开后尚无条件的动作节点
            if (node.RawCondition is not null || node.Condition is not null)
            {
                foreach (var clone in clonedNodes.Where(IsActionNode))
                {
                    if (clone.Condition is not null || clone.RawCondition is not null) { continue; }
                    if (node.RawCondition is not null)
                    {
                        clone.RawCondition = node.RawCondition.DeepClone().AsObject();
                    }
                    else
                    {
                        clone.Condition = new OrcxGraphCondition
                        {
                            Lhs = node.Condition!.Lhs,
                            Op = node.Condition.Op,
                            Rhs = node.Condition.Rhs,
                        };
                    }
                }
            }

            // 5) 在调用节点原位置替换为展开后的节点（保持动作顺序）
            var index = target.Nodes.IndexOf(node);
            target.Nodes.RemoveAt(index);
            target.Nodes.InsertRange(index, clonedNodes);
            target.Edges.RemoveAll(e => string.Equals(e.ToNodeId, node.Id, StringComparison.Ordinal));
            target.Edges.AddRange(clonedEdges);

            // 6) 分组归属：展开后的动作节点继承调用节点的分组位置
            foreach (var g in target.Groups)
            {
                var pos = g.NodeIds.IndexOf(node.Id);
                if (pos < 0) { continue; }
                g.NodeIds.RemoveAt(pos);
                var insertAt = pos;
                foreach (var clone in clonedNodes.Where(IsActionNode))
                {
                    g.NodeIds.Insert(Math.Min(insertAt, g.NodeIds.Count), clone.Id);
                    insertAt++;
                }
            }

            // 7) 递归展开嵌套子图节点（在已替换占位后展开）
            foreach (var clone in clonedNodes.ToList())
            {
                if (IsSubgraphNode(clone) && target.Nodes.Contains(clone))
                {
                    ExpandSubgraphNode(target, clone, library, stack);
                }
            }
        }
        finally
        {
            stack.Remove(def.Id);
        }
    }

    private static void SubstituteSubgraphInputs(
        OrcxGraphNode clone,
        Dictionary<string, string> literals,
        Dictionary<string, (string SourceNodeId, string Expr, string BindKey)> binds,
        List<OrcxGraphEdge> clonedEdges)
    {
        if (IsActionNode(clone) || IsSubgraphNode(clone))
        {
            foreach (var key in clone.Args.Keys.ToList())
            {
                var val = clone.Args[key];
                if (!val.Contains("$in:", StringComparison.Ordinal)) { continue; }
                var name = ExtractSinglePlaceholderName(val);
                if (name is not null)
                {
                    if (literals.TryGetValue(name, out var lit))
                    {
                        clone.Args[key] = lit;
                    }
                    else if (binds.TryGetValue(name, out var b))
                    {
                        clone.Args[key] = "$v:" + b.BindKey;
                        clonedEdges.Add(new OrcxGraphEdge
                        {
                            FromNodeId = b.SourceNodeId,
                            FromPort = "value",
                            ToNodeId = clone.Id,
                            ToPort = b.BindKey,
                        });
                    }
                }
                else
                {
                    clone.Args[key] = ReplacePlaceholders(val, literals, binds);
                }
            }
        }
        else if (IsBindNode(clone) || IsConstNode(clone))
        {
            clone.Op = ReplacePlaceholders(clone.Op, literals, binds);
        }

        if (clone.Condition is not null)
        {
            clone.Condition.Lhs = ReplacePlaceholders(clone.Condition.Lhs, literals, binds);
            clone.Condition.Rhs = ReplacePlaceholders(clone.Condition.Rhs, literals, binds);
        }
        if (clone.RawCondition is not null) { ReplaceJsonPlaceholders(clone.RawCondition, literals, binds); }
        if (clone.ExtraFields is not null) { ReplaceJsonPlaceholders(clone.ExtraFields, literals, binds); }

        var remaining = FindRemainingPlaceholder(clone);
        if (remaining is not null)
        {
            throw new InvalidOperationException($"共享子图存在未提供的输入：\"{remaining}\"（请在调用节点 Args 或连线上提供该输入）。");
        }
    }

    private static string? ExtractSinglePlaceholderName(string text)
    {
        if (!text.StartsWith("$in:", StringComparison.Ordinal)) { return null; }
        var name = text[4..];
        return name.Length == 0 || name.Contains('$') ? null : name;
    }

    private static string ReplacePlaceholders(string text, Dictionary<string, string> literals, Dictionary<string, (string SourceNodeId, string Expr, string BindKey)> binds)
    {
        if (!text.Contains("$in:", StringComparison.Ordinal)) { return text; }
        var pairs = new List<(string Name, string Value)>();
        foreach (var kv in literals) { pairs.Add((kv.Key, kv.Value)); }
        foreach (var kv in binds) { pairs.Add((kv.Key, kv.Value.Expr)); }
        foreach (var (name, value) in pairs.OrderByDescending(p => p.Name.Length))
        {
            text = text.Replace("$in:" + name, value, StringComparison.Ordinal);
        }
        return text;
    }

    private static void ReplaceJsonPlaceholders(JsonNode node, Dictionary<string, string> literals, Dictionary<string, (string SourceNodeId, string Expr, string BindKey)> binds)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(kv => kv.Key).ToList())
                {
                    if (obj[key] is JsonValue v && v.TryGetValue<string>(out var s))
                    {
                        obj[key] = ReplacePlaceholders(s, literals, binds);
                    }
                    else if (obj[key] is { } child)
                    {
                        ReplaceJsonPlaceholders(child, literals, binds);
                    }
                }
                break;
            case JsonArray arr:
                for (var i = 0; i < arr.Count; i++)
                {
                    if (arr[i] is JsonValue v && v.TryGetValue<string>(out var s))
                    {
                        arr[i] = ReplacePlaceholders(s, literals, binds);
                    }
                    else if (arr[i] is { } child)
                    {
                        ReplaceJsonPlaceholders(child, literals, binds);
                    }
                }
                break;
        }
    }

    private static string? FindRemainingPlaceholder(OrcxGraphNode node)
    {
        foreach (var val in node.Args.Values)
        {
            var hit = FindPlaceholderInText(val);
            if (hit is not null) { return hit; }
        }
        var opHit = FindPlaceholderInText(node.Op);
        if (opHit is not null) { return opHit; }
        if (node.Condition is not null)
        {
            var hit = FindPlaceholderInText(node.Condition.Lhs) ?? FindPlaceholderInText(node.Condition.Rhs);
            if (hit is not null) { return hit; }
        }
        if (node.RawCondition is not null)
        {
            var hit = FindPlaceholderInJson(node.RawCondition);
            if (hit is not null) { return hit; }
        }
        if (node.ExtraFields is not null)
        {
            var hit = FindPlaceholderInJson(node.ExtraFields);
            if (hit is not null) { return hit; }
        }
        return null;
    }

    private static string? FindPlaceholderInText(string? text)
    {
        if (string.IsNullOrEmpty(text)) { return null; }
        var idx = text.IndexOf("$in:", StringComparison.Ordinal);
        if (idx < 0) { return null; }
        var rest = text[(idx + 4)..];
        var end = 0;
        while (end < rest.Length && (char.IsLetterOrDigit(rest[end]) || rest[end] is '_' or '-')) { end++; }
        return end > 0 ? rest[..end] : rest;
    }

    private static string? FindPlaceholderInJson(JsonNode node)
    {
        switch (node)
        {
            case JsonValue v when v.TryGetValue<string>(out var s):
                return FindPlaceholderInText(s);
            case JsonObject obj:
                foreach (var kv in obj)
                {
                    if (kv.Value is { } child && FindPlaceholderInJson(child) is { } hit) { return hit; }
                }
                return null;
            case JsonArray arr:
                foreach (var item in arr)
                {
                    if (item is { } child && FindPlaceholderInJson(child) is { } hit) { return hit; }
                }
                return null;
            default:
                return null;
        }
    }

    private static OrcxGraphNode CloneGraphNode(OrcxGraphNode src)
    {
        var clone = new OrcxGraphNode
        {
            Id = src.Id,
            Kind = src.Kind,
            Op = src.Op,
            Title = src.Title,
            X = src.X,
            Y = src.Y,
            SourceLine = src.SourceLine,
        };
        foreach (var kv in src.Args) { clone.Args[kv.Key] = kv.Value; }
        if (src.Condition is not null)
        {
            clone.Condition = new OrcxGraphCondition { Lhs = src.Condition.Lhs, Op = src.Condition.Op, Rhs = src.Condition.Rhs };
        }
        if (src.RawCondition is not null) { clone.RawCondition = src.RawCondition.DeepClone().AsObject(); }
        if (src.ExtraFields is not null) { clone.ExtraFields = src.ExtraFields.DeepClone().AsObject(); }
        return clone;
    }

    private static string UniqueGraphId(string baseId, HashSet<string> usedIds)
    {
        var candidate = baseId;
        var i = 2;
        while (!usedIds.Add(candidate))
        {
            candidate = baseId + "_" + i.ToString(CultureInfo.InvariantCulture);
            i++;
        }
        return candidate;
    }

    /// <summary>
    /// 把分组（含嵌套子分组）提取为共享子图：调用图里用 1 个 subgraph 节点替换分组内节点；
    /// 跨边界进入分组的连线变成子图输入（绑定到子图节点）；分组内取值节点若同时喂给分组外节点则留在分组外（成为输入来源）。
    /// 提取前后 <see cref="Compile(OrcxEffectGraph, OrcxSharedSubgraphLibrary?)"/> 结果完全一致。
    /// </summary>
    public static OrcxSharedSubgraph ExtractGroupToSubgraph(
        OrcxEffectGraph graph, string groupId, OrcxSharedSubgraphLibrary library,
        string subgraphId, string? title = null, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(library);
        if (string.IsNullOrWhiteSpace(subgraphId)) { throw new ArgumentException("共享子图 id 不能为空。", nameof(subgraphId)); }
        var group = graph.Groups.FirstOrDefault(g => string.Equals(g.Id, groupId, StringComparison.Ordinal))
                    ?? throw new InvalidOperationException($"分组不存在：{groupId}");

        // 1) 分组子树（含嵌套）里的全部节点
        var groupIds = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        queue.Enqueue(groupId);
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            if (!groupIds.Add(id)) { continue; }
            foreach (var child in graph.Groups.Where(g => string.Equals(g.ParentId, id, StringComparison.Ordinal)))
            {
                queue.Enqueue(child.Id);
            }
        }
        var inGroupIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var g in graph.Groups.Where(g => groupIds.Contains(g.Id)))
        {
            foreach (var nid in g.NodeIds) { inGroupIds.Add(nid); }
        }

        // 2) 同时喂给分组外节点的取值节点（bind/const）留在分组外，成为子图输入来源
        var excluded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in graph.Nodes)
        {
            if (!inGroupIds.Contains(node.Id)) { continue; }
            if (!IsBindNode(node) && !IsConstNode(node)) { continue; }
            var feedsOutside = graph.Edges.Any(e =>
                string.Equals(e.FromNodeId, node.Id, StringComparison.Ordinal)
                && !inGroupIds.Contains(e.ToNodeId));
            if (feedsOutside) { excluded.Add(node.Id); }
        }
        var movedIds = inGroupIds.Where(id => !excluded.Contains(id)).ToHashSet(StringComparer.Ordinal);
        if (movedIds.Count == 0)
        {
            throw new InvalidOperationException("分组内没有可提取为共享子图的节点。");
        }

        // 3) 构建共享子图定义
        var def = new OrcxSharedSubgraph
        {
            Id = subgraphId.Trim(),
            Title = string.IsNullOrWhiteSpace(title) ? group.Title : title!.Trim(),
            Description = description,
            Graph = new OrcxEffectGraph { On = "deploy", SourceFormat = "steps" },
        };
        var defNodes = new Dictionary<string, OrcxGraphNode>(StringComparer.Ordinal);
        foreach (var node in graph.Nodes.Where(n => movedIds.Contains(n.Id)))
        {
            var clone = CloneGraphNode(node);
            def.Graph.Nodes.Add(clone);
            defNodes[clone.Id] = clone;
        }
        foreach (var edge in graph.Edges)
        {
            if (movedIds.Contains(edge.FromNodeId) && movedIds.Contains(edge.ToNodeId))
            {
                def.Graph.Edges.Add(new OrcxGraphEdge
                {
                    FromNodeId = edge.FromNodeId,
                    FromPort = edge.FromPort,
                    ToNodeId = edge.ToNodeId,
                    ToPort = edge.ToPort,
                });
            }
        }

        // 4) 跨边界输入：外部 → 分组内节点的连线各生成一个子图输入
        var crossingInputs = new List<(OrcxGraphEdge Edge, string InputName)>();
        var usedInputNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var edge in graph.Edges)
        {
            if (!movedIds.Contains(edge.ToNodeId) || movedIds.Contains(edge.FromNodeId)) { continue; }
            if (string.IsNullOrWhiteSpace(edge.ToPort)) { continue; }
            var baseName = edge.ToPort;
            var name = baseName;
            var suffix = 2;
            while (!usedInputNames.Add(name))
            {
                name = baseName + "_" + suffix.ToString(CultureInfo.InvariantCulture);
                suffix++;
            }
            def.Inputs.Add(new OrcxSharedSubgraphInput { Name = name, Label = baseName, BindKey = edge.ToPort });
            if (defNodes.TryGetValue(edge.ToNodeId, out var targetNode) && IsActionNode(targetNode))
            {
                if (targetNode.Args.ContainsKey(edge.ToPort))
                {
                    targetNode.Args[edge.ToPort] = "$in:" + name;
                }
                else
                {
                    // bind 键名与参数名不同（args.target = "$v:t"）：替换引用它的参数值，保持 bind 键不变
                    var refValue = "$v:" + edge.ToPort;
                    var argKey = targetNode.Args
                        .FirstOrDefault(kv => string.Equals(kv.Value, refValue, StringComparison.Ordinal)).Key;
                    targetNode.Args[argKey ?? edge.ToPort] = "$in:" + name;
                }
            }
            crossingInputs.Add((edge, name));
        }

        // 5) 调用图：用子图节点替换分组内节点，跨边界连线改接到子图节点输入引脚
        var usedIds = graph.Nodes.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        var sgNodeId = UniqueGraphId("sg1", usedIds);
        var sgNode = new OrcxGraphNode
        {
            Id = sgNodeId,
            Kind = "subgraph",
            Op = def.Id,
            Title = def.Title,
            X = group.X,
            Y = group.Y,
        };

        var insertIndex = graph.Nodes.FindIndex(n => movedIds.Contains(n.Id));
        graph.Nodes.RemoveAll(n => movedIds.Contains(n.Id));
        graph.Nodes.Insert(Math.Min(insertIndex, graph.Nodes.Count), sgNode);

        graph.Edges.RemoveAll(e => movedIds.Contains(e.FromNodeId) || movedIds.Contains(e.ToNodeId));
        foreach (var (edge, inputName) in crossingInputs)
        {
            graph.Edges.Add(new OrcxGraphEdge
            {
                FromNodeId = edge.FromNodeId,
                FromPort = string.IsNullOrWhiteSpace(edge.FromPort) ? "value" : edge.FromPort,
                ToNodeId = sgNodeId,
                ToPort = inputName,
            });
        }

        // 6) 移除已提取的分组（含嵌套子分组）
        graph.Groups.RemoveAll(g => groupIds.Contains(g.Id));
        foreach (var g in graph.Groups)
        {
            g.NodeIds.RemoveAll(id => movedIds.Contains(id));
        }

        library.Add(def);
        return def;
    }
}
