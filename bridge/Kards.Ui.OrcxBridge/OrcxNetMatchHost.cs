using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Kards.Ui.Contracts;

namespace Kards.Ui.OrcxBridge;

/// <summary>局域网主机参数：主机固定坐座位 0，客端坐座位 1；主机权威执行全部规则。</summary>
public sealed class OrcxNetHostOptions
{
    public required string RuntimePackDir { get; init; }
    /// <summary>主机牌组；null 或空 = 使用规则包默认牌组。</summary>
    public IReadOnlyList<string>? HostDeckCardIds { get; init; }
    public string HostName { get; init; } = "主机";
    /// <summary>监听端口；0 = 自动选空闲端口（从 <c>Port</c> 读取实际端口）。</summary>
    public int Port { get; init; }
    /// <summary>随机种子；null = 开局随机。</summary>
    public int? Seed { get; init; }
    public int FirstPlayerSeat { get; init; }
    public int OpeningHandSize { get; init; } = 4;
    public int MaxKreditSlots { get; init; } = 12;
    /// <summary>true 时要求客端内容指纹与主机完全一致才允许加入；默认 false（客端按主机下发的卡面定义渲染）。</summary>
    public bool RequireContentMatch { get; init; }
    public Func<string, string>? ArtLookup { get; init; }
    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// 局域网联机主机（权威端）：监听 TCP，等待一名客端加入并握手，然后创建唯一的 <see cref="OrcxMatchFeed"/>
/// （<c>ManualOpponent = true</c>、<c>RemoteHumanSeats = [1]</c>）。主机 UI 直接绑定 <see cref="LocalFeed"/> 作为本地对局；
/// 客端命令经 <see cref="OrcxMatchFeed.SubmitForSeatAsync"/> 注入，客端投影/演出/选靶由本类转发。
/// </summary>
public sealed class OrcxNetMatchHost : IAsyncDisposable
{
    private readonly OrcxNetHostOptions _options;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource<OrcxMatchFeed> _matchStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _gate = new();
    private OrcxNetConnection? _guest;
    private OrcxMatchFeed? _feed;
    private Task? _acceptLoop;
    private Channel<JsonObject>? _guestCommands;
    private Task? _guestCommandLoop;
    private bool _matchStartSent;
    private (UiMatchView View, UiBattleActions Actions, OrcxSequence? Sequence)? _lastGuestProjection;
    private JsonObject? _pendingTargetMessage;
    private string? _pendingTargetRequestId;
    private IUiTargetResponder? _pendingTargetResponder;
    private int _disposed;
    private int _disconnectNotified;

    public OrcxNetMatchHost(OrcxNetHostOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (string.IsNullOrWhiteSpace(options.RuntimePackDir)) { throw new ArgumentException("RuntimePackDir 不能为空。", nameof(options)); }
        HostFingerprint = OrcxContentFingerprint.Compute(options.RuntimePackDir);
        _listener = new TcpListener(IPAddress.Any, options.Port);
        RoomCode = CreateRoomCode();
    }

    public string RoomCode { get; }
    public string HostFingerprint { get; }
    public int Port { get; private set; }
    /// <summary>局域网可连接地址（<c>ip:port</c>）；<see cref="StartAsync"/> 后可用。</summary>
    public IReadOnlyList<string> Endpoints { get; private set; } = Array.Empty<string>();
    /// <summary>created → waiting → starting → playing → disconnected / disposed。</summary>
    public string Status { get; private set; } = "created";
    public string? GuestName { get; private set; }
    public string? GuestFingerprint { get; private set; }
    public bool? ContentMatched { get; private set; }
    public string? LastError { get; private set; }
    public bool IsMatchStarted => _matchStarted.Task.IsCompletedSuccessfully;

    /// <summary>主机本地视角（座位 0）的对局 feed；客端加入并开局后可用。主机 UI 按单机方式绑定它。</summary>
    public OrcxMatchFeed? LocalFeed
    {
        get { lock (_gate) { return _feed; } }
    }

    public event Action? StateChanged;
    public event Action<string>? ErrorRaised;
    public event Action<string>? GuestDisconnected;
    public event Action<OrcxMatchFeed>? MatchStarted;

    public Task StartAsync(CancellationToken ct = default)
    {
        if (Status != "created") { return Task.CompletedTask; }
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        Endpoints = OrcxNetAddresses.LanEndpoints(Port);
        Status = "waiting";
        StateChanged?.Invoke();
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
        return Task.CompletedTask;
    }

    /// <summary>等待客端握手成功并开局，返回主机本地 feed。</summary>
    public Task<OrcxMatchFeed> WaitForGuestAsync(CancellationToken ct = default) => _matchStarted.Task.WaitAsync(ct);

    private static string CreateRoomCode()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var bytes = new byte[6];
        System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
        var chars = new char[6];
        for (var i = 0; i < chars.Length; i++) { chars[i] = alphabet[bytes[i] % alphabet.Length]; }
        return new string(chars);
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception ex)
            {
                LastError = ex.Message;
                ErrorRaised?.Invoke(ex.Message);
                break;
            }
            _ = Task.Run(() => HandleGuestAsync(client, ct));
        }
    }

    private async Task HandleGuestAsync(TcpClient client, CancellationToken ct)
    {
        var connection = new OrcxNetConnection(client);
        var feedCreated = false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_options.HandshakeTimeout);
            var hello = await connection.ReadAsync(timeout.Token).ConfigureAwait(false);
            if (hello is null) { await connection.DisposeAsync().ConfigureAwait(false); return; }

            if (hello["type"]?.GetValue<string>() != OrcxNetProtocol.TypeHello)
            {
                await RejectAsync(connection, "protocol", "握手消息无效。").ConfigureAwait(false);
                return;
            }

            var version = ReadInt(hello, "protocolVersion") ?? 0;
            if (version != OrcxNetProtocol.Version)
            {
                await RejectAsync(connection, "version-mismatch", $"协议版本不一致：主机 {OrcxNetProtocol.Version}，客端 {version}。").ConfigureAwait(false);
                return;
            }

            var guestName = ReadString(hello, "name");
            if (string.IsNullOrWhiteSpace(guestName)) { guestName = "客端"; }
            var deck = ReadStringArray(hello["deck"]);
            var fingerprint = ReadString(hello, "fingerprint") ?? "";
            if (deck.Count == 0)
            {
                await RejectAsync(connection, "deck-empty", "客端牌组为空。").ConfigureAwait(false);
                return;
            }

            bool roomAvailable;
            lock (_gate)
            {
                roomAvailable = _guest is null && _feed is null;
                if (roomAvailable) { _guest = connection; }
            }
            if (!roomAvailable)
            {
                await RejectAsync(connection, "room-full", "房间已有客端或对局已开始。").ConfigureAwait(false);
                return;
            }

            var contentMatched = string.Equals(fingerprint, HostFingerprint, StringComparison.OrdinalIgnoreCase);
            if (_options.RequireContentMatch && !contentMatched)
            {
                ReleaseGuest(connection);
                await RejectAsync(connection, "content-mismatch", "双方规则包/DIY 卡内容不一致，请安装相同的卡包与 Mod 后再联机。", new JsonObject
                {
                    ["hostFingerprint"] = HostFingerprint,
                    ["guestFingerprint"] = fingerprint,
                }).ConfigureAwait(false);
                return;
            }

            IReadOnlySet<string> knownCards;
            try { knownCards = OrcxContentFingerprint.LoadCardIds(_options.RuntimePackDir); }
            catch { knownCards = new HashSet<string>(); }
            if (knownCards.Count > 0)
            {
                var unknown = deck.Where(id => !knownCards.Contains(id)).Distinct(StringComparer.Ordinal).ToList();
                if (unknown.Count > 0)
                {
                    ReleaseGuest(connection);
                    await RejectAsync(connection, "deck-unknown-cards", "主机运行包中不存在以下卡牌：" + string.Join("、", unknown), new JsonObject
                    {
                        ["unknownCards"] = new JsonArray(unknown.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
                    }).ConfigureAwait(false);
                    return;
                }
            }

            GuestName = guestName;
            GuestFingerprint = fingerprint;
            ContentMatched = contentMatched;
            connection.Send(new JsonObject
            {
                ["type"] = OrcxNetProtocol.TypeWelcome,
                ["protocolVersion"] = OrcxNetProtocol.Version,
                ["roomCode"] = RoomCode,
                ["hostName"] = _options.HostName,
                ["guestName"] = guestName,
                ["seat"] = 1,
                ["contentMatched"] = contentMatched,
            });
            Status = "starting";
            StateChanged?.Invoke();

            var feed = new OrcxMatchFeed(new OrcxMatchOptions
            {
                RuntimePackDir = _options.RuntimePackDir,
                PlayerDeckCardIds = _options.HostDeckCardIds is { Count: > 0 } ? _options.HostDeckCardIds : null,
                OpponentDeckCardIds = deck,
                PlayerName = _options.HostName,
                OpponentName = guestName,
                ArtLookup = _options.ArtLookup,
                Seed = _options.Seed ?? Random.Shared.Next(1, 1_000_000),
                AutoOpponent = false,
                ManualOpponent = true,
                RemoteHumanSeats = new[] { 1 },
                FirstPlayerSeat = _options.FirstPlayerSeat,
                OpeningHandSize = _options.OpeningHandSize,
                MaxKreditSlots = _options.MaxKreditSlots,
            });
            feed.ErrorRaised += OnFeedError;
            feed.SeatPublished += OnSeatPublished;
            feed.TargetRequested += OnTargetRequested;
            feed.TargetClosed += OnTargetClosed;
            lock (_gate) { _feed = feed; }
            feedCreated = true;

            await feed.StartAsync(timeout.Token).ConfigureAwait(false);

            JsonObject startMessage;
            JsonObject? pendingTarget;
            lock (_gate)
            {
                _matchStartSent = true;
                var last = _lastGuestProjection ?? throw new InvalidOperationException("联机开局未产生客端投影。");
                startMessage = BuildStateMessage(last.View, last.Actions, last.Sequence, start: true);
                pendingTarget = _pendingTargetMessage;
            }
            connection.Send(startMessage);
            if (pendingTarget is not null) { connection.Send(pendingTarget); }
            Status = "playing";
            StateChanged?.Invoke();
            MatchStarted?.Invoke(feed);
            _matchStarted.TrySetResult(feed);

            var commands = Channel.CreateUnbounded<JsonObject>(new UnboundedChannelOptions { SingleReader = true });
            _guestCommands = commands;
            _guestCommandLoop = Task.Run(() => ProcessGuestCommandsAsync(feed, connection, commands, ct));

            while (!ct.IsCancellationRequested)
            {
                var message = await connection.ReadAsync(ct).ConfigureAwait(false);
                if (message is null) { break; }
                HandleGuestMessage(feed, connection, message);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            LastError = ex.Message;
            ErrorRaised?.Invoke(ex.Message);
            if (feedCreated) { _matchStarted.TrySetException(ex); }
        }
        finally
        {
            ReleaseGuest(connection);
            _guestCommands?.Writer.TryComplete();
            CancelPendingRemoteTarget();
            await connection.DisposeAsync().ConfigureAwait(false);
            if (feedCreated && Volatile.Read(ref _disposed) == 0 && Interlocked.Exchange(ref _disconnectNotified, 1) == 0)
            {
                Status = "disconnected";
                StateChanged?.Invoke();
                GuestDisconnected?.Invoke(GuestName ?? "客端");
            }
        }
    }

    private void ReleaseGuest(OrcxNetConnection connection)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_guest, connection)) { _guest = null; }
        }
    }

    private static async Task RejectAsync(OrcxNetConnection connection, string code, string message, JsonObject? extra = null)
    {
        var reject = new JsonObject
        {
            ["type"] = OrcxNetProtocol.TypeReject,
            ["code"] = code,
            ["message"] = message,
        };
        if (extra is not null)
        {
            foreach (var pair in extra) { reject[pair.Key] = pair.Value?.DeepClone(); }
        }
        connection.Send(reject);
        await Task.Delay(60).ConfigureAwait(false);
        await connection.DisposeAsync().ConfigureAwait(false);
    }

    private void OnFeedError(string message)
    {
        LastError = message;
        ErrorRaised?.Invoke(message);
        _guest?.Send(new JsonObject { ["type"] = OrcxNetProtocol.TypeError, ["message"] = message });
    }

    private void OnSeatPublished(int seat, UiMatchView view, UiBattleActions actions, OrcxSequence? sequence)
    {
        if (seat != 1) { return; }
        JsonObject? toSend = null;
        lock (_gate)
        {
            _lastGuestProjection = (view, actions, sequence);
            if (_matchStartSent) { toSend = BuildStateMessage(view, actions, sequence); }
        }
        if (toSend is not null) { _guest?.Send(toSend); }
    }

    private JsonObject BuildStateMessage(UiMatchView view, UiBattleActions actions, OrcxSequence? sequence, bool start = false)
    {
        var message = new JsonObject
        {
            ["type"] = start ? OrcxNetProtocol.TypeStart : OrcxNetProtocol.TypeState,
        };
        if (start)
        {
            message["matchId"] = LocalFeed?.MatchId ?? "";
            message["seat"] = 1;
        }
        message["view"] = JsonSerializer.SerializeToNode(view, OrcxNetJson.Options);
        message["actions"] = JsonSerializer.SerializeToNode(actions, OrcxNetJson.Options);
        if (sequence is { Cues.Count: > 0 })
        {
            message["cues"] = JsonSerializer.SerializeToNode(sequence.Cues, OrcxNetJson.Options);
        }
        return message;
    }

    private void OnTargetRequested(UiTargetRequest request, IUiTargetResponder responder)
    {
        var feed = LocalFeed;
        if (feed is null || feed.PendingTargetSeat != 1) { return; } // 主机本地选靶由宿主 UI 处理
        var message = new JsonObject
        {
            ["type"] = OrcxNetProtocol.TypeTargetRequest,
            ["request"] = JsonSerializer.SerializeToNode(request, OrcxNetJson.Options),
        };
        bool send;
        lock (_gate)
        {
            _pendingTargetRequestId = request.RequestId;
            _pendingTargetResponder = responder;
            _pendingTargetMessage = message;
            send = _matchStartSent;
        }
        if (send) { _guest?.Send(message); }
    }

    private void OnTargetClosed()
    {
        string? requestId;
        lock (_gate)
        {
            requestId = _pendingTargetRequestId;
            _pendingTargetRequestId = null;
            _pendingTargetResponder = null;
            _pendingTargetMessage = null;
        }
        if (requestId is null) { return; }
        _guest?.Send(new JsonObject { ["type"] = OrcxNetProtocol.TypeTargetClosed, ["requestId"] = requestId });
    }

    private void CancelPendingRemoteTarget()
    {
        string? requestId = null;
        IUiTargetResponder? responder = null;
        lock (_gate)
        {
            requestId = _pendingTargetRequestId;
            responder = _pendingTargetResponder;
            _pendingTargetRequestId = null;
            _pendingTargetResponder = null;
            _pendingTargetMessage = null;
        }
        if (requestId is not null && responder is not null)
        {
            try { responder.Cancel(requestId); } catch { }
        }
    }

    private void HandleGuestMessage(OrcxMatchFeed feed, OrcxNetConnection connection, JsonObject message)
    {
        var type = ReadString(message, "type") ?? "";
        switch (type)
        {
            case OrcxNetProtocol.TypeCommand:
                _guestCommands?.Writer.TryWrite(message);
                break;
            case OrcxNetProtocol.TypeTargetRespond:
                HandleTargetRespond(message, connection);
                break;
            case OrcxNetProtocol.TypePing:
                connection.Send(new JsonObject
                {
                    ["type"] = OrcxNetProtocol.TypePong,
                    ["t"] = message["t"]?.DeepClone(),
                });
                break;
            case OrcxNetProtocol.TypeResync:
                ResyncGuest(connection);
                break;
            case OrcxNetProtocol.TypeBye:
                break;
        }
    }

    private async Task ProcessGuestCommandsAsync(OrcxMatchFeed feed, OrcxNetConnection connection, Channel<JsonObject> commands, CancellationToken ct)
    {
        try
        {
            await foreach (var message in commands.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                var seq = ReadInt(message, "seq") ?? 0;
                var command = OrcxNetCommandCodec.Decode(message["command"]);
                if (command is null)
                {
                    connection.Send(CommandResult(seq, false, "无法识别的命令。"));
                    continue;
                }
                (bool Accepted, string? Reason) result;
                try { result = await feed.SubmitForSeatAsync(1, command, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { result = (false, ex.Message); }
                connection.Send(CommandResult(seq, result.Accepted, result.Reason));
            }
        }
        catch (OperationCanceledException) { }
    }

    private static JsonObject CommandResult(int seq, bool accepted, string? reason) => new()
    {
        ["type"] = OrcxNetProtocol.TypeCommandResult,
        ["seq"] = seq,
        ["accepted"] = accepted,
        ["reason"] = string.IsNullOrEmpty(reason) ? null : reason,
    };

    private void HandleTargetRespond(JsonObject message, OrcxNetConnection connection)
    {
        var requestId = ReadString(message, "requestId") ?? "";
        var cancel = message["cancel"] is JsonValue v && v.TryGetValue<bool>(out var c) && c;
        IUiTargetResponder? responder;
        lock (_gate)
        {
            responder = string.Equals(_pendingTargetRequestId, requestId, StringComparison.Ordinal) ? _pendingTargetResponder : null;
        }
        bool ok;
        string? reason = null;
        if (responder is null)
        {
            ok = false;
            reason = "当前没有待处理的选择请求。";
        }
        else if (cancel)
        {
            ok = responder.Cancel(requestId);
            if (!ok) { reason = "取消失败。"; }
        }
        else
        {
            var selections = ReadSelections(message["selections"]);
            ok = responder.Complete(requestId, selections);
            if (!ok) { reason = "选择无效，请重新选择。"; }
        }
        connection.Send(new JsonObject
        {
            ["type"] = OrcxNetProtocol.TypeTargetResult,
            ["requestId"] = requestId,
            ["ok"] = ok,
            ["reason"] = reason,
        });
    }

    private void ResyncGuest(OrcxNetConnection connection)
    {
        JsonObject? state;
        JsonObject? target;
        lock (_gate)
        {
            state = _lastGuestProjection is { } last ? BuildStateMessage(last.View, last.Actions, last.Sequence) : null;
            target = _pendingTargetMessage;
        }
        if (state is not null) { connection.Send(state); }
        if (target is not null) { connection.Send(target); }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) { return; }
        Status = "disposed";
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        CancelPendingRemoteTarget();

        OrcxMatchFeed? feed;
        OrcxNetConnection? guest;
        lock (_gate)
        {
            feed = _feed;
            guest = _guest;
            _guest = null;
        }
        if (feed is not null)
        {
            feed.SeatPublished -= OnSeatPublished;
            feed.TargetRequested -= OnTargetRequested;
            feed.TargetClosed -= OnTargetClosed;
            feed.ErrorRaised -= OnFeedError;
            try { feed.Dispose(); } catch { }
        }
        if (guest is not null)
        {
            try { guest.Send(new JsonObject { ["type"] = OrcxNetProtocol.TypeBye }); } catch { }
            await guest.DisposeAsync().ConfigureAwait(false);
        }
        if (_acceptLoop is not null)
        {
            try { await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
        }
        _guestCommands?.Writer.TryComplete();
        if (_guestCommandLoop is not null)
        {
            try { await _guestCommandLoop.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); } catch { }
        }
        _matchStarted.TrySetCanceled();
        _cts.Dispose();
        StateChanged?.Invoke();
    }

    // ── JSON 小工具 ─────────────────────────────────────────────────────────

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

    private static List<string> ReadStringArray(JsonNode? node)
    {
        var list = new List<string>();
        if (node is JsonArray arr)
        {
            foreach (var item in arr)
            {
                if (item is null) { continue; }
                string? text;
                try { text = item.GetValue<string>(); }
                catch { text = item.ToString(); }
                if (!string.IsNullOrWhiteSpace(text)) { list.Add(text.Trim()); }
            }
        }
        return list;
    }

    private static Dictionary<string, IReadOnlyList<string>> ReadSelections(JsonNode? node)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        if (node is JsonObject obj)
        {
            foreach (var pair in obj)
            {
                result[pair.Key] = ReadStringArray(pair.Value);
            }
        }
        return result;
    }
}
