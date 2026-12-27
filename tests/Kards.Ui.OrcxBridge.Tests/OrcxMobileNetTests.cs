using Kards.Ui.OrcxBridge;
using System.Text.Json.Nodes;
using Xunit;

namespace Kards.Ui.OrcxBridge.Tests;

public class OrcxMobileNetTests
{
    private static OrcxMobileHostApi NewApi(out string root)
    {
        root = Path.Combine(Path.GetTempPath(), "orc-mobile-net-" + Guid.NewGuid().ToString("N"));
        var service = OrcxMobileBootstrap.CreateService(Path.Combine(root, "app-data"), OrcxV5ContentService.ResolveBasePackRoot());
        return new OrcxMobileHostApi(service);
    }

    private static string Deck(string cardId) => System.Text.Json.JsonSerializer.Serialize(Enumerable.Repeat(cardId, 8).ToArray());

    [Fact]
    public async Task Mobile_host_and_mobile_guest_play_over_lan_protocol()
    {
        var hostRoot = "";
        var guestRoot = "";
        try
        {
            await Task.Run(async () =>
            {
                var hostApi = NewApi(out hostRoot);
                var guestApi = NewApi(out guestRoot);

                var started = JsonNode.Parse(hostApi.NetHostStart(Deck("1_infantry_regiment"), 0))!;
                Assert.True(started["ok"]!.GetValue<bool>(), started.ToJsonString());
                Assert.Equal("waiting", started["status"]!.GetValue<string>());
                var port = started["port"]!.GetValue<int>();
                Assert.True(port > 0);
                Assert.NotEmpty(started["endpoints"]!.AsArray());
                Assert.Equal(6, started["roomCode"]!.GetValue<string>().Length);

                var joined = JsonNode.Parse(guestApi.NetJoin("127.0.0.1", port, Deck("12th_uan"), "手机客端"))!;
                Assert.True(joined["ok"]!.GetValue<bool>(), joined.ToJsonString());
                Assert.Equal(1, joined["seat"]!.GetValue<int>());
                Assert.Equal("手机客端", joined["view"]!["selfPlayerName"]!.GetValue<string>());
                Assert.Equal("手机主机", joined["view"]!["enemyPlayerName"]!.GetValue<string>());
                Assert.Equal(4, joined["view"]!["selfHand"]!.AsArray().Count);

                // 主机等待客端加入后，本地对局进入可操作状态。
                var hostState = new JsonObject();
                for (var i = 0; i < 100; i++)
                {
                    hostState = JsonNode.Parse(hostApi.MatchState())!.AsObject();
                    if (hostState["ok"]?.GetValue<bool>() == true) { break; }
                    await Task.Delay(50);
                }
                Assert.True(hostState["ok"]!.GetValue<bool>(), hostState.ToJsonString());
                Assert.Equal("self", hostState["view"]!["activePlayerSide"]!.GetValue<string>());
                Assert.Equal("手机主机", hostState["view"]!["selfPlayerName"]!.GetValue<string>());

                // 主机出牌 → 客端投影看到敌方战线 +1。
                var hostUid = hostState["actions"]!["playableUids"]![0]!.GetValue<string>();
                hostApi.MatchCommand(System.Text.Json.JsonSerializer.Serialize(new { type = "play", uid = hostUid, supportIndex = 0 }));
                var hostAfter = new JsonObject();
                for (var i = 0; i < 100; i++)
                {
                    hostAfter = JsonNode.Parse(hostApi.MatchState())!.AsObject();
                    if (hostAfter["busy"]?.GetValue<bool>() == false && hostAfter["view"]!["selfLine"]!.AsArray().Count == 1) { break; }
                    await Task.Delay(50);
                }
                Assert.Single(hostAfter["view"]!["selfLine"]!.AsArray());
                var guestSees = new JsonObject();
                for (var i = 0; i < 100; i++)
                {
                    guestSees = JsonNode.Parse(guestApi.NetState())!.AsObject();
                    if (guestSees["view"]!["enemyLine"]!.AsArray().Count == 1) { break; }
                    await Task.Delay(50);
                }
                Assert.Single(guestSees["view"]!["enemyLine"]!.AsArray());

                // 主机结束回合 → 客端可操作并出牌。
                hostApi.MatchCommand(System.Text.Json.JsonSerializer.Serialize(new { type = "end" }));
                var guestTurn = new JsonObject();
                for (var i = 0; i < 100; i++)
                {
                    guestTurn = JsonNode.Parse(guestApi.NetState())!.AsObject();
                    if (guestTurn["view"]!["activePlayerSide"]!.GetValue<string>() == "self" && guestTurn["busy"]?.GetValue<bool>() == false) { break; }
                    await Task.Delay(50);
                }
                Assert.Equal("self", guestTurn["view"]!["activePlayerSide"]!.GetValue<string>());
                var guestUid = guestTurn["actions"]!["playableUids"]![0]!.GetValue<string>();
                guestApi.NetCommand(System.Text.Json.JsonSerializer.Serialize(new { type = "play", uid = guestUid, supportIndex = 0 }));
                var guestAfter = new JsonObject();
                for (var i = 0; i < 100; i++)
                {
                    guestAfter = JsonNode.Parse(guestApi.NetState())!.AsObject();
                    if (guestAfter["busy"]?.GetValue<bool>() == false && guestAfter["view"]!["selfLine"]!.AsArray().Count == 1) { break; }
                    await Task.Delay(50);
                }
                Assert.Single(guestAfter["view"]!["selfLine"]!.AsArray());

                // 客端认输 → 双方终局。
                guestApi.NetCommand(System.Text.Json.JsonSerializer.Serialize(new { type = "concede" }));
                var hostOver = new JsonObject();
                for (var i = 0; i < 100; i++)
                {
                    hostOver = JsonNode.Parse(hostApi.MatchState())!.AsObject();
                    if (hostOver["view"]!["phase"]!.GetValue<string>() == "over") { break; }
                    await Task.Delay(50);
                }
                Assert.Equal("over", hostOver["view"]!["phase"]!.GetValue<string>());
                Assert.Equal(1, hostOver["view"]!["outcome"]!.GetValue<int>()); // UiMatchOutcome.Win

                guestApi.NetLeave();
                var stopped = JsonNode.Parse(hostApi.MatchDispose())!;
                Assert.True(stopped["ok"]!.GetValue<bool>());
            });
        }
        finally
        {
            foreach (var root in new[] { hostRoot, guestRoot })
            {
                try { if (!string.IsNullOrEmpty(root) && Directory.Exists(root)) { Directory.Delete(root, recursive: true); } } catch { }
            }
        }
    }
}
