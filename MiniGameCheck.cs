using OpenEngine.Windows;

// Window smoke probe. Exercise the same mouse backend and script as normal play.
internal sealed class MiniGameCheck(bool aim)
{
    private bool captured, raised, missed, lowered;
    private int count;
    public void Input(GameWindow3D window,MiniGameHost host)
    {
        if(!aim || host.ActiveContext is not {} ctx || ctx.GetNumber("time")<.2)return;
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
        if(raised && !lowered && window.Camera.Forward.Y>.2 && ctx.GetNumber("fireCd")>0)
            missed=ctx.GetNumber("hp1")==100;
        if(captured || ctx.GetNumber("time")<(aim?.5:.16))return;
        captured=true;
        count=host.MeshCount;
        window.BeginInvoke(()=>window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,
            aim?"minigame-shot.png":"minigame3d.png")));
    }

    public bool Passed(GameWindow3D window,MiniGameHost host,long? self,long? enemy)
    {
        Console.WriteLine($"3D scene nodes={count} restored={host.MeshCount==0} mouseLook={window.MouseLook} elevatedMiss={missed}");
        return captured && count>0 && host.MeshCount==0 && !window.MouseLook &&
            (aim ? missed && lowered && enemy==0 && self>0 : self==0 && enemy>0);
    }
}
