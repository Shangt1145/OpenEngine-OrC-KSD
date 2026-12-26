using Kards.Ui.OrcxBridge;
using System.Drawing.Drawing2D;

internal sealed class CardArchive : CommandPage
{
    private readonly OrcxV5ContentService service;
    private readonly Dictionary<string,OrcxPoolCard> pool;
    private readonly IReadOnlyDictionary<string,string> art;
    private readonly List<string> cards=new();
    private readonly HashSet<string> illustrated=new();
    private readonly Label missing;
    private readonly List<string> rows=new();
    private IReadOnlyList<OrcxV5DeckInfo> decks=[];
    private readonly TextBox query=new(){PlaceholderText="搜索卡名、效果或 ID"},nameBox=new(){PlaceholderText="输入牌组名"};
    private readonly ComboBox kind=new(),source=new(),group=new(),cost=new(),faction=new();
    private readonly ListBox results=new(),roster=new();
    private readonly PictureBox picture=new();
    private readonly Label title,meta,summary,count;
    private readonly TextBox description=new();
    private readonly Button add,remove;
    private bool dirty,loading;
    private int loaded;
    internal string? SavedPath {get;private set;}
    private static string TypeName(string t)=>t switch{"order"=>"指令","counter"=>"反制",_=>"单位"};

    internal CardArchive(OrcxV5ContentService content,bool build):base(build?"我的牌组   /   编成":"卡牌图鉴")
    {
        service=content;
        pool=content.GetCardPool().ToDictionary(c=>c.CardId);
        art=content.BuildArtMap();
        foreach(var c in pool.Values)
            if(art.ContainsKey(c.CardId) || File.Exists(c.ArtFilePath)) illustrated.Add(c.CardId);
        var shared=Path.GetDirectoryName(CardFaces.FindArt("swordfish_mk_i"));
        if(Directory.Exists(shared))
            foreach(var png in Directory.EnumerateFiles(shared,"*.png")) illustrated.Add(Path.GetFileNameWithoutExtension(png));
        CancelButton=ActionAt("返回主页",914,16,110,36,Close);
        void Place(Control c,int x,int y,int w,int h)
        {
            c.Bounds=new(x,y,w,h);
            c.BackColor=Slate;c.ForeColor=Paper;
            if(c is ListBox list){list.IntegralHeight=false;list.BorderStyle=BorderStyle.None;list.Height=h;}
            if(c is TextBox text) text.BorderStyle=BorderStyle.FixedSingle;
            Controls.Add(c);
        }
        void Filter(ComboBox box,int x,int w,params string[] items)
        {
            Place(box,x,128,w,30);
            box.DropDownStyle=ComboBoxStyle.DropDownList;
            box.Items.AddRange(items);
            box.SelectedIndex=0;
            box.SelectedIndexChanged+=(_,_)=>Search();
        }
        Place(query,36,87,336,30);
        Filter(kind,36,100,"全部类型","单位","指令","反制");
        Filter(cost,143,102,"全部费用","0","1","2","3","4","5","6","7","8","9","10+");
        Filter(source,252,120,"全部来源","官方","自定义");
        Filter(faction,382,158,["全部阵营",..pool.Values.Select(c=>c.Faction).Where(f=>f.Length>0).Distinct().Order()]);
        ActionAt("清空筛选",382,84,158,32,()=>{
            query.Clear();kind.SelectedIndex=cost.SelectedIndex=source.SelectedIndex=faction.SelectedIndex=0;
        });
        count=LabelAt("",555,119,161,40,10,Muted);
        Place(results,36,174,336,425);
        results.DrawMode=DrawMode.OwnerDrawFixed;
        results.ItemHeight=42;
        results.DrawItem+=(_,e)=>{
            if(e.Index<0 || e.Index>=results.Items.Count) return;
            var c=(OrcxPoolCard)results.Items[e.Index];
            bool active=e.State.HasFlag(DrawItemState.Selected);
            using var bg=new SolidBrush(active?Amber:e.Index%2==0?Slate:Night);
            e.Graphics.FillRectangle(bg,e.Bounds);
            void Write(string t,int x,int width,Color color)=>TextRenderer.DrawText(e.Graphics,t,Font,
                new Rectangle(x,e.Bounds.Y,width,e.Bounds.Height),active?Night:color,
                TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
            Write($"{c.Cost} K",10,48,Amber);Write(c.Name,60,196,Paper);Write(TypeName(c.Type),263,55,Muted);
        };
        results.DisplayMember="Name";
        results.SelectedIndexChanged+=(_,_)=>Detail();
        results.DoubleClick+=(_,_)=>Change(1);
        Place(picture,391,174,306,184);
        missing=LabelAt("暂未收录插画",391,174,306,184,12,Muted);
        missing.TextAlign=ContentAlignment.MiddleCenter;
        missing.BackColor=Slate;
        missing.BringToFront();
        title=LabelAt("",391,365,315,42,15,Paper);
        meta=LabelAt("",391,407,318,56,10,Amber);
        Place(description,391,470,306,77);
        description.Multiline=true;description.Height=77;
        description.ReadOnly=true;description.ScrollBars=ScrollBars.Vertical;
        description.BackColor=Night;description.BorderStyle=BorderStyle.None;
        add=ActionAt("＋    加入牌组",391,557,306,42,()=>Change(1),true);
        LabelAt("牌组编成",726,81,250,38,15,Paper);
        Place(group,726,128,298,30);
        group.DropDownStyle=ComboBoxStyle.DropDownList;
        Place(nameBox,726,174,298,30);
        summary=LabelAt("",726,207,298,38,10,Amber);
        Place(roster,726,249,298,239);
        roster.HorizontalScrollbar=true;
        roster.SelectedIndexChanged+=(_,_)=>InspectRow();
        roster.DoubleClick+=(_,_)=>Change(-1);
        remove=ActionAt("移除一张",726,499,140,38,()=>Change(-1));
        ActionAt("保存牌组",876,499,148,38,()=>Save(false));
        ActionAt("保存并出战    →",726,557,298,42,()=>Save(true),true);
        query.TextChanged+=(_,_)=>Search();
        nameBox.TextChanged+=(_,_)=>{if(!loading) dirty=true;};
        group.SelectedIndexChanged+=(_,_)=>{
            if(loading) return;
            if(!Discard()){loading=true;group.SelectedIndex=loaded;loading=false;return;}
            LoadDeck(group.SelectedIndex);
        };
        FormClosing+=(_,e)=>e.Cancel=!Discard();
        Disposed+=(_,_)=>picture.Image?.Dispose();
        ordered=pool.Values.OrderByDescending(c=>illustrated.Contains(c.CardId)).ThenBy(c=>c.Cost).ThenBy(c=>c.Name).ToArray();
        RefreshDecks(null);
        Search();
        Shown+=(_,_)=>{if(build)group.Focus();else query.Focus();};
    }

    private bool Discard()=>!dirty || MessageBox.Show(this,"放弃未保存的牌组修改？","牌组编成",
        MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;

    private readonly OrcxPoolCard[] ordered;
    private void Search()
    {
        var term=query.Text.Trim();
        results.BeginUpdate();
        try
        {
            results.Items.Clear();
            foreach(var c in ordered)
            {
                if(kind.SelectedIndex>0 && TypeName(c.Type)!=kind.Text) continue;
                if(source.SelectedIndex>0 && (source.SelectedIndex==1)!=(c.Origin=="官方")) continue;
                if(cost.SelectedIndex>0 && Math.Min(c.Cost,10)!=cost.SelectedIndex-1) continue;
                if(faction.SelectedIndex>0 && c.Faction!=faction.Text) continue;
                if(term.Length>0 && !($"{c.Name} {c.Text} {c.CardId}").Contains(term,StringComparison.OrdinalIgnoreCase)) continue;
                results.Items.Add(c);
            }
            count.Text=$"匹配   {results.Items.Count} / {pool.Count}";
            if(results.Items.Count>0) results.SelectedIndex=0;
            else Detail();
        }
        finally {results.EndUpdate();}
    }

    private void Detail()
    {
        picture.Image?.Dispose();picture.Image=null;
        var card=results.SelectedItem as OrcxPoolCard;
        add.Enabled=card!=null;
        title.Text=card?.Name??"没有匹配的卡牌";
        meta.Text=description.Text="";
        missing.Visible=card==null;
        missing.Text=card==null?"试试其他关键词或筛选条件":"暂未收录插画";
        if(card==null) return;
        string stats=card.Attack==null?"":$"     攻 {card.Attack}   防 {card.Defense}";
        meta.Text=$"{card.Cost} K    {TypeName(card.Type)}{stats}\n{card.Faction}    /    {card.Origin}";
        description.Text=string.IsNullOrWhiteSpace(card.Text)?"无额外效果":card.Text;
        var image=new Bitmap(picture.Width,picture.Height);
        using var g=Graphics.FromImage(image);
        g.InterpolationMode=InterpolationMode.HighQualityBicubic;
        string path=art.GetValueOrDefault(card.CardId)??(File.Exists(card.ArtFilePath)?card.ArtFilePath:CardFaces.FindArt(card.CardId));
        var rect=new Rectangle(Point.Empty,image.Size);
        if(!File.Exists(path)){image.Dispose();missing.Visible=true;return;}
        try{CardFaces.Picture(g,card.CardId,path,card.Name,card.Type,rect);}
        catch(Exception ex) when(ex is ArgumentException or IOException or OutOfMemoryException)
        {image.Dispose();missing.Visible=true;return;}
        picture.Image=image;
    }

    private void RefreshDecks(string? path)
    {
        loading=true;
        decks=service.ListV5Decks();
        group.Items.Clear();
        group.Items.Add("＋   新建牌组");
        foreach(var deck in decks) group.Items.Add(deck.Name);
        int index=decks.ToList().FindIndex(d=>d.FilePath==path)+1;
        group.SelectedIndex=index;
        LoadDeck(index);
    }

    private void LoadDeck(int index)
    {
        loading=true;
        loaded=index;
        cards.Clear();
        if(index>0) cards.AddRange(decks[index-1].CardIds);
        nameBox.Text=index>0?decks[index-1].Name:"";
        UpdateList(null);
        dirty=loading=false;
    }

    private void InspectRow()
    {
        remove.Enabled=roster.SelectedIndex>=0;
        if(!remove.Enabled || loading) return;
        string id=rows[roster.SelectedIndex];
        if(!pool.TryGetValue(id,out var card)) return;
        if(!results.Items.Contains(card))
        {
            query.Clear();
            kind.SelectedIndex=source.SelectedIndex=cost.SelectedIndex=faction.SelectedIndex=0;
        }
        results.SelectedItem=card;
    }

    private void UpdateList(string? selected)
    {
        roster.Items.Clear();rows.Clear();
        foreach(var entry in cards.GroupBy(s=>s).OrderBy(g=>pool.GetValueOrDefault(g.Key)?.Cost))
        {
            rows.Add(entry.Key);
            var c=pool.GetValueOrDefault(entry.Key);
            roster.Items.Add($"  ×{entry.Count()}    {c?.Cost.ToString()??"?"} K    {c?.Name??entry.Key}");
        }
        summary.Text=$"{cards.Count} 张    /    {rows.Count} 种";
        roster.SelectedIndex=selected==null?-1:rows.IndexOf(selected);
        remove.Enabled=roster.SelectedIndex>=0;
    }

    private void Change(int delta)
    {
        string id;
        if(delta>0 && results.SelectedItem is OrcxPoolCard card){id=card.CardId;cards.Add(id);}
        else if(delta<0 && roster.SelectedIndex>=0){id=rows[roster.SelectedIndex];cards.Remove(id);}
        else return;
        dirty=true;
        UpdateList(id);
    }

    private void Save(bool launch)
    {
        try
        {
            if(!dirty && loaded>0 && File.Exists(decks[loaded-1].FilePath))
            {
                SavedPath=decks[loaded-1].FilePath;
                if(launch) DialogResult=DialogResult.OK;
                return;
            }
            var name=nameBox.Text.Trim();
            string file=new string(name.Select(c=>char.IsLetterOrDigit(c)||c is '_' or '-' or '.'?c:'_').ToArray()).Trim('.');
            if(file.Length==0 || cards.Count==0) throw new InvalidDataException("请输入牌组名称并加入至少一张卡牌。");
            if(File.Exists(Path.Combine(service.DecksDir,file+".json")) &&
                MessageBox.Show(this,"同名文件已存在，覆盖这副牌组？","保存牌组",MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
            SavedPath=service.SaveV5Deck(name,cards);
            dirty=false;
            RefreshDecks(SavedPath);
            summary.Text+="    已保存";
            if(launch) DialogResult=DialogResult.OK;
        }
        catch(Exception ex){MessageBox.Show(this,ex.Message,"保存失败");}
    }

    internal void Check()
    {
        query.Text="zz_entry_test";
        source.SelectedIndex=2;
        if(results.Items.Count!=1) throw new Exception("DIY search failed");
        nameBox.Text="验证牌组";
        add.PerformClick();add.PerformClick();remove.PerformClick();
        Save(false);
        if(loaded==0 || !cards.SequenceEqual(new[]{"zz_entry_test"})) throw new Exception("Deck round trip failed");
        source.SelectedIndex=0;query.Clear();
        query.Text="剑鱼";
        if(results.Items.Count==0 || picture.Image==null) throw new Exception("Official illustration missing");
        query.Clear();
        EntryCheck.Capture(this,"archive");
        service.DeleteV5Deck(SavedPath!);
        Console.WriteLine("ARCHIVE OK search, add, remove, save, reload");
        Close();
    }
}
