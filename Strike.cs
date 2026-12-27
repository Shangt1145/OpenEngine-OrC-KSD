using OpenEngine.Render;

internal sealed partial class DeploymentBoard
{
    internal event Action<string>? StrikeRendered;
    private double reported=-1;
    private void DrawStrike()
    {
        var pass=gpu;
        if (pass==null || attacking==null) return;
        float t=Progress(Now-attackTime,flight);
        float dx=attackTarget.X-attackOrigin.X,dy=attackTarget.Y-attackOrigin.Y;
        float angle=MathF.Atan2(dy,dx);
        void Mark(float x,float y,float w,float h,float a,Rgba color)
            => pass.Draw(null,origin.X+x*scale,origin.Y+y*scale,w*scale,h*scale,a,color);
        void Trace(float f,float width,float length,float offset=0,float arc=0)
        {
            float x=attackOrigin.X+dx*f-offset*MathF.Sin(angle)+arc*MathF.Sin(f*MathF.PI);
            float y=attackOrigin.Y+dy*f+offset*MathF.Cos(angle);
            float heading=MathF.Atan2(dy,dx+arc*MathF.PI*MathF.Cos(f*MathF.PI));
            Mark(x,y,length,width*3,heading,new(255,155,56,85));
            Mark(x,y,length,width,heading,new(255,240,172));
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
        if (t<1)
        {
            if (reported!=attackTime) { reported=attackTime; StrikeRendered?.Invoke(weapon); }
            switch (weapon)
            {
                case "infantry":
                    for(int i=0;i<3;i++) {
                        float f=(t-i*.15f)/.7f;
                        if(f is >0 and <.24f) Flash(.24f,1-f/.24f,(i-1)*8);
                        if(f is >0 and <1) Trace(.22f+.78f*f,2,23,(i-1)*8);
                    }
                    break;
                case "tank":
                    if(t>.33f)
                    {
                        float k=(t-.33f)/.67f;
                        Puff(attackOrigin.X+dx*.23f,attackOrigin.Y+dy*.23f-k*18,20+49*k,(byte)(145*(1-k)));
                        if(k<.33f) Flash(.23f,1.6f*(1-3*k));
                        Trace(.23f+.77f*k,5,46);
                    }
                    break;
                case "artillery":
                    if(t<.22f) Flash(.14f,1-t/.22f);
                    for(int i=8;i>=0;i--) if(t>i*.027f) Trace(t-i*.027f,5-i*.55f,13,0,104);
                    break;
                case "fighter":
                case "bomber":
                    bool heavy=weapon=="bomber";
                    float f1=heavy?1.48f*t:1.32f*t;
                    float bank=(heavy?22:55)*MathF.Sin(t*MathF.PI);
                    float x=attackOrigin.X+dx*f1-bank*MathF.Sin(angle);
                    float y=attackOrigin.Y+dy*f1+bank*MathF.Cos(angle);
                    float heading=angle+(heavy?.12f:.32f)*MathF.Cos(t*MathF.PI);
                    float size=(heavy?1.18f:.92f)+.23f*MathF.Sin(t*MathF.PI);
                    byte alpha=(byte)(245*(1-Smooth(Progress(t-.83,.17))));
                    Rgba hull=new(58,61,57,alpha),trim=new(193,182,150,alpha);
                    void Part(float u,float v,float w,float h,Rgba c,float sweep=0)
                    {
                        float px=x+size*(u*MathF.Cos(heading)-v*MathF.Sin(heading));
                        float py=y+size*(u*MathF.Sin(heading)+v*MathF.Cos(heading));
                        Mark(px+7,py+10,w*size,h*size,heading+sweep,new(0,0,0,(byte)(alpha/4)));
                        Mark(px,py,w*size,h*size,heading+sweep,c);
                    }
                    for(int side=-1;side<=1;side+=2)
                    {
                        Part(1,side*15,13,31,hull,side*.16f);
                        Part(-2,side*28,9,3,trim,side*.16f);
                        if(heavy) Part(6,side*14,22,5,hull);
                        if(!heavy && t<.73f)
                        {
                            float k=t*4%1;
                            Trace(f1+(1-f1)*k,2,20,bank*(1-k)+side*12);
                        }
                    }
                    Part(-23,0,8,23,hull);
                    Part(0,0,56,9,hull);
                    Part(9,0,11,5,trim);
                    if(heavy && t>.43f)
                    {
                        float k=(t-.43f)/.57f;
                        for(int i=-1;i<=1;i++) Trace(.64f+.36f*k*k,6,12,21*(1-k)+i*11);
                    }
                    break;
            }
        }
        float burst=Progress(Now-attackTime-flight,.18);
        if(burst<=0 || burst>=1) return;
        if(burst>.15f) MotionShown?.Invoke("impact-"+weapon);
        float radius=weapon is "tank" or "bomber" or "artillery" ? 56:34;
        int count=weapon switch { "bomber"=>3,"fighter"=>2,"infantry"=>3,_=>1 };
        for(int j=0;j<count;j++)
        {
            float spread=(j-(count-1)*.5f)*(weapon=="bomber"?28:16);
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
