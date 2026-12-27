using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Kards.Ui.OrcxBridge;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

/// <summary>
/// 局外 UI Web 技术栈验证原型（Windows：WinForms + WebView2；同一套静态 Web 资源后续可由移动端 WebView/MAUI 复用）。
/// 页面资源在 web/collection/，通过虚拟主机 https://orc.local 提供；数据/卡图/牌组读写经 /api/* 走 OrcxV5ContentService。
/// 入口：--collection-web（交互查看） / --verify-collection-web（隔离工作区自动验收 + 截图）。
/// </summary>
internal sealed partial class CollectionWebPrototype
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    private readonly OrcxV5ContentService service;
    private readonly IReadOnlyDictionary<string, string> artMap;
    private readonly string webRoot;
    private readonly List<OrcxPoolCard> pool;
    private readonly Dictionary<string, string> resolvedArt = new(StringComparer.Ordinal);
    private readonly HashSet<string> officialArtIds = new(StringComparer.Ordinal);
    private readonly string cardsJson;
    private readonly object cacheGate = new();
    private readonly Dictionary<string, byte[]> thumbCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (long Length, long Ticks, byte[] Bytes)> fileCache = new(StringComparer.OrdinalIgnoreCase);

    private CollectionWebPrototype(OrcxV5ContentService service)
    {
        this.service = service;
        FaceAlbum.Bind(service);
        artMap = service.BuildArtMap();
        webRoot = Path.Combine(AppContext.BaseDirectory, "web", "collection");
        if (!File.Exists(Path.Combine(webRoot, "index.html")))
        {
            throw new DirectoryNotFoundException($"找不到 Web 原型资源目录：{webRoot}（请确认 Client.csproj 已复制 web\\collection）。");
        }
        pool = service.GetCardPool()
            .OrderByDescending(c => ResolveArt(c) is not null)
            .ThenBy(c => c.Cost)
            .ThenBy(c => c.Name, StringComparer.Ordinal)
            .ToList();
        foreach (var c in pool)
        {
            var p = ResolveArt(c);
            if (p is not null)
            {
                resolvedArt[c.CardId] = p;
                if (string.Equals(p, CardFaces.FindArt(c.CardId), StringComparison.OrdinalIgnoreCase))
                {
                    officialArtIds.Add(c.CardId);
                }
            }
        }
        cardsJson = BuildCardsJson();
    }

    private string? ResolveArt(OrcxPoolCard c)
    {
        if (artMap.TryGetValue(c.CardId, out var custom) && !string.IsNullOrWhiteSpace(custom) && File.Exists(custom))
        {
            return custom;
        }
        if (!string.IsNullOrWhiteSpace(c.ArtFilePath) && File.Exists(c.ArtFilePath))
        {
            return c.ArtFilePath;
        }
        var official = CardFaces.FindArt(c.CardId);
        return !string.IsNullOrWhiteSpace(official) && File.Exists(official) ? official : null;
    }

    private Dictionary<string,JsonObject> CardMetadata()
    {
        // Read the same compiled table used by matches, including enabled overrides.
        string? runtime=null;
        try
        {
            if(pool.Any(c=>c.Origin!="官方"))
            {
                try {runtime=service.BuildRuntimePack();}
                catch(InvalidDataException e){Console.Error.WriteLine(e.Message);}
            }
            var path=Path.Combine(runtime??service.BasePackRoot,"data","cards.json");
            var table=new Dictionary<string,JsonObject>();
            foreach(var row in JsonNode.Parse(File.ReadAllText(path))!.AsArray().OfType<JsonObject>())
                table[row["id"]!.ToString()]=row;
            if(runtime==null)
                foreach(var c in pool.Where(c=>c.Origin!="官方"))table.Remove(c.CardId);
            return table;
        }
        finally {if(runtime!=null)service.CleanupRuntimePack(runtime);}
    }

    private readonly Dictionary<string,FaceData> faceData=new(StringComparer.Ordinal);
    private string BuildCardsJson()
    {
        var metadata=CardMetadata();
        var arr = new JsonArray();
        foreach (var c in pool)
        {
            var row=metadata.GetValueOrDefault(c.CardId);
            var traits=row?["keywords"] is JsonArray keys?FaceData.Traits(keys.Select(k=>k?.ToString()??"")):"";
            faceData[c.CardId]=new FaceData(c.CardId,c.Name,c.Type,row?["type"]?.ToString()??"infantry",
                $"{c.Cost}",row?["operationCost"]?.ToString()??"–",$"{c.Attack}",$"{c.Defense}",traits,c.Text??"",
                resolvedArt.GetValueOrDefault(c.CardId),officialArtIds.Contains(c.CardId));
            arr.Add(new JsonObject
            {
                ["id"] = c.CardId,
                ["name"] = c.Name,
                ["type"] = c.Type,
                ["faction"] = c.Faction,
                ["cost"] = c.Cost,
                ["op"] = row?["operationCost"]?.DeepClone(),
                ["unit"] = row?["type"]?.ToString(),
                ["rarity"] = row?["rarity"]?.ToString(),
                ["traits"] = row?["keywords"]?.DeepClone(),
                ["attack"] = c.Attack is int a ? JsonValue.Create(a) : null,
                ["defense"] = c.Defense is int d ? JsonValue.Create(d) : null,
                ["text"] = c.Text,
                ["set"] = c.Set,
                ["origin"] = c.Origin,
                ["art"] = resolvedArt.ContainsKey(c.CardId),
            });
        }
        return new JsonObject { ["total"] = pool.Count, ["cards"] = arr }.ToJsonString(JsonOpts);
    }

    private JsonArray BuildDecksArray()
    {
        var arr = new JsonArray();
        foreach (var deck in service.ListV5Decks())
        {
            var ids = new JsonArray();
            foreach (var id in deck.CardIds) { ids.Add(id); }
            arr.Add(new JsonObject
            {
                ["name"] = deck.Name,
                ["filePath"] = deck.FilePath,
                ["cardIds"] = ids,
            });
        }
        return arr;
    }

    private string BuildDecksJson() => new JsonObject { ["decks"] = BuildDecksArray() }.ToJsonString(JsonOpts);

    private static string ErrorJson(string message)
        => new JsonObject { ["ok"] = false, ["error"] = message }.ToJsonString(JsonOpts);

    private static Dictionary<string, string> ParseQuery(Uri uri)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var q = uri.Query;
        if (q.StartsWith('?')) { q = q[1..]; }
        if (q.Length == 0) { return map; }
        foreach (var pair in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            var key = idx < 0 ? pair : pair[..idx];
            var val = idx < 0 ? "" : pair[(idx + 1)..];
            map[Uri.UnescapeDataString(key.Replace('+', ' '))] = Uri.UnescapeDataString(val.Replace('+', ' '));
        }
        return map;
    }

    private static CoreWebView2WebResourceResponse HandleStaticFile(string path, CoreWebView2Environment env)
    {
        try
        {
            var webRoot = Path.Combine(AppContext.BaseDirectory, "web", "collection");
            var rel = path.TrimStart('/');
            if (rel.Length == 0) { rel = "index.html"; }
            var full = Path.GetFullPath(Path.Combine(webRoot, rel.Replace('/', Path.DirectorySeparatorChar)));
            var rootFull = Path.GetFullPath(webRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
            {
                return BytesResponse(env, 404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("not found"), noStore: true);
            }
            var ext = Path.GetExtension(full).ToLowerInvariant();
            var mime = ext switch
            {
                ".html" => "text/html; charset=utf-8",
                ".js" => "application/javascript; charset=utf-8",
                ".css" => "text/css; charset=utf-8",
                ".jpg" => "image/jpeg",
                ".png" => "image/png",
                ".svg" => "image/svg+xml",
                ".ico" => "image/x-icon",
                _ => "application/octet-stream",
            };
            return BytesResponse(env, 200, mime, File.ReadAllBytes(full), noStore: false);
        }
        catch (Exception ex)
        {
            return BytesResponse(env, 500, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(ex.Message), noStore: true);
        }
    }

    private ResourcePayload HandleApi(Uri uri)
    {
        try
        {
            var path = uri.AbsolutePath;
            if(path=="/api/face-choices")
            {
                var choices=new Dictionary<string,string>();
                var folders=Directory.Exists(FaceAlbum.Root)?
                    Directory.EnumerateDirectories(FaceAlbum.Root).ToHashSet(StringComparer.OrdinalIgnoreCase):[];
                foreach(var id in faceData.Keys)
                    if((FaceAlbum.HasSource(id)||folders.Count>0&&folders.Contains(FaceAlbum.Folder(id)))&&
                        FaceAlbum.Find(id) is {} item)choices[id]=item.Key;
                return new ResourcePayload(200,"application/json",JsonSerializer.SerializeToUtf8Bytes(choices),NoStore:true);
            }
            if(path.StartsWith("/api/face/",StringComparison.Ordinal))
            {
                string id=Uri.UnescapeDataString(path[10..]);
                if(faceData.TryGetValue(id,out var data))
                {
                    using var face=data.Render(FaceAlbum.Find(id));
                    using var bytes=new MemoryStream();
                    face.Save(bytes,System.Drawing.Imaging.ImageFormat.Png);
                    return new ResourcePayload(200,"image/png",bytes.ToArray(),NoStore:true);
                }
            }
            if (TryHandleAiDecksApi(uri, out var aiDecksPayload)) { return aiDecksPayload; }
            if (path == "/api/cards")
            {
                return new ResourcePayload( 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(cardsJson), NoStore: true);
            }
            if (path == "/api/decks")
            {
                return new ResourcePayload( 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(BuildDecksJson()), NoStore: true);
            }
            if (path == "/api/deck/save")
            {
                var query = ParseQuery(uri);
                var name = query.GetValueOrDefault("name", "");
                var cards = query.GetValueOrDefault("cards", "")
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                try
                {
                    var savedPath = service.SaveV5Deck(name, cards);
                    var payload = new JsonObject
                    {
                        ["ok"] = true,
                        ["path"] = savedPath,
                        ["decks"] = BuildDecksArray(),
                    }.ToJsonString(JsonOpts);
                    return new ResourcePayload( 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(payload), NoStore: true);
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
                {
                    return new ResourcePayload( 400, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(ErrorJson(ex.Message)), NoStore: true);
                }
            }
            if (path == "/api/deck/delete")
            {
                var query = ParseQuery(uri);
                var file = query.GetValueOrDefault("file", "");
                try
                {
                    service.DeleteV5Deck(file);
                    var payload = new JsonObject { ["ok"] = true, ["decks"] = BuildDecksArray() }.ToJsonString(JsonOpts);
                    return new ResourcePayload( 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(payload), NoStore: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    return new ResourcePayload( 400, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(ErrorJson(ex.Message)), NoStore: true);
                }
            }
            if(path.StartsWith("/api/frame/",StringComparison.Ordinal))
            {
                var name=path["/api/frame/".Length..];
                if(System.Text.RegularExpressions.Regex.IsMatch(name,@"^[a-z-]+[.]png$"))
                    return new ResourcePayload(200,"image/png",ReadFileCached(Path.Combine(AppContext.BaseDirectory,"Astral",name)),NoStore:false);
            }
            if (path.StartsWith("/api/art/", StringComparison.Ordinal))
            {
                var id = Uri.UnescapeDataString(path["/api/art/".Length..]);
                if (!resolvedArt.TryGetValue(id, out var file) || !File.Exists(file))
                {
                    return new ResourcePayload( 404, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(ErrorJson("art not found")), NoStore: true);
                }
                if(officialArtIds.Contains(id))
                    return new ResourcePayload(200,"image/jpeg",CachedThumbnail(id,file),NoStore:false);
                var ext = Path.GetExtension(file).ToLowerInvariant();
                var mime = ext switch
                {
                    ".png" => "image/png",
                    ".jpg" or ".jpeg" => "image/jpeg",
                    ".webp" => "image/webp",
                    ".bmp" => "image/bmp",
                    _ => "application/octet-stream",
                };
                return new ResourcePayload( 200, mime, ReadFileCached(file), NoStore: false);
            }
            if (path.StartsWith("/api/font/", StringComparison.Ordinal))
            {
                var name = Uri.UnescapeDataString(path["/api/font/".Length..]);
                if (name is not ("SourceHanSansCN-Normal.otf" or "SourceHanSansCN-Bold.otf" or "Roboto-Black.ttf"))
                {
                    return new ResourcePayload( 404, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(ErrorJson("font not found")), NoStore: true);
                }
                var fontFile = Path.Combine(AppContext.BaseDirectory, "Battle", name);
                if (!File.Exists(fontFile))
                {
                    return new ResourcePayload( 404, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(ErrorJson("font file missing")), NoStore: true);
                }
                var mime = name.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) ? "font/ttf" : "font/otf";
                return new ResourcePayload( 200, mime, ReadFileCached(fontFile), NoStore: false);
            }
            return new ResourcePayload( 404, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(ErrorJson("not found")), NoStore: true);
        }
        catch (Exception ex)
        {
            return new ResourcePayload( 500, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(ErrorJson(ex.Message)), NoStore: true);
        }
    }

    private byte[] ReadFileCached(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) { return File.ReadAllBytes(path); }
        lock (cacheGate)
        {
            if (fileCache.TryGetValue(path, out var hit) && hit.Length == info.Length && hit.Ticks == info.LastWriteTimeUtc.Ticks)
            {
                return hit.Bytes;
            }
        }
        var bytes = File.ReadAllBytes(path);
        lock (cacheGate)
        {
            fileCache[path] = (info.Length, info.LastWriteTimeUtc.Ticks, bytes);
        }
        return bytes;
    }

    private sealed record ResourcePayload(int Status, string ContentType, byte[] Data, bool NoStore);

    private static CoreWebView2WebResourceResponse BytesResponse(
        CoreWebView2Environment env, int status, string contentType, byte[] bytes, bool noStore)
    {
        var headers = $"Content-Type: {contentType}\r\nCache-Control: {(noStore ? "no-store" : "public, max-age=86400")}\r\nContent-Length: {bytes.Length}\r\n";
        return env.CreateWebResourceResponse(new MemoryStream(bytes), status, status == 200 ? "OK" : "Error", headers);
    }

    internal static int Run(bool check,Form? owner=null,bool offline=false,WebMenu? menu=null,OrcxV5ContentService? content=null)
    {
        var basePack = OrcxV5ContentService.ResolveBasePackRoot();
        string? verifyWorkspace = null;
        string? verifyUserData = null;
        OrcxV5ContentService service;
        if (check)
        {
            verifyWorkspace = Path.Combine(AppContext.BaseDirectory, "collection-web-verify-ws");
            verifyUserData = Path.Combine(AppContext.BaseDirectory, "collection-web-verify-data");
            TryDeleteDir(verifyWorkspace);
            TryDeleteDir(verifyUserData);
            service = new OrcxV5ContentService(basePack, verifyWorkspace);
        }
        else
        {
            service = content??new OrcxV5ContentService(basePack);
        }

        // CSS also requests /api/font. Keep even that request from constructing the card pool before OE paints.
        var logoReady=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if(menu?.ShowIntro!=true)logoReady.TrySetResult(true);
        var appTask = new Lazy<Task<CollectionWebPrototype>>(() => Task.Run(() => new CollectionWebPrototype(service)));
        var exitCode = 0;
        using var form = new Form
        {
            Text = "OrC-KSD",
            Icon = GameBrand.Icon,
            ClientSize = new Size(1280, menu!=null?720:820),
            MinimumSize = new Size(360, 320),
            StartPosition = FormStartPosition.CenterScreen,
            BackColor = menu?.ShowIntro==true ? Color.Black : Color.FromArgb(15, 25, 27),
            KeyPreview = true,
        };
        var webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = menu?.ShowIntro==true ? Color.Black : Color.FromArgb(15, 25, 27),
        };
        form.Disposed+=(_,_)=>logoReady.TrySetResult(false);
        form.Controls.Add(webView);
        using var boot=new MenuLoading();
        form.Controls.Add(boot);
        boot.Visible=menu?.ShowIntro!=true;
        form.Load+=(_,_)=>{if(boot.Visible)boot.BringToFront();};
        webView.NavigationCompleted+=(_,_)=>boot.Visible=false;
        string appearancePath=menu?.VerifyNavigation==true
            ? BattleAppearance.ProbePath
            : BattleAppearance.ProfilePath;
        if(menu?.VerifyNavigation==true) form.Disposed+=(_,_)=>{
            foreach(var key in new[]{"","preset-0","preset-1"}) File.Delete(BattleAppearance.DeckFile(appearancePath,key));
        };

        form.Load += async (_, _) =>
        {
            try
            {
                var userData = verifyUserData ?? Path.Combine(AppContext.BaseDirectory, "collection-web-data");
                Directory.CreateDirectory(userData);
                var env = await CoreWebView2Environment.CreateAsync(null, userData);
                await webView.EnsureCoreWebView2Async(env);
                var core = webView.CoreWebView2;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreDevToolsEnabled = true;
                core.Settings.AreDefaultContextMenusEnabled = true;
                core.Settings.IsZoomControlEnabled = true;
                core.Settings.AreBrowserAcceleratorKeysEnabled = true;
                var root = Path.Combine(AppContext.BaseDirectory, "web", "collection");
                core.SetVirtualHostNameToFolderMapping("intro.orc.local", Path.Combine(root,"startup"), CoreWebView2HostResourceAccessKind.Allow);
                core.AddWebResourceRequestedFilter("https://orc.local/*", CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += async (_, e) =>
                {
                    var deferral = e.GetDeferral();
                    try
                    {
                        var uri = new Uri(e.Request.Uri);
                        if (!uri.AbsolutePath.StartsWith("/api/", StringComparison.Ordinal))
                        {
                            if (!form.IsDisposed) e.Response = HandleStaticFile(uri.AbsolutePath, env);
                            return;
                        }
                        if(!await logoReady.Task.WaitAsync(TimeSpan.FromSeconds(12)))return;
                        var app = await appTask.Value;
                        var payload = await Task.Run(() => app.HandleApi(uri));
                        if (!form.IsDisposed) e.Response = BytesResponse(env, payload.Status, payload.ContentType,
                            payload.Data, payload.NoStore);
                    }
                    catch (Exception ex)
                    {
                        if (!form.IsDisposed) e.Response = BytesResponse(env, 500, "application/json; charset=utf-8",
                            Encoding.UTF8.GetBytes(ErrorJson(ex.Message)), noStore: true);
                    }
                    finally { deferral.Complete(); }
                };

                string Key(int index)=>index<2?"preset-"+index:service.ListV5Decks()[index-2].FilePath;
                string FileFor(int index)=>BattleAppearance.DeckFile(appearancePath,Key(index));
                BattleAppearance Resolve(int index)=>BattleAppearance.Load(File.Exists(FileFor(index))?FileFor(index):appearancePath);
                var nav = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnNav(object? s, CoreWebView2NavigationCompletedEventArgs e)
                {
                    core.NavigationCompleted -= OnNav;
                    nav.TrySetResult(e.IsSuccess);
                }
                core.NavigationCompleted += OnNav;
                core.WebMessageReceived+=async (_,e)=>{
                    if(e.Source!="https://orc.local/index.html")return;
                    var message=e.TryGetWebMessageAsString();
                    if(message.StartsWith("studio-card:",StringComparison.Ordinal))
                    {
                        var cardId=message["studio-card:".Length..];
                        if(!form.IsDisposed)form.BeginInvoke(()=>OpenCardInStudio(form,service,cardId));
                        return;
                    }
                    if(!message.StartsWith("edit-face:",StringComparison.Ordinal))return;
                    try
                    {
                        var app=await appTask.Value;
                        if(!app.faceData.TryGetValue(message[10..],out var data)||form.IsDisposed)return;
                        // Leave the WebView callback before entering a modal WinForms loop.
                        form.BeginInvoke(async ()=>{
                            try
                            {
                                using var editor=new FaceEditor(data){Icon=form.Icon};
                                if(editor.ShowDialog(form)==DialogResult.OK&&!form.IsDisposed)
                                    await core.ExecuteScriptAsync("window.refreshFaces?.()");
                            }
                            catch(Exception ex){if(!form.IsDisposed)MessageBox.Show(form,ex.Message,"卡面编辑");}
                        });
                    }
                    catch(Exception ex){System.Diagnostics.Trace.TraceError(ex.Message);}
                };
                if(menu!=null)
                {
                    core.SetVirtualHostNameToFolderMapping("table.orc.local", BattleFiles.PathOf(""), CoreWebView2HostResourceAccessKind.Allow);
                    if(menu.ShowIntro)
                        await core.AddScriptToExecuteOnDocumentCreatedAsync(File.ReadAllText(Path.Combine(root,"intro.js")));
                    var state=JsonSerializer.Serialize(new { appearance=new BattleAppearance(),presets=MatchDecks.Presets(),selected=menu.Selected,report=menu.Report,intro=menu.ShowIntro,persistent=menu.RunMatch!=null });
                    await core.AddScriptToExecuteOnDocumentCreatedAsync("window.orcMenu="+state);
                    core.NavigationStarting+=(_,e)=>e.Cancel=e.Uri!="https://orc.local/index.html";
                    bool launching = false;
                    core.WebMessageReceived+=async (_,e)=>{
                        if(e.Source!="https://orc.local/index.html") return;
                        var msg=e.TryGetWebMessageAsString();
                        if(msg=="looks")
                        {
                            var all=new Dictionary<string,BattleAppearance>{{"",BattleAppearance.Load(appearancePath)}};
                            foreach(var key in service.ListV5Decks().Select(d=>d.FilePath).Prepend("preset-0").Prepend("preset-1"))
                            {
                                var path=BattleAppearance.DeckFile(appearancePath,key);
                                if(File.Exists(path)) all[key]=BattleAppearance.Load(path);
                            }
                            await core.ExecuteScriptAsync("window.receiveLooks("+JsonSerializer.Serialize(all)+")");
                            return;
                        }
                        if(msg.StartsWith("appearance:",StringComparison.Ordinal))
                        {
                            bool saved=false;
                            try
                            {
                                if(msg.Length>4096) throw new InvalidDataException();
                                using var payload=JsonDocument.Parse(msg[11..]);
                                var key=payload.RootElement.GetProperty("key").GetString()!;
                                var file=BattleAppearance.DeckFile(appearancePath,key);
                                var look=payload.RootElement.GetProperty("look");
                                if(look.ValueKind==JsonValueKind.Null && key!="") File.Delete(file);
                                else BattleAppearance.Parse(look.GetRawText()).Save(file);
                                saved=true;
                            }
                            catch(Exception ex){System.Diagnostics.Trace.TraceError("Appearance save failed: "+ex);}
                            await core.ExecuteScriptAsync("window.orcAppearanceSaved("+JsonSerializer.Serialize(saved)+")");
                            return;
                        }
                        if(msg.StartsWith("intro:"))
                        {
                            if(msg!="intro:OpenEngine playing")logoReady.TrySetResult(true);
                            if(msg == "intro:OpenEngine playing" && !webView.ContainsFocus && Form.ActiveForm == form)
                                webView.Focus();
                            Console.WriteLine("STARTUP "+msg[6..]);
                            return;
                        }
                        if(menu.PrepareMatch != null && (msg=="again" || msg.StartsWith("start:")))
                        {
                            int? selection = null;
                            if(msg!="again")
                            {
                                if(!int.TryParse(msg.AsSpan(6), out var selected) || selected<0) return;
                                selection=selected;
                            }
                            if(launching) return;
                            launching=true;
                            try
                            {
                                if(menu.VerifyNavigation)
                                {
                                    await Task.Delay(260);
                                    await CaptureAsync(webView,Path.Combine(AppContext.BaseDirectory,"sortie-loading.png"));
                                }
                                if(selection is int selectedDeck) BattleAppearance.Active=Resolve(selectedDeck);
                                await menu.PrepareMatch(selection);
                                if(form.IsDisposed) return;
                                await Task.Yield();
                                form.Hide();
                                var report = menu.RunMatch!();
                                await core.ExecuteScriptAsync("window.orcMatchFinished("+JsonSerializer.Serialize(report)+")");
                            }
                            catch(Exception ex)
                            {
                                if(!form.IsDisposed) await core.ExecuteScriptAsync("window.orcMatchFailed("+JsonSerializer.Serialize(ex.Message)+")");
                            }
                            finally
                            {
                                launching=false;
                                if(!form.IsDisposed){form.Show();form.Activate();}
                            }
                            return;
                        }
                        if(msg=="studio"){Sortie.OpenStudio(form);return;}
                        if(msg.StartsWith("start:") && int.TryParse(msg[6..],out int choice) &&
                            choice>=0 && choice<2+service.ListV5Decks().Count)
                            menu.Order=new("start",choice);
                        else if(msg is "exit" or "again" or "home") menu.Order=new(msg);
                        else return;
                        form.BeginInvoke(form.Close);
                    };
                }
                if(check) await core.AddScriptToExecuteOnDocumentCreatedAsync("window.orcChecking=true");
                core.Navigate(offline?new Uri(Path.Combine(AppContext.BaseDirectory,"OrC-Mobile.html")).AbsoluteUri:"https://orc.local/index.html");
                var navOk = await nav.Task.WaitAsync(TimeSpan.FromSeconds(20));
                if (!navOk)
                {
                    throw new InvalidOperationException("卡牌收藏 Web 页面导航失败。");
                }
                if (!await WaitUntilAsync(webView, "window.__orcReady === true", 30000))
                {
                    var diag = await EvalAsync(webView, "JSON.stringify({href:location.href,readyState:document.readyState,title:document.title,body:(document.body?document.body.innerText.slice(0,300):''),errors:window.__orcErrors||[]})");
                    throw new InvalidOperationException("卡牌收藏 Web 页面初始化超时：" + diag);
                }

                if(menu?.VerifyNavigation==true)
                {
                    async Task ClickOnce(string id)
                    {
                        if (!await WaitUntilAsync(webView, $"!!document.getElementById('{id}')", 8000))
                            throw new InvalidOperationException("Missing button " + id);
                        if (await EvalAsync(webView, $"(() => {{const b=document.getElementById('{id}'),r=b.getBoundingClientRect();return !b.disabled && b.contains(document.elementFromPoint(r.x+r.width/2,r.y+r.height/2));}})()") != "true")
                            throw new InvalidOperationException("Blocked button " + id);
                        await EvalAsync(webView, $"document.getElementById('{id}').click()");
                    }
                    await EvalAsync(webView, "window.launcherProbeIdentity = 42");
                    await ClickOnce("wardrobe");
                    await ClickOnce("back-star");
                    await ClickOnce("DeskTab");
                    await ClickOnce("desk-felt");
                    await ClickOnce("toggleKnife");
                    await Task.Delay(300);
                    await CaptureAsync(webView,Path.Combine(AppContext.BaseDirectory,"wardrobe.png"));
                    await ClickOnce("applyLook");
                    if(!await WaitUntilAsync(webView,"!document.querySelector('#appearanceDialog')",4000) ||
                        BattleAppearance.Load(appearancePath)!=new BattleAppearance("star","felt",true,false))
                        throw new Exception("Appearance round trip failed");
                    await ClickOnce("wardrobe");
                    await ClickOnce("resetLook");
                    await ClickOnce("cancelLook");
                    if(BattleAppearance.Load(appearancePath).Back!="star") throw new Exception("Cancelled change persisted");
                    Console.WriteLine("APPEARANCE_OK save, reopen, cancel");
                    for (int i=0; i<3; i++)
                    {
                        await ClickOnce("battle");
                        await ClickOnce("library");
                        await ClickOnce("leaveArchive");
                    }
                    await ClickOnce("battle");
                    if (!await WaitUntilAsync(webView, "!!document.getElementById('aiDeck') && document.getElementById('aiDeck').textContent.startsWith('AI 对手')", 6000))
                        throw new InvalidOperationException("作战室缺少 AI 对手卡组入口");
                    await ClickOnce("aiDeck");
                    if (!await WaitUntilAsync(webView, "!!document.getElementById('deckTarget')?.classList.contains('ai') && document.getElementById('deckTarget').textContent.includes('AI')", 6000))
                        throw new InvalidOperationException("AI 对手卡组入口未切到 AI 编辑模式");
                    await ClickOnce("sortie");
                    if (!await WaitUntilAsync(webView, "!!document.getElementById('aiDeck') && !!document.getElementById('pick0')", 8000))
                        throw new InvalidOperationException("AI 对手卡组编辑返回作战室失败");
                    Console.WriteLine("AI_OPPONENT_UI_OK");
                    if(!Environment.GetCommandLineArgs().Contains("--full-look"))
                    {
                        await ClickOnce("pick0");
                        await ClickOnce("start");
                        if(!await WaitUntilAsync(webView,"!document.querySelector('#march') && !!document.querySelector('#pick1')",40000)
                            || BattleAppearance.Active?.Back!="star") throw new Exception("Global look did not reach the first battle");
                        Console.WriteLine("FIRST_LOOK_OK");
                    }
                    await ClickOnce("pick1");
                    await ClickOnce("deckLook");
                    await ClickOnce("back-crown");
                    await ClickOnce("toggleKnife");
                    await EvalAsync(webView,"document.querySelector('#leftProp').value='JapaneseBugleHorn';document.querySelector('#leftProp').dispatchEvent(new Event('change'))");
                    await ClickOnce("HqTab");
                    await ClickOnce("asset0");
                    await ClickOnce("DeskTab");
                    await ClickOnce("asset0");
                    await ClickOnce("BackTab");
                    await ClickOnce("asset0");
                    await Task.Delay(800);
                    await CaptureAsync(webView,Path.Combine(AppContext.BaseDirectory,"deck-preview.png"));
                    await ClickOnce("applyLook");
                    if(!await WaitUntilAsync(webView,"!document.querySelector('#appearanceDialog')",5000))throw new Exception("Deck save failed");
                    await ClickOnce("pick0");
                    await ClickOnce("pick1");
                    await ClickOnce("deckLook");
                    if(!await WaitUntilAsync(webView,"document.querySelector('#leftProp')?.value==='JapaneseBugleHorn'",3000))
                        throw new Exception("Deck override missing");
                    await ClickOnce("cancelLook");
                    if(Resolve(0).Back!="star"||Resolve(1).Hq=="default"||Resolve(1).Back.Length!=64||Resolve(1).Desk.Length!=64)
                        throw new Exception("Deck isolation failed");
                    Console.WriteLine("DECK_LOOK_OK");
                    if(Environment.GetCommandLineArgs().Contains("--verify-face-battle"))
                    {
                        if(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ORC_WORKSPACE_ROOT")) ||
                            service.ListV5Decks().Any() || FaceAlbum.Find("art_check")?.FieldKey==null)
                            throw new Exception("Requires isolated face-check installation with no decks");
                        await ClickOnce("library");
                        await EvalAsync(webView,"document.getElementById('search').value='art_check';document.getElementById('search').dispatchEvent(new Event('input',{bubbles:true}))");
                        if(!await WaitUntilAsync(webView,"document.querySelector('.card[data-id=art_check] .customFace')?.naturalWidth===500",8000))
                            throw new Exception("Installed face missing in collection");
                        await EvalAsync(webView,"for(let i=0;i<12;i++)document.querySelector('.card[data-id=art_check]').click();document.getElementById('deckName').value='双面异画验证';");
                        await ClickOnce("saveDeck");
                        if(!await WaitUntilAsync(webView,"window.__orcLastOp?.ok===true",5000) ||
                            !service.ListV5Decks().Single().CardIds.SequenceEqual(Enumerable.Repeat("art_check",12)))
                            throw new Exception("Face deck mismatch");
                        await CaptureAsync(webView,Path.Combine(AppContext.BaseDirectory,"face-deck.png"));
                        await ClickOnce("leaveArchive");
                        await ClickOnce("battle");
                        await ClickOnce("pick2");
                        Console.WriteLine("FACE_DECK_OK");
                    }
                    await ClickOnce("start");
                    if(Environment.GetCommandLineArgs().Contains("--full-look"))
                    {
                        if(!await WaitUntilAsync(webView,"!!document.querySelector('#again')",320000)) throw new Exception("No settlement");
                        await CaptureAsync(webView,Path.Combine(AppContext.BaseDirectory,"look-result.png"));
                        await ClickOnce("home");
                        await ClickOnce("battle");
                    }
                    if (!await WaitUntilAsync(webView, "window.launcherProbeIdentity===42 && !document.querySelector('#start')?.disabled && !!document.querySelector('#pick0')", 40000))
                        throw new InvalidOperationException("Battle did not return to the original launcher");
                    menu.NavigationVerified = true;
                    Console.WriteLine("LAUNCHER_OK 3 navigation cycles and battle return in one document");
                    form.Close();
                    return;
                }
                if(menu?.Check==true)
                {
                    async Task Click(string id)
                    {
                        if(!await WaitUntilAsync(webView,$"!!document.getElementById('{id}')",4000))
                            throw new Exception("未找到 "+id);
                        if(!await WaitUntilAsync(webView,$"(() => {{ const b=document.getElementById('{id}'),r=b.getBoundingClientRect();return !b.disabled && b.contains(document.elementFromPoint(r.x+r.width/2,r.y+r.height/2)); }})()",2500))
                            throw new Exception("按钮不可点击 "+id);
                        await EvalAsync(webView,$"document.getElementById('{id}').click()");
                    }
                    async Task Shot(string id)
                    {
                        await Task.Delay(350);
                        if(menu.Selected==-2)return; // Studio checks the saved deck, not browser screenshots.
                        await CaptureAsync(webView,Path.Combine(AppContext.BaseDirectory,id+".png")).WaitAsync(TimeSpan.FromSeconds(8));
                    }
                    if(menu.Report==null && menu.Selected==-1)
                    {
                        await Shot("ui-return");
                        await Click("exit");
                    }
                    else if(menu.Report==null)
                    {
                        await Shot("ui-home");
                        await Click("library");
                        await Shot("ui-collection");
                        await Click("fee1");
                        await EvalAsync(webView, """
                            (() => {
                              const input=document.getElementById('search');
                              input.value='zz_entry_test';
                              input.dispatchEvent(new Event('input',{bubbles:true}));
                            })()
                            """);
                        if(!await WaitUntilAsync(webView,"window.__orcDebug().filtered===1 && !!document.querySelector('.card[data-id=zz_entry_test] .op')",4000))
                            throw new Exception("演习部队筛选失败");
                        await EvalAsync(webView,"document.querySelector('.card').dispatchEvent(new PointerEvent('pointerenter',{pointerType:'mouse'}))");
                        await Shot("ui-hover");
                        await EvalAsync(webView, """
                            (() => {
                              const card=document.querySelector('.card'), drop=document.querySelector('.side');
                              const dataTransfer=new DataTransfer();
                              for(const [el,event] of [[card,'dragstart'],[drop,'dragover'],[drop,'drop'],[card,'dragend']])
                                el.dispatchEvent(new DragEvent(event,{bubbles:true,cancelable:true,dataTransfer}));
                            })()
                            """);
                        if(await EvalAsync(webView,"window.__orcDebug().deck.length")!="1")throw new Exception("拖入失败");
                        await EvalAsync(webView, """
                            (() => {
                              const card=document.querySelector('.card');
                              for(let i=0;i<12;i++)card.click();
                              card.dispatchEvent(new MouseEvent('contextmenu',{bubbles:true}));
                              document.getElementById('deckName').value='试打演习';
                            })()
                            """);
                        await Click("saveDeck");
                        if(!await WaitUntilAsync(webView,"window.__orcLastOp?.ok===true",5000) ||
                            service.ListV5Decks().Single().CardIds.Count!=12)throw new Exception("牌组保存失败");
                        await Shot("ui-saved");
                        await Click("manage");
                        await Click("newDeck");
                        await EvalAsync(webView,"document.querySelector('.deck-load').click()");
                        if(await EvalAsync(webView,"window.__orcDebug().deck.length")!="12")
                            throw new Exception("重新载入牌组失败");
                        if(menu.Selected==-2){form.Close();return;}
                        await Click("sortie");
                        await Shot("ui-room");
                        if(await EvalAsync(webView,"document.querySelector('#pick2')?.getAttribute('aria-pressed')==='true'")!="true")
                            throw new Exception("没有默认选中新保存的牌组");
                        await Click("custom");
                        await Click("preset");
                        await Click("pick1");
                        await Click("all");
                        await Click("pick2");
                        await Task.Delay(250);
                        if(!await WaitUntilAsync(webView,"document.querySelector('#pick2').getAttribute('aria-pressed')==='true' && document.querySelector('.selected h2').textContent===document.querySelector('#pick2 span').textContent && !document.querySelector('#start').disabled",2000))
                            throw new Exception("Selected deck did not update");
                        await Shot("ui-decks");
                        await Click("start");
                    }
                    else
                    {
                        await Shot("ui-report");
                        await Click(menu.Selected==1?"again":"home");
                    }
                }
                if (check)
                {
                    exitCode = await RunVerifyAsync(form, webView, await appTask.Value,offline).ConfigureAwait(true) ? 0 : 1;
                    form.Close();
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                exitCode = 1;
                if (form.IsHandleCreated) { form.BeginInvoke(form.Close); }
            }
        };

        if (menu?.RunMatch != null) Application.Run(form);
        else if(menu!=null) form.ShowDialog();
        else if(owner==null) Application.Run(form);
        else form.ShowDialog(owner);
        if (verifyWorkspace is not null) { TryDeleteDir(verifyWorkspace); }
        if (verifyUserData is not null) { TryDeleteDir(verifyUserData); }
        return exitCode;
    }

    private static void TryDeleteDir(string dir)
    {
        try { if (Directory.Exists(dir)) { Directory.Delete(dir, true); } } catch { }
    }

    private static async Task<string> EvalAsync(WebView2 webView, string script)
        => await webView.CoreWebView2.ExecuteScriptAsync(script);

    private static async Task<bool> WaitUntilAsync(WebView2 webView, string jsBoolExpr, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            var r = await EvalAsync(webView, $"Boolean({jsBoolExpr})");
            if (string.Equals(r.Trim(), "true", StringComparison.Ordinal)) { return true; }
            await Task.Delay(100);
        }
        return false;
    }

    private static async Task<JsonObject> DebugAsync(WebView2 webView)
    {
        var raw = await EvalAsync(webView, "JSON.stringify(window.__orcDebug())");
        var json = JsonNode.Parse(JsonSerializer.Deserialize<string>(raw) ?? "{}") as JsonObject;
        return json ?? new JsonObject();
    }

    private static int IntOf(JsonObject obj, string key, int fallback = -1)
        => obj[key] is JsonValue v && v.TryGetValue<int>(out var i) ? i : fallback;

    private static double DoubleOf(JsonObject obj, string key)
        => obj[key] is JsonValue v && v.TryGetValue<double>(out var d) ? d : 0;

    private static string StrOf(JsonObject obj, string key, string fallback = "")
        => obj[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : fallback;

    private static async Task CaptureAsync(WebView2 webView, string path)
    {
        await using var fs = File.Create(path);
        await webView.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
    }

    private static async Task<bool> RunVerifyAsync(Form form, WebView2 webView, CollectionWebPrototype app,bool offline)
    {
        if(offline)
        {
            var size=form.ClientSize;
            form.ClientSize=new Size(844,390);
            foreach(var id in new[]{"battle","pick1","home","library"})
            {
                if(!await WaitUntilAsync(webView,$"!!document.getElementById('{id}')",4000))
                    throw new Exception("Mobile menu missing "+id);
                if(id=="home")
                {
                    if(await EvalAsync(webView,"document.querySelector('#start').disabled")!="true")
                        throw new Exception("Offline match enabled");
                    await Task.Delay(350);
                    await CaptureAsync(webView,Path.Combine(AppContext.BaseDirectory,"ui-mobile-room.png"));
                }
                await EvalAsync(webView,$"document.getElementById('{id}').click()");
            }
            form.ClientSize=size;
            await Task.Delay(400);
        }
        // 1) 初始加载：卡池数量与虚拟化渲染数量
        var d0 = await DebugAsync(webView);
        var total = IntOf(d0, "total");
        var rendered0 = IntOf(d0, "rendered");
        if (total != app.pool.Count) { throw new InvalidOperationException($"卡池数量不一致：页面 {total} / 后端 {app.pool.Count}"); }
        if (rendered0 <= 0) { throw new InvalidOperationException("初始没有渲染任何卡牌。"); }
        if (rendered0 >= total) { throw new InvalidOperationException($"未启用虚拟化：DOM 卡牌数 {rendered0} / 总卡池 {total}"); }

        if(!offline && Environment.GetCommandLineArgs().Contains("--verify-face-choice"))
        {
            var key=app.faceData.Keys.First(id=>FaceAlbum.Find(id)?.Shape=="whole");
            string Search(string value)=>"(()=>{const q=document.getElementById('search');q.value="+
                JsonSerializer.Serialize(value)+";q.dispatchEvent(new Event('input',{bubbles:true}));})()";
            await EvalAsync(webView,Search(key));
            if(!await WaitUntilAsync(webView,"document.querySelector('.alternate .customFace')?.naturalWidth===500",6000))
                throw new Exception("Equipped whole card did not render");
            await CaptureAsync(webView,Path.Combine(AppContext.BaseDirectory,"collection-whole.png"));
            await EvalAsync(webView,Search(""));
            if(!await WaitUntilAsync(webView,"document.querySelectorAll('.card').length>1",3000))
                throw new Exception("Card search reset failed");
            Console.WriteLine("WHOLE_CARD_OK "+key);
        }

        // 2) 中文 IME 组合输入：组合期间不筛选，compositionend 后才筛选
        await EvalAsync(webView, """
            (() => {
              const input = document.getElementById('search');
              input.focus();
              input.dispatchEvent(new CompositionEvent('compositionstart', { bubbles: true, data: '' }));
              input.value = 'shang';
              input.dispatchEvent(new InputEvent('input', { bubbles: true, isComposing: true, data: 'shang' }));
            })();
            """);
        await Task.Delay(120);
        var composing = await DebugAsync(webView);
        if (!(composing["composing"] is JsonValue cv && cv.TryGetValue<bool>(out var isComp) && isComp))
        {
            throw new InvalidOperationException("IME 组合状态未生效。");
        }
        if (IntOf(composing, "filtered") != total)
        {
            throw new InvalidOperationException($"IME 组合期间不应触发筛选：filtered={IntOf(composing, "filtered")} total={total}");
        }
        await EvalAsync(webView, """
            (() => {
              const input = document.getElementById('search');
              input.value = '伤害';
              input.dispatchEvent(new CompositionEvent('compositionend', { bubbles: true, data: '伤害' }));
            })();
            """);
        await Task.Delay(150);
        var afterIme = await DebugAsync(webView);
        var imeFiltered = IntOf(afterIme, "filtered");
        if (imeFiltered <= 0 || imeFiltered >= total)
        {
            throw new InvalidOperationException($"IME 组合结束后筛选结果异常：filtered={imeFiltered} total={total}");
        }
        // 清空搜索
        await EvalAsync(webView, """
            (() => {
              const input = document.getElementById('search');
              input.value = '';
              input.dispatchEvent(new InputEvent('input', { bubbles: true, isComposing: false }));
            })();
            """);
        await Task.Delay(120);
        if (IntOf(await DebugAsync(webView), "filtered") != total)
        {
            throw new InvalidOperationException("清空搜索后未恢复完整卡池。");
        }

        // 3) 类型筛选
        await EvalAsync(webView, "document.querySelector('[data-type=\"unit\"]').click()");
        await Task.Delay(150);
        var unitDebug = await DebugAsync(webView);
        var unitFiltered = IntOf(unitDebug, "filtered");
        if (unitFiltered <= 0 || unitFiltered >= total) { throw new InvalidOperationException($"类型筛选结果异常：{unitFiltered}"); }
        var allUnit = await EvalAsync(webView, "Array.from(document.querySelectorAll('.card')).every(el => el.dataset.type === 'unit')");
        if (!string.Equals(allUnit.Trim(), "true", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("类型筛选后仍渲染了非单位卡。");
        }
        await EvalAsync(webView, "document.querySelector('[data-type=\"all\"]').click()");
        await Task.Delay(120);

        // 4) 虚拟化连续滚动：滚到底部 DOM 仍保持少量节点，且渲染到最后一批
        var beforeScroll = await DebugAsync(webView);
        await EvalAsync(webView, """
            (() => {
              const wrap = document.getElementById('gridWrap');
              wrap.scrollTop = wrap.scrollHeight;
              wrap.dispatchEvent(new Event('scroll'));
            })();
            """);
        await Task.Delay(250);
        var bottom = await DebugAsync(webView);
        var renderedBottom = IntOf(bottom, "rendered");
        var lastIndex = IntOf(bottom, "lastIndex");
        if (renderedBottom >= total || renderedBottom > 160)
        {
            throw new InvalidOperationException($"滚到底部后 DOM 节点未受限：rendered={renderedBottom} total={total}");
        }
        if (lastIndex < total - 80)
        {
            throw new InvalidOperationException($"滚到底部后未渲染尾部卡牌：lastIndex={lastIndex} total={total}");
        }
        await EvalAsync(webView, """
            (() => {
              const wrap = document.getElementById('gridWrap');
              wrap.scrollTop = 0;
              wrap.dispatchEvent(new Event('scroll'));
            })();
            """);
        await Task.Delay(150);

        // 5) 滚动性能采样（rAF 驱动连续滚动）
        await EvalAsync(webView, "window.__orcStartScrollSample(700)");
        if (!await WaitUntilAsync(webView, "window.__orcScrollPerf !== null", 15000))
        {
            throw new InvalidOperationException("滚动性能采样超时。");
        }
        var perfRaw = await EvalAsync(webView, "JSON.stringify(window.__orcScrollPerf)");
        var perf = JsonNode.Parse(JsonSerializer.Deserialize<string>(perfRaw) ?? "{}") as JsonObject ?? new JsonObject();
        await EvalAsync(webView, """
            (() => {
              const wrap = document.getElementById('gridWrap');
              wrap.scrollTop = 0;
              wrap.dispatchEvent(new Event('scroll'));
            })();
            """);
        await Task.Delay(150);

        // Exercise WebView hit testing and generated compatibility clicks.
        async Task Gesture(int index, bool drop, bool cancel=false)
        {
            var pos=JsonNode.Parse(await EvalAsync(webView,$$"""
                (()=>{const el=document.querySelectorAll('.card')[{{index}}];
                  el.scrollIntoView({block:'nearest'});
                  const r=el.getBoundingClientRect(),d=document.querySelector('.deck-list').getBoundingClientRect();
                  return [r.x+r.width/2,r.y+r.height/2,d.x+d.width/2,d.y+d.height/2]})()
                """))!.AsArray();
            double x=pos[0]!.GetValue<double>(),y=pos[1]!.GetValue<double>();
            async Task Input(string kind,object args) =>
                await webView.CoreWebView2.CallDevToolsProtocolMethodAsync("Input."+kind,JsonSerializer.Serialize(args));
            if(!offline){
                foreach(string type in new[]{"mousePressed","mouseReleased"})
                    await Input("dispatchMouseEvent",new{type,x,y,button="left",clickCount=1});
                return;
            }
            async Task Touch(string type,double tx,double ty) =>
                await Input("dispatchTouchEvent",new{type,touchPoints=type=="touchEnd"?Array.Empty<object>():new object[]{new{x=tx,y=ty}}});
            await Touch("touchStart",x,y);
            if(drop){
                await Touch("touchMove",x+32,y);
                await Touch("touchMove",cancel?x+48:pos[2]!.GetValue<double>(),pos[3]!.GetValue<double>());
            }
            await Touch("touchEnd",0,0);
            await Task.Delay(55);
        }
        if(offline){
            await Gesture(0,false);
            await Gesture(0,true,true);
            if(await EvalAsync(webView,"window.__orcDebug().deck.length")!="0")
                throw new Exception("Mobile tap or cancelled drag added a card");
        }
        await Gesture(0,true);
        if(await EvalAsync(webView,"window.__orcDebug().deck.length")!="1")
            throw new Exception("First click or drop did not add exactly one card");
        await Gesture(0,true);
        await EvalAsync(webView,"document.querySelector('.card').dispatchEvent(new MouseEvent('dblclick',{bubbles:true}))");
        if(await EvalAsync(webView,"window.__orcDebug().deck.length")!="2")
            throw new Exception("Repeat click count mismatch");
        await EvalAsync(webView,"document.querySelector('.deck-row').click()");
        await Gesture(1,true);
        Console.WriteLine(offline?"PASS tap=0 cancelled=0 drop=1 repeat=2 remove=1":"PASS single=1 repeat=2 dblclickExtra=0 remove=1");
        var deckDebug = await DebugAsync(webView);
        var deckCount = (deckDebug["deck"] as JsonArray)?.Count ?? 0;
        if (deckCount != 2) { throw new InvalidOperationException($"加入牌组失败：deck={deckCount}"); }
        var savedBefore = (await DebugAsync(webView))["savedDecks"] is JsonValue sv && sv.TryGetValue<int>(out var sb) ? sb : 0;
        await EvalAsync(webView, """
            (() => {
              document.getElementById('deckName').value = 'WebVerifyDeck';
              document.getElementById('saveDeck').click();
            })();
            """);
        if (!await WaitUntilAsync(webView, "window.__orcLastOp && window.__orcLastOp.type === 'save' && window.__orcLastOp.done === true", 10000))
        {
            throw new InvalidOperationException("保存牌组超时。");
        }
        var saveOp = JsonNode.Parse(JsonSerializer.Deserialize<string>(await EvalAsync(webView, "JSON.stringify(window.__orcLastOp)")) ?? "{}") as JsonObject ?? new JsonObject();
        if (!(saveOp["ok"] is JsonValue okv && okv.TryGetValue<bool>(out var saveOk) && saveOk))
        {
            throw new InvalidOperationException("保存牌组失败：" + StrOf(saveOp, "error"));
        }
        var persisted = app.service.ListV5Decks().FirstOrDefault(d => d.Name == "WebVerifyDeck");
        if(offline && await EvalAsync(webView,"JSON.parse(localStorage.getItem('orc.collection.decks.v1'))[0].cardIds.length")!="2")
            throw new InvalidOperationException("离线存储校验失败");
        if (!offline && (persisted is null || persisted.CardIds.Count != 2))
        {
            throw new InvalidOperationException("保存牌组未落盘到 bridge 工作区。");
        }
        var savedAfter = (await DebugAsync(webView))["savedDecks"] is JsonValue sa && sa.TryGetValue<int>(out var s2) ? s2 : 0;
        if (savedAfter != savedBefore + 1)
        {
            throw new InvalidOperationException($"保存后已保存牌组数量未增加：{savedBefore} -> {savedAfter}");
        }
        await EvalAsync(webView, """
            (() => {
              const rows = Array.from(document.querySelectorAll('.saved-deck'));
              const row = rows.find(r => r.dataset.name === 'WebVerifyDeck');
              if (row) { row.querySelector('.deck-del').click(); }
            })();
            """);
        if (!await WaitUntilAsync(webView, "window.__orcLastOp && window.__orcLastOp.type === 'delete' && window.__orcLastOp.done === true", 10000))
        {
            throw new InvalidOperationException("删除牌组超时。");
        }
        var delOp = JsonNode.Parse(JsonSerializer.Deserialize<string>(await EvalAsync(webView, "JSON.stringify(window.__orcLastOp)")) ?? "{}") as JsonObject ?? new JsonObject();
        if (!(delOp["ok"] is JsonValue dok && dok.TryGetValue<bool>(out var delOk) && delOk))
        {
            throw new InvalidOperationException("删除牌组失败：" + StrOf(delOp, "error"));
        }
        if(offline && await EvalAsync(webView,"localStorage.getItem('orc.collection.decks.v1')==='[]'")!="true")
            throw new InvalidOperationException("离线删除失败");
        if (app.service.ListV5Decks().Any(d => d.Name == "WebVerifyDeck"))
        {
            throw new InvalidOperationException("删除牌组后仍存在于 bridge 工作区。");
        }

        // 6b) AI 对手卡组：切换编辑对象 → 保存 → 设为对手 → 解析对局对手 → 删除并恢复默认
        if (!offline)
        {
            await EvalAsync(webView, """
                (() => {
                  window.orcSetDeckTarget && window.orcSetDeckTarget('ai');
                  const card = document.querySelector('.card');
                  if (card) { card.click(); card.click(); }
                  document.getElementById('deckName').value = 'WebVerifyAi';
                })();
                """);
            if (!await WaitUntilAsync(webView, "document.getElementById('deckTarget')?.classList.contains('ai')", 3000))
                throw new InvalidOperationException("未切换到 AI 对手卡组编辑模式。");
            await EvalAsync(webView, "document.getElementById('saveDeck').click()");
            if (!await WaitUntilAsync(webView, "window.__orcLastOp && window.__orcLastOp.type === 'save' && window.__orcLastOp.done === true && window.__orcLastOp.ok === true", 10000))
                throw new InvalidOperationException("保存 AI 对手卡组超时或失败。");
            var aiSaved = app.service.ListAiDecks().FirstOrDefault(d => d.Name == "WebVerifyAi");
            if (aiSaved is null || aiSaved.CardIds.Count == 0) { throw new InvalidOperationException("AI 对手卡组未落盘。"); }
            await EvalAsync(webView, """
                (() => {
                  const row = Array.from(document.querySelectorAll('.saved-deck')).find(r => r.dataset.name === 'WebVerifyAi');
                  row?.querySelector('.deck-active')?.click();
                })();
                """);
            if (!await WaitUntilAsync(webView, "window.__orcLastOp && window.__orcLastOp.type === 'ai-active' && window.__orcLastOp.done === true && window.__orcLastOp.ok === true", 10000))
                throw new InvalidOperationException("启用 AI 对手卡组失败。");
            if (app.service.GetActiveAiDeckFilePath() != aiSaved.FilePath || !app.service.ResolveActiveAiDeckCardIds(Array.Empty<string>()).SequenceEqual(aiSaved.CardIds))
                throw new InvalidOperationException("AI 对手卡组启用状态或对局解析不一致。");
            await EvalAsync(webView, """
                (() => {
                  const row = Array.from(document.querySelectorAll('.saved-deck')).find(r => r.dataset.name === 'WebVerifyAi');
                  row?.querySelector('.deck-del')?.click();
                })();
                """);
            if (!await WaitUntilAsync(webView, "window.__orcLastOp && window.__orcLastOp.type === 'delete' && window.__orcLastOp.done === true && window.__orcLastOp.ok === true", 10000))
                throw new InvalidOperationException("删除 AI 对手卡组失败。");
            if (app.service.ListAiDecks().Any(d => d.Name == "WebVerifyAi") || app.service.GetActiveAiDeckFilePath() != "")
                throw new InvalidOperationException("删除 AI 对手卡组后仍残留或未恢复默认对手。");
            await EvalAsync(webView, "window.orcSetDeckTarget && window.orcSetDeckTarget('player')");
            Console.WriteLine("AI_DECK_OK save, activate, resolve, delete");
        }

        // 7) 桌面截图（选中一张有插画的卡）
        await EvalAsync(webView, "document.getElementById('toast').hidden = true; window.__orcSelectFirstWithArt && window.__orcSelectFirstWithArt()");
        await Task.Delay(350);
        var desktopPng = Path.Combine(AppContext.BaseDirectory, "collection-web.png");
        await CaptureAsync(webView, desktopPng);

        // 8) 窄屏（移动端布局）适配验证
        form.ClientSize = new Size(844, 390);
        await Task.Delay(450);
        var compact = await DebugAsync(webView);
        var layout = StrOf(compact, "layout");
        var cols = IntOf(compact, "cols");
        if (layout != "wide" || cols!=4) { throw new InvalidOperationException($"横屏未切到四列布局：{layout}"); }
        await EvalAsync(webView, "document.getElementById('toast').hidden = true");
        await Task.Delay(120);
        await EvalAsync(webView,"document.getElementById('deckName').value='联合演习';document.getElementById('toast').hidden=true;");
        for(int i=0;i<8;i++)await Gesture(i,true);
        await EvalAsync(webView,"document.getElementById('gridWrap').scrollTop=0;document.getElementById('magnifier').hidden=true;");
        await Task.Delay(250);
        if(await EvalAsync(webView,"document.querySelectorAll('.deck-row').length>=8 && document.querySelector('.side').getBoundingClientRect().left > innerWidth*0.7")!="true")
            throw new Exception("横屏牌表未正确显示");
        var mobilePng = Path.Combine(AppContext.BaseDirectory, "collection-web-mobile.png");
        await CaptureAsync(webView, mobilePng);
        form.ClientSize = new Size(1280, 820);
        await Task.Delay(350);
        if (StrOf(await DebugAsync(webView), "layout") != "wide")
        {
            throw new InvalidOperationException("恢复宽屏后布局未恢复。");
        }

        // 9) 内存与指标
        var finalDebug = await DebugAsync(webView);
        var jsHeapMb = DoubleOf(finalDebug, "heapMB");
        double browserMb = 0;
        try
        {
            var pid = (int)webView.CoreWebView2.BrowserProcessId;
            using var proc = Process.GetProcessById(pid);
            browserMb = Math.Round(proc.WorkingSet64 / 1024.0 / 1024.0, 1);
        }
        catch (Exception) { }

        Console.WriteLine(
            $"COLLECTION_WEB OK pool={total} rendered={rendered0} bottomRendered={renderedBottom} lastIndex={lastIndex} " +
            $"scrollFrames={IntOf(perf, "frames")} scrollAvgMs={DoubleOf(perf, "avgMs"):F2} scrollP95Ms={DoubleOf(perf, "p95Ms"):F2} " +
            $"renderAvgMs={DoubleOf(perf, "renderAvgMs"):F2} jsHeapMB={jsHeapMb:F1} browserMB={browserMb:F1} " +
            $"landscapeCols={cols} savedDeck=1 screenshot={desktopPng} mobileScreenshot={mobilePng}");
        return true;
    }
}
