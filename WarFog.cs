using OpenEngine.Render;

internal sealed partial class DeploymentBoard
{
    private Texture? mist;
    private static Texture FogLayer()
    {
        const int w=512,h=160;
        var random=new Random(817);
        var noise=new float[w*h];
        for(int cell=64;cell>=2;cell/=2){
            int cols=w/cell;
            var values=Enumerable.Range(0,cols*(h/cell+2)).Select(_=>random.NextSingle()-.5f).ToArray();
            for(int y=0;y<h;y++)
            for(int x=0;x<w;x++){
                int a=y/cell*cols+x/cell,b=y/cell*cols+(x/cell+1)%cols;
                float dx=Smooth(x%cell/(float)cell),dy=Smooth(y%cell/(float)cell);
                noise[y*w+x]+=MathF.Sqrt(cell)*float.Lerp(float.Lerp(values[a],values[b],dx),
                    float.Lerp(values[a+cols],values[b+cols],dx),dy);
            }
        }
        using var bitmap=new Bitmap(w,h);
        for(int y=0;y<h;y++)
        for(int x=0;x<w;x++){
            float n=noise[y*w+x];
            int light=Math.Clamp((int)(126+6*n-28*y/h),48,190);
            int alpha=(int)(255*Math.Clamp((150-y+n*.8f)/8,0,1));
            bitmap.SetPixel(x,y,Color.FromArgb(alpha,light-8,light,light+3));
        }
        return BattleFiles.TextureOf(bitmap);
    }

    private void DrawFog()
    {
        mist??=FogLayer();
        for(int layer=0;layer<2;layer++){
            float offset=(float)(Now*(layer==0?17:31)%1280);
            if(layer==1)offset=1280-offset;
            for(int i=-1;i<=0;i++)
                gpu?.Draw(mist,origin.X+(640+offset+i*1280)*scale,origin.Y+238*scale,
                    1281*scale,476*scale,0,new Rgba(255,255,255,layer==0?(byte)255:(byte)110));
        }
        Text("战 争 迷 雾",640,210,26,Ink);
        Text("前线及敌方阵地已被遮蔽",640,245,16,Ink);
        // Keep local menu and turn resources legible.
        for(int i=-1;i<=1;i++)Fill(new(1223,32+i*6,20,2),Paper);
    }
}
