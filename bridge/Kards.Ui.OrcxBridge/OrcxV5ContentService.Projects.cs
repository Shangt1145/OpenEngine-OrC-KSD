using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Orc.OrcToolchain;

namespace Kards.Ui.OrcxBridge;

/// <summary>
/// 完整 DIY 保存 / 打包 / 解包与代码工坊后端（部分类）：
/// - 工程目录：project.orcdiy.json（作者元信息，不进 .orcpak）+ orc/（.orcard 与 mods/）+ tex/（卡图插画）；
/// - 打包：先整包校验，再在临时 staging 用 OrcPackWriter 打包 orc/ 与可选 tex/，原文件字节原样入包；
/// - 解包：纯解包逐字节还原 orc/ 与 tex/（不写 pack.json）；解包为工程时额外补一份可编辑的 project.orcdiy.json；
/// - 代码源编辑：支持 .orcard / .orcx / signal-whitelist.json / mod data JSON 的未保存内容预校验（含临时替换编译）。
/// </summary>
public sealed partial class OrcxV5ContentService
{
    public const string ProjectMetaFormat = "orcdiy-project/1";
    public const string ProjectMetaFileName = "project.orcdiy.json";
    private const string ProjectRegistryFileName = "projects.json";
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public string ProjectsDir { get; }
    public string DecksDir { get; }
    public string UserTexDir { get; }

    private string ProjectsRegistryPath => Path.Combine(WorkspaceRoot, ProjectRegistryFileName);

    private void EnsureExtendedDirectories()
    {
        Directory.CreateDirectory(ProjectsDir);
        Directory.CreateDirectory(DecksDir);
        Directory.CreateDirectory(UserTexDir);
    }

    // ──────────────────────────────────────────────────────────────
    // 工程列表、创建、打开、元信息与启用状态
    // ──────────────────────────────────────────────────────────────

    public IReadOnlyList<OrcxProjectInfo> ListProjects()
    {
        lock (_gate)
        {
            var entries = ReadProjectRegistry();
            foreach (var dir in Directory.Exists(ProjectsDir)
                         ? Directory.EnumerateDirectories(ProjectsDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
                         : Enumerable.Empty<string>())
            {
                var meta = Path.Combine(dir, ProjectMetaFileName);
                if (!File.Exists(meta)) { continue; }
                var full = Path.GetFullPath(dir);
                if (entries.All(e => !PathEquals(e.Path, full))) { entries.Add((full, true)); }
            }

            var result = new List<OrcxProjectInfo>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (path, enabled) in entries)
            {
                if (!seen.Add(path) || !Directory.Exists(path) || !File.Exists(Path.Combine(path, ProjectMetaFileName))) { continue; }
                try { result.Add(BuildProjectInfo(path, enabled)); }
                catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException) { }
            }
            return result.OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }

    public OrcxProjectInfo CreateProject(string id, string name, string version = "0.1.0", string? customProjectDir = null)
    {
        lock (_gate)
        {
            ValidatePackId(id);
            var root = Path.GetFullPath(customProjectDir ?? Path.Combine(ProjectsDir, SafeFileName(id)));
            GuardProjectRootSafety(root);

            if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any()
                && !File.Exists(Path.Combine(root, ProjectMetaFileName)))
            {
                throw new InvalidDataException($"目标目录非空且不是已有 v5 工程：{root}\n请选择一个空文件夹，或直接用「打开工程」。");
            }

            Directory.CreateDirectory(Path.Combine(root, "orc", "cards"));
            Directory.CreateDirectory(Path.Combine(root, "tex"));
            Directory.CreateDirectory(Path.Combine(root, "orc", "mods"));

            if (!File.Exists(Path.Combine(root, ProjectMetaFileName)))
            {
                WriteProjectMetaFile(root, id.Trim(), string.IsNullOrWhiteSpace(name) ? id.Trim() : name.Trim(), version.Trim(), Array.Empty<string>(), "1.0", "");
            }
            SetProjectEnabled(root, enabled: true);
            return BuildProjectInfo(root, enabled: true);
        }
    }

    public OrcxProjectInfo OpenProject(string projectDir, bool ensureRegistered = true)
    {
        lock (_gate)
        {
            var root = Path.GetFullPath(projectDir);
            if (!Directory.Exists(root)) { throw new DirectoryNotFoundException($"工程目录不存在：{root}"); }
            var metaPath = Path.Combine(root, ProjectMetaFileName);
            if (!File.Exists(metaPath))
            {
                var orc = Path.Combine(root, "orc");
                if (!Directory.Exists(orc)) { throw new InvalidDataException($"目录里既没有 {ProjectMetaFileName} 也没有 orc/ 文件夹，不是 v5 工程：{root}"); }
                Directory.CreateDirectory(Path.Combine(root, "tex"));
                var fallbackId = SafeFileName(Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar)));
                WriteProjectMetaFile(root, fallbackId, fallbackId, "0.1.0", Array.Empty<string>(), "1.0", "");
            }

            if (ensureRegistered)
            {
                var entries = ReadProjectRegistry();
                if (entries.All(e => !PathEquals(e.Path, root))) { entries.Add((root, true)); WriteProjectRegistry(entries); }
            }
            var enabled = ReadProjectRegistry().FirstOrDefault(e => PathEquals(e.Path, root)).Enabled;
            return BuildProjectInfo(root, enabled);
        }
    }

    public void SetProjectEnabled(string projectRoot, bool enabled)
    {
        lock (_gate)
        {
            var full = Path.GetFullPath(projectRoot);
            var entries = ReadProjectRegistry();
            var idx = entries.FindIndex(e => PathEquals(e.Path, full));
            if (idx >= 0) { entries[idx] = (full, enabled); }
            else { entries.Add((full, enabled)); }
            WriteProjectRegistry(entries);
        }
    }

    /// <summary>只把工程从工坊列表移除，不删除磁盘文件。</summary>
    public void RemoveProjectFromList(string projectRoot)
    {
        lock (_gate)
        {
            var full = Path.GetFullPath(projectRoot);
            WriteProjectRegistry(ReadProjectRegistry().Where(e => !PathEquals(e.Path, full)).ToList());
        }
    }

    public void DeleteProjectFiles(string projectRoot)
    {
        lock (_gate)
        {
            var full = Path.GetFullPath(projectRoot).TrimEnd(Path.DirectorySeparatorChar);
            GuardProjectRootSafety(full + Path.DirectorySeparatorChar);
            if (!File.Exists(Path.Combine(full, ProjectMetaFileName)))
            {
                throw new InvalidDataException("只能删除含 project.orcdiy.json 的 v5 工程目录。");
            }
            RemoveProjectFromList(full);
            if (Directory.Exists(full)) { TryDeleteDirectory(full); }
        }
    }

    /// <summary>把已有工程目录（或已安装卡包目录）克隆为一个新的本地工程，原目录不动。</summary>
    public OrcxProjectInfo CloneProjectTo(string sourceDir, string targetProjectDir, string newId, string newVersion)
    {
        lock (_gate)
        {
            ValidatePackId(newId);
            var src = Path.GetFullPath(sourceDir);
            var dst = Path.GetFullPath(targetProjectDir);
            if (!Directory.Exists(src)) { throw new DirectoryNotFoundException($"源目录不存在：{src}"); }
            GuardProjectRootSafety(dst);
            if (Directory.Exists(dst) && Directory.EnumerateFileSystemEntries(dst).Any())
            {
                throw new IOException($"目标工程目录已存在且非空：{dst}");
            }
            var parent = Path.GetDirectoryName(dst)!;
            Directory.CreateDirectory(parent);
            var staging = Path.Combine(parent, ".clone-" + Guid.NewGuid().ToString("N"));
            try
            {
                CopyDirectory(src, staging);
                Directory.CreateDirectory(Path.Combine(staging, "orc"));
                Directory.CreateDirectory(Path.Combine(staging, "tex"));
                WriteProjectMetaFile(staging, newId.Trim(), newId.Trim(), string.IsNullOrWhiteSpace(newVersion) ? "0.1.0" : newVersion.Trim(),
                    Array.Empty<string>(), "1.0", "克隆自 " + src);
                Directory.Move(staging, dst);
            }
            finally
            {
                if (Directory.Exists(staging)) { TryDeleteDirectory(staging); }
            }
            SetProjectEnabled(dst, true);
            return BuildProjectInfo(dst, true);
        }
    }

    public OrcxProjectInfo UpdateProjectMeta(string projectDir, string id, string name, string version, IEnumerable<string>? requires = null)
    {
        lock (_gate)
        {
            var root = Path.GetFullPath(projectDir);
            ValidatePackId(id);
            if (string.IsNullOrWhiteSpace(name)) { throw new InvalidDataException("卡包名称不能为空。"); }
            if (string.IsNullOrWhiteSpace(version)) { version = "0.1.0"; }
            var old = ReadProjectMeta(root);
            WriteProjectMetaFile(root, id.Trim(), name.Trim(), version.Trim(),
                requires?.ToArray() ?? old.Requires, old.OrcxApi, old.Description);
            var enabled = ReadProjectRegistry().FirstOrDefault(e => PathEquals(e.Path, root)).Enabled;
            return BuildProjectInfo(root, enabled);
        }
    }

    // ──────────────────────────────────────────────────────────────
    // 完整解包与打包（铁规：源原样进、逐字节还原、派生表不入包）
    // ──────────────────────────────────────────────────────────────

    /// <summary>纯解包：Verify 通过后把 orc/ 与 tex/ 逐字节还原到目标目录，不写 pack.json 或任何额外文件。</summary>
    public string UnpackOrcpackToDirectory(string orcpakPath, string outputDir, bool overwrite = false)
    {
        lock (_gate)
        {
            AtomicExtract(orcpakPath, Path.GetFullPath(outputDir), overwrite, out _);
            return Path.GetFullPath(outputDir);
        }
    }

    /// <summary>解包为可编辑工程：orc/ 与 tex/ 逐字节还原，另在根目录生成 project.orcdiy.json 供工坊继续编辑，并加入工程列表。</summary>
    public OrcxProjectInfo UnpackOrcpackToProject(string orcpakPath, string targetProjectDir, bool overwrite = false)
    {
        lock (_gate)
        {
            AtomicExtract(orcpakPath, Path.GetFullPath(targetProjectDir), overwrite, out var verify);
            var root = Path.GetFullPath(targetProjectDir);
            var m = verify.Manifest!;
            var id = string.IsNullOrWhiteSpace(m.Id) ? SafeFileName(Path.GetFileName(root)) : m.Id;
            Directory.CreateDirectory(Path.Combine(root, "orc"));
            Directory.CreateDirectory(Path.Combine(root, "tex"));
            WriteProjectMetaFile(root, id, id, m.Version, m.Requires, m.OrcxApi, "从 .orcpak 解包生成");
            SetProjectEnabled(root, true);
            return BuildProjectInfo(root, enabled: true);
        }
    }

    private void AtomicExtract(string orcpakPath, string targetDir, bool overwrite, out OrcPackResult verify)
    {
        verify = OrcPackReader.Verify(orcpakPath);
        if (!verify.Ok || verify.Manifest is null)
        {
            throw new InvalidDataException("orcpak 校验失败，未写出任何文件：\n" + string.Join("\n", verify.Errors.Select(e => $"{e.Code} {e.Message}")));
        }

        targetDir = Path.GetFullPath(targetDir).TrimEnd(Path.DirectorySeparatorChar);
        if (File.Exists(targetDir)) { throw new IOException($"目标路径已是文件：{targetDir}"); }
        var parent = Path.GetDirectoryName(targetDir)!;
        Directory.CreateDirectory(parent);

        if (Directory.Exists(targetDir))
        {
            if (Directory.EnumerateFileSystemEntries(targetDir).Any() && !overwrite)
            {
                throw new IOException($"目标目录已存在且非空：{targetDir}（如需覆盖请确认覆盖选项）。");
            }
        }

        var staging = Path.Combine(parent, ".orc-extract-" + Guid.NewGuid().ToString("N"));
        var backup = Path.Combine(parent, ".orc-backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var extracted = OrcPackReader.Extract(orcpakPath, staging);
            if (!extracted.Ok)
            {
                throw new InvalidDataException("orcpak 解包失败：\n" + string.Join("\n", extracted.Errors.Select(e => $"{e.Code} {e.Message}")));
            }

            var movedOld = false;
            try
            {
                if (Directory.Exists(targetDir))
                {
                    Directory.Move(targetDir, backup);
                    movedOld = true;
                }
                Directory.Move(staging, targetDir);
                if (movedOld) { TryDeleteDirectory(backup); }
            }
            catch
            {
                if (movedOld && !Directory.Exists(targetDir) && Directory.Exists(backup)) { Directory.Move(backup, targetDir); }
                throw;
            }
        }
        finally
        {
            if (Directory.Exists(staging)) { TryDeleteDirectory(staging); }
        }
    }

    /// <summary>
    /// 把工程打包为 .orcpak：先对全部 .orcard 与 orc/mods 做合并编译校验（失败零写出），
    /// 再原样复制 orc/ 与可选 tex/ 到临时 staging 打包并复核 Verify。
    /// </summary>
    public string PackProject(string projectDir, string outputFile, string? packId = null, string? version = null,
        bool includeTex = true, IEnumerable<string>? requires = null)
    {
        lock (_gate)
        {
            var root = Path.GetFullPath(projectDir);
            var meta = ReadProjectMeta(root);
            var effectiveId = string.IsNullOrWhiteSpace(packId) ? meta.Id : packId!.Trim();
            var effectiveVersion = string.IsNullOrWhiteSpace(version) ? meta.Version : version!.Trim();
            ValidatePackId(effectiveId);

            var check = CheckProject(root);
            if (!check.Ok)
            {
                throw new InvalidDataException("工程校验未通过，未生成卡包：\n" + string.Join("\n", check.Errors.Take(40)));
            }

            var staging = Path.Combine(RuntimePacksDir, ".pack-staging-" + Guid.NewGuid().ToString("N"));
            try
            {
                var projOrcDir = Path.Combine(root, "orc");
                var projTexDir = Path.Combine(root, "tex");
                if (Directory.Exists(projOrcDir)) { CopyDirectory(projOrcDir, Path.Combine(staging, "orc")); }
                else { Directory.CreateDirectory(Path.Combine(staging, "orc")); }
                if (includeTex && Directory.Exists(projTexDir)) { CopyDirectory(projTexDir, Path.Combine(staging, "tex")); }

                var fullOut = Path.GetFullPath(outputFile);
                Directory.CreateDirectory(Path.GetDirectoryName(fullOut)!);
                var pack = OrcPackWriter.Pack(staging, fullOut, new OrcPackOptions
                {
                    Id = effectiveId,
                    Version = effectiveVersion,
                    Requires = (requires?.ToArray() ?? meta.Requires).ToList(),
                    IncludeTex = includeTex,
                });
                if (!pack.Ok)
                {
                    throw new InvalidDataException("orcpak 打包失败：\n" + string.Join("\n", pack.Errors.Select(e => $"{e.Code} {e.Message}")));
                }

                var verify = OrcPackReader.Verify(fullOut);
                if (!verify.Ok)
                {
                    throw new InvalidDataException("orcpak 生成后自检失败：\n" + string.Join("\n", verify.Errors.Select(e => e.Message)));
                }
                return fullOut;
            }
            finally
            {
                if (Directory.Exists(staging)) { TryDeleteDirectory(staging); }
            }
        }
    }

    public OrcxProjectCheckResult CheckProject(string projectDir)
    {
        lock (_gate)
        {
            var root = Path.GetFullPath(projectDir);
            var errors = new List<string>();
            var orcDir = Path.Combine(root, "orc");
            var modsDir = Path.Combine(orcDir, "mods");
            var modScripts = Directory.Exists(modsDir)
                ? Directory.EnumerateFiles(modsDir, "*.orcx", SearchOption.AllDirectories).Count()
                : 0;

            OrcActionCatalog catalog;
            try
            {
                var roots = CollectModPaths(excludeProjectModsRoot: modsDir).ToList();
                if (Directory.Exists(modsDir)) { roots.Add(modsDir); }
                catalog = BuildCatalogFromRoots(roots);
            }
            catch (Exception ex)
            {
                return new OrcxProjectCheckResult(false, new[] { "[Mod 编译失败] " + ex.Message }, 0, modScripts);
            }

            var files = ListOrcardFilesUnder(orcDir).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
            var byId = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var file in files)
            {
                var rel = Path.GetRelativePath(root, file);
                var compiled = OrcCardCompiler.CompileAll(File.ReadAllText(file), catalog);
                if (!compiled.Ok || compiled.Card is null)
                {
                    foreach (var e in compiled.Errors)
                    {
                        errors.Add($"{rel} 第 {e.Line} 行 [{e.Code}] {e.Message}");
                    }
                    continue;
                }
                if (OrcDiyBridge.BuildEffectEntries(compiled.Card, compiled.Effects, out var effectError) is null)
                {
                    errors.Add($"{rel} {effectError}");
                }
                if (byId.TryGetValue(compiled.Card.Head.Id, out var prev))
                {
                    errors.Add($"{rel}：卡牌 id「{compiled.Card.Head.Id}」与同工程内另一文件重复（{Path.GetRelativePath(root, prev)}）。");
                }
                else { byId[compiled.Card.Head.Id] = file; }
            }

            return new OrcxProjectCheckResult(errors.Count == 0, errors, files.Count, modScripts);
        }
    }

    // ──────────────────────────────────────────────────────────────
    // 代码源文件读写（含未保存 Mod 源码替换预编译）
    // ──────────────────────────────────────────────────────────────

    public IReadOnlyList<OrcxSourceFileItem> ListSourceFiles(string rootDir)
    {
        lock (_gate)
        {
            var root = Path.GetFullPath(rootDir);
            var result = new List<OrcxSourceFileItem>();
            var orcDir = File.Exists(Path.Combine(root, ProjectMetaFileName)) || Directory.Exists(Path.Combine(root, "orc"))
                ? Path.Combine(root, "orc")
                : root;

            foreach (var f in ListOrcardFilesUnder(orcDir).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(new OrcxSourceFileItem(Path.GetRelativePath(root, f), f, "orcard", "卡牌 .orcard"));
            }

            var modsDir = Path.Combine(orcDir, "mods");
            if (Directory.Exists(modsDir))
            {
                foreach (var f in Directory.EnumerateFiles(modsDir, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    var ext = Path.GetExtension(f);
                    if (ext.Equals(".orcx", StringComparison.OrdinalIgnoreCase))
                    {
                        result.Add(new OrcxSourceFileItem(Path.GetRelativePath(root, f), f, "orcx", "Mod 脚本 .orcx"));
                    }
                    else if (ext.Equals(".json", StringComparison.OrdinalIgnoreCase))
                    {
                        result.Add(new OrcxSourceFileItem(Path.GetRelativePath(root, f), f, "json", "Mod 配置 JSON"));
                    }
                }
            }
            return result;
        }
    }

    public bool IsReadOnlySourcePath(string filePath)
    {
        var full = Path.GetFullPath(filePath);
        return full.StartsWith(Path.GetFullPath(InstalledPacksDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
               || full.StartsWith(Path.GetFullPath(BasePackRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    public IReadOnlyList<string> ValidateSourceText(string filePath, string content, string? projectDirHint = null)
    {
        lock (_gate)
        {
            var full = Path.GetFullPath(filePath);
            if (Path.GetFileName(full).Equals(ProjectMetaFileName, StringComparison.OrdinalIgnoreCase))
            {
                return new[] { "请用「保存包信息」修改 " + ProjectMetaFileName + "（此处不直接覆盖包元数据）。" };
            }
            var ext = Path.GetExtension(full);
            if (ext.Equals(".orcard", StringComparison.OrdinalIgnoreCase))
            {
                var report = CheckOrcardText(content, full, ResolveProjectHint(full, projectDirHint));
                return report.Errors.ToArray();
            }
            if (ext.Equals(".orcx", StringComparison.OrdinalIgnoreCase) || ext.Equals(".json", StringComparison.OrdinalIgnoreCase))
            {
                return ValidateModFileText(full, content);
            }
            return new[] { $"不支持的代码文件类型：{ext}" };
        }
    }

    public void SaveSourceText(string filePath, string content, bool allowDraftOnError = false, string? projectDirHint = null)
    {
        lock (_gate)
        {
            var full = Path.GetFullPath(filePath);
            if (IsReadOnlySourcePath(full)) { throw new UnauthorizedAccessException("官方规则包与已安装卡包目录为只读，请另存到我的散卡或本地工程。"); }
            var errors = ValidateSourceText(full, content, projectDirHint);
            if (errors.Count > 0 && !allowDraftOnError)
            {
                throw new InvalidDataException(string.Join("\n", errors));
            }

            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            try
            {
                AtomicWriteText(full, content);
            }
            catch (UnauthorizedAccessException) when (File.Exists(full))
            {
                // 目标文件若被标为只读，清掉只读位后重试一次。
                var attributes = File.GetAttributes(full);
                if ((attributes & FileAttributes.ReadOnly) == 0) { throw; }
                File.SetAttributes(full, attributes & ~FileAttributes.ReadOnly);
                AtomicWriteText(full, content);
            }
        }
    }

    public string CreateCardInSource(string rootDir, string cardId, string? templateJson = null)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(cardId)) { throw new InvalidDataException("卡牌 id 不能为空。"); }
            var root = Path.GetFullPath(rootDir);
            var isProject = File.Exists(Path.Combine(root, ProjectMetaFileName));
            var targetDir = isProject ? Path.Combine(root, "orc", "cards") : root;
            Directory.CreateDirectory(targetDir);
            var fileName = SafeFileName(cardId.Trim()) + ".orcard";
            var dest = Path.Combine(targetDir, fileName);
            if (Directory.Exists(dest)) { throw new IOException($"同名路径已被文件夹占用：{dest}（请先移除该文件夹或换一个新 id）。"); }
            if (File.Exists(dest)) { throw new IOException($"同名卡牌文件已存在：{dest}（可在列表中直接打开编辑，或换一个新 id）。"); }

            string content;
            if (string.IsNullOrWhiteSpace(templateJson))
            {
                content = BuildCardTemplateSource(cardId.Trim(), "unit");
            }
            else if (OrcxOrcDocument.IsOrcSource(templateJson))
            {
                var doc = OrcxOrcDocument.Parse(templateJson);
                doc.SetHeadText("id", cardId.Trim());
                content = doc.ToSource();
            }
            else
            {
                if (JsonNode.Parse(templateJson) is not JsonObject obj || obj["head"] is not JsonObject head)
                {
                    throw new InvalidDataException("模板不是合法的 .orcard JSON。");
                }
                head["id"] = cardId.Trim();
                content = obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            }

            SaveSourceText(dest, content, allowDraftOnError: false, projectDirHint: isProject ? root : null);
            return dest;
        }
    }

    public string CopyCardToProject(string sourceOrcardPath, string projectDir, string? newId = null, bool copyArt = true)
    {
        lock (_gate)
        {
            var text = File.ReadAllText(sourceOrcardPath);
            string oldId;
            string artId;
            string templateText;
            if (OrcxOrcDocument.IsOrcSource(text))
            {
                var orcDoc = OrcxOrcDocument.Parse(text);
                oldId = orcDoc.GetHeadText("id", Path.GetFileNameWithoutExtension(sourceOrcardPath));
                artId = orcDoc.GetHeadText("art", oldId);
                templateText = text;
            }
            else
            {
                var node = JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException("源文件不是合法 .orcard。");
                var head = node["head"] as JsonObject ?? throw new InvalidDataException("源文件缺少 head。");
                oldId = TextOf(head, "id") ?? Path.GetFileNameWithoutExtension(sourceOrcardPath);
                artId = TextOf(head, "art") is { Length: > 0 } a ? a : oldId;
                templateText = node.ToJsonString();
            }
            var id = string.IsNullOrWhiteSpace(newId) ? oldId : newId!.Trim();
            var created = CreateCardInSource(projectDir, id, templateText);

            if (copyArt)
            {
                var artFile = ResolveCardArtFile(sourceOrcardPath, oldId, artId, "");
                if (!string.IsNullOrEmpty(artFile) && File.Exists(artFile))
                {
                    var proj = OpenProject(projectDir, ensureRegistered: false);
                    Directory.CreateDirectory(proj.TexDir);
                    var destArt = Path.Combine(proj.TexDir, artId + Path.GetExtension(artFile).ToLowerInvariant());
                    File.Copy(artFile, destArt, overwrite: false);
                }
            }
            return created;
        }
    }

    public void DeleteSourceFile(string filePath)
    {
        lock (_gate)
        {
            var full = Path.GetFullPath(filePath);
            if (IsReadOnlySourcePath(full)) { throw new UnauthorizedAccessException("只读来源（官方卡/已安装卡包）不可直接删除文件。"); }
            var userRoot = Path.GetFullPath(UserCardsDir) + Path.DirectorySeparatorChar;
            string? projectRoot = null;
            var allowed = full.StartsWith(userRoot, StringComparison.OrdinalIgnoreCase);
            if (!allowed)
            {
                for (var dir = new DirectoryInfo(Path.GetDirectoryName(full)!); dir is not null; dir = dir.Parent!)
                {
                    if (File.Exists(Path.Combine(dir.FullName, ProjectMetaFileName)))
                    {
                        projectRoot = dir.FullName;
                        var orcRoot = Path.Combine(dir.FullName, "orc") + Path.DirectorySeparatorChar;
                        allowed = full.StartsWith(orcRoot, StringComparison.OrdinalIgnoreCase);
                        break;
                    }
                }
            }
            if (!allowed) { throw new UnauthorizedAccessException("只能删除我的散卡或本地工程 orc/ 目录内的源文件。"); }
            if (File.Exists(full)) { File.Delete(full); }
            if (full.EndsWith(".orcard", StringComparison.OrdinalIgnoreCase))
            {
                var ownerRoot = full.StartsWith(userRoot, StringComparison.OrdinalIgnoreCase) ? UserCardsDir : projectRoot;
                if (!string.IsNullOrEmpty(ownerRoot))
                {
                    ClearCardArtFile(ownerRoot!, Path.GetFileNameWithoutExtension(full));
                }
            }
        }
    }

    public void CreateModTemplate(string projectDir, string modName, string kind = "action")
    {
        lock (_gate)
        {
            var root = Path.GetFullPath(projectDir);
            var isProject = File.Exists(Path.Combine(root, ProjectMetaFileName)) || Directory.Exists(Path.Combine(root, "orc"));
            var modsRoot = isProject ? Path.Combine(root, "orc", "mods") : Path.Combine(root, "mods");
            var safeFolder = SafeFileName(modName);
            var slug = AsciiSlug(safeFolder);
            var modDir = Path.Combine(modsRoot, safeFolder);
            Directory.CreateDirectory(modDir);
            var scriptPath = Path.Combine(modDir, safeFolder + ".orcx");
            var whitelistPath = Path.Combine(modDir, "signal-whitelist.json");
            if (File.Exists(scriptPath)) { throw new IOException($"Mod 脚本已存在：{scriptPath}"); }

            string op = $"diy.{slug}.strike";
            string signal = $"diy.{slug}.strike";
            string title = string.IsNullOrWhiteSpace(modName) ? "自定义打击" : modName.Trim();
            string code;
            string whitelist;

            if (kind == "keyword")
            {
                op = $"diy.{slug}.apply";
                signal = $"diy.{slug}.applied";
                title = string.IsNullOrWhiteSpace(modName) ? "叠层标记" : modName.Trim();
                code = BuildStackingModTemplate(op, title, signal);
                whitelist = BuildWhitelistJson(op, signal);
            }
            else
            {
                code = BuildStrikeModTemplate(op, title, signal);
                whitelist = BuildWhitelistJson(op, signal);
            }

            File.WriteAllText(scriptPath, code, Utf8NoBom);
            File.WriteAllText(whitelistPath, whitelist, Utf8NoBom);
            try
            {
                BuildCatalog(extraModDirs: new[] { modDir });
            }
            catch
            {
                if (File.Exists(scriptPath)) { File.Delete(scriptPath); }
                if (File.Exists(whitelistPath)) { File.Delete(whitelistPath); }
                throw;
            }
        }
    }

    public IReadOnlyList<string> CheckOrcBody(string body, string? projectDir = null)
    {
        lock (_gate)
        {
            var headId = "__body_check__";
            var json = new JsonObject
            {
                ["format"] = "orcard/1",
                ["head"] = new JsonObject { ["id"] = headId, ["name"] = "片段校验", ["type"] = "order", ["cost"] = 0, ["faction"] = "Germany" },
                ["effect"] = new JsonObject { ["on"] = "card.played", ["body"] = body },
            }.ToJsonString();
            return CheckOrcardText(json, "<orc-body>", projectDir).Errors;
        }
    }

    public IReadOnlyList<OrcxActionInfo> GetActionCatalog(string? projectDir = null)
    {
        lock (_gate)
        {
            var catalog = BuildCatalog(extraModDirs: null, contextProjectDir: projectDir);
            return catalog.Actions.Select(a => new OrcxActionInfo(
                a.Op, a.Title, a.PackId,
                a.Pins.Select(p => new OrcxActionPinInfo(p.Name, p.Label, p.Type, p.Required)).ToArray())).ToArray();
        }
    }

    public IReadOnlyList<string> GetStaticOps() => OrcDiyBridge.KnownStaticOps;

    public static IReadOnlyList<OrcxTriggerInfo> GetTriggerCatalog() => new[]
    {
        new OrcxTriggerInfo("deploy", "单位部署时（自身上场）", "单位与指令"),
        new OrcxTriggerInfo("friendly_deploy", "友方有单位部署时（含其他单位监听）", "单位与指令"),
        new OrcxTriggerInfo("enemy_deploy", "敌方有单位部署时（监听）", "单位与指令"),
        new OrcxTriggerInfo("order", "指令/反制牌打出结算时（卡牌本体效果）", "单位与指令"),
        new OrcxTriggerInfo("friendly_order", "友方打出指令时（监听）", "单位与指令"),
        new OrcxTriggerInfo("any_order", "任意一方打出指令时（监听）", "单位与指令"),
        new OrcxTriggerInfo("destruction", "亡计：本卡被消灭时", "战斗与伤害"),
        new OrcxTriggerInfo("friendly_destroyed", "友方单位被消灭时（监听）", "战斗与伤害"),
        new OrcxTriggerInfo("enemy_destroyed", "敌方单位被消灭时（监听）", "战斗与伤害"),
        new OrcxTriggerInfo("any_destroyed", "任意单位被消灭时（监听）", "战斗与伤害"),
        new OrcxTriggerInfo("damaged", "本卡受到伤害时", "战斗与伤害"),
        new OrcxTriggerInfo("attack", "本卡攻击时", "战斗与伤害"),
        new OrcxTriggerInfo("attacked", "本卡受到攻击时", "战斗与伤害"),
        new OrcxTriggerInfo("deals_damage", "本卡造成伤害时", "战斗与伤害"),
        new OrcxTriggerInfo("deals_hq_damage", "本卡对敌方 HQ 造成伤害时", "战斗与伤害"),
        new OrcxTriggerInfo("turn_start", "回合开始时", "回合与时机"),
        new OrcxTriggerInfo("turn_end", "回合结束时", "回合与时机"),
        new OrcxTriggerInfo("discarded", "本卡被弃置时", "回合与时机"),
        new OrcxTriggerInfo("friendly_discarded", "友方有卡牌被弃置时", "回合与时机"),
        new OrcxTriggerInfo("extract", "抽取时机（被抽到时触发，与部署同级）", "抽取与进场"),
        new OrcxTriggerInfo("enemy_drawn", "敌方抽牌时（监听）", "抽取与进场"),
        new OrcxTriggerInfo("friendly_drawn", "友方抽牌时（监听，信号 card.drawn）", "抽取与进场"),
        new OrcxTriggerInfo("enter_frontline", "进入前线时", "抽取与进场"),
        new OrcxTriggerInfo("returned_to_hand", "回到手牌时", "抽取与进场"),
        new OrcxTriggerInfo("muster", "召集上场时", "召集与进军"),
        new OrcxTriggerInfo("friendly_muster", "友方召集时（监听）", "召集与进军"),
        new OrcxTriggerInfo("enemy_muster", "敌方召集时（监听）", "召集与进军"),
        new OrcxTriggerInfo("advance", "本卡进军时", "召集与进军"),
        new OrcxTriggerInfo("friendly_advance", "友方进军时（监听）", "召集与进军"),
        new OrcxTriggerInfo("enemy_advance", "敌方进军时（监听）", "召集与进军"),
        new OrcxTriggerInfo("cm_enemy_order", "反制窗口：敌方使用指令时（反制卡常用）", "反制卡窗口"),
        new OrcxTriggerInfo("cm_enemy_deploy", "反制窗口：敌方部署单位时（反制卡）", "反制卡窗口"),
        new OrcxTriggerInfo("cm_enter_frontline", "反制窗口：敌方进入前线时", "反制卡窗口"),
        new OrcxTriggerInfo("cm_attacked", "反制窗口：敌方攻击时", "反制卡窗口"),
        new OrcxTriggerInfo("cm_friendly_destroyed", "反制窗口：友方单位被消灭时", "反制卡窗口"),
        new OrcxTriggerInfo("static", "纯静态常驻效果（配 effect.static 使用，无需 body）", "静态机制"),
        new OrcxTriggerInfo("unit.deployed", "信号全名写法 → deploy", "信号别名对照"),
        new OrcxTriggerInfo("card.played", "信号全名写法 → order", "信号别名对照"),
        new OrcxTriggerInfo("unit.destroyed", "信号全名写法 → destruction", "信号别名对照"),
        new OrcxTriggerInfo("turn.started", "信号全名写法 → turn_start", "信号别名对照"),
        new OrcxTriggerInfo("deployed / played / died", "短别名 → deploy / order / destruction", "信号别名对照"),
    };

    // ──────────────────────────────────────────────────────────────
    // 卡图插画存取与 v5 牌组 / 卡池
    // ──────────────────────────────────────────────────────────────

    public string SaveCardArtPng(string ownerRoot, string artId, byte[] pngBytes)
    {
        lock (_gate)
        {
            var root = Path.GetFullPath(ownerRoot);
            var isProject = File.Exists(Path.Combine(root, ProjectMetaFileName));
            var texDir = isProject ? Path.Combine(root, "tex") : UserTexDir;
            Directory.CreateDirectory(texDir);
            var safeArt = SafeFileName(artId);
            var path = Path.Combine(texDir, safeArt + ".png");
            // 若旧图是 jpg/webp，清掉同名其他后缀避免读取旧文件
            foreach (var ext in new[] { ".jpg", ".jpeg", ".webp", ".avif" })
            {
                var old = Path.Combine(texDir, safeArt + ext);
                if (File.Exists(old)) { File.Delete(old); }
            }
            File.WriteAllBytes(path, pngBytes);
            return path;
        }
    }

    public void ClearCardArtFile(string ownerRoot, string artId)
    {
        lock (_gate)
        {
            var root = Path.GetFullPath(ownerRoot);
            var texDir = File.Exists(Path.Combine(root, ProjectMetaFileName)) ? Path.Combine(root, "tex") : UserTexDir;
            var safeArt = SafeFileName(artId);
            foreach (var ext in new[] { ".png", ".jpg", ".jpeg", ".webp", ".avif" })
            {
                var f = Path.Combine(texDir, safeArt + ext);
                if (File.Exists(f)) { File.Delete(f); }
            }
        }
    }

    public string FindArtFileFor(string cardId, string? artId = null, string? sourcePath = null)
        => ResolveCardArtFile(sourcePath ?? "", cardId, string.IsNullOrWhiteSpace(artId) ? cardId : artId!, "");

    public IReadOnlyList<OrcxPoolCard> GetCardPool()
    {
        lock (_gate)
        {
            var pool = new List<OrcxPoolCard>();
            var cardsJson = Path.Combine(BasePackRoot, "data", "cards.json");
            if (File.Exists(cardsJson) && JsonNode.Parse(File.ReadAllText(cardsJson)) is JsonArray arr)
            {
                foreach (var node in arr.OfType<JsonObject>())
                {
                    var id = TextOf(node, "id");
                    if (string.IsNullOrEmpty(id)) { continue; }
                    var rawType = TextOf(node, "type") ?? "";
                    var poolType = NormalizePoolType(rawType);
                    var keywords = node["keywords"] is JsonArray kwArr
                        ? kwArr.Select(x => x?.ToString() ?? "").Where(s => s.Length > 0).ToArray()
                        : Array.Empty<string>();
                    int? opCost = node["operationCost"] is JsonValue ocv && ocv.TryGetValue<int>(out var oc) ? oc : null;
                    pool.Add(new OrcxPoolCard(
                        id, TextOf(node, "name_zh") ?? id, poolType,
                        TextOf(node, "faction") ?? "", IntOf(node, "cost"),
                        node["attack"] is JsonValue a && a.TryGetValue<int>(out var av) ? av : null,
                        node["defense"] is JsonValue d && d.TryGetValue<int>(out var dv) ? dv : null,
                        TextOf(node, "text_zh") ?? "", TextOf(node, "set") ?? "Base", "官方",
                        "", poolType == "unit" ? rawType : null, opCost, keywords, TextOf(node, "rarity")));
                }
            }

            foreach (var c in ListCards())
            {
                var origin = c.Origin switch { "DIY" => "我的散卡", "工程" => "工程卡", "卡包" => "已装卡包", _ => c.Origin };
                var poolType = NormalizePoolType(c.Type == "unit" ? c.UnitType : c.Type);
                string? unitType = poolType == "unit" && c.UnitType.Length > 0 ? c.UnitType : null;
                int? opCost = null;
                IReadOnlyList<string> keywords = Array.Empty<string>();
                string? rarity = null;
                try
                {
                    if (!string.IsNullOrEmpty(c.SourcePath) && File.Exists(c.SourcePath))
                    {
                        var sourceText = File.ReadAllText(c.SourcePath);
                        if (OrcxOrcDocument.IsOrcSource(sourceText))
                        {
                            var od = OrcxOrcDocument.Parse(sourceText);
                            if (unitType is null) { unitType = od.GetUnitTypes().FirstOrDefault(); }
                            if (od.HeadProperties.Any(p => p.PropertyName == "OperationCost")) { opCost = od.GetHeadInt("opCost"); }
                            keywords = od.GetKeywords();
                            var r = od.GetHeadText("rarity");
                            if (r.Length > 0) { rarity = r; }
                        }
                        else if (JsonNode.Parse(sourceText) is JsonObject root && root["head"] is JsonObject head)
                        {
                            if (unitType is null && head["unitTypes"] is JsonArray utArr && utArr.Count > 0) { unitType = utArr[0]?.ToString(); }
                            if (head["opCost"] is JsonValue ocv && ocv.TryGetValue<int>(out var oc)) { opCost = oc; }
                            if (head["keywords"] is JsonArray kwArr)
                            {
                                keywords = kwArr.Select(x => x?.ToString() ?? "").Where(s => s.Length > 0).ToArray();
                            }
                            var r = TextOf(head, "rarity");
                            if (!string.IsNullOrEmpty(r)) { rarity = r; }
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException) { }
                pool.RemoveAll(p => p.CardId == c.CardId);
                pool.Add(new OrcxPoolCard(c.CardId, c.Name, poolType,
                    c.Faction, c.Cost, c.Attack, c.Defense, c.Text, "", origin, c.ArtFilePath,
                    unitType, opCost, keywords, rarity));
            }
            return pool;
        }
    }

    public IReadOnlyList<OrcxV5DeckInfo> ListV5Decks()
    {
        lock (_gate)
        {
            if (!Directory.Exists(DecksDir)) { return Array.Empty<OrcxV5DeckInfo>(); }
            var list = new List<OrcxV5DeckInfo>();
            foreach (var file in Directory.EnumerateFiles(DecksDir, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (JsonNode.Parse(File.ReadAllText(file)) is not JsonObject obj) { continue; }
                    var name = TextOf(obj, "name") ?? Path.GetFileNameWithoutExtension(file);
                    var ids = new List<string>();
                    if (obj["cards"] is JsonArray arr) { foreach (var v in arr) { if (v?.GetValue<string>() is { Length: > 0 } s) { ids.Add(s); } } }
                    if (ids.Count > 0) { list.Add(new OrcxV5DeckInfo(name, file, ids)); }
                }
                catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException) { }
            }
            return list;
        }
    }

    public string SaveV5Deck(string name, IEnumerable<string> cardIds)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(name)) { throw new InvalidDataException("牌组名称不能为空。"); }
            var ids = cardIds.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList();
            if (ids.Count == 0) { throw new InvalidDataException("牌组至少需要 1 张卡。"); }
            var known = new HashSet<string>(GetCardPool().Select(c => c.CardId), StringComparer.Ordinal);
            var unknown = ids.Where(id => !known.Contains(id)).Distinct().ToList();
            if (unknown.Count > 0) { throw new InvalidDataException("以下卡牌不在当前 v5 卡池中：" + string.Join(", ", unknown.Take(10))); }

            Directory.CreateDirectory(DecksDir);
            var path = Path.Combine(DecksDir, SafeFileName(name.Trim()) + ".json");
            var obj = new JsonObject
            {
                ["name"] = name.Trim(),
                ["cards"] = new JsonArray(ids.Select(id => (JsonNode)JsonValue.Create(id)!).ToArray()),
            };
            File.WriteAllText(path, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), Utf8NoBom);
            return path;
        }
    }

    public void DeleteV5Deck(string deckFilePath)
    {
        lock (_gate)
        {
            var full = Path.GetFullPath(deckFilePath);
            var root = Path.GetFullPath(DecksDir) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) { throw new UnauthorizedAccessException("只能删除 v5 牌组目录内的牌组文件。"); }
            if (File.Exists(full)) { File.Delete(full); }
        }
    }

    // ──────────────────────────────────────────────────────────────
    // 内部辅助（部分类共用）
    // ──────────────────────────────────────────────────────────────

    internal OrcActionCatalog BuildCatalogFromRoots(IEnumerable<string> modRoots)
    {
        var roots = modRoots.Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var (catalog, errors) = OrcDiyPackBuilder.BuildCatalog(BasePackRoot, roots.Length > 0 ? roots : null, allowModOverride: false);
        if (catalog is null)
        {
            var msg = string.Join("\n", errors.Select(e => (e.Line > 0 ? $"第 {e.Line} 行 " : "") + $"[{e.Code}] {e.Message}"));
            throw new InvalidDataException("Mod / 动作目录构建失败：\n" + msg);
        }
        return catalog;
    }

    private IReadOnlyList<string> ValidateModFileText(string filePath, string content)
    {
        // 找到包含该文件的 mods/ 根（找不到则以文件所在目录的父级作临时 mods 根）
        var dir = Path.GetDirectoryName(filePath)!;
        string? modsRoot = null;
        for (var probe = new DirectoryInfo(dir); probe is not null; probe = probe.Parent!)
        {
            if (probe.Name.Equals("mods", StringComparison.OrdinalIgnoreCase)) { modsRoot = probe.FullName; break; }
        }

        var tempRoot = Path.Combine(RuntimePacksDir, ".modcheck-" + Guid.NewGuid().ToString("N"));
        try
        {
            string tempModsDir;
            string tempTarget;
            List<string> roots;
            if (modsRoot is not null && Directory.Exists(modsRoot))
            {
                tempModsDir = Path.Combine(tempRoot, "mods");
                CopyDirectory(modsRoot, tempModsDir);
                var rel = Path.GetRelativePath(modsRoot, filePath);
                tempTarget = Path.Combine(tempModsDir, rel);
                roots = CollectModPaths(excludeProjectModsRoot: modsRoot).ToList();
            }
            else
            {
                tempModsDir = Path.Combine(tempRoot, "mods");
                Directory.CreateDirectory(tempModsDir);
                tempTarget = Path.Combine(tempModsDir, Path.GetFileName(filePath));
                roots = CollectModPaths().ToList();
            }

            Directory.CreateDirectory(Path.GetDirectoryName(tempTarget)!);
            File.WriteAllText(tempTarget, content, Utf8NoBom);
            roots.Add(tempModsDir);
            BuildCatalogFromRoots(roots);
            return Array.Empty<string>();
        }
        catch (Exception ex)
        {
            return new[] { ex.Message };
        }
        finally
        {
            if (Directory.Exists(tempRoot)) { TryDeleteDirectory(tempRoot); }
        }
    }

    private string? ResolveProjectHint(string filePath, string? hint)
    {
        if (!string.IsNullOrWhiteSpace(hint)) { return Path.GetFullPath(hint); }
        for (var probe = new DirectoryInfo(Path.GetDirectoryName(filePath)!); probe is not null; probe = probe.Parent!)
        {
            if (File.Exists(Path.Combine(probe.FullName, ProjectMetaFileName))) { return probe.FullName; }
            if (probe.FullName.Equals(WorkspaceRoot, StringComparison.OrdinalIgnoreCase)) { break; }
        }
        return null;
    }

    private List<(string Path, bool Enabled)> ReadProjectRegistry()
    {
        var list = new List<(string, bool)>();
        try
        {
            if (!File.Exists(ProjectsRegistryPath)) { return list; }
            if (JsonNode.Parse(File.ReadAllText(ProjectsRegistryPath)) is not JsonObject obj || obj["projects"] is not JsonArray arr) { return list; }
            foreach (var item in arr.OfType<JsonObject>())
            {
                var p = TextOf(item, "path");
                if (string.IsNullOrWhiteSpace(p)) { continue; }
                var enabled = item["enabled"] is null || item["enabled"]!.GetValue<bool>();
                list.Add((Path.GetFullPath(p), enabled));
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException) { }
        return list;
    }

    private void WriteProjectRegistry(List<(string Path, bool Enabled)> entries)
    {
        Directory.CreateDirectory(WorkspaceRoot);
        var arr = new JsonArray();
        foreach (var (p, enabled) in entries)
        {
            arr.Add(new JsonObject { ["path"] = p, ["enabled"] = enabled });
        }
        var obj = new JsonObject { ["format"] = "orcdiy-projects/1", ["projects"] = arr };
        AtomicWriteText(ProjectsRegistryPath, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }

    private (string Id, string Name, string Version, string OrcxApi, string[] Requires, string Description) ReadProjectMeta(string root)
    {
        var fallbackId = SafeFileName(Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar)));
        var path = Path.Combine(root, ProjectMetaFileName);
        if (!File.Exists(path)) { return (fallbackId, fallbackId, "0.1.0", "1.0", Array.Empty<string>(), ""); }
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path)) is JsonObject obj)
            {
                var reqs = new List<string>();
                if (obj["requires"] is JsonArray ra) { foreach (var r in ra) { if (r?.GetValue<string>() is { Length: > 0 } s) { reqs.Add(s); } } }
                return (
                    TextOf(obj, "id") is { Length: > 0 } id ? id : fallbackId,
                    TextOf(obj, "name") is { Length: > 0 } n ? n : fallbackId,
                    TextOf(obj, "version") is { Length: > 0 } v ? v : "0.1.0",
                    TextOf(obj, "orcxApi") ?? "1.0", reqs.ToArray(), TextOf(obj, "description") ?? "");
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException) { }
        return (fallbackId, fallbackId, "0.1.0", "1.0", Array.Empty<string>(), "");
    }

    private void WriteProjectMetaFile(string root, string id, string name, string version, IEnumerable<string> requires, string orcxApi, string description)
    {
        Directory.CreateDirectory(root);
        var ra = new JsonArray();
        foreach (var r in requires.Where(s => !string.IsNullOrWhiteSpace(s))) { ra.Add(r.Trim()); }
        var obj = new JsonObject
        {
            ["format"] = ProjectMetaFormat,
            ["id"] = id,
            ["name"] = name,
            ["version"] = version,
            ["orcxApi"] = string.IsNullOrWhiteSpace(orcxApi) ? "1.0" : orcxApi,
            ["requires"] = ra,
        };
        if (!string.IsNullOrWhiteSpace(description)) { obj["description"] = description; }
        AtomicWriteText(Path.Combine(root, ProjectMetaFileName),
            obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }

    private OrcxProjectInfo BuildProjectInfo(string root, bool enabled)
    {
        var m = ReadProjectMeta(root);
        return new OrcxProjectInfo(m.Id, m.Name, m.Version, Path.GetFullPath(root), m.Requires, enabled);
    }

    private static void ValidatePackId(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) { throw new InvalidDataException("卡包 id 不能为空。"); }
        foreach (var c in id)
        {
            if (char.IsWhiteSpace(c) || c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
            {
                throw new InvalidDataException($"卡包 id 含非法字符「{c}」：{id}");
            }
        }
    }

    private void GuardProjectRootSafety(string root)
    {
        var norm = root.TrimEnd(Path.DirectorySeparatorChar);
        foreach (var protectedDir in new[] { WorkspaceRoot, UserCardsDir, InstalledPacksDir, ProjectsDir, RuntimePacksDir, DecksDir, BasePackRoot })
        {
            if (norm.Equals(Path.GetFullPath(protectedDir).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"不能把系统/工作区目录本身当作工程目录：{protectedDir}");
            }
        }
        if (norm.Length <= 3) { throw new InvalidDataException("不能把磁盘根目录当作工程目录。"); }
    }

    private static string AsciiSlug(string raw)
    {
        var chars = raw.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').ToArray();
        var s = new string(chars).Trim('_');
        while (s.Contains("__", StringComparison.Ordinal)) { s = s.Replace("__", "_"); }
        return s.Length > 0 ? s : "custom";
    }

    private static string NormalizePoolType(string? type) => type switch
    {
        "order" => "order",
        "counter" or "countermeasure" => "counter",
        _ => "unit",
    };

    private static List<string> ListOrcardFilesUnder(string orcDir)
    {
        var result = new List<string>();
        if (!Directory.Exists(orcDir)) { return result; }
        foreach (var f in Directory.EnumerateFiles(orcDir, "*.orcard", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(orcDir, f);
            var top = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
            if (top.Equals("mods", StringComparison.OrdinalIgnoreCase)) { continue; }
            result.Add(f);
        }
        return result;
    }

    private static int IntOf(JsonObject obj, string key)
        => obj[key] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;

    private static void AtomicWriteText(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(tmp, content, Utf8NoBom);
        File.Move(tmp, path, overwrite: true);
    }

    private static bool PathEquals(string a, string b)
        => string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<OrcxCardTemplateInfo> ListCardTemplates() =>
    [
        new("unit", "单位卡母版", "含攻防/行动费/兵种/词条与 Deploy 触发示例"),
        new("order", "指令卡母版", "含 Play 触发示例，无攻防字段"),
        new("counter", "反制卡母版", "含 Counter 触发示例，无攻防字段"),
    ];

    /// <summary>按母版生成新版 Orc 源码；未知 key 回退单位卡母版。</summary>
    public string BuildCardTemplateSource(string cardId, string? templateKey = "unit")
    {
        var id = EscapeOrcString(cardId);
        return (templateKey ?? "unit").Trim().ToLowerInvariant() switch
        {
            "order" or "指令" => $$"""
                using Kards.Core;

                // ── 指令卡母版：修改字段与 Play() 方法体即可 ──
                // 常用触发方法：Play() / TurnStart() / TurnEnd() / Destroyed() 等
                OrderCard.id = "{{id}}";
                OrderCard.name = "新建指令卡";
                OrderCard.faction = "Germany";
                OrderCard.rarity = "Standard";
                OrderCard.cost = 2;
                OrderCard.text = "对敌方总部造成 2 点伤害。";
                OrderCard.set = "UserDiy";

                void Play()
                {
                    Std.Damage(target: enemyHq, amount: 2);
                }
                """.Replace("\r\n", "\n") + "\n",
            "counter" or "countermeasure" or "反制" => $$"""
                using Kards.Core;

                // ── 反制卡母版：修改字段与 Counter() 方法体即可 ──
                // Counter() 对应“敌方使用指令时”触发；可改为其它触发方法并加 [Trigger("...")]。
                CountermeasureCard.id = "{{id}}";
                CountermeasureCard.name = "新建反制卡";
                CountermeasureCard.faction = "Germany";
                CountermeasureCard.rarity = "Standard";
                CountermeasureCard.cost = 2;
                CountermeasureCard.text = "敌方使用指令时，抽 1 张牌。";
                CountermeasureCard.set = "UserDiy";

                void Counter()
                {
                    Std.Draw(seat: ownerSeat, count: 1);
                }
                """.Replace("\r\n", "\n") + "\n",
            _ => $$"""
                using Kards.Core;

                // ── 单位卡母版：修改字段与 Deploy() 方法体即可 ──
                // 常用触发方法：Deploy() / TurnStart() / TurnEnd() / Destroyed() / [OncePerTurn] / [StaticEffect]
                UnitCard.id = "{{id}}";
                UnitCard.name = "新建单位卡";
                UnitCard.faction = "Germany";
                UnitCard.rarity = "Standard";
                UnitCard.cost = 2;
                UnitCard.operationCost = 1;
                UnitCard.attack = 2;
                UnitCard.defense = 3;
                UnitCard.unitTypes = ["infantry"];
                UnitCard.keywords = [];
                UnitCard.text = "部署：对敌方总部造成 2 点伤害。";
                UnitCard.set = "UserDiy";

                void Deploy()
                {
                    Std.Damage(target: enemyHq, amount: 2);
                }
                """.Replace("\r\n", "\n") + "\n",
        };
    }

    private static string EscapeOrcString(string value)
        => value.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static string BuildStrikeModTemplate(string op, string title, string signal)
    {
        return $$"""
        // DIY Mod 示例（自定义伤害动作）：
        // 1) 写卡语言 orc 中直接写：{{title}}(对谁: $enemyHq, 多少: 3)
        // 2) 本脚本在包装载时执行注册：mod.AddAction 声明动作与中文引脚，mod.AddWorld 订阅信号调用原子动作。
        // 3) 新增动作必须在同目录 signal-whitelist.json 声明允许发出的信号（本例发出 {{signal}}）。

        Task<object?> StrikeAsync(OrcxCall call)
        {
            var target = call.Entity("target");
            var amount = Math.Max(0L, call.Arg<long>("amount", 1L));
            call.Kernel.Emit("{{signal}}", new Dictionary<string, object?>
            {
                ["target"] = target.Value,
                ["amount"] = amount,
            });
            return Task.FromResult<object?>(amount);
        }

        mod.AddAction(op: "{{op}}", title: "{{title}}", pins: new[]
        {
            mod.Pin("target", "对谁", "entity", true),
            mod.Pin("amount", "多少", "number", true),
        }, handler: StrikeAsync);

        mod.AddWorld("{{op}}.world", async world =>
        {
            world.Kernel.Subscribe("{{signal}}", async sig =>
            {
                if (sig.Payload is null) { return; }
                var targetId = Convert.ToString(sig.Payload["target"]);
                var amount = Convert.ToInt64(sig.Payload["amount"]);
                await world.InvokeAsync("std.damage", new Dictionary<string, object?>
                {
                    ["target"] = targetId!, ["amount"] = amount,
                });
            });
        });
        """;
    }

    private static string BuildStackingModTemplate(string op, string title, string signal)
    {
        var signalName = signal;
        var fieldName = "diyStacks_" + AsciiSlug(op);
        return $$"""
        // DIY Mod 示例（自定义叠层机制：施加标记层数，拥有者回合开始时按层数对总部造成伤害）：
        // 写卡 orc 调用：{{title}}(对谁: $enemyHq, 层数: 2)

        async Task<object?> ApplyStacksAsync(OrcxCall call)
        {
            var kernel = call.Kernel;
            var target = call.Entity("target");
            if (!kernel.Exists(target)) { return 0L; }
            var stacks = Math.Max(0L, call.Arg<long>("stacks", 1L));
            var current = Convert.ToInt64(kernel.GetField(target, "{{fieldName}}") ?? 0L);
            var next = current + stacks;
            kernel.SetField(target, "{{fieldName}}", next);
            kernel.Emit("{{signalName}}", new Dictionary<string, object?> { ["target"] = target.Value, ["stacks"] = next });
            return next;
        }

        mod.AddAction(op: "{{op}}", title: "{{title}}", pins: new[]
        {
            mod.Pin("target", "对谁", "entity", true),
            mod.Pin("stacks", "层数", "number", false),
        }, handler: ApplyStacksAsync);

        mod.AddWorld("{{op}}.world", async world =>
        {
            world.Kernel.Subscribe("turn.started", async sig =>
            {
                foreach (var entity in world.Kernel.Query().ToArray())
                {
                    if (!world.Kernel.Exists(entity)) { continue; }
                    var stacks = Convert.ToInt64(world.Kernel.GetField(entity, "{{fieldName}}") ?? 0L);
                    if (stacks <= 0) { continue; }
                    await world.InvokeAsync("std.damage", new Dictionary<string, object?> { ["target"] = entity.Value, ["amount"] = stacks });
                }
            });
        });
        """;
    }

    private static string BuildWhitelistJson(string op, string signal)
        => $"{{\n  \"format\": \"orcx-signal-whitelist/1\",\n  \"maxSignalsPerAction\": 2,\n  \"actions\": {{\n    \"{op}\": [\"{signal}\"]\n  }}\n}}\n";
}
