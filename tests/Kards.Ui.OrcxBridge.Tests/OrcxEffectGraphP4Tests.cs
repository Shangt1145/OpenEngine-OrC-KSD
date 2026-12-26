using System.Text.Json.Nodes;
using Kards.Ui.OrcxBridge;
using Xunit;

namespace Kards.Ui.OrcxBridge.Tests;

/// <summary>P4 创作与调试后端测试：分组/嵌套/合并/解组/跨边界引脚、撤销重做、共享子图、源节点定位与结构化诊断、三视图无损互转、卡包导入后可试打。</summary>
public class OrcxEffectGraphP4Tests
{
    private static readonly Lazy<IReadOnlyList<OrcxActionInfo>> LazyCatalog = new(() =>
    {
        var basePack = OrcxV5ContentService.ResolveBasePackRoot();
        var workspace = Path.Combine(AppContext.BaseDirectory, "test-p4-workspace");
        var service = new OrcxV5ContentService(basePack, workspace);
        return service.GetActionCatalog();
    });

    private static IReadOnlyList<OrcxActionInfo> Catalog => LazyCatalog.Value;

    private static string TempDir(string prefix)
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "test-p4", prefix, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static JsonObject BindAndDrawEffect() => new()
    {
        ["on"] = "order",
        ["oncePerTurn"] = true,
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
            }),
    };

    // ── 分组/文件夹 ─────────────────────────────────────────────

    [Fact]
    public void Groups_Nested_Merge_Ungroup_KeepCompileResultIdentical_AndExposeBoundaryPins()
    {
        var graph = OrcxEffectGraphCompiler.FromEffect(BindAndDrawEffect(), Catalog);
        Assert.True(graph.IsRepresentable, graph.UnrepresentableReason);
        var before = OrcxEffectGraphCompiler.Compile(graph).Steps.ToJsonString();

        // 分组 {n1}：bind 节点在组外喂给组内动作节点 → 自动生成 1 个输入引脚
        var g1 = OrcxEffectGraphGroups.CreateGroup(graph, "伤害组", new[] { "n1" });
        var pins1 = OrcxEffectGraphGroups.GetBoundaryPins(graph, g1.Id);
        var inputPin = Assert.Single(pins1);
        Assert.Equal("input", inputPin.Direction);
        Assert.Equal("n1", inputPin.InternalNodeId);
        Assert.Equal("t", inputPin.InternalPort);
        Assert.Equal("n1_bind_t", inputPin.ExternalNodeId);
        Assert.Equal("value", inputPin.ExternalPort);

        // 嵌套：把组外的 bind 节点移入 g1 的子分组 → 两个端点都在子树内，边界引脚消失
        var g2 = OrcxEffectGraphGroups.CreateGroup(graph, "取值", new[] { "n1_bind_t" }, parentId: g1.Id);
        Assert.Equal(g1.Id, g2.ParentId);
        Assert.Empty(OrcxEffectGraphGroups.GetBoundaryPins(graph, g1.Id));
        Assert.Equal(before, OrcxEffectGraphCompiler.Compile(graph).Steps.ToJsonString());

        // 第二个分组 {n2}，合并进 g1
        var g3 = OrcxEffectGraphGroups.CreateGroup(graph, "抽牌组", new[] { "n2" });
        OrcxEffectGraphGroups.MergeGroups(graph, g1.Id, g3.Id);
        Assert.DoesNotContain(graph.Groups, g => g.Id == g3.Id);
        Assert.Contains("n2", g1.NodeIds);
        Assert.Equal(before, OrcxEffectGraphCompiler.Compile(graph).Steps.ToJsonString());

        // 解组：子分组提升到父级，节点与连线不变，编译结果不变
        Assert.True(OrcxEffectGraphGroups.Ungroup(graph, g1.Id));
        Assert.DoesNotContain(graph.Groups, g => g.Id == g1.Id);
        Assert.Null(graph.Groups.Single(g => g.Id == g2.Id).ParentId);
        Assert.Equal(before, OrcxEffectGraphCompiler.Compile(graph).Steps.ToJsonString());
        Assert.Empty(OrcxEffectGraphGroups.ValidateGroups(graph));

        // 序列化往返保留分组结构
        var roundTrip = OrcxEffectGraphSerializer.Parse(OrcxEffectGraphSerializer.ToJsonString(graph));
        Assert.True(JsonNode.DeepEquals(
            OrcxEffectGraphSerializer.ToJson(graph),
            OrcxEffectGraphSerializer.ToJson(roundTrip)));
    }

    [Fact]
    public void Groups_OutputPin_WhenBindInsideFeedsActionOutside()
    {
        var graph = OrcxEffectGraphCompiler.FromEffect(BindAndDrawEffect(), Catalog);
        var g = OrcxEffectGraphGroups.CreateGroup(graph, "输出组", new[] { "n1_bind_t" });
        var pin = Assert.Single(OrcxEffectGraphGroups.GetBoundaryPins(graph, g.Id));
        Assert.Equal("output", pin.Direction);
        Assert.Equal("n1_bind_t", pin.InternalNodeId);
        Assert.Equal("value", pin.InternalPort);
        Assert.Equal("n1", pin.ExternalNodeId);
        Assert.Equal("t", pin.ExternalPort);
    }

    [Fact]
    public void ValidateGroups_ReportsDuplicateMembershipMissingNodeAndCycle()
    {
        var graph = new OrcxEffectGraph { On = "deploy" };
        graph.Nodes.Add(new OrcxGraphNode { Id = "n1", Kind = "action", Op = "std.draw" });
        graph.Groups.Add(new OrcxGraphGroup { Id = "a", ParentId = "b", NodeIds = { "n1" } });
        graph.Groups.Add(new OrcxGraphGroup { Id = "b", ParentId = "a", NodeIds = { "n1", "ghost" } });
        var issues = OrcxEffectGraphGroups.ValidateGroups(graph);
        Assert.Contains(issues, i => i.Contains("不存在") && i.Contains("ghost"));
        Assert.Contains(issues, i => i.Contains("嵌套环"));
        Assert.Contains(issues, i => i.Contains("同时属于"));
    }

    // ── 撤销/重做 ───────────────────────────────────────────────

    [Fact]
    public void History_UndoRedo_RestoresSnapshotsIncludingGroupsAndUnknownFields()
    {
        var graph = OrcxEffectGraphCompiler.FromEffect(BindAndDrawEffect(), Catalog);
        var history = new OrcxGraphHistory(capacity: 10);
        history.Reset(graph);
        Assert.False(history.CanUndo);
        Assert.False(history.CanRedo);
        Assert.False(history.Record(OrcxEffectGraphSerializer.Clone(graph)));

        var action = graph.Nodes.First(n => n.Id == "n1");
        action.Args["amount"] = "5";
        OrcxEffectGraphGroups.CreateGroup(graph, "组", new[] { "n1" });
        Assert.True(history.Record(graph));
        action.Args["amount"] = "9";
        Assert.True(history.Record(graph));

        var undo1 = history.Undo()!;
        Assert.Equal("5", undo1.Nodes.First(n => n.Id == "n1").Args["amount"]);
        Assert.Single(undo1.Groups);
        Assert.Equal("keep-fx", undo1.UnknownFields!["customEffectField"]!.ToString());

        var undo2 = history.Undo()!;
        Assert.Equal("1", undo2.Nodes.First(n => n.Id == "n1").Args["amount"]);
        Assert.Empty(undo2.Groups);
        Assert.False(history.CanUndo);
        Assert.Null(history.Undo());

        var redo1 = history.Redo()!;
        Assert.Equal("5", redo1.Nodes.First(n => n.Id == "n1").Args["amount"]);
        Assert.Single(redo1.Groups);
        var redo2 = history.Redo()!;
        Assert.Equal("9", redo2.Nodes.First(n => n.Id == "n1").Args["amount"]);
        Assert.False(history.CanRedo);
    }

    // ── 共享子图 ────────────────────────────────────────────────

    [Fact]
    public void SharedSubgraph_CompileExpandsLiteralDefaultAndBindInputs()
    {
        var lib = new OrcxSharedSubgraphLibrary();
        var def = new OrcxSharedSubgraph { Id = "sg_dmg", Title = "打击" };
        def.Inputs.Add(new OrcxSharedSubgraphInput { Name = "who", Label = "对谁" });
        def.Inputs.Add(new OrcxSharedSubgraphInput { Name = "amt", Label = "多少", DefaultValue = "2" });
        def.Graph.Nodes.Add(new OrcxGraphNode
        {
            Id = "a1", Kind = "action", Op = "std.damage",
            Args = { ["target"] = "$in:who", ["amount"] = "$in:amt" },
        });
        lib.Add(def);

        // 字面值 + 默认值
        var literalGraph = new OrcxEffectGraph { On = "deploy" };
        literalGraph.Nodes.Add(new OrcxGraphNode { Id = "s1", Kind = "subgraph", Op = "sg_dmg", Args = { ["who"] = "$enemyHq" } });
        var compiledLiteral = OrcxEffectGraphCompiler.Compile(literalGraph, lib);
        var step = Assert.Single(compiledLiteral.Steps)!.AsObject();
        Assert.Equal("$enemyHq", step["args"]!["target"]!.ToString());
        Assert.Equal(2L, step["args"]!["amount"]!.GetValue<long>());

        // 字面值 + bind 连线输入
        var bindGraph = new OrcxEffectGraph { On = "deploy" };
        bindGraph.Nodes.Add(new OrcxGraphNode { Id = "b1", Kind = "bind", Op = "$select(side=enemy;type=unit;count=1;pick=player)" });
        bindGraph.Nodes.Add(new OrcxGraphNode { Id = "s1", Kind = "subgraph", Op = "sg_dmg", Args = { ["who"] = "$enemyHq" } });
        bindGraph.Edges.Add(new OrcxGraphEdge { FromNodeId = "b1", FromPort = "value", ToNodeId = "s1", ToPort = "amt" });
        var compiledBind = OrcxEffectGraphCompiler.Compile(bindGraph, lib);
        var bindStep = Assert.Single(compiledBind.Steps)!.AsObject();
        Assert.Equal("$v:amt", bindStep["args"]!["amount"]!.ToString());
        Assert.Equal("$select(side=enemy;type=unit;count=1;pick=player)", bindStep["bind"]!["amt"]!.ToString());

        // 编辑共享子图定义后，引用它的图编译结果同步变化
        def.Graph.Nodes[0].Args["amount"] = "$in:amt";
        def.Inputs.RemoveAll(i => i.Name == "amt");
        def.Inputs.Add(new OrcxSharedSubgraphInput { Name = "amt", Label = "多少", DefaultValue = "7" });
        var compiledUpdated = OrcxEffectGraphCompiler.Compile(literalGraph, lib);
        Assert.Equal(7L, compiledUpdated.Steps[0]!.AsObject()["args"]!["amount"]!.GetValue<long>());
    }

    [Fact]
    public void SharedSubgraph_MissingCycleAndMissingInput_AreReported()
    {
        var missingGraph = new OrcxEffectGraph { On = "deploy" };
        missingGraph.Nodes.Add(new OrcxGraphNode { Id = "s1", Kind = "subgraph", Op = "nope" });
        Assert.Contains(OrcxEffectGraphCompiler.Diagnose(missingGraph, Catalog, null), d => d.Code == "subgraph.missing");
        var withLib = OrcxEffectGraphCompiler.Diagnose(missingGraph, Catalog, new OrcxSharedSubgraphLibrary());
        Assert.Contains(withLib, d => d.Code == "subgraph.expandFailed" && d.Message.Contains("不存在"));

        // 循环引用
        var lib = new OrcxSharedSubgraphLibrary();
        var a = new OrcxSharedSubgraph { Id = "a" };
        a.Graph.Nodes.Add(new OrcxGraphNode { Id = "x", Kind = "subgraph", Op = "b" });
        var b = new OrcxSharedSubgraph { Id = "b" };
        b.Graph.Nodes.Add(new OrcxGraphNode { Id = "y", Kind = "subgraph", Op = "a" });
        lib.Add(a);
        lib.Add(b);
        var cycleGraph = new OrcxEffectGraph { On = "deploy" };
        cycleGraph.Nodes.Add(new OrcxGraphNode { Id = "s", Kind = "subgraph", Op = "a" });
        Assert.Throws<InvalidOperationException>(() => OrcxEffectGraphCompiler.ExpandSubgraphs(cycleGraph, lib));
        Assert.Contains(OrcxEffectGraphCompiler.Diagnose(cycleGraph, Catalog, lib),
            d => d.Code == "subgraph.expandFailed" && d.Message.Contains("循环"));

        // 缺少必需输入
        var reqLib = new OrcxSharedSubgraphLibrary();
        var req = new OrcxSharedSubgraph { Id = "req" };
        req.Inputs.Add(new OrcxSharedSubgraphInput { Name = "x" });
        req.Graph.Nodes.Add(new OrcxGraphNode { Id = "a1", Kind = "action", Op = "std.damage", Args = { ["target"] = "$in:x", ["amount"] = "1" } });
        reqLib.Add(req);
        var missingInputGraph = new OrcxEffectGraph { On = "deploy" };
        missingInputGraph.Nodes.Add(new OrcxGraphNode { Id = "s", Kind = "subgraph", Op = "req" });
        Assert.Contains(OrcxEffectGraphCompiler.Diagnose(missingInputGraph, Catalog, reqLib),
            d => d.Code == "subgraph.expandFailed" && d.Message.Contains("未提供"));
    }

    [Fact]
    public void ExtractGroupToSubgraph_KeepsCompileResultIdentical_AndRoundTripsLibrary()
    {
        var graph = new OrcxEffectGraph { On = "order" };
        graph.Nodes.Add(new OrcxGraphNode { Id = "b2", Kind = "bind", Op = "$select(side=enemy;type=unit;count=1;pick=player)" });
        graph.Nodes.Add(new OrcxGraphNode { Id = "n1", Kind = "action", Op = "std.damage", Args = { ["target"] = "$enemyHq", ["amount"] = "1" } });
        graph.Nodes.Add(new OrcxGraphNode { Id = "n2", Kind = "action", Op = "std.damage", Args = { ["target"] = "$v:t", ["amount"] = "2" } });
        graph.Nodes.Add(new OrcxGraphNode { Id = "n3", Kind = "action", Op = "std.damage", Args = { ["target"] = "$v:t", ["amount"] = "3" } });
        graph.Nodes.Add(new OrcxGraphNode { Id = "n4", Kind = "action", Op = "std.damage", Args = { ["target"] = "$v:t", ["amount"] = "4" } });
        foreach (var target in new[] { "n2", "n3", "n4" })
        {
            graph.Edges.Add(new OrcxGraphEdge { FromNodeId = "b2", FromPort = "value", ToNodeId = target, ToPort = "target" });
        }

        var before = OrcxEffectGraphCompiler.Compile(graph).Steps.ToJsonString();
        // b2 同时喂给组内（n2/n3）与组外（n4）：提取后留在组外作为输入来源
        var g = OrcxEffectGraphGroups.CreateGroup(graph, "两段伤害", new[] { "n2", "n3", "b2" });
        var lib = new OrcxSharedSubgraphLibrary();
        var def = OrcxEffectGraphCompiler.ExtractGroupToSubgraph(graph, g.Id, lib, "sg_p4", description: "两段伤害");

        Assert.Equal("sg_p4", def.Id);
        Assert.Equal(2, def.Inputs.Count);
        Assert.Empty(graph.Groups);
        var sgNode = Assert.Single(graph.Nodes, n => n.Kind == "subgraph");
        Assert.Equal("sg_p4", sgNode.Op);
        Assert.Contains("b2", graph.Nodes.Select(n => n.Id));
        Assert.Equal(2, graph.Edges.Count(e => e.ToNodeId == sgNode.Id));

        // 提取前后（带库展开）编译结果完全一致
        var after = OrcxEffectGraphCompiler.Compile(graph, lib).Steps.ToJsonString();
        Assert.Equal(before, after);

        // 库序列化往返
        var libJson = lib.ToJson();
        var lib2 = OrcxSharedSubgraphLibrary.Parse(libJson);
        var def2 = lib2.Find("sg_p4")!;
        Assert.Equal(2, def2.Inputs.Count);
        Assert.Equal(before, OrcxEffectGraphCompiler.Compile(graph, lib2).Steps.ToJsonString());
        Assert.Empty(OrcxEffectGraphCompiler.Diagnose(graph, Catalog, lib2));
    }

    // ── 源节点定位 / 结构化诊断 ─────────────────────────────────

    [Fact]
    public void SourceLocation_BodyNodesCarryLinesAndStepMap()
    {
        const string body = "// 注释行\n造成伤害(对谁: $enemyHq, 多少: 1)\n\n造成伤害(对谁: $enemyHq, 多少: 2)";
        var graph = OrcxEffectGraphCompiler.FromEffect(new JsonObject { ["on"] = "deploy", ["body"] = body }, Catalog);
        Assert.True(graph.IsRepresentable, graph.UnrepresentableReason);
        var actions = graph.Nodes.Where(n => n.Kind == "action").ToList();
        Assert.Equal(2, actions.Count);
        Assert.Equal(2, actions[0].SourceLine);
        Assert.Equal(4, actions[1].SourceLine);
        Assert.Same(actions[1], OrcxEffectGraphCompiler.FindNodeAtSourceLine(graph, 4));
        Assert.Equal(2, OrcxEffectGraphCompiler.FindSourceLineForNode(graph, actions[0].Id));

        var map = OrcxEffectGraphCompiler.MapSteps(graph);
        Assert.Equal(2, map.Count);
        Assert.Equal(actions[0].Id, map[0].NodeId);
        Assert.Equal(0, OrcxEffectGraphCompiler.FindStepIndexForNode(graph, actions[0].Id));
        Assert.Equal(actions[1].Id, OrcxEffectGraphCompiler.FindNodeIdForStep(graph, 1));
        Assert.Null(OrcxEffectGraphCompiler.FindNodeIdForStep(graph, 5));

        // steps 来源的 bind 节点定位到它喂给的动作步骤
        var bindGraph = OrcxEffectGraphCompiler.FromEffect(BindAndDrawEffect(), Catalog);
        var bindNode = bindGraph.Nodes.Single(n => n.Kind == "bind");
        Assert.Equal(0, OrcxEffectGraphCompiler.FindStepIndexForNode(bindGraph, bindNode.Id));
        Assert.Contains(bindNode.Id, OrcxEffectGraphCompiler.MapSteps(bindGraph)[0].BindNodeIds);
    }

    [Fact]
    public void Diagnose_ReturnsNodeAndStepLocations()
    {
        var graph = new OrcxEffectGraph { On = "deploy" };
        graph.Nodes.Add(new OrcxGraphNode { Id = "n1", Kind = "action", Op = "std.damage", Args = { ["target"] = "$enemyHq" }, X = 10, Y = 20 });
        graph.Nodes.Add(new OrcxGraphNode { Id = "n2", Kind = "action", Op = "no.such.op" });
        graph.Edges.Add(new OrcxGraphEdge { FromNodeId = "ghost", ToNodeId = "n1", ToPort = "amount" });

        var diags = OrcxEffectGraphCompiler.Diagnose(graph, Catalog);
        Assert.Contains(diags, d => d.Code == "pin.missingRequired" && d.NodeId == "n1" && d.StepIndex == 0);
        Assert.Contains(diags, d => d.Code == "node.unknownOp" && d.NodeId == "n2" && d.StepIndex == 1);
        Assert.Contains(diags, d => d.Code == "edge.dangling");

        var loc = OrcxEffectGraphCompiler.LocateStep(graph, 0)!;
        Assert.Equal("n1", loc.NodeId);
        Assert.Equal(10f, loc.X);
        Assert.Equal(20f, loc.Y);
        Assert.Equal("n1", OrcxEffectGraphCompiler.FindNodeIdForStep(graph, 0));

        var dup = new OrcxEffectGraph { On = "deploy" };
        dup.Nodes.Add(new OrcxGraphNode { Id = "x", Kind = "action", Op = "std.draw" });
        dup.Nodes.Add(new OrcxGraphNode { Id = "x", Kind = "action", Op = "std.draw" });
        Assert.Contains(OrcxEffectGraphCompiler.Diagnose(dup, Catalog), d => d.Code == "node.duplicateId" && d.NodeId == "x");
    }

    // ── 三视图无损互转 ──────────────────────────────────────────

    [Fact]
    public void DocumentThreeViews_KeepUnknownFieldsMultiEffectComplexIfAndStatic()
    {
        const string json = """
        {
          "format": "orcard/1",
          "head": { "id": "zz_p4_doc", "name": "P4 文档", "type": "unit", "unitTypes": ["infantry"], "cost": 2, "opCost": 1, "attack": 2, "defense": 3, "faction": "Germany", "rarity": "Standard" },
          "effect": [
            {
              "on": "deploy",
              "oncePerTurn": true,
              "textZh": "每回合一次",
              "customFx": "keep-fx",
              "steps": [
                { "op": "std.damage", "args": { "target": "$enemyHq", "amount": 1 }, "note": "keep-step-note", "if": { "all": [ { "lhs": "$self.lineIndex", "op": ">=", "rhs": 0 } ] } }
              ]
            },
            {
              "on": "destruction",
              "if": { "lhs": "$self.lineIndex", "op": ">=", "rhs": 0 },
              "body": "造成伤害(对谁: $enemyHq, 多少: 2)",
              "customBody": "keep-body"
            }
          ],
          "customRoot": { "author": "keep-root" }
        }
        """;
        var doc = OrcxDiyDocument.Parse(json);

        var g0 = doc.GetEffectGraph(0, Catalog);
        Assert.True(g0.IsRepresentable, g0.UnrepresentableReason);
        var action = g0.Nodes.Single(n => n.Kind == "action");
        Assert.NotNull(action.RawCondition);
        Assert.Equal("keep-step-note", action.ExtraFields!["note"]!.ToString());
        action.Args["amount"] = "4";
        doc.SetEffectGraph(0, g0, Catalog);

        var root = JsonNode.Parse(doc.ToJson())!.AsObject();
        Assert.Equal("keep-root", root["customRoot"]!["author"]?.ToString());
        var fx = root["effect"]!.AsArray();
        Assert.Equal(2, fx.Count);
        Assert.Equal("keep-fx", fx[0]!["customFx"]?.ToString());
        Assert.True(fx[0]!["oncePerTurn"]!.GetValue<bool>());
        Assert.Equal("每回合一次", fx[0]!["textZh"]?.ToString());
        Assert.Equal("keep-step-note", fx[0]!["steps"]![0]!["note"]?.ToString());
        Assert.NotNull(fx[0]!["steps"]![0]!["if"]!["all"]);
        Assert.Equal(4L, fx[0]!["steps"]![0]!["args"]!["amount"]!.GetValue<long>());

        // 第二个 body 效果：未改动时原样回写 body，保留 effect.if 与未知字段
        var g1 = doc.GetEffectGraph(1, Catalog);
        Assert.True(g1.IsRepresentable, g1.UnrepresentableReason);
        Assert.Equal("body", g1.SourceFormat);
        doc.SetEffectGraph(1, g1, Catalog);
        var after1 = JsonNode.Parse(doc.ToJson())!.AsObject()["effect"]![1]!;
        Assert.Equal("造成伤害(对谁: $enemyHq, 多少: 2)", after1["body"]?.ToString());
        Assert.Equal("keep-body", after1["customBody"]?.ToString());
        Assert.NotNull(after1["if"]);

        // 追加第 3 个效果
        doc.ReplaceEffect(2, new JsonObject { ["on"] = "deploy", ["body"] = "造成伤害(对谁: $enemyHq, 多少: 1)" });
        Assert.Equal(3, JsonNode.Parse(doc.ToJson())!.AsObject()["effect"]!.AsArray().Count);
    }

    [Fact]
    public void ReplaceEffect_ConvertsSingleEffectObjectToArrayWhenAppending()
    {
        var doc = OrcxDiyDocument.Parse("""
        {"format":"orcard/1","head":{"id":"zz_single"},"effect":{"on":"deploy","body":"造成伤害(对谁: $enemyHq, 多少: 1)"}}
        """);
        doc.ReplaceEffect(1, new JsonObject { ["on"] = "deploy", ["body"] = "造成伤害(对谁: $enemyHq, 多少: 2)" });
        var eff = JsonNode.Parse(doc.ToJson())!.AsObject()["effect"]!.AsArray();
        Assert.Equal(2, eff.Count);
        Assert.Contains("多少: 1", eff[0]!["body"]!.ToString());
        Assert.Contains("多少: 2", eff[1]!["body"]!.ToString());
    }

    // ── 代码视图诊断（错误可定位跳行）───────────────────────────

    [Fact]
    public void SourceDiagnostics_ReportsFileLineBodyLineAndEffectIndex()
    {
        var workspace = TempDir("ws-diag");
        var service = new OrcxV5ContentService(OrcxV5ContentService.ResolveBasePackRoot(), workspace);
        var json = """
        {
          "format": "orcard/1",
          "head": { "id": "zz_p4_diag", "name": "诊断", "type": "unit", "unitTypes": ["infantry"], "cost": 2, "opCost": 1, "attack": 2, "defense": 3, "faction": "Germany", "rarity": "Standard" },
          "effect": [
            { "on": "deploy", "body": "造成伤害(对谁: $enemyHq, 多少: 1)" },
            { "on": "destruction", "body": "造成伤害(对谁: $enemyHq, 多少: 1)\n不存在的动作(数量: 1)" }
          ]
        }
        """;
        var diags = service.CheckOrcardTextDetailed(json, "zz_p4_diag.orcard");
        var bad = Assert.Single(diags);
        Assert.Equal(1, bad.EffectIndex);
        Assert.Equal("unknown-action", bad.Code);
        Assert.Equal(2, bad.BodyLine);
        var lines = json.Replace("\r\n", "\n").Split('\n');
        var expectedLine = Array.FindIndex(lines, l => l.Contains("不存在的动作")) + 1;
        Assert.Equal(expectedLine, bad.Line);

        var file = Path.Combine(workspace, "zz_p4_diag.orcard");
        File.WriteAllText(file, json);
        var fromFile = service.ValidateSourceTextDetailed(file, json);
        var badFile = Assert.Single(fromFile);
        Assert.Equal(Path.GetFullPath(file), badFile.Source);
        Assert.Equal(expectedLine, badFile.Line);
        Assert.NotEmpty(service.ValidateSourceText(file, json));

        var okJson = """
        {"format":"orcard/1","head":{"id":"zz_ok","name":"OK","type":"order","cost":0,"faction":"Germany","rarity":"Standard"},"effect":{"on":"order","body":"造成伤害(对谁: $enemyHq, 多少: 1)"}}
        """;
        Assert.Empty(service.CheckOrcardTextDetailed(okJson, "zz_ok.orcard"));
    }

    // ── 卡包导入后可试打 ────────────────────────────────────────

    [Fact]
    public void ImportedOrcpack_IsIncludedInRuntimePackAndArtMap_ReadyForTrial()
    {
        var root = TempDir("pack-import");
        try
        {
            var basePack = OrcxV5ContentService.ResolveBasePackRoot();
            var src = new OrcxV5ContentService(basePack, Path.Combine(root, "ws-src"));
            var proj = src.CreateProject("zz_p4_pack", "P4 导入试打");
            src.CreateModTemplate(proj.RootPath, "p4_strike", "action");
            const string cardJson = """
            {
              "format": "orcard/1",
              "head": { "id": "zz_p4_imported", "name": "导入试打卡", "type": "unit", "unitTypes": ["infantry"], "cost": 1, "opCost": 1, "attack": 2, "defense": 2, "faction": "Germany", "rarity": "Standard", "text": "部署：对敌方总部造成 3 点伤害。" },
              "effect": { "on": "deploy", "body": "p4_strike(对谁: $enemyHq, 多少: 3)" }
            }
            """;
            src.CreateCardInSource(proj.RootPath, "zz_p4_imported", cardJson);
            src.SaveCardArtPng(proj.RootPath, "zz_p4_imported", TinyPng);
            var check = src.CheckProject(proj.RootPath);
            Assert.True(check.Ok, string.Join(" | ", check.Errors));

            var orcpak = Path.Combine(root, "zz_p4_pack.orcpak");
            src.PackProject(proj.RootPath, orcpak, "zz_p4_pack", "0.1.0");

            // 全新工作区只做「导入卡包」→ 卡池/卡图/运行包/试打参数全部就绪
            var dst = new OrcxV5ContentService(basePack, Path.Combine(root, "ws-dst"));
            var importedId = dst.ImportOrcpack(orcpak);
            Assert.Contains(importedId, dst.ListInstalledPacks());

            var card = Assert.Single(dst.ListCards(), c => c.CardId == "zz_p4_imported");
            Assert.Equal("卡包", card.Origin);
            Assert.True(File.Exists(card.ArtFilePath));
            Assert.True(dst.BuildArtMap().ContainsKey("zz_p4_imported"));

            var runtime = dst.BuildRuntimePack();
            Assert.Contains("zz_p4_imported", File.ReadAllText(Path.Combine(runtime, "data", "cards.json")));
            Assert.Contains("diy.p4_strike.strike", File.ReadAllText(Path.Combine(runtime, "data", "card-effects.json")));
            Assert.True(Directory.EnumerateFiles(Path.Combine(runtime, "mods"), "*.orcx", SearchOption.AllDirectories).Any());

            var psi = OrcxTrialLauncher.BuildTrialProcessStartInfo(
                OrcxTrialLauncher.LocateClientExe(), runtime,
                new[] { "zz_p4_imported" }, new[] { "zz_p4_imported", "zz_p4_imported" },
                firstSeat: 1, openingHandSize: 4, headlessVerify: true, requestDir: Path.Combine(root, "req"));
            var parsed = OrcxTrialCli.Parse(psi.ArgumentList.ToList());
            Assert.NotNull(parsed);
            Assert.True(parsed!.HeadlessVerify);
            Assert.Equal(runtime, parsed.RuntimePackDir);
            Assert.Equal(new[] { "zz_p4_imported" }, parsed.PlayerDeckIds);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    // 1x1 透明 PNG（避免依赖 System.Drawing）
    private static readonly byte[] TinyPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");
}
