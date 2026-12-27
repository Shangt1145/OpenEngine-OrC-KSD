using Kards.Ui.OrcxBridge;
using Orc.UI.Contracts;
using OpenEngine.Render;

internal sealed partial class DeploymentBoard
{
    internal event Action<string>? StrikeRendered;
    private sealed class Shot(UiCardView card,string victim,Point start,Point end,double time,Volley volley)
    {
        internal readonly UiCardView Card=card;
        internal readonly string Victim=victim;
        internal readonly Point Origin=start,Target=end;
        internal readonly double Start=time;
        internal readonly Volley Pattern=volley;
        internal double End=>Start+Pattern.Duration;
        internal string Weapon=>Card.Definition.UnitType??"";
        internal bool Air=>Weapon is "fighter" or "bomber";
        internal int Rounds,Bombs;
        internal bool Reported,Impact;
    }
    private Shot? primary,reply;
    private bool Firing=>primary!=null && Now<primary.End+.31 || reply!=null && Now<reply.End+.31;
    private Point attackOrigin=>primary?.Origin??default;
    private double lastFire;
    internal event Action<double>? ReturnFire;
    private Shot MakeShot(UiCardView card,string victim,Point start,Point end,double time)
    {
        var pattern=Volley.For(card.Definition.UnitType??"",card.EffectiveAttack??card.Definition.BaseAttack??1);
        return new(card,victim,start,end,time,pattern);
    }

    internal double? StartReturn(OrcxCue counter)
    {
        if(primary is not {} first || first.Victim!=counter.Source ||
            slots.FirstOrDefault(s=>s.Card.Uid==counter.Source).Card is not {} card) return null;
        var second=MakeShot(card,first.Card.Uid,first.Target,first.Origin,first.Start+.12);
        // Synchronize the first muzzle flashes even if the defender has a longer wind-up.
        double onset=Math.Min(second.Pattern.Start,first.Pattern.Start);
        reply=new Shot(card,first.Card.Uid,first.Target,first.Origin,first.Start+.12+first.Pattern.Start-onset,
            second.Pattern with { Start=(float)onset });
        // Keep the public signal sequence in resolver order even when the pictures overlap.
        return cueDuration=Math.Max(first.End,reply.End)-cueStart;
    }

    internal void AcknowledgeReturn(OrcxCue counter) => Presented?.Invoke(counter);

    private void DrawStrikes()
    {
        if(primary is {} first) DrawStrike(first);
        if(reply is {} second && Now>=second.Start)
        {
            DrawStrike(second);
            int x=second.Origin.X,y=second.Origin.Y-34;
            Fill(new(x-26,y-11,52,22),new(37,31,24,225));
            Text("反击",x,y,16,Gold);
        }
    }

    internal readonly record struct Volley(int Count,float Start,float Interval,float Travel,float Kick)
    {
        public float Duration=>Start+(Count-1)*Interval+Travel;
        public static Volley For(string type,int attack)
        {
            int n=Math.Clamp(attack,1,8);
            return type switch
            {
                "infantry"=>new(2+n,.12f,.092f,.24f,2.3f),
                "fighter"=>new(3+n,.24f,.075f,.25f,1.5f),
                "bomber"=>new(Math.Min(n,6),.32f,.13f,.36f,0),
                "tank"=>new(1,.23f,0,.39f,5+1.6f*n),
                _=>new(1,.12f,0,.62f,16)
            };
        }
    }
    private void AttackPose(Shot shot,ref int x,ref int y)
    {
        float t=Progress(Now-shot.Start,shot.Pattern.Duration);
        var pattern=shot.Pattern;
        var attackTarget=shot.Target;
        var attackOrigin=shot.Origin;
        var weapon=shot.Weapon;
        float dx=attackTarget.X-attackOrigin.X,dy=attackTarget.Y-attackOrigin.Y;
        float range=Math.Max(1,MathF.Sqrt(dx*dx+dy*dy));
        float elapsed=t*pattern.Duration-pattern.Start;
        float age=elapsed-pattern.Interval*Math.Clamp((int)(elapsed/Math.Max(.001f,pattern.Interval)),0,pattern.Count-1);
        float kick=pattern.Kick*MathF.Sin(MathF.PI*Progress(age,weapon=="infantry"?.087:.32));
        x-=(int)MathF.Round(dx/range*kick);
        y-=(int)MathF.Round(dy/range*kick);
    }

    private static PointF AirPosition(Shot shot,float seconds)
    {
        var pattern=shot.Pattern;
        var attackOrigin=shot.Origin;
        var attackTarget=shot.Target;
        var weapon=shot.Weapon;
        float rise=Smooth(Progress(seconds,pattern.Start));
        float pass=Smooth(Progress(seconds-pattern.Start,pattern.Duration-pattern.Start));
        // The card rises off its slot. Only the rounds cross the board.
        float limit=weapon=="bomber"?18:12;
        float dx=attackTarget.X-attackOrigin.X,dy=attackTarget.Y-attackOrigin.Y;
        float distance=Math.Max(1,MathF.Sqrt(dx*dx+dy*dy));
        float forward=limit*(.28f+.12f*pass);
        return new(attackOrigin.X+rise*forward*dx/distance,
                   attackOrigin.Y+rise*(forward*dy/distance-.60f*limit));
    }

    private void DrawStrike(Shot shot)
    {
        var pattern=shot.Pattern;
        var attackOrigin=shot.Origin;
        var attackTarget=shot.Target;
        var weapon=shot.Weapon;
        double attackTime=shot.Start,flight=pattern.Duration;
        var pass=gpu;
        if (pass==null) return;
        float t=Progress(Now-attackTime,flight);
        float dx=attackTarget.X-attackOrigin.X,dy=attackTarget.Y-attackOrigin.Y;
        float angle=MathF.Atan2(dy,dx);
        void Mark(float x,float y,float w,float h,float a,Rgba color)
            => pass.Draw(null,origin.X+x*scale,origin.Y+y*scale,w*scale,h*scale,a,color);
        void Trace(float f,float width,float length,float offset=0)
        {
            float x=attackOrigin.X+dx*f-offset*MathF.Sin(angle);
            float y=attackOrigin.Y+dy*f+offset*MathF.Cos(angle);
            Mark(x,y,length,width*3,angle,new(255,155,56,85));
            Mark(x,y,length,width,angle,new(255,240,172));
        }
        void Puff(float x,float y,float size,byte alpha)
            =>pass.Draw(cloud,origin.X+x*scale,origin.Y+y*scale,size*scale,size*.74f*scale,0,new(201,183,151,alpha));
        void Flash(float f,float power,float offset=0)
        {
            float x=attackOrigin.X+dx*f-offset*MathF.Sin(angle);
            float y=attackOrigin.Y+dy*f+offset*MathF.Cos(angle);
            Mark(x,y,38*power,6,angle,new(255,221,149));
            Mark(x,y,21*power,3,angle+1.4f,Paper);
        }
        float seconds=(float)(Now-attackTime);
        if(shot.Air)
        {
            var craft=shot.Card;
            if(stagedHealth.TryGetValue(craft.Uid,out int hp)) craft=craft with {Health=hp};
            float airborne=Smooth(Progress(seconds,pattern.Start))*(1-Smooth(Progress(seconds-flight,.31)));
            var center=AirPosition(shot,seconds);
            float back=Smooth(Progress(seconds-flight,.31));
            float size=1+.09f*airborne;
            if(MotionShown!=null && MathF.Sqrt(MathF.Pow(center.X-attackOrigin.X,2)+MathF.Pow(center.Y-attackOrigin.Y,2))>
                (weapon=="bomber"?18.01f:12.01f)) MotionShown("air-overrun");
            Card(craft,(int)(float.Lerp(center.X,attackOrigin.X,back)-56*size),
                (int)(float.Lerp(center.Y,attackOrigin.Y,back)-75*size),false,
                .042f*airborne*Math.Sign(dx),false,size,elevation:2.5f+23*airborne);
        }
        if(!shot.Reported)
        {
            shot.Reported=true;
            if(shot.Air) Sound?.Play("engine-"+weapon,attackOrigin.X);
            StrikeRendered?.Invoke(weapon);
        }
        for(int i=0;i<pattern.Count;i++)
        {
            float launch=pattern.Start+i*pattern.Interval;
            float k=(seconds-launch)/pattern.Travel;
            if(k<0) break;
            if(i>=shot.Rounds)
            {
                if(i==0)
                {
                    if(shot==reply) ReturnFire?.Invoke(Now-lastFire);
                    else lastFire=Now;
                }
                Sound?.Play("fire-"+weapon,attackOrigin.X);
                shot.Rounds=i+1;
            }
            if(weapon=="bomber" && k>=1)
            {
                if(i>=shot.Bombs)
                {
                    Sound?.Play("hit-bomber",attackTarget.X,.82);
                    shot.Bombs=i+1;
                }
                float progress=Progress((k-1)*pattern.Travel,.29);
                float spacing=(i-(pattern.Count-1)*.5f)*10;
                float bx=attackTarget.X-MathF.Sin(angle)*spacing;
                float by=attackTarget.Y+MathF.Cos(angle)*spacing;
                if(progress<1) Puff(bx,by-20*progress,22+52*progress,(byte)(175*(1-progress)));
            }
            if(k>=1) continue;
            switch(weapon)
            {
                case "infantry":
                    float lane=(i%3-1)*6;
                    float muzzle=Math.Min(.46f,62/Math.Max(1,MathF.Sqrt(dx*dx+dy*dy)));
                    if(k<.23f) Flash(muzzle,1-k/.23f,lane);
                    Trace(float.Lerp(muzzle,1,k),1.7f,21,lane);
                    break;
                case "tank":
                    Puff(attackOrigin.X+dx*.23f,attackOrigin.Y+dy*.23f-k*18,20+49*k,(byte)(145*(1-k)));
                    if(k<.33f) Flash(.23f,1.6f*(1-3*k));
                    Trace(.23f+.77f*k,5,46);
                    break;
                case "artillery":
                    // Indirect fire: the report and impact are separated by silence in the air.
                    float barrel=55/Math.Max(112,MathF.Sqrt(dx*dx+dy*dy));
                    if(k<.22f) Flash(barrel,1-k/.22f);
                    Puff(attackOrigin.X+dx*barrel,attackOrigin.Y+dy*barrel-19*k,19+42*k,(byte)(119*(1-k)));
                    break;
                case "fighter":
                case "bomber":
                    bool bomb=weapon=="bomber";
                    var start=AirPosition(shot,launch);
                    float offset=bomb?(i-(pattern.Count-1)*.5f)*10:(i%2==0?14:-14);
                    float u=bomb?k*k:float.Lerp(Math.Min(.48f,66/Math.Max(1,MathF.Sqrt(dx*dx+dy*dy))),1,k);
                    float px=float.Lerp(start.X,attackTarget.X,u)-MathF.Sin(angle)*offset;
                    float py=float.Lerp(start.Y,attackTarget.Y,u)+MathF.Cos(angle)*offset;
                    if(bomb)
                    {
                        px+=MathF.Sin(MathF.PI*k)*19;
                        Mark(px+4,py+7,19,8,angle,new(8,7,5,112));
                        Mark(px,py,19,8,angle,new(62,56,43));
                        Mark(px,py,12,2,angle,Paper);
                    }
                    else Mark(px,py,23,2,angle,Paper);
                    if(k>.78f) Puff(px,py,18,(byte)(120*(1-k)/.22f));
                    break;
            }
        }
        if(t>=1 && !shot.Impact)
        {
            shot.Impact=true;
            if(weapon!="bomber") Sound?.Play("hit-"+weapon,attackTarget.X);
        }
        float burst=Progress(Now-attackTime-flight,.31);
        if(burst<=0 || burst>=1) return;
        if(burst>.15f) MotionShown?.Invoke("impact-"+weapon);
        float radius=weapon is "tank" or "bomber" or "artillery" ? 56:34;
        int count=weapon switch { "bomber"=>pattern.Count,"fighter"=>2,"infantry"=>3,_=>1 };
        for(int j=0;j<count;j++)
        {
            float spread=(j-(count-1)*.5f)*(weapon=="bomber"?10:16);
            float x=attackTarget.X-spread*MathF.Sin(angle);
            float y=attackTarget.Y+spread*MathF.Cos(angle);
            Puff(x,y-12*burst,radius*(.35f+burst),(byte)(137*(1-burst)));
            if(burst<.54f) Mark(x,y,radius*(1-burst),5,angle+j,Paper);
        }
        for(int i=0;i<12;i++)
        {
            float a=angle+i*2.4f,r=radius*(.25f+burst)*(1-i%3*.16f);
            Mark(attackTarget.X+r*MathF.Cos(a),attackTarget.Y+r*MathF.Sin(a),
                25*(1-burst),3,a,new(246,203,130,(byte)(255*(1-burst))));
        }
    }
}
