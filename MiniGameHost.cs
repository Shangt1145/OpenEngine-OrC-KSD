using System.Text.Json;
using OpenEngine.Gpu;
using OpenEngine.Input;
using OpenEngine.Render;
using OpenEngine.Windows;
using Orc.Orcx;

/// <summary>
/// 客户端同进程小游戏宿主：把 orcx 小游戏会话挂到当前 GameWindow3D 上。
/// 不新开进程/窗口；小游戏运行时暂停牌局输入与推进，结束后恢复。
/// </summary>
internal sealed class MiniGameHost : IOrcxMiniGameHost, IDisposable
{
    private readonly GameWindow3D _window;
    private readonly object _gate = new();
    private OrcxMiniGameSession? _session;
    private TaskCompletionSource<OrcxMiniGameResult>? _tcs;
    private CancellationTokenRegistration _ctRegistration;
    private volatile bool _active;
    private readonly MiniGameScene _scene;
    private readonly MiniGameSpriteSurface _surface = new();
    private readonly string _pack;
    private readonly Dictionary<string,OrcxRuntime> _variants = new();
    internal OrcxMiniGameContext? ActiveContext => _session?.Context;
    public int MeshCount => _scene.Count;

    public MiniGameHost(GameWindow3D window, OpenEngine.Engine engine, string pack)
    {
        _window = window;
        _scene = new(engine,window);
        _pack = pack;
    }

    public bool Active => _active;

    public void Dispose()
    {
        if (_active) { Complete(new OrcxMiniGameResult(1, "disposed")); }
    }

    // A desktop scene can upgrade only a known stock script. Leave modified packs
    // and user registrations alone. Never mutate the shared runtime or pack files.
    public Task<OrcxMiniGameResult> RunAsync(OrcxMiniGameSession session, CancellationToken ct)
    {
        string id=session.Kind;
        if(_variants.TryGetValue(id,out var cached)) return cached.RunMiniGameAsync(id,session.Args,ct);
        string file=id+".orcx";
        if(Path.GetFileName(file)==file && id.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_'))
        {
            string variant=Path.Combine(AppContext.BaseDirectory,"Scenes",file);
            string source=Path.Combine(_pack,"actions",file);
            if(File.Exists(variant) && File.Exists(source))
            {
                string script=File.ReadAllText(variant);
                string original=File.ReadAllText(source).ReplaceLineEndings("\n");
                string hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(original)));
                if(script.StartsWith("// base-sha256 "+hash,StringComparison.Ordinal) &&
                   !HasPossibleOverride())
                {
                    var runtime=new OrcxRuntime {MiniGameHost=new SceneHost(this)};
                    runtime.LoadScript(script,"client.scenes",file);
                    _variants[id]=runtime;
                    return runtime.RunMiniGameAsync(id,session.Args,ct);
                }
            }
        }
        return Start(session,ct);
    }

    private bool HasPossibleOverride()
    {
        var marker=Path.Combine(_pack,"diy-pack.json");
        var mods=Path.Combine(_pack,"mods");
        if(!File.Exists(marker) || !Directory.Exists(mods))return false;
        try
        {
            using var doc=JsonDocument.Parse(File.ReadAllText(marker));
            return doc.RootElement.TryGetProperty("allowModOverride",out var flag) &&
                flag.ValueKind==JsonValueKind.True &&
                Directory.EnumerateFiles(mods,"*.orcx",SearchOption.AllDirectories)
                    .Any(path=>File.ReadAllText(path).Contains("AddMiniGame",StringComparison.Ordinal));
        }
        catch(JsonException){return true;}
    }

    private sealed class SceneHost(MiniGameHost owner) : IOrcxMiniGameHost
    {
        public Task<OrcxMiniGameResult> RunAsync(OrcxMiniGameSession session,CancellationToken ct)
            => owner.Start(session,ct);
    }

    private Task<OrcxMiniGameResult> Start(OrcxMiniGameSession session, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<OrcxMiniGameResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_active)
            {
                tcs.SetException(new InvalidOperationException("已有小游戏正在运行。"));
                return tcs.Task;
            }

            _session = session;
            _tcs = tcs;
            session.BindSurface(_surface);
            _active = true;
        }

        void Activate()
        {
            if(!_active) return;
            _window.InputBackend.Release("MouseLeft");
            _window.MouseLook = true;
            _window.Focus();
        }

        try
        {
            if (_window.IsHandleCreated) _window.BeginInvoke(Activate);
            else Activate();
        }
        catch
        {
            Complete(new OrcxMiniGameResult(1, "window-unavailable"));
            return tcs.Task;
        }

        if (ct.CanBeCanceled)
        {
            _ctRegistration = ct.Register(() => Complete(new OrcxMiniGameResult(1, "cancelled")));
        }

        return tcs.Task;
    }

    /// <summary>OnFrame 阶段调用：必须在 engine.Tick 轮询输入之前消费输入帧。</summary>
    public void CaptureInput(double dt)
    {
        if (!_active) { return; }

        var input = _window.InputBackend.Poll();
        foreach (var key in input.Pressed)
        {
            if (string.Equals(key, "Escape", StringComparison.OrdinalIgnoreCase))
            {
                Complete(new OrcxMiniGameResult(1, "escape"));
                return;
            }
        }
        // Tick before OE collects the world. Replay only screen-space draws in SpriteDraw.
        OrcxMiniGameSession? session;
        lock (_gate) { session = _session; }
        if (session is null) return;
        if(!session.Started) _scene.Bind(session.Context);
        _surface.Begin(_window.ClientSize,input);
        try { session.Tick(dt); }
        catch(Exception error)
        {
            Complete(new OrcxMiniGameResult(1,"script-error"),error);
            return;
        }
        if (session.Finished)
        {
            Complete(new OrcxMiniGameResult(session.WinnerSeat, session.FinishReason));
        }
    }

    public void Render(SpritePass sprites) => _surface.Flush(sprites);

    private void Complete(OrcxMiniGameResult result,Exception? error=null)
    {
        TaskCompletionSource<OrcxMiniGameResult>? tcs;
        CancellationTokenRegistration registration;
        lock (_gate)
        {
            if (!_active) { return; }
            _active = false;
            _session = null;
            tcs = _tcs;
            _tcs = null;
            registration = _ctRegistration;
            _ctRegistration = default;
        }

        registration.Unregister();
        try
        {
            if (!_window.IsDisposed)
            {
                void Restore()
                {
                    _window.MouseLook=false;
                    _window.InputBackend.Release("MouseLeft");
                    _window.InputBackend.Release("MouseRight");
                    _scene.Restore();
                }
                if (_window.InvokeRequired) _window.Invoke(Restore);
                else Restore();
            }
        }
        catch(Exception restoreError) { error??=restoreError; }

        if(error!=null)tcs?.TrySetException(error);
        else tcs?.TrySetResult(result);
    }

    private sealed class MiniGameSpriteSurface : IOrcxMiniGameSurface
    {
        private InputFrame _input=InputFrame.Empty;
        private readonly List<(float X,float Y,float W,float H,float Angle,Rgba Color)> draws=new();
        public int Width {get;private set;}
        public int Height {get;private set;}
        public void Begin(Size size,InputFrame input)
        {
            Width=Math.Max(1,size.Width);
            Height=Math.Max(1,size.Height);
            _input=input;
            draws.Clear();
        }
        public void Flush(SpritePass sprites)
        {
            foreach(var d in draws) sprites.Draw(null,d.X,d.Y,d.W,d.H,d.Angle,d.Color);
        }

        public bool IsKeyDown(string key)
            => _input.Pressed.Any(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));

        public bool IsMouseDown(string button)
            => _input.Pressed.Any(k => string.Equals(k, button, StringComparison.OrdinalIgnoreCase));

        public double MouseDeltaX
            => _input.Axes.TryGetValue("mouse_x", out var value) ? value : 0;

        public double MouseDeltaY
            => _input.Axes.TryGetValue("mouse_y", out var value) ? value : 0;

        public void DrawRect(float x, float y, float width, float height, int argb, float angleDegrees = 0f)
        {
            if (width <= 0f || height <= 0f) { return; }
            draws.Add((x + width * 0.5f, y + height * 0.5f, width, height,
                angleDegrees * MathF.PI / 180f, ToRgba(argb)));
        }

        public void DrawLine(float x1, float y1, float x2, float y2, float thickness, int argb)
        {
            var dx = x2 - x1;
            var dy = y2 - y1;
            var length = MathF.Sqrt(dx * dx + dy * dy);
            if (length <= 0.001f) { return; }
            var angle = MathF.Atan2(dy, dx);
            draws.Add(((x1 + x2) * 0.5f, (y1 + y2) * 0.5f, length,
                MathF.Max(1f, thickness), angle, ToRgba(argb)));
        }

        private static Rgba ToRgba(int argb)
            => new((byte)((argb >> 16) & 0xFF), (byte)((argb >> 8) & 0xFF), (byte)(argb & 0xFF),
                (byte)((argb >> 24) & 0xFF));
    }
}
