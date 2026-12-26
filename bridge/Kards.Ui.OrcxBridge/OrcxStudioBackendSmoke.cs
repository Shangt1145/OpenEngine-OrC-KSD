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

            // 1) 非破坏文档：保留未知字段、多效果 if/oncePerTurn，仅改 name 和第一个 body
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

            Console.WriteLine("STUDIO_SMOKE OK nonDestructive=1 packByteExact=1 projectCheck=1 trialSeam=1 graphCompile=1");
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
