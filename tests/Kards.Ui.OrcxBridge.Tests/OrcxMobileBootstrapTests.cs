using Kards.Ui.OrcxBridge;
using Orc.Orcx;
using Xunit;

namespace Kards.Ui.OrcxBridge.Tests;

public class OrcxMobileBootstrapTests
{
    private static string BasePack() => OrcxV5ContentService.ResolveBasePackRoot();

    [Fact]
    public void CreateService_extracts_pack_into_writable_workspace_and_runs_runtime()
    {
        var root = Path.Combine(Path.GetTempPath(), "orc-mobile-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var workspace = Path.Combine(root, "app-data");
            var service = OrcxMobileBootstrap.CreateService(workspace, BasePack());

            Assert.Equal(Path.GetFullPath(workspace), service.WorkspaceRoot);
            Assert.Equal(Path.Combine(Path.GetFullPath(workspace), OrcxMobileBootstrap.BundledPackFolderName), service.BasePackRoot);
            Assert.True(File.Exists(Path.Combine(service.BasePackRoot, "rules.pack.json")));
            Assert.NotEmpty(service.GetCardPool());

            var deckPath = service.SaveV5Deck("mobile", new[] { "1_infantry_regiment" });
            Assert.StartsWith(Path.GetFullPath(service.DecksDir), Path.GetFullPath(deckPath), StringComparison.OrdinalIgnoreCase);

            var pack = service.BuildRuntimePack();
            try
            {
                Assert.StartsWith(Path.GetFullPath(service.RuntimePacksDir), Path.GetFullPath(pack), StringComparison.OrdinalIgnoreCase);
                var runtime = new OrcxRuntime().LoadPack(pack);
                Assert.True(runtime.HasAction("std.miniGame"));
                Assert.True(runtime.HasMiniGame("fps_cage"));
            }
            finally
            {
                service.CleanupRuntimePack(pack);
            }
        }
        finally
        {
            if (Directory.Exists(root)) { Directory.Delete(root, recursive: true); }
        }
    }

    [Fact]
    public void Prepare_refreshes_copy_when_bundled_source_changes()
    {
        var root = Path.Combine(Path.GetTempPath(), "orc-mobile-refresh-" + Guid.NewGuid().ToString("N"));
        try
        {
            var source = Path.Combine(root, "apk-assets", "kards.core");
            CopyDirectory(BasePack(), source);
            var workspace = Path.Combine(root, "app-data");

            var first = OrcxMobileBootstrap.Prepare(workspace, source);
            var scriptRel = Path.Combine("actions", "minigame.orcx");
            var targetScript = Path.Combine(first.BasePackRoot, scriptRel);
            var sourceScript = Path.Combine(source, scriptRel);
            var before = File.ReadAllText(targetScript);

            File.AppendAllText(sourceScript, "\n// mobile refresh probe\n");
            var second = OrcxMobileBootstrap.Prepare(workspace, source);

            Assert.Equal(first.BasePackRoot, second.BasePackRoot);
            Assert.NotEqual(before, File.ReadAllText(Path.Combine(second.BasePackRoot, scriptRel)));
            Assert.Equal(File.ReadAllText(sourceScript), File.ReadAllText(targetScript));
        }
        finally
        {
            if (Directory.Exists(root)) { Directory.Delete(root, recursive: true); }
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(source, file);
            var dest = Path.Combine(target, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, overwrite: true);
        }
    }
}
