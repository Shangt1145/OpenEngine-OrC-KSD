using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using OpenEngine.Render;
using Orc.UI.Contracts;

internal sealed class CardFaces
{
    private readonly Dictionary<(string Id,int? Cost,int? Attack,int? Health,string Side,bool Full,int? Op,bool Preview),Texture> cache = new();

    public static string FindArt(string id)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var file = Path.Combine(dir.FullName,"OrC-KSD.Godot","proto","art","kards",id+".png");
            if (File.Exists(file)) return file;
        }
        return "";
    }

    private static Image Layer(string name) =>
        Image.FromFile(Path.Combine(AppContext.BaseDirectory,"Astral",name+".png"));

    private static void DrawText(Graphics g,string text,RectangleF box,float size,Brush brush,bool wrap=false)
    {
        using var format = new StringFormat
        {
            Alignment=StringAlignment.Center, LineAlignment=StringAlignment.Center,
            FormatFlags=wrap ? 0 : StringFormatFlags.NoWrap
        };
        for (;size>=12;size-=1)
        {
            using var font=new Font("Microsoft YaHei",size,FontStyle.Bold,GraphicsUnit.Pixel);
            var measured=g.MeasureString(text,font,wrap ? (int)box.Width : 4096,format);
            if (size>12 && (measured.Height>box.Height || measured.Width>box.Width)) continue;
            g.DrawString(text,font,brush,box,format);
            return;
        }
    }

    private static void Picture(Graphics g,UiCardDefinition def,Rectangle box)
    {
        if (!File.Exists(def.ArtPath))
        {
            // Local schematic insert for a card with no illustration.
            var state=g.Save();
            g.SetClip(box);
            g.TranslateTransform(box.X+box.Width/2,box.Y+box.Height/2);
            using var background=new LinearGradientBrush(new Rectangle(-250,-260,500,520),
                Color.FromArgb(83,107,104),Color.FromArgb(33,48,52),50);
            g.FillRectangle(background,-250,-260,500,520);
            using var grid=new Pen(Color.FromArgb(38,221,223,187),2);
            for(int i=-250;i<=250;i+=50) { g.DrawLine(grid,i,-260,i,260);g.DrawLine(grid,-250,i,250,i); }
            using var pen=new Pen(Color.FromArgb(208,215,202,158),8);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            if(def.CardType=="counter")
            {
                for(int i=1;i<=3;i++) g.DrawEllipse(grid,-55*i,-55*i,110*i,110*i);
                g.DrawLine(pen,0,0,116,-116);
                g.DrawEllipse(pen,-13,-13,26,26);
                g.DrawEllipse(pen,-92,-56,16,16);
            }
            else
            {
                g.DrawRectangle(pen,-88,-75,176,106);
                g.DrawLine(pen,-88,-75,88,31);
                g.DrawLine(pen,88,-75,-88,31);
            }
            DrawText(g,def.NameEn,new(-214,56,428,53),27,Brushes.Wheat);
            g.Restore(state);
            return;
        }
        using var image=Image.FromFile(def.ArtPath);
        if(!string.Equals(def.ArtPath,FindArt(def.CardId),StringComparison.OrdinalIgnoreCase))
        {
            float factor=Math.Min((float)image.Width/box.Width,(float)image.Height/box.Height);
            float cw=box.Width*factor,ch=box.Height*factor;
            g.DrawImage(image,box,(image.Width-cw)/2,(image.Height-ch)/2,cw,ch,GraphicsUnit.Pixel);
            return;
        }
        float w=image.Width*.946f,h=image.Height*.49f;
        float crop=Math.Min(w,h*box.Width/box.Height);
        float height=crop*box.Height/box.Width;
        g.DrawImage(image,box,(image.Width-crop)/2,image.Height*.388f-height/2,crop,height,GraphicsUnit.Pixel);
    }

    // Fit the actual ink bounds, independent of font bearings and digit count.
    private static void Number(Graphics g,string value,RectangleF box,Brush brush)
    {
        if (string.IsNullOrEmpty(value)) return;
        using var path=new GraphicsPath();
        using var family=new FontFamily("Arial");
        path.AddString(value,family,(int)FontStyle.Bold,100,PointF.Empty,StringFormat.GenericTypographic);
        var b=path.GetBounds();
        float k=Math.Min(box.Width/b.Width,box.Height/b.Height);
        using var transform=new Matrix(k,0,0,k,box.X+(box.Width-b.Width*k)/2-b.X*k,
            box.Y+(box.Height-b.Height*k)/2-b.Y*k);
        path.Transform(transform);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.FillPath(brush,path);
    }

    private static void Paint(Graphics g,UiCardView card,bool full,bool preview)
    {
        var def=card.Definition;
        using var paper=new SolidBrush(Color.FromArgb(239,235,211));
        using var ink=new SolidBrush(Color.FromArgb(42,43,37));
        using var band=new SolidBrush(card.OwnerSide=="self" ? Color.FromArgb(57,80,77) : Color.FromArgb(126,60,46));
        var attack=$"{card.EffectiveAttack ?? def.BaseAttack}";
        using var estimate=new SolidBrush(Color.FromArgb(255,149,110));
        var hp=$"{card.Health ?? card.EffectiveDefense}";
        var op=$"{card.EffectiveOpCost ?? def.BaseOpCost}";
        var unit=def.CardType=="unit";
        string badge=def.UnitType switch
        {
            "tank" or "artillery" or "fighter" or "bomber" => def.UnitType,
            _=>"infantry"
        };
        if (card.IsHq)
        {
            g.Clear(paper.Color);
            g.FillRectangle(band,10,10,480,110);
            DrawText(g,"指挥部",new(0,10,500,110),68,paper);
            using var map=Image.FromFile(BattleArt.Map);
            g.DrawImage(map,10,120,480,570);
            g.FillEllipse(paper,125,380,250,250);
            g.DrawEllipse(Pens.Black,136,391,228,228);
            DrawText(g,hp,new(0,370,500,300),182,preview ? band : ink);
            return;
        }

        if (full)
        {
            var kind=unit ? "unit" : def.CardType=="counter" ? "counter" : "order";
            using var frame=Layer(kind+"-master");
            g.FillRectangle(band,9,10,480,580);
            Picture(g,def,new Rectangle(12,98,476,430));
            g.DrawImageUnscaled(frame,0,0);
            DrawText(g,def.Name,new(99,13,385,76),38,paper);
            var cost = $"{card.EffectiveCost ?? def.Cost}";
            Number(g,cost,unit ? new(16,24,45,54) : new(20,24,62,54),paper);
            if (unit)
            {
                using var icon=Layer("unit-"+badge);
                g.DrawImageUnscaled(icon,0,0);
                Number(g,attack,new(100,493,59,40),paper);
                Number(g,hp,new(342,492,56,40),paper);
                using var kredit = new SolidBrush(Color.FromArgb(236,150,42));
                DrawText(g,"K",new(59,16,30,37),27,kredit);
                Number(g,op,new(64,57,20,21),paper);
            }
            var rules=def.Text;
            var traits=string.Join(" · ",def.Keywords.Select(key=>key switch {
                "ambush"=>"伏击","guard"=>"守护","smokescreen"=>"烟幕","blitz"=>"闪击","fury"=>"狂怒",
                "heavyArmor1"=>"重甲 1","heavyArmor2"=>"重甲 2","heavyArmor3"=>"重甲 3",_=>key }));
            if(traits.Length>0) rules=string.IsNullOrWhiteSpace(rules)?traits:traits+"\n"+rules;
            DrawText(g,rules,new(21,562,458,119),30,ink,rules.Length>19 || rules.Contains('\n'));
            return;
        }

        // The supplied field frame is flattened. Preserve the bezel and replace its sample values.
        using var field=Image.FromFile(Path.Combine(AppContext.BaseDirectory,"FieldFrame.png"));
        g.DrawImage(field,new Rectangle(0,0,500,701),6,10,500,701,GraphicsUnit.Pixel);
        // Reuse the empty strip of the operation badge and the original bevel.
        g.DrawImage(field,new Rectangle(16,19,77,73),23,30,10,72,GraphicsUnit.Pixel);
        g.FillRectangle(band,105,15,383,84);
        DrawText(g,def.Name,new(110,15,373,84),43,paper);
        Number(g,op,new(24,27,61,59),paper);
        Picture(g,def,new Rectangle(12,108,476,496));
        // Restore unprinted paper under the three transparent Astral emblems.
        g.DrawImage(field,new Rectangle(17,604,466,73),174,616,16,70,GraphicsUnit.Pixel);
        using var symbol=Layer("unit-"+badge);
        g.DrawImage(symbol,new Rectangle(29,537,144,141),79,466,102,90,GraphicsUnit.Pixel);
        g.DrawImage(symbol,new Rectangle(186,546,129,131),206,472,88,84,GraphicsUnit.Pixel);
        g.DrawImage(symbol,new Rectangle(331,543,130,135),328,472,84,84,GraphicsUnit.Pixel);
        Number(g,attack,new(57,580,87,59),paper);
        Number(g,hp,new(353,579,85,59),preview ? estimate : paper);
    }

    public Texture Get(UiCardView card,bool full,bool preview=false)
    {
        var key=(card.CardId,card.EffectiveCost,card.EffectiveAttack,card.Health,card.OwnerSide,full,card.EffectiveOpCost,preview);
        if (cache.TryGetValue(key,out var cached)) return cached;
        using var bitmap=new Bitmap(500,701,PixelFormat.Format32bppArgb);
        using (var g=Graphics.FromImage(bitmap))
        {
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            Paint(g,card,full,preview);
        }
        var data = bitmap.LockBits(new Rectangle(0,0,500,701),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
        var pixels = new byte[500*701*4];
        try { Marshal.Copy(data.Scan0,pixels,0,pixels.Length); }
        finally { bitmap.UnlockBits(data); }
        for (int i=0;i<pixels.Length;i+=4) (pixels[i],pixels[i+2])=(pixels[i+2],pixels[i]);
        if (cache.Count >= 48) cache.Clear();
        return cache[key] = new Texture(500,701,pixels);
    }
}


