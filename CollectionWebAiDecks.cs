using System.Text;
using System.Text.Json.Nodes;
using Kards.Ui.OrcxBridge;

/// <summary>
/// 大厅 Web 宿主的 AI 对手卡组 HTTP 接口与「在 Studio 编辑该卡」入口（CollectionWebPrototype 部分类）。
/// </summary>
internal sealed partial class CollectionWebPrototype
{
    private JsonObject BuildAiDecksState()
    {
        var decks = new JsonArray();
        foreach (var deck in service.ListAiDecks())
        {
            var ids = new JsonArray();
            foreach (var id in deck.CardIds) { ids.Add(id); }
            decks.Add(new JsonObject
            {
                ["name"] = deck.Name,
                ["filePath"] = deck.FilePath,
                ["cardIds"] = ids,
            });
        }
        return new JsonObject
        {
            ["ok"] = true,
            ["decks"] = decks,
            ["active"] = service.GetActiveAiDeckFilePath(),
        };
    }

    internal bool TryHandleAiDecksApi(Uri uri, out ResourcePayload payload)
    {
        payload = default!;
        var path = uri.AbsolutePath;
        if (path is not ("/api/ai-decks" or "/api/ai-deck/save" or "/api/ai-deck/delete" or "/api/ai-deck/active")) { return false; }
        try
        {
            if (path == "/api/ai-decks")
            {
                payload = JsonPayload(BuildAiDecksState().ToJsonString(JsonOpts));
                return true;
            }
            var query = ParseQuery(uri);
            if (path == "/api/ai-deck/save")
            {
                var name = query.GetValueOrDefault("name", "");
                var cards = query.GetValueOrDefault("cards", "")
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                service.SaveAiDeck(name, cards);
            }
            else if (path == "/api/ai-deck/delete")
            {
                service.DeleteAiDeck(query.GetValueOrDefault("file", ""));
            }
            else if (path == "/api/ai-deck/active")
            {
                service.SetActiveAiDeck(query.GetValueOrDefault("file", ""));
            }
            payload = JsonPayload(BuildAiDecksState().ToJsonString(JsonOpts));
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            payload = new ResourcePayload(400, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(ErrorJson(ex.Message)), NoStore: true);
            return true;
        }
    }

    private static ResourcePayload JsonPayload(string json)
        => new(200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json), NoStore: true);

    /// <summary>在收藏页点「在 Studio 编辑」：定位该卡源文件后用 --file/--project 启动 Studio。</summary>
    private static void OpenCardInStudio(Form owner, OrcxV5ContentService service, string cardId)
    {
        try
        {
            var source = service.FindCardSource(cardId);
            if (source is null)
            {
                MessageBox.Show(owner, "未找到这张卡的源码文件（可能来自旧数据或已卸载内容）：\n" + cardId, "在 Studio 编辑");
                return;
            }
            Sortie.OpenStudio(owner, source.FilePath, source.ProjectDir);
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, "无法打开 Studio：\n" + ex.Message, "在 Studio 编辑");
        }
    }
}
