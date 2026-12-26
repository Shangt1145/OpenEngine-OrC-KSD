using System.Text.Json.Nodes;

namespace Kards.Ui.OrcxBridge;

/// <summary>
/// 节点图分组/文件夹（可嵌套：ParentId 指向父分组）。只改变组织方式，不参与编译；
/// 一个节点最多属于一个分组。合并/解组前后编译出的 steps 完全一致。
/// </summary>
public sealed class OrcxGraphGroup
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string? ParentId { get; set; }
    public List<string> NodeIds { get; set; } = new();
    public float X { get; set; }
    public float Y { get; set; }
    public float Width { get; set; }
    public float Height { get; set; }
    public bool Collapsed { get; set; }
}

/// <summary>
/// 文件夹边界自动生成的跨边界引脚：一条连线跨越分组边界时生成一个引脚。
/// Direction = "input"：外部取值节点 → 分组内节点（Internal 为分组内节点/引脚，External 为分组外节点/引脚）；
/// Direction = "output"：分组内取值节点 → 分组外节点。
/// </summary>
public sealed record OrcxGraphPin(
    string Id, string Direction, string Name, string Label,
    string InternalNodeId, string InternalPort,
    string ExternalNodeId, string ExternalPort);

/// <summary>节点图分组（文件夹）操作：创建/嵌套、移动节点、合并、解组、跨边界引脚计算、分组校验。</summary>
public static class OrcxEffectGraphGroups
{
    /// <summary>创建分组（默认自动生成 g1/g2… id）。节点已属于其他分组时会从旧分组移出。</summary>
    public static OrcxGraphGroup CreateGroup(OrcxEffectGraph graph, string title, IEnumerable<string> nodeIds, string? parentId = null, string? id = null)
    {
        ArgumentNullException.ThrowIfNull(graph);
        if (parentId is not null && graph.Groups.All(g => !string.Equals(g.Id, parentId, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException($"父分组不存在：{parentId}");
        }

        var group = new OrcxGraphGroup
        {
            Id = string.IsNullOrWhiteSpace(id) ? NextGroupId(graph) : id!.Trim(),
            Title = string.IsNullOrWhiteSpace(title) ? "分组" : title.Trim(),
            ParentId = parentId,
        };
        if (graph.Groups.Any(g => string.Equals(g.Id, group.Id, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException($"分组 id 已存在：{group.Id}");
        }

        graph.Groups.Add(group);
        foreach (var nodeId in nodeIds ?? Array.Empty<string>())
        {
            if (graph.Nodes.All(n => !string.Equals(n.Id, nodeId, StringComparison.Ordinal))) { continue; }
            MoveNode(graph, nodeId, group.Id);
        }
        return group;
    }

    /// <summary>把节点移动到指定分组（targetGroupId=null 表示移出分组）。节点不存在时抛异常。</summary>
    public static void MoveNode(OrcxEffectGraph graph, string nodeId, string? targetGroupId)
    {
        ArgumentNullException.ThrowIfNull(graph);
        if (graph.Nodes.All(n => !string.Equals(n.Id, nodeId, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException($"节点不存在：{nodeId}");
        }
        if (targetGroupId is not null && graph.Groups.All(g => !string.Equals(g.Id, targetGroupId, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException($"分组不存在：{targetGroupId}");
        }
        foreach (var g in graph.Groups)
        {
            g.NodeIds.RemoveAll(id => string.Equals(id, nodeId, StringComparison.Ordinal));
        }
        if (targetGroupId is not null)
        {
            graph.Groups.First(g => string.Equals(g.Id, targetGroupId, StringComparison.Ordinal)).NodeIds.Add(nodeId);
        }
    }

    /// <summary>
    /// 解组：移除分组，节点与连线保持原样（编译结果不变）；子分组提升到被移除分组的父级。
    /// </summary>
    public static bool Ungroup(OrcxEffectGraph graph, string groupId)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var group = graph.Groups.FirstOrDefault(g => string.Equals(g.Id, groupId, StringComparison.Ordinal));
        if (group is null) { return false; }
        foreach (var child in graph.Groups.Where(g => string.Equals(g.ParentId, groupId, StringComparison.Ordinal)))
        {
            child.ParentId = group.ParentId;
        }
        graph.Groups.Remove(group);
        return true;
    }

    /// <summary>
    /// 合并两个分组：把 sourceGroupId 的节点与子分组并入 targetGroupId，并移除 source 分组。
    /// 合并前后节点、连线、编译结果完全一致。
    /// </summary>
    public static OrcxGraphGroup MergeGroups(OrcxEffectGraph graph, string targetGroupId, string sourceGroupId)
    {
        ArgumentNullException.ThrowIfNull(graph);
        if (string.Equals(targetGroupId, sourceGroupId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("不能把分组与自身合并。");
        }
        var target = graph.Groups.FirstOrDefault(g => string.Equals(g.Id, targetGroupId, StringComparison.Ordinal))
                     ?? throw new InvalidOperationException($"分组不存在：{targetGroupId}");
        var source = graph.Groups.FirstOrDefault(g => string.Equals(g.Id, sourceGroupId, StringComparison.Ordinal))
                     ?? throw new InvalidOperationException($"分组不存在：{sourceGroupId}");
        if (IsDescendant(graph, targetGroupId, sourceGroupId))
        {
            throw new InvalidOperationException("不能把父分组并入其子分组（会产生嵌套环）。");
        }

        foreach (var nodeId in source.NodeIds)
        {
            if (!target.NodeIds.Contains(nodeId, StringComparer.Ordinal)) { target.NodeIds.Add(nodeId); }
        }
        foreach (var child in graph.Groups.Where(g => string.Equals(g.ParentId, sourceGroupId, StringComparison.Ordinal)))
        {
            child.ParentId = targetGroupId;
        }
        graph.Groups.Remove(source);
        return target;
    }

    /// <summary>节点是否在分组内（含嵌套子分组内的节点）。</summary>
    public static bool IsNodeInGroup(OrcxEffectGraph graph, string groupId, string nodeId)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        stack.Push(groupId);
        while (stack.Count > 0)
        {
            var id = stack.Pop();
            if (!visited.Add(id)) { continue; }
            var group = graph.Groups.FirstOrDefault(g => string.Equals(g.Id, id, StringComparison.Ordinal));
            if (group is null) { continue; }
            if (group.NodeIds.Contains(nodeId, StringComparer.Ordinal)) { return true; }
            foreach (var child in graph.Groups.Where(g => string.Equals(g.ParentId, id, StringComparison.Ordinal)))
            {
                stack.Push(child.Id);
            }
        }
        return false;
    }

    /// <summary>返回节点所属的分组（直接归属，不含嵌套向上查找）。</summary>
    public static OrcxGraphGroup? GetGroupForNode(OrcxEffectGraph graph, string nodeId)
    {
        ArgumentNullException.ThrowIfNull(graph);
        return graph.Groups.FirstOrDefault(g => g.NodeIds.Contains(nodeId, StringComparer.Ordinal));
    }

    /// <summary>
    /// 自动计算分组的跨边界引脚：扫描全部连线，一端在分组（含嵌套子分组）内、另一端在外的连线各生成一个引脚。
    /// 顺序稳定（按连线顺序）。
    /// </summary>
    public static IReadOnlyList<OrcxGraphPin> GetBoundaryPins(OrcxEffectGraph graph, string groupId)
    {
        ArgumentNullException.ThrowIfNull(graph);
        if (graph.Groups.All(g => !string.Equals(g.Id, groupId, StringComparison.Ordinal)))
        {
            return Array.Empty<OrcxGraphPin>();
        }
        var pins = new List<OrcxGraphPin>();
        foreach (var edge in graph.Edges)
        {
            var fromInside = IsNodeInGroup(graph, groupId, edge.FromNodeId);
            var toInside = IsNodeInGroup(graph, groupId, edge.ToNodeId);
            if (fromInside == toInside) { continue; }

            if (!fromInside && toInside)
            {
                pins.Add(new OrcxGraphPin(
                    $"in:{edge.FromNodeId}:{edge.FromPort}->{edge.ToNodeId}:{edge.ToPort}",
                    "input",
                    edge.ToPort,
                    $"{edge.ToNodeId}.{edge.ToPort}",
                    edge.ToNodeId, edge.ToPort,
                    edge.FromNodeId, edge.FromPort));
            }
            else
            {
                pins.Add(new OrcxGraphPin(
                    $"out:{edge.FromNodeId}:{edge.FromPort}->{edge.ToNodeId}:{edge.ToPort}",
                    "output",
                    edge.FromPort,
                    $"{edge.FromNodeId}.{edge.FromPort}",
                    edge.FromNodeId, edge.FromPort,
                    edge.ToNodeId, edge.ToPort));
            }
        }
        return pins;
    }

    /// <summary>校验分组结构：重复 id、父分组缺失、嵌套环、引用不存在的节点、节点重复属于多个分组。</summary>
    public static IReadOnlyList<string> ValidateGroups(OrcxEffectGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var issues = new List<string>();
        var nodeIds = graph.Nodes.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var g in graph.Groups)
        {
            if (string.IsNullOrWhiteSpace(g.Id) || !seen.Add(g.Id))
            {
                issues.Add($"分组 Id 为空或重复：{g.Id}");
                continue;
            }
            if (g.ParentId is not null && graph.Groups.All(p => !string.Equals(p.Id, g.ParentId, StringComparison.Ordinal)))
            {
                issues.Add($"分组 {g.Id} 的父分组不存在：{g.ParentId}");
            }
            foreach (var nid in g.NodeIds)
            {
                if (!nodeIds.Contains(nid)) { issues.Add($"分组 {g.Id} 引用了不存在的节点：{nid}"); }
            }
        }
        foreach (var g in graph.Groups)
        {
            // 检测嵌套环
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var cursor = g;
            while (cursor?.ParentId is not null)
            {
                if (!visited.Add(cursor.Id))
                {
                    issues.Add($"分组 {g.Id} 存在嵌套环。");
                    break;
                }
                cursor = graph.Groups.FirstOrDefault(p => string.Equals(p.Id, cursor.ParentId, StringComparison.Ordinal));
            }
        }
        foreach (var node in graph.Nodes)
        {
            var owners = graph.Groups.Count(g => g.NodeIds.Contains(node.Id, StringComparer.Ordinal));
            if (owners > 1) { issues.Add($"节点 {node.Id} 同时属于 {owners} 个分组（一个节点只能属于一个分组）。"); }
        }
        return issues;
    }

    private static bool IsDescendant(OrcxEffectGraph graph, string candidateAncestorId, string groupId)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var cursor = graph.Groups.FirstOrDefault(g => string.Equals(g.Id, groupId, StringComparison.Ordinal));
        while (cursor?.ParentId is not null)
        {
            if (!visited.Add(cursor.Id)) { return false; }
            if (string.Equals(cursor.ParentId, candidateAncestorId, StringComparison.Ordinal)) { return true; }
            cursor = graph.Groups.FirstOrDefault(g => string.Equals(g.Id, cursor.ParentId, StringComparison.Ordinal));
        }
        return false;
    }

    private static string NextGroupId(OrcxEffectGraph graph)
    {
        var i = 1;
        while (graph.Groups.Any(g => string.Equals(g.Id, "g" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)))
        {
            i++;
        }
        return "g" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}

/// <summary>节点图序列化（深拷贝/持久化/撤销快照用），完整保留节点、连线、分组、未知字段与原始 body/steps。</summary>
public static class OrcxEffectGraphSerializer
{
    private static readonly System.Text.Json.JsonSerializerOptions CompactOptions = new()
    {
        WriteIndented = false,
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
    };
    private static readonly System.Text.Json.JsonSerializerOptions IndentedOptions = new()
    {
        WriteIndented = true,
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
    };

    public static OrcxEffectGraph Clone(OrcxEffectGraph graph) => FromJson(ToJson(graph));

    public static string ToJsonString(OrcxEffectGraph graph, bool indented = false)
        => ToJson(graph).ToJsonString(indented ? IndentedOptions : CompactOptions);

    public static OrcxEffectGraph Parse(string json)
    {
        var obj = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException("节点图 JSON 根必须是对象。");
        return FromJson(obj);
    }

    public static JsonObject ToJson(OrcxEffectGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var nodes = new JsonArray();
        foreach (var n in graph.Nodes)
        {
            var nodeObj = new JsonObject
            {
                ["id"] = n.Id,
                ["kind"] = n.Kind,
                ["op"] = n.Op,
                ["title"] = n.Title,
                ["x"] = n.X,
                ["y"] = n.Y,
            };
            var args = new JsonObject();
            foreach (var kv in n.Args) { args[kv.Key] = kv.Value; }
            nodeObj["args"] = args;
            if (n.Condition is not null)
            {
                nodeObj["condition"] = new JsonObject
                {
                    ["lhs"] = n.Condition.Lhs,
                    ["op"] = n.Condition.Op,
                    ["rhs"] = n.Condition.Rhs,
                };
            }
            if (n.RawCondition is not null) { nodeObj["rawCondition"] = n.RawCondition.DeepClone(); }
            if (n.ExtraFields is not null) { nodeObj["extraFields"] = n.ExtraFields.DeepClone(); }
            if (n.SourceLine is not null) { nodeObj["sourceLine"] = n.SourceLine.Value; }
            nodes.Add(nodeObj);
        }

        var edges = new JsonArray();
        foreach (var e in graph.Edges)
        {
            edges.Add(new JsonObject
            {
                ["fromNodeId"] = e.FromNodeId,
                ["fromPort"] = e.FromPort,
                ["toNodeId"] = e.ToNodeId,
                ["toPort"] = e.ToPort,
            });
        }

        var groups = new JsonArray();
        foreach (var g in graph.Groups)
        {
            var nodeIds = new JsonArray();
            foreach (var id in g.NodeIds) { nodeIds.Add(id); }
            groups.Add(new JsonObject
            {
                ["id"] = g.Id,
                ["title"] = g.Title,
                ["parentId"] = g.ParentId,
                ["nodeIds"] = nodeIds,
                ["x"] = g.X,
                ["y"] = g.Y,
                ["width"] = g.Width,
                ["height"] = g.Height,
                ["collapsed"] = g.Collapsed,
            });
        }

        var obj = new JsonObject
        {
            ["on"] = graph.On,
            ["oncePerTurn"] = graph.OncePerTurn,
            ["isRepresentable"] = graph.IsRepresentable,
            ["unrepresentableReason"] = graph.UnrepresentableReason,
            ["effectIf"] = graph.EffectIf?.DeepClone(),
            ["static"] = graph.Static?.DeepClone(),
            ["unknownFields"] = graph.UnknownFields?.DeepClone(),
            ["textZh"] = graph.TextZh,
            ["sourceFormat"] = graph.SourceFormat,
            ["originalBody"] = graph.OriginalBody,
            ["originalSteps"] = graph.OriginalSteps?.DeepClone(),
            ["nodes"] = nodes,
            ["edges"] = edges,
            ["groups"] = groups,
        };
        return obj;
    }

    public static OrcxEffectGraph FromJson(JsonObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        var graph = new OrcxEffectGraph
        {
            On = Str(obj, "on") ?? "deploy",
            OncePerTurn = Bool(obj, "oncePerTurn"),
            IsRepresentable = obj["isRepresentable"] is null || Bool(obj, "isRepresentable"),
            UnrepresentableReason = Str(obj, "unrepresentableReason"),
            EffectIf = obj["effectIf"] is JsonObject eif ? eif.DeepClone().AsObject() : null,
            Static = obj["static"] is JsonArray st ? st.DeepClone().AsArray() : null,
            UnknownFields = obj["unknownFields"] is JsonObject uf ? uf.DeepClone().AsObject() : null,
            TextZh = Str(obj, "textZh"),
            SourceFormat = Str(obj, "sourceFormat") ?? "steps",
            OriginalBody = Str(obj, "originalBody"),
            OriginalSteps = obj["originalSteps"] is JsonArray os ? os.DeepClone().AsArray() : null,
        };

        if (obj["nodes"] is JsonArray nodes)
        {
            foreach (var item in nodes)
            {
                if (item is not JsonObject no) { continue; }
                var node = new OrcxGraphNode
                {
                    Id = Str(no, "id") ?? "",
                    Kind = Str(no, "kind") ?? "action",
                    Op = Str(no, "op") ?? "",
                    Title = Str(no, "title") ?? "",
                    X = Float(no, "x"),
                    Y = Float(no, "y"),
                    SourceLine = no["sourceLine"] is JsonValue sl && sl.TryGetValue<int>(out var line) ? line : null,
                };
                if (no["args"] is JsonObject args)
                {
                    foreach (var kv in args) { node.Args[kv.Key] = kv.Value?.ToString() ?? ""; }
                }
                if (no["condition"] is JsonObject c)
                {
                    node.Condition = new OrcxGraphCondition
                    {
                        Lhs = Str(c, "lhs") ?? "",
                        Op = Str(c, "op") ?? "==",
                        Rhs = Str(c, "rhs") ?? "",
                    };
                }
                if (no["rawCondition"] is JsonObject rc) { node.RawCondition = rc.DeepClone().AsObject(); }
                if (no["extraFields"] is JsonObject ef) { node.ExtraFields = ef.DeepClone().AsObject(); }
                graph.Nodes.Add(node);
            }
        }

        if (obj["edges"] is JsonArray edges)
        {
            foreach (var item in edges)
            {
                if (item is not JsonObject eo) { continue; }
                graph.Edges.Add(new OrcxGraphEdge
                {
                    FromNodeId = Str(eo, "fromNodeId") ?? "",
                    FromPort = Str(eo, "fromPort") ?? "value",
                    ToNodeId = Str(eo, "toNodeId") ?? "",
                    ToPort = Str(eo, "toPort") ?? "",
                });
            }
        }

        if (obj["groups"] is JsonArray groups)
        {
            foreach (var item in groups)
            {
                if (item is not JsonObject go) { continue; }
                var group = new OrcxGraphGroup
                {
                    Id = Str(go, "id") ?? "",
                    Title = Str(go, "title") ?? "",
                    ParentId = Str(go, "parentId"),
                    X = Float(go, "x"),
                    Y = Float(go, "y"),
                    Width = Float(go, "width"),
                    Height = Float(go, "height"),
                    Collapsed = Bool(go, "collapsed"),
                };
                if (go["nodeIds"] is JsonArray ids)
                {
                    foreach (var id in ids) { if (id?.ToString() is { } s) { group.NodeIds.Add(s); } }
                }
                graph.Groups.Add(group);
            }
        }
        return graph;
    }

    private static string? Str(JsonObject obj, string key)
        => obj[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static bool Bool(JsonObject obj, string key)
        => obj[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    private static float Float(JsonObject obj, string key)
    {
        if (obj[key] is not JsonValue v) { return 0f; }
        if (v.TryGetValue<float>(out var f)) { return f; }
        if (v.TryGetValue<double>(out var d)) { return (float)d; }
        return 0f;
    }
}

/// <summary>
/// 节点图撤销/重做栈：每次编辑后调用 <see cref="Record"/> 记录快照；Undo/Redo 返回可替换当前图的新图实例。
/// 快照用 <see cref="OrcxEffectGraphSerializer"/> 深拷贝，分组、未知字段、原始 body 全部随历史保留。
/// </summary>
public sealed class OrcxGraphHistory
{
    private readonly List<string> _undo = new();
    private readonly List<string> _redo = new();
    private string? _current;

    public OrcxGraphHistory(int capacity = 100)
    {
        if (capacity < 1) { throw new ArgumentOutOfRangeException(nameof(capacity)); }
        Capacity = capacity;
    }

    public int Capacity { get; }
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public int UndoDepth => _undo.Count;
    public int RedoDepth => _redo.Count;

    /// <summary>重置基线（清空撤销/重做栈），把当前图作为初始状态。</summary>
    public void Reset(OrcxEffectGraph graph)
    {
        _undo.Clear();
        _redo.Clear();
        _current = Snapshot(graph);
    }

    /// <summary>记录一次新状态：与当前快照不同才入栈，并清空重做栈。返回是否实际入栈。</summary>
    public bool Record(OrcxEffectGraph graph)
    {
        var snapshot = Snapshot(graph);
        if (_current is null)
        {
            _current = snapshot;
            return false;
        }
        if (string.Equals(_current, snapshot, StringComparison.Ordinal)) { return false; }
        _undo.Add(_current);
        if (_undo.Count > Capacity) { _undo.RemoveAt(0); }
        _redo.Clear();
        _current = snapshot;
        return true;
    }

    /// <summary>撤销：返回上一个快照（新图实例）；无历史返回 null。</summary>
    public OrcxEffectGraph? Undo()
    {
        if (_undo.Count == 0) { return null; }
        var prev = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        if (_current is not null) { _redo.Add(_current); }
        _current = prev;
        return OrcxEffectGraphSerializer.Parse(prev);
    }

    /// <summary>重做：返回下一个快照（新图实例）；无重做返回 null。</summary>
    public OrcxEffectGraph? Redo()
    {
        if (_redo.Count == 0) { return null; }
        var next = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        if (_current is not null) { _undo.Add(_current); }
        _current = next;
        return OrcxEffectGraphSerializer.Parse(next);
    }

    private static string Snapshot(OrcxEffectGraph graph) => OrcxEffectGraphSerializer.ToJson(graph).ToJsonString();
}
