using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kards.Ui.Contracts;
using Orc.UI.Contracts;

namespace Kards.Ui.OrcxBridge;

/// <summary>加入局域网主机的参数。</summary>
public sealed class OrcxNetJoinOptions
{
    public required string Host { get; init; }
    public required int Port { get; init; }
    public required IReadOnlyList<string> DeckCardIds { get; init; }
    public string PlayerName { get; init; } = "客端";
    /// <summary>客端运行包目录；提供后自动计算内容指纹随握手发送（默认不要求与主机一致，除非主机开启严格校验）。</summary>
    public string? RuntimePackDir { get; init; }
    public string? ContentFingerprint { get; init; }
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan StartTimeout { get; init; } = TimeSpan.FromSeconds(60);
}

/// <summary>
/// 局域网客端对局数据源（座位 1）：实现与单机相同的 <see cref="IMatchFeed"/> 事件面。
/// <see cref="SubmitAsync"/> 把命令发给主机权威执行；投影、演出序列与选靶请求均由主机推送。
/// 客端不运行规则引擎，卡面定义随主机的投影下发，天然脱敏（看不到主机手牌与牌库顺序）。
/// </summary>
public sealed class OrcxRemoteMatchFeed : IMatchFeed, IAsyncDisposable
{
    private readonly OrcxNetConnection _connection;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _submitGate = new(1, 1);
    private readonly object _gate = new();
    private Task? _readLoop;
    private TaskCompletionSource<(bool Accepted, string? Reason)>? _pendingCommand;
    private UiCommand? _pendingCommandForRefusal;
    private int _pendingCommandSeq;
    private int _nextSeq;
    private int _closed;
    private int _disposed;
    private UiMatchView? _view;
    private UiBattleActions _actions = new();
    private bool _isSubmitting;
    private bool _targetPending;
    private string? _lastRejectionReason;
    private UiTargetRequest? _pendingTargetRequest;

    internal OrcxRemoteMatchFeed(OrcxNetConnection connection)
    {
        _connection = connection;
    }

    public string MatchId { get; private set; } = "";
    public int Seat { get; private set; } = 1;
    public string RoomCode { get; private set; } = "";
    public string HostName { get; private set; } = "主机";
    public string GuestName { get; private set; } = "客端";
    public bool ContentMatched { get; private set; }

    public UiMatchView? CurrentView { get { lock (_gate) { return _view; } } }
    public UiBattleActions CurrentActions { get { lock (_gate) { return _actions; } } }
    public bool IsSubmitting { get { lock (_gate) { return _isSubmitting; } } }
    public bool MulliganPending => false;
    public bool TargetPending { get { lock (_gate) { return _targetPending; } } }
    public string? MulliganRequestId => null;
    public string? LastRejectionReason { get { lock (_gate) { return _lastRejectionReason; } } }
    public bool IsConnected => Volatile.Read(ref _closed) == 0 && Volatile.Read(ref _disposed) == 0;
    public Func<UiActionInteractionState>? InteractionStateReader { get; set; }

    public event Action<UiMatchView, UiBattleActions>? ProjectionReady;
    public event Action<UiPresentationResolution, UiBattleActions>? PresentationReady;
#pragma warning disable CS0067 // 契约预留事件：v5 规则包无换手牌阶段；CombatReady 由 SequenceReady/ProjectionReady 替代。
    public event Action<IReadOnlyList<UiOrderImpact>, UiMatchView, UiBattleActions>? CombatReady;
    public event Action? MulliganRequested;
#pragma warning restore CS0067
    public event Action<OrcxSequence>? SequenceReady;
    public event Action<UiTargetRequest, IUiTargetResponder>? TargetRequested;
    public event Action? TargetClosed;
    public event Action<UiCommand>? CommandRefused;
    public event Action<string>? ErrorRaised;
    public event Action<string>? HintRequested;

    /// <summary>连接主机并完成握手与开局，返回已拿到首帧投影的客端 feed。失败抛 <see cref="OrcxNetException"/>。</summary>
    public static async Task<OrcxRemoteMatchFeed> ConnectAsync(OrcxNetJoinOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.DeckCardIds is null || options.DeckCardIds.Count == 0) { throw new OrcxNetException("deck-empty", "客端牌组不能为空。"); }
        var client = new TcpClient();
        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        connectCts.CancelAfter(options.ConnectTimeout);
        try
        {
            await client.ConnectAsync(options.Host, options.Port, connectCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ArgumentException)
        {
            client.Dispose();
            throw new OrcxNetException("connect-failed", $"无法连接主机 {options.Host}:{options.Port}：{ex.Message}");
        }

        var connection = new OrcxNetConnection(client);
        var feed = new OrcxRemoteMatchFeed(connection);
        try
        {
            var fingerprint = options.ContentFingerprint
                ?? (string.IsNullOrWhiteSpace(options.RuntimePackDir) ? "" : OrcxContentFingerprint.Compute(options.RuntimePackDir));
            connection.Send(new JsonObject
            {
                ["type"] = OrcxNetProtocol.TypeHello,
                ["protocolVersion"] = OrcxNetProtocol.Version,
                ["name"] = options.PlayerName,
                ["deck"] = new JsonArray(options.DeckCardIds.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
                ["fingerprint"] = fingerprint,
            });

            using var startCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            startCts.CancelAfter(options.StartTimeout);
            while (true)
            {
                var message = await connection.ReadAsync(startCts.Token).ConfigureAwait(false)
                    ?? throw new OrcxNetException("connection-closed", "主机在开局前关闭了连接。");
                var type = message["type"]?.GetValue<string>() ?? "";
                switch (type)
                {
                    case OrcxNetProtocol.TypeReject:
                        throw new OrcxNetException(
                            message["code"]?.GetValue<string>() ?? "rejected",
                            message["message"]?.GetValue<string>() ?? "主机拒绝了加入请求。");
                    case OrcxNetProtocol.TypeWelcome:
                        feed.Seat = ReadInt(message, "seat") ?? 1;
                        feed.RoomCode = ReadString(message, "roomCode") ?? "";
                        feed.HostName = ReadString(message, "hostName") ?? "主机";
                        feed.GuestName = ReadString(message, "guestName") ?? options.PlayerName;
                        feed.ContentMatched = message["contentMatched"] is JsonValue cm && cm.TryGetValue<bool>(out var matched) && matched;
                        break;
                    case OrcxNetProtocol.TypeStart:
                        feed.ApplyStart(message);
                        feed._readLoop = Task.Run(() => feed.ReadLoopAsync());
                        return feed;
                    case OrcxNetProtocol.TypeError:
                        throw new OrcxNetException("host-error", ReadString(message, "message") ?? "主机报错。");
                }
            }
        }
        catch (OperationCanceledException)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw new OrcxNetException("timeout", "等待主机开局超时。");
        }
        catch (Exception ex) when (ex is not OrcxNetException)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw new OrcxNetException("handshake-failed", ex.Message);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>与 <see cref="OrcxMatchFeed.StartAsync"/> 对称：客端在 <see cref="ConnectAsync"/> 时已开局，直接返回。</summary>
    public Task StartAsync(CancellationToken ct = default) => Task.CompletedTask;

    public async Task SubmitAsync(UiCommand command, CancellationToken ct = default)
    {
        if (command is null) { return; }
        if (!IsConnected) { throw new InvalidOperationException("与主机的连接已断开。"); }
        await _submitGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var seq = Interlocked.Increment(ref _nextSeq);
            var tcs = new TaskCompletionSource<(bool Accepted, string? Reason)>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                _isSubmitting = true;
                _pendingCommand = tcs;
                _pendingCommandSeq = seq;
                _pendingCommandForRefusal = command;
            }
            _connection.Send(new JsonObject
            {
                ["type"] = OrcxNetProtocol.TypeCommand,
                ["seq"] = seq,
                ["command"] = OrcxNetCommandCodec.Encode(command),
            });
            await tcs.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _submitGate.Release();
        }
    }

    /// <summary>客端数据由主机推送，无本地引擎帧推进。</summary>
    public void Advance(double delta) { }

    private void ApplyStart(JsonObject message)
    {
        MatchId = ReadString(message, "matchId") ?? "";
        Seat = ReadInt(message, "seat") ?? 1;
        ApplyState(message);
    }

    private void ApplyState(JsonObject message)
    {
        var view = message["view"] is { } viewNode ? JsonSerializer.Deserialize<UiMatchView>(viewNode, OrcxNetJson.Options) : null;
        if (view is null) { return; }
        var actions = (message["actions"] is { } actionsNode ? JsonSerializer.Deserialize<UiBattleActions>(actionsNode, OrcxNetJson.Options) : null) ?? new UiBattleActions();
        var cues = message["cues"] is { } cuesNode ? JsonSerializer.Deserialize<OrcxCue[]>(cuesNode, OrcxNetJson.Options) : null;
        UiMatchView? previous;
        lock (_gate)
        {
            previous = _view;
            _view = view;
            _actions = actions;
        }
        if (cues is { Length: > 0 }) { SequenceReady?.Invoke(new OrcxSequence(cues, view)); }
        ProjectionReady?.Invoke(view, actions);
        if (previous is not null && previous.Turn != view.Turn && view.Phase != "over")
        {
            PresentationReady?.Invoke(new UiPresentationResolution(MatchId, new UiPresentationStep[] { new UiTurnPresentation(view.ActivePlayerSide, view.Turn) }, view)
            {
                Before = previous,
                Priority = UiPresentationPriority.Indirect,
            }, actions);
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var message = await _connection.ReadAsync(_cts.Token).ConfigureAwait(false);
                if (message is null) { break; }
                HandleMessage(message);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ErrorRaised?.Invoke(ex.Message); }
        finally
        {
            Volatile.Write(ref _closed, 1);
            FailPendingCommand("与主机的连接已断开。");
            lock (_gate) { _targetPending = false; }
            if (Volatile.Read(ref _disposed) == 0) { ErrorRaised?.Invoke("与主机的连接已断开。"); }
        }
    }

    private void HandleMessage(JsonObject message)
    {
        var type = ReadString(message, "type") ?? "";
        switch (type)
        {
            case OrcxNetProtocol.TypeState:
                ApplyState(message);
                break;
            case OrcxNetProtocol.TypeCommandResult:
            {
                var seq = ReadInt(message, "seq") ?? 0;
                var accepted = message["accepted"] is JsonValue av && av.TryGetValue<bool>(out var a) && a;
                var reason = ReadString(message, "reason");
                TaskCompletionSource<(bool Accepted, string? Reason)>? tcs;
                UiCommand? refused = null;
                lock (_gate)
                {
                    _isSubmitting = false;
                    _lastRejectionReason = accepted ? null : reason;
                    tcs = seq == _pendingCommandSeq ? _pendingCommand : null;
                    if (tcs is not null) { refused = _pendingCommandForRefusal; }
                    _pendingCommand = null;
                    _pendingCommandForRefusal = null;
                }
                if (!accepted && refused is not null)
                {
                    CommandRefused?.Invoke(refused);
                    if (!string.IsNullOrEmpty(reason)) { HintRequested?.Invoke(reason); }
                }
                tcs?.TrySetResult((accepted, reason));
                break;
            }
            case OrcxNetProtocol.TypeTargetRequest:
            {
                var request = message["request"] is { } requestNode ? JsonSerializer.Deserialize<UiTargetRequest>(requestNode, OrcxNetJson.Options) : null;
                if (request is null) { break; }
                lock (_gate) { _pendingTargetRequest = request; _targetPending = true; }
                TargetRequested?.Invoke(request, new RemoteTargetResponder(this, request.RequestId));
                break;
            }
            case OrcxNetProtocol.TypeTargetClosed:
                lock (_gate) { _pendingTargetRequest = null; _targetPending = false; }
                TargetClosed?.Invoke();
                break;
            case OrcxNetProtocol.TypeTargetResult:
            {
                var ok = message["ok"] is JsonValue okv && okv.TryGetValue<bool>(out var okBool) && okBool;
                if (!ok)
                {
                    var reason = ReadString(message, "reason") ?? "选择未被主机接受。";
                    UiTargetRequest? request;
                    lock (_gate) { request = _pendingTargetRequest; }
                    HintRequested?.Invoke(reason);
                    ErrorRaised?.Invoke(reason);
                    if (request is not null)
                    {
                        lock (_gate) { _targetPending = true; }
                        TargetRequested?.Invoke(request, new RemoteTargetResponder(this, request.RequestId));
                    }
                }
                break;
            }
            case OrcxNetProtocol.TypeError:
                ErrorRaised?.Invoke(ReadString(message, "message") ?? "主机报错。");
                break;
            case OrcxNetProtocol.TypePong:
            case OrcxNetProtocol.TypeBye:
                break;
        }
    }

    private void FailPendingCommand(string reason)
    {
        TaskCompletionSource<(bool Accepted, string? Reason)>? tcs;
        lock (_gate)
        {
            tcs = _pendingCommand;
            _pendingCommand = null;
            _pendingCommandForRefusal = null;
            _isSubmitting = false;
            if (tcs is not null) { _lastRejectionReason = reason; }
        }
        tcs?.TrySetResult((false, reason));
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) { return; }
        _cts.Cancel();
        try { _connection.Send(new JsonObject { ["type"] = OrcxNetProtocol.TypeBye }); } catch { }
        await _connection.DisposeAsync().ConfigureAwait(false);
        if (_readLoop is not null)
        {
            try { await _readLoop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
        }
        FailPendingCommand("已断开与主机的连接。");
        _cts.Dispose();
        _submitGate.Dispose();
    }

    private sealed class RemoteTargetResponder(OrcxRemoteMatchFeed owner, string requestId) : IUiTargetResponder
    {
        public bool Complete(string id, IReadOnlyDictionary<string, IReadOnlyList<string>> selectionsBySlot)
        {
            if (!string.Equals(id, requestId, StringComparison.Ordinal) || !owner.IsConnected) { return false; }
            var selections = new JsonObject();
            foreach (var (slot, ids) in selectionsBySlot)
            {
                selections[slot] = new JsonArray(ids.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
            }
            owner._connection.Send(new JsonObject
            {
                ["type"] = OrcxNetProtocol.TypeTargetRespond,
                ["requestId"] = requestId,
                ["cancel"] = false,
                ["selections"] = selections,
            });
            return true;
        }

        public bool Cancel(string id)
        {
            if (!string.Equals(id, requestId, StringComparison.Ordinal) || !owner.IsConnected) { return false; }
            owner._connection.Send(new JsonObject
            {
                ["type"] = OrcxNetProtocol.TypeTargetRespond,
                ["requestId"] = requestId,
                ["cancel"] = true,
            });
            return true;
        }
    }

    private static string? ReadString(JsonObject o, string name)
    {
        if (o[name] is not { } node) { return null; }
        try { return node.GetValue<string>(); }
        catch { return node.ToString(); }
    }

    private static int? ReadInt(JsonObject o, string name)
    {
        if (o[name] is not { } node) { return null; }
        try { return node.GetValue<int>(); }
        catch { return null; }
    }
}
