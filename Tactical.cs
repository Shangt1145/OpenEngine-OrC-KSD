using Kards.Ui.Contracts;
using OpenEngine.Render;
using Orc.UI.Contracts;

internal sealed partial class DeploymentBoard
{
    private static readonly Rgba Danger=new(219,157,119), Sand=new(239,218,166);
    internal UiAttackPreview? Displayed { get; private set; }
    internal int? Reserved { get; private set; }
    internal string? Blocked { get; private set; }
    internal event Action<string>? Announcing;
    internal Point CenterOf(string uid)
    {
        var r=slots.First(s=>s.Card.Uid==uid).Bounds;
        return ScreenPoint(r.X+r.Width/2,r.Y+r.Height/2);
    }
    private UiAttackPreview? Forecast(string id,string target) =>
        actions.AttackPreviews.FirstOrDefault(a=>a.AttackerUid==id && a.DefenderUid==target);
    private bool CanAdvance(string id)=>actions.Moves.Any(m=>m.Uid==id && m.ToZone=="frontline");
    private void Traits(UiCardView card,int x,int y)
    {
        int row=0;
        foreach(var key in card.Keywords)
        {
            var label=key switch {
                "ambush"=>"伏击","guard"=>"守护","smokescreen"=>"烟幕","blitz"=>"闪击","fury"=>"狂怒",
                "heavyArmor1"=>"重甲1","heavyArmor2"=>"重甲2","heavyArmor3"=>"重甲3",_=>null
            };
            if(label==null) continue;
            bool spent=key=="blitz" && card.Keywords.Contains("blitzSpent") ||
                key=="ambush" && card.Keywords.Contains("ambushSpent") ||
                key=="fury" && card.Keywords.Contains("furySpent");
            var tint=spent?new Rgba(167,170,158):key is "guard" or "smokescreen"?Sand:Gold;
            if(key=="smokescreen") Fill(new(x+3,y+24,106,87),new(185,203,207,74));
            int top=y+28+row++*19;
            int w=label.Length==2?35:46;
            Fill(new(x+3,top,w,18),new(20,34,33,212));
            Fill(new(x+3,top,2,18),tint);
            Text(label,x+4+w/2,top+9,13,tint);
        }
    }
    private void Budget(UiMatchView view)
    {
        Reserved=null;
        Displayed=null;
        Blocked=null;
        if(held!=null)
        {
            var target=slots.LastOrDefault(s=>s.Bounds.Contains(Pointer)).Card;
            if(fromHand && held.CanPlayCard)
                Reserved=(held.IsCounterArmed?-1:1)*(held.EffectiveCost ?? held.Definition.Cost);
            else if(!fromHand)
            {
                if(target?.OwnerSide=="enemy")
                {
                    Displayed=Forecast(held.Uid,target.Uid);
                    if(Displayed==null) Blocked=actions.AttackBlocks.GetValueOrDefault(held.Uid)?.GetValueOrDefault(target.Uid) ?? "无法攻击";
                }
                if(Displayed!=null || (target?.OwnerSide!="enemy" && Front.Contains(Pointer) && CanAdvance(held.Uid)))
                    Reserved=Displayed?.TotalOpCost ?? held.EffectiveOpCost ?? held.Definition.BaseOpCost;
            }
        }
        if(view.EnemyKredits is int enemy && view.EnemyMaxKredits is int maximum)
            Credits(enemy,maximum,0,"对手",0);
        Credits(view.SelfKredits,view.SelfMaxKredits,614,"我方",Reserved??0);
        if(Reserved is int cost)
        {
            Fill(new(112,647,110,36),new(13,19,17,198));
            Text(cost<0?$"退还  {-cost} K":cost==0 ? "免费行动" : $"消耗  {cost} K",167,665,17,cost>0?Gold:Sand);
        }
    }
    private void Corners(Rectangle r,Rgba color,int len=18,int weight=4)
    {
        foreach(int x in new[]{r.Left-3,r.Right+3})
        foreach(int y in new[]{r.Top-3,r.Bottom+3})
        {
            Fill(new(x-(x>r.Left?len:0),y-weight/2,len,weight),color);
            Fill(new(x-weight/2,y-(y>r.Top?len:0),weight,len),color);
        }
    }
    private void Vector(Point start,Point end,Rgba color,float reveal=1,bool lockOn=false)
    {
        float dx=end.X-start.X,dy=end.Y-start.Y;
        float length=MathF.Sqrt(dx*dx+dy*dy);
        if(length<20) return;
        float inset=lockOn
            ? Math.Min(length*.46f,1/Math.Max(MathF.Abs(dx/length)/55,MathF.Abs(dy/length)/73))
            : 0;
        end=new((int)(end.X-dx*inset/length),(int)(end.Y-dy*inset/length));
        dx=end.X-start.X; dy=end.Y-start.Y;
        float bend=Math.Min(42,length*.13f)*(dx<0?-1:1);
        PointF At(float t)=>new(start.X+t*dx-4*t*(1-t)*dy*bend/length,
                                start.Y+t*dy+4*t*(1-t)*dx*bend/length);
        void Segment(PointF a,PointF b,float weight,Rgba tint)
        {
            float x=b.X-a.X,y=b.Y-a.Y;
            gpu?.Draw(null,origin.X+(a.X+b.X)*scale/2,origin.Y+(a.Y+b.Y)*scale/2,
                (1+MathF.Sqrt(x*x+y*y))*scale,weight*scale,MathF.Atan2(y,x),tint);
        }
        for(int i=0;i<32;i++)
        {
            float t=i/32f;
            var a=At(t*reveal);var b=At((t+1/32f)*reveal);
            Segment(a,b,7+3*t,new(23,31,30,175));
            Segment(a,b,3+3*t,color);
        }
        var tip=At(reveal);var prior=At(reveal-.03f);
        float angle=MathF.Atan2(tip.Y-prior.Y,tip.X-prior.X);
        foreach(float side in new[]{-.52f,.52f})
            Segment(tip,new(tip.X-20*MathF.Cos(angle+side),tip.Y-20*MathF.Sin(angle+side)),6,color);
    }
    private void Aim()
    {
        var r=slots.FirstOrDefault(s=>s.Card.Uid==held!.Uid).Bounds;
        if(r.IsEmpty) return;
        var target=slots.LastOrDefault(s=>s.Bounds.Contains(Pointer) && s.Card.OwnerSide=="enemy");
        foreach(var s in slots.Where(s=>s.Card.OwnerSide=="enemy"))
        {
            // The card pass already outlines legal targets. Keep brackets for the lock.
            if(Forecast(held!.Uid,s.Card.Uid)==null) Fill(s.Bounds,new(23,29,29,100));
        }
        if(Displayed is {} forecast)
        {
            void Project(UiCardView card,Rectangle bounds,int? remaining)
            {
                if(remaining==null || remaining==card.Health) return;
                var center=ScreenPoint(bounds.X+56,bounds.Y+75);
                gpu?.Draw(faces.Get(card with {Health=remaining},false,true),center.X,center.Y,112*scale,150*scale);
            }
            Project(held!,r,forecast.AttackerRemaining);
            Project(target.Card!,target.Bounds,forecast.DefenderRemaining);
        }
        Corners(r,Gold);
        var color=Blocked!=null?Danger:Displayed!=null?Sand:Gold;
        if(target.Card!=null) Corners(target.Bounds,color);
        Vector(new(r.X+56,r.Y+75),target.Card==null?Pointer:new(target.Bounds.X+56,target.Bounds.Y+75),color,lockOn:target.Card!=null);
        if(Displayed is {} p)
        {
            Plate(DeskPrint.Forecast,new(1080,579,180,117));
            Fill(new(1092,582,156,3),Sand);
            Text("交战预估",1170,601,17,Paper);
            Text($"打击  {p.DamageToDefender}  {(p.DefenderDies ? target.Card!.IsHq?"摧毁":"击毁":"")}",1170,634,19,Sand);
            Text(p.DamageToAttacker>0?$"反击  {p.DamageToAttacker}  {(p.AttackerDies?"阵亡":"")}":"无反击伤害",1170,670,18,p.DamageToAttacker>0?Danger:Paper);
        }
        else if(Blocked!=null)
        {
            Plate(DeskPrint.Forecast,new(1080,579,180,117));
            Fill(new(1092,582,156,3),Danger);
            Text("无法攻击",1170,600,17,Danger);
            for(int i=0;i<Blocked.Length;i+=12)
                Text(Blocked.Substring(i,Math.Min(12,Blocked.Length-i)),1170,625+20*(i/12),14,Paper);
        }
        else if(Reserved!=null) Text("推进至前线",640,252,18,Gold);
    }

    private double announcedAt=-1;
    private void Intent()
    {
        if(cue==null || !cue.Kind.StartsWith("intent.") || Now-cueStart>=cueDuration) return;
        float t=Smooth(Progress(Now-cueStart,.28));
        var r=slots.FirstOrDefault(s=>s.Card.Uid==(cue.Kind=="intent.attack"?cue.Source:cue.Target)).Bounds;
        string label=cue.Kind switch {"intent.attack"=>"敌方攻击","intent.move"=>"敌方推进",_=>"敌方部署"};
        Fill(End,Ink);
        Text(label,1187,463,19,Danger);
        if(cue.Kind=="intent.deploy") return;
        else if(!r.IsEmpty)
        {
            Corners(r,Danger);
            var d=slots.FirstOrDefault(s=>s.Card.Uid==cue.Target).Bounds;
            if(cue.Kind=="intent.attack") Corners(d,Danger);
            Vector(new(r.X+56,r.Y+75),cue.Kind=="intent.move"?new(r.X+56,356):new(d.X+56,d.Y+75),Danger,t,cue.Kind=="intent.attack");
        }
        if(announcedAt!=cueStart) { announcedAt=cueStart; Announcing?.Invoke(cue.Kind); }
    }
}
