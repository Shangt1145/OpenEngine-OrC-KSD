using System.Text.Json.Nodes;

namespace Kards.Ui.OrcxBridge;

/// <summary>
/// Studio 后端无窗口自检（Trae 维护）：在独立临时 WorkspaceRoot 里走真实后端闭环，
/// 绝不污染用户 %LOCALAPPDATA% 数据。覆盖：非破坏文档、整包校验、.orcpak 逐字节解包、
/// 节点图编译往返、试打 CLI 参数解析。
/// </summary>
public static class OrcxStudioBackendSmoke
{
    public static void Run()
    {
        var basePack = OrcxV5ContentService.ResolveBasePackRoot();
        var scratchRoot = Environment.GetEnvironmentVariable("STUDIO_SMOKE_ROOT");
        if (string.IsNullOrWhiteSpace(scratchRoot))
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !string.Equals(dir.Name, "OpenEngine-OrC-KSD", StringComparison.OrdinalIgnoreCase)) { dir = dir.Parent; }
            scratchRoot = dir is not null ? Path.Combine(dir.FullName, "artifacts", "studio-smoke") : Path.GetTempPath();
        }
        var temp = Path.Combine(scratchRoot, "run-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var service = new OrcxV5ContentService(basePack, Path.Combine(temp, "workspace"));
            var proj = service.CreateProject("studio_smoke", "Studio 后端自检", "0.1.0");
            var cardPath = service.CreateCardInSource(proj.RootPath, "zz_studio_smoke_unit");
            service.SaveCardArtPng(proj.RootPath, "zz_studio_smoke_unit", TinyPng);
            var starterText = File.ReadAllText(cardPath);
            if (!OrcxOrcDocument.IsOrcSource(starterText) || !service.CompileOrcSource(starterText, proj.RootPath).Ok)
            {
                throw new InvalidOperationException("新建卡牌应默认生成可编译的新版 Orc 源码。");
            }

            // 1) 非破坏文档（旧 JSON 兼容路径）：保留未知字段、多效果 if/oncePerTurn，仅改 name 和第一个 body
            var legacyJson = """
            {
              "format": "orcard/1",
              "head": { "id": "zz_studio_smoke_unit", "name": "新建 DIY 卡牌", "type": "unit", "unitTypes": ["infantry"], "cost": 2, "opCost": 1, "attack": 2, "defense": 3, "faction": "Germany", "rarity": "Standard", "keywords": [], "text": "部署：对敌方总部造成 2 点伤害。", "set": "UserDiy" },
              "effect": { "on": "deploy", "body": "造成伤害(对谁: $enemyHq, 多少: 2)" }
            }
            """;
            service.SaveSourceText(cardPath, legacyJson, projectDirHint: proj.RootPath);
            var withFields = File.ReadAllText(cardPath);
            var json = JsonNode.Parse(withFields)!.AsObject();
            json["customAuthorField"] = "keep-me";
            json["effect"] = new JsonArray(
                new JsonObject { ["on"] = "deploy", ["oncePerTurn"] = true, ["body"] = "造成伤害(对谁: $enemyHq, 多少: 1)" },
                new JsonObject { ["on"] = "deploy", ["if"] = new JsonObject { ["lhs"] = "$self.lineIndex", ["op"] = ">=", ["rhs"] = 0 }, ["body"] = "造成伤害(对谁: $enemyHq, 多少: 2)" });
            var original = new OrcxDiyDocument(json).ToJson();

            var d = OrcxDiyDocument.Parse(original);
            d.SetHeadValue("name", JsonValue.Create("后端改名测试"));
            d.SetFirstBody("造成伤害(对谁: $enemyHq, 多少: 3)");
            var after = JsonNode.Parse(d.ToJson())!.AsObject();
            if (after["customAuthorField"]?.ToString() != "keep-me" || after["effect"]!.AsArray().Count != 2
                || after["effect"]![1]!["if"] is null || after["effect"]![0]!["oncePerTurn"]?.GetValue<bool>() != true)
            {
                throw new InvalidOperationException("OrcxDiyDocument 非破坏合并失败（吞掉了额外字段或效果）。");
            }

            // 2) 节点图：steps ↔ 图 往返编译，保留 bind/if/未知字段
            var effectWithSteps = new JsonObject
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
                        ["if"] = new JsonObject { ["lhs"] = "$self.lineIndex", ["op"] = ">=", ["rhs"] = 0 },
                    }),
            };
            var graph = OrcxEffectGraphCompiler.FromEffect(effectWithSteps);
            if (!graph.IsRepresentable) { throw new InvalidOperationException("steps 应可无损转图：" + graph.UnrepresentableReason); }
            var compiledEffect = OrcxEffectGraphCompiler.CompileToEffect(graph);
            var rtGraph = OrcxEffectGraphCompiler.FromEffect(compiledEffect);
            var compiledAgain = OrcxEffectGraphCompiler.CompileToEffect(rtGraph);
            if (compiledEffect.ToJsonString() != compiledAgain.ToJsonString())
            {
                throw new InvalidOperationException("节点图编译往返不一致：\n" + compiledEffect.ToJsonString() + "\n vs \n" + compiledAgain.ToJsonString());
            }
            if (compiledEffect["customEffectField"]?.ToString() != "keep-fx" || compiledEffect["oncePerTurn"]?.GetValue<bool>() != true
                || compiledEffect["steps"]![0]!["bind"]!["t"]?.ToString() != "$select(side=any;type=unit;count=1;pick=player)")
            {
                throw new InvalidOperationException("节点图编译丢失 bind / 未知字段 / oncePerTurn。");
            }
            if (OrcxEffectGraphCompiler.FromEffect(new JsonObject { ["on"] = "deploy", ["body"] = "抽牌(数量: 1)" }).IsRepresentable)
            {
                throw new InvalidOperationException("body 效果不应被标为可无损转图。");
            }

            // 3) 校验 + 打包 + 逐字节解包
            service.SaveSourceText(cardPath, d.ToJson(), projectDirHint: proj.RootPath);
            var check = service.CheckProject(proj.RootPath);
            if (!check.Ok) { throw new InvalidOperationException("工程校验失败：" + string.Join(" | ", check.Errors)); }

            var orcpak = Path.Combine(temp, "studio_smoke.orcpak");
            service.PackProject(proj.RootPath, orcpak, "studio_smoke", "0.1.0");
            var unpackDir = Path.Combine(temp, "unpacked-pure");
            service.UnpackOrcpackToDirectory(orcpak, unpackDir);
            foreach (var sub in new[] { "orc", "tex" })
            {
                foreach (var f in Directory.EnumerateFiles(Path.Combine(proj.RootPath, sub), "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(Path.Combine(proj.RootPath, sub), f);
                    var uf = Path.Combine(unpackDir, sub, rel);
                    if (!File.Exists(uf) || !File.ReadAllBytes(uf).SequenceEqual(File.ReadAllBytes(f)))
                    {
                        throw new InvalidOperationException("解包字节不一致：" + rel);
                    }
                }
            }

            // 4) 试打接缝 + --trial CLI 解析往返
            var runtimeDir = service.BuildRuntimePack();
            var psi = OrcxTrialLauncher.BuildTrialProcessStartInfo(
                OrcxTrialLauncher.LocateClientExe(), runtimeDir,
                new[] { "zz_studio_smoke_unit" }, null, firstSeat: 0, requestDir: Path.Combine(temp, "trial-req"), headlessVerify: true);
            if (!psi.ArgumentList.Contains("--trial") || !psi.ArgumentList.Contains("--headless-verify"))
            {
                throw new InvalidOperationException("试打接缝参数组装异常。");
            }
            var parsed = OrcxTrialCli.Parse(psi.ArgumentList.ToList());
            if (parsed is null || parsed.PlayerDeckIds.Count != 1 || parsed.PlayerDeckIds[0] != "zz_studio_smoke_unit"
                || !parsed.HeadlessVerify || parsed.FirstSeat != 0 || !Directory.Exists(parsed.RuntimePackDir))
            {
                throw new InvalidOperationException("--trial CLI 解析与组装参数不一致。");
            }
            if (OrcxTrialCli.Parse(new[] { "--verify" }) is not null)
            {
                throw new InvalidOperationException("非 --trial 调用不应被解析为试打请求。");
            }
            var options = parsed.ToMatchOptions();
            if (options.RuntimePackDir != parsed.RuntimePackDir || options.PlayerDeckCardIds?.Count != 1
                || options.FirstPlayerSeat != 0 || options.OpeningHandSize != 4)
            {
                throw new InvalidOperationException("ToMatchOptions 组装异常。");
            }

            // 5) P0：orc body ↔ 节点图 ↔ 回写 body（传入动作目录）
            var catalog = service.GetActionCatalog(proj.RootPath);
            const string bodyText = "// 注释应保留\n造成伤害(对谁: $enemyHq, 多少: 1)";
            var bodyEffect = new JsonObject { ["on"] = "deploy", ["body"] = bodyText, ["customBodyFx"] = "keep-body-fx" };
            var bodyGraph = OrcxEffectGraphCompiler.FromEffect(bodyEffect, catalog);
            if (!bodyGraph.IsRepresentable || bodyGraph.SourceFormat != "body"
                || bodyGraph.Nodes.Count(n => n.Kind == "action") != 1)
            {
                throw new InvalidOperationException("orc body 效果应可无损转成节点图：" + bodyGraph.UnrepresentableReason);
            }
            if (OrcxEffectGraphCompiler.Validate(bodyGraph, catalog).Count != 0)
            {
                throw new InvalidOperationException("body 转图后校验不应报错：" + string.Join(" | ", OrcxEffectGraphCompiler.Validate(bodyGraph, catalog)));
            }
            var unchanged = OrcxEffectGraphCompiler.CompileToEffect(bodyGraph, catalog);
            if (unchanged["body"]?.ToString() != bodyText || unchanged.ContainsKey("steps") || unchanged["customBodyFx"]?.ToString() != "keep-body-fx")
            {
                throw new InvalidOperationException("未改动的 body 图回写应原样保留 body/注释/未知字段：\n" + unchanged.ToJsonString());
            }
            var actionNode = bodyGraph.Nodes.First(n => n.Kind == "action");
            var amountPin = catalog.First(a => a.Op == actionNode.Op).Pins.First(p => p.Name is "amount" or "count" or "value" || p.Label == "多少");
            actionNode.Args[amountPin.Name] = "3";
            var edited = OrcxEffectGraphCompiler.CompileToEffect(bodyGraph, catalog);
            if (edited["body"]?.ToString() is not { } editedBody || !editedBody.Contains("3") || edited.ContainsKey("steps"))
            {
                throw new InvalidOperationException("改动后的 body 图应格式化回写为 body：\n" + edited.ToJsonString());
            }
            var preview = OrcxEffectGraphCompiler.ToOrcPreview(bodyGraph, catalog);
            if (!preview.Contains("造成伤害(", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("带目录的 orc 预览应使用中文动作标题：\n" + preview);
            }
            var badBodyGraph = OrcxEffectGraphCompiler.FromEffect(new JsonObject { ["on"] = "deploy", ["body"] = "不存在的动作(数量: 1)" }, catalog);
            if (badBodyGraph.IsRepresentable)
            {
                throw new InvalidOperationException("无法解析的 body 不应被标记为可无损转图。");
            }
            var staticOnly = OrcxEffectGraphCompiler.FromEffect(
                new JsonObject { ["on"] = "static", ["static"] = new JsonArray(new JsonObject { ["op"] = "limitUnitTypes" }) }, catalog);
            if (!staticOnly.IsRepresentable || staticOnly.SourceFormat != "static")
            {
                throw new InvalidOperationException("纯 static 效果应可转成空节点图并保留 static。");
            }
            var staticEffect = OrcxEffectGraphCompiler.CompileToEffect(staticOnly, catalog);
            if (staticEffect["static"] is null || staticEffect.ContainsKey("steps"))
            {
                throw new InvalidOperationException("纯 static 效果回写不应输出空 steps。");
            }
            if (OrcxResourceMath.RefundResources(5, 5, 2) != 5
                || OrcxResourceMath.RefundResources(3, 5, 4) != 5
                || OrcxResourceMath.RefundResources(6, 5, 2) != 8
                || OrcxResourceMath.RefundResources(2, 5, 0) != 2)
            {
                throw new InvalidOperationException("OrcxResourceMath.RefundResources 退费边界异常。");
            }

            // 6) P4：分组/嵌套/合并/解组/跨边界引脚 + 撤销重做 + 共享子图提取展开 + 结构化诊断
            var p4Graph = OrcxEffectGraphCompiler.FromEffect(effectWithSteps, catalog);
            if (!p4Graph.IsRepresentable) { throw new InvalidOperationException("P4 节点图不可表示：" + p4Graph.UnrepresentableReason); }
            var p4Before = OrcxEffectGraphCompiler.Compile(p4Graph).Steps.ToJsonString();
            var p4Group = OrcxEffectGraphGroups.CreateGroup(p4Graph, "伤害", new[] { "n1" });
            var p4Pins = OrcxEffectGraphGroups.GetBoundaryPins(p4Graph, p4Group.Id);
            if (p4Pins.Count != 1 || p4Pins[0].Direction != "input")
            {
                throw new InvalidOperationException("P4 分组跨边界输入引脚计算异常。");
            }
            var p4Group2 = OrcxEffectGraphGroups.CreateGroup(p4Graph, "抽牌", new[] { "n2" });
            OrcxEffectGraphGroups.MergeGroups(p4Graph, p4Group.Id, p4Group2.Id);
            if (OrcxEffectGraphCompiler.Compile(p4Graph).Steps.ToJsonString() != p4Before)
            {
                throw new InvalidOperationException("P4 合并分组后编译结果不一致。");
            }
            OrcxEffectGraphGroups.Ungroup(p4Graph, p4Group.Id);
            if (OrcxEffectGraphCompiler.Compile(p4Graph).Steps.ToJsonString() != p4Before)
            {
                throw new InvalidOperationException("P4 解组后编译结果不一致。");
            }

            var history = new OrcxGraphHistory();
            history.Reset(p4Graph);
            p4Graph.Nodes.First(n => n.Id == "n1").Args["amount"] = "5";
            history.Record(p4Graph);
            var undone = history.Undo();
            if (undone is null || undone.Nodes.First(n => n.Id == "n1").Args["amount"] != "1" || history.Redo() is null)
            {
                throw new InvalidOperationException("P4 撤销/重做快照恢复异常。");
            }

            var p4SubGraph = OrcxEffectGraphCompiler.FromEffect(effectWithSteps, catalog);
            var p4SubBefore = OrcxEffectGraphCompiler.Compile(p4SubGraph).Steps.ToJsonString();
            var p4SubGroup = OrcxEffectGraphGroups.CreateGroup(p4SubGraph, "子图", new[] { "n1", "n2" });
            var p4Lib = new OrcxSharedSubgraphLibrary();
            var p4Def = OrcxEffectGraphCompiler.ExtractGroupToSubgraph(p4SubGraph, p4SubGroup.Id, p4Lib, "smoke_sub");
            if (p4Def.Inputs.Count != 1 || OrcxEffectGraphCompiler.Compile(p4SubGraph, p4Lib).Steps.ToJsonString() != p4SubBefore)
            {
                throw new InvalidOperationException("P4 提取共享子图后编译结果不一致。");
            }
            var p4Diag = OrcxEffectGraphCompiler.Diagnose(p4SubGraph, catalog, p4Lib);
            if (p4Diag.Count != 0)
            {
                throw new InvalidOperationException("P4 共享子图展开后不应有诊断错误：" + string.Join(" | ", p4Diag.Select(d => d.Message)));
            }
            var p4LibRound = OrcxSharedSubgraphLibrary.Parse(p4Lib.ToJson());
            if (OrcxEffectGraphCompiler.Compile(p4SubGraph, p4LibRound).Steps.ToJsonString() != p4SubBefore)
            {
                throw new InvalidOperationException("P4 共享子图库序列化往返后编译结果不一致。");
            }
            var p4LocGraph = OrcxEffectGraphCompiler.FromEffect(
                new JsonObject { ["on"] = "deploy", ["body"] = "// 注释\n造成伤害(对谁: $enemyHq, 多少: 1)\n\n造成伤害(对谁: $enemyHq, 多少: 2)" }, catalog);
            if (OrcxEffectGraphCompiler.FindStepIndexForNode(p4LocGraph, OrcxEffectGraphCompiler.FindNodeIdForStep(p4LocGraph, 1)!) != 1
                || OrcxEffectGraphCompiler.FindSourceLineForNode(p4LocGraph, OrcxEffectGraphCompiler.FindNodeIdForStep(p4LocGraph, 1)!) != 4)
            {
                throw new InvalidOperationException("P4 源节点定位（step ↔ 节点 ↔ 源行）异常。");
            }

            // 7) Orc 源码文档：局部写回保留注释/原文、keywords 键值对、JSON→Orc 转换诊断
            var orcSource = """
            using Kards.Core;

            // 顶部注释应保留
            UnitCard.id = "zz_orc_doc";
            UnitCard.name = "旧名字";
            UnitCard.faction = "Soviet";
            UnitCard.cost = 2;
            UnitCard.operationCost = 1;
            UnitCard.attack = 2;
            UnitCard.defense = 3;
            UnitCard.unitTypes = ["infantry"];
            UnitCard.keywords = [ { guard }, { heavyArmor: 1 } ];
            UnitCard.text = "测试";

            // 部署方法注释
            void Deploy()
            {
                // 方法内注释
                Std.Damage(target: enemyHq, amount: 2);
            }
            """;
            var orcDoc = OrcxOrcDocument.Parse(orcSource);
            orcDoc.SetHeadText("name", "新名字");
            orcDoc.SetHeadInt("cost", 3);
            orcDoc.SetKeywords(new[] { "guard", "heavyArmor1", "intel2" });
            var editedOrc = orcDoc.ToSource();
            if (!editedOrc.Contains("// 顶部注释应保留", StringComparison.Ordinal)
                || !editedOrc.Contains("// 方法内注释", StringComparison.Ordinal)
                || !editedOrc.Contains("UnitCard.name = \"新名字\";", StringComparison.Ordinal)
                || !editedOrc.Contains("{ heavyArmor: 1 }", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Orc 源码局部写回破坏原文/注释：\n" + editedOrc);
            }
            var orcCompiled = service.CompileOrcSource(editedOrc, proj.RootPath);
            if (!orcCompiled.Ok || orcCompiled.Document is null
                || orcCompiled.Card!.Head.Keywords.Count != 3
                || orcCompiled.Card.Head.Keywords[2] != "intel2")
            {
                throw new InvalidOperationException("Orc 源码写回后编译异常：" + string.Join(" | ", orcCompiled.Diagnostics.Select(d => d.Message)));
            }
            var effectJson = new JsonObject
            {
                ["on"] = "deploy",
                ["steps"] = new JsonArray(new JsonObject
                {
                    ["op"] = "std.draw",
                    ["args"] = new JsonObject { ["seat"] = "$ownerSeat", ["count"] = 1 },
                }),
            };
            if (!orcDoc.SetEffectFromJson(0, effectJson, out var orcDiags) || orcDiags.Any(d => d.Severity == "error"))
            {
                throw new InvalidOperationException("Orc 效果局部写回失败：" + string.Join(" | ", orcDiags.Select(d => d.Message)));
            }
            if (!orcDoc.ToSource().Contains("Std.Draw(", StringComparison.Ordinal)
                || !service.CompileOrcSource(orcDoc.ToSource(), proj.RootPath).Ok)
            {
                throw new InvalidOperationException("Orc 效果局部写回结果不可编译：\n" + orcDoc.ToSource());
            }
            var convertedOrc = service.ConvertJsonToOrcSource(legacyJson, out var convertDiags, proj.RootPath);
            if (convertDiags.Any(d => d.Severity == "error") || !service.CompileOrcSource(convertedOrc, proj.RootPath).Ok)
            {
                throw new InvalidOperationException("JSON→Orc 转换失败：" + string.Join(" | ", convertDiags.Select(d => d.Message)));
            }

            // 8) IDE：高亮 token + 上下文补全 + 片段展开
            var ideTokens = OrcxOrcIde.Tokenize(orcDoc.ToSource(), true, service.GetActionCatalog());
            var ideCompletions = OrcxOrcIde.GetCompletions("using Kards.Core;\n\nUnitCard.", 28, true,
                service.GetActionCatalog(), OrcxV5ContentService.GetTriggerCatalog(), service.GetStaticOps());
            if (ideTokens.Count == 0 || !ideCompletions.Any(c => c.Label == "name")
                || OrcxOrcIde.ExpandSnippet("Std.Damage(target: $1{enemyHq}, amount: $2{2});").Placeholders.Count != 2)
            {
                throw new InvalidOperationException("IDE 高亮/补全/片段自检失败。");
            }

            Console.WriteLine("STUDIO_SMOKE OK nonDestructive=1 packByteExact=1 projectCheck=1 trialSeam=1 graphCompile=1 bodyGraph=1 trialOptions=1 refundEdge=1 p4=1 orcDoc=1 ide=1");
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch { }
        }
    }

    // 1x1 透明 PNG（避免依赖 System.Drawing，纯 BCL 后端自检用）
    private static readonly byte[] TinyPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");
}
