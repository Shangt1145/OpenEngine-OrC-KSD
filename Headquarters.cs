using System.Drawing.Drawing2D;
using Kards.Ui.OrcxBridge;

internal class CommandPage : Form
{
    protected static readonly Color Night=Color.FromArgb(20,30,31), Slate=Color.FromArgb(37,52,52),
        Paper=Color.FromArgb(238,232,211), Amber=Color.FromArgb(246,184,77), Muted=Color.FromArgb(167,186,181);
    protected CommandPage(string title)
    {
        Text="OrC-KSD   /   "+title;
        StartPosition=FormStartPosition.CenterScreen;
        FormBorderStyle=FormBorderStyle.FixedSingle;
        MaximizeBox=false;
        DoubleBuffered=true;
        Font=new Font("Microsoft YaHei UI",10);
        BackColor=Night;
        ForeColor=Paper;
        AutoScaleMode=AutoScaleMode.None;
        ClientSize=new(1060,636);
        MaximumSize=Screen.FromPoint(Cursor.Position).WorkingArea.Size;
        AutoScroll=true;
        AutoScrollMinSize=ClientSize;
        LabelAt("OrC   /   KSD",34,14,220,40,16,Amber);
        LabelAt(title,231,16,370,38,11,Muted);
        LabelAt("",36,65,988,1,8,Paper).BackColor=Slate;
    }

    protected Label LabelAt(string value,int x,int y,int w,int h,float size,Color color)
    {
        var label=new Label{Text=value,Bounds=new(x,y,w,h),AutoEllipsis=true,UseMnemonic=false,
            ForeColor=color,BackColor=Color.Transparent,TextAlign=ContentAlignment.MiddleLeft,
            Font=new Font(Font.FontFamily,size,FontStyle.Bold)};
        Controls.Add(label);
        return label;
    }

    protected Button ActionAt(string value,int x,int y,int w,int h,Action click,bool primary=false)
    {
        var b=new Button{Text=value,Bounds=new(x,y,w,h),FlatStyle=FlatStyle.Flat,Cursor=Cursors.Hand,
            BackColor=primary?Amber:Slate,ForeColor=primary?Night:Paper,Font=new Font(Font,FontStyle.Bold)};
        b.FlatAppearance.BorderSize=0;
        b.FlatAppearance.MouseOverBackColor=primary?Color.FromArgb(255,205,110):Color.FromArgb(59,83,79);
        b.Click+=(_,_)=>click();
        Controls.Add(b);
        return b;
    }
}

internal sealed class Headquarters : CommandPage
{
    internal int SelectedDeck {get;private set;}
    private readonly OrcxV5ContentService service;
    private readonly Label inventory;
    private readonly Label selection;

    internal Headquarters(OrcxV5ContentService content,int index,bool check):base("指挥部")
    {
        service=content;
        SelectedDeck=index;
        var backdrop=new Bitmap(1060,636);
        using(var g=Graphics.FromImage(backdrop))
        {
            g.Clear(Night);
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            const string id="swordfish_mk_i";
            CardFaces.Picture(g,id,CardFaces.FindArt(id),"SWORDFISH","unit",new(302,90,722,392));
            using var shade=new LinearGradientBrush(new Rectangle(301,90,430,392),Night,Color.Transparent,0f);
            g.FillRectangle(shade,302,90,428,392);
            g.FillRectangle(Brushes.Goldenrod,36,127,45,4);
        }
        BackgroundImage=backdrop;
        Disposed+=(_,_)=>backdrop.Dispose();
        CancelButton=ActionAt("退出游戏",914,16,110,36,Close);
        LabelAt("单人模式   /   人机对战",36,144,340,34,11,Amber);
        LabelAt("部署部队",30,181,428,80,39,Paper);
        selection=LabelAt("",38,282,420,42,15,Paper);
        LabelAt("对手    AI 联合兵种",38,327,330,28,11,Muted);
        AcceptButton=ActionAt("选择牌组并出战     →",37,386,270,60,()=>DialogResult=DialogResult.OK,true);
        ActionAt("01     我的牌组",36,508,307,62,()=>Browse(true));
        ActionAt("02     卡牌收藏",358,508,326,62,()=>Browse(false));
        ActionAt("03     DIY 工坊    ↗",699,508,325,62,()=>Sortie.OpenStudio(this));
        inventory=LabelAt("",36,580,900,36,10,Muted);
        Activated+=(_,_)=>RefreshDecks();
        if(check) Shown+=(_,_)=>{
            RefreshDecks();
            EntryCheck.Capture(this,"home");
            using var library=new CardArchive(content,true);
            library.Shown+=(_,_)=>library.Check();
            library.ShowDialog(this);
            AcceptButton!.PerformClick();
        };
    }

    private void RefreshDecks()
    {
        var decks=service.ListV5Decks();
        if(SelectedDeck>=decks.Count+2) SelectedDeck=0;
        selection.Text=SelectedDeck switch{0=>"联合兵种",1=>"伏击与反制",_=>decks[SelectedDeck-2].Name};
        inventory.Text=$"2 副预设牌组     /     {decks.Count} 副自组牌组";
    }

    private void Browse(bool build)
    {
        if(!build && CollectionWebPrototype.Run(false,this)==0) return;
        using var archive=new CardArchive(service,build);
        if(archive.ShowDialog(this)!=DialogResult.OK) return;
        int index=service.ListV5Decks().ToList().FindIndex(d=>d.FilePath==archive.SavedPath);
        if(index<0) return;
        SelectedDeck=index+2;
        DialogResult=DialogResult.OK;
    }
}
