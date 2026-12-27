using Android.App;
using Android.Content;
using Android.OS;
using Android.Provider;
using Android.Runtime;
using Android.Webkit;
using Android.Widget;
using Java.Interop;
using Kards.Ui.OrcxBridge;
using Orc.Orcx;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace OrcMobile;

[Activity(Label = "OrC-KSD 收藏", MainLauncher = true, Theme = "@android:style/Theme.Material.NoActionBar",
    ConfigurationChanges = Android.Content.PM.ConfigChanges.Orientation | Android.Content.PM.ConfigChanges.ScreenSize |
                          Android.Content.PM.ConfigChanges.KeyboardHidden | Android.Content.PM.ConfigChanges.ScreenLayout |
                          Android.Content.PM.ConfigChanges.SmallestScreenSize | Android.Content.PM.ConfigChanges.UiMode)]
public class MainActivity : Activity
{
    private const int FileChooserRequest = 4321;
    private WebView? _web;
    private OrcxV5ContentService? _service;
    private OrcxMobileHostApi? _api;
    private readonly object _serviceGate = new();
    private IValueCallback? _filePathCallback;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        HookCrashLogging();
        Window?.SetStatusBarColor(Android.Graphics.Color.Rgb(15, 25, 27));
        Window?.SetNavigationBarColor(Android.Graphics.Color.Rgb(15, 25, 27));

#if DEBUG
        WebView.SetWebContentsDebuggingEnabled(true);
#endif
        _web = new WebView(this);
        _web.SetBackgroundColor(Android.Graphics.Color.Rgb(15, 25, 27));
        _web.Settings.JavaScriptEnabled = true;
        _web.Settings.DomStorageEnabled = true;
        _web.Settings.DatabaseEnabled = true;
        _web.Settings.AllowFileAccess = true;
        _web.Settings.AllowContentAccess = true;
        _web.Settings.MediaPlaybackRequiresUserGesture = false;
        _web.Settings.SetSupportZoom(false);
        _web.Settings.BuiltInZoomControls = false;
        _web.Settings.DisplayZoomControls = false;
        _web.Settings.UseWideViewPort = false;
        _web.Settings.LoadWithOverviewMode = false;
        _web.SetWebViewClient(new LocalClient());
        _web.SetWebChromeClient(new ChromeClient(this));
        _web.AddJavascriptInterface(new HostBridge(this), "OrcHost");
        SetContentView(_web);
        _web.LoadUrl("file:///android_asset/OrC-Mobile.html");
        if (Intent?.GetStringExtra("selftest") == "1")
        {
            Task.Run(RunSelfTest);
        }
    }

    internal static void LogCrash(string tag, Exception? ex)
    {
        try
        {
            var root = Android.App.Application.Context?.FilesDir?.AbsolutePath;
            if (string.IsNullOrEmpty(root)) { return; }
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {tag}: {ex}{System.Environment.NewLine}";
            System.IO.File.AppendAllText(Path.Combine(root, "crash.log"), line);
            Android.Util.Log.Error("OrcCrash", tag + ": " + ex);
        }
        catch { /* ignore logging failure */ }
    }

    private void HookCrashLogging()
    {
        try
        {
            Android.Runtime.AndroidEnvironment.UnhandledExceptionRaiser += (_, e) => LogCrash("Unhandled", e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, e) => LogCrash("AppDomain", e.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (_, e) => LogCrash("Task", e.Exception);
        }
        catch { /* ignore */ }
    }

    public string ReadCrashLog()
    {
        try
        {
            var path = Path.Combine(FilesDir!.AbsolutePath, "crash.log");
            return System.IO.File.Exists(path) ? System.IO.File.ReadAllText(path) : "";
        }
        catch { return ""; }
    }

    private OrcxV5ContentService Service
    {
        get
        {
            lock (_serviceGate)
            {
                if (_service is not null) { return _service; }
                var files = FilesDir!.AbsolutePath;
                var bundled = Path.Combine(files, "bundled", OrcxMobileBootstrap.BundledPackFolderName);
                if (!File.Exists(Path.Combine(bundled, "rules.pack.json")))
                {
                    Directory.CreateDirectory(bundled);
                    CopyAssetDirectory(Assets!, OrcxMobileBootstrap.BundledPackFolderName, bundled);
                }
                EnsureScriptReferences(files);
                var workspace = Path.Combine(files, "workspace");
                _service = OrcxMobileBootstrap.CreateService(workspace, bundled);
                return _service;
            }
        }
    }

    private OrcxMobileHostApi Api
    {
        get
        {
            lock (_serviceGate)
            {
                return _api ??= new OrcxMobileHostApi(Service);
            }
        }
    }

    /// <summary>
    /// Android 上程序集都在 APK 内、Roslyn 拿不到磁盘路径。把随包携带的 .NET 引用程序集与
    /// Orc.Kernel/Orc.Orcx 解压到 files/ref，并注册为 orcx 脚本编译引用目录。
    /// </summary>
    private void EnsureScriptReferences(string filesDir)
    {
        var refs = Path.Combine(filesDir, "ref");
        var stampPath = Path.Combine(filesDir, ".refs-stamp");
        var stamp = "0";
        try
        {
            var info = PackageManager?.GetPackageInfo(PackageName ?? "", 0);
            if (info is not null) { stamp = info.LastUpdateTime.ToString(); }
        }
        catch { /* keep default stamp */ }
        var existing = File.Exists(stampPath) ? File.ReadAllText(stampPath).Trim() : "";
        if (!Directory.Exists(refs) || existing != stamp || !File.Exists(Path.Combine(refs, "System.Runtime.dll")))
        {
            if (Directory.Exists(refs)) { Directory.Delete(refs, recursive: true); }
            Directory.CreateDirectory(refs);
            CopyAssetDirectory(Assets!, "ref", refs);
            File.WriteAllText(stampPath, stamp);
        }
        OrcxRuntime.AddScriptReferenceDirectory(refs);
    }

    // ── HostBridge 转发（具体逻辑在 bridge 的 OrcxMobileHostApi，可被 xUnit 直接验证） ──

    public string ValidateOrc(string source) => Api.ValidateOrc(source);
    public string ListDiyCards() => Api.ListDiyCards();
    public string SaveDiyCard(string? id, string? source, string? oldId) => Api.SaveDiyCard(id, source, oldId);
    public string DeleteDiyCard(string? id) => Api.DeleteDiyCard(id);
    public string GetCardPool() => Api.GetCardPool();
    public string GetDecks() => Api.GetDecks();
    public string SaveDeck(string? name, string? cardIdsJson) => Api.SaveDeck(name, cardIdsJson);
    public string DeleteDeck(string? filePath) => Api.DeleteDeck(filePath);
    public string StartMatch(string? playerDeckJson, string? opponentDeckJson) => Api.StartMatch(playerDeckJson, opponentDeckJson);
    public string MatchState() => Api.MatchState();
    public string MatchTick(double delta) => Api.MatchTick(delta);
    public string MatchCommand(string? cmdJson) => Api.MatchCommand(cmdJson);
    public string MatchAnswerChoice(string? idsJson) => Api.MatchAnswerChoice(idsJson);
    public string MatchCancelChoice() => Api.MatchCancelChoice();
    public string MatchDispose() => Api.MatchDispose();
    public string NetHostStart(string? playerDeckJson, double port) => Api.NetHostStart(playerDeckJson, (int)port);
    public string NetHostState() => Api.NetHostState();
    public string NetHostStop() => Api.NetHostStop();
    public string NetJoin(string? hostAddress, double port, string? playerDeckJson, string? playerName) => Api.NetJoin(hostAddress, (int)port, playerDeckJson, playerName);
    public string NetState() => Api.NetState();
    public string NetCommand(string? cmdJson) => Api.NetCommand(cmdJson);
    public string NetAnswerChoice(string? idsJson) => Api.NetAnswerChoice(idsJson);
    public string NetCancelChoice() => Api.NetCancelChoice();
    public string NetLeave() => Api.NetLeave();
    public string GetActionCatalog() => Api.GetActionCatalog();
    public string GetTriggers() => Api.GetTriggers();
    public string OrcToGraph(string? source) => Api.OrcToGraph(source);
    public string CompileGraph(string? graphJson) => Api.CompileGraph(graphJson);
    public string ApplyGraphToOrc(string? source, string? graphJson) => Api.ApplyGraphToOrc(source, graphJson);

    /// <summary>可通过 `adb shell am start ... --es selftest 1` 触发的无界面运行时自检（日志写入 files/selftest.txt 与 logcat）。</summary>
    public void RunSelfTest()
    {
        var sb = new StringBuilder();
        void Log(string line)
        {
            sb.AppendLine(line);
            try { Android.Util.Log.Info("OrcSelfTest", line); } catch { }
        }
        try
        {
            Log("SELFTEST start");
            const string diy = """
                using Kards.Core;

                UnitCard.id = "zz_mobile_selftest";
                UnitCard.name = "手机自检单位";
                UnitCard.nameEn = "MOBILE SELFTEST UNIT";
                UnitCard.faction = "Germany";
                UnitCard.rarity = "Standard";
                UnitCard.cost = 1;
                UnitCard.operationCost = 0;
                UnitCard.attack = 2;
                UnitCard.defense = 2;
                UnitCard.unitTypes = ["infantry"];
                UnitCard.keywords = [];
                UnitCard.text = "部署：对敌方总部造成 2 点伤害。";
                UnitCard.set = "UserDiy";

                void Deploy()
                {
                    Std.Damage(target: enemyHq, amount: 2);
                }
                """;
            var save = SaveDiyCard("zz_mobile_selftest", diy, "");
            Log("SAVE " + save);
            var list = ListDiyCards();
            Log("LIST has=" + list.Contains("zz_mobile_selftest"));

            var catalog = Service.GetActionCatalog();
            var doc = OrcxOrcDocument.Parse(diy);
            var graph = doc.GetEffectGraphTolerant(0, catalog);
            var graphJson = OrcxEffectGraphSerializer.ToJsonString(graph);
            var compileGraph = CompileGraph(graphJson);
            Log("GRAPH representable=" + graph.IsRepresentable + " nodes=" + graph.Nodes.Count + " compileOk=" + compileGraph.Contains("\"ok\":true"));
            var apply = ApplyGraphToOrc(diy, graphJson);
            Log("GRAPH apply ok=" + apply.Contains("\"ok\":true"));
            var pool = GetCardPool();
            Log("POOL hasDiy=" + pool.Contains("zz_mobile_selftest"));

            var start = StartMatch("[\"zz_mobile_selftest\",\"1_infantry_regiment\"]", null);
            var startNode = JsonNode.Parse(start)?.AsObject();
            Log("MATCH start ok=" + (startNode?["ok"]?.ToString() ?? "?") + " error=" + (startNode?["error"]?.ToString() ?? ""));
            var view = startNode?["view"];
            Log("MATCH view turn=" + view?["turn"] + " side=" + view?["activePlayerSide"] + " hand=" + view?["selfHand"]?.AsArray().Count);
            var playable = startNode?["actions"]?["playableUids"]?.AsArray();
            if (playable is { Count: > 0 })
            {
                var uid = playable[0]?.ToString() ?? "";
                var cmd = JsonSerializer.Serialize(new { type = "play", uid });
                var afterPlay = JsonNode.Parse(MatchCommand(cmd))?.AsObject();
                for (var i = 0; i < 40 && afterPlay?["busy"]?.GetValue<bool>() == true; i++)
                {
                    Thread.Sleep(100);
                    afterPlay = JsonNode.Parse(MatchState())?.AsObject();
                }
                Log("MATCH play uid=" + uid + " busy=" + afterPlay?["busy"] + " rejection=" + afterPlay?["rejection"] + " error=" + afterPlay?["error"]);
                Log("MATCH play hand=" + afterPlay?["view"]?["selfHand"]?.AsArray().Count + " line=" + afterPlay?["view"]?["selfLine"]?.AsArray().Count);
            }
            else
            {
                Log("MATCH play no-playable hand=" + view?["selfHand"]?.ToJsonString());
            }
            MatchCommand(JsonSerializer.Serialize(new { type = "end" }));
            for (var i = 0; i < 60; i++)
            {
                Thread.Sleep(120);
                MatchTick(0.25);
            }
            var after = JsonNode.Parse(MatchState())?.AsObject();
            Log("MATCH after turn=" + after?["view"]?["turn"] + " side=" + after?["view"]?["activePlayerSide"] + " busy=" + after?["busy"] + " error=" + after?["error"]);
            MatchDispose();
            Log("SELFTEST OK");
        }
        catch (Exception ex)
        {
            Log("SELFTEST FAIL " + ex);
        }
        finally
        {
            try { File.WriteAllText(Path.Combine(FilesDir!.AbsolutePath, "selftest.txt"), sb.ToString()); } catch { }
        }
    }

    private static void CopyAssetDirectory(Android.Content.Res.AssetManager assets, string assetPath, string destination)
    {
        var entries = assets.List(assetPath);
        if (entries is null || entries.Length == 0)
        {
            var parent = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(parent)) { Directory.CreateDirectory(parent); }
            using var input = assets.Open(assetPath);
            using var output = System.IO.File.Create(destination);
            input.CopyTo(output);
            return;
        }
        Directory.CreateDirectory(destination);
        foreach (var entry in entries)
        {
            CopyAssetDirectory(assets, assetPath + "/" + entry, Path.Combine(destination, entry));
        }
    }

    public override void OnBackPressed()
    {
        if (_web is null)
        {
            base.OnBackPressed();
            return;
        }
        _web.EvaluateJavascript("(function(){try{return window.orcLeaveDeck?window.orcLeaveDeck():true}catch(e){return true}})()", new BackCallback(this));
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        if (requestCode == FileChooserRequest)
        {
            var callback = _filePathCallback;
            _filePathCallback = null;
            if (callback is null) { return; }
            Android.Net.Uri[]? uris = null;
            if (resultCode == Result.Ok && data is not null)
            {
                if (data.Data is not null)
                {
                    uris = new[] { data.Data };
                }
                else if (data.ClipData is not null)
                {
                    var count = data.ClipData.ItemCount;
                    uris = new Android.Net.Uri[count];
                    for (var i = 0; i < count; i++)
                    {
                        uris[i] = data.ClipData.GetItemAt(i)!.Uri!;
                    }
                }
            }
            if (uris is null)
            {
                callback.OnReceiveValue(null);
            }
            else
            {
                var handle = Android.Runtime.JNIEnv.NewArray<Android.Net.Uri>(uris);
                using var array = new Java.Lang.Object(handle, JniHandleOwnership.TransferLocalRef);
                callback.OnReceiveValue(array);
            }
            return;
        }
        base.OnActivityResult(requestCode, resultCode, data);
    }

    private sealed class LocalClient : WebViewClient
    {
        public override bool ShouldOverrideUrlLoading(WebView? view, IWebResourceRequest? request)
        {
            var url = request?.Url?.ToString() ?? "";
            return !(url.StartsWith("file:///android_asset/", StringComparison.Ordinal)
                     || url.StartsWith("https://orc.local/", StringComparison.Ordinal));
        }
    }

    private sealed class ChromeClient : WebChromeClient
    {
        private readonly MainActivity _activity;

        public ChromeClient(MainActivity activity)
        {
            _activity = activity;
        }

        public override bool OnJsAlert(WebView? view, string? url, string? message, JsResult? result)
        {
            new AlertDialog.Builder(_activity)
                .SetTitle("OrC-KSD")
                .SetMessage(message)
                .SetCancelable(false)
                .SetPositiveButton("确定", (_, _) => result?.Confirm())
                .Show();
            return true;
        }

        public override bool OnJsConfirm(WebView? view, string? url, string? message, JsResult? result)
        {
            new AlertDialog.Builder(_activity)
                .SetTitle("OrC-KSD")
                .SetMessage(message)
                .SetCancelable(false)
                .SetPositiveButton("确定", (_, _) => result?.Confirm())
                .SetNegativeButton("取消", (_, _) => result?.Cancel())
                .Show();
            return true;
        }

        public override bool OnJsPrompt(WebView? view, string? url, string? message, string? defaultValue, JsPromptResult? result)
        {
            var input = new EditText(_activity);
            input.SetSingleLine(true);
            input.Text = defaultValue ?? "";
            input.SetSelection(input.Text?.Length ?? 0);
            new AlertDialog.Builder(_activity)
                .SetTitle("OrC-KSD")
                .SetMessage(message)
                .SetView(input)
                .SetCancelable(false)
                .SetPositiveButton("确定", (_, _) => result?.Confirm(input.Text ?? ""))
                .SetNegativeButton("取消", (_, _) => result?.Cancel())
                .Show();
            return true;
        }

        public override bool OnShowFileChooser(WebView? view, IValueCallback? filePathCallback, FileChooserParams? fileChooserParams)
        {
            if (_activity._filePathCallback is not null)
            {
                _activity._filePathCallback.OnReceiveValue(null);
            }
            _activity._filePathCallback = filePathCallback;
            try
            {
                var intent = new Intent(Intent.ActionOpenDocument);
                intent.AddCategory(Intent.CategoryOpenable);
                intent.SetType("*/*");
                _activity.StartActivityForResult(intent, FileChooserRequest);
                return true;
            }
            catch
            {
                _activity._filePathCallback = null;
                filePathCallback?.OnReceiveValue(null);
                return false;
            }
        }
    }

    private sealed class BackCallback : Java.Lang.Object, IValueCallback
    {
        private readonly MainActivity _activity;

        public BackCallback(MainActivity activity)
        {
            _activity = activity;
        }

        public void OnReceiveValue(Java.Lang.Object? value)
        {
            if (value?.ToString() == "true")
            {
                _activity.RunOnUiThread(() => _activity.Finish());
            }
        }
    }

    public sealed class HostBridge : Java.Lang.Object
    {
        private readonly MainActivity _activity;

        public HostBridge(MainActivity activity)
        {
            _activity = activity;
        }

        private static string Safe(Func<string> action)
        {
            try { return action(); }
            catch (Exception ex)
            {
                LogCrash("HostBridge", ex);
                var message = ex.Message.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ");
                return "{\"ok\":false,\"error\":\"" + message + "\"}";
            }
        }

        [JavascriptInterface]
        [Export("validateOrc")]
        public string ValidateOrc(string source) => Safe(() => _activity.ValidateOrc(source));

        [JavascriptInterface]
        [Export("saveFile")]
        public string SaveFile(string? filename, string? content)
        {
            try
            {
                var safe = string.IsNullOrWhiteSpace(filename) ? "orc-diy.txt" : Regex.Replace(filename, @"[^A-Za-z0-9._\-\u4e00-\u9fa5]", "_");
                var bytes = Encoding.UTF8.GetBytes(content ?? "");
                string display;
                if (Build.VERSION.SdkInt >= BuildVersionCodes.Q)
                {
                    var values = new ContentValues();
                    values.Put(MediaStore.MediaColumns.DisplayName, safe);
                    values.Put(MediaStore.MediaColumns.MimeType, safe.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? "application/json" : "text/plain");
                    values.Put(MediaStore.MediaColumns.RelativePath, Android.OS.Environment.DirectoryDownloads + "/OrC-KSD");
                    var uri = _activity.ContentResolver!.Insert(MediaStore.Downloads.ExternalContentUri!, values);
                    if (uri is null) { return "保存失败：无法创建文件"; }
                    using var output = _activity.ContentResolver.OpenOutputStream(uri);
                    if (output is null) { return "保存失败：无法写入文件"; }
                    output.Write(bytes);
                    display = "下载/OrC-KSD/" + safe;
                }
                else
                {
                    var dir = _activity.GetExternalFilesDir(Android.OS.Environment.DirectoryDownloads)?.AbsolutePath ?? _activity.FilesDir!.AbsolutePath;
                    Directory.CreateDirectory(dir);
                    var file = Path.Combine(dir, safe);
                    System.IO.File.WriteAllBytes(file, bytes);
                    display = file;
                }
                _activity.RunOnUiThread(() => Toast.MakeText(_activity, "已保存：" + display, ToastLength.Long)?.Show());
                return display;
            }
            catch (Exception ex)
            {
                return "保存失败：" + ex.Message;
            }
        }

        [JavascriptInterface]
        [Export("copyText")]
        public void CopyText(string? text)
        {
            _activity.RunOnUiThread(() =>
            {
                try
                {
                    var cm = _activity.GetSystemService(Context.ClipboardService) as ClipboardManager;
                    if (cm is not null) { cm.PrimaryClip = ClipData.NewPlainText("OrC DIY", text ?? ""); }
                    Toast.MakeText(_activity, "已复制源码到剪贴板", ToastLength.Short)?.Show();
                }
                catch
                {
                    Toast.MakeText(_activity, "复制失败", ToastLength.Short)?.Show();
                }
            });
        }

        [JavascriptInterface]
        [Export("listDiyCards")]
        public string ListDiyCards() => Safe(() => _activity.ListDiyCards());

        [JavascriptInterface]
        [Export("saveDiyCard")]
        public string SaveDiyCard(string? id, string? source, string? oldId) => Safe(() => _activity.SaveDiyCard(id, source, oldId));

        [JavascriptInterface]
        [Export("deleteDiyCard")]
        public string DeleteDiyCard(string? id) => Safe(() => _activity.DeleteDiyCard(id));

        [JavascriptInterface]
        [Export("getCardPool")]
        public string GetCardPool() => Safe(() => _activity.GetCardPool());

        [JavascriptInterface]
        [Export("getDecks")]
        public string GetDecks() => Safe(() => _activity.GetDecks());

        [JavascriptInterface]
        [Export("saveDeck")]
        public string SaveDeck(string? name, string? cardIdsJson) => Safe(() => _activity.SaveDeck(name, cardIdsJson));

        [JavascriptInterface]
        [Export("deleteDeck")]
        public string DeleteDeck(string? filePath) => Safe(() => _activity.DeleteDeck(filePath));

        [JavascriptInterface]
        [Export("startMatch")]
        public string StartMatch(string? playerDeckJson, string? opponentDeckJson) => Safe(() => _activity.StartMatch(playerDeckJson, opponentDeckJson));

        [JavascriptInterface]
        [Export("matchState")]
        public string MatchState() => Safe(() => _activity.MatchState());

        [JavascriptInterface]
        [Export("matchTick")]
        public string MatchTick(double delta) => Safe(() => _activity.MatchTick(delta));

        [JavascriptInterface]
        [Export("matchCommand")]
        public string MatchCommand(string? cmdJson) => Safe(() => _activity.MatchCommand(cmdJson));

        [JavascriptInterface]
        [Export("matchAnswerChoice")]
        public string MatchAnswerChoice(string? idsJson) => Safe(() => _activity.MatchAnswerChoice(idsJson));

        [JavascriptInterface]
        [Export("matchCancelChoice")]
        public string MatchCancelChoice() => Safe(() => _activity.MatchCancelChoice());

        [JavascriptInterface]
        [Export("matchDispose")]
        public string MatchDispose() => Safe(() => _activity.MatchDispose());

        [JavascriptInterface]
        [Export("netHostStart")]
        public string NetHostStart(string? playerDeckJson, double port) => Safe(() => _activity.NetHostStart(playerDeckJson, port));

        [JavascriptInterface]
        [Export("netHostState")]
        public string NetHostState() => Safe(() => _activity.NetHostState());

        [JavascriptInterface]
        [Export("netHostStop")]
        public string NetHostStop() => Safe(() => _activity.NetHostStop());

        [JavascriptInterface]
        [Export("netJoin")]
        public string NetJoin(string? hostAddress, double port, string? playerDeckJson, string? playerName) => Safe(() => _activity.NetJoin(hostAddress, port, playerDeckJson, playerName));

        [JavascriptInterface]
        [Export("netState")]
        public string NetState() => Safe(() => _activity.NetState());

        [JavascriptInterface]
        [Export("netCommand")]
        public string NetCommand(string? cmdJson) => Safe(() => _activity.NetCommand(cmdJson));

        [JavascriptInterface]
        [Export("netAnswerChoice")]
        public string NetAnswerChoice(string? idsJson) => Safe(() => _activity.NetAnswerChoice(idsJson));

        [JavascriptInterface]
        [Export("netCancelChoice")]
        public string NetCancelChoice() => Safe(() => _activity.NetCancelChoice());

        [JavascriptInterface]
        [Export("netLeave")]
        public string NetLeave() => Safe(() => _activity.NetLeave());

        [JavascriptInterface]
        [Export("getActionCatalog")]
        public string GetActionCatalog() => Safe(() => _activity.GetActionCatalog());

        [JavascriptInterface]
        [Export("getTriggers")]
        public string GetTriggers() => Safe(() => _activity.GetTriggers());

        [JavascriptInterface]
        [Export("orcToGraph")]
        public string OrcToGraph(string? source) => Safe(() => _activity.OrcToGraph(source));

        [JavascriptInterface]
        [Export("compileGraph")]
        public string CompileGraph(string? graphJson) => Safe(() => _activity.CompileGraph(graphJson));

        [JavascriptInterface]
        [Export("applyGraphToOrc")]
        public string ApplyGraphToOrc(string? source, string? graphJson) => Safe(() => _activity.ApplyGraphToOrc(source, graphJson));

        [JavascriptInterface]
        [Export("getCrashLog")]
        public string GetCrashLog() => Safe(() => _activity.ReadCrashLog());
    }
}
