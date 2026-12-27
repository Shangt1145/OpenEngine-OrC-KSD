using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using OpenEngine.Render;
using Orc.UI.Contracts;

internal sealed class CardFaces
{
    private readonly Dictionary<(string Id,int? Cost,int? Attack,int? Health,string Side,bool Full,int? Op,bool Preview,bool Ready),Texture> cache = new();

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
        =>FaceData.Label(g,text,box,size,brush,wrap);

    private static void Picture(Graphics g,UiCardDefinition def,Rectangle box)
        => Picture(g,def.CardId,def.ArtPath,def.NameEn,def.CardType,box);

    internal static void Picture(Graphics g,string id,string? path,string name,string type,Rectangle box)
    {
        if (!File.Exists(path))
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
            if(type=="counter")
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
            DrawText(g,name,new(-214,56,428,53),27,Brushes.Wheat);
            g.Restore(state);
            return;
        }
        using var image=Image.FromFile(path);
        if(!string.Equals(path,FindArt(id),StringComparison.OrdinalIgnoreCase))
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

    private static void Number(Graphics g,string value,RectangleF box,Brush brush)=>FaceData.Number(g,value,box,brush);
    private readonly Dictionary<string,FaceLook?> looks=new();
    private FaceLook? Look(UiCardView card)
    {
        if(card.IsHq)return null;
        if(!looks.TryGetValue(card.CardId,out var look))looks[card.CardId]=look=FaceAlbum.Find(card.CardId);
        return look;
    }
    internal bool Irregular(UiCardView card)=>Look(card)?.Cut==true;

    private void Paint(Graphics g,UiCardView card,bool full,bool preview,bool ready)
    {
        var def=card.Definition;
        using var paper=new SolidBrush(Color.FromArgb(239,235,211));
        using var ink=new SolidBrush(Color.FromArgb(42,43,37));
        using var band=new SolidBrush(card.OwnerSide=="self" ? Color.FromArgb(67,70,68) : Color.FromArgb(103,79,59));
        var attack=$"{card.EffectiveAttack ?? def.BaseAttack}";
        using var estimate=new SolidBrush(Color.FromArgb(248,193,132));
        var hp=$"{card.Health ?? card.EffectiveDefense}";
        var op=$"{card.EffectiveOpCost ?? def.BaseOpCost}";
        using var available=new SolidBrush(Color.FromArgb(244,201,117));
        string badge=def.UnitType switch
        {
            "tank" or "artillery" or "fighter" or "bomber" => def.UnitType,
            _=>"infantry"
        };
        if (card.IsHq)
        {
            DeskPrint.Headquarters(g,card.OwnerSide=="self",card.Health??card.EffectiveDefense);
            DrawText(g,"指挥部",new(40,17,420,110),75,ink);
            Number(g,hp,new(165,446,170,117),preview ? estimate : paper);
            return;
        }

        var look=Look(card);
        if(!full)look=look?.OnTable();
        if(full||look?.Shape=="whole")
        {
            var data=new FaceData(def.CardId,def.Name,def.CardType,badge,$"{card.EffectiveCost??def.Cost}",
                op,attack,hp,FaceData.Traits(def.Keywords),def.Text??"");
            data.Paint(g,look,ready:ready,enemy:card.OwnerSide!="self",original:(ctx,box)=>Picture(ctx,def,box));
            return;
        }
        FaceData.ShapeClip(g,look);
        // The supplied field frame is flattened. Preserve the bezel and replace its sample values.
        using var field=Image.FromFile(Path.Combine(AppContext.BaseDirectory,"FieldFrame.png"));
        g.DrawImage(field,new Rectangle(0,0,500,701),6,10,500,701,GraphicsUnit.Pixel);
        // Reuse the empty strip of the operation badge and the original bevel.
        g.DrawImage(field,new Rectangle(16,19,77,73),23,30,10,72,GraphicsUnit.Pixel);
        g.FillRectangle(band,105,15,383,84);
        DrawText(g,def.Name,new(105,15,383,84),43,paper);
        Number(g,op,new(24,25,61,59),ready?available:paper);
        if(look==null)Picture(g,def,new Rectangle(12,108,476,496));
        else {
            using var image=FaceAlbum.LoadImage(card.CardId,look);
            look.Picture(g,image,new(12,108,476,496));
        }
        // Restore unprinted paper under the three transparent Astral emblems.
        g.DrawImage(field,new Rectangle(17,604,466,73),174,616,16,70,GraphicsUnit.Pixel);
        using var symbol=Layer("unit-"+badge);
        g.DrawImage(symbol,new Rectangle(29,537,144,141),79,466,102,90,GraphicsUnit.Pixel);
        g.DrawImage(symbol,new Rectangle(186,546,129,131),206,472,88,84,GraphicsUnit.Pixel);
        g.DrawImage(symbol,new Rectangle(331,543,130,135),328,472,84,84,GraphicsUnit.Pixel);
        Number(g,attack,new(57,577,87,59),paper);
        Number(g,hp,new(353,580,85,59),preview ? estimate : paper);
    }

    public Texture Get(UiCardView card,bool full,bool preview=false,bool ready=false)
    {
        var key=(card.CardId,card.EffectiveCost,card.EffectiveAttack,card.Health,card.OwnerSide,full,card.EffectiveOpCost,preview,ready);
        if (cache.TryGetValue(key,out var cached)) return cached;
        using var bitmap=new Bitmap(500,701,PixelFormat.Format32bppArgb);
        using (var g=Graphics.FromImage(bitmap))
        {
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            Paint(g,card,full,preview,ready);
        }
        if (cache.Count >= 48) cache.Remove(cache.Keys.First());
        return cache[key] = BattleFiles.TextureOf(bitmap);
    }
}
