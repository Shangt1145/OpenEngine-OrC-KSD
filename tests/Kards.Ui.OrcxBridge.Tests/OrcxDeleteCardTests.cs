using Kards.Ui.OrcxBridge;
using Xunit;

namespace Kards.Ui.OrcxBridge.Tests;

public class OrcxDeleteCardTests
{
    private const string UnitSource = """
        using Kards.Core;

        UnitCard.id = "zz_del_unit";
        UnitCard.name = "删除测试单位";
        UnitCard.cost = 1;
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
    public void Deleting_card_removes_source_art_and_pool_entry()
    {
        var root = Path.Combine(Path.GetTempPath(), "orc-delete-card-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var service = new OrcxV5ContentService(OrcxV5ContentService.ResolveBasePackRoot(), root);
            var proj = service.CreateProject("zz_del", "删除测试", "0.1.0");
            var cardPath = service.CreateCardInSource(proj.RootPath, "zz_del_unit");
            service.SaveSourceText(cardPath, UnitSource, allowDraftOnError: false, projectDirHint: proj.RootPath);
            var artPath = service.SaveCardArtPng(proj.RootPath, "zz_del_unit", new byte[] { 0x89, 0x50, 0x4E, 0x47 });
            Assert.True(File.Exists(cardPath));
            Assert.True(File.Exists(artPath));
            Assert.Contains(service.GetCardPool(), c => c.CardId == "zz_del_unit");

            service.DeleteSourceFile(cardPath);

            Assert.False(File.Exists(cardPath));
            Assert.False(File.Exists(artPath));
            Assert.DoesNotContain(service.GetCardPool(), c => c.CardId == "zz_del_unit");
        }
        finally
        {
            if (Directory.Exists(root)) { Directory.Delete(root, recursive: true); }
        }
    }
}
