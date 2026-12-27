using Kards.Ui.Contracts;
using Orc.UI.Contracts;
using OpenEngine.Render;

internal sealed partial class DeploymentBoard
{
    private const double DrawSeconds=.68, DrawDelay=.17;
    private double dealStart=double.NegativeInfinity,dealEnd;
    private int dealt;
    internal double Deal(IReadOnlyList<UiCardView> hand)
    {
        if(BattleAppearance.Active==null) return 0;
        dealStart=Now;
        double gap=Math.Min(DrawDelay,.86/Math.Max(1,hand.Count-1));
        for(int i=0;i<hand.Count;i++) arrivals[hand[i].Uid]=dealStart+.38+gap*i;
        dealEnd=dealStart+.38+gap*(hand.Count-1)+DrawSeconds;
        return dealEnd-dealStart;
    }
    private void GatherDeck()
    {
        if(Now-dealStart>=.38)return;
        float t=Smooth(Progress(Now-dealStart,.38));
        for(int i=-1;i<=1;i++){
            float x=float.Lerp(640+52*i,1215,t),y=float.Lerp(319+8*Math.Abs(i),698,t)-64*MathF.Sin(MathF.PI*t);
            gpu?.Draw(OwnBack,origin.X+x*scale,origin.Y+y*scale,(90+46*t)*scale,(126+64*t)*scale,float.Lerp(.17f*i,.7f,t));
        }
    }
    private bool DrawingHand=>Now<dealEnd || drawnCards.Length>0 && Now-cueStart<cueDuration;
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
        Card(card,(int)(x-72*zoom),(int)(y-101*zoom),false,angle,true,zoom,flip,elevation:2.5f+16*lift);
        if(t is >.49f and <.85f) MotionShown?.Invoke("draw-flight");
    }

    private void TurnRibbon(bool self,bool occupied)
    {
        double age=Now-turnStart;
        if(age>=.96 || held!=null || panel!=0 || Firing) return;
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

    internal const double FinaleSeconds=2.55;
    private double finalStart=-1;
    private void EndScene(UiMatchView view)
    {
        if(finalStart<0) finalStart=Now;
        double t=Now-finalStart;
        float dim=Smooth(Progress(t-.38,.65));
        float reveal=Smooth(Progress(t-.69,.32));
        if(dim<=0) return;
        Fill(new(0,0,1280,720),new(15,12,9,(byte)(124*dim)));
        int width=(int)(388*reveal);
        if(width==0) return;
        Fill(new(640-width,306,2*width,108),new(30,27,21,(byte)(210*reveal)));
        var ink=view.Outcome==UiMatchOutcome.Win ? Gold : Paper;
        Fill(new(640-width,306,width*2,1),ink);
        Fill(new(640-width,413,width*2,1),ink);
        if(reveal<.65f) return;
        Text(view.ResultTitle??"对局结束",640,342,35,ink,reveal);
        Text($"第 {view.Turn} 回合   ·   "+(view.ResultReason=="mutual-surrender"?"双方签署停战协议":view.ResultReason=="concede"?"投降":view.EnemyHq?.Health<=0?"敌方总部被摧毁":view.SelfHq?.Health<=0?"我方总部被摧毁":"战斗结束"),640,386,17,Paper);
        if(reveal>=1) MotionShown?.Invoke("finale");
    }
}
