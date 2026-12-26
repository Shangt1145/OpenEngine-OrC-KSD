using Kards.Ui.OrcxBridge;
using Kards.Ui.Contracts;
using Orc.UI.Contracts;
using OpenEngine.Render;

internal static class BattleArt
{
    public static string Map=>Path.Combine(AppContext.BaseDirectory,"Battle","hq-map-v2.png");
    public static readonly Texture Back=PngDecoder.Decode(Path.Combine(AppContext.BaseDirectory,"Battle","card-back-v2.png"));
}

internal sealed partial class DeploymentBoard
{
    private readonly List<(string Line,UiCardView? Card)> journal=new();
    private int panel,page;
    internal bool LogOpen=>panel==1;
    internal bool ConfirmingConcede=>panel==3;
    private static readonly Rectangle Diary=new(30,119,36,30), MenuButton=new(1210,10,45,45),
        Confirm=new(1040,125,210,40), Older=new(42,527,135,36), Newer=new(191,527,135,36);

    private void Remember(OrcxCue c,UiMatchView after)
    {
        var verb=c.Kind switch {
            "deploy"=>"部署","move"=>"移动","attack"=>"攻击","retaliation"=>"反击",
            "death"=>"阵亡","order.played"=>"指令","countermeasure.triggered"=>"反制",
            "order.countered"=>"被反制","ambush"=>"伏击",_=>null};
        if(verb==null) return;
        var id=c.Kind is "attack" or "retaliation" or "ambush"?c.Source:c.Target;
        var card=slots.FirstOrDefault(s=>s.Card.Uid==id).Card ??
            after.EnemyLine.Concat(after.SelfLine).FirstOrDefault(s=>s.Uid==id) ?? c.Card;
        var name=card?.Definition.Name??"";
        if(name.Length>12) name=name[..11]+"…";
        journal.Add(($"{after.Turn:00}   {verb}   {name}",card));
    }

    private void Outline(Rectangle r,Rgba color)
    {
        Fill(new(r.X,r.Y,r.Width,2),color);
        Fill(new(r.X,r.Bottom-2,r.Width,2),color);
        Fill(new(r.X,r.Y,2,r.Height),color);
        Fill(new(r.Right-2,r.Y,2,r.Height),color);
    }

    private void Credits(string current,string maximum,int y,string side)
    {
        var amber=new Rgba(233,158,43);
        Text(current,88,y+38,59,amber);
        Text("K",132,y+24,21,amber);
        Fill(new(66,y+73,45,2),Paper);
        Text(maximum,89,y+89,20,Paper);
        Text(side,165,y+47,17,Paper);
    }

    private void Desk(UiMatchView v)
    {
        int count=v.EnemyHandCount.GetValueOrDefault();
        for(int i=0;i<count;i++)
        {
            float d=i-(count-1)*.5f;
            gpu?.Draw(BattleArt.Back,origin.X+(640+d*Math.Min(68,580/Math.Max(count,1)))*scale,
                origin.Y-(28+Math.Abs(d)*3)*scale,110*scale,154*scale,3.14159f-d*.045f);
        }
        if(v.SelfDeckCount>0)
            for(int i=0;i<4;i++)
                gpu?.Draw(BattleArt.Back,origin.X+(1205+i*2)*scale,origin.Y+(701-i*2)*scale,110*scale,154*scale,.70f);
        Text($"{v.SelfDeckCount}",1254,668,17,Paper);
        bool ours=v.SelfLine.Any(c=>c.Zone=="frontline");
        if(ours || v.EnemyLine.Any(c=>c.Zone=="frontline"))
        {
            int y=ours?248:426;
            var seam=new Rgba(23,27,22);
            Fill(new(260,y,760,3),seam);
            for(int x=274;x<1014;x+=35)
                for(int j=0;j<10;j++) Fill(new(x-10+j,y+(ours?-j:j),20-2*j,1),seam);
        }
        if(held!=null && (fromHand || CanAdvance(held.Uid)))
        {
            var r=new Rectangle(260,fromHand?442:266,760,150);
            Fill(r,new(194,171,97,16));
            Outline(r,new(194,171,97,168));
            Text(fromHand?"在这里部署":"进入前线",318,r.Y+20,14,Paper);
        }
        Text($"回合  {v.Turn}",1143,33,16,Paper);
        foreach(var r in new[]{Diary,MenuButton})
            for(int i=-1;i<=1;i++) Fill(new(r.X+r.Width/2-12,r.Y+r.Height/2+i*7,24,3),r.Contains(Pointer)?Gold:Paper);
        int top=226;
        foreach(var entry in journal.AsEnumerable().Reverse().Where(e=>e.Card!=null).Take(3))
        {
            Card(entry.Card!,31,top,false,0,false,.55f);
            top+=89;
        }
    }

    private bool PanelPress(out UiCommand? command)
    {
        command=null;
        if(Diary.Contains(Pointer)) {panel=panel==1?0:1;page=0;}
        else if(MenuButton.Contains(Pointer)) panel=panel>=2?0:2;
        else if(panel==0) return false;
        else if(panel==1 && Older.Contains(Pointer)) page=Math.Min(page+1,Math.Max(0,(journal.Count-1)/10));
        else if(panel==1 && Newer.Contains(Pointer)) page=Math.Max(0,page-1);
        else if(panel==2 && Confirm.Contains(Pointer)) panel=3;
        else
        {
            if(panel==3 && Confirm.Contains(Pointer)) command=new Concede();
            panel=0;
        }
        return true;
    }

    private void Panels()
    {
        if(panel==1)
        {
            Fill(new(25,163,324,420),Ink);
            Text($"行动记录    /    {page+1}",186,190,19,Gold);
            if(journal.Count==0) Text("尚无行动",186,340,16,Paper);
            int y=228;
            foreach(var entry in journal.AsEnumerable().Reverse().Skip(page*10).Take(10))
            {
                Text(entry.Line,186,y,15,Paper);
                y+=29;
            }
            Outline(Older,Paper); Outline(Newer,Paper);
            Text("更早",109,545,16,Paper); Text("更新",258,545,16,Paper);
        }
        else if(panel>=2)
        {
            Fill(new(1025,65,240,117),Ink);
            Text(panel==2?"点击空白处继续":"确认结束本局？",1145,95,16,Paper);
            Outline(Confirm,Gold);
            Text(panel==2?"认输":"确认认输",1145,145,17,Gold);
        }
    }
}
