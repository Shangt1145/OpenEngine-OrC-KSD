using Kards.Ui.OrcxBridge;
namespace OrC.Studio;

internal sealed partial class FlowCanvas
{
    // Reconcile the older Studio catalog with the core pack's newer events.
    static IEnumerable<OrcxTriggerInfo> EventCatalog(){
        foreach(var t in OrcxV5ContentService.GetTriggerCatalog())
            if(t.Group!="信号别名对照"&&t.Value!="static")yield return t;
        yield return new("attack_resolved","攻击结算后","战斗与伤害");
        yield return new("attack_destroyed","攻击消灭目标时","战斗与伤害");
        yield return new("intel_excess","情报溢出时","关键词");
        yield return new("pincer_paired","钳击配对时","关键词");
        yield return new("pincer_joined","加入钳击时","关键词");
        yield return new("pincer_broken","钳击解除时","关键词");
        foreach(var (id,label) in new[]{("revealed","揭示"),("mobilize_lost","失去动员"),("bond","协力"),("intel","情报"),("salvaged","收缴")}){
            yield return new(id,label+"时","关键词");
            yield return new("friendly_"+id,"友方"+label+"时","友方监听");
            yield return new("enemy_"+id,"敌方"+label+"时","敌方监听");
        }
        if(Orc.OrcToolchain.OrcDiyBridge.ResolveTrigger("enemy_order","unit")!=null)
            yield return new("enemy_order","敌方打出指令时","敌方监听");
    }
    internal static string WireName(string on)=>on=="friendly_drawn"&&
        Orc.OrcToolchain.OrcDiyBridge.ResolveTrigger(on,"unit")==null?"card.drawn":on;
    internal Action<string> AddEvent = _=>{};
    internal Point EntryPosition {get;private set;} = new(303,-12);
    Rectangle EntryBox => new(EntryPosition,new Size(212,68+23*sockets.Length));
    Point Start => new(EntryBox.X+106,EntryBox.Bottom);
    bool draggingEvent;
    // Only the editor's undo snapshot carries the entrance position. The compiler
    // receives a clean event body with On and OncePerTurn on its owning graph.
    bool Snapshot(bool reset){
        var marker=new OrcxGraphNode{Kind="editor-entry",Id="entry",X=EntryPosition.X,Y=EntryPosition.Y};
        foreach(var (id,p) in Gates)marker.Args[id]=$"{p.X},{p.Y}";
        Graph.Nodes.Add(marker);
        try{
            if(!reset)return history.Record(Graph);
            history.Reset(Graph);return true;
        }finally{Graph.Nodes.Remove(marker);}
    }
    void DrawEntry(Graphics g,Action<string,int,int,int,Color> text){
        var r=EntryBox;
        using var panel=new SolidBrush(Color.FromArgb(50,35,43));
        using var band=new SolidBrush(Color.FromArgb(202,54,82));
        using var border=new Pen(Color.FromArgb(234,111,111),1.5f);
        g.FillRectangle(panel,r);g.FillRectangle(band,r.X,r.Y,r.Width,33);
        g.DrawRectangle(border,r);
        text("◆  "+TriggerName(Graph.On),r.X+9,r.Y+6,179,Color.White);
        text("▾",r.Right-21,r.Y+6,20,Color.White);
        text("事件入口",r.X+10,r.Y+39,128,Color.MistyRose);
        text("执行",r.Right-48,r.Bottom-23,45,Gold);
        DrawContext(g,text);
        using var pin=new SolidBrush(Hit(pointer,Start)?Color.White:Gold);
        g.FillPolygon(pin,new Point[]{new(Start.X-9,Start.Y-5),new(Start.X+9,Start.Y-5),new(Start.X,Start.Y+8)});
    }
    internal static void VerifyCatalog(){
        foreach(var t in triggers){
            var key=WireName(t.Value);
            if(Payload(key).Length==0)throw new Exception("缺少事件载荷 "+key);
            if(Orc.OrcToolchain.OrcDiyBridge.ResolveTrigger(key,"unit")!=t.Value)
                throw new Exception("无法解析事件 "+t.Value);
        }
        Console.WriteLine($"EVENT CATALOG OK {triggers.Count}");
    }
    internal void CheckEvent(string on){
        NewEventMenu();search.Text=on;Choose();
        if(Graph.On!=WireName(on)||Graph.Nodes.Count!=0)throw new Exception("新事件入口错误 "+on);
        Point At(Point p)=>new((int)Math.Round(p.X*zoom)+pan.X,(int)Math.Round(p.Y*zoom)+pan.Y);
        var dest=At(new(303,105));
        Press(At(Start),MouseButtons.Left,1,false);Drag(dest);Release(dest);
        search.Text="std.damage";Choose();
        if(Graph.Nodes.Single().Op!="std.damage")throw new Exception("入口未接入动作");
        Graph.Nodes.Single().Args["target"]="$enemyHq";Commit();
        if(on=="friendly_drawn"){
            var socket=SocketAt(Array.FindIndex(sockets,s=>s.Id=="count"));
            var destPin=pins[(Graph.Nodes.Single().Id,"amount")];
            Press(At(socket),MouseButtons.Left,1,false);Drag(At(destPin));Release(At(destPin));
            if(Graph.Nodes.Single().Args["amount"]!="$event.count")throw new Exception("事件数据未连接");
        }
        var before=EntryPosition;
        var grab=At(new(before.X+22,before.Y+18));
        var drop=new Point(grab.X-35,grab.Y+10);
        Press(grab,MouseButtons.Left,1,false);Drag(drop);Release(drop);
        if(EntryPosition==before)throw new Exception("入口拖动失败");
        History(false);
        if(EntryPosition!=before)throw new Exception("入口撤销失败");
        History(true);
    }
    internal static int EventCount=>triggers.Count;
    internal void CheckEventBrowser(Action<string> shot){
        NewEventMenu();
        palette.Update();shot("event-catalog");
        results.SelectedIndex=results.Items.Cast<Choice>().ToList().FindIndex(c=>c.Caption.Contains("友方监听"));
        Choose();
        if(!results.Items.Cast<Choice>().Any(c=>c.Caption=="友方抽牌时")||
           !results.Items.Cast<Choice>().Any(c=>c.Caption=="友方单位被消灭时"))throw new Exception("友方监听目录不完整");
        palette.Update();shot("friendly-events");
        CloseOverlay();
    }
    internal void NewEventMenu()=>EventMenu(new(18,12),true);
    void EventMenu(Point screen,bool add){
        if(!add && (Graph.On=="static"||Graph.Static?.Count>0)){Message("常驻效果请在代码中编辑");return;}
        var list=new List<Choice>();
        if(!add)list.Add(new(Graph.OncePerTurn?"解除每回合一次限制":"限制每回合一次",()=>{
            ToggleLimit();
        }));
        foreach(var t in triggers)
            list.Add(new(TriggerName(t.Value),()=>{
                if(add)AddEvent(WireName(t.Value));
                else {
                    var next=WireName(t.Value);
                    var available=Payload(next);
                    if(Graph.Nodes.SelectMany(n=>n.Args.Values.Append(n.Condition?.Lhs??"").Append(n.Condition?.Rhs??""))
                        .Any(v=>v.StartsWith("$event.")&&!available.Any(s=>s.Reference==v))){
                        Message("请先断开新事件不提供的数据引脚");return;
                    }
                    var oldHeight=ExtraHeight(Graph);
                    Graph.On=next;
                    EntryPosition=new(EntryPosition.X,EntryPosition.Y+oldHeight-ExtraHeight(Graph));
                    Commit();
                }
            },t.Value+" "+t.Label,t.Value.StartsWith("friendly_")?"友方监听":t.Value.StartsWith("enemy_")?"敌方监听":t.Group));
        ShowList(screen,add?$"新增事件   /   {triggers.Count} 种":"更换事件 · 保留动作",list);
    }
}

public sealed partial class StudioMainForm
{
    readonly FlowLayoutPanel eventTabs=new(){Dock=DockStyle.Top,WrapContents=false,Height=48,AutoScroll=true};
    void RefreshEvents(){
        eventTabs.SuspendLayout();
        while(eventTabs.Controls.Count>0)eventTabs.Controls[0].Dispose();
        eventTabs.Controls.Add(Tool($"＋ 事件库  {FlowCanvas.EventCount}",_canvas.NewEventMenu));
        for(int i=0;i<eventNames.Count;i++){
            int index=i;
            var item=Tool((i==_effect?"◆  ":"◇  ")+eventNames[i],()=>{
                if(index==_effect)_canvas.Fit();else SwitchEvent(index);
            });
            item.Tag="event";item.ForeColor=i==_effect?Color.Salmon:Color.Silver;
            eventTabs.Controls.Add(item);
        }
        eventTabs.ResumeLayout(true);
        if(_effect>=0&&_effect<eventNames.Count)eventTabs.ScrollControlIntoView(eventTabs.Controls[1+_effect]);
    }
    void AddEvent(string on){
        if(_editor.ReadOnly||!Flush()||!TryGetDiyDocument(out var doc,out _)||doc==null)return;
        int index=doc.GetEffects().Count;
        LoadGraph(index,on);
        _graphDirty=true;Dirty();
        Note("新事件已建立 · 从金色执行引脚拖出第一步");
    }
}
