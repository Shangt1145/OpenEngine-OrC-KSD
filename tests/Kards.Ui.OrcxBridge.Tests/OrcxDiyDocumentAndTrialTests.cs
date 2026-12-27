using System.Text.Json.Nodes;
using Kards.Ui.OrcxBridge;
using Xunit;

namespace Kards.Ui.OrcxBridge.Tests;

public class OrcxDiyDocumentTests
{
    private static OrcxDiyDocument SampleDoc() => OrcxDiyDocument.Parse("""
    {
      "format": "orcard/1",
      "head": { "id": "zz_doc_test", "name": "文档测试", "type": "unit", "cost": 2, "opCost": 1, "attack": 2, "defense": 3, "faction": "Germany", "rarity": "Standard" },
      "effect": [
        { "on": "deploy", "body": "造成伤害(对谁: $enemyHq, 多少: 1)", "oncePerTurn": true, "customFx": "keep-1" },
        { "on": "destruction", "if": { "lhs": "$self.lineIndex", "op": ">=", "rhs": 0 }, "body": "抽牌(谁: $ownerSeat, 数量: 1)" }
      ],
      "customRoot": { "author": "keep-root" }
    }
    """);

    [Fact]
    public void SetFirstBody_PreservesOtherEffectsAndUnknownFields()
    {
        var doc = SampleDoc();
        doc.SetFirstBody("造成伤害(对谁: $enemyHq, 多少: 2)");
        doc.SetHeadValue("name", JsonValue.Create("改名"));

        var root = JsonNode.Parse(doc.ToJson())!.AsObject();
        Assert.Equal("keep-root", root["customRoot"]!["author"]?.ToString());
        Assert.Equal("改名", root["head"]!["name"]?.ToString());
        Assert.Equal(2, root["effect"]!.AsArray().Count);
        Assert.Equal("keep-1", root["effect"]![0]!["customFx"]?.ToString());
        Assert.True(root["effect"]![0]!["oncePerTurn"]?.GetValue<bool>());
        Assert.NotNull(root["effect"]![1]!["if"]);
        Assert.Contains("抽牌", root["effect"]![1]!["body"]?.ToString());
    }

    [Fact]
    public void SetEffectSteps_RemovesBodyAndKeepsOtherFields()
    {
        var doc = SampleDoc();
        var steps = new JsonArray(new JsonObject
        {
            ["op"] = "std.damage",
            ["args"] = new JsonObject { ["target"] = "$enemyHq", ["amount"] = 2 },
        });
        doc.SetEffectSteps(0, steps);

        var effects = doc.GetEffects();
        Assert.Null(effects[0]["body"]);
        Assert.NotNull(effects[0]["steps"]);
        Assert.True(effects[0]["oncePerTurn"]?.GetValue<bool>());
        Assert.Equal("keep-1", effects[0]["customFx"]?.ToString());
        Assert.NotNull(doc.GetEffectSteps(0));
        Assert.Contains("抽牌", doc.GetEffectBody(1));
    }

    [Fact]
    public void SetEffectBody_RemovesStepsAndKeepsOtherFields()
    {
        var doc = SampleDoc();
        doc.SetEffectSteps(0, new JsonArray(new JsonObject { ["op"] = "std.draw", ["args"] = new JsonObject() }));
        doc.SetEffectBody(0, "抽牌(谁: $ownerSeat, 数量: 2)");

        var effects = doc.GetEffects();
        Assert.Null(effects[0]["steps"]);
        Assert.Equal("抽牌(谁: $ownerSeat, 数量: 2)", effects[0]["body"]?.ToString());
        Assert.True(effects[0]["oncePerTurn"]?.GetValue<bool>());
        Assert.Equal("keep-1", effects[0]["customFx"]?.ToString());
    }

    [Fact]
    public void StructurePreview_ContainsEffectTree()
    {
        var text = OrcxDiyStructurePreview.Build(SampleDoc().ToJson());
        Assert.Contains("effect", text);
        Assert.Contains("customFx", text);
    }
}

public class OrcxTrialCliTests
{
    private static string TempDir()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "test-trial", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void LauncherArgs_ParseBackToSameRequest()
    {
        var dir = TempDir();
        var runtimePack = OrcxV5ContentService.ResolveBasePackRoot();
        var psi = OrcxTrialLauncher.BuildTrialProcessStartInfo(
            "Client.exe", runtimePack,
            new[] { "a", "b", "a" }, new[] { "c" },
            firstSeat: 1, openingHandSize: 5, headlessVerify: true, requestDir: dir);

        var request = OrcxTrialCli.Parse(psi.ArgumentList.ToList());
        Assert.NotNull(request);
        Assert.Equal(Path.GetFullPath(runtimePack), request!.RuntimePackDir);
        Assert.Equal(new[] { "a", "b", "a" }, request.PlayerDeckIds);
        Assert.Equal(new[] { "c" }, request.OpponentDeckIds);
        Assert.Equal(1, request.FirstSeat);
        Assert.Equal(5, request.OpeningHandSize);
        Assert.True(request.HeadlessVerify);

        var options = request.ToMatchOptions(defaultOpeningHandSize: 4);
        Assert.Equal(request.RuntimePackDir, options.RuntimePackDir);
        Assert.Equal(1, options.FirstPlayerSeat);
        Assert.Equal(5, options.OpeningHandSize);
        Assert.Equal(3, options.PlayerDeckCardIds!.Count);
    }

    [Fact]
    public void ToMatchOptions_DefaultsAndRandomSeat()
    {
        var runtimePack = OrcxV5ContentService.ResolveBasePackRoot();
        var req = new OrcxTrialLaunchRequest(runtimePack, new[] { "a" }, null, -1, 0, false);
        var options = req.ToMatchOptions(defaultOpeningHandSize: 4);
        Assert.InRange(options.FirstPlayerSeat, 0, 1);
        Assert.Equal(4, options.OpeningHandSize);
        Assert.Null(options.OpponentDeckCardIds);
    }

    [Fact]
    public void NonTrialArgs_ReturnNull()
    {
        Assert.Null(OrcxTrialCli.Parse(new[] { "--verify" }));
        Assert.False(OrcxTrialCli.IsTrialInvocation(new[] { "--verify-match" }));
    }

    [Fact]
    public void MissingOrInvalidArgs_ThrowInvalidData()
    {
        var dir = TempDir();
        var deckFile = Path.Combine(dir, "deck.json");
        File.WriteAllText(deckFile, "[\"a\"]");

        Assert.Throws<InvalidDataException>(() => OrcxTrialCli.Parse(new[] { "--trial", "--player-deck-file", deckFile }));
        Assert.Throws<InvalidDataException>(() => OrcxTrialCli.Parse(new[] { "--trial", "--runtime-pack", dir, "--player-deck-file", deckFile, "--first-seat", "5" }));
        Assert.Throws<InvalidDataException>(() => OrcxTrialCli.Parse(new[] { "--trial", "--runtime-pack", dir, "--player-deck-file", deckFile, "--hand-size", "-1" }));
        Assert.Throws<InvalidDataException>(() => OrcxTrialCli.Parse(new[] { "--trial", "--runtime-pack", dir, "--player-deck-file", Path.Combine(dir, "missing.json") }));

        File.WriteAllText(deckFile, "[]");
        Assert.Throws<InvalidDataException>(() => OrcxTrialCli.Parse(new[] { "--trial", "--runtime-pack", dir, "--player-deck-file", deckFile }));
    }

    [Fact]
    public void Launcher_RejectsEmptyDeck()
    {
        var dir = TempDir();
        Assert.Throws<ArgumentException>(() => OrcxTrialLauncher.BuildTrialProcessStartInfo(
            "Client.exe", dir, Array.Empty<string>(), null, requestDir: dir));
    }

    [Fact]
    public void TryLocateClientExe_FindsReleasePackageRootFromStudioSubdir()
    {
        // 发布包布局：<包根>\Client.exe + <包根>\studio\OrC.Studio.exe
        var pkg = Path.Combine(TempDir(), "pkg");
        var studio = Path.Combine(pkg, "studio");
        Directory.CreateDirectory(studio);
        var expected = Path.Combine(pkg, "Client.exe");
        File.WriteAllBytes(expected, Array.Empty<byte>());

        Assert.True(OrcxTrialLauncher.TryLocateClientExe(out var found, studio));
        Assert.Equal(expected, found);
        Assert.Equal(expected, OrcxTrialLauncher.LocateClientExe(studio));
    }

    [Fact]
    public void TryLocateClientExe_FindsOpenEngineReleaseBinFromNestedStudio()
    {
        var root = Path.Combine(TempDir(), "repo");
        var releaseBin = Path.Combine(root, "OpenEngine-OrC-KSD", "bin", "Release", "net10.0-windows");
        Directory.CreateDirectory(releaseBin);
        var expected = Path.Combine(releaseBin, "Client.exe");
        File.WriteAllBytes(expected, Array.Empty<byte>());
        var studio = Path.Combine(root, "OpenEngine-OrC-KSD", "studio", "bin", "Debug", "net8.0-windows");
        Directory.CreateDirectory(studio);

        Assert.True(OrcxTrialLauncher.TryLocateClientExe(out var found, studio));
        Assert.Equal(expected, found);
    }

    [Fact]
    public void TryLocateClientExe_MissingReturnsFalseAndLocateThrowsClearError()
    {
        // 系统临时目录不含任何 Client.exe；旧实现会凭空拼出 ..\..\..\..\bin\Debug\...\Client.exe（如 C:\Users\bin\...）
        var root = Path.Combine(Path.GetTempPath(), "orc-wb-locate-" + Guid.NewGuid().ToString("N"), "a", "b", "studio");
        Directory.CreateDirectory(root);
        var previous = Environment.GetEnvironmentVariable("ORC_CLIENT_EXE");
        try
        {
            Environment.SetEnvironmentVariable("ORC_CLIENT_EXE", null);
            Assert.False(OrcxTrialLauncher.TryLocateClientExe(out var found, root));
            Assert.Equal("", found);

            var ex = Assert.Throws<FileNotFoundException>(() => OrcxTrialLauncher.LocateClientExe(root));
            Assert.Contains("ORC_CLIENT_EXE", ex.Message);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ORC_CLIENT_EXE", previous);
            try { Directory.Delete(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(root)!)!)!, true); } catch { }
        }
    }

    [Fact]
    public void TryLocateClientExe_EnvOverrideWinsOverPackageLayout()
    {
        var root = Path.Combine(Path.GetTempPath(), "orc-wb-env-" + Guid.NewGuid().ToString("N"));
        var studio = Path.Combine(root, "pkg", "studio");
        Directory.CreateDirectory(studio);
        File.WriteAllBytes(Path.Combine(root, "pkg", "Client.exe"), Array.Empty<byte>());
        var envExe = Path.Combine(root, "CustomClient.exe");
        File.WriteAllBytes(envExe, Array.Empty<byte>());
        var previous = Environment.GetEnvironmentVariable("ORC_CLIENT_EXE");
        try
        {
            Environment.SetEnvironmentVariable("ORC_CLIENT_EXE", envExe);
            Assert.True(OrcxTrialLauncher.TryLocateClientExe(out var found, studio));
            Assert.Equal(Path.GetFullPath(envExe), found);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ORC_CLIENT_EXE", previous);
            try { Directory.Delete(root, true); } catch { }
        }
    }
}

public class OrcxResourceMathTests
{
    [Theory]
    [InlineData(3, 5, 4, 5)]
    [InlineData(5, 5, 2, 5)]
    [InlineData(6, 5, 2, 8)]
    [InlineData(2, 5, 0, 2)]
    [InlineData(0, 0, 3, 0)]
    [InlineData(0, 5, 3, 3)]
    public void RefundResources_RespectsCapAndKeepsOverflow(int current, int cap, int refund, int expected)
    {
        Assert.Equal(expected, OrcxResourceMath.RefundResources(current, cap, refund));
    }
}
