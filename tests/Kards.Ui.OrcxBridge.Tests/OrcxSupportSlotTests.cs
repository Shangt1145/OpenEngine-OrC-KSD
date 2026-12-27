using Kards.Ui.Contracts;
using Kards.Ui.OrcxBridge;
using Xunit;

namespace Kards.Ui.OrcxBridge.Tests;

public class OrcxSupportSlotTests
{
    private const string UnitSource = """
        using Kards.Core;

        UnitCard.id = "zz_slot_unit";
        UnitCard.name = "槽位测试单位";
        UnitCard.cost = 0;
        UnitCard.faction = "Soviet";
        UnitCard.rarity = "Standard";
        UnitCard.operationCost = 1;
        UnitCard.attack = 1;
        UnitCard.defense = 1;
        UnitCard.unitTypes = ["infantry"];
        UnitCard.text = "";

        void Deploy()
        {
        }
        """;

    [Fact]
    public async Task Units_can_deploy_on_both_sides_of_hq()
    {
        var root = Path.Combine(Path.GetTempPath(), "orc-support-slot-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var service = new OrcxV5ContentService(OrcxV5ContentService.ResolveBasePackRoot(), root);
            var proj = service.CreateProject("zz_slots", "槽位测试", "0.1.0");
            var cardPath = service.CreateCardInSource(proj.RootPath, "zz_slot_unit");
            service.SaveSourceText(cardPath, UnitSource, allowDraftOnError: false, projectDirHint: proj.RootPath);
            var pack = service.BuildRuntimePack();
            try
            {
                var options = new OrcxMatchOptions
                {
                    RuntimePackDir = pack,
                    PlayerDeckCardIds = Enumerable.Repeat("zz_slot_unit", 4).ToArray(),
                    OpponentDeckCardIds = Enumerable.Repeat("zz_slot_unit", 4).ToArray(),
                    OpponentStepSeconds = 0.01,
                    Seed = 5,
                    ManualOpponent = true,
                };
                using var feed = new OrcxMatchFeed(options);
                string? error = null;
                feed.ErrorRaised += e => error = e;
                await feed.StartAsync();

                // 第一个单位直接放总部右侧（槽 3），验证不会被迫落到总部左边。
                var hand = feed.CurrentView!.SelfHand.Where(c => c.CardId == "zz_slot_unit").ToList();
                Assert.True(hand.Count >= 4);
                await feed.SubmitAsync(new PlayCard(hand[0].Uid, 3));
                Assert.Null(error);
                var single = Assert.Single(feed.CurrentView!.SelfLine);
                Assert.Equal(3, single.SlotIndex);

                // 再放总部左侧（槽 0）和右侧（槽 4）、左侧（槽 1），视图应按 0/1/3/4 顺序输出。
                await feed.SubmitAsync(new PlayCard(hand[1].Uid, 0));
                Assert.Equal(new[] { 0, 3 }, feed.CurrentView!.SelfLine.Select(c => c.SlotIndex).ToArray());
                await feed.SubmitAsync(new PlayCard(hand[2].Uid, 4));
                Assert.Equal(new[] { 0, 3, 4 }, feed.CurrentView!.SelfLine.Select(c => c.SlotIndex).ToArray());
                await feed.SubmitAsync(new PlayCard(hand[3].Uid, 1));
                Assert.Equal(new[] { 0, 1, 3, 4 }, feed.CurrentView!.SelfLine.Select(c => c.SlotIndex).ToArray());
                Assert.Null(error);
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
