using System.Text.Json.Nodes;
using Kards.Ui.OrcxBridge;
using Xunit;

namespace Kards.Ui.OrcxBridge.Tests;

public class OrcxEffectGraphTests
{
    private static readonly Lazy<IReadOnlyList<OrcxActionInfo>> LazyCatalog = new(() =>
    {
        var basePack = OrcxV5ContentService.ResolveBasePackRoot();
        var workspace = Path.Combine(AppContext.BaseDirectory, "test-workspace");
        var service = new OrcxV5ContentService(basePack, workspace);
        return service.GetActionCatalog();
    });

    private static IReadOnlyList<OrcxActionInfo> Catalog => LazyCatalog.Value;

    [Fact]
    public void BodyEffect_WithCatalog_RoundTripsVerbatimWhenUnchanged()
    {
        const string body = "// 注释应保留\n造成伤害(对谁: $enemyHq, 多少: 1)";
        var effect = new JsonObject
        {
            ["on"] = "deploy",
            ["body"] = body,
            ["oncePerTurn"] = true,
            ["textZh"] = "部署：对敌方总部造成 1 点伤害",
            ["customField"] = "keep-me",
        };

        var graph = OrcxEffectGraphCompiler.FromEffect(effect, Catalog);
        Assert.True(graph.IsRepresentable, graph.UnrepresentableReason);
        Assert.Equal("body", graph.SourceFormat);
        Assert.Single(graph.Nodes, n => n.Kind == "action");
        Assert.Empty(OrcxEffectGraphCompiler.Validate(graph, Catalog));

        var compiled = OrcxEffectGraphCompiler.CompileToEffect(graph, Catalog);
        Assert.Equal(body, compiled["body"]?.ToString());
        Assert.False(compiled.ContainsKey("steps"));
        Assert.True(compiled["oncePerTurn"]?.GetValue<bool>());
        Assert.Equal("部署：对敌方总部造成 1 点伤害", compiled["textZh"]?.ToString());
        Assert.Equal("keep-me", compiled["customField"]?.ToString());
    }

    [Fact]
    public void BodyEffect_EditNode_RewritesBodyUsingCatalog()
    {
        var effect = new JsonObject { ["on"] = "deploy", ["body"] = "造成伤害(对谁: $enemyHq, 多少: 1)" };
        var graph = OrcxEffectGraphCompiler.FromEffect(effect, Catalog);
        Assert.True(graph.IsRepresentable, graph.UnrepresentableReason);

        var action = graph.Nodes.Single(n => n.Kind == "action");
        action.Args["amount"] = "3";

        var compiled = OrcxEffectGraphCompiler.CompileToEffect(graph, Catalog);
        var body = compiled["body"]?.ToString();
        Assert.False(compiled.ContainsKey("steps"));
        Assert.NotNull(body);
        Assert.Contains("造成伤害(", body);
        Assert.Contains("3", body);

        // 新 body 能被引擎再次解析回等价步骤
        var reparsed = OrcxEffectGraphCompiler.FromEffect(compiled, Catalog);
        Assert.True(reparsed.IsRepresentable, reparsed.UnrepresentableReason);
        Assert.Equal("3", reparsed.Nodes.Single(n => n.Kind == "action").Args["amount"]);
    }

    [Fact]
    public void BodyEffect_WithoutCatalog_MarksUnrepresentable()
    {
        var graph = OrcxEffectGraphCompiler.FromEffect(new JsonObject { ["on"] = "deploy", ["body"] = "造成伤害(对谁: $enemyHq, 多少: 1)" });
        Assert.False(graph.IsRepresentable);
        Assert.Contains("动作目录", graph.UnrepresentableReason);
    }

    [Fact]
    public void BodyEffect_InvalidBody_MarksUnrepresentableWithReason()
    {
        var graph = OrcxEffectGraphCompiler.FromEffect(new JsonObject { ["on"] = "deploy", ["body"] = "不存在的动作(数量: 1)" }, Catalog);
        Assert.False(graph.IsRepresentable);
        Assert.Contains("解析失败", graph.UnrepresentableReason);
    }

    [Fact]
    public void StepsEffect_WithBindIfAndUnknownFields_RoundTrips()
    {
        var effect = new JsonObject
        {
            ["on"] = "order",
            ["oncePerTurn"] = true,
            ["textZh"] = "每回合一次",
            ["customEffectField"] = "keep-fx",
            ["steps"] = new JsonArray(
                new JsonObject
                {
                    ["op"] = "std.damage",
                    ["bind"] = new JsonObject { ["t"] = "$select(side=any;type=unit;count=1;pick=player)" },
                    ["args"] = new JsonObject { ["target"] = "$v:t", ["amount"] = 1 },
                },
                new JsonObject
                {
                    ["op"] = "std.draw",
                    ["args"] = new JsonObject { ["seat"] = "$ownerSeat", ["count"] = 1 },
                    ["if"] = new JsonObject { ["lhs"] = "$self.lineIndex", ["op"] = ">=", ["rhs"] = 0 },
                }),
        };

        var graph = OrcxEffectGraphCompiler.FromEffect(effect, Catalog);
        Assert.True(graph.IsRepresentable, graph.UnrepresentableReason);
        Assert.Equal("steps", graph.SourceFormat);

        var compiled = OrcxEffectGraphCompiler.CompileToEffect(graph, Catalog);
        var rt = OrcxEffectGraphCompiler.CompileToEffect(OrcxEffectGraphCompiler.FromEffect(compiled, Catalog), Catalog);
        Assert.True(JsonNode.DeepEquals(compiled, rt));
        Assert.Equal("keep-fx", compiled["customEffectField"]?.ToString());
        Assert.Equal("每回合一次", compiled["textZh"]?.ToString());
        Assert.Equal("$select(side=any;type=unit;count=1;pick=player)", compiled["steps"]![0]!["bind"]!["t"]?.ToString());
        Assert.Equal("$v:t", compiled["steps"]![0]!["args"]!["target"]?.ToString());
    }

    [Fact]
    public void BodyEffect_EditedToUseBind_FallsBackToSteps()
    {
        var effect = new JsonObject { ["on"] = "deploy", ["body"] = "造成伤害(对谁: $enemyHq, 多少: 1)" };
        var graph = OrcxEffectGraphCompiler.FromEffect(effect, Catalog);
        var action = graph.Nodes.Single(n => n.Kind == "action");
        action.Args["target"] = "$v:t";
        graph.Nodes.Add(new OrcxGraphNode { Id = "b1", Kind = "bind", Op = "$select(side=enemy;type=unit;count=1;pick=player)" });
        graph.Edges.Add(new OrcxGraphEdge { FromNodeId = "b1", FromPort = "value", ToNodeId = action.Id, ToPort = "target" });

        var compiled = OrcxEffectGraphCompiler.CompileToEffect(graph, Catalog);
        Assert.False(compiled.ContainsKey("body"));
        Assert.Equal("$select(side=enemy;type=unit;count=1;pick=player)", compiled["steps"]![0]!["bind"]!["target"]?.ToString());
        Assert.Equal("$v:target", compiled["steps"]![0]!["args"]!["target"]?.ToString());
    }

    [Fact]
    public void StaticOnlyEffect_RoundTripsWithoutSteps()
    {
        var effect = new JsonObject
        {
            ["on"] = "static",
            ["static"] = new JsonArray(new JsonObject { ["op"] = "limitUnitTypes" }),
        };
        var graph = OrcxEffectGraphCompiler.FromEffect(effect, Catalog);
        Assert.True(graph.IsRepresentable, graph.UnrepresentableReason);
        Assert.Equal("static", graph.SourceFormat);

        var compiled = OrcxEffectGraphCompiler.CompileToEffect(graph, Catalog);
        Assert.NotNull(compiled["static"]);
        Assert.False(compiled.ContainsKey("steps"));
        Assert.False(compiled.ContainsKey("body"));
    }

    [Fact]
    public void ToOrcPreview_WithCatalog_UsesChineseTitleAndPinLabels()
    {
        var graph = OrcxEffectGraphCompiler.FromEffect(
            new JsonObject { ["on"] = "deploy", ["body"] = "造成伤害(对谁: $enemyHq, 多少: 1)" }, Catalog);
        var preview = OrcxEffectGraphCompiler.ToOrcPreview(graph, Catalog);
        Assert.Contains("造成伤害(", preview);
        Assert.Contains("对谁", preview);
        Assert.Contains("多少", preview);
        Assert.Contains("$enemyHq", preview);
    }

    [Fact]
    public void Validate_ReportsUnknownOpAndMissingRequiredPin()
    {
        var graph = new OrcxEffectGraph { On = "deploy" };
        graph.Nodes.Add(new OrcxGraphNode { Id = "n1", Kind = "action", Op = "std.damage", Args = { ["target"] = "$enemyHq" } });
        graph.Nodes.Add(new OrcxGraphNode { Id = "n2", Kind = "action", Op = "no.such.op" });

        var issues = OrcxEffectGraphCompiler.Validate(graph, Catalog);
        Assert.Contains(issues, i => i.Contains("std.damage") && i.Contains("amount"));
        Assert.Contains(issues, i => i.Contains("no.such.op"));
    }

    [Fact]
    public void FromEffect_Null_IsEmptyRepresentableGraph()
    {
        var graph = OrcxEffectGraphCompiler.FromEffect(null);
        Assert.True(graph.IsRepresentable);
        Assert.Equal("deploy", graph.On);
        Assert.Empty(graph.Nodes);
    }

    [Fact]
    public void ComplexIf_IsPreservedOnNodeAndRoundTrips()
    {
        var effect = new JsonObject
        {
            ["on"] = "deploy",
            ["steps"] = new JsonArray(new JsonObject
            {
                ["op"] = "std.draw",
                ["args"] = new JsonObject { ["seat"] = "$ownerSeat", ["count"] = 1 },
                ["if"] = new JsonObject { ["all"] = new JsonArray() },
            }),
        };
        var graph = OrcxEffectGraphCompiler.FromEffect(effect, Catalog);
        Assert.True(graph.IsRepresentable, graph.UnrepresentableReason);
        var node = graph.Nodes.Single(n => n.Kind == "action");
        Assert.NotNull(node.RawCondition);
        Assert.Null(node.Condition);

        var compiled = OrcxEffectGraphCompiler.CompileToEffect(graph, Catalog);
        Assert.Equal("{\"all\":[]}", compiled["steps"]![0]!["if"]!.ToJsonString());
        Assert.Equal(1L, compiled["steps"]![0]!["args"]!["count"]!.GetValue<long>());
        var rt = OrcxEffectGraphCompiler.CompileToEffect(OrcxEffectGraphCompiler.FromEffect(compiled, Catalog), Catalog);
        Assert.True(JsonNode.DeepEquals(compiled, rt));
    }
}
