using Kards.Ui.OrcxBridge;
namespace OrC.Studio;

// World space is shared. Each chain retains local coordinates in its existing sidecar.
internal sealed partial class FlowCanvas
{
    readonly Dictionary<int,FlowCanvas> layers=new();
    int active;
    internal Func<int,bool> ActivateChain=_=>false;
    static Point Origin(int index)=>new((index%3)*710,(index/3)*920);
    Point Offset(int i)=>Origin(i)-new Size(Origin(active));
    internal void SetLayers(int index,IEnumerable<(int Index,OrcxEffectGraph Graph,Point? Entry,Dictionary<string,Point>? Gates)> models){
        foreach(var layer in layers.Values)layer.Dispose();
        layers.Clear();active=index;
        foreach(var m in models){
            var layer=m.Index==index?this:new FlowCanvas{Catalog=Catalog,Font=Font};
            layer.Gates=m.Gates==null?new():new(m.Gates);layer.LoadGraph(m.Graph,m.Entry);
            if(layer!=this)layers.Add(m.Index,layer);
        }
        Fit();
        Invalidate();
    }
    internal void FocusLayer(int index,bool keepView){
        if(index==active){if(!keepView)Fit();return;}
        var shift=Offset(index);
        var other=layers[index];
        layers.Remove(index);layers.Add(active,other);
        active=index;
        (Gates,other.Gates)=(other.Gates,Gates);
        (Graph,other.Graph)=(other.Graph,Graph);
        (EntryPosition,other.EntryPosition)=(other.EntryPosition,EntryPosition);
        (history,other.history)=(other.history,history);
        other.ResetInteraction();other.LayoutNodes();
        ResetInteraction();LayoutNodes();
        if(keepView)pan.Offset((int)Math.Round(shift.X*zoom),(int)Math.Round(shift.Y*zoom));else Fit();
        Invalidate();
    }
    internal void CheckWorld(){
        Overview();
        if(layers.Count!=4)throw new Exception("事件画布数量错误");
        foreach(int i in new[]{3,4,2,1,0}){
            var layer=layers[i];var pos=layer.EntryPosition+new Size(Offset(i));
            var screen=new Point((int)((pos.X+35)*zoom)+pan.X,(int)((pos.Y+15)*zoom)+pan.Y);
            if(!ActivateAt(screen)||active!=i||!EntryBox.Contains(Local(screen)))throw new Exception("入口命中偏差");
        }
        Console.WriteLine("CANVAS OK shared viewport x5");
    }
    protected override void Dispose(bool disposing){
        if(disposing)foreach(var layer in layers.Values)layer.Dispose();
        base.Dispose(disposing);
    }
    Rectangle BoundsOfChain(){
        var area=Graph.OncePerTurn?Rectangle.Union(EntryBox,Limit):EntryBox;
        foreach(var n in Graph.Nodes){
            area=Rectangle.Union(area,VisibleBox(n));
            if(n.Condition!=null)area=Rectangle.Union(area,Gate(n));
        }
        return area;
    }
    internal void Overview(){
        var area=BoundsOfChain();
        foreach(var (id,layer) in layers){
            var b=layer.BoundsOfChain();b.Offset(Offset(id));area=Rectangle.Union(area,b);
        }
        zoom=Math.Clamp(Math.Min((Width-40f)/area.Width,(Height-68f)/area.Height),.12f,1.2f);
        pan=new(Width/2-(int)((area.X+area.Width/2)*zoom),Height/2-9-(int)((area.Y+area.Height/2)*zoom));
        Invalidate();
    }
    bool ContainsPart(Point p)=>Graph.OncePerTurn&&Limit.Contains(p)||Rectangle.Inflate(EntryBox,12,12).Contains(p)||
        Graph.Nodes.Any(n=>Rectangle.Inflate(VisibleBox(n),10,10).Contains(p)||n.Condition!=null&&Gate(n).Contains(p));
    bool ActivateAt(Point screen){
        var p=Local(screen);
        if(ContainsPart(p))return true;
        foreach(var (id,layer) in layers)
            if(layer.ContainsPart(p-new Size(Offset(id))))return ActivateChain(id);
        return true;
    }
    Rectangle mapArea;
    float mapScale;
    Point mapOrigin;
    bool mapEnabled=true;
    void DrawMap(Graphics g){
        mapArea=Rectangle.Empty;
        if(!mapEnabled||layers.Count==0||Width<570||Height<350)return;
        var all=layers.Append(new KeyValuePair<int,FlowCanvas>(active,this)).ToArray();
        var area=BoundsOfChain();
        foreach(var (i,l) in layers){
            var r=l.BoundsOfChain();r.Offset(Offset(i));area=Rectangle.Union(area,r);
        }
        mapArea=new(Width-156,Height-126,144,96);
        mapScale=Math.Min(128f/area.Width,80f/area.Height);
        mapOrigin=new(mapArea.X+8-(int)(area.X*mapScale),mapArea.Y+8-(int)(area.Y*mapScale));
        Rectangle Map(Rectangle r)=>new(mapOrigin.X+(int)(r.X*mapScale),mapOrigin.Y+(int)(r.Y*mapScale),
            Math.Max(3,(int)(r.Width*mapScale)),Math.Max(3,(int)(r.Height*mapScale)));
        var state=g.Save();g.SetClip(mapArea);
        using var bg=new SolidBrush(Color.FromArgb(232,17,27,40));g.FillRectangle(bg,mapArea);
        foreach(var (i,l) in all){
            var entry=l.EntryBox;entry.Offset(Offset(i));
            g.FillRectangle(i==active?Brushes.Gold:Brushes.LightCoral,Map(entry));
            foreach(var node in l.Graph.Nodes){
                var b=l.VisibleBox(node);b.Offset(Offset(i));g.FillRectangle(node.Kind=="action"?Brushes.CornflowerBlue:Brushes.Turquoise,Map(b));
            }
        }
        g.DrawRectangle(Pens.LightSteelBlue,Map(Rectangle.FromLTRB(Local(Point.Empty).X,Local(Point.Empty).Y,Local(new(Width,Height)).X,Local(new(Width,Height)).Y)));
        g.Restore(state);g.DrawRectangle(Pens.SlateGray,mapArea);
    }
    void DrawWorld(Graphics g){
        foreach(var (id,layer) in layers){
            var state=g.Save();var d=Offset(id);
            g.TranslateTransform(d.X,d.Y);
            layer.zoom=zoom;
            if(g.VisibleClipBounds.IntersectsWith(layer.BoundsOfChain()))layer.DrawChain(g,false);
            g.Restore(state);
        }
        DrawChain(g,true);
        g.ResetTransform();DrawMap(g);
    }

    readonly record struct Socket(string Id,string Name,string Type){
        public string Reference=>"$event."+Id;
    }
    static readonly Socket[] fields=[
        new("unit","事件单位","entity"),new("seat","事件所属方","seat"),new("line","所在战线","number"),
        new("cardId","卡牌编号","string"),new("card","事件卡牌","entity"),new("count","抽牌数量","number"),
        new("attacker","攻击者","entity"),new("target","目标","entity"),new("source","伤害来源","entity"),
        new("amount","伤害量","number"),new("entity","返回手牌","entity"),new("turns","回合数","number"),
        new("partner","钳击搭档","entity"),new("killer","消灭来源","entity"),new("excess","溢出量","number"),
        new("level","情报等级","number"),new("revealed","揭示数量","number"),new("bonded","已协力","bool"),
        new("faction","阵营","string"),new("targetDestroyed","已消灭目标","bool"),new("byEffect","效果发起","bool")];
    static Socket[] Payload(string on){
        string keys=on switch{
            "deploy" or "friendly_deploy" or "enemy_deploy" or "cm_enemy_deploy" or "muster" or "friendly_muster" or "enemy_muster"=>"unit seat line",
            "destruction" or "friendly_destroyed" or "enemy_destroyed" or "any_destroyed" or "cm_friendly_destroyed" or "mobilize_lost" or "enemy_mobilize_lost" or "friendly_mobilize_lost"=>"unit seat cardId",
            "friendly_drawn" or "card.drawn" or "enemy_drawn"=>"seat count",
            "order" or "friendly_order" or "enemy_order" or "any_order" or "cm_enemy_order" or "extract"=>"card seat cardId",
            "turn_start" or "turn_end"=>"seat",
            "attack" or "attacked" or "cm_attacked"=>"attacker target byEffect",
            "attack_resolved" or "attack_destroyed"=>"attacker target targetDestroyed",
            "damaged" or "deals_damage" or "deals_hq_damage"=>"target seat amount source",
            "enter_frontline" or "cm_enter_frontline" or "advance" or "enemy_advance" or "friendly_advance"=>"unit seat",
            "revealed" or "friendly_revealed" or "enemy_revealed"=>"unit seat cardId turns",
            "returned_to_hand"=>"entity seat",
            "discarded" or "friendly_discarded"=>"card seat",
            "bond" or "friendly_bond" or "enemy_bond"=>"card seat cardId faction bonded",
            "intel" or "intel_excess" or "friendly_intel" or "enemy_intel"=>"card seat cardId level revealed excess",
            "pincer_broken"=>"unit partner",
            "pincer_paired" or "pincer_joined"=>"unit partner seat cardId",
            "salvaged" or "friendly_salvaged" or "enemy_salvaged"=>"unit seat card cardId killer",
            _=>""
        };
        return keys.Split(' ',StringSplitOptions.RemoveEmptyEntries).Select(k=>fields.First(f=>f.Id==k)).ToArray();
    }
    internal static int ExtraHeight(OrcxEffectGraph graph)=>23*Payload(graph.On).Length+(graph.OncePerTurn?85:0);
    Socket[] sockets=[];
    string? pulling;
    Point SocketAt(int i)=>new(EntryBox.Right,EntryBox.Y+49+i*23);
    string? SocketHit(Point p){
        for(int i=0;i<sockets.Length;i++)if(Hit(p,SocketAt(i)))return sockets[i].Reference;
        return null;
    }
    void LinkContext(string value,OrcxGraphNode target,string key){
        if(!Compatible(InputType(target,key),value)){Message("事件数据类型与目标引脚不匹配");return;}
        var previous=inputs.GetValueOrDefault((target.Id,key));
        Graph.Edges.RemoveAll(e=>e.ToNodeId==target.Id&&e.ToPort==key);RemoveOrphan(previous);
        target.Args[key]=value;Pick(target);Commit();
    }
    void DrawContext(Graphics g,Action<string,int,int,int,Color> text){
        for(int i=0;i<sockets.Length;i++){
            var s=sockets[i];var p=SocketAt(i);var color=PinColor(s.Type);
            using var dot=new SolidBrush(color);using var line=new Pen(color,2);
            g.FillEllipse(dot,p.X-6,p.Y-6,12,12);
            text(s.Name,p.X-93,p.Y-10,92,color);
            void Link(Point to){
                if(to.Y>EntryBox.Bottom+24&&to.X<=p.X){
                    int y=EntryBox.Bottom+(to.Y-EntryBox.Bottom)/3;
                    int x=to.X-32;
                    g.DrawBezier(line,p,new(p.X+65,p.Y),new(p.X+65,y),new(p.X,y));
                    g.DrawBezier(line,new Point(p.X,y),new(x-62,y),new(x-62,to.Y),to);
                }else g.DrawBezier(line,p,new(p.X+86,p.Y),new(to.X-90,to.Y),to);
            }
            if(pulling==s.Reference)Link(pointer);
            foreach(var n in Graph.Nodes.Where(n=>n.Kind=="action"&&!Hidden(n))){
                foreach(var a in n.Args)if(a.Value==s.Reference&&!inputs.ContainsKey((n.Id,a.Key))&&pins.TryGetValue((n.Id,a.Key),out var pin))Link(pin);
                if(n.Condition?.Lhs==s.Reference)Link(new(Gate(n).Left,Gate(n).Top+44));
            }
        }
    }
    const string LimitKey="@once";
    Rectangle Limit=>new(Gates.GetValueOrDefault(LimitKey,new Point(EntryBox.X,EntryBox.Bottom+18)),new Size(212,60));
    bool movingLimit;
    void DrawLimit(Graphics g,Action<string,int,int,int,Color> text,Pen flow,ref Point last){
        var r=Limit;
        DrawFlow(g,flow,last,new(r.X+106,r.Top));
        using var b=new SolidBrush(Color.FromArgb(98,56,164));
        g.FillRectangle(b,r);g.DrawRectangle(Pens.Plum,r);
        text("◷  每回合一次",r.X+10,r.Y+6,195,Color.White);
        text("同回合再次触发时停止",r.X+10,r.Y+31,198,Color.Lavender);
        last=new(r.X+106,r.Bottom);
        g.FillEllipse(Brushes.Gold,last.X-5,last.Y-5,10,10);
    }
    void ToggleLimit(){
        Graph.OncePerTurn=!Graph.OncePerTurn;
        EntryPosition=new(EntryPosition.X,EntryPosition.Y+(Graph.OncePerTurn?-85:85));
        if(!Graph.OncePerTurn)Gates.Remove(LimitKey);
        Commit();
    }
    void FlowMenu(Point at){
        var list=new List<Choice>{
            new(Graph.OncePerTurn?"移除每回合一次":"每回合一次",ToggleLimit)
        };
        int i=0;
        foreach(var n in Graph.Nodes.Where(n=>n.Kind=="action")){
            int step=++i;
            list.Add(new($"◇ 分支  ›  {step}  {NodeName(n)}",()=>{Pick(n);ConditionMenu(n,at);}));
            list.Add(new($"顺序  ›  第 {step} 步后插入",()=>OpenMenu(at,null,n,true)));
        }
        ShowList(at,"流程控制",list);
    }
    internal void OpenFlow()=>FlowMenu(new(20,18));
    OrcxGraphNode? gateWire;
    OrcxGraphNode? movingGate;
    void ReassignGate(OrcxGraphNode original,OrcxGraphNode? dest){
        if(dest==null||dest==original||dest.Condition!=null||dest.RawCondition!=null){
            Message("请连接到没有条件的动作输入");return;
        }
        var at=Gate(original).Location;
        dest.Condition=original.Condition;original.Condition=null;
        Gates.Remove(original.Id);Gates[dest.Id]=at;Pick(dest);Commit();
    }
    internal Dictionary<string,Point> Gates=new();
    Rectangle Gate(OrcxGraphNode n)=>new(Gates.GetValueOrDefault(n.Id,new Point(Box(n).X,Box(n).Y-96)),new Size(212,66));
    void DrawGate(Graphics g,OrcxGraphNode n,Action<string,int,int,int,Color> text,Point output,Pen flow,ref Point last){
        var r=Gate(n);var c=n.Condition!;
        DrawFlow(g,flow,last,new(r.X+106,r.Y));
        using var body=new SolidBrush(Color.FromArgb(59,43,91));
        using var head=new SolidBrush(Color.FromArgb(127,76,207));
        using var skip=new Pen(Color.FromArgb(205,170,255),2){DashStyle=System.Drawing.Drawing2D.DashStyle.Dash};
        g.FillRectangle(body,r);g.FillRectangle(head,r.X,r.Y,r.Width,27);g.DrawRectangle(Pens.Plum,r);
        text("◇  条件分支",r.X+9,r.Y+3,120,Color.White);
        text("成立",r.X+112,r.Y+3,45,Color.White);
        text("否 ›",r.Right-37,r.Y+3,36,Color.White);
        text($"{Pretty(c.Lhs)} {Compare(c.Op)} {Pretty(c.Rhs)}",r.X+10,r.Y+30,196,Color.White);
        g.FillEllipse(Brushes.Plum,r.X-5,r.Y+39,10,10);
        g.DrawBezier(skip,new(r.Right,r.Y+13),new(r.Right+85,r.Y+13),new(output.X+245,output.Y+20),new(output.X,output.Y+14));
        g.FillEllipse(Brushes.Gold,r.X+101,r.Bottom-5,10,10);
        last=new(r.X+106,r.Bottom);
    }
}
