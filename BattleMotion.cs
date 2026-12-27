using Kards.Ui.Contracts;
using Orc.UI.Contracts;
using OpenEngine.Render;

internal sealed partial class DeploymentBoard
{
    private const double DrawSeconds=.56, DrawDelay=.135;
    private bool DrawingHand=>drawnCards.Length>0 && Now-cueStart<cueDuration;
    private PointF dragVisual;
    private double turnStart=double.NegativeInfinity;
    internal event Action<string>? MotionShown;

    private static PointF Fan(int index,int count)
    {
        float dx=(index-(count-1)*.5f)*Math.Min(98,590f/Math.Max(1,count-1));
        return new(568+dx,622+dx*dx*.00039f);
    }
    private static float FanAngle(float left)=>(left-568)*.00084f;

    private void FollowGrab()
    {
        // Only the picture trails the live cursor. Release uses the real target.
        var goal=DragCenter;
        float dx=dragVisual.X-goal.X,dy=dragVisual.Y-goal.Y;
        float lag=Math.Min((1-ease)*(1-ease),34/Math.Max(1,MathF.Sqrt(dx*dx+dy*dy)));
        dragVisual=new(goal.X+dx*lag,goal.Y+dy*lag);
    }

    private void FlyIn(UiCardView card,PointF rest,double age)
    {
        float t=Progress(age,DrawSeconds);
        float f=Smooth(t), lift=MathF.Sin(MathF.PI*t);
        float zoom=1+.19f*lift;
        float x=float.Lerp(1221,rest.X+72,f);
        float y=float.Lerp(692,rest.Y+101,f)-179*lift;
        float flip=-MathF.Cos(MathF.PI*Smooth(Progress(t-.08,.49)));
        float angle=float.Lerp(.70f,FanAngle(rest.X),f)-.23f*lift;
        Card(card,(int)(x-72*zoom),(int)(y-101*zoom),false,angle,true,zoom,flip);
        if(t is >.49f and <.85f) MotionShown?.Invoke("draw-flight");
    }

    private void TurnRibbon(bool self,bool occupied)
    {
        double age=Now-turnStart;
        if(age>=.96 || held!=null || panel!=0 || attacking!=null) return;
        float f=Smooth(Progress(age,.16))*(1-Smooth(Progress(age-.72,.24)));
        int y=(occupied?249:347)+(int)((1-f)*9);
        int half=(int)(328*f);
        Fill(new(640-half,y-20,2*half,40),new(32,29,24,(byte)(171*f)));
        if(f<.45f) return;
        var ink=self?Gold:Paper;
        Fill(new(648-half,y,half-86,1),ink);
        Fill(new(726,y,half-86,1),ink);
        Text(self?"我 方 回 合":"对 手 回 合",640,y,22,ink);
        if(f>.9f) MotionShown?.Invoke(self?"turn-self":"turn-enemy");
    }
}
