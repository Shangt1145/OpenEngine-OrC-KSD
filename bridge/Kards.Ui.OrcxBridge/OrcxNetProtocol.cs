using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Kards.Ui.Contracts;

namespace Kards.Ui.OrcxBridge;

/// <summary>联机协议 v1：TCP 上的 NDJSON（每行一条 JSON 消息，UTF-8，\n 结尾）。</summary>
public static class OrcxNetProtocol
{
    public const int Version = 1;

    public const string TypeHello = "hello";
    public const string TypeWelcome = "welcome";
    public const string TypeReject = "reject";
    public const string TypeStart = "start";
    public const string TypeState = "state";
    public const string TypeCommand = "command";
    public const string TypeCommandResult = "commandResult";
    public const string TypeTargetRequest = "targetRequest";
    public const string TypeTargetRespond = "targetRespond";
    public const string TypeTargetClosed = "targetClosed";
    public const string TypeTargetResult = "targetResult";
    public const string TypePing = "ping";
    public const string TypePong = "pong";
    public const string TypeResync = "resync";
    public const string TypeError = "error";
    public const string TypeBye = "bye";
}

/// <summary>联机消息与契约 DTO 共用的 JSON 配置（camelCase、枚举字符串、忽略 null）。</summary>
public static class OrcxNetJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };
}

/// <summary>联机握手/连接错误（Code 供 UI 显示：connect-failed / version-mismatch / content-mismatch / deck-unknown-cards / room-full / timeout 等）。</summary>
public sealed class OrcxNetException : Exception
{
    public OrcxNetException(string code, string message) : base(message)
    {
        Code = code;
    }

    public string Code { get; }
}

/// <summary>把 <see cref="UiCommand"/> 编解码为联机 JSON（不依赖运行时多态序列化配置）。</summary>
public static class OrcxNetCommandCodec
{
    public static JsonObject Encode(UiCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        switch (command)
        {
            case PlayCard play:
                return new JsonObject
                {
                    ["kind"] = "play",
                    ["uid"] = play.Uid,
                    ["supportIndex"] = IntNode(play.SupportIndex),
                    ["targetUid"] = StrNode(play.TargetUid),
                    ["gapId"] = StrNode(play.GapId),
                };
            case MoveUnit move:
                return new JsonObject
                {
                    ["kind"] = "move",
                    ["uid"] = move.Uid,
                    ["toZone"] = move.ToZone,
                    ["slotIndex"] = IntNode(move.SlotIndex),
                };
            case CommandUnit cmd:
                return new JsonObject
                {
                    ["kind"] = "command",
                    ["uid"] = cmd.Uid,
                    ["targetUid"] = StrNode(cmd.TargetUid),
                    ["slotIndex"] = IntNode(cmd.SlotIndex),
                };
            case AttackUnit attack:
                return new JsonObject
                {
                    ["kind"] = "attack",
                    ["attackerUid"] = attack.AttackerUid,
                    ["defenderUid"] = attack.DefenderUid,
                };
            case RetreatUnit retreat:
                return new JsonObject { ["kind"] = "retreat", ["uid"] = retreat.Uid };
            case EndTurn:
                return new JsonObject { ["kind"] = "end" };
            case Concede:
                return new JsonObject { ["kind"] = "concede" };
            case ChooseMulligan mulligan:
                return new JsonObject
                {
                    ["kind"] = "mulligan",
                    ["keepUids"] = new JsonArray(mulligan.KeepUids.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
                    ["requestId"] = StrNode(mulligan.RequestId),
                };
            case ChooseTarget target:
                return new JsonObject { ["kind"] = "chooseTarget", ["uid"] = target.Uid };
            case UseKeywordSkill skill:
                return new JsonObject
                {
                    ["kind"] = "useKeywordSkill",
                    ["uid"] = skill.Uid,
                    ["keywordId"] = skill.KeywordId,
                    ["skillId"] = skill.SkillId,
                };
            default:
                throw new NotSupportedException("不支持的联机命令类型：" + command.GetType().Name);
        }
    }

    public static UiCommand? Decode(JsonNode? node)
    {
        if (node is not JsonObject o) { return null; }
        var kind = Str(o, "kind") ?? "";
        switch (kind)
        {
            case "play":
                return new PlayCard(Str(o, "uid") ?? "", Int(o, "supportIndex"), Str(o, "targetUid"), Str(o, "gapId"));
            case "move":
                return new MoveUnit(Str(o, "uid") ?? "", Str(o, "toZone") ?? "frontline", Int(o, "slotIndex"));
            case "command":
                return new CommandUnit(Str(o, "uid") ?? "", Str(o, "targetUid"), Int(o, "slotIndex"));
            case "attack":
                return new AttackUnit(Str(o, "attackerUid") ?? "", Str(o, "defenderUid") ?? "");
            case "retreat":
                return new RetreatUnit(Str(o, "uid") ?? "");
            case "end":
                return new EndTurn();
            case "concede":
                return new Concede();
            case "mulligan":
            {
                var keep = new List<string>();
                if (o["keepUids"] is JsonArray arr)
                {
                    foreach (var item in arr)
                    {
                        if (item?.GetValue<string>() is { Length: > 0 } s) { keep.Add(s); }
                    }
                }
                return new ChooseMulligan(keep, Str(o, "requestId"));
            }
            case "chooseTarget":
                return new ChooseTarget(Str(o, "uid") ?? "");
            case "useKeywordSkill":
                return new UseKeywordSkill(Str(o, "uid") ?? "", Str(o, "keywordId") ?? "", Str(o, "skillId") ?? "");
            default:
                return null;
        }
    }

    private static JsonNode? IntNode(int? value) => value is { } v ? JsonValue.Create(v) : null;
    private static JsonNode? StrNode(string? value) => string.IsNullOrEmpty(value) ? null : JsonValue.Create(value);

    private static string? Str(JsonObject o, string name)
    {
        var node = o[name];
        if (node is null) { return null; }
        try { return node.GetValue<string>(); }
        catch { return node.ToString(); }
    }

    private static int? Int(JsonObject o, string name)
    {
        if (o[name] is not { } node) { return null; }
        try { return node.GetValue<int>(); }
        catch { return null; }
    }
}
