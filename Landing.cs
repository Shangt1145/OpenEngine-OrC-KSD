using Orc.UI.Contracts;
using OpenEngine.Render;

internal sealed partial class DeploymentBoard
{
    private sealed record Landing(UiCardView Card,Point Origin,float Angle,int Tier,double Lift,double Hold,double Collapse,double Settle)
    {
        public double Reveal=>Card.OwnerSide=="enemy"?.30:0;
        public double Impact=>Reveal+Lift+Hold+Collapse;
    }
    private Landing? landing;
    private Point landingTarget;
    private bool touched;
    internal int Touchdowns {get;private set;}
    private (string Id,Point Center,float Angle)? releasePose;
    private void BeginLanding(UiCardView card,Rectangle hand)
    {
        touched=false;
        landings.Remove(card.Uid);
        var source=hand.IsEmpty ? new Point(640,card.OwnerSide=="self"?705:-13) : new Point(hand.X+72,hand.Y+101);
        float angle=0;
        if(releasePose is {} released && released.Id==card.Uid)
        {
            source=released.Center;
            angle=released.Angle;
        }
        releasePose=null;
        int defense=card.EffectiveDefense??card.Definition.BaseDefense??1;
        landing=defense switch
        {
            <4=>new(card,source,angle,0,0,0,8/30d,.70),
            <7=>new(card,source,angle,1,0,13/30d,11/30d,.80),
            _=>new(card,source,angle,2,15/30d,8/30d,2/30d,1)
        };
        cueDuration=landing.Impact+landing.Settle;
    }

    private void RenderLanding()
    {
        if(landing is not {} a) return;
        double time=Now-cueStart;
        if(time>=cueDuration || cue?.Kind is not ("deploy" or "summon"))
        {
            landing=null;
            return;
        }
        Point source=a.Origin;
        float initialWidth=151.2f;
        if(a.Reveal>0)
        {
            source=new(landingTarget.X-73,landingTarget.Y-18);
            initialWidth=168;
            float t=Progress(time,a.Reveal);
            if(t<1)
            {
                float f=Smooth(t),z=float.Lerp(110,168,f)/144;
                Card(a.Card,(int)(float.Lerp(a.Origin.X,source.X,f)-72*z),
                    (int)(float.Lerp(a.Origin.Y,source.Y,f)-101*z),false,0,true,z,-MathF.Cos(t*MathF.PI));
                return;
            }
        }
        float lift=a.Lift==0?0:1-MathF.Pow(1-Progress(time-a.Reveal,a.Lift),3);
        float hold=a.Hold==0?0:Smooth(Progress(time-a.Reveal-a.Lift,a.Hold));
        float drop=Progress(time-a.Reveal-a.Lift-a.Hold,a.Collapse);
        float q=Smooth(drop);
        float width=float.Lerp(initialWidth*(1+.18f*lift*(1-.22f*hold)),112,q);
        float x=float.Lerp(source.X,landingTarget.X,q);
        float y=float.Lerp(source.Y-9*lift*(1-.28f*hold),landingTarget.Y,q);
        bool full=a.Tier>0 && drop<.98f;
        double age=time-a.Impact;
        if(age>=0 && !touched)
        {
            touched=true;
            Touchdowns++;
            Sound?.Play("place",landingTarget.X,.74+.13*a.Tier);
        }
        float bounce=Progress(age,.32);
        float rebound=MathF.Sin(bounce*MathF.Tau)*(1-bounce)*(1-bounce);
        width*=1-(.045f+.009f*a.Tier)*rebound;
        y-=Math.Max(0,-rebound)*13;
        float height=float.Lerp(13+lift*8,1.7f,q)+Math.Max(0,-rebound)*18;
        if(age is >=0 and <.5) Dust(x,y,a.Tier,(float)(age*2));
        float zoom=width/(full?144:112);
        Card(a.Card,(int)(x-width/2),(int)(y-(full?101:75)*zoom),false,a.Angle*(1-lift)*(1-q),full,zoom,elevation:height);
        if(time>=a.Impact) Traits(a.Card,(int)x-56,(int)y-75);
    }

    internal Point ImpactOffset()
    {
        if(landing is not {Tier:>0} a || cue?.Kind is not ("deploy" or "summon")) return Point.Empty;
        float t=Progress(Now-cueStart-a.Impact,a.Tier==2?.34:.21);
        float power=(a.Tier==2?5.3f:2.8f)*(1-t);
        return new((int)(MathF.Sin(t*MathF.Tau)*power),(int)(MathF.Sin(t*MathF.Tau*1.4f)*power));
    }

    private static readonly Texture cloud=Mask(true);
    private static readonly Texture shadow=Mask(false);
    private static Texture Mask(bool circle)
    {
        const int size=96;
        var data=new byte[size*size*4];
        for(int y=0;y<size;y++)
        for(int x=0;x<size;x++)
        {
            float dx=Math.Abs((x+.5f)*2/size-1),dy=Math.Abs((y+.5f)*2/size-1);
            float d=circle?MathF.Sqrt(dx*dx+dy*dy):Math.Max(dx,dy);
            int i=(y*size+x)*4;
            data[i]=data[i+1]=data[i+2]=255;
            data[i+3]=(byte)(255*Smooth(Math.Clamp((1-d)*(circle?10:7),0,1)));
        }
        return new Texture(size,size,data);
    }
    private void Dust(float x,float y,int tier,float t)
    {
        float fade=MathF.Sin(t*MathF.PI)*(1-t);
        float diameter=tier switch {0=>28,1=>52,_=>90};
        for(int i=0;i<17;i++)
        {
            float angle=i*2.399963f;
            float radius=diameter*(.09f+t*.18f)*(.65f+.35f*MathF.Sin(i*7.31f+.8f));
            float cx=origin.X+(x+MathF.Cos(angle)*(112*.48f+t*diameter*.53f))*scale;
            float cy=origin.Y+(y+MathF.Sin(angle)*(150*.47f+t*diameter*.34f))*scale;
            for(int layer=5;layer>0;layer--)
            {
                float size=radius*layer*scale*2/3;
                gpu?.Draw(cloud,cx,cy,size,size,0,new Rgba(143,125,92,(byte)(fade*(tier==0?6:8))));
            }
        }
        if(tier<2) return;
        for(int i=0;i<22;i++)
        {
            float angle=i*2.399963f+.3f;
            float variation=.65f+.35f*MathF.Sin(i*4.71f);
            float travel=diameter*(.12f+t*.8f)*variation;
            float cx=origin.X+(x+MathF.Cos(angle)*(112*.48f+travel))*scale;
            float cy=origin.Y+(y+MathF.Sin(angle)*(150*.48f+travel))*scale;
            gpu?.Draw(null,cx,cy,(2+variation*3)*scale,1.2f*scale,angle,
                new Rgba(237,122,43,(byte)(255*fade*(.5f+variation*.4f))));
        }
    }
}
