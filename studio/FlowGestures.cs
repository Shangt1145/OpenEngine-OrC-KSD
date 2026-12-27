using Kards.Ui.OrcxBridge;
namespace OrC.Studio;

internal sealed partial class FlowCanvas
{
    internal Action LayoutEdited=()=>{};
    OrcxGraphHistory history=new(100);
    readonly HashSet<string> selection=new();
    OrcxEffectGraph? clip;
    Point pan,anchor,previous,execSource;
    float zoom=1;
    bool boxing,panning,executing,dragged;
    OrcxGraphNode? source;

    Rectangle Marquee=>Rectangle.FromLTRB(Math.Min(anchor.X,pointer.X),Math.Min(anchor.Y,pointer.Y),Math.Max(anchor.X,pointer.X),Math.Max(anchor.Y,pointer.Y));
    Point Local(Point p)=>new((int)Math.Round((p.X-pan.X)/zoom),(int)Math.Round((p.Y-pan.Y)/zoom));
    internal void Pick(OrcxGraphNode? node){
        selection.Clear();Selected=node;if(node!=null)selection.Add(node.Id);Invalidate();
    }
    void ResetInteraction(){
        Pick(null);positions.Clear();moving=wire=source=null;
        draggingEvent=boxing=panning=executing=dragged=false;Capture=false;
    }
    void Reveal(OrcxGraphNode n){
        var r=Box(n);
        if(r.Bottom*zoom+pan.Y>Height-40||r.Top*zoom+pan.Y<0)pan.Y=Height/2-(int)((r.Y+r.Height/2)*zoom);
        if(r.Right*zoom+pan.X>Width||r.Left*zoom+pan.X<0)pan.X=Width/2-(int)((r.X+r.Width/2)*zoom);
        Invalidate();
    }
    internal void Fit(){
        var nodes=Graph.Nodes.Where(n=>selection.Count==0||selection.Contains(n.Id)).ToArray();
        var bounds=nodes.Select(VisibleBox).DefaultIfEmpty(new Rectangle(0,0,540,280)).Aggregate(Rectangle.Union);
        if(selection.Count==0)bounds=Rectangle.Union(bounds,BoundsOfChain());
        zoom=Math.Clamp(Math.Min((Width-50f)/bounds.Width,(Height-90f)/bounds.Height),.32f,1.35f);
        pan=new(Width/2-(int)((bounds.X+bounds.Width/2)*zoom),Height/2-12-(int)((bounds.Y+bounds.Height/2)*zoom));
        Invalidate();
    }
    internal void ZoomAt(Point p,int delta){
        var world=Local(p);zoom=Math.Clamp(zoom*(delta>0?1.12f:1/1.12f),.12f,2.4f);
        pan=new(p.X-(int)(world.X*zoom),p.Y-(int)(world.Y*zoom));Invalidate();
    }
    protected override void OnMouseWheel(MouseEventArgs e)=>ZoomAt(e.Location,e.Delta);
    Rectangle FolderBox(OrcxGraphGroup folder){
        var r=folder.NodeIds.Where(positions.ContainsKey).Where(lookup.ContainsKey).Select(id=>Box(lookup[id])).DefaultIfEmpty(new Rectangle(0,0,180,20)).Aggregate(Rectangle.Union);
        return new(r.Left-12,r.Top-34,folder.Collapsed?224:r.Width+24,folder.Collapsed?32:r.Height+48);
    }
    OrcxGraphGroup? Fold(OrcxGraphNode n)=>Graph.Groups.Find(f=>f.Collapsed&&f.NodeIds.Contains(n.Id));
    bool Hidden(OrcxGraphNode n)=>Fold(n)!=null;
    Rectangle VisibleBox(OrcxGraphNode n)=>Fold(n) is {} f?FolderBox(f):Box(n);
    internal void Group(string title){
        if(selection.Count==0||string.IsNullOrWhiteSpace(title))return;
        foreach(var f in Graph.Groups)f.NodeIds.RemoveAll(selection.Contains);
        Graph.Groups.RemoveAll(f=>f.NodeIds.Count==0);
        OrcxEffectGraphGroups.CreateGroup(Graph,title,selection);Commit(false);
    }
    internal void Ungroup(){
        foreach(var f in Graph.Groups.Where(f=>f.NodeIds.Any(selection.Contains)).ToArray())
            OrcxEffectGraphGroups.Ungroup(Graph,f.Id);
        Commit(false);
    }
    internal void History(bool redo){
        var state=redo?history.Redo():history.Undo();
        if(state==null)return;
        var entry=state.Nodes.Last();
        if(entry.Kind=="editor-entry"){
            Gates.Clear();
            foreach(var (id,pos) in entry.Args){
                var parts=pos.Split(',');Gates[id]=new(int.Parse(parts[0]),int.Parse(parts[1]));
            }
            EntryPosition=new((int)entry.X,(int)entry.Y);state.Nodes.Remove(entry);
        }
        Graph=state;ResetInteraction();LayoutNodes();Changed();
    }
    internal void CopyNodes(){
        if(selection.Count==0)return;
        clip=OrcxEffectGraphSerializer.Clone(Graph);
        var ids=new HashSet<string>(selection);
        foreach(var edge in clip.Edges)if(ids.Contains(edge.ToNodeId))ids.Add(edge.FromNodeId);
        clip.Nodes.RemoveAll(n=>!ids.Contains(n.Id));
        clip.Edges.RemoveAll(e=>!ids.Contains(e.FromNodeId)||!ids.Contains(e.ToNodeId));
        clip.Groups.RemoveAll(g=>!g.NodeIds.All(ids.Contains));
        Message($"已复制 {ids.Count} 个节点");
    }
    internal void PasteNodes(){
        if(clip==null||!Graph.IsRepresentable)return;
        var copy=OrcxEffectGraphSerializer.Clone(clip);
        var map=copy.Nodes.ToDictionary(n=>n.Id,_=>Guid.NewGuid().ToString("N"));
        var dy=copy.Nodes.Max(n=>n.Y+HeightOf(n))-copy.Nodes.Min(n=>n.Y)+60;
        selection.Clear();
        foreach(var n in copy.Nodes){
            n.Id=map[n.Id];n.Y+=dy;
            while(Graph.Nodes.Any(x=>Math.Abs(x.X-n.X)<220&&Math.Abs(x.Y-n.Y)<Math.Max(HeightOf(n),HeightOf(x))+20))n.Y+=dy;
            Graph.Nodes.Add(n);selection.Add(n.Id);Selected=n;
        }
        foreach(var e in copy.Edges){e.FromNodeId=map[e.FromNodeId];e.ToNodeId=map[e.ToNodeId];Graph.Edges.Add(e);}
        foreach(var f in copy.Groups)OrcxEffectGraphGroups.CreateGroup(Graph,f.Title,f.NodeIds.Select(id=>map[id])).Collapsed=f.Collapsed;
        Commit();Fit();
    }
    internal void Rewire(OrcxGraphNode? after,OrcxGraphNode next){
        if(next.Kind!="action"||after==next||after!=null&&after.Kind!="action")return;
        Graph.Nodes.Remove(next);Graph.Nodes.Insert(after==null?0:Graph.Nodes.IndexOf(after)+1,next);
        Commit();Message("已调整执行顺序，其余步骤自动接续");
    }
    static void DrawFlow(Graphics g,Pen line,Point a,Point b){
        if(b.Y>a.Y)g.DrawBezier(line,a,new(a.X,a.Y+28),new(b.X,b.Y-28),b);
        else{
            int x=Math.Max(a.X,b.X)+144;
            g.DrawLines(line,new Point[]{a,new(a.X,a.Y+18),new(x,a.Y+18),new(x,b.Y-18),new(b.X,b.Y-18),b});
        }
    }
    protected override bool ProcessCmdKey(ref Message msg,Keys keys){
        if(editor.Visible||palette.Visible)return base.ProcessCmdKey(ref msg,keys);
        switch(keys){
            case Keys.Space:SearchHere();break;
            case Keys.Control|Keys.Z: History(false);break;
            case Keys.Control|Keys.Y: case Keys.Control|Keys.Shift|Keys.Z:History(true);break;
            case Keys.Control|Keys.A:selection.UnionWith(Graph.Nodes.Select(n=>n.Id));Invalidate();break;
            case Keys.Control|Keys.C:CopyNodes();break;
            case Keys.Control|Keys.V:PasteNodes();break;
            case Keys.Control|Keys.G:Group(Ask("节点文件夹","名称","新建分组"));break;
            case Keys.Control|Keys.Shift|Keys.G:Ungroup();break;
            case Keys.Delete:RemoveNode();break;
            case Keys.F:Fit();break;
            case Keys.M:mapEnabled=!mapEnabled;Invalidate();break;
            case Keys.Home:Overview();break;
            case Keys.Escape:
                if(dragged)Commit(false);
                wire=moving=source=null;gateWire=null;movingLimit=false;movingGate=null;pulling=null;reverse=null;draggingEvent=rightClick=boxing=executing=dragged=panning=Capture=false;
                Cursor=Cursors.Default;Pick(null);break;
            default:return base.ProcessCmdKey(ref msg,keys);
        }
        return true;
    }
    bool Hit(Point p,Point c)=>Math.Abs(p.X-c.X)<=Math.Clamp(11/zoom,9,19)&&Math.Abs(p.Y-c.Y)<=Math.Clamp(10/zoom,8,11);
    Point In(OrcxGraphNode n)=>new(Box(n).X+106,Box(n).Top);
    Point Out(OrcxGraphNode n)=>new(Box(n).X+106,Box(n).Bottom);
    internal void Press(Point screen,MouseButtons button,int clicks,bool multi){
        if(!FinishEdit())return;
        if(button==MouseButtons.Left&&mapArea.Contains(screen)){
            CloseOverlay();pan=new(Width/2-(int)((screen.X-mapOrigin.X)*zoom/mapScale),Height/2-(int)((screen.Y-mapOrigin.Y)*zoom/mapScale));
            Invalidate();return;
        }
        if(button==MouseButtons.Left&&!ActivateAt(screen))return;
        CloseOverlay();reverse=null;startScreen=screen;rightClick=button==MouseButtons.Right;
        Focus();Capture=true;previous=screen;anchor=pointer=Local(screen);dragged=false;
        if(button is MouseButtons.Middle or MouseButtons.Right){panning=true;Cursor=Cursors.Hand;return;}
        if(!Graph.IsRepresentable){Capture=false;return;}
        var p=anchor;
        movingLimit=Graph.OncePerTurn&&Limit.Contains(p);
        if(movingLimit){Pick(null);return;}
        pulling=SocketHit(p);
        if(pulling!=null)return;
        gateWire=Graph.Nodes.Find(n=>n.Condition!=null&&!Hidden(n)&&Hit(p,new(Gate(n).X+106,Gate(n).Bottom)));
        if(gateWire!=null){executing=true;execSource=new(Gate(gateWire).X+106,Gate(gateWire).Bottom);return;}
        movingGate=Graph.Nodes.LastOrDefault(n=>n.Condition!=null&&!Hidden(n)&&Gate(n).Contains(p));
        if(movingGate!=null){Pick(movingGate);return;}
        if(Hit(p,Start)){source=null;executing=true;execSource=Start;return;}
        if(EntryBox.Contains(p)){Pick(null);draggingEvent=true;Cursor=Cursors.SizeAll;return;}
        if(!multi&&clicks==1)foreach(var pair in pins){
            if(Hit(pair.Value,p)&&!Hidden(lookup[pair.Key.id])&&lookup[pair.Key.id].Args.ContainsKey(pair.Key.key)){
                var nodeAtPin=lookup[pair.Key.id];
                if(ModifierKeys.HasFlag(Keys.Alt)){
                    if(inputs.ContainsKey(pair.Key))Disconnect(nodeAtPin,pair.Key.key);
                    else if(nodeAtPin.Args[pair.Key.key].StartsWith("$event.")){
                        var pin=Info(nodeAtPin)?.Pins.FirstOrDefault(x=>x.Name==pair.Key.key);
                        if(pin!=null){nodeAtPin.Args[pair.Key.key]=DefaultValue(nodeAtPin.Op,pin);Commit();}
                    }
                    Capture=false;return;
                }
                reverse=(nodeAtPin,pair.Key.key);return;
            }
        }
        source=Graph.Nodes.LastOrDefault(n=>!Hidden(n)&&n.Kind=="action"&&Hit(p,Out(n)));
        if(source!=null){executing=true;execSource=Out(source);return;}
        foreach(var f in Graph.Groups){
            var box=FolderBox(f);
            if(!box.Contains(p)||p.Y>box.Top+29)continue;
            if(!multi)selection.Clear();selection.UnionWith(f.NodeIds);
            moving=Selected=Graph.Nodes.Find(n=>f.NodeIds.Contains(n.Id));
            if(clicks==2){f.Collapsed=!f.Collapsed;moving=null;Commit(false);}
            Invalidate();return;
        }
        var node=Graph.Nodes.LastOrDefault(n=>!Hidden(n)&&Rectangle.Inflate(Box(n),8,0).Contains(p));
        if(node==null){if(!multi)Pick(null);boxing=true;return;}
        if(multi&&selection.Remove(node.Id)){Selected=null;Invalidate();return;}
        if(!multi&&!selection.Contains(node.Id))selection.Clear();
        selection.Add(node.Id);Selected=node;Invalidate();
        if(clicks==2){Capture=false;Edit(node,p);return;}
        if(node.Kind!="action"&&p.X>=Box(node).Right-14)wire=node;else moving=node;
    }
    protected override void OnMouseDown(MouseEventArgs e){
        base.OnMouseDown(e);Press(e.Location,e.Button,e.Clicks,(ModifierKeys&(Keys.Control|Keys.Shift))!=0);
    }
    internal void Drag(Point screen){
        if(panning){if(rightClick&&Math.Abs(screen.X-startScreen.X)+Math.Abs(screen.Y-startScreen.Y)<5)return;rightClick=false;pan.Offset(screen.X-previous.X,screen.Y-previous.Y);previous=screen;Invalidate();return;}
        var p=Local(screen);
        if(movingLimit){
            if(!dragged&&Math.Abs(screen.X-startScreen.X)+Math.Abs(screen.Y-startScreen.Y)<5)return;
            Gates[LimitKey]=new(Limit.X+p.X-pointer.X,Limit.Y+p.Y-pointer.Y);
            dragged=true;pointer=p;Invalidate();return;
        }
        if(movingGate!=null){
            var box=Gate(movingGate);
            if(!dragged&&Math.Abs(screen.X-startScreen.X)+Math.Abs(screen.Y-startScreen.Y)<5)return;
            Gates[movingGate.Id]=new(box.X+p.X-pointer.X,box.Y+p.Y-pointer.Y);
            pointer=p;dragged=true;Invalidate();return;
        }
        if(draggingEvent){
            if(!dragged&&Math.Abs(screen.X-startScreen.X)+Math.Abs(screen.Y-startScreen.Y)<5)return;
            EntryPosition=new(EntryPosition.X+p.X-pointer.X,EntryPosition.Y+p.Y-pointer.Y);pointer=p;dragged=true;Invalidate();return;
        }
        if(Hit(pointer,Start)!=Hit(p,Start))Invalidate();
        if(!Capture)Cursor=Hit(p,Start)||SocketHit(p)!=null||EntryBox.Contains(p)?Cursors.Hand:Cursors.Default;
        if(moving!=null&&p!=pointer){
            if(!dragged&&Math.Abs(p.X-anchor.X)+Math.Abs(p.Y-anchor.Y)<4)return;
            foreach(var n in Graph.Nodes.Where(n=>selection.Contains(n.Id))){
                var at=positions[n.Id];at.Offset(p.X-pointer.X,p.Y-pointer.Y);
                n.X=at.X;n.Y=at.Y;positions[n.Id]=at;
            }
            dragged=true;
            foreach(var id in selection){
                var n=lookup[id];int y=positions[id].Y+51;
                foreach(var key in KeysOf(n)){pins[(id,key)]=new(positions[id].X,y);y+=28;}
            }
            Invalidate();
        }
        pointer=p;
        if(pulling!=null||boxing||wire!=null||executing||reverse!=null)Invalidate();
    }
    protected override void OnMouseMove(MouseEventArgs e){base.OnMouseMove(e);Drag(e.Location);}
    internal void Release(Point screen){
        if(rightClick&&!ActivateAt(screen)){Capture=false;panning=rightClick=false;Cursor=Cursors.Default;return;}
        var p=Local(screen);
        if(boxing){
            pointer=p;
            foreach(var n in Graph.Nodes.Where(n=>Marquee.IntersectsWith(VisibleBox(n))))selection.Add(n.Id);
            Selected=Graph.Nodes.Find(n=>selection.Contains(n.Id));
        }
        Action? popup=null;
        if(movingLimit){if(!dragged)popup=()=>FlowMenu(screen);}
        else if(pulling is {} value){
            var pin=pins.FirstOrDefault(x=>Hit(x.Value,p)&&!Hidden(lookup[x.Key.id]));
            var gate=Graph.Nodes.Find(n=>n.Condition!=null&&Gate(n).Contains(p));
            if(pin.Key.id!=null)LinkContext(value,lookup[pin.Key.id],pin.Key.key);
            else if(gate?.Condition is {} c){
                if(Compatible(ValueTypeOf(c.Rhs),value)){c.Lhs=value;Commit();}
                else Message("请连接与比较值类型一致的事件数据");
            }
            else popup=()=>OpenMenu(screen,new OrcxGraphNode{Op=value});
        }
        else if(movingGate is {} gateNode){if(!dragged)popup=()=>ConditionMenu(gateNode,screen);}
        else if((draggingEvent&&!dragged)||(rightClick&&EntryBox.Contains(p)&&Graph.IsRepresentable))
            popup=()=>EventMenu(screen,false);
        else if(rightClick&&Graph.IsRepresentable){
            var hit=Graph.Nodes.LastOrDefault(n=>!Hidden(n)&&Box(n).Contains(p));
            if(hit!=null)Pick(hit);
            popup=()=>OpenMenu(screen);
        }
        if(executing){
            var to=Graph.Nodes.Find(n=>n.Kind=="action"&&!Hidden(n)&&Hit(p,In(n)));
            var origin=source;
            if(gateWire!=null)ReassignGate(gateWire,to);
            else if(to!=null)Rewire(origin,to);
            else if(!Hit(p,execSource))popup=()=>OpenMenu(screen,null,origin,true);
        }
        if(reverse is {} rev){
            var src=Graph.Nodes.Find(n=>n.Kind!="action"&&!Hidden(n)&&Hit(p,new(Box(n).Right,Box(n).Y+32)));
            if(SocketHit(p) is {} context)LinkContext(context,rev.Node,rev.Key);
            else if(src!=null)Connect(src,rev.Node,rev.Key);
            else popup=()=>Sources(screen,rev.Node,rev.Key,InputType(rev.Node,rev.Key));
        }
        if(wire is {} data){
            var hit=pins.FirstOrDefault(x=>Hit(p,x.Value)&&!Hidden(lookup[x.Key.id]));
            if(hit.Key.id!=null)Connect(data,lookup[hit.Key.id],hit.Key.key);
            else popup=()=>OpenMenu(screen,data);
        }
        gateWire=null;movingLimit=false;movingGate=null;pulling=null;reverse=null;draggingEvent=rightClick=false;
        if(dragged){
            if(!ModifierKeys.HasFlag(Keys.Shift)){
                int Snap(int v)=>(int)Math.Round(v/8d)*8;
                if(moving!=null){
                    var pos=positions[moving.Id];var dx=Snap(pos.X)-pos.X;var dy=Snap(pos.Y)-pos.Y;
                    foreach(var id in selection){
                        var pt=positions[id];pt.Offset(dx,dy);positions[id]=pt;
                        lookup[id].X=pt.X;lookup[id].Y=pt.Y;
                    }
                }
            }
            Commit(false);
        }
        moving=wire=source=null;boxing=executing=panning=dragged=false;
        Capture=false;Cursor=Cursors.Default;Invalidate();popup?.Invoke();
    }
    protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);Release(e.Location);}
    internal void CheckGestures()
    {
        Point ScreenAt(Point p)=>new((int)Math.Round(p.X*zoom)+pan.X,(int)Math.Round(p.Y*zoom)+pan.Y);
        void Send(Point from,Point to,MouseButtons button=MouseButtons.Left){
            Press(ScreenAt(from),button,1,false);Drag(ScreenAt(to));Release(ScreenAt(to));
        }
        var first=Graph.Nodes.First(n=>n.Kind=="action");
        var second=Graph.Nodes.Last(n=>n.Kind=="action");
        ZoomAt(new(220,180),1);
        Send(new(20,40),new(36,50),MouseButtons.Right);
        Send(Out(second),In(first));
        if(Graph.Nodes.First(n=>n.Kind=="action")!=second)throw new Exception("执行线未重接");
        Send(Start,In(first));
        if(Graph.Nodes.First(n=>n.Kind=="action")!=first)throw new Exception("入口未重接");
        Send(new(10,57),new(526,188));
        if(selection.Count!=2)throw new Exception("框选失败 "+selection.Count);
        var count=Graph.Nodes.Count;
        CopyNodes();PasteNodes();
        if(Graph.Nodes.Count!=count+2||Graph.Edges.Count!=2)throw new Exception("复制接线失败");
        History(false);History(true);History(false);
        if(Graph.Nodes.Count!=count||Graph.Edges.Count!=1)throw new Exception("历史记录错误");
        Send(new(10,57),new(526,188));
        Send(new(90,105),new(96,147));
        Group("目标与伤害");
        var group=Graph.Groups.Single();
        if(group.NodeIds.Count!=2)throw new Exception("分组失败");
        void Toggle(){
            var r=FolderBox(group);
            var p=ScreenAt(new(r.X+36,r.Y+8));Press(p,MouseButtons.Left,2,false);Release(p);
        }
        Toggle();if(!group.Collapsed)throw new Exception("折叠失败");
        Toggle();Pick(null);Fit();
    }
}
