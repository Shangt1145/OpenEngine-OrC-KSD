using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kards.Ui.OrcxBridge;

namespace OrC.Studio;

/// <summary>
/// 非破坏式 .orcard 文档模型：表单视图/结构视图只改自己负责的字段，其余未知字段、effect 数组、
/// steps/if/static/oncePerTurn 一律原样保留。与代码视图共享同一份 JSON 文本作为唯一真源。
/// </summary>
public sealed class StudioDocument
{
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    public JsonObject Root { get; private set; }

    public StudioDocument(JsonObject root) => Root = root;

    public static StudioDocument Parse(string text)
    {
        var node = JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException("卡文件根节点必须是 JSON 对象。");
        if (node["head"] is not JsonObject) { throw new InvalidDataException("卡文件缺少 head 对象。"); }
        return new StudioDocument(node);
    }

    public JsonObject Head => Root["head"] as JsonObject ?? new JsonObject();

    public string ToJson() => Root.ToJsonString(Pretty);

    public string GetHeadText(string key, string fallback = "")
        => Root["head"] is JsonObject h && h[key] is JsonValue v ? v.ToString() : fallback;

    public void SetHeadValue(string key, JsonNode? value)
    {
        if (Root["head"] is not JsonObject h)
        {
            h = new JsonObject();
            Root["head"] = h;
        }
        h[key] = value;
    }

    /// <summary>只修改第一个效果的 body（无效果则新建），其它效果、static、if、oncePerTurn 全部保留。</summary>
    public void SetFirstBody(string body)
    {
        if (Root["effect"] is JsonArray arr)
        {
            if (arr.Count == 0 || arr[0] is not JsonObject first)
            {
                var created = new JsonObject { ["on"] = "deploy", ["body"] = body };
                arr.Insert(0, created);
            }
            else
            {
                first.Remove("steps");
                first["body"] = body;
            }
        }
        else if (Root["effect"] is JsonObject single)
        {
            single.Remove("steps");
            single["body"] = body;
        }
        else
        {
            Root["effect"] = new JsonObject { ["on"] = "deploy", ["body"] = body };
        }
    }

    public string GetFirstBody()
    {
        if (Root["effect"] is JsonArray { Count: > 0 } arr && arr[0] is JsonObject f0 && f0["body"] is JsonValue b0) { return b0.ToString(); }
        if (Root["effect"] is JsonObject single && single["body"] is JsonValue bs) { return bs.ToString(); }
        return "";
    }
}

/// <summary>把当前效果 JSON 渲染为只读树状结构预览（不丢失未知字段，供节点图未落地前查看结构）。</summary>
public static class EffectStructurePreview
{
    public static string Build(string jsonText)
    {
        try
        {
            var doc = StudioDocument.Parse(jsonText);
            var sb = new System.Text.StringBuilder();
            var fx = doc.Root["effect"];
            if (fx is null) { return "（白板卡：无 effect 字段）"; }
            WriteNode(sb, "effect", fx, 0);
            return sb.ToString();
        }
        catch (Exception ex)
        {
            return "代码 JSON 尚未合法，无法生成结构预览：\n" + ex.Message;
        }
    }

    private static void WriteNode(System.Text.StringBuilder sb, string label, JsonNode? node, int indent)
    {
        var pad = new string(' ', indent * 2);
        switch (node)
        {
            case JsonObject obj:
                sb.AppendLine($"{pad}{label}:");
                foreach (var kv in obj) { WriteNode(sb, kv.Key, kv.Value, indent + 1); }
                break;
            case JsonArray arr:
                sb.AppendLine($"{pad}{label} [{arr.Count}]:");
                for (var i = 0; i < arr.Count; i++) { WriteNode(sb, $"[{i}]", arr[i], indent + 1); }
                break;
            default:
                sb.AppendLine($"{pad}{label}: {node?.ToJsonString() ?? "null"}");
                break;
        }
    }
}

/// <summary>
/// Studio → OpenEngine 游戏的跨进程试打接缝（游戏端 GPT 在 Program.cs 实现同名 --trial 参数契约）。
/// 每次试打在独立临时目录写玩家/对手牌组 JSON，两个 exe 互不引用对方程序集，试打崩溃不影响工坊。
/// </summary>
public static class StudioTrialSeam
{
    public static ProcessStartInfo BuildTrialProcessStartInfo(
        string clientExePath, string runtimePackDir,
        IReadOnlyList<string> playerDeckIds, IReadOnlyList<string>? opponentDeckIds,
        int firstSeat = 0, int openingHandSize = 0, bool headlessVerify = false, string? requestDir = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientExePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimePackDir);
        if (playerDeckIds.Count == 0) { throw new ArgumentException("试打牌组不能为空。", nameof(playerDeckIds)); }

        var dir = requestDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OrC-KSD", "v5", "trial-requests", DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);

        var playerFile = Path.Combine(dir, "player-deck.json");
        File.WriteAllText(playerFile, JsonSerializer.Serialize(playerDeckIds.ToArray()), new UTF8Encoding(false));

        var psi = new ProcessStartInfo
        {
            FileName = clientExePath,
            WorkingDirectory = Path.GetDirectoryName(clientExePath) ?? Environment.CurrentDirectory,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("--trial");
        psi.ArgumentList.Add("--runtime-pack");
        psi.ArgumentList.Add(Path.GetFullPath(runtimePackDir));
        psi.ArgumentList.Add("--player-deck-file");
        psi.ArgumentList.Add(playerFile);
        psi.ArgumentList.Add("--first-seat");
        psi.ArgumentList.Add(firstSeat.ToString(System.Globalization.CultureInfo.InvariantCulture));

        if (opponentDeckIds is { Count: > 0 })
        {
            var opponentFile = Path.Combine(dir, "opponent-deck.json");
            File.WriteAllText(opponentFile, JsonSerializer.Serialize(opponentDeckIds.ToArray()), new UTF8Encoding(false));
            psi.ArgumentList.Add("--opponent-deck-file");
            psi.ArgumentList.Add(opponentFile);
        }
        if (openingHandSize > 0)
        {
            psi.ArgumentList.Add("--hand-size");
            psi.ArgumentList.Add(openingHandSize.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        if (headlessVerify) { psi.ArgumentList.Add("--headless-verify"); }
        return psi;
    }

    /// <summary>定位游戏 Client.exe：环境变量 ORC_CLIENT_EXE 优先，其次工作区兄弟目录默认输出路径。</summary>
    public static string LocateClientExe()
    {
        var env = Environment.GetEnvironmentVariable("ORC_CLIENT_EXE");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) { return env; }
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var d = dir; d is not null; d = d.Parent)
        {
            var candidate = Path.Combine(d.FullName, "OpenEngine-OrC-KSD", "bin", "Debug", "net10.0-windows", "Client.exe");
            if (File.Exists(candidate)) { return candidate; }
            var direct = Path.Combine(d.FullName, "bin", "Debug", "net10.0-windows", "Client.exe");
            if (File.Exists(direct)) { return direct; }
        }
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "bin", "Debug", "net10.0-windows", "Client.exe"));
    }
}

/// <summary>无窗口自检：在独立临时 WorkspaceRoot 里走真实后端闭环，绝不污染用户 %LOCALAPPDATA% 数据。</summary>
public static class StudioBackendSmoke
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
            var proj = service.CreateProject("studio_smoke", "Studio 骨架自检", "0.1.0");
            var cardPath = service.CreateCardInSource(proj.RootPath, "zz_studio_smoke_unit");
            service.SaveCardArtPng(proj.RootPath, "zz_studio_smoke_unit", MakeTinyPng());

            // 保留未知字段、双效果 if/oncePerTurn，仅改 name 和第一个 body
            var withFields = File.ReadAllText(cardPath);
            using (var doc = JsonDocument.Parse(withFields)) { _ = doc.RootElement; }
            var json = JsonNode.Parse(withFields)!.AsObject();
            json["customAuthorField"] = "keep-me";
            json["effect"] = new JsonArray(
                new JsonObject { ["on"] = "deploy", ["oncePerTurn"] = true, ["body"] = "造成伤害(对谁: $enemyHq, 多少: 1)" },
                new JsonObject { ["on"] = "deploy", ["if"] = new JsonObject { ["lhs"] = "$self.lineIndex", ["op"] = ">=", ["rhs"] = 0 }, ["body"] = "造成伤害(对谁: $enemyHq, 多少: 2)" });
            var original = new StudioDocument(json).ToJson();

            var d = StudioDocument.Parse(original);
            d.SetHeadValue("name", JsonValue.Create("骨架改名测试"));
            d.SetFirstBody("造成伤害(对谁: $enemyHq, 多少: 3)");
            var after = JsonNode.Parse(d.ToJson())!.AsObject();
            if (after["customAuthorField"]?.ToString() != "keep-me" || after["effect"]!.AsArray().Count != 2
                || after["effect"]![1]!["if"] is null || after["effect"]![0]!["oncePerTurn"]?.GetValue<bool>() != true)
            {
                throw new InvalidOperationException("StudioDocument 非破坏合并失败（吞掉了额外字段或效果）。");
            }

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

            var runtimeDir = service.BuildRuntimePack();
            var psi = StudioTrialSeam.BuildTrialProcessStartInfo(
                StudioTrialSeam.LocateClientExe(), runtimeDir,
                new[] { "zz_studio_smoke_unit" }, null, firstSeat: 0, requestDir: Path.Combine(temp, "trial-req"), headlessVerify: true);
            if (!psi.ArgumentList.Contains("--trial") || !psi.ArgumentList.Contains("--headless-verify")
                || !File.Exists(psi.ArgumentList[psi.ArgumentList.IndexOf("--player-deck-file") + 1]))
            {
                throw new InvalidOperationException("试打接缝参数组装异常。");
            }

            Console.WriteLine("STUDIO_SMOKE OK nonDestructive=1 packByteExact=1 projectCheck=1 trialSeam=1");
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch { }
        }
    }

    private static byte[] MakeTinyPng()
    {
        using var bmp = new Bitmap(4, 4);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.DarkGreen);
        using var ms = new MemoryStream();
        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        return ms.ToArray();
    }
}
