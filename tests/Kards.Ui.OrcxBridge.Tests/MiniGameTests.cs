using Kards.Ui.Contracts;
using Kards.Ui.OrcxBridge;
using Orc.Orcx;
using Xunit;

namespace Kards.Ui.OrcxBridge.Tests;

public class MiniGameTests
{
    private static string BasePack() => OrcxV5ContentService.ResolveBasePackRoot();

    private sealed class FixedHost : IOrcxMiniGameHost
    {
        private readonly int _winner;
        public FixedHost(int winner) => _winner = winner;
        public int Calls { get; private set; }
        public Task<OrcxMiniGameResult> RunAsync(OrcxMiniGameSession session, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new OrcxMiniGameResult(_winner, "test"));
        }
    }

    private sealed class FakeSurface : IOrcxMiniGameSurface
    {
        public bool Fire { get; set; }
        public int Width => 640;
        public int Height => 360;
        public int Draws { get; private set; }
        public bool IsKeyDown(string key) => false;
        public bool IsMouseDown(string button) => Fire && string.Equals(button, "MouseLeft", StringComparison.OrdinalIgnoreCase);
        public double MouseDeltaX => 0;
        public double MouseDeltaY => 0;
        public void DrawRect(float x, float y, float width, float height, int argb, float angleDegrees = 0f) => Draws++;
        public void DrawLine(float x1, float y1, float x2, float y2, float thickness, int argb) => Draws++;
    }

    private sealed class HeadlessTickHost : IOrcxMiniGameHost
    {
        private readonly FakeSurface _surface;
        public HeadlessTickHost(bool fire = false) => _surface = new FakeSurface { Fire = fire };
        public FakeSurface Surface => _surface;
        public Task<OrcxMiniGameResult> RunAsync(OrcxMiniGameSession session, CancellationToken ct)
        {
            session.BindSurface(_surface);
            for (var i = 0; i < 75 * 60 && !session.Finished; i++)
            {
                session.Tick(1.0 / 60.0);
            }
            return Task.FromResult(new OrcxMiniGameResult(
                session.Finished ? session.WinnerSeat : -1,
                session.FinishReason));
        }
    }

    [Fact]
    public void Pack_registers_mini_game_action_and_fps_cage_script()
    {
        var runtime = new OrcxRuntime().LoadPack(BasePack());
        Assert.True(runtime.HasAction("std.miniGame"));
        Assert.True(runtime.HasMiniGame("fps_cage"));
    }

    [Fact]
    public void Runtime_pack_includes_core_fps_cage_script()
    {
        var root = Path.Combine(Path.GetTempPath(), "orc-minigame-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var service = new OrcxV5ContentService(BasePack(), root);
            var pack = service.BuildRuntimePack();
            try
            {
                var runtime = new OrcxRuntime().LoadPack(pack);
                Assert.True(runtime.HasAction("std.miniGame"));
                Assert.True(runtime.HasMiniGame("fps_cage"));
            }
            finally
            {
                service.CleanupRuntimePack(pack);
            }
        }
        finally
        {
            if (Directory.Exists(root)) { Directory.Delete(root, recursive: true); }
        }
    }

    [Fact]
    public async Task Fps_cage_orcx_runs_headless_and_ai_kills_idle_player()
    {
        var runtime = new OrcxRuntime().LoadPack(BasePack());
        var host = new HeadlessTickHost();
        runtime.MiniGameHost = host;
        var result = await runtime.RunMiniGameAsync("fps_cage", new Dictionary<string, object?>
        {
            ["kind"] = "fps_cage",
            ["loserDamage"] = 20L,
        });
        Assert.True(host.Surface.Draws > 0, "orcx 小游戏应通过宿主表面绘制第一人称画面");
        Assert.Equal(1, result.WinnerSeat);
    }

    [Fact]
    public async Task Fps_cage_orcx_player_can_shoot_straight_ahead_enemy_and_win()
    {
        var runtime = new OrcxRuntime().LoadPack(BasePack());
        var host = new HeadlessTickHost(fire: true);
        runtime.MiniGameHost = host;
        var result = await runtime.RunMiniGameAsync("fps_cage", new Dictionary<string, object?>
        {
            ["kind"] = "fps_cage",
            ["loserDamage"] = 20L,
        });
        Assert.Equal(0, result.WinnerSeat);
        Assert.Equal("enemy_down", result.Reason);
    }

    [Fact]
    public async Task Playing_octagon_cage_uses_host_result_and_damages_loser_hq()
    {
        var options = new OrcxMatchOptions
        {
            RuntimePackDir = BasePack(),
            PlayerDeckCardIds = Enumerable.Repeat("octagon_cage", 4).ToArray(),
            OpponentDeckCardIds = Enumerable.Repeat("octagon_cage", 4).ToArray(),
            OpponentStepSeconds = 0.01,
            Seed = 7,
            ManualOpponent = true,
        };
        using var feed = new OrcxMatchFeed(options);
        var host = new FixedHost(winner: 1);
        feed.MiniGameHost = host;
        string? error = null;
        feed.ErrorRaised += e => error = e;
        await feed.StartAsync();

        var view = feed.CurrentView!;
        var card = view.SelfHand.First(c => c.CardId == "octagon_cage");
        Assert.Equal(20, view.SelfHq!.Health);
        await feed.SubmitAsync(new PlayCard(card.Uid));

        Assert.Null(error);
        Assert.Equal(1, host.Calls);
        Assert.Equal(0, feed.CurrentView!.SelfHq!.Health);
        Assert.Equal("over", feed.CurrentView.Phase);
    }
}
