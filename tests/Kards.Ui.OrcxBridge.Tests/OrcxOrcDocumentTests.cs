using System.Text.Json.Nodes;
using Kards.Ui.OrcxBridge;
using Xunit;

namespace Kards.Ui.OrcxBridge.Tests;

public class OrcxOrcDocumentTests
{
    private static (OrcxV5ContentService Service, string Root) MakeService()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "test-orc-doc", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var service = new OrcxV5ContentService(OrcxV5ContentService.ResolveBasePackRoot(), Path.Combine(root, "ws"));
        return (service, root);
    }

    private const string OrcSource = """
        using Kards.Core;

        // 顶部注释应保留
        UnitCard.id = "zz_orc_unit";
        UnitCard.name = "旧名字";
        UnitCard.faction = "Soviet";
        UnitCard.rarity = "Standard";
        UnitCard.cost = 2;
        UnitCard.operationCost = 1;
        UnitCard.attack = 2;
        UnitCard.defense = 3;
        UnitCard.unitTypes = ["infantry"];
        UnitCard.keywords = [ { guard }, { heavyArmor: 1 } ];
        UnitCard.text = "旧文本";

        // 部署方法注释应保留
        void Deploy()
        {
            Std.Damage(target: enemyHq, amount: 2);
        }
        """;

    [Fact]
    public void Parse_ReadsHeadKeywordsAndMethods()
    {
        var doc = OrcxOrcDocument.Parse(OrcSource);
        Assert.False(doc.HasSyntaxErrors);
        Assert.Equal("unit", doc.CardType);
        Assert.Equal("旧名字", doc.GetHeadText("name"));
        Assert.Equal(2, doc.GetHeadInt("cost"));
        Assert.Equal(new[] { "infantry" }, doc.GetUnitTypes());
        Assert.Equal(new[] { "guard", "heavyArmor1" }, doc.GetKeywords());
        var method = Assert.Single(doc.Methods);
        Assert.Equal("deploy", method.Trigger);
        Assert.Contains("Std.Damage", doc.GetEffectBody(0));
    }

    [Fact]
    public void PartialWriteback_PreservesCommentsAndCompiles()
    {
        var (service, root) = MakeService();
        try
        {
            var doc = OrcxOrcDocument.Parse(OrcSource);
            doc.SetHeadText("name", "新名字");
            doc.SetHeadInt("cost", 3);
            doc.SetKeywords(new[] { "guard", "heavyArmor1", "intel2" });
            doc.SetEffectBody(0, "Std.Damage(target: enemyHq, amount: 5);");
            var text = doc.ToSource();

            Assert.Contains("// 顶部注释应保留", text, StringComparison.Ordinal);
            Assert.Contains("// 部署方法注释应保留", text, StringComparison.Ordinal);
            Assert.Contains("UnitCard.name = \"新名字\";", text, StringComparison.Ordinal);
            Assert.Contains("UnitCard.cost = 3;", text, StringComparison.Ordinal);
            Assert.Contains("{ heavyArmor: 1 }", text, StringComparison.Ordinal);
            Assert.Contains("{ intel: 2 }", text, StringComparison.Ordinal);

            var compiled = service.CompileOrcSource(text);
            Assert.True(compiled.Ok, string.Join(" | ", compiled.Diagnostics.Select(d => d.Message)));
            Assert.Equal("新名字", compiled.Card!.Head.Name);
            Assert.Equal(3, compiled.Card.Head.Cost);
            Assert.Equal(new[] { "guard", "heavyArmor1", "intel2" }, compiled.Card.Head.Keywords);
            Assert.Equal("$enemyHq", compiled.Document!.GetEffectSteps(0)![0]!["args"]!["target"]?.ToString());
            Assert.Equal(5, compiled.Document.GetEffectSteps(0)![0]!["args"]!["amount"]!.GetValue<int>());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void SetEffectFromJson_WritesOncePerTurnAndSimpleIf()
    {
        var (service, root) = MakeService();
        try
        {
            var doc = OrcxOrcDocument.Parse(OrcSource);
            var effect = new JsonObject
            {
                ["on"] = "deploy",
                ["oncePerTurn"] = true,
                ["steps"] = new JsonArray(new JsonObject
                {
                    ["op"] = "std.draw",
                    ["args"] = new JsonObject { ["seat"] = "$ownerSeat", ["count"] = 1 },
                    ["if"] = new JsonObject { ["lhs"] = "$self.lineIndex", ["op"] = ">=", ["rhs"] = 0 },
                }),
            };
            Assert.True(doc.SetEffectFromJson(0, effect, out var diagnostics));
            Assert.DoesNotContain(diagnostics, d => d.Severity == "error");
            var text = doc.ToSource();
            Assert.Contains("[OncePerTurn]", text, StringComparison.Ordinal);
            Assert.Contains("Std.Draw(", text, StringComparison.Ordinal);
            Assert.Contains("if (\"$self.lineIndex\" >= 0)", text, StringComparison.Ordinal);
            Assert.Contains("// 部署方法注释应保留", text, StringComparison.Ordinal);

            var compiled = service.CompileOrcSource(text);
            Assert.True(compiled.Ok, string.Join(" | ", compiled.Diagnostics.Select(d => d.Message)));
            var effectJson = compiled.Document!.GetEffectJson(0)!;
            Assert.True(effectJson["oncePerTurn"]!.GetValue<bool>());
            var step = effectJson["steps"]![0]!;
            Assert.Equal("std.draw", step["op"]?.ToString());
            Assert.Equal(1, step["args"]!["count"]!.GetValue<int>());
            Assert.Equal("$self.lineIndex", step["if"]!["lhs"]?.ToString());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void JsonToOrc_ConvertsLegacyBodyOncePerTurnAndKeywords()
    {
        var (service, root) = MakeService();
        try
        {
            var proj = service.CreateProject("orc_convert", "转换测试", "0.1.0");
            var json = """
            {
              "format": "orcard/1",
              "head": {
                "id": "zz_convert", "name": "旧卡", "type": "unit", "unitTypes": ["infantry"],
                "cost": 2, "opCost": 1, "attack": 2, "defense": 3, "faction": "Germany",
                "rarity": "Standard", "keywords": ["guard", "heavyArmor1"], "text": "部署：造成 2 点伤害。"
              },
              "effect": [
                { "on": "deploy", "oncePerTurn": true, "body": "造成伤害(对谁: $enemyHq, 多少: 2)" }
              ]
            }
            """;
            var orc = service.ConvertJsonToOrcSource(json, out var diagnostics, proj.RootPath);
            Assert.DoesNotContain(diagnostics, d => d.Severity == "error");
            Assert.Contains("UnitCard.keywords = [ { guard }, { heavyArmor: 1 } ];", orc, StringComparison.Ordinal);
            Assert.Contains("[OncePerTurn]", orc, StringComparison.Ordinal);
            Assert.Contains("Std.Damage(target: enemyHq, amount: 2);", orc, StringComparison.Ordinal);
            var compiled = service.CompileOrcSource(orc, proj.RootPath);
            Assert.True(compiled.Ok, string.Join(" | ", compiled.Diagnostics.Select(d => d.Message)));
            Assert.Equal("zz_convert", compiled.Card!.Head.Id);
            Assert.Equal(new[] { "guard", "heavyArmor1" }, compiled.Card.Head.Keywords);
            Assert.Equal(2, compiled.Document!.GetEffectSteps(0)![0]!["args"]!["amount"]!.GetValue<int>());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void JsonToOrc_ReportsUnrepresentableFieldsAndComplexIf()
    {
        var (service, root) = MakeService();
        try
        {
            var proj = service.CreateProject("orc_unrep", "不可表示", "0.1.0");
            var json = """
            {
              "format": "orcard/1",
              "customRoot": 1,
              "head": { "id": "zz_unrep", "name": "复杂", "type": "order", "cost": 1, "faction": "Germany", "rarity": "Standard" },
              "effect": {
                "on": "order",
                "if": { "all": [ { "lhs": "$self.lineIndex", "op": ">=", "rhs": 0 } ] },
                "steps": [ { "op": "std.draw", "args": { "seat": "$ownerSeat", "count": 1 } } ]
              }
            }
            """;
            service.ConvertJsonToOrcSource(json, out var diagnostics, proj.RootPath);
            Assert.Contains(diagnostics, d => d.Severity == "error" && d.Code == "orc-unrepresentable" && d.Message.Contains("customRoot", StringComparison.Ordinal));
            Assert.Contains(diagnostics, d => d.Severity == "error" && d.Message.Contains("复杂 if", StringComparison.Ordinal));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void ValidateSourceTextDetailed_HandlesOrcErrorsAndUnknownKeywordWarning()
    {
        var (service, root) = MakeService();
        try
        {
            var proj = service.CreateProject("orc_diag", "诊断测试", "0.1.0");
            var path = service.CreateCardInSource(proj.RootPath, "zz_diag");
            var warningSource = OrcSource
                .Replace("zz_orc_unit", "zz_diag", StringComparison.Ordinal)
                .Replace("{ guard }", "{ notRegistered: 1 }, { guard }", StringComparison.Ordinal);
            var diagnostics = service.ValidateSourceTextDetailed(path, warningSource, proj.RootPath);
            Assert.Contains(diagnostics, d => d.Severity == "warning" && d.Code == "unknown-keyword" && d.Message.Contains("notRegistered", StringComparison.Ordinal));

            var badSource = warningSource.Replace("Std.Damage(target: enemyHq, amount: 2);", "NoSuchAction(amount: 1);", StringComparison.Ordinal);
            var badDiagnostics = service.ValidateSourceTextDetailed(path, badSource, proj.RootPath);
            Assert.Contains(badDiagnostics, d => d.Severity == "error" && d.Code == "unknown-action" && d.Line > 0);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void BindProjection_MapsBindKeyToArgPinAndCompilesIdentically()
    {
        var effect = new JsonObject
        {
            ["on"] = "deploy",
            ["steps"] = new JsonArray(new JsonObject
            {
                ["op"] = "std.damage",
                ["bind"] = new JsonObject { ["t"] = "$select(side=any;type=unit;count=1;pick=player)" },
                ["args"] = new JsonObject { ["target"] = "$v:t", ["amount"] = 1 },
            }),
        };
        var graph = OrcxEffectGraphCompiler.FromEffect(effect);
        var projection = Assert.Single(OrcxEffectGraphCompiler.GetBindProjections(graph));
        Assert.Equal("t", projection.BindKey);
        Assert.Equal("target", projection.ArgKey);
        var projected = OrcxEffectGraphCompiler.ProjectBindEdgesToArgPins(graph);
        Assert.Equal("target", Assert.Single(projected.Edges).ToPort);
        Assert.Equal(
            OrcxEffectGraphCompiler.Compile(graph).Steps.ToJsonString(),
            OrcxEffectGraphCompiler.Compile(projected).Steps.ToJsonString());
    }

    [Fact]
    public void TolerantGraph_WorksWithoutWholeCardCompiling()
    {
        var (service, root) = MakeService();
        try
        {
            var brokenHead = OrcSource.Replace("UnitCard.cost = 2;", "UnitCard.cost = \"bad\";", StringComparison.Ordinal);
            Assert.False(service.CompileOrcSource(brokenHead).Ok);

            var doc = OrcxOrcDocument.Parse(brokenHead);
            var tolerant = doc.ToTolerantDiyDocument();
            Assert.Single(tolerant.GetEffects());
            var graph = doc.GetEffectGraphTolerant(0, service.GetActionCatalog());
            Assert.True(graph.IsRepresentable, graph.UnrepresentableReason);
            Assert.Equal("deploy", graph.On);
            Assert.Contains(graph.Nodes, n => n.Kind == "action" && n.Op == "std.damage");

            // 没有方法体的 Orc 源码也能直接拿到空图，后续节点图应用会自动补出 Deploy 方法。
            var bare = OrcxOrcDocument.Parse("using Kards.Core;\nUnitCard.id = \"zz_bare\";\n");
            Assert.Equal(0, bare.EffectCount);
            var emptyGraph = bare.GetEffectGraphTolerant(0, service.GetActionCatalog());
            Assert.True(emptyGraph.IsRepresentable);
            Assert.Empty(emptyGraph.Nodes);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void CardTemplates_AllCompileAndNewCardUsesUnitMaster()
    {
        var (service, root) = MakeService();
        try
        {
            var templates = service.ListCardTemplates();
            Assert.Equal(3, templates.Count);
            foreach (var template in templates)
            {
                var source = service.BuildCardTemplateSource("zz_tpl_" + template.Key, template.Key);
                Assert.True(OrcxOrcDocument.IsOrcSource(source));
                var compiled = service.CompileOrcSource(source);
                Assert.True(compiled.Ok, string.Join("；", compiled.Diagnostics.Select(d => d.Message)));
                Assert.Equal(template.Key, compiled.Card!.Head.Type);
                Assert.NotEmpty(compiled.Card.Effects);
            }

            var path = service.CreateCardInSource(root, "zz_tpl_default");
            var starter = File.ReadAllText(path);
            Assert.True(OrcxOrcDocument.IsOrcSource(starter));
            Assert.Contains("UnitCard.id = \"zz_tpl_default\";", starter, StringComparison.Ordinal);
            Assert.Contains("单位卡母版", starter, StringComparison.Ordinal);
            Assert.True(service.CompileOrcSource(starter).Ok);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void CreateCardInSource_DefaultsToOrcAndCopyCardSupportsOrc()
    {
        var (service, root) = MakeService();
        try
        {
            var proj = service.CreateProject("orc_copy", "复制测试", "0.1.0");
            var srcPath = service.CreateCardInSource(proj.RootPath, "zz_orc_src");
            var starter = File.ReadAllText(srcPath);
            Assert.True(OrcxOrcDocument.IsOrcSource(starter));
            Assert.True(service.CompileOrcSource(starter, proj.RootPath).Ok);

            File.WriteAllText(srcPath, OrcSource.Replace("zz_orc_unit", "zz_orc_src", StringComparison.Ordinal));
            var copyPath = service.CopyCardToProject(srcPath, proj.RootPath, "zz_orc_copy", copyArt: false);
            var copied = File.ReadAllText(copyPath);
            Assert.True(OrcxOrcDocument.IsOrcSource(copied));
            Assert.Contains("UnitCard.id = \"zz_orc_copy\";", copied, StringComparison.Ordinal);
            Assert.Contains("// 顶部注释应保留", copied, StringComparison.Ordinal);
            Assert.True(service.CompileOrcSource(copied, proj.RootPath).Ok);
        }
        finally { Directory.Delete(root, true); }
    }
}
