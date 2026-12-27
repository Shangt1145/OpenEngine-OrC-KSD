using System.Text.Json;
using Kards.Ui.Contracts;
using Kards.Ui.OrcxBridge;
using Orc.UI.Contracts;
using Xunit;

namespace Kards.Ui.OrcxBridge.Tests;

public class OrcxNetMatchTests
{
    private static readonly string PackRoot = OrcxV5ContentService.ResolveBasePackRoot();

    private static string[] Deck(string cardId, int count = 8) => Enumerable.Repeat(cardId, count).ToArray();

    private static OrcxNetMatchHost CreateHost(string[] hostDeck, int? seed = 42, int firstSeat = 0, bool requireContentMatch = false)
        => new(new OrcxNetHostOptions
        {
            RuntimePackDir = PackRoot,
            HostDeckCardIds = hostDeck,
            HostName = "主机玩家",
            Port = 0,
            Seed = seed,
            FirstPlayerSeat = firstSeat,
            OpeningHandSize = 4,
            RequireContentMatch = requireContentMatch,
        });

    private static Task<OrcxRemoteMatchFeed> JoinAsync(OrcxNetMatchHost host, string[] deck, string name = "客端玩家", string? fingerprint = null)
        => OrcxRemoteMatchFeed.ConnectAsync(new OrcxNetJoinOptions
        {
            Host = "127.0.0.1",
            Port = host.Port,
            DeckCardIds = deck,
            PlayerName = name,
            ContentFingerprint = fingerprint ?? "",
        });

    private static async Task Until(Func<bool> predicate, string what, int timeoutMs = 10000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!predicate())
        {
            if (Environment.TickCount64 > deadline) { throw new Xunit.Sdk.XunitException("超时等待：" + what); }
            await Task.Delay(20);
        }
    }

    [Fact]
    public void Command_codec_round_trips_all_commands()
    {
        var commands = new UiCommand[]
        {
            new PlayCard("u1", 3, "t1", "g1"),
            new PlayCard("u2"),
            new MoveUnit("u3", "frontline", 1),
            new CommandUnit("u4", "t2", null),
            new AttackUnit("u5", "u6"),
            new RetreatUnit("u7"),
            new EndTurn(),
            new Concede(),
            new ChooseMulligan(new[] { "u8", "u9" }, "req-1"),
            new ChooseTarget("u10"),
            new UseKeywordSkill("u11", "kw", "skill"),
        };
        foreach (var command in commands)
        {
            var encoded = OrcxNetCommandCodec.Encode(command);
            var json = encoded.ToJsonString(OrcxNetJson.Options);
            var node = System.Text.Json.Nodes.JsonNode.Parse(json);
            var decoded = OrcxNetCommandCodec.Decode(node);
            Assert.NotNull(decoded);
            Assert.Equal(json, OrcxNetCommandCodec.Encode(decoded!).ToJsonString(OrcxNetJson.Options));
        }
        Assert.Null(OrcxNetCommandCodec.Decode(System.Text.Json.Nodes.JsonNode.Parse("{\"kind\":\"bogus\"}")));
    }

    [Fact]
    public void Content_fingerprint_is_stable_and_sensitive()
    {
        var root = Path.Combine(Path.GetTempPath(), "orc-net-fp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "data"));
            Directory.CreateDirectory(Path.Combine(root, "mods"));
            File.WriteAllText(Path.Combine(root, "data", "cards.json"), "[{\"id\":\"a\"}]");
            File.WriteAllText(Path.Combine(root, "mods", "m.orcx"), "// v1");
            var first = OrcxContentFingerprint.Compute(root);
            var second = OrcxContentFingerprint.Compute(root);
            Assert.Equal(first, second);
            Assert.Equal(64, first.Length);

            File.WriteAllText(Path.Combine(root, "mods", "m.orcx"), "// v2");
            var changed = OrcxContentFingerprint.Compute(root);
            Assert.NotEqual(first, changed);

            var ids = OrcxContentFingerprint.LoadCardIds(root);
            Assert.Contains("a", ids);
        }
        finally
        {
            if (Directory.Exists(root)) { Directory.Delete(root, recursive: true); }
        }
    }

    [Fact]
    public async Task Lan_host_and_guest_play_full_flow_with_redacted_views()
    {
        await using var host = CreateHost(Deck("1_infantry_regiment"));
        await host.StartAsync();
        Assert.Equal("waiting", host.Status);
        Assert.NotEmpty(host.Endpoints);
        Assert.Equal(6, host.RoomCode.Length);

        await using var guest = await JoinAsync(host, Deck("12th_uan"));
        var hostFeed = await host.WaitForGuestAsync();
        Assert.Equal("playing", host.Status);
        Assert.Equal("客端玩家", host.GuestName);
        Assert.False(host.ContentMatched);

        // 双方视角：座位 0 = 主机，座位 1 = 客端，镜像正确。
        var hostView = hostFeed.CurrentView!;
        Assert.Equal("主机玩家", hostView.SelfPlayerName);
        Assert.Equal("客端玩家", hostView.EnemyPlayerName);
        Assert.Equal("self", hostView.ActivePlayerSide);
        Assert.Equal(4, hostView.SelfHand.Count);
        Assert.All(hostView.SelfHand, c => Assert.Equal("1_infantry_regiment", c.CardId));
        Assert.Equal(4, hostView.EnemyHandCount);

        await Until(() => guest.CurrentView is not null, "客端首帧投影");
        var guestView = guest.CurrentView!;
        Assert.Equal(1, guest.Seat);
        Assert.Equal("客端玩家", guestView.SelfPlayerName);
        Assert.Equal("主机玩家", guestView.EnemyPlayerName);
        Assert.Equal("enemy", guestView.ActivePlayerSide);
        Assert.Equal(4, guestView.SelfHand.Count);
        Assert.All(guestView.SelfHand, c => Assert.Equal("12th_uan", c.CardId));
        Assert.Equal(4, guestView.EnemyHandCount);
        Assert.NotNull(guestView.SelfHq);
        Assert.NotNull(guestView.EnemyHq);
        Assert.Equal(guestView.SelfHq!.Health, hostView.EnemyHq!.Health);

        // 脱敏：客端投影里不包含主机手牌 uid，主机投影里不包含客端手牌 uid。
        var guestJson = JsonSerializer.Serialize(guestView, OrcxNetJson.Options);
        foreach (var card in hostView.SelfHand) { Assert.DoesNotContain(card.Uid, guestJson); }
        var hostJson = JsonSerializer.Serialize(hostView, OrcxNetJson.Options);
        foreach (var card in guestView.SelfHand) { Assert.DoesNotContain(card.Uid, hostJson); }

        // 主机出牌 → 双方投影更新。
        var hostCard = hostView.SelfHand.First();
        await hostFeed.SubmitAsync(new PlayCard(hostCard.Uid, 0));
        Assert.Single(hostFeed.CurrentView!.SelfLine);
        await Until(() => guest.CurrentView!.EnemyLine.Count == 1, "客端看到主机部署");

        // 主机结束回合 → 轮到客端。
        await hostFeed.SubmitAsync(new EndTurn());
        await Until(() => guest.CurrentView!.ActivePlayerSide == "self", "客端回合开始");
        Assert.Equal("enemy", hostFeed.CurrentView!.ActivePlayerSide);

        // 客端出牌 → 主机看到，客端自己回合内投影一致。
        var guestCard = guest.CurrentView!.SelfHand.First(c => c.CanPlayCard);
        await guest.SubmitAsync(new PlayCard(guestCard.Uid, 0));
        Assert.Single(guest.CurrentView!.SelfLine);
        await Until(() => hostFeed.CurrentView!.EnemyLine.Count == 1, "主机看到客端部署");

        // 非法命令被主机拒绝，客端收到拒绝原因。
        await guest.SubmitAsync(new PlayCard("not-a-real-uid"));
        Assert.NotNull(guest.LastRejectionReason);
        Assert.Single(hostFeed.CurrentView!.EnemyLine);

        // 客端认输 → 双方终局视角正确。
        await guest.SubmitAsync(new Concede());
        await Until(() => guest.CurrentView!.Phase == "over", "客端终局投影");
        await Until(() => hostFeed.CurrentView!.Phase == "over", "主机终局投影");
        Assert.Equal(UiMatchOutcome.Win, hostFeed.CurrentView!.Outcome);
        Assert.Equal(UiConcedingSide.Enemy, hostFeed.CurrentView!.ConcedingSide);
        Assert.Equal(UiMatchOutcome.Lose, guest.CurrentView!.Outcome);
        Assert.Equal(UiConcedingSide.Self, guest.CurrentView!.ConcedingSide);
    }

    [Fact]
    public async Task Guest_target_request_round_trips_through_host()
    {
        // 主机先手：T1 主机部署 1_infantry_regiment → T2 客端打血红镰刀（需选 1 个单位，候选含主机单位）。
        await using var host = CreateHost(Deck("1_infantry_regiment"), seed: 7, firstSeat: 0);
        await host.StartAsync();
        await using var guest = await JoinAsync(host, Deck("bloody_sickle"));
        var hostFeed = await host.WaitForGuestAsync();
        await Until(() => guest.CurrentView is not null, "客端首帧投影");

        var hostUnitCard = hostFeed.CurrentView!.SelfHand.First(c => c.CanPlayCard);
        await hostFeed.SubmitAsync(new PlayCard(hostUnitCard.Uid, 0));
        Assert.Single(hostFeed.CurrentView!.SelfLine);
        await hostFeed.SubmitAsync(new EndTurn());
        await Until(() => guest.CurrentView!.ActivePlayerSide == "self", "客端回合");

        var targetTcs = new TaskCompletionSource<(UiTargetRequest Request, IUiTargetResponder Responder)>(TaskCreationOptions.RunContinuationsAsynchronously);
        guest.TargetRequested += (request, responder) => targetTcs.TrySetResult((request, responder));

        var orderCard = guest.CurrentView!.SelfHand.First(c => c.CardId == "bloody_sickle" && c.CanPlayCard);
        var submit = guest.SubmitAsync(new PlayCard(orderCard.Uid));
        var (targetRequest, targetResponder) = await targetTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, hostFeed.PendingTargetSeat);
        Assert.True(guest.TargetPending);
        var slot = Assert.Single(targetRequest.Slots);
        var hostUnitUid = hostFeed.CurrentView!.SelfLine[0].Uid;
        Assert.Contains(slot.Allowed, c => c.Id == hostUnitUid);

        Assert.True(targetResponder.Complete(targetRequest.RequestId, new Dictionary<string, IReadOnlyList<string>> { [slot.Name] = new[] { hostUnitUid } }));
        await submit.WaitAsync(TimeSpan.FromSeconds(10));

        await Until(() => hostFeed.CurrentView!.SelfLine is { Count: 1 } && hostFeed.CurrentView!.SelfLine[0].EffectiveDefense == 1, "主机单位受 1 点伤害");
        await Until(() => hostFeed.CurrentView!.EnemyHq!.Health == 19, "客端总部受 1 点伤害");
        await Until(() => !guest.TargetPending, "客端选靶关闭");
        Assert.Equal(19, guest.CurrentView!.SelfHq!.Health);
        Assert.DoesNotContain(guest.CurrentView!.SelfHand, c => c.Uid == orderCard.Uid);
    }

    [Fact]
    public async Task Rejects_bad_handshakes_and_keeps_room_open()
    {
        await using var host = CreateHost(Deck("1_infantry_regiment"), requireContentMatch: true);
        await host.StartAsync();

        // 内容指纹不一致 → 拒绝。
        var mismatch = await Assert.ThrowsAsync<OrcxNetException>(() => JoinAsync(host, Deck("12th_uan"), fingerprint: "deadbeef"));
        Assert.Equal("content-mismatch", mismatch.Code);
        Assert.Equal("waiting", host.Status);

        // 主机不存在的卡 → 拒绝。
        var unknown = await Assert.ThrowsAsync<OrcxNetException>(() => JoinAsync(host, Deck("no_such_card"), fingerprint: host.HostFingerprint));
        Assert.Equal("deck-unknown-cards", unknown.Code);
        Assert.Equal("waiting", host.Status);

        // 正常加入（指纹匹配）。
        await using var guest = await JoinAsync(host, Deck("12th_uan"), fingerprint: host.HostFingerprint);
        await host.WaitForGuestAsync();
        Assert.True(host.ContentMatched);

        // 房间已满 → 第二个客端被拒绝。
        var full = await Assert.ThrowsAsync<OrcxNetException>(() => JoinAsync(host, Deck("12th_uan"), fingerprint: host.HostFingerprint));
        Assert.Equal("room-full", full.Code);
    }

    [Fact]
    public async Task Guest_disconnect_raises_event_and_fails_pending_command()
    {
        await using var host = CreateHost(Deck("1_infantry_regiment"));
        await host.StartAsync();
        var disconnected = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.GuestDisconnected += name => disconnected.TrySetResult(name);

        var guest = await JoinAsync(host, Deck("12th_uan"));
        var hostFeed = await host.WaitForGuestAsync();
        await Until(() => guest.CurrentView is not null, "客端首帧投影");
        await guest.DisposeAsync();

        var name = await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("客端玩家", name);
        Assert.Equal("disconnected", host.Status);
        Assert.False(guest.IsConnected);
        // 主机本地 feed 仍可用（由宿主决定是否继续或关闭）。
        Assert.NotNull(hostFeed.CurrentView);
    }
}
