using Kards.Ui.Contracts;
using Kards.Ui.OrcxBridge;
using Xunit;

namespace Kards.Ui.OrcxBridge.Tests;

public class OrcxGrantEffectTests
{
    private const string UnitSource = """
        using Kards.Core;

        UnitCard.id = "zz_grant_unit";
        UnitCard.name = "贴膜测试单位";
        UnitCard.cost = 0;
        UnitCard.faction = "Soviet";
        UnitCard.rarity = "Standard";
        UnitCard.operationCost = 1;
        UnitCard.attack = 2;
        UnitCard.defense = 2;
        UnitCard.unitTypes = ["infantry"];
        UnitCard.text = "部署：进军。进军时获得 +2/+2。";

        void Deploy()
        {
            Std.GrantEffect(target: self, trigger: "advance", actions: "[{\"op\":\"std.attribute\",\"args\":{\"target\":\"$self\",\"attack\":2,\"defense\":2}}]");
            Std.Advance(target: self);
        }
        """;

    [Fact]
    public async Task Grant_effect_runs_when_granted_trigger_fires()
    {
        var root = Path.Combine(Path.GetTempPath(), "orc-grant-effect-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var service = new OrcxV5ContentService(OrcxV5ContentService.ResolveBasePackRoot(), root);
            var proj = service.CreateProject("zz_grant", "贴膜测试", "0.1.0");
            var cardPath = service.CreateCardInSource(proj.RootPath, "zz_grant_unit");
            service.SaveSourceText(cardPath, UnitSource, allowDraftOnError: false, projectDirHint: proj.RootPath);
            var pack = service.BuildRuntimePack();
            try
            {
                var options = new OrcxMatchOptions
                {
                    RuntimePackDir = pack,
                    PlayerDeckCardIds = Enumerable.Repeat("zz_grant_unit", 4).ToArray(),
                    OpponentDeckCardIds = Enumerable.Repeat("zz_grant_unit", 4).ToArray(),
                    OpponentStepSeconds = 0.01,
                    Seed = 7,
                    ManualOpponent = true,
                };
                using var feed = new OrcxMatchFeed(options);
                string? error = null;
                feed.ErrorRaised += e => error = e;
                await feed.StartAsync();

                var card = feed.CurrentView!.SelfHand.First(c => c.CardId == "zz_grant_unit");
                await feed.SubmitAsync(new PlayCard(card.Uid, 0));
                Assert.Null(error);

                var unit = Assert.Single(feed.CurrentView!.SelfLine);
                Assert.Equal("frontline", unit.Zone);
                Assert.Equal(4, unit.EffectiveAttack);
                Assert.Equal(4, unit.EffectiveDefense);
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
}
