using System.Text.Json;
using System.Text.Json.Nodes;
using Orc.OrcToolchain;

namespace Kards.Ui.OrcxBridge;

/// <summary>
/// AI 对手卡组与卡牌源文件定位（部分类）：
/// - AI 对手卡组存放在工作区 ai-decks/*.json（与玩家牌组同格式），active.json 记录当前启用的对手卡组；
/// - FindCardSource 按「工程 → 已安装卡包 → 我的散卡 → 官方基础包」定位一张卡的源文件，供收藏页直接打开 Studio。
/// </summary>
public sealed partial class OrcxV5ContentService
{
    private const string AiDecksActiveFileName = "active.json";

    public string AiDecksDir => Path.Combine(WorkspaceRoot, "ai-decks");

    private string AiDecksActivePath => Path.Combine(AiDecksDir, AiDecksActiveFileName);

    public IReadOnlyList<OrcxV5DeckInfo> ListAiDecks()
    {
        lock (_gate)
        {
            if (!Directory.Exists(AiDecksDir)) { return Array.Empty<OrcxV5DeckInfo>(); }
            var list = new List<OrcxV5DeckInfo>();
            foreach (var file in Directory.EnumerateFiles(AiDecksDir, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                if (Path.GetFileName(file).Equals(AiDecksActiveFileName, StringComparison.OrdinalIgnoreCase)) { continue; }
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

    public string SaveAiDeck(string name, IEnumerable<string> cardIds)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(name)) { throw new InvalidDataException("AI 对手卡组名称不能为空。"); }
            var ids = cardIds.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList();
            if (ids.Count == 0) { throw new InvalidDataException("AI 对手卡组至少需要 1 张卡。"); }
            var known = new HashSet<string>(GetCardPool().Select(c => c.CardId), StringComparer.Ordinal);
            var unknown = ids.Where(id => !known.Contains(id)).Distinct().ToList();
            if (unknown.Count > 0) { throw new InvalidDataException("以下卡牌不在当前 v5 卡池中：" + string.Join(", ", unknown.Take(10))); }

            Directory.CreateDirectory(AiDecksDir);
            var path = Path.Combine(AiDecksDir, SafeFileName(name.Trim()) + ".json");
            var obj = new JsonObject
            {
                ["name"] = name.Trim(),
                ["cards"] = new JsonArray(ids.Select(id => (JsonNode)JsonValue.Create(id)!).ToArray()),
            };
            File.WriteAllText(path, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), Utf8NoBom);
            return path;
        }
    }

    public void DeleteAiDeck(string deckFilePath)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(deckFilePath)) { throw new InvalidDataException("缺少要删除的 AI 对手卡组路径。"); }
            var full = Path.GetFullPath(deckFilePath);
            var root = Path.GetFullPath(AiDecksDir) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) { throw new UnauthorizedAccessException("只能删除 AI 对手卡组目录内的文件。"); }
            if (File.Exists(full)) { File.Delete(full); }
            var active = GetActiveAiDeckFilePath();
            if (!string.IsNullOrEmpty(active) && PathEquals(active, full)) { SetActiveAiDeck(null); }
        }
    }

    /// <summary>当前启用的 AI 对手卡组文件；空字符串表示使用默认对手牌组。</summary>
    public string GetActiveAiDeckFilePath()
    {
        lock (_gate)
        {
            if (!File.Exists(AiDecksActivePath)) { return ""; }
            try
            {
                if (JsonNode.Parse(File.ReadAllText(AiDecksActivePath)) is not JsonObject obj) { return ""; }
                var file = TextOf(obj, "file");
                if (string.IsNullOrWhiteSpace(file)) { return ""; }
                var full = Path.GetFullPath(file);
                var root = Path.GetFullPath(AiDecksDir) + Path.DirectorySeparatorChar;
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) { return ""; }
                return full;
            }
            catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException) { return ""; }
        }
    }

    /// <summary>设置启用的 AI 对手卡组（传空表示恢复默认对手牌组）。</summary>
    public void SetActiveAiDeck(string? deckFilePath)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(AiDecksDir);
            if (string.IsNullOrWhiteSpace(deckFilePath))
            {
                if (File.Exists(AiDecksActivePath)) { File.Delete(AiDecksActivePath); }
                return;
            }
            var full = Path.GetFullPath(deckFilePath);
            var root = Path.GetFullPath(AiDecksDir) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) { throw new UnauthorizedAccessException("AI 对手卡组必须位于 ai-decks 目录内。"); }
            if (!File.Exists(full)) { throw new FileNotFoundException("AI 对手卡组不存在。", full); }
            var obj = new JsonObject { ["file"] = full };
            File.WriteAllText(AiDecksActivePath, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), Utf8NoBom);
        }
    }

    /// <summary>解析当前启用的 AI 对手卡组卡牌列表；未启用或无效时返回 fallback。</summary>
    public IReadOnlyList<string> ResolveActiveAiDeckCardIds(IReadOnlyList<string> fallback)
    {
        lock (_gate)
        {
            var active = GetActiveAiDeckFilePath();
            if (string.IsNullOrEmpty(active)) { return fallback; }
            try
            {
                if (JsonNode.Parse(File.ReadAllText(active)) is not JsonObject obj) { return fallback; }
                var ids = new List<string>();
                if (obj["cards"] is JsonArray arr) { foreach (var v in arr) { if (v?.GetValue<string>() is { Length: > 0 } s) { ids.Add(s); } } }
                return ids.Count > 0 ? ids : fallback;
            }
            catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException) { return fallback; }
        }
    }

    /// <summary>
    /// 定位一张卡的源文件（用于收藏页直接打开 Studio）：
    /// 工程（启用优先）→ 已安装卡包 → 我的散卡 → 官方基础包。找不到返回 null。
    /// </summary>
    public OrcxCardSourceInfo? FindCardSource(string cardId)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(cardId)) { return null; }
            var id = cardId.Trim();

            foreach (var proj in ListProjects().OrderByDescending(p => p.Enabled).ThenBy(p => p.Id, StringComparer.OrdinalIgnoreCase))
            {
                var file = FindOrcardFileById(proj.OrcDir, id, recursive: true);
                if (file is not null)
                {
                    return new OrcxCardSourceInfo(id, file, proj.RootPath, IsReadOnlySourcePath(file), "工程");
                }
            }

            foreach (var packDir in InstalledPackDirs().OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var file = FindOrcardFileById(Path.Combine(packDir, "orc"), id, recursive: true);
                if (file is not null)
                {
                    return new OrcxCardSourceInfo(id, file, null, true, "卡包");
                }
            }

            if (Directory.Exists(UserCardsDir))
            {
                var file = FindOrcardFileById(UserCardsDir, id, recursive: false);
                if (file is not null)
                {
                    return new OrcxCardSourceInfo(id, file, null, false, "DIY");
                }
            }

            var official = Path.Combine(BasePackRoot, "orcards", id + ".orcard");
            if (File.Exists(official))
            {
                return new OrcxCardSourceInfo(id, official, null, true, "官方");
            }
            return null;
        }
    }

    private string? FindOrcardFileById(string dir, string cardId, bool recursive)
    {
        if (!Directory.Exists(dir)) { return null; }
        var files = Directory.EnumerateFiles(dir, "*.orcard", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        foreach (var file in files)
        {
            if (string.Equals(Path.GetFileNameWithoutExtension(file), cardId, StringComparison.OrdinalIgnoreCase)) { return Path.GetFullPath(file); }
        }
        // 文件名与卡牌 id 不一致（例如导入卡包/改名文件）时再读内容比对 id
        foreach (var file in files)
        {
            try
            {
                var text = File.ReadAllText(file);
                var id = ReadOrcardIdFromText(text);
                if (string.Equals(id, cardId, StringComparison.OrdinalIgnoreCase)) { return Path.GetFullPath(file); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    private string? ReadOrcardIdFromText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) { return null; }
        var trimmed = text.TrimStart();
        if (trimmed.StartsWith('{'))
        {
            try
            {
                if (JsonNode.Parse(text) is not JsonObject obj) { return null; }
                if (obj["head"] is JsonObject head && TextOf(head, "id") is { Length: > 0 } headId) { return headId; }
                return TextOf(obj, "id");
            }
            catch (JsonException) { return null; }
        }
        try
        {
            var compiled = OrcCardCompiler.CompileAll(text, BuildCatalog());
            return compiled.Ok && compiled.Card is not null ? compiled.Card.Head.Id : null;
        }
        catch { return null; }
    }
}
