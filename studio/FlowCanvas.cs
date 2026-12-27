using Kards.Ui.OrcxBridge;
using System.Drawing.Drawing2D;

namespace OrC.Studio;

internal sealed partial class FlowCanvas : Panel
{
    internal OrcxEffectGraph Graph=new();
    internal IReadOnlyList<OrcxActionInfo> Catalog=[];
    internal Action<string> Message=_=>{};
    internal Func<string,string,string,string> Ask=(_,_,_)=>"";
    internal Action Changed=()=>{};
    OrcxGraphNode? selected;
    internal OrcxGraphNode? Selected{
        get=>selected;
        set{if(ReferenceEquals(selected,value))return;selected=value;Inspect();}
    }
    readonly Dictionary<string,OrcxGraphNode> lookup=new();
    readonly Dictionary<(string,string),OrcxGraphNode> inputs=new();
    readonly Dictionary<string,string[]> ports=new();
    readonly Dictionary<string,Point> positions=new();
    readonly Dictionary<(string id,string key),Point> pins=new();
    Point pointer;
    OrcxGraphNode? moving, wire;
    static readonly Color Gold=Color.FromArgb(244,183,80), Cyan=Color.FromArgb(86,203,207);
    public FlowCanvas()
    {
        SetupPalette();DoubleBuffered=true;AutoScroll=false;TabStop=true;ResizeRedraw=true;Dock=DockStyle.Fill;
        BackColor=Color.FromArgb(12,18,29);
    }
    internal void LoadGraph(OrcxEffectGraph g,Point? entry=null)
    {
        Graph=g;
        int top=Math.Min(-106,-54-Payload(g.On).Length*23)-(g.OncePerTurn?85:0);
        EntryPosition=entry??new Point(303,top);ResetInteraction();LayoutNodes();Snapshot(true);
    }
    int HeightOf(OrcxGraphNode n)=>n.Kind=="action"?62+28*KeysOf(n).Length+(n.Condition!=null||n.RawCondition!=null?26:0):68;
    Rectangle Box(OrcxGraphNode n)=>new(positions[n.Id],new(212,HeightOf(n)));
    void LayoutNodes()
    {
        sockets=Payload(Graph.On);lookup.Clear();inputs.Clear();ports.Clear();
        foreach(var n in Graph.Nodes)lookup[n.Id]=n;
        foreach(var edge in Graph.Edges)
            if(lookup.TryGetValue(edge.FromNodeId,out var src))inputs[(edge.ToNodeId,edge.ToPort)]=src;
        var bound=Graph.Edges.ToLookup(e=>e.ToNodeId,e=>e.ToPort);
        foreach(var n in Graph.Nodes)ports[n.Id]=n.Args.Keys.Concat(bound[n.Id]).Distinct().ToArray();
        int a=90,b=90;
        foreach(var n in Graph.Nodes)
        {
            bool action=n.Kind=="action";
            positions.TryAdd(n.Id,n.X!=0||n.Y!=0?new Point((int)n.X,(int)n.Y):new Point(action?303:24,action?a:b));
            var point=positions[n.Id];n.X=point.X;n.Y=point.Y;
            if(action)a=Math.Max(a,point.Y+HeightOf(n)+106);else b=Math.Max(b,point.Y+110);
        }
        pins.Clear();
        foreach(var n in Graph.Nodes)
        {
            var r=Box(n);int y=r.Top+51;
            foreach(var k in KeysOf(n)){pins[(n.Id,k)]=new Point(r.Left,y);y+=28;}
        }
        Invalidate();
    }
    string[] KeysOf(OrcxGraphNode n)=>ports.GetValueOrDefault(n.Id)??n.Args.Keys.ToArray();
    void Commit(bool logic=true)
    {
        LayoutNodes();
        if(Snapshot(false)){
            if(logic){Changed();Inspect();}else LayoutEdited();
        }
    }
    internal void Add(string kind,string op)
    {
        if(!Graph.IsRepresentable||string.IsNullOrWhiteSpace(op))return;
        var n=new OrcxGraphNode{Id=Guid.NewGuid().ToString("N"),Kind=kind,Op=op};
        if(kind=="action" && Catalog.FirstOrDefault(x=>x.Op==op) is {} info)
            foreach(var pin in info.Pins.Where(x=>x.Required)) n.Args[pin.Name]=DefaultValue(op,pin);
        Graph.Nodes.Add(n);Pick(n);Commit();
        Reveal(n);
    }
    internal void Arrange(){
        EntryPosition=new(303,Math.Min(-106,-55-sockets.Length*23)-(Graph.OncePerTurn?98:0));positions.Clear();
        var placed=new HashSet<string>();
        Gates.Clear();if(Graph.OncePerTurn)Gates[LimitKey]=new(303,-12);int row=102;
        var incoming=Graph.Edges.ToLookup(e=>e.ToNodeId);
        foreach(var action in Graph.Nodes.Where(n=>n.Kind=="action")){
            if(action.Condition!=null)row+=110;
            action.X=303;action.Y=row;
            int y=row;
            foreach(var link in incoming[action.Id].OrderBy(e=>Array.IndexOf(KeysOf(action),e.ToPort))){
                if(!lookup.TryGetValue(link.FromNodeId,out var src)||!placed.Add(src.Id))continue;
                src.X=24;src.Y=y;y+=92;
            }
            row=Math.Max(y,row+HeightOf(action))+82;
        }
        foreach(var n in Graph.Nodes.Where(n=>n.Kind!="action"&&!placed.Contains(n.Id))){n.X=24;n.Y=row;row+=92;}
        Commit(false);Pick(null);Fit();
    }
    internal void MoveStep(int direction)
    {
        if(Selected is not {Kind:"action"} n)return;
        var list=Graph.Nodes.Where(x=>x.Kind=="action").ToList();
        var at=list.IndexOf(n)+direction;
        if(at<0||at>=list.Count)return;
        int i=Graph.Nodes.IndexOf(n),j=Graph.Nodes.IndexOf(list[at]);
        (Graph.Nodes[i],Graph.Nodes[j])=(Graph.Nodes[j],Graph.Nodes[i]);
        Commit();
    }
    internal void RemoveNode()
    {
        if(selection.Count==0)return;
        if(Graph.Edges.Any(e=>selection.Contains(e.FromNodeId)&&!selection.Contains(e.ToNodeId))){Message("数据仍在使用，双击参数修改并断开连线");return;}
        var sources=Graph.Edges.Where(e=>selection.Contains(e.ToNodeId)).Select(e=>lookup[e.FromNodeId]).Distinct().ToArray();
        Graph.Nodes.RemoveAll(n=>selection.Contains(n.Id));
        Graph.Edges.RemoveAll(e=>selection.Contains(e.ToNodeId));
        foreach(var src in sources)RemoveOrphan(src);
        foreach(var folder in Graph.Groups)folder.NodeIds.RemoveAll(selection.Contains);
        Graph.Groups.RemoveAll(f=>f.NodeIds.Count==0);
        Pick(null);Commit();
    }
    internal void Connect(OrcxGraphNode from,OrcxGraphNode to,string key)
    {
        if(from.Kind is not ("bind" or "const")||to.Kind!="action"||!to.Args.ContainsKey(key))return;
        if(!Compatible(InputType(to,key),from.Op)){Message("类型不匹配 · "+LabelOf(ValueTypeOf(from.Op))+" → "+LabelOf(InputType(to,key)));return;}
        var previousSource=inputs.GetValueOrDefault((to.Id,key));
        Graph.Edges.RemoveAll(e=>e.ToNodeId==to.Id&&e.ToPort==key);
        Graph.Edges.Add(new(){FromNodeId=from.Id,ToNodeId=to.Id,ToPort=key});RemoveOrphan(previousSource);Commit();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TranslateTransform(pan.X,pan.Y);g.ScaleTransform(zoom,zoom);
        using var grid=new Pen(Color.FromArgb(25,33,47),1/zoom);
        var view=Rectangle.Ceiling(g.VisibleClipBounds);
        for(int x=view.Left/24*24;x<view.Right;x+=24)g.DrawLine(grid,x,view.Top,x,view.Bottom);
        for(int y=view.Top/24*24;y<view.Bottom;y+=24)g.DrawLine(grid,view.Left,y,view.Right,y);
        DrawWorld(g);
    }
    void DrawChain(Graphics g,bool interactive){
        var view=Rectangle.Ceiling(g.VisibleClipBounds);
        using var grid=new Pen(Color.FromArgb(115,151,174),1.3f);
        using var brush=new SolidBrush(Cyan);
        using var fmt=new StringFormat{Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap};
        using var readable=new Font(Font.FontFamily,zoom<.66f?17f:14f,FontStyle.Regular,GraphicsUnit.Pixel);
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        void TextAt(string t,int x,int y,int w,Color c)
        {
            brush.Color=c;
            g.DrawString(t,readable,brush,new RectangleF(x,y,w,25),fmt);
        }
        if(!Graph.IsRepresentable){TextAt(Graph.UnrepresentableReason??"仅代码编辑",14,22,500,Gold);return;}
        using var flow=new Pen(Gold,2){EndCap=LineCap.ArrowAnchor};
        using var data=new Pen(Cyan,2);
        using var fill=new SolidBrush(Color.FromArgb(40,57,79));
        using var port=new SolidBrush(Cyan);
        using var accent=new Pen(Gold,2);
        using var goldBrush=new SolidBrush(Gold);
        using var folderFill=new SolidBrush(Color.FromArgb(110,56,83,91));
        var folded=new Dictionary<string,Rectangle>();
        Rectangle OnScreen(OrcxGraphNode node)=>folded.TryGetValue(node.Id,out var rect)?rect:Box(node);
        foreach(var f in Graph.Groups){
            var r=FolderBox(f);
            if(f.Collapsed)foreach(var id in f.NodeIds)folded[id]=r;
            if(!view.IntersectsWith(r))continue;
            g.FillRectangle(folderFill,r);g.DrawRectangle(data,r);
            if(f.Collapsed){
                g.FillEllipse(port,r.Left-4,r.Top+12,8,8);
                g.FillEllipse(port,r.Right-4,r.Top+12,8,8);
            }
            TextAt((f.Collapsed?"▸ ":"▾ ")+f.Title+"   ·   "+f.NodeIds.Count,r.Left+8,r.Top+4,r.Width-14,Cyan);
        }

        DrawEntry(g,TextAt);
        Point last=Start;
        if(Graph.OncePerTurn)DrawLimit(g,TextAt,flow,ref last);
        foreach(var n in Graph.Nodes.Where(n=>n.Kind=="action"))
        {
            var r=OnScreen(n);
            var input=new Point(r.X+r.Width/2,r.Top);
            var output=new Point(input.X,r.Bottom);
            if(n.Condition!=null&&!folded.ContainsKey(n.Id))DrawGate(g,n,TextAt,output,flow,ref last);
            if(last!=output && Math.Max(last.Y,input.Y)>=view.Top && Math.Min(last.Y,input.Y)<=view.Bottom)DrawFlow(g,flow,last,input);
            last=output;
        }
        if(executing){
            DrawFlow(g,flow,execSource,pointer);
            foreach(var n in Graph.Nodes.Where(n=>n.Kind=="action"&&!Hidden(n)&&Hit(pointer,In(n)))){
                var pin=In(n);g.DrawEllipse(Pens.White,pin.X-12,pin.Y-12,24,24);
            }
        }
        void Line(OrcxGraphNode n,Point to)
        {
            var r=OnScreen(n);int y=r.Y+Math.Min(32,r.Height/2);
            if(Math.Max(y,to.Y)<view.Top||Math.Min(y,to.Y)>view.Bottom)return;
            int bend=Math.Clamp(Math.Abs(to.X-r.Right)/2,36,180);
            g.DrawBezier(data,new Point(r.Right,y),new(r.Right+bend,y),new(to.X-bend,to.Y),to);
        }
        foreach(var edge in Graph.Edges){
            var src=lookup.GetValueOrDefault(edge.FromNodeId);
            var dst=lookup.GetValueOrDefault(edge.ToNodeId);
            if(src==null||dst==null||!pins.TryGetValue((edge.ToNodeId,edge.ToPort),out var dest))continue;
            var r=OnScreen(dst);
            if(folded.ContainsKey(dst.Id)){if(r==OnScreen(src))continue;dest=new(r.X,r.Y+16);}
            Line(src,dest);
        }
        if(wire!=null)Line(wire,pointer);
        if(reverse is {} rev)g.DrawLine(data,pins[(rev.Node.Id,rev.Key)],pointer);
        foreach(var n in Graph.Nodes)
        {
            if(folded.ContainsKey(n.Id))continue;
            var r=Box(n);if(!view.IntersectsWith(Rectangle.Inflate(r,10,10)))continue;
            g.FillRectangle(Brushes.Black,r.X+4,r.Y+5,r.Width,r.Height);g.FillRectangle(fill,r);using(var header=new SolidBrush(n.Kind=="action"?Color.FromArgb(33,104,195):Color.FromArgb(0,133,123)))
                g.FillRectangle(header,r.X,r.Y,r.Width,31);
            g.DrawRectangle(selection.Contains(n.Id)?accent:grid,r);
            bool act=n.Kind=="action";
            TextAt(act?NodeName(n):n.Op.StartsWith("$select(")?"目标选择器":LabelOf(ValueTypeOf(n.Op))+"  /  "+(n.Kind=="bind"?"取值":"常量"),r.X+11,r.Y+8,190,Color.White);
            if(!act){TextAt(Pretty(n.Op),r.X+10,r.Y+34,190,Color.White);port.Color=PinColor(ValueTypeOf(n.Op));g.FillEllipse(port,r.Right-6,r.Y+26,12,12);}
            else{
                foreach(var y in new[]{r.Top,r.Bottom})g.FillPolygon(goldBrush,new Point[]{new(r.X+98,y-5),new(r.X+114,y-5),new(r.X+106,y+6)});
                if(n.RawCondition!=null)TextAt("条件 · 详见代码",r.X+10,r.Bottom-28,195,Gold);
            }
            foreach(var key in KeysOf(n))
            {
                var p=pins[(n.Id,key)];
                var type=InputType(n,key);
                port.Color=wire!=null&&!Compatible(type,wire.Op)?Color.DimGray:PinColor(type);
                g.FillEllipse(port,p.X-5,p.Y-5,10,10);
                var edge=inputs.GetValueOrDefault((n.Id,key));
                var v=edge==null?n.Args.GetValueOrDefault(key):edge.Op;
                var title=PinName(n,key);
                TextAt(title,p.X+12,p.Y-10,68,Color.Silver);
                using var slot=new SolidBrush(Ink);
                g.FillRectangle(slot,p.X+81,p.Y-11,122,22);
                TextAt(Pretty(v??""),p.X+87,p.Y-10,114,edge==null?Color.White:port.Color);
            }
        }
        if(interactive&&pulling!=null){
            using var highlight=new Pen(Color.White,2);
            foreach(var (key,pin) in pins)
                if(!Hidden(lookup[key.id])&&Compatible(InputType(lookup[key.id],key.key),pulling))
                    g.DrawEllipse(highlight,pin.X-9,pin.Y-9,18,18);
        }
        if(boxing){g.FillRectangle(folderFill,Marquee);g.DrawRectangle(data,Marquee);}
        if(!interactive)return;
        g.ResetTransform();
        if(Graph.Nodes.Count==0&&layers.Count==0)TextAt("从金色引脚拖出第一步",28,Height-54,Width-48,Cyan);
        TextAt($"{zoom:P0}   ·   已选 {selection.Count}    右键搜索   Alt+单击断线   F 聚焦   Home 全图   M 导航",12,Height-24,Width-20,Color.LightGray);
    }
}
