using System.Text.Json;
using System.Text.Json.Nodes;
using Orc.OrcToolchain;

namespace Kards.Ui.OrcxBridge;

/// <summary>一张 v5 卡牌的索引摘要（工坊列表展示用）。</summary>
public sealed record OrcxCardSummary(
    string CardId,
    string Name,
    string Type,
    string UnitType,
    string Faction,
    int Cost,
    int? Attack,
    int? Defense,
    string Text,
    string SourcePath,
    string Origin,
    string ArtFilePath,
    IReadOnlyList<string>? Errors = null)
{
    public bool Valid => Errors is null || Errors.Count == 0;
}

/// <summary>工坊 `.orcard` / `.orcpak` 编译校验结果。</summary>
public sealed record OrcxCheckReport(bool Ok, IReadOnlyList<string> Errors, IReadOnlyList<OrcxCardSummary> Cards);

/// <summary>
/// v5 内容与 DIY 卡包仓库（纯 .NET，不依赖 Godot / WinForms）：
/// <list type="bullet">
/// <item>源数据只存可编辑的 `.orcard` 与解包后的源目录；</item>
/// <item>`.orcpak` 只在导入/导出时读写，导入前必须过完整性校验；</item>
/// <item>对局用的派生运行期包每次构建到独立临时目录，由 `OrcxRuntime.LoadPack` 直接加载。</item>
/// </list>
/// </summary>
public sealed partial class OrcxV5ContentService
{
    public string BasePackRoot { get; }
    public string WorkspaceRoot { get; }
    public string UserCardsDir => Path.Combine(WorkspaceRoot, "cards");
    public string InstalledPacksDir => Path.Combine(WorkspaceRoot, "packs");
    public string RuntimePacksDir => _runtimePacksDir;

    private readonly object _gate = new();
    private string _runtimePacksDir = "";

    public OrcxV5ContentService(string basePackRoot, string? workspaceRoot = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(basePackRoot);
        var full = Path.GetFullPath(basePackRoot);
        if (!File.Exists(Path.Combine(full, "rules.pack.json")))
        {
            throw new DirectoryNotFoundException($"v5 基础规则包不存在（缺少 rules.pack.json）：{full}");
        }

        BasePackRoot = full;
        WorkspaceRoot = Path.GetFullPath(workspaceRoot ?? DefaultWorkspaceRoot());
        ProjectsDir = Path.Combine(WorkspaceRoot, "projects");
        DecksDir = Path.Combine(WorkspaceRoot, "decks");
        UserTexDir = Path.Combine(WorkspaceRoot, "tex");
        Directory.CreateDirectory(UserCardsDir);
        Directory.CreateDirectory(InstalledPacksDir);
        _runtimePacksDir = Path.Combine(WorkspaceRoot, "runtime");
        try
        {
            Directory.CreateDirectory(_runtimePacksDir);
        }
        catch (UnauthorizedAccessException)
        {
            UseFallbackRuntimePacksDir();
        }
        EnsureExtendedDirectories();
    }

    private void UseFallbackRuntimePacksDir()
    {
        _runtimePacksDir = Path.Combine(AppContext.BaseDirectory, "runtime-cache");
        Directory.CreateDirectory(_runtimePacksDir);
    }

    private string EnsureWritableRuntimePackDir()
    {
        try
        {
            var dir = Path.Combine(_runtimePacksDir, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }
        catch (UnauthorizedAccessException)
        {
            UseFallbackRuntimePacksDir();
            var dir = Path.Combine(_runtimePacksDir, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>标准玩家数据根：%LOCALAPPDATA%\OrC-KSD\v5（不探测可写性）。</summary>
    public static string AppDataWorkspaceRoot()
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OrC-KSD", "v5");

    /// <summary>
    /// 默认玩家数据根：优先 ORC_WORKSPACE_ROOT；其次 %LOCALAPPDATA%\OrC-KSD\v5；
    /// 若 AppData 不可写则退回安装目录下的 data 目录（便携/受限环境无需启动脚本）。
    /// </summary>
    public static string DefaultWorkspaceRoot()
    {
        var overrideRoot = Environment.GetEnvironmentVariable("ORC_WORKSPACE_ROOT");
        if (!string.IsNullOrWhiteSpace(overrideRoot)) { return Path.GetFullPath(overrideRoot); }

        var appData = AppDataWorkspaceRoot();
        if (IsDirectoryWritable(appData)) { return appData; }

        var portable = Path.Combine(AppContext.BaseDirectory, "data");
        if (IsDirectoryWritable(portable)) { return portable; }

        return appData;
    }

    public static bool IsDirectoryWritable(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var probe = Path.Combine(directory, ".write-probe-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch (UnauthorizedAccessException) { return false; }
        catch (IOException) { return false; }
    }

    /// <summary>定位引擎仓库 packages/kards.core：显式参数 → 环境变量 → 从起始目录向上搜索同级 OrC-KSD-github。</summary>
    public static string ResolveBasePackRoot(string? explicitRoot = null, string? startDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitRoot) && File.Exists(Path.Combine(explicitRoot, "rules.pack.json")))
        {
            return Path.GetFullPath(explicitRoot);
        }

        var env = Environment.GetEnvironmentVariable("ORC_V5_CORE_PACK");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(Path.Combine(env, "rules.pack.json")))
        {
            return Path.GetFullPath(env);
        }

        foreach (var start in new[] { AppContext.BaseDirectory, startDirectory, Directory.GetCurrentDirectory() })
        {
            if (string.IsNullOrWhiteSpace(start)) { continue; }
            for (var dir = new DirectoryInfo(Path.GetFullPath(start)); dir is not null; dir = dir.Parent!)
            {
                var bundled = Path.Combine(dir.FullName, "v5", "kards.core");
                if (File.Exists(Path.Combine(bundled, "rules.pack.json"))) { return Path.GetFullPath(bundled); }

                var direct = Path.Combine(dir.FullName, "packages", "kards.core");
                if (File.Exists(Path.Combine(direct, "rules.pack.json"))) { return Path.GetFullPath(direct); }

                var sibling = Path.Combine(dir.FullName, "OrC-KSD-github", "packages", "kards.core");
                if (File.Exists(Path.Combine(sibling, "rules.pack.json"))) { return Path.GetFullPath(sibling); }

                var siblingUpper = Path.Combine(dir.FullName, "..", "OrC-KSD-github", "packages", "kards.core");
                if (File.Exists(Path.Combine(siblingUpper, "rules.pack.json"))) { return Path.GetFullPath(siblingUpper); }

                if (string.Equals(dir.Name, "OrC-KSD-github", StringComparison.OrdinalIgnoreCase))
                {
                    var inRepo = Path.Combine(dir.FullName, "packages", "kards.core");
                    if (File.Exists(Path.Combine(inRepo, "rules.pack.json"))) { return Path.GetFullPath(inRepo); }
                }
            }
        }

        throw new DirectoryNotFoundException(
            "找不到 v5 基础规则包 packages/kards.core（请设置环境变量 ORC_V5_CORE_PACK 或传入规则包路径）。");
    }

    /// <summary>构建基础规则包+动作目录（含已启用工程/已安装包/可选上下文工程 mod）用于 `.orcard` 校验。</summary>
    internal OrcActionCatalog BuildCatalog(IEnumerable<string>? extraModDirs = null, string? contextProjectDir = null)
    {
        var extras = new List<string>();
        if (extraModDirs is not null) { extras.AddRange(extraModDirs); }
        if (!string.IsNullOrWhiteSpace(contextProjectDir))
        {
            extras.Add(Path.Combine(Path.GetFullPath(contextProjectDir), "orc", "mods"));
        }
        var mods = CollectModPaths(extras.Count > 0 ? extras : null);
        return BuildCatalogFromRoots(mods);
    }

    /// <summary>编译新版 C# 风格 Orc 源码为卡片模型 + 旧 JSON 文档模型（Studio 表单/节点图/预览共用）。</summary>
    public OrcxOrcCompileResult CompileOrcSource(string source, string? contextProjectDir = null)
    {
        lock (_gate)
        {
            var catalog = BuildCatalog(extraModDirs: null, contextProjectDir: contextProjectDir);
            var compiled = OrcCardCompiler.CompileAll(source ?? "", catalog);
            var diags = new List<OrcxSourceDiagnostic>();
            foreach (var e in compiled.Errors)
            {
                diags.Add(new OrcxSourceDiagnostic("<orc>", e.Line, 0, e.Code, e.Message));
            }
            if (compiled.Warnings is not null)
            {
                foreach (var w in compiled.Warnings)
                {
                    diags.Add(new OrcxSourceDiagnostic("<orc>", w.Line, 0, w.Code, w.Message, -1, 0, "warning"));
                }
            }
            var doc = compiled.Ok && compiled.Card is not null ? OrcxOrcDocument.ToDiyDocument(compiled.Card) : null;
            return new OrcxOrcCompileResult(compiled.Ok && doc is not null, compiled.Card, doc, diags);
        }
    }

    /// <summary>把旧 JSON .orcard 转成新版 C# 风格 Orc 源码；无法无损表达的字段/步骤写入 diagnostics。</summary>
    public string ConvertJsonToOrcSource(string jsonText, out IReadOnlyList<OrcxSourceDiagnostic> diagnostics, string? contextProjectDir = null)
    {
        lock (_gate)
        {
            var catalog = BuildCatalog(extraModDirs: null, contextProjectDir: contextProjectDir);
            return OrcxOrcDocument.FromJson(jsonText, catalog, out diagnostics);
        }
    }

    public OrcxCheckReport CheckOrcardText(string jsonText, string sourceLabel = "<memory>", string? contextProjectDir = null)
    {
        var catalog = BuildCatalog(extraModDirs: null, contextProjectDir: contextProjectDir);
        return CheckWithCatalog(jsonText, sourceLabel, catalog);
    }

    public OrcxCheckReport CheckOrcardFile(string path, string? contextProjectDir = null)
    {
        if (!File.Exists(path))
        {
            return new OrcxCheckReport(false, new[] { $"文件不存在：{path}" }, Array.Empty<OrcxCardSummary>());
        }
        return CheckOrcardText(File.ReadAllText(path), path, contextProjectDir);
    }

    private static OrcxCheckReport CheckWithCatalog(string text, string sourceLabel, OrcActionCatalog catalog)
    {
        var compiled = OrcCardCompiler.CompileAll(text, catalog);
        if (!compiled.Ok || compiled.Card is null)
        {
            return new OrcxCheckReport(false,
                compiled.Errors.Select(e => (e.Line > 0 ? $"第 {e.Line} 行 " : "") + $"[{e.Code}] {e.Message}").ToArray(),
                Array.Empty<OrcxCardSummary>());
        }
        if (OrcDiyBridge.BuildEffectEntries(compiled.Card, compiled.Effects, out var effectError) is null)
        {
            return new OrcxCheckReport(false, new[] { effectError ?? "效果条目生成失败" }, Array.Empty<OrcxCardSummary>());
        }
        return new OrcxCheckReport(true, Array.Empty<string>(), new[] { ToSummary(compiled.Card, sourceLabel, "DIY", "", catalog) });
    }

    private static OrcxCardSummary ToSummary(OrcCard card, string sourcePath, string origin, string artFile, OrcActionCatalog? catalog)
    {
        var h = card.Head;
        var isUnit = h.Type == "unit";
        return new OrcxCardSummary(
            h.Id, h.Name, isUnit ? "unit" : h.Type, h.UnitTypes.FirstOrDefault() ?? "", h.Faction,
            h.Cost, h.Attack, h.Defense, h.Text, sourcePath, origin, artFile, null);
    }

    /// <summary>
    /// 列出当前生效工作区中的全部 DIY/工程/卡包 `.orcard`（同名覆盖优先级：我的散卡 &gt; 已安装卡包 &gt; 已启用工程）。
    /// </summary>
    public IReadOnlyList<OrcxCardSummary> ListCards(string officialArtDir = "")
    {
        lock (_gate)
        {
            var catalog = BuildCatalog();
            var files = CollectWorkspaceOrcardFiles(); // 已按优先级从低到高排序
            var list = new List<OrcxCardSummary>();
            foreach (var file in files)
            {
                var origin = OriginOf(file);
                try
                {
                    var compiled = OrcCardCompiler.CompileAll(File.ReadAllText(file), catalog);
                    if (!compiled.Ok || compiled.Card is null)
                    {
                        list.RemoveAll(c => c.CardId == Path.GetFileNameWithoutExtension(file) && c.Origin == origin);
                        list.Add(new OrcxCardSummary(Path.GetFileNameWithoutExtension(file), Path.GetFileName(file), "unknown", "", "",
                            0, null, null, "", file, origin, "",
                            compiled.Errors.Select(e => $"[{e.Code}] {e.Message}").ToArray()));
                        continue;
                    }

                    var art = ResolveCardArtFile(file, compiled.Card.Head.Id, compiled.Card.Head.Art, officialArtDir);
                    var summary = ToSummary(compiled.Card, file, origin, art, catalog);
                    list.RemoveAll(c => c.CardId == summary.CardId);
                    list.Add(summary);
                }
                catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException)
                {
                    list.Add(new OrcxCardSummary(Path.GetFileNameWithoutExtension(file), Path.GetFileName(file), "unknown", "", "",
                        0, null, null, "", file, origin, "", new[] { ex.Message }));
                }
            }
            return list.OrderBy(c => OriginRank(c.Origin)).ThenBy(c => c.Cost).ThenBy(c => c.CardId, StringComparer.Ordinal).ToArray();
        }
    }

    private static int OriginRank(string origin) => origin switch { "我的散卡" or "DIY" => 0, "工程" or "工程卡" => 1, _ => 2 };

    /// <summary>返回全部生效卡 id → 自定义插画绝对路径映射（只含有自定义 tex 图的卡，供战斗 ArtLookup 使用）。</summary>
    public IReadOnlyDictionary<string, string> BuildArtMap()
    {
        lock (_gate)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var c in ListCards())
            {
                if (!string.IsNullOrEmpty(c.ArtFilePath) && File.Exists(c.ArtFilePath)) { map[c.CardId] = c.ArtFilePath; }
            }
            // 也允许只往 UserTexDir 放 <cardId>.png 就给任意卡换图（含被覆盖的官方卡）
            if (Directory.Exists(UserTexDir))
            {
                foreach (var file in Directory.EnumerateFiles(UserTexDir))
                {
                    var ext = Path.GetExtension(file).ToLowerInvariant();
                    if (ext is not (".png" or ".webp" or ".jpg" or ".jpeg" or ".avif")) { continue; }
                    var stem = Path.GetFileNameWithoutExtension(file);
                    map[stem] = file;
                }
            }
            return map;
        }
    }

    /// <summary>判断某卡 id 是否被 DIY/工程/卡包覆盖（覆盖卡若无自定义图需避免直接贴印着旧数值的官方整卡图）。</summary>
    public bool IsOverriddenCard(string cardId)
    {
        lock (_gate)
        {
            return CollectWorkspaceOrcardFiles().Any(f =>
            {
                try
                {
                    var node = JsonNode.Parse(File.ReadAllText(f)) as JsonObject;
                    return TextOf(node?["head"] as JsonObject, "id") == cardId;
                }
                catch { return false; }
            });
        }
    }

    /// <summary>导入外部 `.orcard` 到用户卡池（先编译校验，重名卡弹回错误由调用方决定是否覆盖）。</summary>
    public OrcxCardSummary ImportOrcardFile(string sourcePath, bool overwrite = false)
    {
        lock (_gate)
        {
            var report = CheckOrcardFile(sourcePath);
            if (!report.Ok || report.Cards.Count == 0)
            {
                throw new InvalidDataException(string.Join("\n", report.Errors));
            }

            var summary = report.Cards[0];
            var dest = Path.Combine(UserCardsDir, SafeFileName(summary.CardId) + ".orcard");
            if (File.Exists(dest) && !overwrite && !string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException($"用户卡池里已存在同名 id 的卡牌 {summary.CardId}（选择覆盖可替换）。");
            }

            File.Copy(sourcePath, dest, overwrite: true);
            return summary with { SourcePath = dest, Origin = "DIY" };
        }
    }

    internal void SaveOrcard(OrcCard card, string? fileName = null)
    {
        ArgumentNullException.ThrowIfNull(card);
        lock (_gate)
        {
            var report = CheckOrcardText(OrcCardSerializer.ToJsonText(card));
            if (!report.Ok)
            {
                throw new InvalidDataException(string.Join("\n", report.Errors));
            }

            var path = Path.Combine(UserCardsDir, SafeFileName(fileName ?? card.Head.Id) + ".orcard");
            OrcCardSerializer.WriteFile(card, path);
        }
    }

    /// <summary>校验并保存一段 `.orcard` JSON 文本到用户散卡目录（按卡 id 覆盖同名 DIY 卡），返回落盘路径。</summary>
    public string SaveOrcardText(string jsonText)
    {
        lock (_gate)
        {
            var report = CheckOrcardText(jsonText);
            if (!report.Ok || report.Cards.Count == 0)
            {
                throw new InvalidDataException(string.Join("\n", report.Errors));
            }

            var id = SafeFileName(report.Cards[0].CardId);
            Directory.CreateDirectory(UserCardsDir);
            var path = Path.Combine(UserCardsDir, id + ".orcard");
            File.WriteAllText(path, jsonText);
            return path;
        }
    }

    /// <summary>基础规则包自带的官方 `.orcard` 源文件（供「复制官方卡为模板」浏览）。</summary>
    public IReadOnlyList<string> ListBaseOrcardFiles()
    {
        var dir = Path.Combine(BasePackRoot, "orcards");
        return Directory.Exists(dir)
            ? Directory.EnumerateFiles(dir, "*.orcard", SearchOption.TopDirectoryOnly).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray()
            : Array.Empty<string>();
    }

    public void DeleteUserCard(string sourcePath)
    {
        lock (_gate)
        {
            var full = Path.GetFullPath(sourcePath);
            var root = Path.GetFullPath(UserCardsDir) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new UnauthorizedAccessException("只能删除用户散卡目录下的 `.orcard`（已安装卡包请整体卸载）。");
            }
            if (File.Exists(full)) { File.Delete(full); }
        }
    }

    /// <summary>导入 `.orcpak`：先 Verify，再解包到暂存目录，全部成功才替换到 packs/&lt;id&gt;。</summary>
    public string ImportOrcpack(string orcpakPath)
    {
        lock (_gate)
        {
            var verify = OrcPackReader.Verify(orcpakPath);
            if (!verify.Ok || verify.Manifest is null)
            {
                throw new InvalidDataException("orcpak 校验失败：" + string.Join("；", verify.Errors.Select(e => $"{e.Code} {e.Message}")));
            }

            var packId = SafeFileName(string.IsNullOrWhiteSpace(verify.Manifest.Id) ? Path.GetFileNameWithoutExtension(orcpakPath) : verify.Manifest.Id);
            var staging = Path.Combine(InstalledPacksDir, ".staging-" + Guid.NewGuid().ToString("N"));
            try
            {
                var extracted = OrcPackReader.Extract(orcpakPath, staging);
                if (!extracted.Ok)
                {
                    throw new InvalidDataException("orcpak 解包失败：" + string.Join("；", extracted.Errors.Select(e => $"{e.Code} {e.Message}")));
                }

                var finalDir = Path.Combine(InstalledPacksDir, packId);
                var backup = Path.Combine(InstalledPacksDir, ".backup-" + Guid.NewGuid().ToString("N"));
                var hadOld = Directory.Exists(finalDir);
                if (hadOld) { Directory.Move(finalDir, backup); }
                try
                {
                    Directory.Move(staging, finalDir);
                    if (hadOld) { TryDeleteDirectory(backup); }
                }
                catch
                {
                    if (hadOld && !Directory.Exists(finalDir)) { Directory.Move(backup, finalDir); }
                    throw;
                }
            }
            finally
            {
                if (Directory.Exists(staging)) { TryDeleteDirectory(staging); }
            }

            return packId;
        }
    }

    public IReadOnlyList<string> ListInstalledPacks()
    {
        lock (_gate)
        {
            if (!Directory.Exists(InstalledPacksDir)) { return Array.Empty<string>(); }
            return Directory.GetDirectories(InstalledPacksDir)
                .Where(d => !Path.GetFileName(d).StartsWith(".", StringComparison.Ordinal))
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrEmpty(n)).Select(n => n!).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        }
    }

    public void RemoveInstalledPack(string packId)
    {
        lock (_gate)
        {
            var safe = SafeFileName(packId);
            var dir = Path.Combine(InstalledPacksDir, safe);
            if (Directory.Exists(dir)) { TryDeleteDirectory(dir); }
        }
    }

    /// <summary>
    /// 把若干张用户卡（或一个带 `orc/` 的源目录）打包成 `.orcpak`。
    /// </summary>
    /// <summary>导出并校验 `.orcpak`（对 UI 只暴露 BCL 字符串签名，避免 Kards.Ui.dll 引用引擎程序集）；失败抛异常。</summary>
    public string ExportOrcpackFile(IEnumerable<string> orcardPaths, string outputFile, string packId, string version = "0.1.0",
        IEnumerable<string>? modSourceDirs = null, bool includeTex = true, IEnumerable<string>? requires = null)
    {
        var result = ExportOrcpack(orcardPaths, outputFile, packId, version, modSourceDirs, includeTex, requires);
        if (!result.Ok) { throw new InvalidDataException("orcpak 打包校验失败：" + string.Join("；", result.Errors.Select(e => e.Message))); }
        return outputFile;
    }

    internal OrcPackResult ExportOrcpack(IEnumerable<string> orcardPaths, string outputFile, string packId, string version = "0.1.0",
        IEnumerable<string>? modSourceDirs = null, bool includeTex = true, IEnumerable<string>? requires = null)
    {
        lock (_gate)
        {
            string staging;
            try
            {
                staging = Path.Combine(_runtimePacksDir, ".pack-staging-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(staging);
            }
            catch (UnauthorizedAccessException)
            {
                UseFallbackRuntimePacksDir();
                staging = Path.Combine(_runtimePacksDir, ".pack-staging-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(staging);
            }
            var orcDir = Path.Combine(staging, "orc");
            Directory.CreateDirectory(orcDir);
            try
            {
                var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var artNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var src in orcardPaths)
                {
                    if (!File.Exists(src)) { continue; }
                    var name = Path.GetFileName(src);
                    if (!usedNames.Add(name)) { name = Guid.NewGuid().ToString("N")[..6] + "-" + name; }
                    File.Copy(src, Path.Combine(orcDir, name), overwrite: true);

                    if (!includeTex) { continue; }
                    var head = (JsonNode.Parse(File.ReadAllText(src)) as JsonObject)?["head"] as JsonObject;
                    var cardId = TextOf(head, "id") ?? Path.GetFileNameWithoutExtension(src);
                    var artId = TextOf(head, "art") is { Length: > 0 } a ? a : cardId;
                    var artFile = ResolveCardArtFile(src, cardId, artId, "");
                    if (!string.IsNullOrEmpty(artFile) && File.Exists(artFile))
                    {
                        var texName = artId + Path.GetExtension(artFile).ToLowerInvariant();
                        if (artNames.Add(texName))
                        {
                            var texDir = Path.Combine(staging, "tex");
                            Directory.CreateDirectory(texDir);
                            File.Copy(artFile, Path.Combine(texDir, texName), overwrite: true);
                        }
                    }
                }

                if (modSourceDirs is not null)
                {
                    foreach (var modDir in modSourceDirs)
                    {
                        if (!Directory.Exists(modDir)) { continue; }
                        var clean = modDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                        CopyDirectory(modDir, Path.Combine(orcDir, "mods", SafeFileName(Path.GetFileName(clean))));
                    }
                }

                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputFile))!);
                return OrcPackWriter.Pack(staging, Path.GetFullPath(outputFile),
                    new OrcPackOptions
                    {
                        Id = packId, Version = version, IncludeTex = includeTex,
                        Requires = requires?.ToList() ?? new List<string>(),
                    });
            }
            finally
            {
                if (Directory.Exists(staging)) { TryDeleteDirectory(staging); }
            }
        }
    }

    /// <summary>
    /// 为一场对局构建独立运行期规则包目录：基础脚本 + 基础运行期表 + 用户/卡包/指定 `.orcard` 覆盖合并 + mod 目录。
    /// `world.json` 中 `resourcesPerTurn` 置 0（KARDS 1~12 指挥点槽曲线由对局桥在回合推进后精确设定）。
    /// 编译失败抛 `InvalidDataException`，不会留下半可用包。
    /// </summary>
    public string BuildRuntimePack(IEnumerable<string>? extraOrcardPaths = null, IEnumerable<string>? extraModDirs = null)
    {
        var dir = EnsureWritableRuntimePackDir();
        try
        {
            // 1) 规则脚本（排除 mods 与 orcards 源目录）与规则清单
            foreach (var file in Directory.EnumerateFiles(BasePackRoot, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(BasePackRoot, file);
                var top = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
                if (top.Equals("mods", StringComparison.OrdinalIgnoreCase)
                    || top.Equals("orcards", StringComparison.OrdinalIgnoreCase)
                    || top.Equals("data", StringComparison.OrdinalIgnoreCase)
                    || top.Equals("bin", StringComparison.OrdinalIgnoreCase)
                    || top.Equals("obj", StringComparison.OrdinalIgnoreCase)
                    || top.StartsWith(".", StringComparison.Ordinal)) { continue; }

                var dest = Path.Combine(dir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(file, dest, overwrite: true);
            }

            Directory.CreateDirectory(Path.Combine(dir, "data"));
            foreach (var name in new[] { "rules.pack.json" })
            {
                File.Copy(Path.Combine(BasePackRoot, name), Path.Combine(dir, name), overwrite: true);
            }

            var worldJson = JsonNode.Parse(File.ReadAllText(Path.Combine(BasePackRoot, "data", "world.json")))!.AsObject();
            worldJson["resourcesPerTurn"] = 0;
            File.WriteAllText(Path.Combine(dir, "data", "world.json"), worldJson.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            foreach (var dataName in new[] { "packs.json" })
            {
                var src = Path.Combine(BasePackRoot, "data", dataName);
                if (File.Exists(src)) { File.Copy(src, Path.Combine(dir, "data", dataName), overwrite: true); }
            }

            // 2) 收集 mod：已启用工程、我的散卡 mods、已安装卡包与显式 mod 目录 → 各自独立子目录拷入运行期 mods/，
            //    保证 signal-whitelist.json 互不覆盖；随后直接用运行目录 mods/ 构建合并动作目录，做到校验与运行完全一致。
            var modRoots = new List<string>();
            foreach (var proj in ListProjects().Where(p => p.Enabled))
            {
                if (Directory.Exists(proj.ModsDir)) { modRoots.Add(proj.ModsDir); }
            }
            var userMods = Path.Combine(UserCardsDir, "mods");
            if (Directory.Exists(userMods)) { modRoots.Add(userMods); }
            foreach (var packDir in InstalledPackDirs())
            {
                var pakMods = Path.Combine(packDir, "orc", "mods");
                if (Directory.Exists(pakMods)) { modRoots.Add(pakMods); }
            }
            if (extraModDirs is not null) { modRoots.AddRange(extraModDirs.Where(d => !string.IsNullOrWhiteSpace(d) && Directory.Exists(d))); }

            var runtimeModsDir = Path.Combine(dir, "mods");
            for (var i = 0; i < modRoots.Count; i++)
            {
                var sub = Path.Combine(runtimeModsDir, $"m{i:D3}_" + SafeFileName(Path.GetFileName(modRoots[i].TrimEnd(Path.DirectorySeparatorChar))));
                CopyDirectory(modRoots[i], sub);
            }

            var catalog = Directory.Exists(runtimeModsDir)
                ? BuildCatalogFromRoots(new[] { runtimeModsDir })
                : BuildCatalog();

            var cardsArray = JsonNode.Parse(File.ReadAllText(Path.Combine(BasePackRoot, "data", "cards.json")))!.AsArray();
            var effectsArray = JsonNode.Parse(File.ReadAllText(Path.Combine(BasePackRoot, "data", "card-effects.json")))!.AsArray();

            var diyFiles = new List<string>();
            diyFiles.AddRange(CollectWorkspaceOrcardFiles());
            if (extraOrcardPaths is not null)
            {
                diyFiles.AddRange(extraOrcardPaths.Where(File.Exists));
            }

            var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var labeledSources = new List<(string SourceLabel, string JsonText)>();
            foreach (var path in diyFiles)
            {
                var full = Path.GetFullPath(path);
                if (!seenFiles.Add(full)) { continue; }
                labeledSources.Add(($"{Path.GetFileName(Path.GetDirectoryName(full))}/{Path.GetFileName(full)}", File.ReadAllText(full)));
            }

            var merge = OrcRuntimeTableMerger.Merge(cardsArray, effectsArray, labeledSources, catalog, "DIY");
            if (!merge.Ok)
            {
                throw new InvalidDataException("DIY 卡牌编译失败：\n" + string.Join("\n",
                    merge.Errors.Select(e => $"{e.Source} 第 {e.Line} 行 [{e.Code}] {e.Message}")));
            }

            File.WriteAllText(Path.Combine(dir, "data", "cards.json"), merge.Cards.ToJsonString());
            File.WriteAllText(Path.Combine(dir, "data", "card-effects.json"), merge.Effects.ToJsonString());

            return dir;
        }
        catch
        {
            TryDeleteDirectory(dir);
            throw;
        }
    }

    public void CleanupRuntimePack(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) { return; }
        try
        {
            var full = Path.GetFullPath(dir);
            var root = Path.GetFullPath(RuntimePacksDir) + Path.DirectorySeparatorChar;
            if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && Directory.Exists(full))
            {
                TryDeleteDirectory(full);
            }
        }
        catch { /* 清理失败不影响退出 */ }
    }

    /// <summary>按优先级从低到高返回生效的 .orcard 源文件：已启用工程 → 已安装卡包 → 我的散卡。</summary>
    private List<string> CollectWorkspaceOrcardFiles()
    {
        var list = new List<string>();
        foreach (var proj in ListProjects().Where(p => p.Enabled).OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase))
        {
            list.AddRange(ListOrcardFilesUnder(proj.OrcDir).Where(f => !IsBlankOrcardFile(f)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
        }
        foreach (var packDir in InstalledPackDirs().OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            list.AddRange(ListOrcardFilesUnder(Path.Combine(packDir, "orc")).Where(f => !IsBlankOrcardFile(f)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
        }
        if (Directory.Exists(UserCardsDir))
        {
            list.AddRange(Directory.EnumerateFiles(UserCardsDir, "*.orcard", SearchOption.TopDirectoryOnly)
                .Where(f => !IsBlankOrcardFile(f))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
        }
        return list;
    }

    private static bool IsBlankOrcardFile(string path)
    {
        try { return string.IsNullOrWhiteSpace(File.ReadAllText(path)); }
        catch { return true; }
    }

    private IEnumerable<string> InstalledPackDirs()
        => Directory.Exists(InstalledPacksDir)
            ? Directory.GetDirectories(InstalledPacksDir).Where(d => !Path.GetFileName(d).StartsWith(".", StringComparison.Ordinal))
            : Array.Empty<string>();

    private string OriginOf(string file)
    {
        var full = Path.GetFullPath(file);
        if (full.StartsWith(Path.GetFullPath(UserCardsDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) { return "DIY"; }
        if (full.StartsWith(Path.GetFullPath(InstalledPacksDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) { return "卡包"; }
        return "工程";
    }

    private string ResolveCardArtFile(string orcardPath, string cardId, string? artId = null, string officialArtDir = "")
    {
        var key = string.IsNullOrWhiteSpace(artId) ? cardId : artId!;
        var exts = new[] { ".png", ".webp", ".jpg", ".jpeg", ".avif" };
        var texDirs = new List<string>();

        if (!string.IsNullOrEmpty(orcardPath))
        {
            for (var probe = new DirectoryInfo(Path.GetDirectoryName(orcardPath)!); probe is not null; probe = probe.Parent)
            {
                if (File.Exists(Path.Combine(probe.FullName, ProjectMetaFileName)))
                {
                    texDirs.Add(Path.Combine(probe.FullName, "tex"));
                    break;
                }
                if (probe.FullName.Equals(Path.GetFullPath(UserCardsDir), StringComparison.OrdinalIgnoreCase))
                {
                    texDirs.Add(UserTexDir);
                    break;
                }
                if (probe.Parent is not null && probe.Parent.FullName.Equals(Path.GetFullPath(InstalledPacksDir), StringComparison.OrdinalIgnoreCase))
                {
                    texDirs.Add(Path.Combine(probe.FullName, "tex"));
                    break;
                }
            }
        }
        // 用户全局 tex（散卡插画或覆盖官方卡换图）始终在候选中
        texDirs.Add(UserTexDir);

        foreach (var tex in texDirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(tex)) { continue; }
            foreach (var stem in new[] { key, cardId }.Distinct(StringComparer.Ordinal))
            {
                foreach (var ext in exts)
                {
                    var candidate = Path.Combine(tex, stem + ext);
                    if (File.Exists(candidate)) { return candidate; }
                }
            }
        }

        if (!string.IsNullOrEmpty(officialArtDir))
        {
            var official = Path.Combine(officialArtDir, cardId + ".png");
            if (File.Exists(official)) { return official; }
        }
        return "";
    }

    private List<string> CollectModPaths(IEnumerable<string>? extraModDirs = null, string? excludeProjectModsRoot = null)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string dir)
        {
            if (!Directory.Exists(dir)) { return; }
            var full = Path.GetFullPath(dir);
            if (excludeProjectModsRoot is not null && full.Equals(Path.GetFullPath(excludeProjectModsRoot), StringComparison.OrdinalIgnoreCase)) { return; }
            if (seen.Add(full)) { list.Add(full); }
        }

        foreach (var proj in ListProjects().Where(p => p.Enabled)) { Add(proj.ModsDir); }
        Add(Path.Combine(UserCardsDir, "mods"));
        foreach (var packDir in InstalledPackDirs()) { Add(Path.Combine(packDir, "orc", "mods")); }
        if (extraModDirs is not null)
        {
            foreach (var raw in extraModDirs)
            {
                if (string.IsNullOrWhiteSpace(raw)) { continue; }
                if (Directory.Exists(raw)) { Add(raw); }
                else if (File.Exists(raw)) { var full = Path.GetFullPath(raw); if (seen.Add(full)) { list.Add(full); } }
            }
        }
        return list;
    }

    private static string SafeFileName(string raw)
    {
        var chars = raw.Select(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.' ? c : '_').ToArray();
        var name = new string(chars).Trim('.');
        return string.IsNullOrWhiteSpace(name) ? Guid.NewGuid().ToString("N")[..8] : name;
    }

    private static string? TextOf(JsonNode? node, string key)
        => node is JsonObject obj && obj.TryGetPropertyValue(key, out var v) && v is JsonValue val && val.TryGetValue<string>(out var s) ? s : null;

    private static bool Upsert(JsonArray array, JsonObject value, Func<JsonNode?, bool> matches)
    {
        for (var i = 0; i < array.Count; i++)
        {
            if (matches(array[i]))
            {
                array[i] = value;
                return true;
            }
        }
        array.Add(value);
        return false;
    }

    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(file);
            if (name.EndsWith(".uid", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".import", StringComparison.OrdinalIgnoreCase)) { continue; }
            File.Copy(file, Path.Combine(destDir, name), overwrite: true);
        }
        foreach (var sub in Directory.GetDirectories(sourceDir, "*", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(sub);
            if (name is "bin" or "obj" or ".git" or ".godot") { continue; }
            CopyDirectory(sub, Path.Combine(destDir, name));
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
                }
                Directory.Delete(path, recursive: true);
            }
        }
        catch { /* 留待系统清理 */ }
    }
}
