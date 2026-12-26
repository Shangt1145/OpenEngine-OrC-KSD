using Kards.Ui.OrcxBridge;
using System.Globalization;
namespace OrC.Studio;

internal sealed partial class FlowCanvas
{
    sealed record Choice(string Caption,Action Run,string Alias="",string Group="");
    string category="",caption="";
    static readonly Color Ink=Color.FromArgb(23,29,36),Raised=Color.FromArgb(39,49,60);
    readonly Panel palette=new(){BackColor=Raised,Width=318,Height=292,Padding=new Padding(8),Visible=false};
    readonly TextBox search=new(){Dock=DockStyle.Top,BorderStyle=BorderStyle.None,BackColor=Ink,ForeColor=Color.White,PlaceholderText="搜索事件、动作、目标…"};
    readonly ListBox results=new(){Dock=DockStyle.Fill,BorderStyle=BorderStyle.None,DrawMode=DrawMode.OwnerDrawFixed,ItemHeight=28,BackColor=Raised,ForeColor=Color.White,IntegralHeight=false};
    readonly Label heading=new(){Dock=DockStyle.Top,Height=26,ForeColor=Cyan};
    readonly TextBox editor=new(){Visible=false,BorderStyle=BorderStyle.None,BackColor=Color.FromArgb(54,72,88),ForeColor=Color.White};
    readonly List<Choice> choices=new();
    Func<string,bool>? accept;
    (OrcxGraphNode Node,string Key)? reverse;
    bool rightClick;
    Point startScreen;
    static string LabelOf(string t)=>t switch{"number"=>"数值","entity"=>"目标","seat"=>"玩家","bool"=>"布尔","string"=>"文本",_=>t};
    static string PinType(OrcxActionPinInfo? pin)=>pin==null?"any":
        pin.Type=="entity"&&pin.Name.Contains("seat",StringComparison.OrdinalIgnoreCase)?"seat":pin.Type;
    OrcxActionInfo? Info(OrcxGraphNode n)=>Catalog.FirstOrDefault(a=>a.Op==n.Op);
    string InputType(OrcxGraphNode node,string key)=>PinType(Info(node)?.Pins.FirstOrDefault(p=>p.Name==key));
    static string ValueTypeOf(string value){
        if(value.StartsWith("$event."))return fields.FirstOrDefault(f=>f.Reference==value).Type??"any";
        if(value is "$enemySeat" or "$ownerSeat")return "seat";
        if(value is "$self" or "$enemyHq" or "$ownerHq"||value.StartsWith("$select("))return "entity";
        if(value.StartsWith('$'))return "any";
        if(long.TryParse(value,NumberStyles.Integer,CultureInfo.InvariantCulture,out _))return "number";
        return bool.TryParse(value,out _)?"bool":"string";
    }
    static bool Compatible(string dest,string value){
        var type=ValueTypeOf(value);
        return dest==type||dest=="any"||type=="any"||dest is not ("entity" or "seat" or "number" or "bool" or "string");
    }
    static Color PinColor(string type)=>type switch{"number"=>Color.FromArgb(130,218,149),"bool"=>Color.Salmon,"seat"=>Color.Plum,"string"=>Color.Khaki,_=>Cyan};
    static readonly IReadOnlyList<OrcxTriggerInfo> triggers=EventCatalog().DistinctBy(x=>x.Value).ToArray();
    internal static string TriggerName(string? on)=>on switch{
        "deploy"=>"部署时","turn_start" or "turnStart"=>"回合开始","turn_end" or "turnEnd"=>"回合结束",
        "destruction"=>"亡计 · 自身被消灭时","friendly_destroyed"=>"友方单位被消灭时","friendly_drawn" or "card.drawn"=>"友方抽牌时",
        "order"=>"指令结算时","static"=>"常驻效果",
        _=>triggers.FirstOrDefault(t=>t.Value==on)?.Label.Split('（')[0]??"自定义时机"};
    internal string NodeName(OrcxGraphNode n)=>n.Kind=="action"?Info(n)?.Title??"自定义动作":LabelOf(ValueTypeOf(n.Op));
    string PinName(OrcxGraphNode n,string key)=>Info(n)?.Pins.FirstOrDefault(p=>p.Name==key)?.Label??"参数";
    static readonly (string Code,string Text)[] comparisons=[("!=","不等于"),("==","等于"),(">=","大于等于"),("<=","小于等于"),(">","大于"),("<","小于")];
    static string Compare(string op)=>comparisons.FirstOrDefault(p=>p.Code==op).Text??op;
    static string Pretty(string value)=>value switch{
        "$enemyHq"=>"敌方总部","$ownerHq"=>"我方总部","$self"=>"自身","$ownerSeat"=>"我方","$enemySeat"=>"敌方","true"=>"是","false"=>"否",
        _ when value.StartsWith("$event.")=>fields.FirstOrDefault(f=>f.Reference==value).Name??"事件值",
        _ when value.StartsWith('$')=>targets.FirstOrDefault(t=>t.Value==value).Label??"自定义引用",_=>value};
    void SetupPalette(){
        Controls.Add(palette);Controls.Add(editor);
        palette.Controls.Add(results);palette.Controls.Add(search);palette.Controls.Add(heading);
        results.DrawItem+=(_,e)=>{
            if(e.Index<0||e.Index>=results.Items.Count)return;
            bool hot=e.State.HasFlag(DrawItemState.Selected);
            using var brush=new SolidBrush(hot?Color.FromArgb(45,80,86):Raised);
            e.Graphics.FillRectangle(brush,e.Bounds);
            TextRenderer.DrawText(e.Graphics,((Choice)results.Items[e.Index]).Caption,Font,Rectangle.Inflate(e.Bounds,-6,0),hot?Cyan:Color.Gainsboro,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
        };
        search.TextChanged+=(_,_)=>Filter();
        search.KeyDown+=(_,e)=>{
            if(e.KeyCode==Keys.Escape&&category!=""){category="";search.Clear();Filter();}
            else if(e.KeyCode==Keys.Escape)CloseOverlay();
            else if(e.KeyCode==Keys.Enter)Choose();
            else if(e.KeyCode is Keys.Down or Keys.Up&&results.Items.Count>0)
                results.SelectedIndex=Math.Clamp(results.SelectedIndex+(e.KeyCode==Keys.Down?1:-1),0,results.Items.Count-1);
            else return;
            e.SuppressKeyPress=true;
        };
        results.MouseMove+=(_,e)=>{int i=results.IndexFromPoint(e.Location);if(i>=0&&results.SelectedIndex!=i)results.SelectedIndex=i;};
        results.MouseClick+=(_,e)=>{if(results.IndexFromPoint(e.Location)>=0)Choose();};
        results.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Enter)Choose();if(e.KeyCode==Keys.Escape&&category!=""){category="";search.Clear();Filter();}
            else if(e.KeyCode==Keys.Escape)CloseOverlay();};
        editor.KeyDown+=(_,e)=>{
            if(e.KeyCode==Keys.Enter){FinishEdit();e.SuppressKeyPress=true;}
            if(e.KeyCode==Keys.Escape){CloseOverlay();e.SuppressKeyPress=true;}
        };
        editor.LostFocus+=(_,_)=>{if(editor.Visible)FinishEdit();};
    }
    void Filter(){
        var q=search.Text.Trim();
        results.BeginUpdate();results.Items.Clear();
        if(q.Length==0){
            if(category!="")results.Items.Add(new Choice("‹  返回分类",()=>{category="";Filter();},"","nav"));
            foreach(var c in choices.Where(x=>x.Group==category))results.Items.Add(c);
            if(category=="")foreach(var g in choices.Where(x=>x.Group!=""&&x.Group!="事件入口").GroupBy(x=>x.Group))
                results.Items.Add(new Choice($"›  {g.Key}    ·    {g.Count()}",()=>{category=g.Key;Filter();},"","nav"));
        }else{
            var terms=q.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            foreach(var c in choices.Where(x=>terms.All(t=>(x.Caption+" "+x.Alias+" "+x.Group).Contains(t,StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(x=>x.Alias.Equals(q,StringComparison.OrdinalIgnoreCase)||x.Caption.StartsWith(q,StringComparison.OrdinalIgnoreCase)))
                results.Items.Add(c);
        }
        if(results.Items.Count>0)results.SelectedIndex=category!=""&&q==""&&results.Items.Count>1?1:0;
        results.EndUpdate();
        heading.Text=q!=""?$"搜索结果    ·    {results.Items.Count}":category==""?caption:$"{category}    ·    {results.Items.Count-1}";
        palette.Height=Math.Min(Height,70+Math.Clamp(results.Items.Count,2,14)*results.ItemHeight);
        palette.Top=Math.Min(palette.Top,Height-palette.Height);
        if(results.Items.Count==0)Message("未找到兼容节点，可换用动作 ID 搜索");
    }
    void Choose(){
        if(results.SelectedItem is not Choice item)return;
        if(item.Group!="nav")CloseOverlay();
        item.Run();if(item.Group=="nav")search.Focus();
    }
    internal void DismissPalette()=>palette.Hide();
    void CloseOverlay(){
        accept=null;editor.Hide();palette.Hide();Focus();
    }
    void ShowList(Point screen,string caption,List<Choice> list){
        category="";this.caption=caption;choices.Clear();choices.AddRange(list);
        heading.Text=caption+"    ·    "+list.Count;
        palette.Size=new(Math.Min(344,Width),Math.Min(315,Height));
        palette.Location=new(Math.Clamp(screen.X,0,Width-palette.Width),Math.Clamp(screen.Y,0,Height-palette.Height));
        palette.Show();palette.BringToFront();search.Clear();Filter();search.Focus();
    }
    internal bool FinishEdit(){
        if(accept==null)return true;
        if(!accept(editor.Text.Trim())){editor.BackColor=Color.Maroon;Message("输入无效 · 请修改，或按 Esc 取消");return false;}
        CloseOverlay();return true;
    }
    void Inline(Point world,string value,Func<string,bool> save,int width=158){
        accept=save;editor.BackColor=Color.FromArgb(51,78,95);editor.Text=value;
        var size=Math.Clamp((int)(width*zoom),125,Math.Max(125,Width));
        editor.SetBounds(Math.Clamp((int)(world.X*zoom)+pan.X,0,Math.Max(0,Width-size)),Math.Clamp((int)(world.Y*zoom)+pan.Y,0,Math.Max(0,Height-24)),size,24);
        editor.Show();editor.BringToFront();editor.Focus();editor.SelectAll();
    }
    static string Category(OrcxActionInfo a){
        var name=a.Op.ToLowerInvariant();
        if(name.Contains("damage")||name.Contains("heal")||name.Contains("destroy")||name.Contains("attack"))return "战斗与伤害";
        if(name.Contains("draw")||name.Contains("card")||name.Contains("discard")||name.Contains("deck"))return "手牌与牌库";
        if(name.Contains("move")||name.Contains("deploy")||name.Contains("summon")||name.Contains("place"))return "部署与移动";
        if(name.Contains("point")||name.Contains("cost")||name.Contains("credit"))return "资源与费用";
        if(name.Contains("buff")||name.Contains("keyword")||name.Contains("stat"))return "属性与关键词";
        return name.StartsWith("std.")?"其他动作":"扩展动作";
    }
    internal void SearchHere(){
        var p=PointToClient(Cursor.Position);
        OpenMenu(ClientRectangle.Contains(p)?p:new Point(Width/3,Height/3));
    }
    void OpenMenu(Point screen,OrcxGraphNode? data=null,OrcxGraphNode? after=null,bool exec=false){
        var p=Local(screen);
        var options=new List<Choice>();
        if(exec&&after!=null)
            options.Add(new("◇ 条件分支 · 当前动作",()=>ConditionMenu(after,screen)));
        if(!exec&&data==null){

            foreach(var t in triggers)
                options.Add(new("事件 · "+TriggerName(t.Value),()=>AddEvent(WireName(t.Value)),t.Value+" "+t.Label,"事件入口"));
            options.Add(new($"＋ 事件库    {triggers.Count} 种",()=>EventMenu(screen,true)));
            options.Add(new("◇ 流程控制",()=>FlowMenu(screen)));
            options.Add(new("＋ 常量    数值 / 文本",()=>CreateAt("const","1",p)));
            options.Add(new("◎ 目标选择器",()=>Sources(screen,null,"","entity")));
            if(Selected is {Kind:"action"} n){
                options.Add(new("◇ 条件分支    当前动作",()=>ConditionMenu(n,screen)));
                foreach(var k in n.Args.Keys.Where(k=>inputs.ContainsKey((n.Id,k)))){
                    var port=k;
                    options.Add(new("断开 · "+PinName(n,port),()=>Disconnect(n,port)));
                }
                foreach(var optional in Info(n)?.Pins.Where(x=>!n.Args.ContainsKey(x.Name))??[])
                    options.Add(new("参数 · "+optional.Label,()=>{n.Args[optional.Name]=DefaultValue(optional);Commit();}));
            }
        }
        foreach(var action in Catalog){
            if(data!=null){
                foreach(var pin in action.Pins.Where(x=>Compatible(PinType(x),data.Op)))
                    options.Add(new($"{action.Title} › {pin.Label}",()=>CreateAt("action",action.Op,p,data,pin.Name),action.Op,Category(action)));
            }else options.Add(new(action.Title,()=>CreateAt("action",action.Op,p,null,"",exec,after),action.Op,Category(action)));
        }
        ShowList(screen,data!=null?"接收 · "+LabelOf(ValueTypeOf(data.Op)):exec?"下一步":"创建节点",options);
    }
    static string DefaultValue(OrcxActionPinInfo pin)=>PinType(pin) switch{"number"=>"1","seat"=>"$ownerSeat","entity"=>"$self","bool"=>"true",_=>"值"};
    void CreateAt(string kind,string op,Point p,OrcxGraphNode? from=null,string key="",bool exec=false,OrcxGraphNode? after=null){
        if(!Graph.IsRepresentable)return;
        var n=new OrcxGraphNode{Id=Guid.NewGuid().ToString("N"),Kind=kind,Op=op,X=p.X,Y=p.Y};
        if(kind=="action"&&Info(n) is {} info)foreach(var pin in info.Pins.Where(x=>x.Required))n.Args[pin.Name]=DefaultValue(pin);
        if(from!=null){
            n.Args[key]=from.Op;
            if(from.Id.Length>0)
            Graph.Edges.Add(new(){FromNodeId=from.Id,ToNodeId=n.Id,ToPort=key});
        }
        if(exec)Graph.Nodes.Insert(after==null?0:Graph.Nodes.IndexOf(after)+1,n);
        else Graph.Nodes.Add(n);
        Pick(n);Commit();Reveal(n);
    }
    static readonly (string Label,string Value)[] targets=[
        ("敌方总部","$enemyHq"),("我方总部","$ownerHq"),("自身","$self"),("我方玩家","$ownerSeat"),("敌方玩家","$enemySeat"),
        ("敌方单位 · 玩家选择","$select(side=enemy;type=unit;count=1;pick=player)"),
        ("友方单位 · 玩家选择","$select(side=friendly;type=unit;count=1;pick=player)"),
        ("任意单位 · 玩家选择","$select(side=any;type=unit;count=1;pick=player)"),
        ("敌方单位 · 随机","$select(side=enemy;type=unit;count=1;pick=random)")];
    void Sources(Point screen,OrcxGraphNode? dest,string key,string type){
        var p=Local(screen);var options=new List<Choice>();
        void Supply(string value){
            if(dest!=null&&!Compatible(type,value))return;
            var n=new OrcxGraphNode{Id=Guid.NewGuid().ToString("N"),Kind=value.StartsWith("$select(")?"bind":"const",Op=value,X=p.X-210,Y=p.Y-32};
            Graph.Nodes.Add(n);Pick(n);
            if(dest!=null)Connect(n,dest,key);else Commit();
            Reveal(n);
        }
        if(dest!=null)foreach(var s in sockets.Where(s=>Compatible(type,s.Reference)))
            options.Add(new("事件 · "+s.Name,()=>LinkContext(s.Reference,dest,key)));
        foreach(var t in targets.Where(x=>Compatible(type,x.Value)))options.Add(new(t.Label,()=>Supply(t.Value),t.Value));
        foreach(var value in new[]{"1","true","false","文本"}.Where(v=>Compatible(type,v)))
            options.Add(new("常量 · "+LabelOf(ValueTypeOf(value))+"    "+Pretty(value),()=>Supply(value)));
        if(dest!=null){
            foreach(var n in Graph.Nodes.Where(x=>x.Kind!="action"&&Compatible(type,x.Op)))
                options.Add(new("已有节点 · "+Pretty(n.Op),()=>Connect(n,dest,key)));
        }
        ShowList(screen,"连接 · "+LabelOf(type),options);
    }
    void Disconnect(OrcxGraphNode node,string key){
        var src=inputs[(node.Id,key)];
        Graph.Edges.RemoveAll(e=>e.ToNodeId==node.Id&&e.ToPort==key);
        var pin=Info(node)?.Pins.FirstOrDefault(p=>p.Name==key);
        node.Args[key]=src.Kind=="const"?src.Op:pin==null?"$self":DefaultValue(pin);
        RemoveOrphan(src);Commit();Pick(node);
    }
    void RemoveOrphan(OrcxGraphNode? src){
        if(src==null||Graph.Edges.Any(e=>e.FromNodeId==src.Id))return;
        Graph.Nodes.Remove(src);selection.Remove(src.Id);
        foreach(var group in Graph.Groups)group.NodeIds.Remove(src.Id);
        Graph.Groups.RemoveAll(g=>g.NodeIds.Count==0);
        if(Selected==src)Selected=null;
    }
    void ConditionMenu(OrcxGraphNode n,Point at){
        if(n.RawCondition!=null){Message("复合条件请在源码中修改");return;}
        var options=new List<Choice>();
        void Preset(string text,string op){
            options.Add(new(text,()=>{n.Condition=new(){Lhs="$ownerSeat",Op=op,Rhs="$enemySeat"};Commit();}));
        }
        options.Add(new("编辑条件",()=>Branch(n)));
        Preset("我方与敌方席位不同","!=");
        foreach(var s in sockets.Where(x=>x.Type is "number" or "bool" or "seat")){
            string rhs=s.Type switch{"seat"=>"$ownerSeat","number"=>"0",_=>"true"};
            string op=s.Type=="number"?">":"==";
            options.Add(new($"{s.Name} {Compare(op)} {Pretty(rhs)}",()=>{
                n.Condition=new(){Lhs=s.Reference,Op=op,Rhs=rhs};Commit();
            }));
        }
        if(n.Condition is {} c){
            var inverse=c.Op switch{"=="=>"!=", "!="=>"==",">"=>"<=","<"=>">=",">="=>"<","<="=>">",_=>""};
            if(inverse.Length>0)options.Add(new("反转判断    "+Compare(inverse),()=>{c.Op=inverse;Commit();}));
            options.Add(new("移除条件    始终执行",()=>{n.Condition=null;Commit();}));
        }
        ShowList(at,"条件成立执行，否则跳过",options);
    }
    internal void EditBranch(){
        if(Selected is {Kind:"action"} n)ConditionMenu(n,new Point(Width/3,48));else Message("请先选择执行动作，再添加条件");
    }
    void Branch(OrcxGraphNode node){
        if(node.RawCondition!=null){Message("复合条件请在代码中修改");return;}
        var r=Box(node);
        var c=node.Condition;
        if(c!=null)r=Gate(node);
        if(c!=null&&(Pretty(c.Lhs).Contains(' ')||Pretty(c.Rhs).Contains(' '))){Message("复合目标条件请在源码页编辑");return;}
        Inline(new(r.X,r.Bottom-26),c==null?"我方 不等于 敌方":$"{Pretty(c.Lhs)} {Compare(c.Op)} {Pretty(c.Rhs)}",value=>{
            if(value.Length==0){node.Condition=null;Commit();return true;}
            var parts=value.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            if(parts.Length!=3)return false;
            string Operand(string text,string? old){
                if(old!=null&&Pretty(old)==text)return old;
                return text switch{"我方"=>"$ownerSeat","敌方"=>"$enemySeat","是"=>"true","否"=>"false",
                    _=>targets.FirstOrDefault(t=>t.Label==text).Value??text};
            }
            parts[0]=Operand(parts[0],c?.Lhs);parts[2]=Operand(parts[2],c?.Rhs);
            parts[1]=comparisons.FirstOrDefault(p=>p.Text==parts[1]).Code??parts[1];
            if(parts[1] is not ("==" or "!=" or ">=" or "<=" or ">" or "<"))return false;
            node.Condition=new(){Lhs=parts[0],Op=parts[1],Rhs=parts[2]};Commit();return true;
        },240);
        Message("成立执行当前动作，否则跳过 · 例如 我方 不等于 敌方 · 清空移除条件");
    }
    void PickTarget(OrcxGraphNode node){
        var options=new List<Choice>();
        foreach(var target in targets.Where(t=>ValueTypeOf(t.Value)==ValueTypeOf(node.Op)))
            options.Add(new(target.Label,()=>{
                node.Op=target.Value;node.Kind=target.Value.StartsWith("$select(")?"bind":"const";Commit();
            }));
        if(options.Count==0){Message("自定义引用请在源码页编辑");return;}
        ShowList(new Point(Width/3,48),"选择目标",options);
    }
    void Edit(OrcxGraphNode n,Point p){
        var box=Box(n);
        if(n.Kind!="action"){
            if(n.Op.StartsWith('$')){PickTarget(n);return;}
            Inline(new(box.X+8,box.Y+32),n.Op,v=>{
                if(v.Length==0||Graph.Edges.Where(x=>x.FromNodeId==n.Id).Any(e=>!Compatible(InputType(lookup[e.ToNodeId],e.ToPort),v)))return false;
                n.Op=v;Commit();return true;
            },196);return;
        }
        var key=KeysOf(n).FirstOrDefault(k=>Math.Abs(p.Y-pins[(n.Id,k)].Y)<14);
        if(key==null){Branch(n);return;}
        var value=inputs.GetValueOrDefault((n.Id,key))?.Op??n.Args.GetValueOrDefault(key,"");
        if(!n.Args.ContainsKey(key)){Message("绑定别名请编辑数据源");return;}
        if(value.StartsWith('$')){
            if(inputs.TryGetValue((n.Id,key),out var connected)){PickTarget(connected);return;}
            Sources(new Point(Width/3,48),n,key,InputType(n,key));return;
        }
        Inline(new(box.X+76,pins[(n.Id,key)].Y-10),value,v=>{
            if(v.Length==0||!Compatible(InputType(n,key),v))return false;
            var prior=inputs.GetValueOrDefault((n.Id,key));
            if(prior!=null&&prior.Kind=="const"&&Graph.Edges.Count(x=>x.FromNodeId==prior.Id)==1){
                prior.Op=v;
            }else{
                Graph.Edges.RemoveAll(x=>x.ToNodeId==n.Id&&x.ToPort==key);n.Args[key]=v;RemoveOrphan(prior);
            }
            Commit();return true;
        },132);
    }
    internal async Task CheckPalette(Action<string> shot){
        Point At(Point p)=>new((int)Math.Round(p.X*zoom)+pan.X,(int)Math.Round(p.Y*zoom)+pan.Y);
        void Pull(Point start,Point end){
            Press(At(start),MouseButtons.Left,1,false);Drag(At(end));Release(At(end));
        }
        void Find(string text){
            search.Text=text;
            if(!palette.Visible||results.Items.Count==0)throw new Exception("找不到节点 "+text);
        }
        var first=Graph.Nodes.First(n=>n.Kind=="action");
        var screen=new Point(Width/3,48);
        Press(screen,MouseButtons.Right,1,false);Release(screen);
        Find("伤害");await Task.Delay(230);shot("search");CloseOverlay();
        Pull(Out(first),new Point(303,320));
        Find("std.damage");Choose();
        var second=Selected!;
        if(second.Op!="std.damage"||first==second)throw new Exception("执行节点创建失败");
        Edit(second,pins[(second.Id,"amount")]);editor.Text="16";
        if(!FinishEdit()||second.Args["amount"]!="16")throw new Exception("数值未写回");
        Edit(second,pins[(second.Id,"target")]);Find("敌方总部");Choose();
        Disconnect(second,"target");
        if(second.Args["target"]!="$enemyHq")throw new Exception("中文选择目标失败");
        EditBranch();Find("我方与敌方");Choose();
        if(second.Condition?.Op!="!=")throw new Exception("分支菜单未生效");
        Branch(second);editor.Text="我方 不等于 敌方";
        if(!FinishEdit()||second.Condition==null)throw new Exception("条件写入失败");
        Pull(pins[(first.Id,"amount")],new Point(234,122));
        if(choices.Any(c=>c.Caption.Contains("总部")))throw new Exception("数字引脚接受了总部");
        Find("数值");Choose();
        var number=Selected!;
        Edit(number,Box(number).Location);editor.Text="4";FinishEdit();
        Connect(number,first,"target");
        if(Graph.Edges.Count!=1)throw new Exception("类型检查未阻止非法连接");
        Pull(new Point(Box(number).Right,Box(number).Y+32),new Point(248,270));
        Find("std.damage");
        if(choices.Any(c=>c.Caption.Contains("对谁")))throw new Exception("输出引脚筛选失败");
        CloseOverlay();Arrange();
        CheckGestures();
        first=Graph.Nodes.First(n=>n.Kind=="action");
        Pull(pins[(first.Id,"target")],new Point(226,340));
        await Task.Delay(240);shot("selector");Find("敌方总部");Choose();
        if(Graph.Edges.Count!=2||Selected?.Op!="$enemyHq")throw new Exception("目标选择未生效");
        Disconnect(first,"target");
        if(Graph.Edges.Count!=1||first.Args["target"]!="$enemyHq")throw new Exception("断开未保留值");
        History(false);
        Pick(null);Fit();
    }
}
