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
    private static readonly Rectangle Diary=new(23,115,92,36), MenuButton=new(1210,10,45,45),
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

    private readonly (int? Value,int Old,double At)[] counters=new (int?,int,double)[2];
    private void Credits(int current,int maximum,int y,string side,int reserved)
    {
        int remaining=current-reserved;
        var tint=reserved<0?Mint:remaining>0?Gold:Paper;
        Plate(DeskPrint.Meter,new(-6,y+11,173,84));
        Fill(new(0,y+22,4,60),y==0?Danger:Mint);
        ref var counter=ref counters[y==0?0:1];
        if(counter.Value!=remaining)counter=(remaining,counter.Value??remaining,Now);
        float t=counter.Old==remaining?1:Smooth(Progress(Now-counter.At,.16));
        int sign=remaining>=counter.Old?1:-1;
        if(t<1)Text($"{counter.Old}",56,y+48-(int)(23*t)*sign,48,tint,1-t);
        if(t>0)Text($"{remaining}",56,y+48+(int)(23*(1-t))*sign,48,tint,t);
        Text("K",98,y+35,21,Gold);
        Text(side,138,y+35,17,Paper);
        Text($"/ {maximum}",120,y+60,18,Paper);
        int slots=Math.Clamp(maximum,1,20);
        for(int i=0;i<slots;i++)
        {
            int x=23+i*134/slots;
            int width=Math.Max(2,134/slots-3);
            bool spend=i>=remaining && i<current;
            Fill(new(x,y+78,width,5),spend?Danger:i<remaining?(i>=current?Mint:Gold):new(120,112,93,166));
        }
    }

    private bool endPressed;
    private float buttonHover;
    private void Plate(Texture texture,Rectangle rect,int offset=0,float lift=2)
    {
        var p=ScreenPoint(rect.X+rect.Width/2,rect.Y+rect.Height/2+offset);
        PaperShadow(p.X,p.Y,rect.Width*scale,rect.Height*scale,0,lift);
        gpu?.Draw(texture,p.X,p.Y,rect.Width*scale,rect.Height*scale);
    }

    private void TurnButton(bool self,bool finished)
    {
        bool ready=self && !finished && actions.CanEndTurn;
        bool hover=ready && End.Contains(Pointer) && held==null && panel==0;
        bool down=hover && endPressed;
        buttonHover=float.Lerp(buttonHover,hover&&!down?1:0,ease);
        int dy=down?3:-(int)MathF.Round(buttonHover*3);
        var baseColor=ready?new Rgba(104,55,18):new Rgba(36,34,28);
        Fill(new(End.X+3,End.Y+8,End.Width-6,End.Height-4),baseColor);
        Plate(!ready?DeskPrint.Grey:down?DeskPrint.Down:DeskPrint.Amber,End,dy,down?1:3+buttonHover*3);
        var ink=ready?new Rgba(54,34,18):Paper;
        Text(finished?"对局结束":!self?"敌方行动":ready?"结束回合":"等待操作",ready?1172:1181,463+dy,19,ink);
        if(ready)
            for(int j=-6;j<=6;j++) Fill(new(1223-Math.Abs(j)+(int)(buttonHover*4),463+j+dy,4,1),ink);
    }

    public void ScrollJournal(int delta)
    {
        if(panel==1)page=Math.Clamp(page-Math.Sign(delta),0,Math.Max(0,(journal.Count-1)/10));
    }

    private void Desk(UiMatchView v)
    {
        int count=Math.Clamp(v.EnemyHandCount.GetValueOrDefault(),0,9);
        for(int i=0;i<count;i++)
        {
            float d=i-(count-1)*.5f;
            PaperShadow(origin.X+(640+d*51)*scale,origin.Y-(13-Math.Abs(d)*4)*scale,110*scale,154*scale,-d*.045f,3);
            gpu?.Draw(BattleArt.Back,origin.X+(640+d*51)*scale,
                origin.Y-(13-Math.Abs(d)*4)*scale,110*scale,154*scale,-d*.045f);
        }
        if(v.SelfDeckCount>0)
            PaperShadow(origin.X+1205*scale,origin.Y+701*scale,110*scale,154*scale,.70f,10);
        if(v.SelfDeckCount>0)
            for(int i=0;i<4;i++)
                gpu?.Draw(BattleArt.Back,origin.X+(1205+i*2)*scale,origin.Y+(701-i*2)*scale,110*scale,154*scale,.70f);
        Text($"{v.SelfDeckCount}",1254,668,17,Paper);
        bool ours=v.SelfLine.Any(c=>c.Zone=="frontline");
        bool occupied=ours || v.EnemyLine.Any(c=>c.Zone=="frontline");
        if(!occupied)
        {
            var mark=new Rgba(226,213,170,100);
            for(int side=-1;side<=1;side+=2)
            {
                Fill(new(side<0?199:693,348,388,1),mark);
                for(int j=0;j<5;j++) Fill(new(640+side*(65+80*j),345,1,7),mark);
            }
            Text("前  线",640,348,17,new(245,235,208,159));
        }
        else
        {
            int y=ours?248:426;
            var seam=ours?new Rgba(124,201,173,190):new Rgba(234,128,94,190);
            Fill(new(138,y-14,100,28),new(13,19,17,160));
            Text(ours?"我方前线":"敌方前线",188,y,17,ours?Mint:Danger);
            Fill(new(260,y,760,3),seam);
            for(int x=274;x<1014;x+=35)
                for(int j=0;j<10;j++) Fill(new(x-10+j,y+(ours?-j:j),20-2*j,1),seam);
        }
        if(held!=null && (fromHand ? held.Definition.CardType=="unit" : CanAdvance(held.Uid)))
        {
            var r=new Rectangle(260,fromHand?442:266,760,150);
            Fill(r,new(194,171,97,16));
            Outline(r,new(194,171,97,168));
            Text(fromHand?"在这里部署":"进入前线",318,r.Y+20,17,Paper);
        }
        Text($"回合  {v.Turn}",1143,33,17,Paper);
        var book=Diary.Contains(Pointer)||panel==1?Gold:Paper;
        Plate(DeskPrint.Book,Diary);
        Plate(DeskPrint.Menu,new(1212,14,40,36));
        for(int i=-1;i<=1;i++)
        {
            Fill(new(39,132+i*5,13,2),book);
            Fill(new(34,132+i*5,2,2),book);
            Fill(new(1220,32+i*7,24,3),MenuButton.Contains(Pointer)?Gold:Paper);
        }
        Text("战报",81,133,17,book);
    }

    private bool PanelPress(out UiCommand? command)
    {
        command=null;
        if(Diary.Contains(Pointer)) {panel=panel==1?0:1;page=0;}
        else if(MenuButton.Contains(Pointer)) panel=panel>=2?0:2;
        else if(panel==0) return false;
        else if(panel==1 && Older.Contains(Pointer)) page=Math.Min(page+1,Math.Max(0,(journal.Count-1)/10));
        else if(panel==1 && Newer.Contains(Pointer)) page=Math.Max(0,page-1);
        else if(panel==1 && new Rectangle(25,163,324,420).Contains(Pointer)) return true;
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
            Fill(new(25,163,324,3),Gold);
            Text($"行动记录      {page+1} / {Math.Max(1,(journal.Count+9)/10)}",186,190,19,Gold);
            if(journal.Count==0) Text("尚无行动",186,340,16,Paper);
            int y=228;
            foreach(var entry in journal.AsEnumerable().Reverse().Skip(page*10).Take(10))
            {
                bool hot=new Rectangle(32,y-14,310,28).Contains(Pointer);
                if(hot)
                {
                    Fill(new(32,y-14,310,28),new(241,207,142,34));
                    if(entry.Card is {} card) Card(card,365,129,false,0,true,2.24f);
                }
                Text(entry.Line,186,y,17,hot?Gold:Paper);
                y+=29;
            }
            Outline(Older,Paper); Outline(Newer,Paper);
            Text("更早",109,545,17,Paper); Text("更新",258,545,17,Paper);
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
