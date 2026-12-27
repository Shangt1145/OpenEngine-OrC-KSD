using System.Threading.Channels;
using Kards.Ui.Contracts;
using Orc.Kernel;
using Orc.Orcx;
using Orc.UI.Contracts;

namespace Kards.Ui.OrcxBridge;

/// <summary>`OrcxMatchFeed` 开局参数。所有卡 id 均为 `.orcard` 官方卡 id（如 <c>1_infantry_regiment</c>）。</summary>
public sealed record OrcxMatchOptions
{
    public required string RuntimePackDir { get; init; }
    public IReadOnlyList<string>? PlayerDeckCardIds { get; init; }
    public IReadOnlyList<string>? OpponentDeckCardIds { get; init; }
    public string PlayerName { get; init; } = "我方";
    public string OpponentName { get; init; } = "AI 对手";

    /// <summary>把官方卡 id 映射为 `TextureCache` 可加载的路径（`res://...` 或 `packfull://...`）。</summary>
    public Func<string, string>? ArtLookup { get; init; }

    public int Seed { get; init; } = 61;
    public bool AutoOpponent { get; init; } = true;
    public double OpponentStepSeconds { get; init; } = 0.75;
    public int FirstPlayerSeat { get; init; } = 0;
    public int OpeningHandSize { get; init; } = 4;
    public int MaxKreditSlots { get; init; } = 12;

    /// <summary>单步自动测试/验证夹具：关闭自动推进对手，由外部直接驱动双方命令。</summary>
    public bool ManualOpponent { get; init; }

    /// <summary>
    /// 联机：由远端真人玩家控制的座位（不跑 AI、不自动应答其选择；其命令经 <c>SubmitForSeatAsync</c> 注入，
    /// 其投影/演出经 <c>SeatPublished</c> 输出，其选靶经 <c>TargetRequested</c> + <c>PendingTargetSeat</c> 交给网络层转发）。
    /// </summary>
    public IReadOnlyCollection<int>? RemoteHumanSeats { get; init; }
}

/// <summary>
/// 用 v5 内核（<see cref="GameKernel"/> + <see cref="OrcxRuntime"/>）驱动 Godot 现有 <see cref="IMatchFeed"/> 的对局桥。
/// <para>
/// 线程模型：所有引擎推进都串行投递到一条专用后台工作线程队列；只有玩家选目标的回调会在 Godot 主线程直接
/// 调 `ChoiceBroker.TryAnswer*`（`ChoiceBroker` 内部加锁且 `RunContinuationsAsynchronously`，不阻塞主线程）。
/// 界面事件允许在工作线程触发——`Main.BindFeed` 对非 `OrcMatchRunner` 的 feed 统一用 `Callable.CallDeferred` 编组回主线程。
/// </para>
/// </summary>
public sealed class OrcxMatchFeed : IMatchFeed, IDisposable
{
    private sealed record ActiveChoice(string RequestId, string SlotName, bool IsOption, int Count, HashSet<string> Candidates);

    private readonly OrcxMatchOptions _options;
    private readonly Channel<Func<Task>> _queue = Channel.CreateUnbounded<Func<Task>>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Dictionary<string, UiCardDefinition> _definitions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _aiSkipCardIds = new(StringComparer.Ordinal);
    private readonly object _stateGate = new();

    private Task? _workerLoop;
    private bool _started;
    private bool _disposed;
    private int _busyCount;
    private double _opponentTimer;
    private int _aiStepsThisTurn;
    private int _aiOrdersThisTurn;
    private int _aiCountersThisTurn;
    private UiMatchView? _view;
    private UiBattleActions _actions = new();
    private volatile bool _targetPending;
    private ActiveChoice? _activeChoice;
    private string? _preselectedTargetUid;
    private string? _denyReason;
    private int _concededSeat = -1;
    private bool mutualSurrender;
    private int _executingSeat;
    private string? _lastRefusalReason;
    private int _pendingTargetSeat = -1;
    private EntityId _matchEntity;
    private OrcxWorldContext _world = null!;

    public OrcxMatchFeed(OrcxMatchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        MatchId = $"v5-{Guid.NewGuid():N}"[..14];
    }

    public string MatchId { get; }
    public UiMatchView? CurrentView { get { lock (_stateGate) { return _view; } } }
    public UiBattleActions CurrentActions { get { lock (_stateGate) { return _actions; } } }
    public bool IsSubmitting => Volatile.Read(ref _busyCount) > 0;
    public bool IsRunning => _started && !_disposed;
    public bool MulliganPending => false;
    public bool TargetPending => _targetPending;
    public string? MulliganRequestId => null;
    public string? LastRejectionReason { get; private set; }

    /// <summary>当前挂起的选择请求属于哪个座位（0＝本地视角；1＝远端真人座位）。</summary>
    public int PendingTargetSeat => _pendingTargetSeat;

    public Func<UiActionInteractionState>? InteractionStateReader { get; set; }

    /// <summary>宿主内小游戏运行器（客户端窗口实现；未设置时无头模式自动解析）。</summary>
    public IOrcxMiniGameHost? MiniGameHost { get; set; }

    /// <summary>对局运行时（用于挂载小游戏宿主/读取已注册小游戏）。</summary>
    public OrcxRuntime Runtime { get; private set; } = null!;

    public event Action<UiMatchView, UiBattleActions>? ProjectionReady;
    public event Action<UiPresentationResolution, UiBattleActions>? PresentationReady;
    public event Action<OrcxSequence>? SequenceReady;
    /// <summary>
    /// 联机主机：每个远端真人座位在状态变化后收到自己的投影/行动集/演出序列（按该座位视角脱敏与镜像）。
    /// 座位 0（主机本地视角）仍走 <c>ProjectionReady</c>/<c>SequenceReady</c>，不在此事件重复发送。
    /// </summary>
    public event Action<int, UiMatchView, UiBattleActions, OrcxSequence?>? SeatPublished;
    private int presentationCursor;
    private readonly Dictionary<(int Seat, string Uid), UiCardView> presentationCards = new();
#pragma warning disable CS0067 // 契约预留事件：当前 v5 规则包不含起手换牌阶段；CombatReady 由 SequenceReady/ProjectionReady 替代，未单独触发。
    public event Action<IReadOnlyList<UiOrderImpact>, UiMatchView, UiBattleActions>? CombatReady;
    public event Action? MulliganRequested;
#pragma warning restore CS0067
    public event Action<UiTargetRequest, IUiTargetResponder>? TargetRequested;
    public event Action? TargetClosed;
    public event Action<UiCommand>? CommandRefused;
    public event Action<string>? ErrorRaised;
    public event Action<string>? HintRequested;

    private GameKernel Kernel { get; set; } = null!;
    private int ViewerSeat => 0;
    private int AiSeat => 1;
    private bool IsRemoteHumanSeat(int seatIndex) => _options.RemoteHumanSeats?.Contains(seatIndex) == true;
    private IEnumerable<int> PresentationSeats()
    {
        yield return ViewerSeat;
        if (_options.RemoteHumanSeats is { } seats)
        {
            foreach (var seat in seats) { if (seat != ViewerSeat) { yield return seat; } }
        }
    }

    /// <summary>装载规则包、初始化世界并按指定牌表洗牌发牌。必须在订阅事件后调用一次。</summary>
    public Task StartAsync(CancellationToken ct = default)
    {
        if (_started) { return Task.CompletedTask; }
        _started = true;
        _workerLoop = Task.Run(RunWorkerLoopAsync);
        return EnqueueAsync(InitializeCoreAsync, trackBusy: true, ct);
    }

    private async Task RunWorkerLoopAsync()
    {
        await foreach (var item in _queue.Reader.ReadAllAsync())
        {
            try { await item().ConfigureAwait(false); }
            catch (Exception ex) when (!_disposed) { ErrorRaised?.Invoke(ex.Message); }
        }
    }

    private Task EnqueueAsync(Func<Task> work, bool trackBusy = false, CancellationToken ct = default)
    {
        if (_disposed) { return Task.CompletedTask; }
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Writer.TryWrite(async () =>
        {
            if (_disposed) { tcs.TrySetResult(); return; }
            if (trackBusy) { Interlocked.Increment(ref _busyCount); }
            try
            {
                await work().ConfigureAwait(false);
                tcs.TrySetResult();
            }
            catch (OperationCanceledException) { tcs.TrySetResult(); }
            catch (Exception ex)
            {
                ErrorRaised?.Invoke(ex.Message);
                tcs.TrySetException(ex);
            }
            finally
            {
                if (trackBusy) { Interlocked.Decrement(ref _busyCount); }
            }
        });
        return tcs.Task;
    }

    private readonly Dictionary<string,(string Side,int Max)> unitOrders=new();
    private string[]? OrderPool(string cardId,int seat)
    {
        if(!unitOrders.TryGetValue(cardId,out var spec)) return null;
        return new[]{seat,1-seat}.Where(i=>spec.Side=="any" || (spec.Side=="friendly")== (i==seat))
            .SelectMany(BoardUnitsOf).Where(u=>Num(Kernel.GetField(u,"attack"))<=spec.Max)
            .Select(u=>u.Value).ToArray();
    }

    private async Task InitializeCoreAsync()
    {
        Runtime = new OrcxRuntime().LoadPack(_options.RuntimePackDir);
        Runtime.MiniGameHost ??= MiniGameHost ?? new OrcxAutoMiniGameHost();
        Kernel = new GameKernel(seed: _options.Seed);
        mutualSurrender=false;
        Kernel.Subscribe("match.surrender", _=>{
            mutualSurrender=true;
            return Task.CompletedTask;
        });
        if (SequenceReady != null || SeatPublished != null)
        {
            foreach (var signalName in new[]{"unit.deployed","unit.summoned","unit.mustered","order.requested","countermeasure.triggered"})
                Kernel.Subscribe(signalName, signal =>
                {
                    var uid=signal.Payload?.GetValueOrDefault("card") ?? signal.Payload?.GetValueOrDefault("unit");
                    if (uid is string id)
                    {
                        foreach (var seat in PresentationSeats())
                        {
                            if (SnapshotPresentationCard(id, seat) is { } card) { presentationCards[(seat, id)] = card; }
                        }
                    }
                    return Task.CompletedTask;
                });
        }

        SubscribeChoiceHandlers(Kernel);

        _world = await Runtime.RunWorldAsync(Kernel);
        foreach(var effect in _world.Entries("card-effects"))
        {
            if(Str(effect,"trigger")!="order" || !effect.TryGetProperty("actions",out var steps)) continue;
            foreach(var step in steps.EnumerateArray())
            foreach(var section in new[]{"bind","args"})
            {
                if(!step.TryGetProperty(section,out var fields) || fields.ValueKind!=System.Text.Json.JsonValueKind.Object) continue;
                foreach(var field in fields.EnumerateObject())
                {
                    var spec=field.Value.ToString();
                    if(!spec.StartsWith("$select(") || !spec.EndsWith(")")) continue;
                    var args=spec[8..^1].Split(';').Select(x=>x.Split('=',2)).Where(x=>x.Length==2)
                        .ToDictionary(x=>x[0],x=>x[1]);
                    if(args.GetValueOrDefault("pick")!="player" || args.GetValueOrDefault("type")!="unit" ||
                       args.GetValueOrDefault("count")!="1" ||
                       args.Keys.Any(x=>x is not ("side" or "type" or "count" or "pick" or "maxAttack"))) continue;
                    unitOrders.TryAdd(Str(effect,"cardId"),(args.GetValueOrDefault("side")??"friendly",
                        int.TryParse(args.GetValueOrDefault("maxAttack"),out int limit)?limit:int.MaxValue));
                }
            }
        }

        var seats = Kernel.Query(kind: "seat").OrderBy(s => Num(Kernel.GetField(s, "seatIndex"))).ToArray();
        var defaultDeck = DefaultDeckIds(seats[0]);
        var playerDeck = NormalizeDeckList(_options.PlayerDeckCardIds, defaultDeck);
        var opponentDeck = NormalizeDeckList(_options.OpponentDeckCardIds, defaultDeck);
        var handSize = _options.OpeningHandSize > 0 ? _options.OpeningHandSize : (int)Num(Convert.ToInt64(GetWorldInt("handSize", 4)));

        for (var i = 0; i < seats.Length; i++)
        {
            DealFreshDeck(seats[i], i, i == ViewerSeat ? playerDeck : opponentDeck, handSize);
        }

        _matchEntity = Kernel.Query(kind: "match").First();
        var first = Math.Clamp(_options.FirstPlayerSeat, 0, seats.Length - 1);
        Kernel.SetField(_matchEntity, "activeSeat", (long)first);
        Kernel.SetField(_matchEntity, "turn", 1L);
        Kernel.SetField(_matchEntity, "winner", -1L);

        for (var i = 0; i < seats.Length; i++)
        {
            var slots = i == first ? 1L : 0L;
            Kernel.SetField(seats[i], "pointSlots", slots);
            Kernel.SetField(seats[i], "resources", slots);
        }

        PublishProjection(fromInit: true);
    }


    private long GetWorldInt(string key, long fallback)
    {
        try
        {
            var raw = _world.Raw(key);
            return raw.ValueKind == System.Text.Json.JsonValueKind.Number ? raw.GetInt64() : fallback;
        }
        catch { return fallback; }
    }

    private IReadOnlyList<string> DefaultDeckIds(EntityId seat)
    {
        // 用 setup 建好的初始牌堆 cardId 作为缺省牌表（world.json 的 starterDeck）
        var deckRaw = Kernel.GetField(seat, "deck") as string;
        if (deckRaw is null) { return new[] { "1_infantry_regiment" }; }
        var ids = Kernel.Members(new ContainerId(deckRaw)).Select(c => Convert.ToString(Kernel.GetField(c, "cardId")) ?? "").Where(s => s.Length > 0).ToList();
        return ids.Count > 0 ? ids : new[] { "1_infantry_regiment" };
    }

    private List<string> NormalizeDeckList(IReadOnlyList<string>? requested, IReadOnlyList<string> fallback)
    {
        // 牌组口径（2026-12-26 与 GPT 对齐）：允许任意张数 >= 1 的短牌组（便于 DIY 单卡试打），
        // 仅当没有任何有效卡牌（空/全部非法 id）时才回退到默认牌组。
        var valid = (requested ?? Array.Empty<string>())
            .Where(id => !string.IsNullOrWhiteSpace(id) && _world.Find("cards", "id", id) is not null)
            .ToList();
        return valid.Count >= 1 ? valid : fallback.ToList();
    }

    private void DealFreshDeck(EntityId seat, int seatIndex, IReadOnlyList<string> deckIds, int handSize)
    {
        var deck = new ContainerId(Convert.ToString(Kernel.GetField(seat, "deck"))!);
        var hand = new ContainerId(Convert.ToString(Kernel.GetField(seat, "hand"))!);

        foreach (var existing in Kernel.Members(hand).Concat(Kernel.Members(deck)).ToArray())
        {
            Kernel.RemoveFrom(hand, existing);
            Kernel.RemoveFrom(deck, existing);
            Kernel.DestroyEntity(existing);
        }

        var shuffled = deckIds.ToArray();
        var rng = new Random(_options.Seed * 31 + seatIndex);
        for (var i = shuffled.Length - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (shuffled[i], shuffled[j]) = (shuffled[j], shuffled[i]);
        }

        foreach (var cardId in shuffled)
        {
            var card = CreateCardEntity(cardId, seatIndex);
            if (card != default) { Kernel.Insert(deck, card); }
        }

        for (var i = 0; i < handSize && Kernel.Members(deck).Count > 0; i++)
        {
            Kernel.Move(deck, hand, Kernel.Members(deck)[0]);
        }
    }

    private EntityId CreateCardEntity(string cardId, int ownerSeat)
    {
        var template = _world.Find("cards", "id", cardId);
        if (template is null) { return default; }
        var t = template.Value;
        var card = Kernel.CreateEntity("card", new[] { "card" });
        Kernel.SetField(card, "cardId", cardId);
        var nameZh = Str(t, "name_zh");
        Kernel.SetField(card, "name", nameZh.Length > 0 ? nameZh : cardId);
        Kernel.SetField(card, "name_en", Str(t, "name_en"));
        Kernel.SetField(card, "cost", NumField(t, "cost", 1));
        Kernel.SetField(card, "attack", NumField(t, "attack", 0));
        Kernel.SetField(card, "defense", NumField(t, "defense", 0));
        Kernel.SetField(card, "operationCost", NumField(t, "operationCost", 0));
        Kernel.SetField(card, "type", Str(t, "type"));
        Kernel.SetField(card, "faction", Str(t, "faction"));
        Kernel.SetField(card, "rarity", Str(t, "rarity"));
        Kernel.SetField(card, "set", Str(t, "set"));
        Kernel.SetField(card, "baseAttack", NumField(t, "attack", 0));
        Kernel.SetField(card, "baseDefense", NumField(t, "defense", 0));
        Kernel.SetField(card, "ownerSeat", (long)ownerSeat);

        if (t.TryGetProperty("keywords", out var kws) && kws.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            foreach (var kwEl in kws.EnumerateArray())
            {
                var kw = kwEl.GetString();
                if (string.IsNullOrEmpty(kw)) { continue; }
                Kernel.SetField(card, "keyword." + kw, true);
                Kernel.AddTag(card, kw!);
            }
        }
        return card;
    }

    public Task SubmitAsync(UiCommand command, CancellationToken ct = default)
        => SubmitForSeatCoreAsync(ViewerSeat, command, ct);

    /// <summary>
    /// 联机主机：以指定座位身份提交一条命令（如座位 1 的远端玩家命令）。
    /// 返回是否被接受与拒绝原因；拒绝不会触发本地 <c>CommandRefused</c>/<c>HintRequested</c>。
    /// </summary>
    public async Task<(bool Accepted, string? Reason)> SubmitForSeatAsync(int seatIndex, UiCommand command, CancellationToken ct = default)
    {
        if (_disposed || !_started || command is null) { return (false, "对局尚未开始。"); }
        var result = (Accepted: false, Reason: (string?)null);
        await EnqueueAsync(async () =>
        {
            var before = _view;
            var handled = await ExecutePlayerCommandAsync(command, seatIndex).ConfigureAwait(false);
            result = (handled, handled ? null : _lastRefusalReason);
            if (handled) { PublishProjection(previous: before); }
            else { PublishProjection(previous: before, forceActionsOnly: false); }
        }, trackBusy: true, ct).ConfigureAwait(false);
        return result;
    }

    private async Task SubmitForSeatCoreAsync(int seatIndex, UiCommand command, CancellationToken ct)
    {
        if (_disposed || !_started || command is null) { return; }
        await EnqueueAsync(async () =>
        {
            var before = _view;
            var handled = await ExecutePlayerCommandAsync(command, seatIndex).ConfigureAwait(false);
            if (handled) { PublishProjection(previous: before); }
            else { PublishProjection(previous: before, forceActionsOnly: false); }
        }, trackBusy: true, ct).ConfigureAwait(false);
    }

    private async Task<bool> ExecutePlayerCommandAsync(UiCommand command, int seatIndex = 0)
    {
        _executingSeat = seatIndex;
        _lastRefusalReason = null;
        if (seatIndex == ViewerSeat) { LastRejectionReason = null; }
        _denyReason = null;
        if (_concededSeat >= 0 || GameOver())
        {
            Refuse(command, "对局已经结束。");
            return false;
        }

        if (command is Concede)
        {
            _concededSeat = seatIndex;
            var seatCount = Math.Max(1, (int)Num(Kernel.GetField(_matchEntity, "seatCount")));
            Kernel.SetField(_matchEntity, "winner", (long)((seatIndex + 1) % seatCount));
            Runtime.CancelChoices("concede");
            return true;
        }

        var activeSeat = (int)Num(Kernel.GetField(_matchEntity, "activeSeat"));
        if (activeSeat != seatIndex)
        {
            Refuse(command, "现在是对手回合，请稍候。");
            return false;
        }

        var seat = SeatEntity(seatIndex);
        switch (command)
        {
            case EndTurn:
            {
                await Runtime.InvokeAsync("std.advanceTurn", new OrcxCall(Kernel, new Dictionary<string, object?> { ["match"] = _matchEntity.Value })).ConfigureAwait(false);
                RefillActiveSeatKredits();
                ResetAiTurnCounters();
                return true;
            }

            case PlayCard play:
            {
                // 已武装反制（投影在 SelfHand 且 IsCounterArmed=true）：再次拖到战场 = 取消反制回手并退还费用
                var armed = FindArmedCounter(seat, play.Uid);
                if (armed != default) { return await DisarmCounterAsync(seat, armed).ConfigureAwait(false); }

                var card = FindInHand(seat, play.Uid);
                if (card == default) { Refuse(command, "这张牌不在手牌中。"); return false; }
                var type = Text(Kernel.GetField(card, "type"));
                if (OrderPool(Text(Kernel.GetField(card,"cardId")),seatIndex) is {} pool &&
                    (pool.Length==0 || play.TargetUid!=null && !pool.Contains(play.TargetUid)))
                { Refuse(command,"请选择场上单位。"); return false; }
                if (IsUnitType(type))
                {
                    var support = LineContainer(seat, 0);
                    if (Kernel.Members(support).Count >= SupportCapacity())
                    {
                        Refuse(command, "支援阵线已满（总部也占一个位置）。");
                        return false;
                    }

                    _denyReason = null;
                    _preselectedTargetUid = play.TargetUid;
                    try
                    {
                        await Runtime.InvokeAsync("std.deploy", new OrcxCall(Kernel, new Dictionary<string, object?>
                        {
                            ["seat"] = seat.Value, ["line"] = 0L, ["card"] = card.Value,
                        })).ConfigureAwait(false);
                    }
                    finally { _preselectedTargetUid = null; }

                    // A lethal deployment response consumed the card successfully.
                    if (!Kernel.Exists(card)) return true;
                    var supportNow = LineContainer(seat, 0);
                    if (!Kernel.Members(supportNow).Contains(card))
                    {
                        Refuse(command, DenyMessage(_denyReason, "无法部署该单位。"));
                        return false;
                    }

                    Kernel.SetField(card, "deployedTurn", Kernel.GetField(_matchEntity, "turn"));
                    InsertSupport(seat, card, play.SupportIndex);
                    return true;
                }

                _denyReason = null;
                _preselectedTargetUid = play.TargetUid;
                try
                {
                    await Runtime.InvokeAsync("std.playOrder", new OrcxCall(Kernel, new Dictionary<string, object?>
                    {
                        ["seat"] = seat.Value, ["card"] = card.Value,
                    })).ConfigureAwait(false);
                }
                finally { _preselectedTargetUid = null; }

                if (Kernel.Exists(card) && Kernel.Members(HandContainer(seat)).Contains(card))
                {
                    Refuse(command, DenyMessage(_denyReason, "无法打出该指令。"));
                    return false;
                }
                return true;
            }

            case MoveUnit move:
                return await MoveUnitCoreAsync(seat, move.Uid, move.ToZone, move.SlotIndex, command).ConfigureAwait(false);

            case AttackUnit attack:
                return await AttackCoreAsync(seat, attack.AttackerUid, attack.DefenderUid, command).ConfigureAwait(false);

            case CommandUnit cmd:
                if (!string.IsNullOrWhiteSpace(cmd.TargetUid))
                {
                    var targetEntity = new EntityId(cmd.TargetUid);
                    if (Kernel.Exists(targetEntity) && Num(Kernel.GetField(targetEntity, "ownerSeat")) == seatIndex)
                    {
                        Refuse(command, "不能攻击己方单位。");
                        return false;
                    }
                    return await AttackCoreAsync(seat, cmd.Uid, cmd.TargetUid, command).ConfigureAwait(false);
                }
                if (cmd.SlotIndex is { } slotIdx)
                {
                    return await MoveUnitCoreAsync(seat, cmd.Uid, "frontline", slotIdx, command).ConfigureAwait(false);
                }
                return await MoveUnitCoreAsync(seat, cmd.Uid, "frontline", null, command).ConfigureAwait(false);

            case RetreatUnit:
                Refuse(command, "撤退需要卡牌效果。");
                return false;

            case ChooseMulligan:
                return false;

            default:
                return false;
        }
    }

    private async Task<bool> MoveUnitCoreAsync(EntityId seat, string uid, string toZone, int? slotIndex, UiCommand? command)
    {
        var unit = EntityByUid(uid);
        if (unit == default || Num(Kernel.GetField(unit, "ownerSeat")) != Num(Kernel.GetField(seat,"seatIndex"))) { Refuse(command, "找不到该己方单位。"); return false; }
        var lineIndex = (int)Num(Kernel.GetField(unit, "lineIndex") ?? -1L);
        if (lineIndex < 0) { Refuse(command, "只有已部署在场上的单位才能移动。"); return false; }

        var targetLine = toZone is "frontline" or "line.1" or "1" ? 1 : 0;
        if (targetLine == lineIndex) { Refuse(command, "单位已在该阵线上。"); return false; }
        if (targetLine == 1 && FrontlineRemoved)
        {
            Refuse(command, "前线已被移除，无法推进。");
            return false;
        }
        if (targetLine == 1 && EnemyControlsFrontline(seat))
        {
            Refuse(command, "敌方控制前线，清除敌方前线单位后才能推进。");
            return false;
        }

        if (targetLine != 1) { Refuse(command, "常规移动只能从支援线推进，撤退需要卡牌效果。"); return false; }
        if (!CanUnitMoveNow(unit)) { Refuse(command, "当前不能移动，或指挥点不足。"); return false; }
        var targetContainer = LineContainer(seat, targetLine);
        if (Kernel.Members(targetContainer).Count >= LineCapacity())
        {
            Refuse(command, targetLine == 1 ? "前线已满（5/5）。" : "支援阵线已满（5/5）。");
            return false;
        }

        var fromContainer = LineContainer(seat, lineIndex);
        var result = await OperateAsync(seat,unit,"std.move",new Dictionary<string, object?>
        {
            ["entity"] = unit.Value, ["from"] = fromContainer.Value, ["to"] = targetContainer.Value,
        }).ConfigureAwait(false);

        if (result is long l && l == 0L)
        {
            Refuse(command, BoolField(unit, "freeMoveAndAttack") ? "该单位当前无法移动。" : "该单位本回合已移动或攻击过，无法再次移动。");
            return false;
        }
        if (targetLine == 0) InsertSupport(seat,unit,slotIndex);
        else Kernel.SetField(unit,"leftOfHq",false);
        if (targetLine != 0 && slotIndex is { } idx) { ReorderInContainer(targetContainer, unit, idx); }
        return true;
    }

    private async Task<bool> AttackCoreAsync(EntityId seat, string attackerUid, string defenderUid, UiCommand? command)
    {
        var attacker = EntityByUid(attackerUid);
        var target = EntityByUid(defenderUid);
        if (attacker == default || target == default) { Refuse(command, "攻击方或目标已不存在。"); return false; }

        if (Num(Kernel.GetField(attacker,"ownerSeat")) != Num(Kernel.GetField(seat,"seatIndex")))
        { Refuse(command,"只能操作本方单位。"); return false; }
        if (!CanUnitAttackNow(attacker)) { Refuse(command, "该单位本回合不能攻击（刚部署未闪击、已行动、攻击力为 0 或指挥点不足）。"); return false; }
        if (!IsLegalAttackTarget(attacker, target, out var reason)) { Refuse(command, reason); return false; }

        var result = await OperateAsync(seat,attacker,"std.attack",new Dictionary<string, object?>
        {
            ["attacker"] = attacker.Value, ["target"] = target.Value,
        }).ConfigureAwait(false);
        if (result is long l && l == 0L)
        {
            Refuse(command, "攻击未能执行（受规则限制）。");
            return false;
        }
        return true;
    }

    private void Refuse(UiCommand? command, string reason)
    {
        if (command is null) return;
        _lastRefusalReason = reason;
        if (_executingSeat != ViewerSeat) { return; }
        LastRejectionReason = reason;
        CommandRefused?.Invoke(command);
        HintRequested?.Invoke(reason);
    }

    private static string DenyMessage(string? reason, string fallback) => reason switch
    {
        "not-enough-resources" => "指挥点不足，无法打出。",
        "unit-type-limit" => "受场上兵种类型数量上限限制（limitUnitTypes），无法部署该兵种。",
        "no-line" => "目标阵线不可用。",
        "hand-empty" => "手牌为空。",
        "not-in-hand" => "该牌不在手牌中。",
        null or "" => fallback,
        _ => fallback + $"（{reason}）",
    };

    /// <summary>每帧由 Godot `Main._Process` 调用：推进轻量对手 AI（每次只做一个动作，界面逐步可见）。</summary>
    public void Advance(double delta)
    {
        if (_disposed || !_started || !_options.AutoOpponent || _options.ManualOpponent) { return; }
        if (_targetPending || IsSubmitting) { return; }

        var view = CurrentView;
        if (view is null || view.Phase != "play" || view.ActivePlayerSide != "enemy") { _opponentTimer = 0; return; }

        _opponentTimer += delta;
        if (_opponentTimer < _options.OpponentStepSeconds) { return; }
        _opponentTimer = 0;
        _ = EnqueueAsync(OpponentStepAsync, trackBusy: true);
    }

    private ContainerId? CountermeasuresContainer(EntityId seat)
    {
        var raw = Kernel.GetField(seat, "countermeasures") as string;
        return string.IsNullOrWhiteSpace(raw) ? null : new ContainerId(raw);
    }

    private EntityId FindArmedCounter(EntityId seat, string uid)
    {
        var cm = CountermeasuresContainer(seat);
        if (cm is null || string.IsNullOrWhiteSpace(uid)) { return default; }
        foreach (var member in Kernel.Members(cm.Value))
        {
            if (member.Value == uid) { return member; }
        }
        return default;
    }

    private async Task<bool> DisarmCounterAsync(EntityId seat, EntityId card)
    {
        var refund = (int)Math.Max(0L, EffectiveCostOf(card));
        var moved = await Runtime.InvokeAsync("std.returnToHand", new OrcxCall(Kernel, new Dictionary<string, object?>
        {
            ["entity"] = card.Value,
        })).ConfigureAwait(false);
        if (moved is long l && l == 0L || !Kernel.Exists(card) || !Kernel.Members(HandContainer(seat)).Contains(card))
        {
            Refuse(new PlayCard(card.Value), "当前无法取消该反制。");
            return false;
        }
        var cap = (int)Num(Kernel.GetField(seat, "pointSlots"));
        var cur = (int)Num(Kernel.GetField(seat, "resources"));
        // 退费口径：不超过上限；若当前已高于上限（临时溢出）则保留溢出并全额退还实付值（current + refund）。
        var next = OrcxResourceMath.RefundResources(cur, cap, refund);
        Kernel.SetField(seat, "resources", (long)next);
        Kernel.Emit("countermeasure.disarmed",new Dictionary<string,object?> { ["card"]=card.Value });
        return true;
    }

    private void ResetAiTurnCounters()
    {
        _aiSkipCardIds.Clear();
        _aiStepsThisTurn = 0;
        _aiOrdersThisTurn = 0;
        _aiCountersThisTurn = 0;
    }

    private async Task OpponentStepAsync()
    {
        if (_disposed || GameOver() || _targetPending) { return; }
        var active = (int)Num(Kernel.GetField(_matchEntity, "activeSeat"));
        if (active != AiSeat) { return; }

        _aiStepsThisTurn++;
        var seat = SeatEntity(AiSeat);
        var before = _view;

        if (_aiStepsThisTurn > 32)
        {
            await Runtime.InvokeAsync("std.advanceTurn", new OrcxCall(Kernel, new Dictionary<string, object?> { ["match"] = _matchEntity.Value })).ConfigureAwait(false);
            RefillActiveSeatKredits();
            PublishProjection(previous: before);
            return;
        }

        // 1) 有能攻击的单位就优先选一个收益最高的目标攻击
        var readyUnits = BoardUnitsOf(AiSeat).Where(CanUnitAttackNow).ToList();
        foreach (var unit in readyUnits)
        {
            var target = BestAttackTargetForAi(unit);
            if (target == default) { continue; }
            if (await AttackCoreAsync(seat, unit.Value, target.Value, null).ConfigureAwait(false))
            { PublishProjection(previous: before); return; }
        }

        // 2) 前线人手不足时把支援线的单位推进前线（前线已被移除时跳过）
        var myFront = Kernel.Members(LineContainer(seat, 1)).Count;
        if (!FrontlineRemoved && myFront < Math.Min(2, LineCapacity()) && !EnemyControlsFrontline(seat))
        {
            var mover = Kernel.Members(LineContainer(seat, 0)).FirstOrDefault(u => CanUnitMoveNow(u));
            if (mover != default)
            {
                if (await MoveUnitCoreAsync(seat,mover.Value,"frontline",null,null).ConfigureAwait(false))
                { PublishProjection(previous: before); return; }
            }
        }

        // 3) 部署支援线里费用可负担且最贵的单位
        if (Kernel.Members(LineContainer(seat, 0)).Count < SupportCapacity())
        {
            var affordableUnits = Kernel.Members(HandContainer(seat))
                .Where(c => IsUnitType(Text(Kernel.GetField(c, "type"))) && !_aiSkipCardIds.Contains(Text(Kernel.GetField(c, "cardId"))))
                .Select(c => (Card: c, Cost: EffectiveCostOf(c)))
                .Where(x => x.Cost <= Num(Kernel.GetField(seat, "resources")))
                .OrderByDescending(x => x.Cost)
                .ToList();

            foreach (var (card, _) in affordableUnits)
            {
                _denyReason = null;
                await Runtime.InvokeAsync("std.deploy", new OrcxCall(Kernel, new Dictionary<string, object?>
                {
                    ["seat"] = seat.Value, ["line"] = 0L, ["card"] = card.Value,
                })).ConfigureAwait(false);
                if (!Kernel.Exists(card)) { PublishProjection(previous:before); return; }
                if (Kernel.Members(LineContainer(seat, 0)).Contains(card))
                {
                    Kernel.SetField(card, "deployedTurn", Kernel.GetField(_matchEntity, "turn"));
                    InsertSupport(seat, card, null);
                    PublishProjection(previous: before);
                    return;
                }
                _aiSkipCardIds.Add(Text(Kernel.GetField(card, "cardId")));
            }
        }

        // 4a) 反制卡：每回合最多武装一张，丰富 DIY 反制在对手侧的真实出场
        if (_aiCountersThisTurn < 1)
        {
            var cm = Kernel.Members(HandContainer(seat))
                .FirstOrDefault(c => Text(Kernel.GetField(c, "type")) == "countermeasure"
                                     && EffectiveCostOf(c) <= Num(Kernel.GetField(seat, "resources")));
            if (cm != default)
            {
                _aiCountersThisTurn++;
                await Runtime.InvokeAsync("std.playOrder", new OrcxCall(Kernel, new Dictionary<string, object?>
                {
                    ["seat"] = seat.Value, ["card"] = cm.Value,
                })).ConfigureAwait(false);
                PublishProjection(previous: before);
                return;
            }
        }

        // 4b) 非反制指令：每回合最多试两张（避免 AI 空放指令）
        if (_aiOrdersThisTurn < 2)
        {
            var order = Kernel.Members(HandContainer(seat))
                .FirstOrDefault(c => Text(Kernel.GetField(c, "type")) == "order"
                                     && OrderPool(Text(Kernel.GetField(c,"cardId")),AiSeat) is not { Length:0 }
                                     && !_aiSkipCardIds.Contains(Text(Kernel.GetField(c, "cardId")))
                                     && EffectiveCostOf(c) <= Num(Kernel.GetField(seat, "resources")));
            if (order != default)
            {
                _aiOrdersThisTurn++;
                _aiSkipCardIds.Add(Text(Kernel.GetField(order, "cardId")));
                _denyReason = null;
                await Runtime.InvokeAsync("std.playOrder", new OrcxCall(Kernel, new Dictionary<string, object?>
                {
                    ["seat"] = seat.Value, ["card"] = order.Value,
                })).ConfigureAwait(false);
                PublishProjection(previous: before);
                return;
            }
        }

        // 5) 无事可做 → 回合交还给玩家
        await Runtime.InvokeAsync("std.advanceTurn", new OrcxCall(Kernel, new Dictionary<string, object?> { ["match"] = _matchEntity.Value })).ConfigureAwait(false);
        RefillActiveSeatKredits();
        PublishProjection(previous: before);
    }

    private EntityId BestAttackTargetForAi(EntityId attacker)
    {
        var candidates = new List<EntityId>();

        foreach (var u in BoardUnitsOf(ViewerSeat)) { candidates.Add(u); }
        candidates.Add(HqEntity(ViewerSeat));

        EntityId best = default;
        var bestScore = -1.0;
        foreach (var target in candidates)
        {
            if (!IsLegalAttackTarget(attacker, target, out _)) { continue; }
            var targetHp = (int)Num(Kernel.GetField(target, Kernel.HasTag(target, "hq") ? "health" : "defense"));
            var myAtk = EffectiveAttackOf(attacker, target);
            var score = targetHp <= myAtk ? targetHp + 10 : 2.0;
            if (Kernel.HasTag(target, "hq")) { score += 5; }
            score -= (targetHp - Math.Min(targetHp, myAtk)) * 0.3;
            if (score > bestScore)
            {
                bestScore = score;
                best = target;
            }
        }
        return best;
    }

    private void RefillActiveSeatKredits()
    {
        var active = (int)Num(Kernel.GetField(_matchEntity, "activeSeat"));
        var seat = SeatEntity(active);
        var slots = Math.Min(_options.MaxKreditSlots, (int)Num(Kernel.GetField(seat, "pointSlots")) + 1);
        Kernel.SetField(seat, "pointSlots", (long)slots);
        Kernel.SetField(seat, "resources", (long)slots);
    }

    private bool GameOver() => mutualSurrender || (int)Num(Kernel.GetField(_matchEntity, "winner")) >= 0;

    private EntityId SeatEntity(int seatIndex)
        => Kernel.Query(kind: "seat").First(s => (int)Num(Kernel.GetField(s, "seatIndex")) == seatIndex);

    private EntityId HqEntity(int seatIndex)
    {
        var raw = Kernel.GetField(SeatEntity(seatIndex), "hq") as string;
        return !string.IsNullOrEmpty(raw) ? new EntityId(raw) : default;
    }

    private ContainerId LineContainer(EntityId seat, int lineIndex)
        => new(Convert.ToString(Kernel.GetField(seat, "line." + lineIndex)) ?? "");

    private bool EnemyControlsFrontline(EntityId seat) =>
        Kernel.Query(kind: "seat").Any(other => other != seat &&
            Kernel.Members(LineContainer(other, 1)).Count > 0);

    // 前线阵线已被移除（std.removeFrontline）：不能再推进到前线，近战单位在支援阵线可直接攻击敌方任意目标
    private bool FrontlineRemoved =>
        _matchEntity != default && Kernel.Exists(_matchEntity) &&
        Num(Kernel.GetField(_matchEntity, "frontlineRemoved") ?? 0L) != 0L;

    private ContainerId HandContainer(EntityId seat)
        => new(Convert.ToString(Kernel.GetField(seat, "hand")) ?? "");

    private ContainerId DeckContainer(EntityId seat)
        => new(Convert.ToString(Kernel.GetField(seat, "deck")) ?? "");

    private int SupportCapacity() => Math.Max(0,LineCapacity()-1);

    // HQ is a gap in the unit container. Count surviving units on its left,
    // so removal never leaves a hole or requires mutating the kernel on read.
    private int HqPosition(EntityId seat, EntityId except = default) =>
        Kernel.Members(LineContainer(seat,0)).Count(m => m!=except && BoolField(m,"leftOfHq"));

    private void InsertSupport(EntityId seat, EntityId card, int? requested)
    {
        var container=LineContainer(seat,0);
        var members=Kernel.Members(container);
        if (!members.Contains(card)) return;
        int hq=HqPosition(seat,card);
        int gap=Math.Clamp(requested ?? (hq*2<members.Count-1 ? hq : members.Count),0,members.Count);
        bool left=gap<=hq;
        Kernel.SetField(card,"leftOfHq",left);
        ReorderInContainer(container,card,left ? gap : gap-1);
    }

    private int LineCapacity() => (int)Math.Clamp(GetWorldInt("lineCapacity", 5), 1, 20);

    private List<EntityId> BoardUnitsOf(int seatIndex)
    {
        var seat = SeatEntity(seatIndex);
        var result = new List<EntityId>();
        for (var i = 0; i < 3; i++)
        {
            foreach (var entity in Kernel.Members(LineContainer(seat, i)))
            {
                if (!Kernel.Exists(entity) || Kernel.HasTag(entity, "hq")) { continue; }
                if (Num(Kernel.GetField(entity, "lineIndex") ?? -1L) < 0) { continue; }
                if (!result.Contains(entity)) { result.Add(entity); }
            }
        }
        return result;
    }

    private EntityId EntityByUid(string uid)
    {
        if (string.IsNullOrWhiteSpace(uid)) { return default; }
        var id = new EntityId(uid);
        return Kernel.Exists(id) ? id : default;
    }

    private EntityId FindInHand(EntityId seat, string uid)
    {
        foreach (var c in Kernel.Members(HandContainer(seat)))
        {
            if (string.Equals(c.Value, uid, StringComparison.Ordinal)) { return c; }
        }
        return default;
    }

    private void ReorderInContainer(ContainerId container, EntityId entity, int desiredIndex)
    {
        var members = Kernel.Members(container);
        if (!members.Contains(entity)) { return; }
        var target = Math.Clamp(desiredIndex, 0, members.Count - 1);
        Kernel.RemoveFrom(container, entity);
        Kernel.Insert(container, entity, target);
    }

    private long OperationCost(EntityId unit) => Math.Max(0L, Num(Kernel.GetField(unit,"operationCost")));
    private bool CanPayOperation(EntityId unit) => OperationCost(unit) <=
        Num(Kernel.GetField(SeatEntity((int)Num(Kernel.GetField(unit,"ownerSeat"))),"resources"));

    private async Task<object?> OperateAsync(EntityId seat, EntityId unit, string action, Dictionary<string,object?> args)
    {
        var cost=OperationCost(unit);
        var available=Num(Kernel.GetField(seat,"resources"));
        if (cost>available) return 0L;
        Kernel.SetField(seat,"resources",available-cost);
        var result=await Runtime.InvokeAsync(action,new OrcxCall(Kernel,args)).ConfigureAwait(false);
        if (result is long value && value==0)
            Kernel.SetField(seat,"resources",Num(Kernel.GetField(seat,"resources"))+cost);
        return result;
    }

    private bool CanUnitAttackNow(EntityId unit)
    {
        if (unit == default || !Kernel.Exists(unit) || Kernel.HasTag(unit, "hq")) { return false; }
        if (Num(Kernel.GetField(unit, "lineIndex") ?? -1L) < 0) { return false; }
        if (EffectiveAttackOf(unit) <= 0 || !CanPayOperation(unit)) { return false; }
        var turn = Num(Kernel.GetField(_matchEntity, "turn"));
        if (Kernel.GetField(unit, "deployedTurn") is { } deployed && Num(deployed)==turn && !HasBlitz(unit)) return false;
        bool moved=Num(Kernel.GetField(unit,"lastMovedTurn") ?? -1L)==turn;
        bool attacked=Num(Kernel.GetField(unit,"lastAttackedTurn") ?? -1L)==turn;
        bool free=Text(Kernel.GetField(unit,"type"))=="tank" || BoolField(unit,"freeMoveAndAttack");
        bool fury=HasKeyword(unit,"fury");
        if (attacked && (!fury || (moved && !free) || Num(Kernel.GetField(unit,"secondAttackTurn") ?? -1L)==turn)) return false;
        if (moved && !free && !fury) return false;
        return true;
    }

    private bool CanUnitMoveNow(EntityId unit)
    {
        if (unit == default || !Kernel.Exists(unit) || Kernel.HasTag(unit, "hq")) { return false; }
        if (Num(Kernel.GetField(unit, "lineIndex") ?? -1L) < 0) { return false; }
        if (!CanPayOperation(unit)) return false;
        var turn = Num(Kernel.GetField(_matchEntity, "turn"));
        if (Kernel.GetField(unit, "deployedTurn") is { } deployed && Num(deployed)==turn && !HasBlitz(unit)) return false;
        if (Kernel.GetField(unit, "lastMovedTurn") is { } lm && Num(lm) == turn) { return false; }
        var free = Text(Kernel.GetField(unit,"type"))=="tank" || BoolField(unit, "freeMoveAndAttack");
        if (!free && Num(Kernel.GetField(unit,"lastAttackedTurn") ?? -1L)==turn &&
            (!HasKeyword(unit,"fury") || Num(Kernel.GetField(unit,"secondAttackTurn") ?? -1L)==turn)) return false;
        return true;
    }

    /// <summary>玩家、AI 与攻击预览共享的战场目标限制。</summary>
    private bool IsLegalAttackTarget(EntityId attacker, EntityId target, out string reason)
    {
        reason = "";
        if (attacker == default || target == default || !Kernel.Exists(attacker) || !Kernel.Exists(target))
        {
            reason = "目标已不存在。"; return false;
        }
        var attackerOwner = (int)Num(Kernel.GetField(attacker, "ownerSeat"));
        if (Num(Kernel.GetField(target, "ownerSeat") ?? attackerOwner) == attackerOwner)
        {
            reason = "不能攻击己方目标。"; return false;
        }

        var targetIsHq = Kernel.HasTag(target, "hq");
        var targetLine = targetIsHq ? -1 : (int)Num(Kernel.GetField(target, "lineIndex") ?? -1L);
        var attackerLine = (int)Num(Kernel.GetField(attacker, "lineIndex") ?? -1L);
        var attackerType = Text(Kernel.GetField(attacker, "type"));

        var enemyBoard = BoardUnitsOf(1 - attackerOwner);
        if (targetLine < 0 && !targetIsHq) { reason="目标不在战场。"; return false; }
        if (HasKeyword(target,"smokescreen"))
        { reason="目标处于烟幕中。"; return false; }
        var row=Kernel.Members(LineContainer(SeatEntity(1-attackerOwner),targetLine==1 ? 1 : 0)).ToList();
        if (targetLine!=1 && !row.Contains(HqEntity(1-attackerOwner))) row.Add(HqEntity(1-attackerOwner));
        if (attackerType=="bomber" && Text(Kernel.GetField(target,"type"))!="fighter" &&
            row.Any(u=>Text(Kernel.GetField(u,"type"))=="fighter"))
        { reason="该阵线受到战斗机保护。"; return false; }
        if (targetIsHq)
        {
            // 总部：己方支援阵线（line.0）上任意守护单位守护总部（与规则 CombatIsGuarded 一致）
            var supportRow = Kernel.Members(LineContainer(SeatEntity(1-attackerOwner), 0)).ToList();
            if (attackerType is not ("artillery" or "bomber") && supportRow.Any(u=>HasKeyword(u,"guard")))
            { reason="总部受到支援阵线守护单位保护。"; return false; }
        }
        else
        {
            int index=row.IndexOf(target);
            if (index>=0 && attackerType is not ("artillery" or "bomber") && !HasKeyword(target,"guard") &&
                ((index>0 && HasKeyword(row[index-1],"guard")) || (index+1<row.Count && HasKeyword(row[index+1],"guard"))))
            { reason="目标受到相邻守护单位保护。"; return false; }
        }

        // 陆军近战（步兵/坦克）：支援线只能打敌方前线；前线可打敌方前线，敌方前线清空后可打敌方支援线/总部
        // 前线阵线被移除后（FrontlineRemoved），所有单位都在支援阵线，近战可直接攻击敌方任意目标（含总部）
        if (attackerType is "infantry" or "tank" && !FrontlineRemoved)
        {
            if (attackerLine == 0 && targetLine != 1)
            {
                reason = "步兵/坦克在支援阵线只能攻击敌方前线目标（推进到前线或借助炮兵/空军才能打后方）。"; return false;
            }
            if (attackerLine == 1 && targetLine == 0 && enemyBoard.Any(u => (int)Num(Kernel.GetField(u, "lineIndex")) == 1))
            {
                reason = "敌方前线仍有单位驻守，暂时无法越过前线攻击后方。"; return false;
            }
            if (targetIsHq && attackerLine != 1)
            {
                reason = "近战单位需要在前线才能直接攻击总部（空军/炮兵不受此限）。"; return false;
            }
        }
        else if (attackerType is "artillery" or "fighter" or "bomber")
        {
            // 炮兵与空军可直接打击敌方任意排与总部（仍受 Guard 限制）
        }

        // 钳击目标税（tupolev_sb2 等）：攻击已配对且带 targetTax 静态的目标需额外支付指挥点（与规则 AttackAsync 一致）
        var tax = TargetTaxOf(target);
        if (tax > 0)
        {
            var resources = Num(Kernel.GetField(SeatEntity(attackerOwner), "resources"));
            if (resources < OperationCost(attacker) + tax)
            {
                reason = $"攻击该目标需要额外支付 {tax} 点指挥点（钳击）。"; return false;
            }
        }

        return true;
    }

    /// <summary>钳击目标税：目标为在场、已配对钳击（pincerActive）且带 targetTax 静态时返回税额（与规则 AttackTargetTax/FxTargetTaxFor 一致）。</summary>
    private int TargetTaxOf(EntityId target)
    {
        if (target == default || !Kernel.Exists(target) || Kernel.HasTag(target, "hq")) { return 0; }
        if (!(Kernel.GetField(target, "pincerActive") is true)) { return 0; }
        var cardId = Text(Kernel.GetField(target, "cardId"));
        if (string.IsNullOrEmpty(cardId)) { return 0; }
        var tax = 0;
        foreach (var mod in Kernel.Query(kind: "modifier"))
        {
            if (Text(Kernel.GetField(mod, "op")) != "targetTax") { continue; }
            if (Text(Kernel.GetField(mod, "cardId")) != cardId) { continue; }
            var value = (int)Num(Kernel.GetField(mod, "value") ?? 0L);
            if (value > tax) { tax = value; }
        }
        return tax;
    }

    private int HeavyArmor(EntityId unit)
    {
        for (int i=3;i>0;i--)
            if (HasKeyword(unit,"heavyArmor"+i)) return i;
        return 0;
    }

    private bool CanRetaliate(EntityId attacker,EntityId target)
    {
        var attackerType=Text(Kernel.GetField(attacker,"type"));
        var targetType=Text(Kernel.GetField(target,"type"));
        return !Kernel.HasTag(target,"hq") && !BoolField(attacker,"noCounter") &&
            !(HasKeyword(attacker,"shock") && !BoolField(attacker,"shockUsed")) &&
            targetType!="bomber" && attackerType!="artillery" && (attackerType!="bomber" || targetType=="fighter");
    }

    private bool HasBlitz(EntityId unit) => HasKeyword(unit, "blitz");

    private bool IsGuarded(EntityId target)
    {
        if (target == default || !Kernel.Exists(target)) { return false; }
        if (Kernel.HasTag(target, "hq"))
        {
            var hqOwner = (int)Num(Kernel.GetField(target, "ownerSeat") ?? -1L);
            if (hqOwner < 0) { return false; }
            return Kernel.Members(LineContainer(SeatEntity(hqOwner), 0)).Any(u => HasKeyword(u, "guard"));
        }
        var lineRaw = Kernel.GetField(target, "lineIndex");
        if (lineRaw is null || Num(lineRaw) < 0) { return false; }
        if (HasKeyword(target, "guard")) { return false; }
        var owner = (int)Num(Kernel.GetField(target, "ownerSeat") ?? -1L);
        if (owner < 0) { return false; }
        var members = Kernel.Members(LineContainer(SeatEntity(owner), (int)Num(lineRaw))).ToList();
        var index = members.IndexOf(target);
        if (index < 0) { return false; }
        if (index > 0 && HasKeyword(members[index - 1], "guard")) { return true; }
        if (index + 1 < members.Count && HasKeyword(members[index + 1], "guard")) { return true; }
        return false;
    }

    private bool HasKeyword(EntityId entity, string keyword)
    {
        if (keyword.Equals("guarded", StringComparison.OrdinalIgnoreCase)) { return IsGuarded(entity); }
        if (BoolField(entity, "keyword." + keyword)) { return true; }
        if (Kernel.HasTag(entity, keyword)) { return true; }
        var tags = Kernel.GetTags(entity);
        foreach (var t in tags) { if (t.Equals(keyword, StringComparison.OrdinalIgnoreCase)) { return true; } }
        return false;
    }

    private long EffectiveAttackOf(EntityId attacker, EntityId? target = null)
    {
        var args = new Dictionary<string, object?> { ["attacker"] = attacker.Value, ["target"] = target?.Value ?? "none" };
        var result = Runtime.InvokeAsync("std.effectiveAttack", new OrcxCall(Kernel, args)).GetAwaiter().GetResult();
        return Num(result);
    }

    private long EffectiveCostOf(EntityId card)
    {
        var baseCost = Num(Kernel.GetField(card, "cost"));
        var total = baseCost + (Kernel.GetField(card, "deployCostMod") is { } m ? Num(m) : 0L);
        var cardType = Text(Kernel.GetField(card, "type"));
        var ownerSeat = (int)Num(Kernel.GetField(card, "ownerSeat") ?? 0L);

        foreach (var mod in Kernel.Query(kind: "modifier"))
        {
            if (Text(Kernel.GetField(mod, "op")) != "costMod") { continue; }
            var targetType = Text(Kernel.GetField(mod, "targetType"), "any");
            if (!PlacementTypeMatches(cardType, targetType)) { continue; }
            // 简单归属判定（与 placement.orcx 对齐：在场来源的 ownerSeat 为该卡所属方）
            var sourceCardId = Text(Kernel.GetField(mod, "cardId"));
            var modOwner = -1;
            if (Text(Kernel.GetField(mod, "scope"), "board") != "cm" && !string.IsNullOrEmpty(sourceCardId))
            {
                foreach (var unit in BoardUnitsOf(ownerSeat))
                {
                    if (Text(Kernel.GetField(unit, "cardId")) == sourceCardId) { modOwner = (int)Num(Kernel.GetField(unit, "ownerSeat")); break; }
                }
            }
            else if (!string.IsNullOrEmpty(sourceCardId))
            {
                modOwner = ownerSeat;
            }
            if (modOwner < 0) { continue; }

            var side = Text(Kernel.GetField(mod, "side"), "enemy").ToLowerInvariant();
            if (side == "enemy" && ownerSeat == modOwner) { continue; }
            if (side == "friendly" && ownerSeat != modOwner) { continue; }

            if (Kernel.GetField(mod, "setCost") is { } setCostRaw) { total = Num(setCostRaw); continue; }
            total += Num(Kernel.GetField(mod, "value"));
        }
        return Math.Max(0, total);
    }

    private static bool PlacementTypeMatches(string cardType, string filter)
    {
        var f = (filter ?? "").Trim().ToLowerInvariant();
        if (f is "" or "any" or "all") { return true; }
        if (f == "unit") { return IsUnitType(cardType); }
        if (f == "order") { return cardType is "order" or "countermeasure"; }
        if (f == "ground") { return cardType is "infantry" or "tank" or "artillery"; }
        if (f == "air") { return cardType is "fighter" or "bomber"; }
        foreach (var part in f.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part == cardType) { return true; }
        }
        return false;
    }

    private static bool IsUnitType(string type) => type is not ("order" or "countermeasure" or "counter" or "");

    private UiCardDefinition DefinitionFor(string cardId)
    {
        if (_definitions.TryGetValue(cardId, out var cached)) { return cached; }
        var template = _world.Find("cards", "id", cardId);
        UiCardDefinition def;
        if (template is { } t)
        {
            var type = Str(t, "type");
            var isUnit = IsUnitType(type);
            var kws = new List<string>();
            if (t.TryGetProperty("keywords", out var kwEl) && kwEl.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var k in kwEl.EnumerateArray()) { if (k.GetString() is { Length: > 0 } s) { kws.Add(s); } }
            }
            def = new UiCardDefinition
            {
                CardId = cardId,
                Name = Fallback(Str(t, "name_zh"), cardId),
                NameEn = Str(t, "name_en"),
                CardType = isUnit ? "unit" : type == "countermeasure" ? "counter" : type,
                UnitType = isUnit ? type : "",
                Set = Str(t, "set"),
                Rarity = Str(t, "rarity", "Standard"),
                ArtPath = _options.ArtLookup?.Invoke(cardId) ?? "",
                Text = Str(t, "text_zh"),
                Cost = (int)NumField(t, "cost", 0),
                BaseAttack = isUnit ? (int)NumField(t, "attack", 0) : null,
                BaseDefense = isUnit ? (int)NumField(t, "defense", 0) : null,
                BaseOpCost = isUnit ? (int)NumField(t, "operationCost", 0) : null,
                Keywords = kws,
            };
        }
        else
        {
            def = new UiCardDefinition { CardId = cardId, Name = cardId, CardType = "unit", UnitType = "infantry", Cost = 1, BaseAttack = 1, BaseDefense = 1, ArtPath = _options.ArtLookup?.Invoke(cardId) ?? "" };
        }
        _definitions[cardId] = def;
        return def;
    }

    private UiCardView CardView(EntityId entity, string zone, int slotIndex, bool isSelf, int activeSeat, long turn, int viewerSeat = -1)
    {
        if (viewerSeat < 0) { viewerSeat = ViewerSeat; }
        var cardId = Text(Kernel.GetField(entity, "cardId"));
        var def = DefinitionFor(cardId);
        var isHq = Kernel.HasTag(entity, "hq");
        var isOrder = !isHq && !IsUnitType(Text(Kernel.GetField(entity, "type")));
        var isUnit = !isHq && !isOrder;

        var cost = isHq ? (int?)null : (int)EffectiveCostOf(entity);
        int? atk = isUnit ? (int)EffectiveAttackOf(entity) : null;
        int? defVal = isHq || isUnit ? (int)Num(Kernel.GetField(entity, isHq ? "health" : "defense")) : null;
        int? health = defVal;

        var canPlay = false;
        var canAttack = false;
        var isMyTurn = activeSeat == viewerSeat && !GameOver() && turn >= 0;
        if (isMyTurn && isSelf && zone == "hand")
        {
            canPlay = Num(Kernel.GetField(SeatEntity(viewerSeat), "resources")) >= (cost ?? 0)
                      && (isOrder || Kernel.Members(LineContainer(SeatEntity(viewerSeat), 0)).Count < SupportCapacity());
        }
        if (isMyTurn && isSelf && isUnit && CanUnitAttackNow(entity)) { canAttack = true; }

        var kws = new List<string>(def.Keywords);
        if (isUnit && zone!="hand")
        {
            foreach(var key in new[]{"ambush","fury","blitz","smokescreen","guard","guarded","heavyArmor1","heavyArmor2","heavyArmor3",
                "covert","mobilize","pincer","salvage","bond","alpine","noSuppress","intel","intel1","intel2","intel3"})
            {
                kws.RemoveAll(x=>x.Equals(key,StringComparison.OrdinalIgnoreCase));
                if(HasKeyword(entity,key)) kws.Add(key);
            }
            if(Num(Kernel.GetField(entity,"deployedTurn") ?? -1L)!=turn) kws.Add("blitzSpent");
            if(Num(Kernel.GetField(entity,"ambushTurn") ?? -1L)==turn) kws.Add("ambushSpent");
            if(Num(Kernel.GetField(entity,"secondAttackTurn") ?? -1L)==turn) kws.Add("furySpent");
        }
        foreach (var tag in Kernel.GetTags(entity))
        {
            if (tag.Length > 0 && tag.All(c => char.IsLetterOrDigit(c)) && !kws.Contains(tag)) { kws.Add(tag); }
        }

        return new UiCardView
        {
            Uid = entity.Value,
            Definition = def,
            EffectiveCost = cost,
            EffectiveAttack = atk,
            EffectiveDefense = defVal,
            EffectiveOpCost = isUnit ? (int)OperationCost(entity) : null,
            Health = health,
            Zone = zone,
            SlotIndex = slotIndex,
            OwnerSide = isSelf ? "self" : "enemy",
            IsHq = isHq,
            CanPlayCard = canPlay,
            CanAttack = canAttack,
            Keywords = kws,
            IsSuppressed = BoolField(entity, "suppressed") || BoolField(entity, "keyword.suppressed"),
        };
    }

    private void PublishProjection(bool fromInit = false, UiMatchView? previous = null, bool forceActionsOnly = false)
    {
        if (_disposed || !Kernel.Exists(_matchEntity)) { return; }

        var history = Kernel.History();
        var host = BuildSeatProjection(ViewerSeat);
        var view = host.View;
        var actions = host.Actions;
        var hostCues = BuildCues(ViewerSeat, fromInit, history);

        lock (_stateGate)
        {
            _view = view;
            _actions = actions;
        }

        if (SequenceReady is { } sequence)
        {
            sequence(new OrcxSequence(hostCues, view));
        }
        ProjectionReady?.Invoke(view, actions);

        if (previous is not null && previous.Turn != view.Turn && view.Phase != "over")
        {
            var side = view.ActivePlayerSide;
            PresentationReady?.Invoke(
                new UiPresentationResolution(MatchId, new UiPresentationStep[] { new UiTurnPresentation(side, view.Turn) }, view)
                {
                    Before = previous,
                    Priority = UiPresentationPriority.Indirect,
                }, actions);
        }

        if (SeatPublished is { } published && _options.RemoteHumanSeats is { Count: > 0 } remoteSeats)
        {
            foreach (var seat in remoteSeats)
            {
                if (seat == ViewerSeat) { continue; }
                var projection = BuildSeatProjection(seat);
                var cues = BuildCues(seat, fromInit, history);
                published(seat, projection.View, projection.Actions, new OrcxSequence(cues, projection.View));
            }
        }

        presentationCursor = history.Count;
        presentationCards.Clear();
    }

    private (UiMatchView View, UiBattleActions Actions) BuildSeatProjection(int viewerSeat)
    {
        var activeSeat = (int)Num(Kernel.GetField(_matchEntity, "activeSeat"));
        var turn = (int)Num(Kernel.GetField(_matchEntity, "turn"));
        var winner = (int)Num(Kernel.GetField(_matchEntity, "winner"));
        var over = mutualSurrender || winner >= 0;
        var selfSeat = SeatEntity(viewerSeat);
        var enemySeat = SeatEntity(1 - viewerSeat);

        UiCardView? HqView(int s)
        {
            var hq = HqEntity(s);
            return hq == default || !Kernel.Exists(hq) ? null : CardView(hq, "hq", HqPosition(SeatEntity(s)), s == viewerSeat, activeSeat, turn, viewerSeat);
        }

        List<UiCardView> LineUnits(int s)
        {
            var list = new List<(int Order, UiCardView View)>();
            var seat = SeatEntity(s);
            for (var line = 0; line < 3; line++)
            {
                var hqIndex = line == 0 ? HqPosition(seat) : 0;
                var members = Kernel.Members(LineContainer(seat, line));
                for (var idx = 0; idx < members.Count; idx++)
                {
                    var entity = members[idx];
                    if (!Kernel.Exists(entity) || Kernel.HasTag(entity, "hq")) { continue; }
                    var lineIndex = (int)Num(Kernel.GetField(entity, "lineIndex") ?? -1L);
                    if (lineIndex < 0) { continue; }
                    var zone = lineIndex == 1 ? "frontline" : "support";
                    int slotIndex;
                    int order;
                    if (lineIndex == 0)
                    {
                        slotIndex = idx < hqIndex ? idx : idx + 1;
                        order = slotIndex;
                    }
                    else
                    {
                        slotIndex = line;
                        order = line * 100 + idx;
                    }
                    list.Add((order, CardView(entity, zone, slotIndex, s == viewerSeat, activeSeat, turn, viewerSeat)));
                }
            }
            return list.OrderBy(x => x.Order).Select(x => x.View).ToList();
        }

        var selfHand = Kernel.Members(HandContainer(selfSeat)).Select((c, i) => CardView(c, "hand", i, true, activeSeat, turn, viewerSeat)).ToList();
        var armedCounters = new List<UiCardView>();
        if (CountermeasuresContainer(selfSeat) is { } cmContainer)
        {
            foreach (var cmCard in Kernel.Members(cmContainer))
            {
                if (!Kernel.Exists(cmCard)) { continue; }
                var cmView = CardView(cmCard, "hand", selfHand.Count + armedCounters.Count, true, activeSeat, turn, viewerSeat) with
                {
                    IsCounterArmed = true,
                    // 取消反制退还预留费用，不额外要求当前指挥点足够
                    CanPlayCard = activeSeat == viewerSeat && !over && _concededSeat < 0,
                };
                armedCounters.Add(cmView);
            }
            selfHand.AddRange(armedCounters);
        }
        var selfLine = LineUnits(viewerSeat);
        var enemyLine = LineUnits(1 - viewerSeat);
        selfHand = selfHand.Select(c => OrderPool(c.CardId, viewerSeat) is { Length: 0 } ? c with { CanPlayCard = false } : c).ToList();
        var playable = selfHand.Where(c => c.CanPlayCard).Select(c => c.Uid).ToList();
        var playableSet = playable.ToHashSet(StringComparer.Ordinal);
        selfHand = selfHand.Select(c => c with { CanPlayCard = playableSet.Contains(c.Uid) }).ToList();

        var myTurn = !over && activeSeat == viewerSeat;
        var moves = new List<UiMoveOption>();
        var attackPreviews = new List<UiAttackPreview>();
        var blocks = new Dictionary<string, IReadOnlyDictionary<string, string>>();
        var orderTargets = new List<UiOrderTargeting>();

        if (myTurn)
        {
            foreach (var unit in BoardUnitsOf(viewerSeat))
            {
                var lineIndex = (int)Num(Kernel.GetField(unit, "lineIndex"));
                if (lineIndex == 0 && CanUnitMoveNow(unit) && !FrontlineRemoved && !EnemyControlsFrontline(selfSeat)
                    && Kernel.Members(LineContainer(selfSeat, 1)).Count < LineCapacity())
                {
                    moves.Add(new UiMoveOption(unit.Value, "frontline", 0));
                }
                var reasons = new Dictionary<string, string>();
                blocks[unit.Value] = reasons;
                var ready = CanUnitAttackNow(unit);
                foreach (var target in BoardUnitsOf(1 - viewerSeat).Append(HqEntity(1 - viewerSeat)).Distinct())
                {
                    if (target == default) continue;
                    if (!ready) { reasons[target.Value] = CanPayOperation(unit) ? "本回合无法攻击" : "指挥点不足"; continue; }
                    if (!IsLegalAttackTarget(unit, target, out var why)) { reasons[target.Value] = why; continue; }
                    var totalOpCost = (int)(OperationCost(unit) + TargetTaxOf(target));
                    if (Kernel.HasTag(target, "hq"))
                    {
                        int damage = (int)EffectiveAttackOf(unit, target);
                        attackPreviews.Add(new UiAttackPreview(unit.Value, target.Value, damage, 0,
                            Num(Kernel.GetField(target, "health")) <= damage, false)
                        { DefenderRemaining = Math.Max(0, (int)Num(Kernel.GetField(target, "health")) - damage), TotalOpCost = totalOpCost });
                        continue;
                    }
                    var atk = Math.Max(0, (int)EffectiveAttackOf(unit, target) - HeavyArmor(target));
                    var hp = (int)Num(Kernel.GetField(target, "defense"));
                    var counterDealt = CanRetaliate(unit, target)
                        ? Math.Max(0, (int)EffectiveAttackOf(target, unit) - HeavyArmor(unit)) : 0;
                    var myHp = (int)Num(Kernel.GetField(unit, "defense"));
                    var turnNow = Num(Kernel.GetField(_matchEntity, "turn"));
                    if (HasKeyword(target, "ambush") && Num(Kernel.GetField(target, "ambushTurn") ?? -1L) != turnNow &&
                        counterDealt >= myHp) atk = 0;
                    attackPreviews.Add(new UiAttackPreview(unit.Value, target.Value, atk, counterDealt, hp <= atk, myHp <= counterDealt)
                    { DefenderRemaining = Math.Max(0, hp - atk), AttackerRemaining = Math.Max(0, myHp - counterDealt), TotalOpCost = totalOpCost });
                }
            }

            foreach (var card in selfHand)
            {
                if (playableSet.Contains(card.Uid) && OrderPool(card.CardId, viewerSeat) is { } candidates)
                {
                    orderTargets.Add(new UiOrderTargeting(card.Uid, candidates));
                }
            }
        }

        var selfKredits = (int)Num(Kernel.GetField(selfSeat, "resources"));
        var selfMax = (int)(Kernel.GetField(selfSeat, "pointSlots") is { } ps0 ? Num(ps0) : selfKredits);
        var enemyKredits = (int)Num(Kernel.GetField(enemySeat, "resources"));
        var enemyMax = (int)(Kernel.GetField(enemySeat, "pointSlots") is { } ps1 ? Num(ps1) : enemyKredits);

        var view = new UiMatchView
        {
            MatchId = MatchId,
            Turn = turn,
            SelfPlayerName = viewerSeat == ViewerSeat ? _options.PlayerName : _options.OpponentName,
            EnemyPlayerName = viewerSeat == ViewerSeat ? _options.OpponentName : _options.PlayerName,
            Phase = over ? "over" : "play",
            ActivePlayerSide = activeSeat == viewerSeat ? "self" : "enemy",
            SelfKredits = selfKredits,
            SelfMaxKredits = Math.Max(selfMax, selfKredits),
            EnemyKredits = enemyKredits,
            EnemyMaxKredits = Math.Max(enemyMax, enemyKredits),
            SelfHandCount = selfHand.Count,
            SelfCounterCount = armedCounters.Count,
            SelfDeckCount = Kernel.Members(DeckContainer(selfSeat)).Count,
            EnemyHandCount = Kernel.Members(HandContainer(enemySeat)).Count,
            EnemyDeckCount = Kernel.Members(DeckContainer(enemySeat)).Count,
            SelfHand = selfHand,
            SelfLine = selfLine,
            EnemyLine = enemyLine,
            SelfHq = HqView(viewerSeat),
            EnemyHq = HqView(1 - viewerSeat),
            FrontLineSlotCount = LineCapacity(),
            SupportLineSlotCount = LineCapacity(),
            ResultTitle = mutualSurrender ? "平局 · 双方投降" : over ? (winner == viewerSeat ? "胜利" : "失败") : null,
            ResultReason = mutualSurrender ? "mutual-surrender" : over ? (_concededSeat >= 0 ? "concede" : "hq-zero") : null,
            Outcome = over && !mutualSurrender ? (winner == viewerSeat ? UiMatchOutcome.Win : UiMatchOutcome.Lose) : UiMatchOutcome.None,
            ConcedingSide = over && _concededSeat >= 0 ? (winner == viewerSeat ? UiConcedingSide.Enemy : UiConcedingSide.Self) : UiConcedingSide.None,
            FinalTurn = over ? turn : null,
        };

        var actions = new UiBattleActions
        {
            Fogged = !over && Num(Kernel.GetField(_matchEntity,"fogSeat") ?? -1L)==viewerSeat
                && Kernel.GetField(_matchEntity,"fogTurn") is {} fogTurn && Num(fogTurn)<=turn,
            PlayableUids = playable,
            HandPlayabilityKnown = true,
            Moves = moves,
            AttackPreviews = attackPreviews,
            AttackBlocks = blocks,
            OrderTargets = orderTargets,
            CanEndTurn = myTurn && !_targetPending,
            AttacksEnabled = myTurn,
            MulliganOpen = false,
        };

        return (view, actions);
    }

    private OrcxCue[] BuildCues(int viewerSeat, bool fromInit, IReadOnlyList<KernelSignal> history)
    {
        if (fromInit) { return Array.Empty<OrcxCue>(); }
        var signals = history.Skip(Math.Min(history.Count, presentationCursor)).ToArray();
        var completedOrders = signals.Where(s => s.Name is "order.played" or "order.countered")
            .Select(s => s.Payload?.GetValueOrDefault("card")).ToHashSet();
        var cues = signals
            .Where(s => s.Name != "order.requested" || completedOrders.Contains(s.Payload?.GetValueOrDefault("card")))
            .SelectMany(s => PresentationSteps(s, viewerSeat)).ToArray();
        var started = cues.Where(c => c.Kind == "counter.start").Select(c => c.Source).ToHashSet();
        cues = cues.Where(c => c.Kind != "countermeasure.triggered" || !started.Contains(c.Target))
            .SelectMany(c => c.Kind switch
            {
                "counter.start" => new[] { c with { Kind = "countermeasure.triggered" } },
                "attack" or "ambush" or "retaliation" when c.Amount > 0 => new[] { c, c with { Kind = "armor" } },
                _ => new[] { c }
            }).ToArray();
        return cues;
    }

    private UiCardView? SnapshotPresentationCard(string id, int viewerSeat = -1)
    {
        if (viewerSeat < 0) { viewerSeat = ViewerSeat; }
        var entity=new EntityId(id);
        if (!Kernel.Exists(entity)) return null;
        bool own=Num(Kernel.GetField(entity,"ownerSeat"))==viewerSeat;
        return CardView(entity,"hand",0,own,viewerSeat,-1,viewerSeat);
    }

    private IEnumerable<OrcxCue> PresentationSteps(KernelSignal signal, int viewerSeat = -1)
    {
        if(ToCue(signal, viewerSeat) is not {} step) yield break;
        if(step.Kind=="move")
        {
            if(signal.Payload?.GetValueOrDefault("blitz") is true) yield return new("blitz.action",null,step.Target,0,null);
            if(signal.Payload?.GetValueOrDefault("cleared") is true) yield return new("clear",null,step.Target,0,null);
        }
        if(step.Kind=="declare" && signal.Payload?.GetValueOrDefault("ability") is string ability &&
            ability is "blitz.action" or "fury.action") yield return new(ability,null,step.Source,0,null);
        yield return step;
    }

    private OrcxCue? ToCue(KernelSignal signal, int viewerSeat = -1)
    {
        if (viewerSeat < 0) { viewerSeat = ViewerSeat; }
        string? Read(string key) => signal.Payload != null && signal.Payload.TryGetValue(key,out var value)
            ? Convert.ToString(value) : null;
        var cardId = Read("card") ?? Read("unit");
        var target = Read("target") ?? Read("second");
        var source = Read("attacker") ?? Read("first") ?? Read("source");
        UiCardView? RevealCard(string? id) => string.IsNullOrEmpty(id) ? null :
            presentationCards.TryGetValue((viewerSeat, id), out var cached) ? cached : SnapshotPresentationCard(id, viewerSeat);
        UiCardView? Reveal() => RevealCard(cardId);
        return signal.Name switch
        {
            "smoke.cleared"=>new("clear",null,target,0,null),
            "attack.declared" => new("declare",source,target,0,null),
            "battle.declared" => new("attack",source,target,0,null),
            "combat.strike" => new(Read("kind")!,source,target,int.TryParse(Read("absorbed"),out var armor)?armor:0,null),
            "countermeasure.disarmed" => new("disarmed",null,cardId,0,Reveal()),
            "effect.started" => new(Read("trigger") switch {
                "destruction"=>"destruction", var t when t?.StartsWith("cm_")==true=>"counter.start", _=>"chain"
            },source,source,0,source==null ? null : RevealCard(source)) ,
            "damaged" => new("damage",source,target,int.TryParse(Read("amount"),out int amount) ? amount : 0,null,
                int.TryParse(Read("remaining"),out int remaining) ? remaining : null),
            "unit.destroyed" or "hq.destroyed" => new("death",null,cardId ?? target ?? Read("hq"),0,null),
            "card.removed" => new("removed",null,cardId ?? target,0,null),
            "healed" or "attribute.changed" or "keyword.granted" => new("effect",null,target ?? Read("entity"),0,null),
            "unit.deployed" => new("deploy",null,cardId,0,Reveal()),
            "unit.summoned" or "unit.mustered"=>new("summon",null,cardId,0,Reveal()),
            "entity.moved" when IsPresentationLine(Read("from")) && IsPresentationLine(Read("to"))
                => new("move",null,Read("entity"),0,null),
            "drawn" when Read("seat")==SeatEntity(viewerSeat).Value && Read("cards") is { Length: >0 } cards
                => new("draw",null,cards,0,null),
            "order.requested" => new("order.played",null,cardId,0,Reveal()),
            "countermeasure.armed" when Read("seat")==SeatEntity(viewerSeat).Value
                => new("armed",null,cardId,0,Reveal()),
            "order.countered" or "countermeasure.triggered"
                => new(signal.Name,null,cardId,0,Reveal()),
            _ => null
        };
    }

    private bool IsPresentationLine(string? id) => !string.IsNullOrEmpty(id) &&
        Enumerable.Range(0,2).Any(i=>Enumerable.Range(0,2)
            .Any(line=>LineContainer(SeatEntity(i),line).Value==id));

    private sealed class TargetResponder(OrcxMatchFeed owner, ActiveChoice choice) : IUiTargetResponder
    {
        public bool Complete(string requestId, IReadOnlyDictionary<string, IReadOnlyList<string>> selectionsBySlot)
        {
            if (!string.Equals(requestId, choice.RequestId, StringComparison.Ordinal) || !owner._targetPending) { return false; }
            var ids = selectionsBySlot.TryGetValue(choice.SlotName, out var exact) ? exact : selectionsBySlot.Values.FirstOrDefault();
            if (ids is null || ids.Count != choice.Count) { return false; }

            if (choice.IsOption)
            {
                if (!int.TryParse(ids[0], out var optionIndex) || optionIndex < 0) { return false; }
                owner._targetPending = false;
                owner._activeChoice = null;
                owner._pendingTargetSeat = -1;
                var ok = owner.Runtime.TryAnswerOption(choice.RequestId, optionIndex);
                if (ok) { owner.TargetClosed?.Invoke(); }
                return ok;
            }

            if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Count) { return false; }
            if (ids.Any(id => !choice.Candidates.Contains(id))) { return false; }

            owner._targetPending = false;
            owner._activeChoice = null;
            owner._pendingTargetSeat = -1;
            var answered = owner.Runtime.TryAnswerChoice(choice.RequestId, ids.ToArray());
            if (answered) { owner.TargetClosed?.Invoke(); }
            return answered;
        }

        public bool Cancel(string requestId)
        {
            if (!string.Equals(requestId, choice.RequestId, StringComparison.Ordinal) || !owner._targetPending) { return false; }
            owner._targetPending = false;
            owner._activeChoice = null;
            owner._pendingTargetSeat = -1;
            var cancelled = owner.Runtime.Choices?.Cancel(choice.RequestId, "player-cancelled") ?? false;
            owner.TargetClosed?.Invoke();
            return cancelled;
        }
    }

    private void SubscribeChoiceHandlers(GameKernel kernel)
    {
        kernel.Subscribe("deploy.denied", signal =>
        {
            if (signal.Payload is { } p && p.TryGetValue("reason", out var r)) { _denyReason = Convert.ToString(r); }
            return Task.CompletedTask;
        });
        kernel.Subscribe("order.denied", signal =>
        {
            if (signal.Payload is { } p && p.TryGetValue("reason", out var r)) { _denyReason = Convert.ToString(r); }
            return Task.CompletedTask;
        });

        kernel.Subscribe("choice.requested", signal =>
        {
            if (_disposed || signal.Payload is null) { return Task.CompletedTask; }
            var p = signal.Payload;
            var requestId = Convert.ToString(p.TryGetValue("request", out var reqRaw) ? reqRaw : "") ?? "";
            if (requestId.Length == 0) { return Task.CompletedTask; }

            var seat = (int)Num(p.TryGetValue("seat", out var seatRaw) ? seatRaw : 0L);
            var mode = Convert.ToString(p.TryGetValue("mode", out var modeRaw) ? modeRaw : "pool") ?? "pool";
            var count = (int)Num(p.TryGetValue("count", out var countRaw) ? countRaw : 1L);
            var prompt = Convert.ToString(p.TryGetValue("prompt", out var promptRaw) ? promptRaw : "") ?? "";
            var candidatesRaw = Convert.ToString(p.TryGetValue("candidates", out var candRaw) ? candRaw : "") ?? "";
            var candidates = candidatesRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            // 指令指向性目标（PlayCard.TargetUid）：无论该座位是本地玩家还是被脚本/远端代操作的座位，都优先采用
            if (mode == "pool" && count == 1 && !string.IsNullOrEmpty(_preselectedTargetUid)
                && candidates.Contains(_preselectedTargetUid, StringComparer.Ordinal))
            {
                Runtime.TryAnswerChoice(requestId, new[] { _preselectedTargetUid });
                return Task.CompletedTask;
            }

            // 对手（AI）或世界初始化的选择：立即自动应答，绝不挂起工作线程；远端真人座位改为挂起并转发。
            if (GameOver() || (seat != ViewerSeat && !IsRemoteHumanSeat(seat)))
            {
                if (mode == "option") { Runtime.TryAnswerOption(requestId, 0); }
                else if (candidates.Length > 0) { Runtime.TryAnswerChoice(requestId, candidates.Take(Math.Max(1, count)).ToArray()); }
                return Task.CompletedTask;
            }

            UiTargetRequest request;
            ActiveChoice choice;
            var sourceId = Convert.ToString(p.TryGetValue("source", out var srcRaw) ? srcRaw : "") ?? "";
            UiCardView? sourceView = null;
            if (sourceId.Length > 0)
            {
                var sourceEntity = EntityByUid(sourceId);
                if (sourceEntity != default) { sourceView = CardView(sourceEntity, "hand", 0, Num(Kernel.GetField(sourceEntity, "ownerSeat")) == seat, (int)Num(Kernel.GetField(_matchEntity, "activeSeat")), (int)Num(Kernel.GetField(_matchEntity, "turn")), seat); }
            }

            if (mode == "option")
            {
                var options = ExtractOptions(p.TryGetValue("options", out var optRaw) ? optRaw : null);
                var slotName = "choice";
                var allowed = options.Select((text, i) => new UiChoice(i.ToString(), text, ChoiceKind.Option)).ToArray();
                request = new UiTargetRequest(requestId, new[]
                {
                    new UiChoiceSlot(slotName, ChoiceKind.Option, 1, 1, allowed)
                }) { SourceCard = sourceView, SelectorName = "option", Prompt = prompt };
                choice = new ActiveChoice(requestId, slotName, true, 1, options.Select((_, i) => i.ToString()).ToHashSet(StringComparer.Ordinal));
            }
            else
            {
                var slotName = "choice";
                var choiceCards = new List<UiChoice>();
                var allOnBoard = candidates.Length > 0;
                foreach (var idStr in candidates)
                {
                    var entity = EntityByUid(idStr);
                    UiCardView? cv = null;
                    var onBoard = false;
                    if (entity != default && Kernel.Exists(entity))
                    {
                        var owner = (int)Num(Kernel.GetField(entity, "ownerSeat") ?? 0L);
                        onBoard = Kernel.HasTag(entity, "hq") || Num(Kernel.GetField(entity, "lineIndex") ?? -1L) >= 0;
                        var zone = Kernel.HasTag(entity, "hq") ? "hq" : onBoard ? ((int)Num(Kernel.GetField(entity, "lineIndex")) == 1 ? "frontline" : "support") : "hand";
                        cv = CardView(entity, zone, 0, owner == seat, (int)Num(Kernel.GetField(_matchEntity, "activeSeat")), (int)Num(Kernel.GetField(_matchEntity, "turn")), seat);
                    }
                    if (!onBoard) { allOnBoard = false; }
                    var label = cv?.Definition.Name ?? idStr;
                    choiceCards.Add(new UiChoice(idStr, label, ChoiceKind.Reference, cv) );
                }

                var countClamped = Math.Clamp(count, 1, Math.Max(1, choiceCards.Count));
                request = new UiTargetRequest(requestId, new[]
                {
                    new UiChoiceSlot(slotName, ChoiceKind.Reference, countClamped, countClamped, choiceCards) { BoardTargets = allOnBoard }
                }) { SourceCard = sourceView, SelectorName = allOnBoard ? "fieldUnit" : "hand", Prompt = prompt };
                choice = new ActiveChoice(requestId, slotName, false, countClamped, candidates.ToHashSet(StringComparer.Ordinal));
            }

            _activeChoice = choice;
            _pendingTargetSeat = seat;
            _targetPending = true;
            TargetRequested?.Invoke(request, new TargetResponder(this, choice));
            return Task.CompletedTask;
        });
    }

    private static List<string> ExtractOptions(object? raw)
    {
        var list = new List<string>();
        if (raw is IEnumerable<string> strs) { list.AddRange(strs); }
        else if (raw is System.Collections.IEnumerable seq and not string)
        {
            foreach (var item in seq) { if (item is not null) { list.Add(Convert.ToString(item) ?? ""); } }
        }
        else if (raw is string s && s.Length > 0) { list.AddRange(s.Split('|')); }
        return list.Where(x => x.Length > 0).ToList();
    }

    private void DisposeChoices()
    {
        try { Runtime?.CancelChoices("disposed"); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) { return; }
        _disposed = true;
        _targetPending = false;
        DisposeChoices();
        _queue.Writer.TryComplete();
    }

    // ── 字段与 JSON 小工具 ──────────────────────────────────────────────────

    private static long Num(object? value)
    {
        if (value is null) { return 0; }
        try { return Convert.ToInt64(value); } catch { return 0; }
    }

    private static long NumField(System.Text.Json.JsonElement obj, string name, long fallback)
        => obj.TryGetProperty(name, out var el) && el.ValueKind == System.Text.Json.JsonValueKind.Number ? el.GetInt64() : fallback;

    private static string Text(object? value, string fallback = "")
        => value is null ? fallback : Convert.ToString(value) ?? fallback;

    private static string Str(System.Text.Json.JsonElement obj, string name, string fallback = "")
        => obj.TryGetProperty(name, out var el) && el.ValueKind == System.Text.Json.JsonValueKind.String ? el.GetString() ?? fallback : fallback;

    private static string Fallback(string a, string b) => a.Length > 0 ? a : b;

    private bool BoolField(EntityId entity, string name)
        => entity != default && Kernel.Exists(entity) && Kernel.GetField(entity, name) is true;
}
