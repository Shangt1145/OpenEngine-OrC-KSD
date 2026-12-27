using Kards.Ui.OrcxBridge;
using System.Text.Json;
using System.Text.Json.Nodes;

internal sealed partial class CollectionWebPrototype
{
    private byte[] CachedThumbnail(string id, string path)
    {
        var info = new FileInfo(path);
        var key = $"{id}|{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        lock (cacheGate)
        {
            if (thumbCache.TryGetValue(key, out var hit)) { return hit; }
        }
        var bytes = Thumbnail(id, path);
        lock (cacheGate)
        {
            thumbCache[key] = bytes;
        }
        return bytes;
    }

    private static byte[] Thumbnail(string id,string path)
    {
        using var bitmap=new Bitmap(320,210);
        using(var g=Graphics.FromImage(bitmap))
            CardFaces.Picture(g,id,path,"","unit",new Rectangle(0,0,320,210));
        using var buffer=new MemoryStream();
        bitmap.Save(buffer,System.Drawing.Imaging.ImageFormat.Jpeg);
        return buffer.ToArray();
    }

    internal static int Export()
    {
        // Build from an empty workspace so private projects and decks stay on the PC.
        var folder=Path.Combine(AppContext.BaseDirectory,"export-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var app=new CollectionWebPrototype(new OrcxV5ContentService(OrcxV5ContentService.ResolveBasePackRoot(),folder));
            var data=JsonNode.Parse(app.cardsJson)!.AsObject();
            var images=new JsonObject();
            foreach(var card in app.pool)
            {
                if(!app.resolvedArt.TryGetValue(card.CardId,out var path)) continue;
                images[card.CardId]="data:image/jpeg;base64,"+Convert.ToBase64String(Thumbnail(card.CardId,path));
            }
            data["images"]=images;
            data["presets"]=JsonSerializer.SerializeToNode(MatchDecks.Presets());
            string Read(string name)=>File.ReadAllText(Path.Combine(app.webRoot,name));
            string css=Read("styles.css");
            css=css[..css.IndexOf("@font-face",StringComparison.Ordinal)]+css[css.IndexOf("* { box-sizing",StringComparison.Ordinal)..];
            foreach(var path in Directory.EnumerateFiles(app.webRoot,"*.jpg"))
            {
                var file=Path.GetFileName(path);
                if(!css.Contains("url("+file+")"))continue;
                css=css.Replace("url("+file+")","url(data:image/jpeg;base64,"+
                    Convert.ToBase64String(File.ReadAllBytes(Path.Combine(app.webRoot,file)))+")");
            }
            foreach(var path in Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory,"Astral"),"*.png"))
            {
                var token="url(/api/frame/"+Path.GetFileName(path)+")";
                if(css.Contains(token))css=css.Replace(token,"url(data:image/png;base64,"+
                    Convert.ToBase64String(File.ReadAllBytes(path))+")");
            }
            string html=Read("index.html")
                .Replace("<link rel=\"stylesheet\" href=\"styles.css\">","<style>"+css+"</style>")
                .Replace("卡牌收藏</div>","离线收藏</div>")
                .Replace("<script src=\"store.js\"></script>","<script>window.orcSnapshot="+data.ToJsonString()+";</script><script>"+Read("store.js")+"</script>")
                .Replace("<script src=\"shell.js\"></script>","<script>"+Read("shell.js")+"</script>")
                .Replace("<script src=\"app.js\"></script>","<script>"+Read("app.js")+"</script>");
            var output=Path.Combine(AppContext.BaseDirectory,"OrC-Mobile.html");
            File.WriteAllText(output,html);
            string diyHtml=Read("mobile-diy.html")
                .Replace("<link rel=\"stylesheet\" href=\"mobile-diy.css\">","<style>"+Read("mobile-diy.css")+"</style>")
                .Replace("<script src=\"mobile-diy.js\"></script>","<script>"+Read("mobile-diy.js")+"</script>")
                .Replace("<script src=\"mobile-graph.js\"></script>","<script>"+Read("mobile-graph.js")+"</script>");
            var diyOutput=Path.Combine(AppContext.BaseDirectory,"OrC-Mobile-DIY.html");
            File.WriteAllText(diyOutput,diyHtml);
            string battleHtml=Read("mobile-battle.html")
                .Replace("<link rel=\"stylesheet\" href=\"mobile-battle.css\">","<style>"+Read("mobile-battle.css")+"</style>")
                .Replace("<script src=\"mobile-battle.js\"></script>","<script>window.orcInsignia="+DeploymentBoard.MobileBadges()+";</script><script>"+Read("mobile-battle.js")+"</script>");
            var battleOutput=Path.Combine(AppContext.BaseDirectory,"OrC-Mobile-Battle.html");
            File.WriteAllText(battleOutput,battleHtml);
            Console.WriteLine($"MOBILE OK cards={app.pool.Count} art={images.Count} bytes={new FileInfo(output).Length} diyBytes={new FileInfo(diyOutput).Length} battleBytes={new FileInfo(battleOutput).Length}");
            return 0;
        }
        finally {Directory.Delete(folder,true);}
    }
}
