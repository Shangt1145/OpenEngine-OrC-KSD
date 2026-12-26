using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Orc.OrcToolchain;

namespace Kards.Ui.OrcxBridge;

/// <summary>
/// 代码视图结构化诊断（错误可定位跳行）：
/// Line = 源文件中可定位的行号（1 起；body 错误指向该效果 body 属性所在行；无法定位为 0）；
/// BodyLine = orc body 文本内的行号（1 起；steps/头部错误为 0）；
/// EffectIndex = 出错效果下标（0 起；非效果级错误为 -1）。
/// </summary>
public sealed record OrcxSourceDiagnostic(
    string Source, int Line, int Column, string Code, string Message,
    int EffectIndex = -1, int BodyLine = 0, string Severity = "error");

/// <summary>代码文本校验的行号映射与结构化诊断（Trae 后端，Studio 代码视图跳行用）。</summary>
public static class OrcxSourceDiagnostics
{
    /// <summary>扫描 JSON 文本中每个值 token 的起始行号（1 起），路径形如 /effect/[0]/body。</summary>
    internal static Dictionary<string, int> ScanTokenLines(string jsonText)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        var bytes = Encoding.UTF8.GetBytes(jsonText);
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });
        var frames = new List<Frame> { new() { IsArray = false, Path = "" } };
        var atRoot = true;
        try
        {
            while (reader.Read())
            {
                if (atRoot && reader.TokenType == JsonTokenType.StartObject)
                {
                    atRoot = false;
                    continue;
                }
                atRoot = false;
                var line = LineAt(bytes, reader.TokenStartIndex);
                switch (reader.TokenType)
                {
                    case JsonTokenType.PropertyName:
                        frames[^1].Key = reader.GetString() ?? "";
                        break;
                    case JsonTokenType.StartObject:
                    case JsonTokenType.StartArray:
                    {
                        var frame = frames[^1];
                        var path = ChildPath(frame);
                        map[path] = line;
                        if (frame.IsArray) { frame.NextIndex++; }
                        frames.Add(new Frame { IsArray = reader.TokenType == JsonTokenType.StartArray, Path = path });
                        break;
                    }
                    case JsonTokenType.EndObject:
                    case JsonTokenType.EndArray:
                        if (frames.Count > 1) { frames.RemoveAt(frames.Count - 1); }
                        break;
                    default:
                    {
                        var frame = frames[^1];
                        var path = ChildPath(frame);
                        map[path] = line;
                        if (frame.IsArray) { frame.NextIndex++; }
                        break;
                    }
                }
            }
        }
        catch (JsonException)
        {
            // 文本尚未合法时只返回已扫描到的部分
        }
        return map;
    }

    private sealed class Frame
    {
        public bool IsArray;
        public string Key = "";
        public int NextIndex;
        public string Path = "";
    }

    private static string ChildPath(Frame frame)
        => frame.Path + (frame.IsArray
            ? "/[" + frame.NextIndex.ToString(CultureInfo.InvariantCulture) + "]"
            : "/" + frame.Key);

    private static int LineAt(byte[] utf8, long offset)
    {
        var end = (int)Math.Min(offset, utf8.Length);
        var line = 1;
        for (var i = 0; i < end; i++)
        {
            if (utf8[i] == (byte)'\n') { line++; }
        }
        return line;
    }

    /// <summary>校验 .orcard 文本（旧 JSON 或新版 Orc 源码），返回带文件行/body 行/效果下标的诊断列表。</summary>
    public static IReadOnlyList<OrcxSourceDiagnostic> ValidateCardText(string jsonText, string sourceLabel, OrcActionCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (OrcxOrcDocument.IsOrcSource(jsonText))
        {
            return ValidateOrcSource(jsonText, sourceLabel, catalog);
        }
        var result = new List<OrcxSourceDiagnostic>();
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(jsonText);
        }
        catch (JsonException ex)
        {
            result.Add(new OrcxSourceDiagnostic(
                sourceLabel,
                (int)(ex.LineNumber ?? 0) + 1,
                (int)(ex.BytePositionInLine ?? 0) + 1,
                "bad-json",
                ex.Message));
            return result;
        }
        if (root is not JsonObject rootObj)
        {
            result.Add(new OrcxSourceDiagnostic(sourceLabel, 0, 0, "bad-json", "卡文件根节点必须是 JSON 对象。"));
            return result;
        }

        var tokenLines = ScanTokenLines(jsonText);
        var read = OrcCardCompiler.Read(jsonText);
        foreach (var e in read.Errors)
        {
            result.Add(new OrcxSourceDiagnostic(sourceLabel, 0, 0, e.Code, e.Message));
        }

        var effectNode = rootObj["effect"];
        var isArray = effectNode is JsonArray;
        var effects = new List<JsonObject>();
        if (effectNode is JsonArray arr)
        {
            foreach (var item in arr)
            {
                if (item is JsonObject obj) { effects.Add(obj); }
            }
        }
        else if (effectNode is JsonObject single)
        {
            effects.Add(single);
        }

        var headObj = rootObj["head"] as JsonObject;
        var cardType = headObj?["type"]?.ToString() ?? "";
        if (cardType == "countermeasure") { cardType = "counter"; }

        for (var i = 0; i < effects.Count; i++)
        {
            var eff = effects[i];
            var basePath = isArray ? "/effect/[" + i.ToString(CultureInfo.InvariantCulture) + "]" : "/effect";
            tokenLines.TryGetValue(basePath, out var effectLine);
            tokenLines.TryGetValue(basePath + "/body", out var bodyLine);
            tokenLines.TryGetValue(basePath + "/steps", out var stepsLine);

            var body = eff["body"] is JsonValue bv && bv.TryGetValue<string>(out var bs) ? bs : "";
            var steps = eff["steps"] as JsonArray;
            var hasSteps = steps is { Count: > 0 };
            var hasStatic = eff["static"] is JsonArray { Count: > 0 };
            var on = eff["on"]?.ToString()
                     ?? (hasStatic && string.IsNullOrWhiteSpace(body) && !hasSteps ? "static" : DefaultOn(cardType));

            if (OrcDiyBridge.ResolveTrigger(on, cardType) is null)
            {
                result.Add(new OrcxSourceDiagnostic(
                    sourceLabel, effectLine, 0, "unmapped-trigger",
                    $"effect.on「{on}」不是执行器支持的触发时机（可填 trigger 直名如 deploy / turn_start / cm_enemy_order，或信号名如 unit.deployed / card.played）。",
                    i, 0));
            }

            if (hasSteps)
            {
                foreach (var item in steps!)
                {
                    if (item is not JsonObject step) { continue; }
                    var op = step["op"]?.ToString() ?? "";
                    var action = catalog.Find(op);
                    if (action is null)
                    {
                        result.Add(new OrcxSourceDiagnostic(
                            sourceLabel, stepsLine, 0, "unknown-op",
                            $"steps 中未知动作 op「{op}」", i, 0));
                        continue;
                    }
                    if (step["args"] is JsonObject args)
                    {
                        foreach (var kv in args)
                        {
                            if (!action.Pins.Any(p => string.Equals(p.Name, kv.Key, StringComparison.Ordinal)))
                            {
                                result.Add(new OrcxSourceDiagnostic(
                                    sourceLabel, stepsLine, 0, "unknown-pin",
                                    $"动作「{action.Title}」没有引脚参数「{kv.Key}」", i, 0));
                            }
                        }
                    }
                }
            }
            else if (!string.IsNullOrWhiteSpace(body))
            {
                var bodyErrors = new List<OrcCompileError>();
                OrcCardCompiler.CompileBodyActions(body, catalog, bodyErrors);
                foreach (var e in bodyErrors)
                {
                    result.Add(new OrcxSourceDiagnostic(
                        sourceLabel, bodyLine, 0, e.Code, e.Message, i, e.Line));
                }
            }
        }

        if (result.Count == 0)
        {
            var compiled = OrcCardCompiler.CompileAll(jsonText, catalog);
            if (compiled.Ok && compiled.Card is not null
                && OrcDiyBridge.BuildEffectEntries(compiled.Card, compiled.Effects, out var effectError) is null)
            {
                result.Add(new OrcxSourceDiagnostic(sourceLabel, 0, 0, "effect-entries", effectError ?? "效果条目生成失败"));
            }
        }
        return result;
    }

    private static IReadOnlyList<OrcxSourceDiagnostic> ValidateOrcSource(string source, string sourceLabel, OrcActionCatalog catalog)
    {
        var result = new List<OrcxSourceDiagnostic>();
        var doc = OrcxOrcDocument.Parse(source);
        int EffectOfLine(int line)
        {
            if (line <= 0 || doc.Methods.Count == 0) { return -1; }
            var idx = -1;
            for (var i = 0; i < doc.Methods.Count; i++)
            {
                if (doc.Methods[i].Line <= line) { idx = i; } else { break; }
            }
            return idx;
        }
        var compiled = OrcCardCompiler.CompileAll(source, catalog);
        foreach (var e in compiled.Errors)
        {
            result.Add(new OrcxSourceDiagnostic(sourceLabel, e.Line, 0, e.Code, e.Message, EffectOfLine(e.Line)));
        }
        if (compiled.Warnings is not null)
        {
            foreach (var w in compiled.Warnings)
            {
                result.Add(new OrcxSourceDiagnostic(sourceLabel, w.Line, 0, w.Code, w.Message, EffectOfLine(w.Line), 0, "warning"));
            }
        }
        if (compiled.Ok && compiled.Card is not null
            && OrcDiyBridge.BuildEffectEntries(compiled.Card, compiled.Effects, out var effectError) is null)
        {
            result.Add(new OrcxSourceDiagnostic(sourceLabel, 0, 0, "effect-entries", effectError ?? "效果条目生成失败"));
        }
        return result;
    }

    private static string DefaultOn(string type) => type switch
    {
        "unit" => "unit.deployed",
        "order" => "card.played",
        "counter" or "countermeasure" => "cm_enemy_order",
        _ => "card.played",
    };
}

public sealed partial class OrcxV5ContentService
{
    public const string SharedGraphsFileName = "graphs.shared.json";

    /// <summary>校验 .orcard 文本并返回带行号定位的结构化诊断（代码视图跳行用）。</summary>
    public IReadOnlyList<OrcxSourceDiagnostic> CheckOrcardTextDetailed(string jsonText, string sourceLabel = "<memory>", string? contextProjectDir = null)
    {
        lock (_gate)
        {
            var catalog = BuildCatalog(extraModDirs: null, contextProjectDir: contextProjectDir);
            return OrcxSourceDiagnostics.ValidateCardText(jsonText, sourceLabel, catalog);
        }
    }

    /// <summary>
    /// 校验源文件未保存内容并返回结构化诊断（Line 可定位到文件行，BodyLine 为 orc body 内行号，EffectIndex 为效果下标）。
    /// 旧字符串版 <see cref="ValidateSourceText"/> 保持兼容不变。
    /// </summary>
    public IReadOnlyList<OrcxSourceDiagnostic> ValidateSourceTextDetailed(string filePath, string content, string? projectDirHint = null)
    {
        lock (_gate)
        {
            var full = Path.GetFullPath(filePath);
            if (Path.GetFileName(full).Equals(ProjectMetaFileName, StringComparison.OrdinalIgnoreCase))
            {
                return new[]
                {
                    new OrcxSourceDiagnostic(full, 0, 0, "meta-readonly",
                        "请用「保存包信息」修改 " + ProjectMetaFileName + "（此处不直接覆盖包元数据）。"),
                };
            }
            var ext = Path.GetExtension(full);
            if (ext.Equals(".orcard", StringComparison.OrdinalIgnoreCase))
            {
                var catalog = BuildCatalog(extraModDirs: null, contextProjectDir: ResolveProjectHint(full, projectDirHint));
                return OrcxSourceDiagnostics.ValidateCardText(content, full, catalog);
            }
            if (ext.Equals(".orcx", StringComparison.OrdinalIgnoreCase) || ext.Equals(".json", StringComparison.OrdinalIgnoreCase))
            {
                var errors = ValidateModFileText(full, content);
                return errors.Select(msg =>
                {
                    var line = 0;
                    var m = Regex.Match(msg, @"第\s*(\d+)\s*行");
                    if (m.Success && int.TryParse(m.Groups[1].Value, out var parsed)) { line = parsed; }
                    return new OrcxSourceDiagnostic(full, line, 0, "mod-error", msg);
                }).ToArray();
            }
            return new[]
            {
                new OrcxSourceDiagnostic(full, 0, 0, "unsupported", $"不支持的代码文件类型：{ext}"),
            };
        }
    }

    /// <summary>加载共享子图库：传工程目录读 &lt;工程&gt;/orc/graphs.shared.json，不传读工作区根 graphs.shared.json。</summary>
    public OrcxSharedSubgraphLibrary LoadSharedSubgraphs(string? projectDir = null)
    {
        lock (_gate)
        {
            var path = SharedGraphsPath(projectDir);
            return File.Exists(path) ? OrcxSharedSubgraphLibrary.LoadFile(path) : new OrcxSharedSubgraphLibrary();
        }
    }

    /// <summary>保存共享子图库（同 LoadSharedSubgraphs 的路径规则；原子写入 UTF-8 无 BOM）。</summary>
    public void SaveSharedSubgraphs(OrcxSharedSubgraphLibrary library, string? projectDir = null)
    {
        lock (_gate)
        {
            ArgumentNullException.ThrowIfNull(library);
            var path = SharedGraphsPath(projectDir);
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) { Directory.CreateDirectory(dir); }
            AtomicWriteText(path, library.ToJson(indented: true));
        }
    }

    private string SharedGraphsPath(string? projectDir)
        => string.IsNullOrWhiteSpace(projectDir)
            ? Path.Combine(WorkspaceRoot, SharedGraphsFileName)
            : Path.Combine(Path.GetFullPath(projectDir), "orc", SharedGraphsFileName);
}
