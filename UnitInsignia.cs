using System.Drawing.Drawing2D;
using Orc.UI.Contracts;
using OpenEngine.Render;

internal sealed partial class DeploymentBoard
{
    // Only map presentation keys. The snapshot also contains internal engine tags.
    private sealed record Insignia(string Key,string Title,string Description,string? Spent=null);
    private static readonly Insignia[] marks=[
        new("guard","守护","保护相邻友方单位与总部"),
        new("smokescreen","烟幕","移动或攻击后解除"),
        new("heavyArmor3","重甲 3","受到攻击时减免 3 点伤害"),
        new("heavyArmor2","重甲 2","受到攻击时减免 2 点伤害"),
        new("heavyArmor1","重甲 1","受到攻击时减免 1 点伤害"),
        new("ambush","伏击","本回合首次受击时先反击","ambushSpent"),
        new("fury","狂怒","每回合可以攻击两次","furySpent"),
        new("blitz","闪击","部署当回合即可行动","blitzSpent"),
        new("shock","冲击","首次攻击不会遭到反击"),
        new("guarded","受守护","处于友方守护范围内"),
        new("alpine","山地","与其他山地单位联动"),
        new("mobilize","动员","回合初 +1/+1，受伤失去"),
        new("pincer","钳击","与配对单位共享钳击加成"),
        new("covert","隐蔽","敌方效果通常无法选中"),
        new("salvage","收缴","己方回合击杀获得 1/1 复制"),
        new("bond","协力","回合初无同阵营则总部受伤"),
        new("noSuppress","不可压制","免疫压制"),
        new("intel3","情报 3","打出时揭示 3 张敌方手牌"),
        new("intel2","情报 2","打出时揭示 2 张敌方手牌"),
        new("intel1","情报 1","打出时揭示 1 张敌方手牌"),
        new("intel","情报","打出时揭示敌方手牌")
    ];
    private readonly Dictionary<string,Texture> badges=new();
    private static bool Spent(UiCardView c,Insignia m)=>m.Spent!=null && c.Keywords.Contains(m.Spent);

    private void Badge(string key,int x,int y,float size,bool dim)
    {
        if(gpu==null)return;
        if(!badges.TryGetValue(key,out var icon))badges[key]=icon=MakeBadge(key);
        var p=ScreenPoint(x,y);
        gpu.Draw(icon,p.X,p.Y,size*scale,size*scale,0,dim?new Rgba(176,181,173,202):new Rgba(255,255,255));
    }

    private static bool HasInsignia(UiCardView card)
    {
        foreach(var m in marks)if(card.Keywords.Contains(m.Key))return true;
        return false;
    }

    private void Traits(UiCardView card,int x,int y)
    {
        if(card.Keywords.Count==0)return;
        Span<int> active=stackalloc int[5];
        int n=0;
        for(int i=0;i<marks.Length;i++){
            var m=marks[i];
            if(!card.Keywords.Contains(m.Key) || m.Key=="blitz" && Spent(card,m))continue;
            active[n++]=i;
            if(n==5)break;
        }
        // Leave the upper operation cost and the two lower stat plates clear.
        int step=n>=4?20:23;
        for(int i=0;i<Math.Min(n,4);i++){
            var m=marks[active[i]];
            bool more=n>4 && i==3;
            Badge(more?"more":m.Key,x+6,y+39+i*step,n>=4?22:26,!more&&Spent(card,m));
        }
    }

    private void TraitDetails(UiCardView card,int x,int y)
    {
        int count=0;
        foreach(var m in marks)if(card.Keywords.Contains(m.Key))count++;
        if(count==0)return;
        int step=Math.Min(56,670/count);
        y=Math.Min(y+8,698-step*count);
        Fill(new(x,y,236,count*step),new(26,29,26,255));
        Fill(new(x,y,2,count*step),Sand);
        foreach(var m in marks){
            if(!card.Keywords.Contains(m.Key))continue;
            bool spent=Spent(card,m);
            Badge(m.Key,x+24,y+step/2,32,spent);
            var title=m.Title+(spent?(m.Key=="blitz"?" · 已过期":" · 本回合已用"):"");
            Text(title,x+133,y+step/2-(step>=46?10:0),16,spent?new Rgba(178,177,158):Sand);
            if(step>=46)Text(m.Description,x+133,y+step/2+11,14,new(218,216,195));
            Fill(new(x+9,y+step-1,218,1),new(190,176,139,65));
            y+=step;
        }
    }

    private static Texture MakeBadge(string key)
    {
        using var bmp=RenderBadge(key);
        return BattleFiles.TextureOf(bmp);
    }

    internal static string MobileBadges()=>System.Text.Json.JsonSerializer.Serialize(marks.Select(m=>{
        using var image=RenderBadge(m.Key);
        using var bytes=new MemoryStream();
        image.Save(bytes,System.Drawing.Imaging.ImageFormat.Png);
        return new {key=m.Key,title=m.Title,description=m.Description,spent=m.Spent,src="data:image/png;base64,"+Convert.ToBase64String(bytes.ToArray())};
    }));

    private static Bitmap RenderBadge(string key)
    {
        var bmp=new Bitmap(96,96);
        using var g=Graphics.FromImage(bmp);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using var shield=new GraphicsPath();
        // Strong silhouettes at 20–26 px. Keep the level shield distinct from action tabs.
        if(key.StartsWith("heavyArmor",StringComparison.Ordinal) || key=="smokescreen"){
            shield.AddLine(9,7,87,7);
            shield.AddLine(87,7,87,47);
            shield.AddBezier(87,47,87,71,68,82,48,90);
            shield.AddBezier(48,90,28,82,9,71,9,47);
            shield.CloseFigure();
        }else if(key is "guard" or "guarded"){
            shield.AddPolygon(new Point[]{new(8,9),new(88,9),new(88,63),new(48,89),new(8,63)});
        }else if(key=="ambush") shield.AddEllipse(6,6,84,84);
        else shield.AddPolygon(new Point[]{new(6,8),new(90,8),new(90,66),new(69,86),new(6,86)});
        using var dark=new Pen(Color.FromArgb(222,26,24,19),11);
        using var edge=new Pen(Color.FromArgb(218,205,168),5);
        using var ground=new LinearGradientBrush(new Point(0,7),new Point(0,87),Color.FromArgb(58,63,56),Color.FromArgb(24,27,24));
        using var ink=new SolidBrush(Color.FromArgb(255,241,201));
        using var pen=new Pen(ink,8){LineJoin=LineJoin.Round};
        g.DrawPath(dark,shield);g.FillPath(ground,shield);g.DrawPath(edge,shield);
        void Stroke(params Point[] points)=>g.DrawLines(pen,points);
        void Solid(params Point[] points)=>g.FillPolygon(ink,points);
        void Cloud(int x,int y){
            g.FillEllipse(ink,x,y,19,16);g.FillEllipse(ink,x+9,y-6,20,22);g.FillEllipse(ink,x+22,y,18,16);
            g.FillRectangle(ink,x+8,y+6,23,10);
        }
        switch(key){
            case "guard":case "guarded":
                void Chevron(int top)=>Solid(new(18,top),new(48,top+17),new(78,top),new(78,top+13),new(48,top+31),new(18,top+13));
                Chevron(key=="guard"?19:31);
                if(key=="guard")Chevron(42);
                break;
            case "ambush":
                g.TranslateTransform(48,48);
                g.RotateTransform(-32);
                for(int i=-11;i<=11;i+=22){
                    Stroke(new(-28,i),new(28,i));
                    Stroke(new(i,-28),new(i,28));
                }
                break;
            case "smokescreen":Cloud(17,28);Cloud(37,53);break;
            case "fury":Solid(new(46,16),new(73,16),new(51,39),new(74,36),new(27,79),new(40,51),new(21,55));break;
            case "blitz":case "pincer":
                Stroke(new(24,22),new(43,44),new(24,66));
                if(key=="blitz")Stroke(new(49,22),new(68,44),new(49,66));
                else Stroke(new(72,22),new(53,44),new(72,66));break;
            case "alpine":Stroke(new(20,59),new(44,24),new(68,59),new(20,59));break;
            case "mobilize":Stroke(new(48,66),new(48,20));Stroke(new(25,44),new(48,21),new(71,44));break;
            case "covert":
                g.DrawArc(pen,20,25,56,32,0,180);
                for(int i=-1;i<=1;i++)Stroke(new(48+i*17,52),new(48+i*23,65));break;
            case "intel":
                Stroke(new(20,43),new(48,24),new(76,43),new(48,62),new(20,43));g.FillEllipse(ink,40,35,16,16);break;
            case "intel1":case "intel2":case "intel3":
                for(int i=0;i<key[^1]-'0';i++)g.FillRectangle(ink,24+i*17,40-i*10,12,20+i*10);break;
            case "bond":g.DrawEllipse(pen,22,29,31,31);g.DrawEllipse(pen,43,29,31,31);break;
            case "salvage":g.DrawArc(pen,28,24,40,40,180,280);Solid(new(18,34),new(38,34),new(28,52));break;
            case "noSuppress":g.DrawEllipse(pen,26,21,44,44);Stroke(new(28,63),new(68,23));break;
            case "shock":Solid(new(48,16),new(56,34),new(76,41),new(56,50),new(48,70),new(40,50),new(20,41),new(40,34));break;
            case "more":for(int i=0;i<3;i++)g.FillEllipse(ink,23+i*19,39,12,12);break;
            default:FaceData.Number(g,key[^1].ToString(),new(24,19,48,48),ink);break;
        }
        return bmp;
    }
}
