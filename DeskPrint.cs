using System.Drawing.Drawing2D;
using OpenEngine.Render;

// Rasterize the map overlays and stamped controls once, then let SpritePass
// reuse the same textures at every viewport size.
internal static class DeskPrint
{
    private static readonly Lazy<Bitmap> Map=new(()=>new Bitmap(BattleArt.Map));
    private static Color Hex(int rgb)=>Color.FromArgb(unchecked((int)0xff000000)|rgb);
    private static GraphicsPath Chamfer(float x,float y,float w,float h,float cut)
    {
        var path=new GraphicsPath();
        path.AddPolygon(new PointF[]{new(x+cut,y),new(x+w-cut,y),new(x+w,y+cut),
            new(x+w,y+h-cut),new(x+w-cut,y+h),new(x+cut,y+h),new(x,y+h-cut),new(x,y+cut)});
        return path;
    }

    internal static void Headquarters(Graphics g,bool ours,int? hp)
    {
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using var edge=Chamfer(2,2,496,697,16);
        var saved=g.Save();
        g.SetClip(edge);
        Color baseInk=Hex(ours?0x264c48:0x79352c);
        using var faction=new SolidBrush(baseInk);
        using var frame=new Pen(Hex(0xefe0ba),13);
        using var border=new Pen(Hex(0x70583c),4);
        using var dark=new SolidBrush(Hex(0x2b302e));
        using var white=new SolidBrush(Hex(0xf4e9cd));
        using var accent=new Pen(Color.FromArgb(180,baseInk),5);
        using var stamp=new Pen(Hex(0xefe6c4),6);
        using var grid=new Pen(Color.FromArgb(58,48,52,40),2);
        using var shade=new SolidBrush(Color.FromArgb(126,31,21,10));
        var map=Map.Value;
        float width=Math.Min(map.Width*.64f,map.Height*500f/701);
        float height=width*701/500;
        var source=new RectangleF((map.Width-width)*(ours ? .09f : .91f),
            (map.Height-height)*(ours ? .92f : .08f),width,height);
        g.DrawImage(map,new RectangleF(0,0,500,701),source,GraphicsUnit.Pixel);
        for(int x=36;x<500;x+=62)g.DrawLine(grid,x,85,x,690);
        for(int y=145;y<701;y+=62)g.DrawLine(grid,5,y,495,y);
        using var fade=new LinearGradientBrush(new Rectangle(0,0,500,701),Color.FromArgb(14,255,242,195),Color.FromArgb(93,71,49,28),90);
        g.FillRectangle(fade,0,0,500,701);
        g.FillRectangle(shade,8,14,490,100);
        g.FillRectangle(faction,4,4,492,98);
        // Crossed staff standards distinguish the headquarters from units.
        g.DrawLine(stamp,42,28,88,82);
        g.DrawLine(stamp,88,28,42,82);
        g.FillPolygon(white,new Point[]{new(43,25),new(21,45),new(52,53)});
        g.FillPolygon(white,new Point[]{new(89,25),new(111,45),new(80,53)});
        g.DrawLine(stamp,132,24,132,85);
        accent.DashPattern=new float[]{4,2};
        g.DrawLines(accent,new Point[]{new(5,344),new(128,287),new(250,255),new(398,167),new(500,184)});
        accent.DashStyle=DashStyle.Solid;
        g.DrawEllipse(accent,160,165,180,180);
        g.DrawEllipse(accent,188,193,124,124);
        g.DrawLine(accent,135,255,365,255);
        g.DrawLine(accent,250,139,250,371);
        g.FillEllipse(shade,222,234,65,65);
        g.FillEllipse(white,220,225,60,60);
        g.FillEllipse(faction,226,231,48,48);
        g.FillEllipse(white,242,247,16,16);
        g.DrawRectangle(border,14,14,472,673);
        g.DrawPath(frame,edge);
        g.FillRectangle(faction,16,469,468,68);
        g.DrawLine(stamp,16,480,484,480);
        g.DrawLine(stamp,16,525,484,525);
        // Enamel shield with a separate rim and inset rule.
        using var shield=new GraphicsPath();
        shield.AddLines(new Point[]{new(107,380),new(393,380),new(393,537)});
        shield.AddBezier(393,537,393,604,312,643,250,659);
        shield.AddBezier(250,659,188,643,107,604,107,537);
        shield.CloseFigure();
        g.TranslateTransform(6,11);
        g.FillPath(shade,shield);
        g.TranslateTransform(-6,-11);
        g.FillPath(dark,shield);
        g.DrawPath(frame,shield);
        g.DrawPath(border,shield);
        using var stripe=new SolidBrush(hp<=5?Hex(0xe05838):baseInk);
        g.FillRectangle(stripe,120,392,260,32);
        for(int i=-1;i<=1;i++)g.FillRectangle(white,241+i*32,402,18,10);
        g.Restore(saved);
    }

    private static Texture Plate(int width,int height,int top,int bottom,int trim,bool bolts)
    {
        using var bmp=new Bitmap(width*3,height*3);
        using var g=Graphics.FromImage(bmp);
        g.ScaleTransform(3,3);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using var outer=Chamfer(1,1,width-2,height-2,5);
        using var inset=Chamfer(4,4,width-8,height-8,3);
        using var fill=new LinearGradientBrush(new Rectangle(0,0,width,height),Hex(top),Hex(bottom),90);
        using var lip=new Pen(Hex(trim),1.25f);
        using var line=new Pen(Color.FromArgb(149,35,26,15),1);
        g.FillPath(fill,outer);
        g.DrawPath(lip,outer);
        g.DrawPath(line,inset);
        using var shine=new Pen(Color.FromArgb(110,255,244,190),1);
        g.DrawLine(shine,6,2,width-6,2);
        var random=new Random(75);
        using var fleck=new SolidBrush(Color.FromArgb(20,36,28,19));
        for(int i=0;i<width*height/7;i++)
            g.FillRectangle(fleck,random.Next(5,width-5),random.Next(4,height-5),.4f+random.NextSingle()*1.3f,.6f);
        if(bolts)
            foreach(int x in new[]{11,width-11})
            {
                g.FillEllipse(Brushes.SaddleBrown,x-2,height/2-1,4,4);
                g.DrawEllipse(shine,x-2,height/2,4,4);
                g.DrawLine(line,x-1,height/2+2,x+1,height/2);
            }
        return BattleFiles.TextureOf(bmp);
    }
    internal static readonly Texture Amber=Plate(153,50,0xffca74,0xd18233,0xffdb91,true);
    internal static readonly Texture Down=Plate(153,50,0xaf6124,0xe8993b,0x915423,true);
    internal static readonly Texture Grey=Plate(153,50,0x63675e,0x353b35,0x909383,true);
    internal static readonly Texture Book=Plate(92,36,0x41483e,0x202520,0xb9a782,false);
    internal static readonly Texture Menu=Plate(40,36,0x41483e,0x202520,0xb9a782,false);
    // Bake directional teeth, the recessed edge and pencil ticks together.
    // The whole line slides as one sprite instead of hundreds of rectangles.
    private static Texture Seam(int direction)
    {
        using var bmp=new Bitmap(1640,48);
        using var g=Graphics.FromImage(bmp);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.ScaleTransform(2,2);
        using var ink=new SolidBrush(Color.FromArgb(156,17,14,10));
        using var edge=new Pen(Color.FromArgb(122,207,178,124),1);
        using var rule=new Pen(ink,2);
        if(direction>0){g.TranslateTransform(0,24);g.ScaleTransform(1,-1);}
        g.DrawLine(edge,2,14,818,14);
        g.DrawLine(rule,2,12,818,12);
        for(int x=10;x<820;x+=20)
        {
            if(direction!=0)
                g.FillPolygon(ink,new Point[]{new(x-8,12),new(x,4),new(x+8,12)});
            else g.DrawLine(edge,x,10,x,x%100==10?18:15);
        }
        return BattleFiles.TextureOf(bmp);
    }
    internal static readonly Texture NeutralLine=Seam(0),NorthLine=Seam(-1),SouthLine=Seam(1);
    internal static readonly Texture Meter=Plate(111,88,0x383a32,0x171b18,0x957f5b,false);
    internal static readonly Texture Forecast=Plate(180,117,0x323931,0x151b19,0x988567,false);
}
