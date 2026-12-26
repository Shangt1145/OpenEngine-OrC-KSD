using OpenEngine.Render;

internal sealed partial class DeploymentBoard
{
    internal event Action<string>? StrikeRendered;
    private double reported=-1;
    private void DrawStrike()
    {
        if (gpu==null || attacking==null) return;
        float t=Progress(Now-attackTime,flight);
        float dx=attackTarget.X-attackOrigin.X,dy=attackTarget.Y-attackOrigin.Y;
        float angle=MathF.Atan2(dy,dx);
        void Mark(float x,float y,float w,float h,float a,Rgba color)
            => gpu.Draw(null,origin.X+x*scale,origin.Y+y*scale,w*scale,h*scale,a,color);
        void Trace(float f,float width,float length,float offset=0,float arc=0)
        {
            float x=attackOrigin.X+dx*f-offset*MathF.Sin(angle)+arc*MathF.Sin(f*MathF.PI);
            float y=attackOrigin.Y+dy*f+offset*MathF.Cos(angle);
            float heading=MathF.Atan2(dy,dx+arc*MathF.PI*MathF.Cos(f*MathF.PI));
            Mark(x,y,length,width*3,heading,new(255,155,56,85));
            Mark(x,y,length,width,heading,new(255,240,172));
        }
        if (t<1)
        {
            if (reported!=attackTime) { reported=attackTime; StrikeRendered?.Invoke(weapon); }
            switch (weapon)
            {
                case "infantry":
                    for(int i=0;i<3;i++) {
                        float f=(t-i*.15f)/.7f;
                        if(f is >0 and <1) Trace(.22f+.78f*f,2,23,(i-1)*8);
                    }
                    break;
                case "tank":
                    if(t>.4f) Trace(.2f+.8f*(t-.4f)/.6f,5,46);
                    break;
                case "artillery":
                    for(int i=5;i>=0;i++) if(t>i*.035f) Trace(t-i*.035f,5-i*.8f,12,0,84);
                    break;
                case "fighter":
                case "bomber":
                    bool heavy=weapon=="bomber";
                    float f1=1.35f*t;
                    float x=attackOrigin.X+dx*f1,y=attackOrigin.Y+dy*f1;
                    Rgba hull=new(40,55,61,230);
                    Mark(x+6,y+10,56,10,angle,new(0,0,0,80));
                    Mark(x,y,57,9,angle,hull);
                    Mark(x,y,heavy?16:10,heavy?76:53,angle,hull);
                    Mark(x-22*MathF.Cos(angle),y-22*MathF.Sin(angle),7,22,angle,hull);
                    Mark(x+7*MathF.Cos(angle),y+7*MathF.Sin(angle),11,5,angle,Paper);
                    if(heavy && t>.5f) Trace(.68f+.32f*(2*t-1),7,13);
                    if(!heavy && t<.74f)
                        foreach(int side in new[]{-1,1}) Trace(f1+(1-f1)*(t*4%1),2,20,side*13);
                    break;
            }
        }
        float burst=Progress(Now-attackTime-flight,.18);
        if(burst<=0) return;
        float radius=weapon is "tank" or "bomber" or "artillery" ? 56:34;
        for(int i=0;i<12;i++)
        {
            float a=i*2.4f,r=radius*(.25f+burst)*(1-i%3*.16f);
            Mark(attackTarget.X+r*MathF.Cos(a),attackTarget.Y+r*MathF.Sin(a),
                25*(1-burst),3,a,new(255,190,86,(byte)(255*(1-burst))));
        }
    }
}
