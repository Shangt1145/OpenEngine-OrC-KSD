using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Kards.Ui.OrcxBridge;

/// <summary>
/// 联机内容指纹：对运行包目录内所有规则相关文件（脚本、data/cards.json、data/card-effects.json、mods/** 等）
/// 按相对路径排序后做 SHA-256。双方指纹一致表示规则与 DIY 卡定义完全一致；不一致时主机仍可开局
/// （客端按主机下发的卡面定义渲染），但主机可选择严格校验拒绝加入。
/// </summary>
public static class OrcxContentFingerprint
{
    public static string Compute(string runtimePackDir)
    {
        var root = Path.GetFullPath(runtimePackDir);
        if (!Directory.Exists(root)) { throw new DirectoryNotFoundException("运行包目录不存在：" + root); }
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(f => (Rel: Path.GetRelativePath(root, f).Replace('\\', '/'), Full: f))
            .Where(x => !x.Rel.StartsWith("bin/", StringComparison.OrdinalIgnoreCase)
                        && !x.Rel.StartsWith("obj/", StringComparison.OrdinalIgnoreCase)
                        && !x.Rel.EndsWith(".cache.json", StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Rel, StringComparer.Ordinal)
            .ToArray();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (rel, full) in files)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(rel + "\n"));
            byte[] bytes;
            try { bytes = File.ReadAllBytes(full); }
            catch (IOException) { hash.AppendData(Encoding.UTF8.GetBytes("io-error\n")); continue; }
            catch (UnauthorizedAccessException) { hash.AppendData(Encoding.UTF8.GetBytes("denied\n")); continue; }
            hash.AppendData(BitConverter.GetBytes(bytes.Length));
            hash.AppendData(bytes);
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>读取运行包 data/cards.json 中所有合法卡牌 id（用于校验客端牌组是否都能在主机规则下找到）。</summary>
    public static IReadOnlySet<string> LoadCardIds(string runtimePackDir)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var path = Path.Combine(Path.GetFullPath(runtimePackDir), "data", "cards.json");
        if (!File.Exists(path)) { return ids; }
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        if (doc.RootElement.ValueKind != JsonValueKind.Array) { return ids; }
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
            {
                var text = id.GetString();
                if (!string.IsNullOrWhiteSpace(text)) { ids.Add(text); }
            }
        }
        return ids;
    }
}
