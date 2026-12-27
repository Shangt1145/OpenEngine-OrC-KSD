using OpenEngine.Windows;

// Window smoke probe. Exercise the same mouse backend and script as normal play.
internal sealed class MiniGameCheck(bool aim)
{
    private int repeats=Environment.GetCommandLineArgs().Contains("--repeat-portal")?2:0;
    private Task<Orc.Orcx.OrcxMiniGameResult>? loop;
    private int? cached;
    public bool Repeat(OpenEngine.Windows.GameWindow3D window,MiniGameHost host,Orc.Orcx.OrcxRuntime runtime)
    {
        if(loop!=null)
        {
            if(!loop.IsCompleted)return true;
            int textures=window.Pipeline!.CachedTextureCount;
            if(loop.GetAwaiter().GetResult().WinnerSeat!=0 || !missed || host.MeshCount!=0 ||
                host.PortalAllocated || window.MouseLook || (cached!=null && textures!=cached))
                throw new InvalidOperationException("Repeated scene did not clean up");
            cached=textures;
            Console.WriteLine($"PRECHECK released meshes=0 portal=0 textures={textures}");
            loop=null;
            last=0;
            raised=lowered=missed=captured=false;
        }
        if(!aim || repeats<=0)return false;
        repeats--;
        loop=runtime.RunMiniGameAsync("fps_cage");
        return true;
    }
    private bool captured, raised, missed, lowered;
    private int count,models;
    private readonly List<double> opening=[],closing=[],play=[];
    private long last;
    private bool snapIn,snapOut;
    private readonly bool capture=Environment.GetCommandLineArgs().Contains("--capture-portal");
    private static string Stats(List<double> samples)
    {
        samples.Sort();
        return samples.Count==0?"none":$"{samples.Count} frames p50={samples[samples.Count/2]:F1} p95={samples[(int)(.95*samples.Count)]:F1} max={samples[^1]:F1} ms";
    }
    public void Input(GameWindow3D window,MiniGameHost host)
    {
        long now=System.Diagnostics.Stopwatch.GetTimestamp();
        if(last!=0)(host.Playing?play:host.Outbound?closing:opening).Add(System.Diagnostics.Stopwatch.GetElapsedTime(last,now).TotalMilliseconds);
        last=now;
        if(!host.Playing || !aim || host.ActiveContext is not {} ctx || ctx.GetNumber("time")<.2)return;
        if(!raised)
        {
            window.InputBackend.MoveMouse(0,-90);
            window.InputBackend.Press("MouseLeft");
            raised=true;
        }
        else if(missed && !lowered)
        {
            window.InputBackend.MoveMouse(0,90);
            lowered=true;
        }
    }

    public void Observe(GameWindow3D window,MiniGameHost host)
    {
        if(host.ActiveContext is not {} ctx || host.MeshCount==0)return;
        if(!host.Playing)
        {
            if(capture && host.Progress is >.4f and <.6f && (host.Outbound?!snapOut:!snapIn))
            {
                string name=host.Outbound?"out":"in";
                if(host.Outbound)snapOut=true;else snapIn=true;
                window.BeginInvoke(()=>window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"portal-"+name+".png")));
            }
            return;
        }
        if(raised && !lowered && window.Camera.Forward.Y>.2 && ctx.GetNumber("fireCd")>0)
            missed=ctx.GetNumber("hp1")==100;
        if(captured || ctx.GetNumber("time")<(aim?.5:.16))return;
        captured=true;
        count=host.MeshCount;
        models=host.Models;
        if(!capture)return;
        window.BeginInvoke(()=>window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,
            aim?"minigame-shot.png":"minigame3d.png")));
    }

    public bool Passed(GameWindow3D window,MiniGameHost host,long? self,long? enemy)
    {
        Console.WriteLine($"3D scene nodes={count} restored={host.MeshCount==0} mouseLook={window.MouseLook} elevatedMiss={missed}");
        Console.WriteLine($"GLB instances={models} portalReleased={!host.PortalAllocated} open={Stats(opening)} play={Stats(play)} close={Stats(closing)}");
        return models>0 && !host.PortalAllocated && opening.Count>1 && closing.Count>1 && captured && count>0 && host.MeshCount==0 && !window.MouseLook &&
            (aim ? missed && lowered && enemy==0 && self>0 : self==0 && enemy>0);
    }
}
