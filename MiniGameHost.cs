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
    private readonly Dictionary<string,Lazy<Task<OrcxRuntime?>>> _variants = new();
    private readonly Dictionary<string,Lazy<Task<SceneGlb>>> _models = new(StringComparer.Ordinal);
    private static readonly Lazy<Task<(byte[] Vertex,byte[] Pixel)>> Shader=new(()=>Task.Run(ScenePortal.Compile));
    private ScenePortal? portal;
    private readonly AsyncLocal<bool> previewing=new();
    private int starting;
    private enum Stage { Snapshot, Opening, Play, Closing }
    private Stage stage;
    private float progress;
    internal bool Playing=>stage==Stage.Play && Active;
    internal bool Outbound=>stage==Stage.Closing;
    internal float Progress=>progress;
    internal bool PortalAllocated=>portal?.Allocated==true;
    internal int Models=>_scene.InstanceCount;
    private string activeGroup="";
    private bool usingScene;
    private bool blockClick;
    private List<(string Name,SceneGlb Model)> prepared=[];
    private readonly Dictionary<string,List<string>> declarations=new(StringComparer.Ordinal);
    private void QueueModels(string file,string kind,bool stock)
    {
        foreach(string line in File.ReadLines(file))
        {
            if(!line.StartsWith("// @glb ",StringComparison.Ordinal))continue;
            string[] fields=line.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            if(fields.Length!=4 || fields[3]!=Path.GetFileName(fields[3]) || !fields[3].EndsWith(".glb",StringComparison.OrdinalIgnoreCase)
                || fields[3].Contains(':') || _models.Count>=32)continue;
            string name=fields[2],path=Path.Combine(Path.GetDirectoryName(file)!,fields[3]);
            if(!stock && File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))continue;
            if(!declarations.TryGetValue(kind,out var names))declarations.Add(kind,names=[]);
            string key=kind+"/"+name;
            if(names.Contains(name))continue;
            names.Add(name);
            _models.Add(key,new(()=>Task.Run(()=>SceneGlb.Load(path,"scene."+key))));
        }
    }
    internal OrcxMiniGameContext? ActiveContext => _session?.Context;
    public int MeshCount => _scene.Count;

    private readonly Task<HashSet<string>> requested;
    private bool primed;
    public MiniGameHost(GameWindow3D window, OpenEngine.Engine engine, string pack,IEnumerable<string> deck)
    {
        _window = window;
        _scene = new(engine,window);
        _pack = pack;
        var dir=Path.Combine(AppContext.BaseDirectory,"Scenes");
        _=Shader.Value;
        if(Directory.Exists(dir))
        foreach(var file in Directory.EnumerateFiles(dir,"*.orcx"))
        {
            string id=Path.GetFileNameWithoutExtension(file);
            QueueModels(file,id,true);
            _variants[id]=new(()=>Task.Run(()=>PrepareVariant(id)));
        }
        string mods=Path.Combine(pack,"mods");
        if(Directory.Exists(mods))
        foreach(var file in Directory.EnumerateFiles(mods,"*.orcx",new EnumerationOptions{
            RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint}))
            QueueModels(file,"mod:"+Path.GetFileNameWithoutExtension(file),false);
        requested=Task.Run(()=>
        {
            var ids=deck.ToHashSet(StringComparer.Ordinal);
            var wanted=new HashSet<string>();
            string source=Path.Combine(pack,"data","card-effects.json");
            if(!File.Exists(source))return wanted;
            using var doc=JsonDocument.Parse(File.ReadAllBytes(source));
            foreach(var card in doc.RootElement.EnumerateArray())
            {
                if(!card.TryGetProperty("cardId",out var key) || !ids.Contains(key.GetString()!))continue;
                if(!card.TryGetProperty("actions",out var actions)||actions.ValueKind!=JsonValueKind.Array)continue;
                foreach(var action in actions.EnumerateArray())
                {
                    if(!action.TryGetProperty("op",out var op)||op.GetString()!="std.miniGame" ||
                        !action.TryGetProperty("args",out var args)||!args.TryGetProperty("kind",out var kind) ||
                        kind.ValueKind!=JsonValueKind.String)continue;
                    string id=kind.GetString()!;
                    if(_variants.TryGetValue(id,out var variant))_ = variant.Value;
                    foreach(var group in new[]{id,"mod:"+id})
                        if(declarations.TryGetValue(group,out var names))
                            foreach(var name in names)_ = _models[group+"/"+name].Value;
                    wanted.Add(id);
                }
            }
            return wanted;
        });
    }

    // Only bundled scripts explicitly opting into a zero-time preview may be
    // evaluated early. Player mods are decoded but never executed speculatively.
    public void Warm()
    {
        if(primed || Active || !requested.IsCompletedSuccessfully || !Shader.Value.IsCompletedSuccessfully ||
            _window.Pipeline is not {} pipeline)return;
        foreach(string id in requested.Result)
        {
            if(!_variants.TryGetValue(id,out var entry))continue;
            if(!entry.Value.IsCompleted)return;
            if(!entry.Value.IsCompletedSuccessfully || entry.Value.Result is not {} runtime)continue;
            if(!declarations.TryGetValue(id,out var keys) || !File.ReadLines(Path.Combine(AppContext.BaseDirectory,"Scenes",id+".orcx")).Contains("// @preview"))continue;
            if(keys.Any(k=>!_models[id+"/"+k].Value.IsCompleted))return;
            if(keys.Any(k=>!_models[id+"/"+k].Value.IsCompletedSuccessfully))continue;
            try
            {
                portal??=new ScenePortal(pipeline.Gpu,Shader.Value.Result);
                foreach(string key in keys)_scene.Register(id+"/"+key,_models[id+"/"+key].Value.Result);
                try
                {
                    previewing.Value=true;
                    runtime.RunMiniGameAsync(id).GetAwaiter().GetResult();
                }
                finally {previewing.Value=false;}
            }
            catch(Exception e){ClientLog.Error("Scene preview",e);}
            finally {_scene.Restore();}
        }
        primed=true;
    }

    private sealed class Preview(MiniGameHost owner):IOrcxMiniGameHost
    {
        public Task<OrcxMiniGameResult> RunAsync(OrcxMiniGameSession session,CancellationToken ct)
        {
            owner._surface.Begin(owner._window.ClientSize,InputFrame.Empty);
            session.BindSurface(owner._surface);
            owner._scene.Bind(session.Context,session.Kind);
            session.Tick(0);
            owner._scene.Prime();
            return Task.FromResult(new OrcxMiniGameResult(0,"preview"));
        }
    }

    public bool Active => _active;

    public void Dispose()
    {
        if (_active) { Complete(new OrcxMiniGameResult(1, "disposed")); }
        portal?.Dispose();
    }

    // A desktop scene can upgrade only a known stock script. Leave modified packs
    // and user registrations alone. Never mutate the shared runtime or pack files.
    public async Task<OrcxMiniGameResult> RunAsync(OrcxMiniGameSession session, CancellationToken ct)
    {
        var id=session.Kind;
        var variant=_variants.TryGetValue(id,out var pending)?await pending.Value.WaitAsync(ct):null;
        string group=variant!=null?id:"mod:"+id;
        var assets=new List<(string,SceneGlb)>();
        if(declarations.TryGetValue(group,out var names))
            foreach(var name in names)assets.Add((name,await _models[group+"/"+name].Value.WaitAsync(ct)));
        await Shader.Value.WaitAsync(ct);
        if(Interlocked.Exchange(ref starting,1)!=0)throw new InvalidOperationException("Scene already active");
        try
        {
            activeGroup=group;
            prepared=assets;
            return await (variant!=null ? variant.RunMiniGameAsync(id,session.Args,ct) : Start(session,ct));
        }
        finally {Volatile.Write(ref starting,0);}
    }

    private OrcxRuntime? PrepareVariant(string id)
    {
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
                    return runtime;
                }
            }
        }
        return null;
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
            => owner.previewing.Value ? new Preview(owner).RunAsync(session,ct) : owner.Start(session,ct);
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
            stage=Stage.Snapshot;
            progress=0;
            usingScene=false;
            _active = true;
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

        var input=_window.InputBackend.Poll();
        OrcxMiniGameSession? session;
        lock (_gate) { session = _session; }
        if(session==null || stage==Stage.Snapshot)return;
        try
        {
            if(!session.Started)
            {
                foreach(var (name,model) in prepared)_scene.Register(activeGroup+"/"+name,model);
                _scene.Bind(session.Context,activeGroup);
                _surface.Begin(_window.ClientSize,InputFrame.Empty);
                session.Tick(0);
                usingScene=_scene.Count>0;
                if(usingScene)return;
                stage=Stage.Play;
                _window.MouseLook=true;
            }
            float step=(float)Math.Clamp(dt,0,.05);
            if(stage==Stage.Closing)
            {
                progress=Math.Max(0,progress-step/.78f);
                if(progress<=0)Complete(new OrcxMiniGameResult(session.WinnerSeat,session.FinishReason));
                return;
            }
            if(input.Pressed.Contains("Escape")) { Complete(new OrcxMiniGameResult(1,"escape"));return; }
            if(stage==Stage.Opening)
            {
                progress=Math.Min(1,progress+step/1.04f);
                if(progress<1)return;
                stage=Stage.Play;
                _window.Focus();
                _window.MouseLook=true;
                blockClick=input.Pressed.Contains("MouseLeft");
                return;
            }
            if(blockClick)
            {
                blockClick=input.Pressed.Contains("MouseLeft");
                if(blockClick)input=InputFrame.Empty;
            }
            _surface.Begin(_window.ClientSize,input);
            session.Tick(dt);
            if(session.Finished)
            {
                if(!usingScene){ Complete(new OrcxMiniGameResult(session.WinnerSeat,session.FinishReason));return; }
                _window.MouseLook=false;
                stage=Stage.Closing;
                progress=1;
            }
        }
        catch(Exception error){Complete(new OrcxMiniGameResult(1,"script-error"),error);}
    }

    public void Render(SpritePass sprites,Action<SpritePass> table)
    {
        if(stage==Stage.Play){_surface.Flush(sprites);return;}
        try
        {
            var pipeline=_window.Pipeline!;
            if(stage==Stage.Snapshot)
            {
                portal??=new ScenePortal(pipeline.Gpu,Shader.Value.Result);
                // Flush the board including all ordered card sprites before copying.
                pipeline.DrawSprites(table);
                portal.SaveTable();
                stage=Stage.Opening;
            }
            else portal!.Draw(progress);
        }
        catch(Exception error){Complete(new OrcxMiniGameResult(1,"portal-error"),error);}
    }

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
                    portal?.Clear();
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
