using System.Drawing.Drawing2D;
using Kards.Ui.OrcxBridge;
using OpenEngine;
using OpenEngine.Core;
using OpenEngine.Modules;
using OpenEngine.Render;
using OpenEngine.Gpu;
using OpenEngine.Windows;

internal sealed class CollectionPrototype
{
    private readonly OrcxPoolCard[] all;
    private readonly IReadOnlyDictionary<string,string> art;
    private readonly Dictionary<string,Texture> textures=new();
    private readonly Dictionary<(string,int),Texture> labels=new();
    private readonly List<string> deck=new();
    private OrcxPoolCard[] filtered=[];
    private string query="",type="全部";
    private int page,hover=-1,selected;
    private float scale=1,ox,oy;

    private bool search;
    private static readonly Rgba Ink=new(15,25,27),Panel=new(29,43,43),Paper=new(235,229,206),Gold=new(239,180,75),Muted=new(153,177,172);
    private CollectionPrototype(OrcxV5ContentService service)
    {
        art=service.BuildArtMap();
        all=service.GetCardPool().OrderByDescending(c=>File.Exists(art.GetValueOrDefault(c.CardId)??CardFaces.FindArt(c.CardId))).ThenBy(c=>c.Cost).ThenBy(c=>c.Name).ToArray();
        Filter();
    }
    private void Filter()
    {
        filtered=all.Where(c=>(type=="全部" || (type=="单位"?c.Type=="unit":type=="指令"?c.Type=="order":c.Type=="counter")) &&
            (query.Length==0 || ($"{c.Name} {c.Text} {c.CardId}").Contains(query,StringComparison.OrdinalIgnoreCase))).ToArray();
        page=0;hover=-1;selected=0;
    }
    private Texture Face(OrcxPoolCard c)
    {
        if(textures.TryGetValue(c.CardId,out var cached))return cached;
        using var bmp=new Bitmap(240,338);
        using(var g=Graphics.FromImage(bmp))
        {
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.Clear(Color.FromArgb(201,194,167));
            using var band=new SolidBrush(Color.FromArgb(48,70,67));
            g.FillRectangle(band,5,5,230,43);
            var path=art.GetValueOrDefault(c.CardId)??(File.Exists(c.ArtFilePath)?c.ArtFilePath:CardFaces.FindArt(c.CardId));
            try{CardFaces.Picture(g,c.CardId,path,c.Name,c.Type,new Rectangle(6,52,228,191));}
            catch(Exception ex) when(ex is IOException or ArgumentException or OutOfMemoryException){CardFaces.Picture(g,c.CardId,null,c.Name,c.Type,new Rectangle(6,52,228,191));}
            using var f=new Font(BattleFiles.Bold,15,GraphicsUnit.Pixel);
            using var small=new Font(BattleFiles.Body,12,GraphicsUnit.Pixel);
            using var light=new SolidBrush(Color.Beige);
            using var dark=new SolidBrush(Color.FromArgb(35,45,43));
            g.DrawString(c.Cost.ToString(),f,light,8,11);
            g.DrawString(c.Name,f,light,new RectangleF(36,8,195,36));
            g.DrawString(c.Text,small,dark,new RectangleF(8,248,224,82));
        }
        if(textures.Count>=96)textures.Clear();
        return textures[c.CardId]=BattleFiles.TextureOf(bmp);
    }
    private void Draw(SpritePass s)
    {
        scale=Math.Min(s.Width/1280f,s.Height/720f);ox=(s.Width-1280*scale)/2;oy=(s.Height-720*scale)/2;
        void Rect(float x,float y,float w,float h,Rgba color)=>s.Draw(null,ox+(x+w/2)*scale,oy+(y+h/2)*scale,w*scale,h*scale,0,color);
        void Text(string text,float x,float y,int size,Rgba color)
        {
            var key=(text,size); if(!labels.TryGetValue(key,out var t)){if(labels.Count>300)labels.Clear();labels[key]=t=BattleFiles.Label(text,size,Paper);}
            s.Draw(t,ox+x*scale+t.Width*scale/2,oy+y*scale+t.Height*scale/2,t.Width*scale,t.Height*scale,0,color);
        }
        Rect(0,0,1280,720,Ink);Rect(35,68,1210,2,Muted);
        Text("OrC  /  KSD",36,22,25,Gold);Text("卡牌收藏   /   OpenEngine 验证",265,27,18,Paper);
        Rect(36,90,372,43,search?new(52,69,65):Panel);Text("搜索  "+query+(search?"｜":""),49,101,16,Paper);
        string[] tabs=["全部","单位","指令","反制"];
        for(int i=0;i<4;i++){Rect(424+i*92,90,82,43,type==tabs[i]?Gold:Panel);Text(tabs[i],440+i*92,101,16,type==tabs[i]?Ink:Paper);}
        Text($"{filtered.Length} 张   ·   第 {page+1} / {Math.Max(1,(filtered.Length+11)/12)} 页",36,145,16,Muted);
        Rect(925,88,320,580,Panel);Text("牌组预览",945,105,23,Paper);Text($"{deck.Count} 张",1168,111,17,Gold);
        for(int i=0;i<12;i++)
        {
            int index=page*12+i;if(index>=filtered.Length)break;
            int x=36+i%6*145,y=185+i/6*227;
            var c=filtered[index];
            Rect(x-3,y-3,132,190,index==hover?Gold:index==selected?Muted:Panel);
            s.Draw(Face(c),ox+(x+63)*scale,oy+(y+89)*scale,126*scale,178*scale);
        }
        Text("滚轮翻页   /   点击查看   /   双击加入牌组",36,650,15,Muted);
        if(filtered.Length>0)
        {
            var c=filtered[Math.Clamp(hover>=0?hover:selected,0,filtered.Length-1)];
            s.Draw(Face(c),ox+1085*scale,oy+290*scale,220*scale,310*scale);
            Text(c.Name,945,460,18,Gold);
            Text($"{c.Cost} K   {c.Faction}   {c.Origin}",945,493,14,Paper);
            Rect(945,538,280,48,Gold);Text("加入牌组  +",1020,550,17,Ink);
            Text("返回主菜单  ESC",945,617,15,Muted);
        }
    }
    private Point Local(Point p)=>new((int)((p.X-ox)/scale),(int)((p.Y-oy)/scale));
    private int CardAt(Point p){if(p.X<36||p.X>=906||p.Y<185||p.Y>=590)return -1;int col=(p.X-36)/145,row=(p.Y-185)/227;if(col>=6||row>=2||(p.X-36)%145>=126||(p.Y-185)%227>=178)return -1;int index=page*12+row*6+col;return index<filtered.Length?index:-1;}
    private void Click(Point p,int clicks)
    {
        p=Local(p);search=new Rectangle(36,90,372,43).Contains(p);
        if(p.Y>=90&&p.Y<133&&p.X>=424&&p.X<792){type=new[]{"全部","单位","指令","反制"}[(p.X-424)/92];Filter();return;}
        int i=CardAt(p);if(i>=0){selected=i;if(clicks>=2)deck.Add(filtered[i].CardId);return;}
        if(new Rectangle(945,538,280,48).Contains(p)&&filtered.Length>0)deck.Add(filtered[selected].CardId);
    }
    private void Move(Point p)=>hover=CardAt(Local(p));
    private void Wheel(int delta){page=Math.Clamp(page-Math.Sign(delta),0,Math.Max(0,(filtered.Length-1)/12));hover=-1;}
    internal static int Run(bool check)
    {
        var service=new OrcxV5ContentService(OrcxV5ContentService.ResolveBasePackRoot());
        var app=new CollectionPrototype(service);
        var engine=new Engine(AppContext.BaseDirectory,new Logger{DebugEnabled=false});
        foreach(var module in CoreModules.All().Where(m=>m.Id is not "core.presenter" and not "core.window"))engine.Modules.Discover(module);
        engine.Start();
        try
        {
            using var window=new GameWindow3D(engine,"OrC-KSD / 卡牌收藏技术验证",1280,720){CaptureMouseLookOnClick=false,MinimumSize=new Size(820,500)};
            window.SpriteDraw=app.Draw;
            window.MouseMove+=(_,e)=>app.Move(e.Location);
            window.MouseWheel+=(_,e)=>app.Wheel(e.Delta);
            window.MouseDown+=(_,e)=>{if(e.Button==MouseButtons.Left)app.Click(e.Location,e.Clicks);};
            window.KeyPress+=(_,e)=>{if(!app.search)return;if(e.KeyChar=='\b'){if(app.query.Length>0)app.query=app.query[..^1];}else if(!char.IsControl(e.KeyChar))app.query+=e.KeyChar;app.Filter();};
            window.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Escape){if(app.search)app.search=false;else window.Close();}};
            if(check)window.Shown+=async(_,_)=>{
                try
                {
                    await Task.Delay(1200);
                    if(app.filtered.Length<12)throw new Exception("卡池不足");
                    app.Click(new Point(36+10,185+10),2);
                    if(app.deck.Count!=1)throw new Exception("添加失败");
                    app.Wheel(-120);if(app.page!=1)throw new Exception("翻页失败");
                    app.query="swordfish";app.Filter();if(app.filtered.Length==0)throw new Exception("搜索失败");
                    app.query="";app.Filter();app.Move(new Point(50,200));
                    await Task.Delay(500);
                    if(!window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"collection-prototype.png")))throw new Exception("截图失败");
                    Console.WriteLine($"COLLECTION OK pool={app.all.Length} frame={window.FrameMs:F1}ms draws={window.LastVisible}");
                    Environment.ExitCode=0;
                }catch(Exception ex){Console.Error.WriteLine(ex);Environment.ExitCode=1;}finally{window.Close();}
            };
            Application.Run(window);return check?Environment.ExitCode:0;
        }
        finally{engine.Shutdown();}
    }
}
