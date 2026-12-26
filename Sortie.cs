using Kards.Ui.OrcxBridge;
using System.Diagnostics;

internal sealed class Sortie : Form
{
    private static readonly Color Sand=Color.FromArgb(235,222,186), Gold=Color.FromArgb(242,185,83),
        Slate=Color.FromArgb(39,59,58), Night=Color.FromArgb(20,34,35);
    private readonly ListBox decks=new(){BorderStyle=BorderStyle.None,BackColor=Slate,ForeColor=Sand,
        DrawMode=DrawMode.OwnerDrawFixed,ItemHeight=48,IntegralHeight=false};
    private readonly List<(string Name,string[] Cards,bool Diy)> choices=new();
    private readonly Label count;
    internal bool IsDiy=>choices[Index].Diy;
    internal int Index=>decks.SelectedIndex;

    private Label Caption(string title,int x,int y,int w,int h,float size,Color color)
    {
        var label=new Label{Text=title,Bounds=new(x,y,w,h),Font=new("Microsoft YaHei UI",size,FontStyle.Bold),
            ForeColor=color,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};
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
        ClientSize=new(760,456);
        Caption("OrC   /   KSD       +       01",36,24,420,32,11,Gold);
        Caption(outcome??"选择出战牌组",34,60,690,65,26,Sand);
        Caption("",36,137,686,2,8,Gold).BackColor=Slate;
        count=Caption(detail??"",36,165,205,100,13,Sand);
        if(outcome!=null)
        {
            count.Width=670;
            ActionButton("退出",36,373,118,DialogResult.Cancel);
            ActionButton("返回作战室",358,373,165,DialogResult.Retry);
            ActionButton("再来一局",535,373,187,DialogResult.OK,true);
            return;
        }
        choices.Add(("联合兵种",Enumerable.Range(0,4).SelectMany(_=>CombinedCheck.Units).ToArray(),false));
        choices.Add(("伏击与反制",KeywordCheck.StandardDeck(),false));
        choices.AddRange(service.ListV5Decks().Select(d=>(d.Name,d.CardIds.ToArray(),true)));
        decks.Bounds=new(246,164,476,183);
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
            count.Text=$"{c.Cards.Length} 张卡牌\n{c.Cards.Distinct().Count()} 种卡牌";
        };
        decks.SelectedIndex=Math.Clamp(selected,0,choices.Count-1);
        Caption("对手   /   AI 联合兵种",36,288,210,34,10,Gold);
        ActionButton("DIY 工坊",36,373,165,DialogResult.None).Click+=(_,_)=>{
            try
            {
                var dir=new DirectoryInfo(AppContext.BaseDirectory);
                while(dir!=null && !Directory.Exists(Path.Combine(dir.FullName,"studio"))) dir=dir.Parent;
                var root=Path.Combine(dir?.FullName??AppContext.BaseDirectory,"studio");
                var exe=new[]{"OrC.Studio.exe",@"bin\Debug\net8.0-windows\OrC.Studio.exe"}.Select(n=>Path.Combine(root,n)).First(File.Exists);
                using var process=Process.Start(new ProcessStartInfo(exe){WorkingDirectory=Path.GetDirectoryName(exe)!});
            }
            catch(Exception ex){MessageBox.Show(this,"无法打开 DIY 工坊\n"+ex.Message);}
        };
        ActionButton("开始对战",535,373,187,DialogResult.OK,true);
    }

    internal OrcxMatchOptions SelectDeck(OrcxV5ContentService service)
    {
        var c=choices[Index];
        var root=c.Diy?service.BuildRuntimePack():OrcxV5ContentService.ResolveBasePackRoot();
        try {return Trial.Options(new(root,c.Cards,choices[0].Cards,0,4,false),service);}
        catch {if(c.Diy) service.CleanupRuntimePack(root);throw;}
    }
}
