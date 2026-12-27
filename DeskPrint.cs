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
        using var stock=new SolidBrush(Hex(ours?0xd4c8ae:0x85918a));
        using var ink=new SolidBrush(Hex(0x302f29));
        using var inset=new Pen(Hex(0x574e41),4);
        using var rim=new Pen(Hex(0xd9cfb5),17);
        using var rule=new Pen(Hex(0x34332e),8);
        var map=Map.Value;
        float width=Math.Min(map.Width*.64f,map.Height*500f/701);
        float height=width*701/500;
        var source=new RectangleF((map.Width-width)*(ours ? .09f : .91f),
            (map.Height-height)*(ours ? .92f : .08f),width,height);
        g.DrawImage(map,new RectangleF(0,0,500,701),source,GraphicsUnit.Pixel);
        stock.Color=Color.FromArgb(ours?100:204,stock.Color);
        g.FillRectangle(stock,0,0,500,701);
        g.DrawPath(rim,edge);
        g.DrawRectangle(inset,12,12,476,677);
        g.DrawLine(rule,134,129,366,129);
        if(ours && BattleAppearance.Active?.HqPath is {} artwork)
        {
            using var image=new Bitmap(artwork);
            g.DrawImage(image,new Rectangle(16,136,468,468));
        }
        else if(ours)
        {
            g.DrawEllipse(rule,177,188,146,146);
            g.DrawEllipse(inset,209,220,82,82);
            g.TranslateTransform(250,261);
            for(int i=0;i<8;i++)
            {
                g.FillPolygon(ink,new Point[]{new(0,-109),new(-15,-15),new(0,0)});
                g.RotateTransform(45);
            }
            g.TranslateTransform(-250,-261);
        }
        else
        {
            g.FillPolygon(ink,new Point[]{new(155,233),new(195,192),new(305,192),new(345,233),new(345,286),new(155,286)});
            g.FillRectangle(Brushes.DarkGray,191,230,118,16);
            g.DrawLine(rule,138,302,362,302);
        }
        using var shield=new GraphicsPath();
        shield.AddLines(new Point[]{new(147,388),new(353,388),new(353,548)});
        shield.AddBezier(353,548,353,593,298,624,250,644);
        shield.AddBezier(250,644,202,624,147,593,147,548);
        shield.CloseFigure();
        using var enamel=new SolidBrush(Hex(hp<=5?0x832f24:0x30322c));
        g.FillPath(enamel,shield);
        g.DrawPath(rim,shield);
        g.Restore(saved);
    }

    private static Texture Plate(int width,int height,int top,int bottom,int trim)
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
        return BattleFiles.TextureOf(bmp);
    }
    private static Texture MakeCog()
    {
        using var bmp=new Bitmap(144,144);
        using var g=Graphics.FromImage(bmp);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TranslateTransform(72,72);
        using var rim=new Pen(Color.White,29);
        g.DrawEllipse(rim,-39,-39,78,78);
        for(int tooth=0;tooth<8;tooth++){
            g.FillRectangle(Brushes.White,-11,-66,22,23);
            g.RotateTransform(45);
        }
        return BattleFiles.TextureOf(bmp);
    }
    internal static readonly Texture Cog=MakeCog();
    // Bake directional teeth, the recessed edge and pencil ticks together.
    // The whole line slides as one sprite instead of hundreds of rectangles.
    private static Texture Seam(int direction)
    {
        using var bmp=new Bitmap(1640,48);
        using var g=Graphics.FromImage(bmp);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.ScaleTransform(2,2);
        using var ink=new SolidBrush(Color.FromArgb(220,17,18,15));
        using var edge=new Pen(Color.FromArgb(122,207,178,124),1);
        using var rule=new Pen(ink,2);
        if(direction>0){g.TranslateTransform(0,24);g.ScaleTransform(1,-1);}
        g.DrawLine(edge,2,14,818,14);
        g.DrawLine(rule,2,12,818,12);
        for(int x=18;x<820;x+=36)
        {
            if(direction!=0)
                g.FillPolygon(ink,new Point[]{new(x-12,12),new(x,2),new(x+12,12)});
            else g.DrawLine(edge,x,10,x,x%100==10?18:15);
        }
        return BattleFiles.TextureOf(bmp);
    }
    internal static readonly Texture NeutralLine=Seam(0),NorthLine=Seam(-1),SouthLine=Seam(1);

    internal static readonly Texture Forecast=Plate(180,117,0x323931,0x151b19,0x988567);
}
