using Kards.Ui.OrcxBridge;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Kards.Ui.OrcxBridge.Tests;

public class OrcxMobileHostApiTests
{
    private const string DiyCard = """
        using Kards.Core;

        UnitCard.id = "zz_mobile_host_test";
        UnitCard.name = "手机宿主测试单位";
        UnitCard.nameEn = "MOBILE HOST TEST UNIT";
        UnitCard.faction = "Germany";
        UnitCard.rarity = "Standard";
        UnitCard.cost = 1;
        UnitCard.operationCost = 0;
        UnitCard.attack = 2;
        UnitCard.defense = 2;
        UnitCard.unitTypes = ["infantry"];
        UnitCard.keywords = [];
        UnitCard.text = "部署：对敌方总部造成 2 点伤害。";
        UnitCard.set = "UserDiy";

        void Deploy()
        {
            Std.Damage(target: enemyHq, amount: 2);
        }
        """;

    private static OrcxV5ContentService NewService(out string root)
    {
        root = Path.Combine(Path.GetTempPath(), "orc-mobile-host-" + Guid.NewGuid().ToString("N"));
        return OrcxMobileBootstrap.CreateService(Path.Combine(root, "app-data"), OrcxV5ContentService.ResolveBasePackRoot());
    }

    [Fact]
    public async Task Diy_card_save_list_pool_and_runtime_pack_include_it()
    {
        var root = "";
        try
        {
            await Task.Run(() =>
            {
                var service = NewService(out root);
                var api = new OrcxMobileHostApi(service);

                var saved = JsonNode.Parse(api.SaveDiyCard("zz_mobile_host_test", DiyCard, ""))!;
                Assert.True(saved["ok"]!.GetValue<bool>(), saved.ToJsonString());

                var list = JsonNode.Parse(api.ListDiyCards())!;
                Assert.True(list["ok"]!.GetValue<bool>());
                Assert.Contains(list["cards"]!.AsArray(), c => c?["id"]?.GetValue<string>() == "zz_mobile_host_test");

                var pool = JsonNode.Parse(api.GetCardPool())!;
                Assert.Contains(pool["cards"]!.AsArray(), c => c?["cardId"]?.GetValue<string>() == "zz_mobile_host_test");

                var pack = service.BuildRuntimePack();
                try
                {
                    var cardsJson = File.ReadAllText(Path.Combine(pack, "data", "cards.json"));
                    Assert.Contains("zz_mobile_host_test", cardsJson);
                }
                finally
                {
                    service.CleanupRuntimePack(pack);
                }

                var deleted = JsonNode.Parse(api.DeleteDiyCard("zz_mobile_host_test"))!;
                Assert.True(deleted["ok"]!.GetValue<bool>());
                Assert.DoesNotContain("zz_mobile_host_test", api.ListDiyCards());
            });
        }
        finally
        {
            if (root.Length > 0 && Directory.Exists(root)) { Directory.Delete(root, recursive: true); }
        }
    }

    [Fact]
    public async Task Mobile_host_can_start_play_card_end_turn_and_tick_ai()
    {
        var root = "";
        try
        {
            await Task.Run(() =>
            {
                var service = NewService(out root);
                var api = new OrcxMobileHostApi(service);
                Assert.True(JsonNode.Parse(api.SaveDiyCard("zz_mobile_host_test", DiyCard, ""))!["ok"]!.GetValue<bool>());

                var start = JsonNode.Parse(api.StartMatch("[\"zz_mobile_host_test\",\"1_infantry_regiment\"]", null))!;
                Assert.True(start["ok"]!.GetValue<bool>(), start.ToJsonString());
                Assert.NotNull(start["view"]);
                Assert.Equal("self", start["view"]!["activePlayerSide"]!.GetValue<string>());
                Assert.NotEmpty(start["view"]!["selfHand"]!.AsArray());

                var playable = start["actions"]?["playableUids"]?.AsArray();
                Assert.NotNull(playable);
                Assert.NotEmpty(playable!);
                var uid = playable![0]!.GetValue<string>();
                var cmd = JsonSerializer.Serialize(new { type = "play", uid });
                var after = JsonNode.Parse(api.MatchCommand(cmd))!;
                for (var i = 0; i < 80 && after["busy"]?.GetValue<bool>() == true; i++)
                {
                    Thread.Sleep(50);
                    after = JsonNode.Parse(api.MatchState())!;
                }
                Assert.Null(after["error"]?.GetValue<string>());
                Assert.Null(after["rejection"]?.GetValue<string>());
                Assert.Single(after["view"]!["selfLine"]!.AsArray());

                var end = JsonNode.Parse(api.MatchCommand(JsonSerializer.Serialize(new { type = "end" })))!;
                for (var i = 0; i < 120; i++)
                {
                    Thread.Sleep(30);
                    var tick = JsonNode.Parse(api.MatchTick(0.25))!;
                    if (i > 6 && tick["view"]!["activePlayerSide"]?.GetValue<string>() == "self" && tick["busy"]?.GetValue<bool>() == false)
                    {
                        break;
                    }
                }
                var state = JsonNode.Parse(api.MatchState())!;
                Assert.Null(state["error"]?.GetValue<string>());
                Assert.Equal("self", state["view"]!["activePlayerSide"]!.GetValue<string>());
                Assert.True(state["view"]!["turn"]!.GetValue<int>() >= 2);

                var disposed = JsonNode.Parse(api.MatchDispose())!;
                Assert.True(disposed["ok"]!.GetValue<bool>());
            });
        }
        finally
        {
            if (root.Length > 0 && Directory.Exists(root)) { Directory.Delete(root, recursive: true); }
        }
    }

    [Fact]
    public async Task Mobile_host_graph_roundtrip_edit_compile_and_apply_to_orc()
    {
        var root = "";
        try
        {
            await Task.Run(() =>
            {
                var service = NewService(out root);
                var api = new OrcxMobileHostApi(service);

                var toGraph = JsonNode.Parse(api.OrcToGraph(DiyCard))!;
                Assert.True(toGraph["ok"]!.GetValue<bool>(), toGraph.ToJsonString());
                Assert.True(toGraph["representable"]!.GetValue<bool>(), toGraph.ToJsonString());
                Assert.NotEmpty(toGraph["graph"]!["nodes"]!.AsArray());

                var graphJson = toGraph["graph"]!.ToJsonString();
                var compiled = JsonNode.Parse(api.CompileGraph(graphJson))!;
                Assert.True(compiled["ok"]!.GetValue<bool>(), compiled.ToJsonString());
                Assert.Contains("造成伤害", compiled["preview"]!.GetValue<string>());
                Assert.Contains("enemyHq", compiled["preview"]!.GetValue<string>());

                // 在节点图上把 amount 从 2 改成 3，再编译并写回 Orc 源码
                var graph = JsonNode.Parse(graphJson)!.AsObject();
                var action = graph["nodes"]!.AsArray()
                    .First(n => n?["kind"]?.GetValue<string>() == "action" && n?["op"]?.GetValue<string>() == "std.damage")!;
                action["args"]!["amount"] = "3";
                var editedJson = graph.ToJsonString();
                var edited = JsonNode.Parse(api.CompileGraph(editedJson))!;
                Assert.True(edited["ok"]!.GetValue<bool>(), edited.ToJsonString());
                Assert.Contains("3", edited["preview"]!.GetValue<string>());
                Assert.DoesNotContain("多少: 2", edited["preview"]!.GetValue<string>());

                var applied = JsonNode.Parse(api.ApplyGraphToOrc(DiyCard, editedJson))!;
                Assert.True(applied["ok"]!.GetValue<bool>(), applied.ToJsonString());
                var source = applied["source"]!.GetValue<string>();
                Assert.Contains("Std.Damage", source);
                Assert.Contains("3", source);

                var check = JsonNode.Parse(api.ValidateOrc(source))!;
                Assert.True(check["ok"]!.GetValue<bool>(), check.ToJsonString());
            });
        }
        finally
        {
            if (root.Length > 0 && Directory.Exists(root)) { Directory.Delete(root, recursive: true); }
        }
    }

    [Fact]
    public async Task Simple_form_card_with_empty_effect_is_saved_and_visible_in_pool()
    {
        var root = "";
        try
        {
            await Task.Run(() =>
            {
                var service = NewService(out root);
                var api = new OrcxMobileHostApi(service);
                const string source = """
                    using Kards.Core;
                    using Kards.Core.Keywords;

                    UnitCard.id = "zz_mobile_simple_form";
                    UnitCard.name = "简易表单单位";
                    UnitCard.cost = 2;
                    UnitCard.faction = "Soviet";
                    UnitCard.rarity = "Standard";
                    UnitCard.set = "DIY";
                    UnitCard.operationCost = 1;
                    UnitCard.attack = 3;
                    UnitCard.defense = 4;
                    UnitCard.unitTypes = ["infantry"];
                    UnitCard.text = "简易表单卡";

                    void Deploy()
                    {
                        
                    }
                    """;
                var saved = JsonNode.Parse(api.SaveDiyCard("zz_mobile_simple_form", source, ""))!;
                Assert.True(saved["ok"]!.GetValue<bool>(), saved.ToJsonString());

                var pool = JsonNode.Parse(api.GetCardPool())!;
                var card = pool["cards"]!.AsArray().FirstOrDefault(c => c?["cardId"]?.GetValue<string>() == "zz_mobile_simple_form");
                Assert.NotNull(card);
                Assert.Equal("简易表单单位", card!["name"]!.GetValue<string>());
                Assert.Equal("unit", card["type"]!.GetValue<string>());
                Assert.Equal("infantry", card["unitType"]?.GetValue<string>());
                Assert.Equal(1, card["operationCost"]?.GetValue<int>());
                Assert.Equal(3, card["attack"]?.GetValue<int>());
                Assert.Equal(4, card["defense"]?.GetValue<int>());
                Assert.Equal("简易表单卡", card["text"]!.GetValue<string>());
            });
        }
        finally
        {
            if (root.Length > 0 && Directory.Exists(root)) { Directory.Delete(root, recursive: true); }
        }
    }

    [Fact]
    public async Task Mobile_host_decks_and_triggers_and_catalog()
    {
        var root = "";
        try
        {
            await Task.Run(() =>
            {
                var service = NewService(out root);
                var api = new OrcxMobileHostApi(service);

                var saved = JsonNode.Parse(api.SaveDeck("手机测试牌组", "[\"1_infantry_regiment\",\"1_infantry_regiment\"]"))!;
                Assert.True(saved["ok"]!.GetValue<bool>(), saved.ToJsonString());
                var decks = JsonNode.Parse(api.GetDecks())!;
                Assert.True(decks["ok"]!.GetValue<bool>());
                Assert.Contains(decks["decks"]!.AsArray(), d => d?["name"]?.GetValue<string>() == "手机测试牌组");

                var catalog = JsonNode.Parse(api.GetActionCatalog())!;
                Assert.True(catalog["ok"]!.GetValue<bool>());
                Assert.Contains(catalog["actions"]!.AsArray(), a => a?["op"]?.GetValue<string>() == "std.damage");

                var triggers = JsonNode.Parse(api.GetTriggers())!;
                Assert.True(triggers["ok"]!.GetValue<bool>());
                Assert.NotEmpty(triggers["triggers"]!.AsArray());
            });
        }
        finally
        {
            if (root.Length > 0 && Directory.Exists(root)) { Directory.Delete(root, recursive: true); }
        }
    }
}
