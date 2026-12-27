using Kards.Ui.OrcxBridge;
using System.Diagnostics;

internal sealed class Sortie : Form
{
    private static readonly Color Sand=Color.FromArgb(235,222,186), Gold=Color.FromArgb(242,185,83),
        Slate=Color.FromArgb(39,59,58), Night=Color.FromArgb(20,34,35);
    private readonly ListBox decks=new(){BorderStyle=BorderStyle.None,BackColor=Slate,ForeColor=Sand,
        DrawMode=DrawMode.OwnerDrawFixed,ItemHeight=54,IntegralHeight=false};
    private readonly List<(string Name,string[] Cards,bool Diy)> choices=new();
    private readonly Label count;
    internal bool IsDiy=>choices[Index].Diy;
    internal int Index=>decks.SelectedIndex;

    private Label Caption(string title,int x,int y,int w,int h,float size,Color color)
    {
        var label=new Label{Text=title,Bounds=new(x,y,w,h),Font=new("Microsoft YaHei UI",size,FontStyle.Bold),
            BackColor=Color.Transparent,ForeColor=color,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};
        Controls.Add(label);
        return label;
    }
    private Button ActionButton(string title,int x,int y,int w,DialogResult result,bool main=false)
    {
        var button=new Button{Text=title,Bounds=new(x,y,w,46),FlatStyle=FlatStyle.Flat,
            DialogResult=result,BackColor=main?Gold:Slate,ForeColor=main?Night:Sand,Font=new("Microsoft YaHei UI",11,FontStyle.Bold)};
        button.FlatAppearance.BorderSize=0;
        Controls.Add(button);
        if(main) AcceptButton=button;
        return button;
    }

    internal Sortie(OrcxV5ContentService service,int selected=0,string? outcome=null,string? detail=null)
    {
        Text="OrC-KSD  /  作战室";
        BackColor=Night;
        StartPosition=FormStartPosition.CenterScreen;
        FormBorderStyle=FormBorderStyle.FixedDialog;
        MaximizeBox=false;
        AutoScaleMode=AutoScaleMode.Dpi;
        DoubleBuffered=true;
        ClientSize=new(942,556);
        var atlas=new Bitmap(942,556);
        using(var g=Graphics.FromImage(atlas))
        using(var map=Image.FromFile(BattleArt.Map))
        using(var wash=new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0,0,942,556),
            Color.FromArgb(244,Night),Color.FromArgb(outcome==null?207:135,Night),15f))
        {
            g.DrawImage(map,0,-315,942,1256);
            g.FillRectangle(wash,0,0,942,556);
            using var line=new Pen(Color.FromArgb(34,Sand));
            for(int x=0;x<942;x+=46) g.DrawLine(line,x,0,x,556);
            for(int y=0;y<556;y+=46) g.DrawLine(line,0,y,942,y);
            using var stripe=new SolidBrush(Gold);
            g.FillRectangle(stripe,42,38,5,74);
            if(outcome!=null)
            {
                g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using var compass=new Pen(Color.FromArgb(145,Sand),2);
                foreach(int r in new[]{52,118,131}) g.DrawEllipse(compass,709-r,249-r,2*r,2*r);
                g.DrawLine(compass,548,249,870,249);
                g.DrawLine(compass,709,88,709,410);
                g.FillPolygon(stripe,new Point[]{new(709,156),new(741,284),new(709,259),new(677,284)});
            }
        }
        BackgroundImage=atlas;
        BackgroundImageLayout=ImageLayout.Stretch;
        Disposed+=(_,_)=>atlas.Dispose();
        Caption(outcome==null?"OrC   /   KSD      ·      作战室":"OrC   /   KSD      ·      战后报告",62,30,520,34,11,Gold);
        Caption(outcome??"选择出战牌组",58,60,690,58,26,Sand);
        Caption("",42,456,858,1,8,Gold).BackColor=Sand;
        count=Caption(detail??"",outcome==null?485:42,outcome==null?137:195,450,40,13,Sand);
        if(outcome!=null)
        {
            Caption("行动结束",42,154,380,35,11,Gold);
            ActionButton("退出",42,480,118,DialogResult.Cancel);
            ActionButton("返回作战室",536,480,165,DialogResult.Retry);
            ActionButton("再来一局",713,480,187,DialogResult.OK,true);
            return;
        }
        var pool=service.GetCardPool().ToDictionary(c=>c.CardId);
        var roster=new ListBox{Bounds=new(488,185,412,246),BorderStyle=BorderStyle.None,
            IntegralHeight=false,BackColor=Night,ForeColor=Sand,Font=new("Microsoft YaHei UI",11)};
        Controls.Add(roster);
        Caption("我的牌组",42,137,290,40,13,Sand);
        Caption("对手    /    AI 联合兵种",674,71,230,36,12,Gold);
        choices.Add(("联合兵种",Enumerable.Range(0,4).SelectMany(_=>CombinedCheck.Units).ToArray(),false));
        choices.Add(("伏击与反制",KeywordCheck.StandardDeck(),false));
        choices.AddRange(service.ListV5Decks().Select(d=>(d.Name,d.CardIds.ToArray(),true)));
        decks.Bounds=new(42,185,412,246);
        decks.DrawItem+=(_,e)=>{
            if(e.Index<0) return;
            var choice=choices[e.Index];
            bool active=e.State.HasFlag(DrawItemState.Selected);
            using var brush=new SolidBrush(active?Gold:Slate);
            e.Graphics.FillRectangle(brush,e.Bounds);
            TextRenderer.DrawText(e.Graphics,(choice.Diy?"DIY    ":"预设    ")+choice.Name,Font,
                Rectangle.Inflate(e.Bounds,-15,0),active?Night:Sand,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
        };
        Font=new("Microsoft YaHei UI",11);
        Controls.Add(decks);
        foreach(var c in choices) decks.Items.Add(c.Name);
        decks.SelectedIndexChanged+=(_,_)=>{
            var c=choices[Index];
            count.Text=$"编成    /    {c.Cards.Length} 张    ·    {c.Cards.Distinct().Count()} 种";
            roster.Items.Clear();
            foreach(var group in c.Cards.GroupBy(id=>id).OrderBy(g=>pool.GetValueOrDefault(g.Key)?.Cost))
            {
                var info=pool.GetValueOrDefault(group.Key);
                roster.Items.Add($"   {info?.Cost.ToString()??"?"} K      ×{group.Count()}      {info?.Name??group.Key}");
            }
        };
        decks.SelectedIndex=Math.Clamp(selected,0,choices.Count-1);

        ActionButton("DIY 工坊",42,480,165,DialogResult.None).Click+=(_,_)=>OpenStudio(this);
        ActionButton("返回主页",535,480,158,DialogResult.Cancel);
        ActionButton("开始对战",713,480,187,DialogResult.OK,true);
    }

    private static Process? studioProcess;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);

    internal static void OpenStudio(Form owner, string? file = null, string? project = null)
    {
            try
            {
                // 指定了要打开的卡牌/工程时总是新开一个带参数的 Studio 实例（单实例只能聚焦，无法切文件）
                if (string.IsNullOrWhiteSpace(file) && string.IsNullOrWhiteSpace(project) && studioProcess is { HasExited: false })
                {
                    studioProcess.Refresh();
                    var handle = studioProcess.MainWindowHandle;
                    if (handle != IntPtr.Zero)
                    {
                        if (IsIconic(handle)) ShowWindow(handle, 9);
                        SetForegroundWindow(handle);
                    }
                    return;
                }
                studioProcess?.Dispose();
                studioProcess = null;
                var dir=new DirectoryInfo(AppContext.BaseDirectory);
                while(dir!=null && !Directory.Exists(Path.Combine(dir.FullName,"studio"))) dir=dir.Parent;
                var root=Path.Combine(dir?.FullName??AppContext.BaseDirectory,"studio");
                var exe=new[]{"OrC.Studio.exe",@"bin\Debug\net8.0-windows\OrC.Studio.exe"}.Select(n=>Path.Combine(root,n)).First(File.Exists);
                var psi=new ProcessStartInfo(exe){WorkingDirectory=Path.GetDirectoryName(exe)!};
                if(!string.IsNullOrWhiteSpace(project)){psi.ArgumentList.Add("--project");psi.ArgumentList.Add(project!);}
                if(!string.IsNullOrWhiteSpace(file)){psi.ArgumentList.Add("--file");psi.ArgumentList.Add(file!);}
                var started=Process.Start(psi);
                if(string.IsNullOrWhiteSpace(file) && string.IsNullOrWhiteSpace(project)) studioProcess=started;
                else started?.Dispose();
            }
            catch(Exception ex){MessageBox.Show(owner,"无法打开 DIY 工坊\n"+ex.Message);}
    }

    internal OrcxMatchOptions SelectDeck(OrcxV5ContentService service)
    {
        var c=choices[Index];
        var opponent=service.ResolveActiveAiDeckCardIds(choices[0].Cards).ToArray();
        var root=c.Diy?service.BuildRuntimePack():OrcxV5ContentService.ResolveBasePackRoot();
        try {return Trial.Options(new(root,c.Cards,opponent,0,4,false),service);}
        catch {if(c.Diy) service.CleanupRuntimePack(root);throw;}
    }
}
