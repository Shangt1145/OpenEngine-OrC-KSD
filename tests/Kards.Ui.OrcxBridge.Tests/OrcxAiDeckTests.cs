using Kards.Ui.OrcxBridge;
using Xunit;

namespace Kards.Ui.OrcxBridge.Tests;

public class OrcxAiDeckTests
{
    private const string UnitSource = """
        using Kards.Core;

        UnitCard.id = "zz_ai_src_unit";
        UnitCard.name = "源定位测试单位";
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

    private static string NewRoot(string tag) => Path.Combine(Path.GetTempPath(), "orc-" + tag + "-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Ai_deck_crud_and_active_resolution()
    {
        var root = NewRoot("ai-deck-test");
        Directory.CreateDirectory(root);
        try
        {
            var service = new OrcxV5ContentService(OrcxV5ContentService.ResolveBasePackRoot(), root);
            var fallback = new[] { "1_infantry_regiment" };

            Assert.Empty(service.ListAiDecks());
            Assert.Equal(fallback, service.ResolveActiveAiDeckCardIds(fallback));

            var first = service.SaveAiDeck("AI 步兵", new[] { "1_infantry_regiment", "2_30_infantry_battalion" });
            Assert.True(File.Exists(first));
            Assert.Single(service.ListAiDecks());
            Assert.Equal("AI 步兵", service.ListAiDecks()[0].Name);

            // 未启用时仍用默认对手牌组
            Assert.Equal(fallback, service.ResolveActiveAiDeckCardIds(fallback));

            service.SetActiveAiDeck(first);
            Assert.Equal(first, service.GetActiveAiDeckFilePath());
            Assert.Equal(new[] { "1_infantry_regiment", "2_30_infantry_battalion" }, service.ResolveActiveAiDeckCardIds(fallback));

            // 启用后删除该 AI 卡组：自动清除激活并回退默认
            service.DeleteAiDeck(first);
            Assert.Empty(service.ListAiDecks());
            Assert.Equal("", service.GetActiveAiDeckFilePath());
            Assert.Equal(fallback, service.ResolveActiveAiDeckCardIds(fallback));
        }
        finally
        {
            if (Directory.Exists(root)) { Directory.Delete(root, recursive: true); }
        }
    }

    [Fact]
    public void Ai_deck_validation_rejects_bad_input()
    {
        var root = NewRoot("ai-deck-validate");
        Directory.CreateDirectory(root);
        try
        {
            var service = new OrcxV5ContentService(OrcxV5ContentService.ResolveBasePackRoot(), root);
            Assert.Throws<InvalidDataException>(() => service.SaveAiDeck("", new[] { "1_infantry_regiment" }));
            Assert.Throws<InvalidDataException>(() => service.SaveAiDeck("空卡组", Array.Empty<string>()));
            Assert.Throws<InvalidDataException>(() => service.SaveAiDeck("未知卡", new[] { "zz_not_a_real_card" }));
            Assert.Throws<UnauthorizedAccessException>(() => service.SetActiveAiDeck(Path.Combine(root, "outside.json")));
            Assert.Throws<UnauthorizedAccessException>(() => service.DeleteAiDeck(Path.Combine(root, "outside.json")));
        }
        finally
        {
            if (Directory.Exists(root)) { Directory.Delete(root, recursive: true); }
        }
    }

    [Fact]
    public void FindCardSource_locates_project_and_official_sources()
    {
        var root = NewRoot("card-source-test");
        Directory.CreateDirectory(root);
        try
        {
            var service = new OrcxV5ContentService(OrcxV5ContentService.ResolveBasePackRoot(), root);

            var official = service.FindCardSource("1_infantry_regiment");
            Assert.NotNull(official);
            Assert.Equal("官方", official!.Origin);
            Assert.True(official.ReadOnly);
            Assert.True(File.Exists(official.FilePath));

            var proj = service.CreateProject("zz_ai_src", "源定位测试", "0.1.0");
            var cardPath = service.CreateCardInSource(proj.RootPath, "zz_ai_src_unit");
            service.SaveSourceText(cardPath, UnitSource, allowDraftOnError: false, projectDirHint: proj.RootPath);

            var found = service.FindCardSource("zz_ai_src_unit");
            Assert.NotNull(found);
            Assert.Equal("工程", found!.Origin);
            Assert.False(found.ReadOnly);
            Assert.Equal(Path.GetFullPath(cardPath), found.FilePath);
            Assert.Equal(Path.GetFullPath(proj.RootPath), found.ProjectDir);

            Assert.Null(service.FindCardSource("zz_missing_card_id"));
        }
        finally
        {
            if (Directory.Exists(root)) { Directory.Delete(root, recursive: true); }
        }
    }
}
