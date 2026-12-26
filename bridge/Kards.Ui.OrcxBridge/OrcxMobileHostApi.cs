using Kards.Ui.Contracts;
using Orc.UI.Contracts;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kards.Ui.OrcxBridge;

/// <summary>
/// 手机端宿主 API（纯 .NET，可被 .NET Android 的 JavascriptInterface 薄封装，也可被 xUnit 直接验证）：
/// DIY 卡持久化到工作区、牌组读写、本地对战（OrcxMatchFeed）、节点图 Orc ↔ Graph 转换/编译/应用。
/// 所有方法返回 JSON 字符串（camelCase），便于 WebView JS 直接消费。
/// </summary>
public sealed class OrcxMobileHostApi
{
    private readonly OrcxV5ContentService _service;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly object _matchGate = new();
    private OrcxMatchFeed? _match;
    private Task? _submitTask;
    private Tuple<UiTargetRequest, IUiTargetResponder>? _target;
    private string? _matchError;
    private string? _matchRuntimePack;

    public OrcxMobileHostApi(OrcxV5ContentService service)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
    }

    public string ValidateOrc(string? source)
    {
        try
        {
            var result = _service.CompileOrcSource(source ?? "");
            var payload = new
            {
                ok = result.Ok,
                diagnostics = result.Diagnostics.Select(d => new
                {
                    line = d.Line,
                    column = d.Column,
                    code = d.Code,
                    message = d.Message,
                    severity = d.Severity,
                }).ToArray(),
            };
            return JsonSerializer.Serialize(payload, JsonOpts);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new
            {
                ok = false,
                diagnostics = new[] { new { line = 1, column = 0, code = "host-error", message = ex.Message, severity = "error" } },
            }, JsonOpts);
        }
    }

    // ── 手机 DIY 卡持久化（写入移动工作区 cards/，供 BuildRuntimePack 收录进对战） ──

    public string ListDiyCards()
    {
        try
        {
            var dir = _service.UserCardsDir;
            var items = new List<object>();
            if (Directory.Exists(dir))
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*.orcard").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    items.Add(new
                    {
                        fileName = Path.GetFileName(file),
                        id = Path.GetFileNameWithoutExtension(file),
                        source = File.ReadAllText(file),
                    });
                }
            }
            return JsonSerializer.Serialize(new { ok = true, cards = items }, JsonOpts);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { ok = false, error = ex.Message, cards = Array.Empty<object>() }, JsonOpts);
        }
    }

    public string SaveDiyCard(string? id, string? source, string? oldId)
    {
        try
        {
            var cleanId = (id ?? "").Trim();
            if (!Regex.IsMatch(cleanId, @"^[A-Za-z0-9_]+$"))
            {
                return JsonSerializer.Serialize(new { ok = false, error = "卡牌 ID 只能包含英文字母、数字和下划线。" }, JsonOpts);
            }
            var text = source ?? "";
            var dir = _service.UserCardsDir;
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, cleanId + ".orcard");
            var report = _service.CheckOrcardText(text, path);
            if (!report.Ok)
            {
                return JsonSerializer.Serialize(new { ok = false, error = string.Join("\n", report.Errors), errors = report.Errors }, JsonOpts);
            }
            _service.SaveSourceText(path, text, allowDraftOnError: true);
            var oldClean = (oldId ?? "").Trim();
            if (oldClean.Length > 0 && !string.Equals(oldClean, cleanId, StringComparison.OrdinalIgnoreCase))
            {
                var oldPath = Path.Combine(dir, oldClean + ".orcard");
                if (File.Exists(oldPath)) { _service.DeleteSourceFile(oldPath); }
            }
            return JsonSerializer.Serialize(new { ok = true, id = cleanId, fileName = Path.GetFileName(path) }, JsonOpts);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { ok = false, error = ex.Message }, JsonOpts);
        }
    }

    public string DeleteDiyCard(string? id)
    {
        try
        {
            var cleanId = (id ?? "").Trim();
            if (cleanId.Length == 0) { return JsonSerializer.Serialize(new { ok = false, error = "缺少卡牌 ID。" }, JsonOpts); }
            var path = Path.Combine(_service.UserCardsDir, cleanId + ".orcard");
            if (File.Exists(path)) { _service.DeleteSourceFile(path); }
            return JsonSerializer.Serialize(new { ok = true }, JsonOpts);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { ok = false, error = ex.Message }, JsonOpts);
        }
    }

    public string GetCardPool()
    {
        try
        {
            return JsonSerializer.Serialize(new { ok = true, cards = _service.GetCardPool() }, JsonOpts);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { ok = false, error = ex.Message, cards = Array.Empty<object>() }, JsonOpts);
        }
    }

    public string GetDecks()
    {
        try
        {
            return JsonSerializer.Serialize(new { ok = true, decks = _service.ListV5Decks() }, JsonOpts);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { ok = false, error = ex.Message, decks = Array.Empty<object>() }, JsonOpts);
        }
    }

    public string SaveDeck(string? name, string? cardIdsJson)
    {
        try
        {
            var ids = JsonSerializer.Deserialize<string[]>(cardIdsJson ?? "[]") ?? Array.Empty<string>();
            var path = _service.SaveV5Deck(name ?? "", ids);
            return JsonSerializer.Serialize(new { ok = true, path }, JsonOpts);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { ok = false, error = ex.Message }, JsonOpts);
        }
    }

    public string DeleteDeck(string? filePath)
    {
        try
        {
            _service.DeleteV5Deck(filePath ?? "");
            return JsonSerializer.Serialize(new { ok = true }, JsonOpts);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { ok = false, error = ex.Message }, JsonOpts);
        }
    }

    // ── 手机本地对战（复用 OrcxMatchFeed + 工作区规则包） ──

    private static string[]? ParseDeck(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) { return null; }
        try
        {
            var arr = JsonSerializer.Deserialize<string[]>(json);
            if (arr is null) { return null; }
            var ids = arr.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()).ToArray();
            return ids.Length > 0 ? ids : null;
        }
        catch
        {
            return null;
        }
    }

    public string StartMatch(string? playerDeckJson, string? opponentDeckJson)
    {
        try
        {
            // WebView 的 JS Bridge 线程带有 Android 同步上下文；直接在此阻塞等待 StartAsync 会死锁。
            // 放到线程池（无同步上下文）执行，再由调用线程等待结果。
            return Task.Run(() => StartMatchCore(playerDeckJson, opponentDeckJson)).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            lock (_matchGate) { _matchError = ex.Message; }
            return JsonSerializer.Serialize(new { ok = false, error = ex.Message, busy = false }, JsonOpts);
        }
    }

    private string StartMatchCore(string? playerDeckJson, string? opponentDeckJson)
    {
        try
        {
            var player = ParseDeck(playerDeckJson);
            var opponent = ParseDeck(opponentDeckJson);
            lock (_matchGate)
            {
                _submitTask = null;
                _target = null;
                _matchError = null;
                if (_match is not null)
                {
                    try { _match.Dispose(); } catch { }
                    _match = null;
                }
                if (_matchRuntimePack is not null)
                {
                    _service.CleanupRuntimePack(_matchRuntimePack);
                    _matchRuntimePack = null;
                }
            }
            var pack = _service.BuildRuntimePack();
            var feed = new OrcxMatchFeed(new OrcxMatchOptions
            {
                RuntimePackDir = pack,
                PlayerDeckCardIds = player,
                OpponentDeckCardIds = opponent,
                Seed = Random.Shared.Next(1, 1_000_000),
                AutoOpponent = true,
                OpponentStepSeconds = 0.35,
                FirstPlayerSeat = 0,
            });
            feed.ErrorRaised += msg => { lock (_matchGate) { _matchError = msg; } };
            feed.TargetRequested += (req, responder) => { lock (_matchGate) { _target = Tuple.Create(req, responder); } };
            feed.TargetClosed += () => { lock (_matchGate) { _target = null; } };
            lock (_matchGate)
            {
                _match = feed;
                _matchRuntimePack = pack;
            }
            feed.StartAsync().GetAwaiter().GetResult();
            return SnapshotJson();
        }
        catch (Exception ex)
        {
            lock (_matchGate) { _matchError = ex.Message; }
            return JsonSerializer.Serialize(new { ok = false, error = ex.Message, busy = false }, JsonOpts);
        }
    }

    private static string Str(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static string? OptStr(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? OptInt(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Number) { return null; }
        return v.TryGetInt32(out var i) ? i : null;
    }

    public string MatchState() => SnapshotJson();

    public string MatchTick(double delta)
    {
        OrcxMatchFeed? feed;
        lock (_matchGate) { feed = _match; }
        if (feed is not null)
        {
            try { feed.Advance(delta); }
            catch (Exception ex) { lock (_matchGate) { _matchError = ex.Message; } }
        }
        return SnapshotJson();
    }

    public string MatchCommand(string? cmdJson)
    {
        try
        {
            OrcxMatchFeed? feed;
            lock (_matchGate) { feed = _match; }
            if (feed is null) { return SnapshotJson(); }
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(cmdJson) ? "{}" : cmdJson);
            var root = doc.RootElement;
            var type = Str(root, "type");
            UiCommand? command = type switch
            {
                "play" => new PlayCard(Str(root, "uid"), OptInt(root, "supportIndex"), OptStr(root, "targetUid"), OptStr(root, "gapId")),
                "attack" => new AttackUnit(Str(root, "attackerUid"), Str(root, "defenderUid")),
                "move" => new MoveUnit(Str(root, "uid"), Str(root, "toZone") is { Length: > 0 } z ? z : "frontline", OptInt(root, "slotIndex")),
                "command" => new CommandUnit(Str(root, "uid"), OptStr(root, "targetUid"), OptInt(root, "slotIndex")),
                "end" => new EndTurn(),
                "concede" => new Concede(),
                "chooseTarget" => new ChooseTarget(Str(root, "uid")),
                _ => null,
            };
            if (command is null) { return SnapshotJson(); }
            lock (_matchGate) { _matchError = null; }
            var task = feed.SubmitAsync(command);
            lock (_matchGate) { _submitTask = task; }
            _ = task.ContinueWith(t =>
            {
                if (t.IsFaulted)
                {
                    var ex = t.Exception?.GetBaseException();
                    lock (_matchGate) { _matchError = ex?.Message ?? "对局命令执行失败"; }
                }
            }, TaskContinuationOptions.OnlyOnFaulted);
            return SnapshotJson();
        }
        catch (Exception ex)
        {
            lock (_matchGate) { _matchError = ex.Message; }
            return SnapshotJson();
        }
    }

    public string MatchAnswerChoice(string? idsJson)
    {
        Tuple<UiTargetRequest, IUiTargetResponder>? target;
        lock (_matchGate) { target = _target; }
        if (target is not null)
        {
            try
            {
                var ids = JsonSerializer.Deserialize<string[]>(idsJson ?? "[]") ?? Array.Empty<string>();
                var slotName = target.Item1.Slots.FirstOrDefault()?.Name ?? "choice";
                var dict = new Dictionary<string, IReadOnlyList<string>> { [slotName] = ids };
                if (target.Item2.Complete(target.Item1.RequestId, dict))
                {
                    lock (_matchGate) { _target = null; }
                }
                else
                {
                    lock (_matchGate) { _matchError = "选择未通过，请重新选择。"; }
                }
            }
            catch (Exception ex)
            {
                lock (_matchGate) { _matchError = ex.Message; }
            }
        }
        return SnapshotJson();
    }

    public string MatchCancelChoice()
    {
        Tuple<UiTargetRequest, IUiTargetResponder>? target;
        lock (_matchGate) { target = _target; }
        if (target is not null)
        {
            try { target.Item2.Cancel(target.Item1.RequestId); } catch { }
            lock (_matchGate) { _target = null; }
        }
        return SnapshotJson();
    }

    public string MatchDispose()
    {
        lock (_matchGate)
        {
            if (_match is not null)
            {
                try { _match.Dispose(); } catch { }
                _match = null;
            }
            _target = null;
            _submitTask = null;
            if (_matchRuntimePack is not null)
            {
                try { _service.CleanupRuntimePack(_matchRuntimePack); } catch { }
                _matchRuntimePack = null;
            }
        }
        return JsonSerializer.Serialize(new { ok = true, busy = false }, JsonOpts);
    }

    private string SnapshotJson()
    {
        OrcxMatchFeed? feed;
        Tuple<UiTargetRequest, IUiTargetResponder>? target;
        string? error;
        Task? submit;
        lock (_matchGate)
        {
            feed = _match;
            target = _target;
            error = _matchError;
            submit = _submitTask;
        }
        if (feed is null)
        {
            return JsonSerializer.Serialize(new { ok = false, error = error ?? "对局尚未开始。", busy = false }, JsonOpts);
        }
        var payload = new
        {
            ok = true,
            error,
            busy = feed.IsSubmitting || (submit is { IsCompleted: false }),
            rejection = feed.LastRejectionReason,
            view = feed.CurrentView,
            actions = feed.CurrentActions,
            pendingTarget = target?.Item1,
        };
        return JsonSerializer.Serialize(payload, JsonOpts);
    }

    // ── 手机节点图 DIY（动作目录 / Orc 源码 ↔ 节点图 / 编译 / 应用） ──

    public string GetActionCatalog()
    {
        try
        {
            return JsonSerializer.Serialize(new { ok = true, actions = _service.GetActionCatalog() }, JsonOpts);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { ok = false, error = ex.Message, actions = Array.Empty<object>() }, JsonOpts);
        }
    }

    public string GetTriggers()
    {
        try
        {
            return JsonSerializer.Serialize(new { ok = true, triggers = OrcxV5ContentService.GetTriggerCatalog() }, JsonOpts);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { ok = false, error = ex.Message, triggers = Array.Empty<object>() }, JsonOpts);
        }
    }

    public string OrcToGraph(string? source)
    {
        try
        {
            var catalog = _service.GetActionCatalog();
            var doc = OrcxOrcDocument.Parse(source ?? "");
            var graph = doc.GetEffectGraphTolerant(0, catalog);
            var payload = new
            {
                ok = true,
                representable = graph.IsRepresentable,
                reason = graph.UnrepresentableReason ?? "",
                graph = OrcxEffectGraphSerializer.ToJson(graph),
                preview = OrcxEffectGraphCompiler.ToOrcPreview(graph, catalog),
                methodCount = doc.Methods.Count,
                trigger = graph.On,
            };
            return JsonSerializer.Serialize(payload, JsonOpts);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { ok = false, error = ex.Message, representable = false, reason = ex.Message }, JsonOpts);
        }
    }

    public string CompileGraph(string? graphJson)
    {
        try
        {
            var catalog = _service.GetActionCatalog();
            var graph = OrcxEffectGraphSerializer.Parse(graphJson ?? "{}");
            var errors = OrcxEffectGraphCompiler.Validate(graph, catalog).ToList();
            var warnings = new List<string>();
            object? effect = null;
            var preview = "";
            var ok = errors.Count == 0;
            if (ok)
            {
                try
                {
                    var compiled = OrcxEffectGraphCompiler.Compile(graph);
                    warnings.AddRange(compiled.Warnings);
                    effect = OrcxEffectGraphCompiler.CompileToEffect(graph, catalog);
                    preview = OrcxEffectGraphCompiler.ToOrcPreview(graph, catalog);
                }
                catch (Exception ex)
                {
                    ok = false;
                    errors.Add(ex.Message);
                }
            }
            return JsonSerializer.Serialize(new { ok, errors, warnings, preview, effect }, JsonOpts);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { ok = false, errors = new[] { ex.Message }, warnings = Array.Empty<string>(), preview = "", effect = (object?)null }, JsonOpts);
        }
    }

    public string ApplyGraphToOrc(string? source, string? graphJson)
    {
        try
        {
            var catalog = _service.GetActionCatalog();
            var graph = OrcxEffectGraphSerializer.Parse(graphJson ?? "{}");
            var errors = OrcxEffectGraphCompiler.Validate(graph, catalog);
            if (errors.Count > 0)
            {
                return JsonSerializer.Serialize(new { ok = false, error = errors[0], errors, warnings = Array.Empty<string>(), diagnostics = Array.Empty<object>() }, JsonOpts);
            }
            var compiled = OrcxEffectGraphCompiler.Compile(graph);
            if (compiled.Warnings.Count > 0)
            {
                return JsonSerializer.Serialize(new { ok = false, error = compiled.Warnings[0], errors = compiled.Warnings, warnings = compiled.Warnings, diagnostics = Array.Empty<object>() }, JsonOpts);
            }
            var effect = OrcxEffectGraphCompiler.CompileToEffect(graph, catalog);
            var doc = OrcxOrcDocument.Parse(source ?? "");
            if (!doc.SetEffectFromJson(0, effect, out var diagnostics))
            {
                var first = diagnostics.FirstOrDefault(d => d.Severity != "warning")?.Message ?? "节点图无法写入 Orc 源码。";
                return JsonSerializer.Serialize(new { ok = false, error = first, errors = diagnostics.Select(d => d.Message).ToArray(), warnings = Array.Empty<string>(), diagnostics }, JsonOpts);
            }
            var newSource = doc.ToSource();
            var check = _service.CompileOrcSource(newSource);
            if (!check.Ok)
            {
                var first = check.Diagnostics.FirstOrDefault(d => d.Severity != "warning")?.Message ?? "生成的 Orc 源码编译失败。";
                return JsonSerializer.Serialize(new { ok = false, error = first, errors = check.Diagnostics.Select(d => d.Message).ToArray(), warnings = compiled.Warnings, diagnostics = check.Diagnostics }, JsonOpts);
            }
            return JsonSerializer.Serialize(new { ok = true, source = newSource, errors = Array.Empty<string>(), warnings = compiled.Warnings, diagnostics = diagnostics }, JsonOpts);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { ok = false, error = ex.Message, errors = new[] { ex.Message }, warnings = Array.Empty<string>(), diagnostics = Array.Empty<object>() }, JsonOpts);
        }
    }
}
