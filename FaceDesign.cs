using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Text.Json;
using Kards.Ui.OrcxBridge;

// A look belongs to a card ID, never to a rules instance or deck entry.
internal sealed record Figure(int X,int Y,int Size,int Color=-1)
{
    internal RectangleF Bounds=>new(X-Size*.65f,Y-Size*.5f,Size*1.3f,Size);
    internal bool Valid=>X is >=0 and <=500 && Y is >=0 and <=701 && Size is >=10 and <=160;
}
internal sealed record FaceLook(string Key,string Name,string Shape="standard",int Zoom=100,int X=0,int Y=0,Figure[]? Figures=null,
    string? FieldKey=null,Figure[]? FieldFigures=null)
{
    [System.Text.Json.Serialization.JsonIgnore] internal string? DirectoryPath { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] internal bool FieldSide { get; init; }
    internal FaceLook OnTable()=>Shape=="whole" && FieldKey!=null ?
        this with{Key=FieldKey,Figures=FieldFigures,FieldSide=true}:this;
    internal static Figure Default(int i,bool field=false)=>field ? i switch{
        1=>new(54,55,57),2=>new(101,607,56),3=>new(396,609,56),_=>new(41,51,54)
    }:i switch{
        0=>new(41,52,54),1=>new(73,68,21),2=>new(130,513,41),_=>new(370,512,41)};
    internal Figure At(int i)=>Figures?[i]??Default(i,FieldSide);
    internal FaceLook Place(int i,Figure f)
    {
        var layout=Enumerable.Range(0,4).Select(At).ToArray();layout[i]=f;
        return this with{Figures=layout};
    }
    public override string ToString()=>Name;
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool Cut=>Shape!="standard";
    internal void Picture(Graphics g,Image image,Rectangle box)
    {
        float k=Math.Max(box.Width/(float)image.Width,box.Height/(float)image.Height)*Zoom/100;
        float w=image.Width*k,h=image.Height*k;
        var state=g.Save();
        g.SetClip(box,CombineMode.Intersect);
        g.DrawImage(image,box.X+(box.Width-w)*(100-X)/200,box.Y+(box.Height-h)*(100-Y)/200,w,h);
        g.Restore(state);
    }
}

internal sealed record FaceAlbum(string? Selected,List<FaceLook> Items)
{
    internal static readonly string Root=Path.Combine(Environment.GetEnvironmentVariable("ORC_WORKSPACE_ROOT")
        ?? OrcxV5ContentService.AppDataWorkspaceRoot(),"face-art");
    private static IReadOnlyDictionary<string,string> sources=new Dictionary<string,string>();
    internal static string ProjectRoot(string tex)=>Path.Combine(tex,"face-art");
    internal static string Folder(string id,string? root=null)=>Path.Combine(root??Root,Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(id))));
    internal static string FileOf(string id,FaceLook item)=>Path.Combine(item.DirectoryPath??Folder(id),item.Key+".png");
    internal FaceLook? Current=>Items.FirstOrDefault(i=>i.Key==Selected);
    internal static Bitmap LoadImage(string id,FaceLook look)=>ReadBitmap(FileOf(id,look));
    internal static Bitmap ReadBitmap(string file)
    {
        // Project paths can exceed GDI+'s filename length limit.
        using var stream=File.OpenRead(file);
        using var image=Image.FromStream(stream);
        if((long)image.Width*image.Height>24000000)throw new InvalidDataException("图片超过 2400 万像素。");
        return new Bitmap(image);
    }
    internal static void Bind(OrcxV5ContentService service)
    {
        var map=new Dictionary<string,string>(StringComparer.Ordinal);
        if(service.ListProjects().Any(p=>p.Enabled && Directory.Exists(ProjectRoot(p.TexDir))) ||
            Directory.Exists(service.InstalledPacksDir)&&Directory.EnumerateDirectories(service.InstalledPacksDir)
                .Any(d=>Directory.Exists(ProjectRoot(Path.Combine(d,"tex")))))
        {
            foreach(var card in service.ListCards()){
                for(var d=Directory.GetParent(card.SourcePath);d!=null;d=d.Parent){
                    if(!File.Exists(Path.Combine(d.FullName,"project.orcdiy.json")) &&
                       !string.Equals(d.Parent?.FullName,service.InstalledPacksDir,StringComparison.OrdinalIgnoreCase))continue;
                    var root=ProjectRoot(Path.Combine(d.FullName,"tex"));
                    if(Exists(card.CardId,root))map[card.CardId]=root;
                    break;
                }
            }
        }
        sources=map;
    }
    internal static bool Exists(string id,string? root)=>File.Exists(Path.Combine(Folder(id,root),"album.json"));
    internal static bool HasSource(string id)=>sources.ContainsKey(id);
    internal static FaceAlbum Read(string id,string? projectRoot=null)
    {
        string? source=projectRoot;
        if(source==null&&!Exists(id,null))sources.TryGetValue(id,out source);
        var dir=Folder(id,source);
        var file=Path.Combine(dir,"album.json");
        if(!File.Exists(file))return new(null,[]);
        try
        {
            if(new FileInfo(file).Length>4194304)throw new InvalidDataException();
            var a=JsonSerializer.Deserialize<FaceAlbum>(File.ReadAllBytes(file));
            if(a?.Items==null)throw new InvalidDataException();
            bool Valid(string key)=>Guid.TryParseExact(key,"N",out _)&&File.Exists(Path.Combine(dir,key+".png"));
            static bool Positions(Figure[]? f)=>f==null||f.Length==4&&f.All(v=>v!=null&&v.Valid);
            var items=new List<FaceLook>();
            foreach(var i in a.Items){
                if(i==null||!Valid(i.Key)||string.IsNullOrWhiteSpace(i.Name)||
                    i.Shape is not ("standard" or "cut" or "whole")||!Positions(i.Figures)||
                    i.Zoom is <100 or >300||i.X is < -100 or >100||i.Y is < -100 or >100)continue;
                var item=i with{DirectoryPath=source==null?null:dir};
                if(i.FieldKey!=null&&(!Valid(i.FieldKey)||!Positions(i.FieldFigures)))
                    item=item with{FieldKey=null,FieldFigures=null};
                items.Add(item);
            }
            return a with{Items=items};
        }
        catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException or InvalidDataException)
        {System.Diagnostics.Trace.TraceWarning(e.Message);return new(null,[]);}
    }
    internal static FaceLook? Find(string id,string? root=null)=>Read(id,root).Current;
    internal void Save(string id,Dictionary<string,Bitmap> pending,string? root=null)
    {
        var dir=Folder(id,root);
        Directory.CreateDirectory(dir);
        var previous=Exists(id,root)?Read(id,root).Items:[];
        var keep=new HashSet<string>();
        foreach(var item in Items)
        foreach(var key in new[]{item.Key,item.FieldKey}.OfType<string>())
        {
            if(!Guid.TryParseExact(key,"N",out _))throw new InvalidDataException("无效异画标识");
            keep.Add(key);
            var dest=Path.Combine(dir,key+".png");
            if(File.Exists(dest))continue;
            var incoming=Path.Combine(dir,Path.GetRandomFileName());
            try{
                if(pending.TryGetValue(key,out var image)){
                    using var stream=File.Create(incoming);
                    image.Save(stream,System.Drawing.Imaging.ImageFormat.Png);
                }else File.Copy(Path.Combine(item.DirectoryPath??Folder(id),key+".png"),incoming);
                File.Move(incoming,dest);
            }
            finally{File.Delete(incoming);}
        }
        string path=Path.Combine(dir,"album.json"),tmp=Path.Combine(dir,Path.GetRandomFileName());
        try{File.WriteAllBytes(tmp,JsonSerializer.SerializeToUtf8Bytes(this));File.Move(tmp,path,true);}
        finally{File.Delete(tmp);}
        // Removed variants must not travel with the next project export.
        foreach(var key in previous.SelectMany(i=>new[]{i.Key,i.FieldKey}).OfType<string>().Distinct())
            if(!keep.Contains(key))File.Delete(Path.Combine(dir,key+".png"));
    }
}

internal sealed record FaceData(string Id,string Name,string Type,string Badge,string Cost,string Op,
    string Attack,string Health,string Keywords,string Text,string? Original=null,bool Baked=false)
{
    private static readonly List<PrivateFontCollection> fonts=new();
    private static FontFamily FontFile(string file)
    {
        var collection=new PrivateFontCollection();
        collection.AddFontFile(Path.Combine(AppContext.BaseDirectory,"Battle",file));
        fonts.Add(collection);
        return collection.Families[0];
    }
    internal static readonly FontFamily Title=FontFile("SourceHanSansCN-Bold.otf");
    internal static readonly FontFamily Body=FontFile("SourceHanSansCN-Normal.otf");
    internal static readonly FontFamily Digits=FontFile("Roboto-Black.ttf");
    internal static string Traits(IEnumerable<string> keys)=>string.Join(" · ",keys.Select(k=>k switch{
        "guard"=>"守护","heavyArmor1"=>"重甲 1","heavyArmor2"=>"重甲 2","heavyArmor3"=>"重甲 3",
        "blitz"=>"闪击","fury"=>"狂怒","ambush"=>"伏击","smokescreen"=>"烟幕","shock"=>"冲击",
        "mobilize"=>"动员","alpine"=>"山地","pincer"=>"钳击","covert"=>"隐蔽","intel"=>"情报",
        "intel1"=>"情报 1","intel2"=>"情报 2","intel3"=>"情报 3","salvage"=>"收缴","bond"=>"协力","noSuppress"=>"不可压制",_=>k}));
    internal static void Label(Graphics g,string text,RectangleF box,float size,Brush brush,bool wrap=false)
    {
        if(string.IsNullOrEmpty(text))return;
        if(!wrap){
            using var ink=new GraphicsPath();
            ink.AddString(text,Title,0,size,PointF.Empty,StringFormat.GenericTypographic);
            var bounds=ink.GetBounds();
            if(bounds.IsEmpty)return;
            float scale=Math.Min(1,Math.Min(box.Width/bounds.Width,box.Height/bounds.Height));
            using var align=new Matrix(scale,0,0,scale,box.X+box.Width/2-(bounds.X+bounds.Width/2)*scale,
                box.Y+box.Height/2-(bounds.Y+bounds.Height/2)*scale);
            ink.Transform(align);g.SmoothingMode=SmoothingMode.AntiAlias;g.FillPath(brush,ink);return;
        }
        using var f=new StringFormat(StringFormat.GenericTypographic){Alignment=StringAlignment.Center,
            LineAlignment=StringAlignment.Center,FormatFlags=wrap?0:StringFormatFlags.NoWrap};
        for(;size>=10;size--){
            using var font=new Font(wrap?Body:Title,size,FontStyle.Regular,GraphicsUnit.Pixel);
            var m=g.MeasureString(text,font,wrap?(int)box.Width:4096,f);
            if(size>10&&(m.Height>box.Height||m.Width>box.Width))continue;
            g.DrawString(text,font,brush,box,f);break;
        }
    }
    internal static void Number(Graphics g,string value,RectangleF box,Brush brush)
    {
        if(string.IsNullOrWhiteSpace(value))return;
        using var path=new GraphicsPath();
        path.AddString(value,Digits,0,100,PointF.Empty,StringFormat.GenericTypographic);
        var b=path.GetBounds();
        if(b.IsEmpty)return;
        float k=Math.Min(box.Width/b.Width,box.Height/b.Height);
        using var t=new Matrix(k,0,0,k,box.X+(box.Width-b.Width*k)/2-b.X*k,box.Y+(box.Height-b.Height*k)/2-b.Y*k);
        path.Transform(t);g.SmoothingMode=SmoothingMode.AntiAlias;g.FillPath(brush,path);
    }
    internal static void ShapeClip(Graphics g,FaceLook? look)
    {
        if(look?.Shape!="cut")return;
        using var contour=new GraphicsPath();
        contour.AddPolygon(new Point[]{new(0,0),new(435,0),new(500,66),new(500,387),new(470,422),
            new(500,460),new(500,635),new(420,701),new(80,701),new(0,635),new(0,460),new(30,422),new(0,387)});
        g.SetClip(contour,CombineMode.Intersect);
    }
    internal Bitmap Render(FaceLook? look,Image? pending=null)
    {
        var result=new Bitmap(500,701);
        using var g=Graphics.FromImage(result);
        Paint(g,look,pending);
        return result;
    }
    internal void Paint(Graphics g,FaceLook? look,Image? pending=null,bool ready=false,bool enemy=false,
        Action<Graphics,Rectangle>? original=null)
    {
        g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
        g.InterpolationMode=InterpolationMode.HighQualityBicubic;
        var saved=g.Save();
        ShapeClip(g,look);
        bool unit=Type=="unit";
        if(look?.Shape=="whole")
        {
            using var source=pending==null?FaceAlbum.LoadImage(Id,look):null;
            var art=pending??source!;
            float fit=Math.Min(500f/art.Width,701f/art.Height);
            float w=art.Width*fit,h=art.Height*fit;
            g.DrawImage(art,(500-w)/2,(701-h)/2,w,h);
            string[] values=[Cost,Op,Attack,Health];
            for(int i=look.FieldSide?1:0;i<(unit?4:1);i++){
                var f=look.At(i);
                using var brush=new SolidBrush(Color.FromArgb(f.Color));
                Number(g,values[i],f.Bounds,brush);
            }
            g.Restore(saved);
            return;
        }
        using var paper=new SolidBrush(Color.FromArgb(220,221,201));
        using var ink=new SolidBrush(Color.FromArgb(53,52,45));
        using var band=new SolidBrush(enemy?Color.FromArgb(103,79,59):Color.FromArgb(67,70,68));
        using var gold=new SolidBrush(Color.FromArgb(244,201,117));
        var box=unit?new Rectangle(12,98,476,430):new Rectangle(12,12,476,475);
        g.FillRectangle(band,9,10,480,580);
        if(look!=null){
            using var image=pending==null?FaceAlbum.LoadImage(Id,look):null;
            look.Picture(g,pending??image!,box);
        }else if(original!=null)original(g,box);
        else if(File.Exists(Original)){
            using var img=Image.FromFile(Original);
            if(Baked)g.DrawImage(img,box,img.Width*.027f,img.Height*.143f,img.Width*.946f,img.Height*.49f,GraphicsUnit.Pixel);
            else new FaceLook("","").Picture(g,img,box);
        }
        void Layer(string name){
            using var layer=Image.FromFile(Path.Combine(AppContext.BaseDirectory,"Astral",name+".png"));
            g.DrawImageUnscaled(layer,0,0);
        }
        Layer((unit?"unit":Type=="counter"?"counter":"order")+"-master");
        Label(g,Name,unit?new(99,15,385,75):new(24,502,452,55),unit?33:41,unit?paper:ink);
        bool many=Cost.Length>1;
        Number(g,Cost,unit?(many?new(15,34,52,38):new(19,24,44,56)):new(18,24,62,56),ready?gold:paper);
        if(unit){
            Layer("unit-"+(Badge is "fighter" or "artillery" or "tank" or "bomber" or "landship" or "cruiser" or "space-fighter"?Badge:"infantry"));
            Number(g,Attack,new(100,490,59,41),paper);
            Number(g,Health,new(342,493,56,41),paper);
            Number(g,"K",many?new(72,35,12,15):new(64,28,18,21),Brushes.DarkOrange);
            Number(g,Op,many?new(68,55,19,17):new(61,56,24,23),paper);
        }
        bool traits=!string.IsNullOrWhiteSpace(Keywords);
        if(traits)Label(g,Keywords,new(20,551,460,40),29,ink);
        Label(g,Text,traits?new(24,590,452,93):new(24,556,452,127),24,ink,true);
        g.Restore(saved);
    }
}
