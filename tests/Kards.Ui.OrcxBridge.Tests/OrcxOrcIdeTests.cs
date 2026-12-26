using System.Text.Json.Nodes;
using Kards.Ui.OrcxBridge;
using Xunit;

namespace Kards.Ui.OrcxBridge.Tests;

public class OrcxOrcIdeTests
{
    private static readonly IReadOnlyList<OrcxActionInfo> Actions = new[]
    {
        new OrcxActionInfo("std.damage", "造成伤害", "kards.core", new[]
        {
            new OrcxActionPinInfo("target", "对谁", "entity", true),
            new OrcxActionPinInfo("amount", "多少", "number", true),
        }),
        new OrcxActionInfo("std.draw", "抽牌", "kards.core", new[]
        {
            new OrcxActionPinInfo("seat", "谁", "entity", true),
            new OrcxActionPinInfo("count", "几张", "number", true),
        }),
    };

    [Fact]
    public void Tokenize_MarksOrcSourceTokens()
    {
        const string source = """
            using Kards.Core;

            // 注释
            UnitCard.id = "zz_ide";
            UnitCard.keywords = [ { heavyArmor: 1 } ];
            [OncePerTurn]
            void Deploy()
            {
                Std.Damage(target: ownerHq, amount: 2);
            }
            """;
        var tokens = OrcxOrcIde.Tokenize(source, true, Actions);
        string Text(OrcxSyntaxToken t) => source.Substring(t.Start, t.Length);
        Assert.Contains(tokens, t => t.Kind == "Comment" && Text(t) == "// 注释");
        Assert.Contains(tokens, t => t.Kind == "CardType" && Text(t) == "UnitCard");
        Assert.Contains(tokens, t => t.Kind == "Property" && Text(t) == "id");
        Assert.Contains(tokens, t => t.Kind == "String" && Text(t) == "\"zz_ide\"");
        Assert.Contains(tokens, t => t.Kind == "Keyword" && Text(t) == "heavyArmor");
        Assert.Contains(tokens, t => t.Kind == "Attribute" && Text(t) == "OncePerTurn");
        Assert.Contains(tokens, t => t.Kind == "Action" && Text(t) == "Std");
        Assert.Contains(tokens, t => t.Kind == "Action" && Text(t) == "Damage");
        Assert.Contains(tokens, t => t.Kind == "Builtin" && Text(t) == "ownerHq");
        Assert.Contains(tokens, t => t.Kind == "Number" && Text(t) == "2");
        Assert.Contains(tokens, t => t.Kind == "Number" && Text(t) == "1");
    }

    [Fact]
    public void Tokenize_SupportsJsonAndOrcx()
    {
        const string json = "{\"head\":{\"id\":\"zz\"},\"cost\":2}";
        var jsonTokens = OrcxOrcIde.Tokenize(json, false);
        Assert.Contains(jsonTokens, t => t.Kind == "Property" && json.Substring(t.Start, t.Length) == "\"head\"");
        Assert.Contains(jsonTokens, t => t.Kind == "String" && json.Substring(t.Start, t.Length) == "\"zz\"");
        Assert.Contains(jsonTokens, t => t.Kind == "Number" && json.Substring(t.Start, t.Length) == "2");

        const string orcx = "mod.AddKeyword(\"bleed\");\nvar x = 1;";
        var orcxTokens = OrcxOrcIde.Tokenize(orcx, false);
        Assert.Contains(orcxTokens, t => t.Kind == "String" && orcx.Substring(t.Start, t.Length) == "\"bleed\"");
        Assert.Contains(orcxTokens, t => t.Kind == "Keyword" && orcx.Substring(t.Start, t.Length) == "var");
    }

    [Fact]
    public void Completions_DotKeywordsActionsAndAttributes()
    {
        const string dotSource = "using Kards.Core;\n\nUnitCard.";
        var dot = OrcxOrcIde.GetCompletions(dotSource, dotSource.Length, true, Actions);
        var name = Assert.Single(dot, i => i.Label == "name");
        Assert.Equal(dotSource.Length, name.ReplaceStart);
        Assert.Equal(0, name.ReplaceLength);
        Assert.Equal("name = \"\";", OrcxOrcIde.ExpandSnippet(name.InsertText).Text);
        Assert.Contains(dot, i => i.Label == "keywords");

        const string filterSource = "using Kards.Core;\n\nUnitCard.na";
        var filtered = OrcxOrcIde.GetCompletions(filterSource, filterSource.Length, true, Actions);
        Assert.Contains(filtered, i => i.Label == "name");
        Assert.DoesNotContain(filtered, i => i.Label == "cost");

        const string kwSource = "using Kards.Core;\n\nUnitCard.keywords = [ { he";
        var kw = OrcxOrcIde.GetCompletions(kwSource, kwSource.Length, true, Actions);
        var heavy = Assert.Single(kw, i => i.Label == "heavyArmor");
        Assert.Equal("heavyArmor: 1 }", OrcxOrcIde.ExpandSnippet(heavy.InsertText).Text);

        const string actionSource = "void Deploy()\n{\n    Std.Da";
        var action = OrcxOrcIde.GetCompletions(actionSource, actionSource.Length, true, Actions);
        var damage = Assert.Single(action, i => i.Label == "Damage");
        var expanded = OrcxOrcIde.ExpandSnippet(damage.InsertText);
        Assert.Equal("Damage(target: self, amount: 1);", expanded.Text);
        Assert.Equal(2, expanded.Placeholders.Count);

        var attr = OrcxOrcIde.GetCompletions("[Once", 5, true, Actions);
        Assert.Contains(attr, i => i.Label == "OncePerTurn");

        var orcx = OrcxOrcIde.GetCompletions("", 0, false, Actions);
        Assert.Contains(orcx, i => i.Label == "mod.AddKeyword");
        Assert.Contains(orcx, i => i.Label == "mod.AddAction");
    }

    [Fact]
    public void ExpandSnippet_PreservesOrderAndDefaults()
    {
        var result = OrcxOrcIde.ExpandSnippet("Std.Damage(target: $1{enemyHq}, amount: $2{2});");
        Assert.Equal("Std.Damage(target: enemyHq, amount: 2);", result.Text);
        Assert.Equal(2, result.Placeholders.Count);
        Assert.Equal("enemyHq", result.Text.Substring(result.Placeholders[0].Offset, result.Placeholders[0].Length));
        Assert.Equal("2", result.Text.Substring(result.Placeholders[1].Offset, result.Placeholders[1].Length));
        Assert.Equal(19, result.Placeholders[0].Offset);
        Assert.Equal(36, result.Placeholders[1].Offset);
    }

    [Fact]
    public void GetCardPool_PopulatesOptionalFieldsForOfficialAndOrcDiy()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "test-ide-pool", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var service = new OrcxV5ContentService(OrcxV5ContentService.ResolveBasePackRoot(), Path.Combine(root, "ws"));
            var pool = service.GetCardPool();
            var official = pool.First(c => c.CardId == "1005th_rifles");
            Assert.Equal("infantry", official.UnitType);
            Assert.Equal(1, official.OperationCost);
            Assert.Contains("ambush", official.Keywords!);
            Assert.Equal("Standard", official.Rarity);

            var proj = service.CreateProject("pool_fields", "卡池字段", "0.1.0");
            var cardPath = service.CreateCardInSource(proj.RootPath, "zz_pool_orc");
            var orc = """
                using Kards.Core;

                UnitCard.id = "zz_pool_orc";
                UnitCard.name = "卡池字段测试";
                UnitCard.faction = "Soviet";
                UnitCard.rarity = "Elite";
                UnitCard.cost = 3;
                UnitCard.operationCost = 2;
                UnitCard.attack = 2;
                UnitCard.defense = 4;
                UnitCard.unitTypes = ["tank"];
                UnitCard.keywords = [ { guard }, { heavyArmor: 1 } ];
                UnitCard.text = "测试";
                """;
            File.WriteAllText(cardPath, orc);
            var diy = service.GetCardPool().First(c => c.CardId == "zz_pool_orc");
            Assert.Equal("tank", diy.UnitType);
            Assert.Equal(2, diy.OperationCost);
            Assert.Equal(new[] { "guard", "heavyArmor1" }, diy.Keywords);
            Assert.Equal("Elite", diy.Rarity);
        }
        finally { Directory.Delete(root, true); }
    }
}
