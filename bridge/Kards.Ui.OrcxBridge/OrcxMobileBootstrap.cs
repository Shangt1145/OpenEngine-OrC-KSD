using System.Security.Cryptography;
using System.Text;

namespace Kards.Ui.OrcxBridge;

/// <summary>移动端/受限环境准备好后的工作区与基础规则包路径。</summary>
public sealed record OrcxMobileWorkspace(string WorkspaceRoot, string BasePackRoot);

/// <summary>
/// 手机端等受限文件系统宿主（APK/IPA 资源只读、应用数据目录可写）的后端启动辅助：
/// 把随包分发的基础规则包同步到可写工作区，再用显式路径创建 <see cref="OrcxV5ContentService"/>。
/// 纯 BCL 实现，不依赖 WinForms / D3D / Windows API。
/// </summary>
public static class OrcxMobileBootstrap
{
    public const string BundledPackFolderName = "kards.core";
    private const string StampFileName = ".bundled-pack.sha256";

    /// <summary>
    /// 确保 <paramref name="workspaceRoot"/> 下有可用的基础规则包副本。
    /// 源目录来自应用安装包解出的只读资源目录；目标目录在应用数据目录内，可写。
    /// 内容变化时自动刷新副本，内容未变时直接复用。
    /// </summary>
    public static OrcxMobileWorkspace Prepare(string workspaceRoot, string bundledBasePackSource)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(bundledBasePackSource);

        var workspace = Path.GetFullPath(workspaceRoot);
        var source = Path.GetFullPath(bundledBasePackSource);
        if (!File.Exists(Path.Combine(source, "rules.pack.json")))
        {
            throw new DirectoryNotFoundException($"内置基础规则包无效（缺少 rules.pack.json）：{source}");
        }

        Directory.CreateDirectory(workspace);
        var target = Path.Combine(workspace, BundledPackFolderName);
        var stampPath = Path.Combine(target, StampFileName);
        var stamp = ComputeStamp(source);
        var upToDate = File.Exists(Path.Combine(target, "rules.pack.json"))
                       && File.Exists(stampPath)
                       && string.Equals(File.ReadAllText(stampPath).Trim(), stamp, StringComparison.Ordinal);
        if (!upToDate)
        {
            MirrorDirectory(source, target, StampFileName);
            File.WriteAllText(stampPath, stamp + Environment.NewLine);
        }

        return new OrcxMobileWorkspace(workspace, target);
    }

    /// <summary>准备移动端工作区并创建内容服务（所有数据落盘在 <paramref name="workspaceRoot"/> 内）。</summary>
    public static OrcxV5ContentService CreateService(string workspaceRoot, string bundledBasePackSource)
    {
        var prepared = Prepare(workspaceRoot, bundledBasePackSource);
        return new OrcxV5ContentService(prepared.BasePackRoot, prepared.WorkspaceRoot);
    }

    private static string ComputeStamp(string source)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var files = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
            .Select(path => (Full: path, Rel: Path.GetRelativePath(source, path).Replace('\\', '/')))
            .OrderBy(item => item.Rel, StringComparer.Ordinal);
        var buffer = new byte[81920];
        foreach (var (full, rel) in files)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(rel));
            using var stream = File.OpenRead(full);
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                hash.AppendData(buffer, 0, read);
            }
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void MirrorDirectory(string source, string target, string stampFileName)
    {
        Directory.CreateDirectory(target);
        var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(source, file);
            expected.Add(rel);
            var dest = Path.Combine(target, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, overwrite: true);
        }

        foreach (var file in Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(target, file);
            if (rel.Equals(stampFileName, StringComparison.OrdinalIgnoreCase) || expected.Contains(rel)) { continue; }
            File.Delete(file);
        }
    }
}
