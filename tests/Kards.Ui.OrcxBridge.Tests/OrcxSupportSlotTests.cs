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

                var hand = feed.CurrentView!.SelfHand.Where(c => c.CardId == "zz_slot_unit").ToList();
                Assert.True(hand.Count >= 4);
                async Task Insert(int n,int gap,params int[] order)
                {
                    await feed.SubmitAsync(new PlayCard(hand[n].Uid,gap));
                    Assert.Null(error);
                    var view=feed.CurrentView!;
                    var row=view.SelfLine.Append(view.SelfHq!).OrderBy(c=>c.SlotIndex).ToArray();
                    Assert.Equal(Enumerable.Range(0,order.Length),row.Select(c=>c.SlotIndex));
                    Assert.Equal(order.Select(i=>i<0 ? view.SelfHq!.Uid : hand[i].Uid),row.Select(c=>c.Uid));
                }
                await Insert(0,1,-1,0);
                await Insert(1,0,1,-1,0);
                await Insert(2,2,1,-1,2,0);
                await Insert(3,1,1,3,-1,2,0);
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
