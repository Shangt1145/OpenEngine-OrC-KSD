using Kards.Ui.OrcxBridge;
using System.Drawing.Drawing2D;

namespace OrC.Studio;

internal sealed class FlowCanvas : Panel
{
    internal OrcxEffectGraph Graph=new();
    internal IReadOnlyList<OrcxActionInfo> Catalog=[];
    internal Action<string> Message=_=>{};
    internal Func<string,string,string,string> Ask=(_,_,_)=>"";
    internal Action Changed=()=>{};
    internal OrcxGraphNode? Selected;
    readonly Dictionary<string,Point> positions=new();
    readonly Dictionary<(string id,string key),Point> pins=new();
    Point offset, pointer;
    OrcxGraphNode? moving, wire;
    static readonly Color Gold=Color.FromArgb(244,183,80), Cyan=Color.FromArgb(86,203,207);
    public FlowCanvas()
    {
        DoubleBuffered=true;AutoScroll=true;Dock=DockStyle.Fill;
        BackColor=Color.FromArgb(21,25,30);
    }
    internal void LoadGraph(OrcxEffectGraph g)
    {
        Graph=g;Selected=moving=wire=null;positions.Clear();AutoScrollPosition=Point.Empty;
        LayoutNodes();
    }
    int HeightOf(OrcxGraphNode n)=>n.Kind=="action"?62+28*n.Args.Count:68;
    Rectangle Box(OrcxGraphNode n)=>new(positions[n.Id],new(212,HeightOf(n)));
    void LayoutNodes()
    {
        int a=74,b=74;
        foreach(var n in Graph.Nodes)
        {
            bool action=n.Kind=="action";
            positions.TryAdd(n.Id,n.X>0?new Point((int)n.X,(int)n.Y):new Point(action?303:24,action?a:b));
            if(action)a+=HeightOf(n)+40;else b+=108;
        }
        pins.Clear();
        foreach(var n in Graph.Nodes)
        {
            var r=Box(n);int y=r.Top+51;
            foreach(var k in n.Args.Keys){pins[(n.Id,k)]=new Point(r.Left,y);y+=28;}
        }
        AutoScrollMinSize=new Size(Graph.Nodes.Select(n=>Box(n).Right+30).DefaultIfEmpty(540).Max(),Graph.Nodes.Select(n=>Box(n).Bottom+50).DefaultIfEmpty(200).Max());
        Invalidate();
    }
    void Commit()
    {
        LayoutNodes();Changed();
    }
    internal void Add(string kind,string op)
    {
        if(!Graph.IsRepresentable||string.IsNullOrWhiteSpace(op))return;
        var n=new OrcxGraphNode{Id=Guid.NewGuid().ToString("N"),Kind=kind,Op=op};
        if(kind=="action" && Catalog.FirstOrDefault(x=>x.Op==op) is {} info)
            foreach(var pin in info.Pins.Where(x=>x.Required)) n.Args[pin.Name]=pin.Type switch{"number"=>"1","bool"=>"true",_=>"$self"};
        Graph.Nodes.Add(n);Selected=n;ResetLayout();Commit();
        AutoScrollPosition=new Point(0,Math.Max(0,Box(n).Bottom-Height+32));
    }
    void ResetLayout(){
        positions.Clear();
        foreach(var n in Graph.Nodes)n.X=n.Y=0;
    }
    internal void MoveStep(int direction)
    {
        if(Selected is not {Kind:"action"} n)return;
        var list=Graph.Nodes.Where(x=>x.Kind=="action").ToList();
        var at=list.IndexOf(n)+direction;
        if(at<0||at>=list.Count)return;
        int i=Graph.Nodes.IndexOf(n),j=Graph.Nodes.IndexOf(list[at]);
        (Graph.Nodes[i],Graph.Nodes[j])=(Graph.Nodes[j],Graph.Nodes[i]);
        ResetLayout();Commit();
    }
    internal void RemoveNode()
    {
        if(Selected is not {} n)return;
        if(Graph.Edges.Any(e=>e.FromNodeId==n.Id)){Message("请先双击输入端修改参数并断开连线");return;}
        Graph.Nodes.Remove(n);Graph.Edges.RemoveAll(e=>e.ToNodeId==n.Id);Selected=null;Commit();
    }
    internal void Connect(OrcxGraphNode from,OrcxGraphNode to,string key)
    {
        if(from.Kind is not ("bind" or "const")||to.Kind!="action"||!to.Args.ContainsKey(key))return;
        Graph.Edges.RemoveAll(e=>e.ToNodeId==to.Id&&e.ToPort==key);
        Graph.Edges.Add(new(){FromNodeId=from.Id,ToNodeId=to.Id,ToPort=key});Commit();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TranslateTransform(AutoScrollPosition.X,AutoScrollPosition.Y);
        using var grid=new Pen(Color.FromArgb(38,44,50));
        for(int x=0;x<DisplayRectangle.Width;x+=24)g.DrawLine(grid,x,0,x,DisplayRectangle.Height);
        for(int y=0;y<DisplayRectangle.Height;y+=24)g.DrawLine(grid,0,y,DisplayRectangle.Width,y);
        void TextAt(string t,int x,int y,int w,Color c)
        {
            using var brush=new SolidBrush(c);
            using var fmt=new StringFormat{Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap};
            g.DrawString(t,Font,brush,new RectangleF(x,y,w,25),fmt);
        }
        if(!Graph.IsRepresentable){TextAt(Graph.UnrepresentableReason??"仅代码编辑",14,22,Width-30,Gold);return;}
        using var flow=new Pen(Gold,2){EndCap=LineCap.ArrowAnchor};
        using var data=new Pen(Cyan,2);
        using var fill=new SolidBrush(Color.FromArgb(42,49,57));
        using var port=new SolidBrush(Cyan);
        TextAt("数据  ·  拖动蓝色端口连接参数",20,20,270,Cyan);
        TextAt("触发   "+Graph.On,305,20,210,Gold);
        Point last=new(409,45);
        foreach(var n in Graph.Nodes.Where(n=>n.Kind=="action"))
        {
            var r=Box(n);g.DrawBezier(flow,last,new(last.X,last.Y+25),new(r.X+106,r.Y-25),new(r.X+106,r.Top));last=new(r.X+106,r.Bottom);
        }
        void Line(OrcxGraphNode n,Point to)
        {
            var r=Box(n);g.DrawBezier(data,new Point(r.Right,r.Y+32),new(r.Right+50,r.Y+32),new(to.X-50,to.Y),to);
        }
        foreach(var edge in Graph.Edges)
            if(Graph.Nodes.FirstOrDefault(n=>n.Id==edge.FromNodeId) is {} src&&pins.TryGetValue((edge.ToNodeId,edge.ToPort),out var dest))Line(src,dest);
        if(wire!=null)Line(wire,pointer);
        foreach(var n in Graph.Nodes)
        {
            var r=Box(n);g.FillRectangle(fill,r);g.DrawRectangle(n==Selected?Pens.White:grid,r);
            bool act=n.Kind=="action";
            TextAt(act?Catalog.FirstOrDefault(a=>a.Op==n.Op)?.Title??n.Op:n.Kind=="bind"?"取值":"常量",r.X+11,r.Y+8,190,act?Gold:Cyan);
            if(!act){TextAt(n.Op,r.X+10,r.Y+34,190,Color.White);g.FillEllipse(port,r.Right-6,r.Y+26,12,12);}
            foreach(var kv in n.Args)
            {
                var p=pins[(n.Id,kv.Key)];g.FillEllipse(port,p.X-5,p.Y-5,10,10);
                var edge=Graph.Edges.FirstOrDefault(x=>x.ToNodeId==n.Id&&x.ToPort==kv.Key);
                var v=edge==null?kv.Value:Graph.Nodes.FirstOrDefault(x=>x.Id==edge.FromNodeId)?.Op;
                TextAt(kv.Key+"    "+v,p.X+12,p.Y-10,193,edge==null?Color.White:Cyan);
            }
        }
    }
    Point Local(MouseEventArgs e)=>new(e.X-AutoScrollPosition.X,e.Y-AutoScrollPosition.Y);
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);var p=Local(e);
        Selected=Graph.Nodes.LastOrDefault(n=>Rectangle.Inflate(Box(n),8,0).Contains(p));Invalidate();
        if(Selected is not {} node)return;
        var r=Box(node);
        if(e.Clicks==2){
            if(node.Kind!="action"){
                var value=Ask("数据","数值或取值表达式",node.Op);
                if(value.Length>0){node.Op=value;Commit();}
            }else{
                var key=node.Args.Keys.FirstOrDefault(k=>Math.Abs(p.Y-pins[(node.Id,k)].Y)<14);
                key??=Ask("添加参数","参数名","");
                if(key.Length==0)return;
                var value=Ask("参数",key,node.Args.GetValueOrDefault(key,""));
                if(value.Length>0){
                    Graph.Edges.RemoveAll(x=>x.ToNodeId==node.Id&&x.ToPort==key);
                    node.Args[key]=value;Commit();
                }
            }
            return;
        }
        if(node.Kind!="action"&&p.X>=r.Right-14)wire=node;else moving=node;
        offset=new(p.X-r.X,p.Y-r.Y);pointer=p;Capture=true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);pointer=Local(e);
        if(moving!=null){positions[moving.Id]=new(Math.Max(12,pointer.X-offset.X),Math.Max(52,pointer.Y-offset.Y));moving.X=positions[moving.Id].X;moving.Y=positions[moving.Id].Y;LayoutNodes();}
        if(wire!=null)Invalidate();
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);var p=Local(e);
        if(wire!=null)foreach(var pin in pins.ToArray())
            if(Math.Abs(pin.Value.X-p.X)<18&&Math.Abs(pin.Value.Y-p.Y)<16){
                Connect(wire,Graph.Nodes.First(n=>n.Id==pin.Key.id),pin.Key.key);break;
            }
        moving=wire=null;Capture=false;Invalidate();
    }
}
