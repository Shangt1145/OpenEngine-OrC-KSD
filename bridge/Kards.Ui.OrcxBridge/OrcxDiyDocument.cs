using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kards.Ui.OrcxBridge;

/// <summary>
/// 非破坏式 .orcard 文档模型（Studio 三视图共享的唯一真源）。
/// 表单视图/节点图视图/结构视图只改自己负责的字段，其余未知字段、effect 数组、
/// steps/if/static/oncePerTurn 一律原样保留。代码视图直接读写 <see cref="ToJson"/>。
/// </summary>
public sealed class OrcxDiyDocument
{
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    public JsonObject Root { get; private set; }

    public OrcxDiyDocument(JsonObject root) => Root = root;

    public static OrcxDiyDocument Parse(string text)
    {
        var node = JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException("卡文件根节点必须是 JSON 对象。");
        if (node["head"] is not JsonObject) { throw new InvalidDataException("卡文件缺少 head 对象。"); }
        return new OrcxDiyDocument(node);
    }

    public JsonObject Head => Root["head"] as JsonObject ?? new JsonObject();

    public string ToJson() => Root.ToJsonString(Pretty);

    public string GetHeadText(string key, string fallback = "")
        => Root["head"] is JsonObject h && h[key] is JsonValue v ? v.ToString() : fallback;

    public void SetHeadValue(string key, JsonNode? value)
    {
        if (Root["head"] is not JsonObject h)
        {
            h = new JsonObject();
            Root["head"] = h;
        }
        h[key] = value;
    }

    /// <summary>返回 effect 列表的浅引用（single 对象视作 1 条；白板卡返回空列表）。</summary>
    public IReadOnlyList<JsonObject> GetEffects()
    {
        var list = new List<JsonObject>();
        switch (Root["effect"])
        {
            case JsonObject single:
                list.Add(single);
                break;
            case JsonArray arr:
                foreach (var item in arr)
                {
                    if (item is JsonObject obj) { list.Add(obj); }
                }
                break;
        }
        return list;
    }

    public JsonObject? GetEffectAt(int index)
    {
        var effects = GetEffects();
        return index >= 0 && index < effects.Count ? effects[index] : null;
    }

    /// <summary>取指定效果的 steps 深拷贝；无 steps 返回 null。</summary>
    public JsonArray? GetEffectSteps(int index)
        => GetEffectAt(index)?["steps"] is JsonArray steps ? steps.DeepClone().AsArray() : null;

    /// <summary>取指定效果的 JSON 深拷贝（未知字段原样保留）；越界返回 null。</summary>
    public JsonObject? GetEffectJson(int index)
        => GetEffectAt(index)?.DeepClone().AsObject();

    /// <summary>
    /// 用完整 effect 对象替换指定效果（深拷贝写入）；index == 当前效果数时追加。
    /// 保留文档根节点其它字段与其余效果；单效果对象在追加第二个效果时自动转为数组。
    /// </summary>
    public void ReplaceEffect(int index, JsonObject effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        if (index < 0) { throw new ArgumentOutOfRangeException(nameof(index)); }
        var copy = effect.DeepClone().AsObject();
        switch (Root["effect"])
        {
            case JsonObject single:
                if (index == 0) { Root["effect"] = copy; return; }
                if (index == 1) { Root["effect"] = new JsonArray(single.DeepClone(), copy); return; }
                throw new ArgumentOutOfRangeException(nameof(index));
            case JsonArray arr:
                if (index < arr.Count) { arr[index] = copy; return; }
                if (index == arr.Count) { arr.Add(copy); return; }
                throw new ArgumentOutOfRangeException(nameof(index));
            default:
                if (index == 0) { Root["effect"] = copy; return; }
                throw new ArgumentOutOfRangeException(nameof(index));
        }
    }

    /// <summary>三视图无损互转：取指定效果的节点图（传入动作目录可解析 orc body；未知字段/多效果/复杂 if 全部保留）。</summary>
    public OrcxEffectGraph GetEffectGraph(int index, IReadOnlyList<OrcxActionInfo>? catalog = null)
        => OrcxEffectGraphCompiler.FromEffect(GetEffectAt(index), catalog);

    /// <summary>
    /// 三视图无损互转：把节点图编译回指定效果并写回文档（未改动 body 原样回写；未知字段/static/oncePerTurn/复杂 if 全部保留）。
    /// </summary>
    public void SetEffectGraph(int index, OrcxEffectGraph graph, IReadOnlyList<OrcxActionInfo>? catalog = null,
        OrcxSharedSubgraphLibrary? library = null)
        => ReplaceEffect(index, OrcxEffectGraphCompiler.CompileToEffect(graph, catalog, library));

    /// <summary>
    /// 用结构化 steps 写入指定效果（保留该效果的 on/if/static/oncePerTurn 等其它字段；
    /// 若原有 body 则移除 body，避免同一效果同时存在 body 与 steps 冲突）。
    /// </summary>
    public void SetEffectSteps(int index, JsonArray steps)
    {
        var effects = GetEffects();
        if (index < 0) { throw new ArgumentOutOfRangeException(nameof(index)); }
        JsonObject target;
        if (index < effects.Count)
        {
            target = effects[index];
        }
        else
        {
            target = new JsonObject { ["on"] = "deploy" };
            if (Root["effect"] is JsonArray arr) { arr.Add(target); }
            else if (Root["effect"] is JsonObject single)
            {
                Root["effect"] = new JsonArray(single.DeepClone(), target);
            }
            else
            {
                Root["effect"] = target;
            }
        }
        target.Remove("body");
        target["steps"] = steps;
    }

    /// <summary>只修改第一个效果的 body（无效果则新建），其它效果、static、if、oncePerTurn 全部保留。</summary>
    public void SetFirstBody(string body)
    {
        if (Root["effect"] is JsonArray arr)
        {
            if (arr.Count == 0 || arr[0] is not JsonObject first)
            {
                var created = new JsonObject { ["on"] = "deploy", ["body"] = body };
                arr.Insert(0, created);
            }
            else
            {
                first.Remove("steps");
                first["body"] = body;
            }
        }
        else if (Root["effect"] is JsonObject single)
        {
            single.Remove("steps");
            single["body"] = body;
        }
        else
        {
            Root["effect"] = new JsonObject { ["on"] = "deploy", ["body"] = body };
        }
    }

    public string GetFirstBody()
    {
        if (Root["effect"] is JsonArray { Count: > 0 } arr && arr[0] is JsonObject f0 && f0["body"] is JsonValue b0) { return b0.ToString(); }
        if (Root["effect"] is JsonObject single && single["body"] is JsonValue bs) { return bs.ToString(); }
        return "";
    }

    /// <summary>取指定效果的 orc 语句 body（无 body 返回空串）。</summary>
    public string GetEffectBody(int index)
        => GetEffectAt(index)?["body"] is JsonValue v ? v.ToString() : "";

    /// <summary>
    /// 用 orc 语句 body 写入指定效果（移除同效果旧 steps，保留 on/if/static/oncePerTurn 等其它字段）。
    /// </summary>
    public void SetEffectBody(int index, string body)
    {
        var effects = GetEffects();
        if (index < 0) { throw new ArgumentOutOfRangeException(nameof(index)); }
        JsonObject target;
        if (index < effects.Count)
        {
            target = effects[index];
        }
        else
        {
            target = new JsonObject { ["on"] = "deploy" };
            if (Root["effect"] is JsonArray arr) { arr.Add(target); }
            else if (Root["effect"] is JsonObject single) { Root["effect"] = new JsonArray(single.DeepClone(), target); }
            else { Root["effect"] = target; }
        }
        target.Remove("steps");
        target["body"] = body;
    }
}

/// <summary>把当前效果 JSON 渲染为只读树状结构预览（不丢失未知字段）。</summary>
public static class OrcxDiyStructurePreview
{
    public static string Build(string jsonText)
    {
        try
        {
            var doc = OrcxDiyDocument.Parse(jsonText);
            var sb = new StringBuilder();
            var fx = doc.Root["effect"];
            if (fx is null) { return "（白板卡：无 effect 字段）"; }
            WriteNode(sb, "effect", fx, 0);
            return sb.ToString();
        }
        catch (Exception ex)
        {
            return "代码 JSON 尚未合法，无法生成结构预览：\n" + ex.Message;
        }
    }

    private static void WriteNode(StringBuilder sb, string label, JsonNode? node, int indent)
    {
        var pad = new string(' ', indent * 2);
        switch (node)
        {
            case JsonObject obj:
                sb.AppendLine($"{pad}{label}:");
                foreach (var kv in obj) { WriteNode(sb, kv.Key, kv.Value, indent + 1); }
                break;
            case JsonArray arr:
                sb.AppendLine($"{pad}{label} [{arr.Count}]:");
                for (var i = 0; i < arr.Count; i++) { WriteNode(sb, $"[{i}]", arr[i], indent + 1); }
                break;
            default:
                sb.AppendLine($"{pad}{label}: {node?.ToJsonString() ?? "null"}");
                break;
        }
    }
}
