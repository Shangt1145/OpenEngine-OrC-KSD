using System.Text.RegularExpressions;
using Kards.Ui.OrcxBridge;
using System.Diagnostics;
using System.Text.Json.Nodes;
namespace OrC.Studio;

public sealed partial class StudioMainForm
{
    readonly FlowCanvas _canvas=new();
    readonly List<string> eventNames=new();
    void SwitchEvent(int index){
        FocusEvent(index,false);
    }
    bool FocusEvent(int index,bool keepView){
        if(index<0||index>=eventNames.Count||!Flush())return false;
        _canvas.FocusLayer(index,keepView);_effect=index;RefreshEvents();return true;
    }
    readonly StudioCombo _trials=new(){Dock=DockStyle.Top,DropDownStyle=ComboBoxStyle.DropDownList};
    readonly PictureBox _preview=new(){Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom};
    readonly System.Windows.Forms.Timer _delay=new(){Interval=160};
    readonly Dictionary<string,string> _original=new();
    bool _sync,_graphDirty,_formDirty;
    int _effect;
    // Compilation folds constants into arguments. Keep the editor topology outside the runtime JSON.
    readonly Dictionary<int,(JsonObject Effect,OrcxEffectGraph Graph,Point Entry,Dictionary<string,Point> Gates)> _graphs=new();
    void RememberGraph(OrcxDiyDocument doc)
    {
        if(doc.GetEffectJson(_effect) is {} token)
            _graphs[_effect]=(token,_canvas.Graph,_canvas.EntryPosition,new(_canvas.Gates));
    }
    void Note(string text)=>_statusLabel.Text=text;
    Button Tool(string title, Action click)
    {
        var b=new CommandButton{Text=title,AutoSize=true,FlatStyle=FlatStyle.Flat,BackColor=PanelBg,ForeColor=Gold};
        b.Click+=(_,_)=>SafeRun(click);return b;
    }
    TabPage BuildGraph()
    {
        var tab=new TabPage("节点图"){BackColor=Bg};
        var bar=new FlowLayoutPanel{Dock=DockStyle.Top,Height=46,WrapContents=false,AutoScroll=true,Padding=new Padding(4,4,0,0)};
        _canvas.AddEvent=on=>SafeRun(()=>AddEvent(on));
        _canvas.ActivateChain=i=>FocusEvent(i,true);
        bar.Controls.Add(Tool("全图",_canvas.Overview));
        bar.Controls.Add(Tool("＋ 节点",_canvas.SearchHere));
        bar.Controls.Add(Tool("◇ 流程",_canvas.OpenFlow));
        bar.Controls.Add(Tool("撤销",()=>_canvas.History(false)));
        bar.Controls.Add(Tool("重做",()=>_canvas.History(true)));
        bar.Controls.Add(Tool("整理",_canvas.Arrange));
        bar.Controls.Add(MenuButton("更多",("分组    Ctrl+G",()=>_canvas.Group(Prompt("文件夹","名称","新建分组"))),
            ("解组",_canvas.Ungroup),("聚焦    F",_canvas.Fit),("前移",()=>_canvas.MoveStep(-1)),("后移",()=>_canvas.MoveStep(1)),
            ("删除",_canvas.RemoveNode),("还原本次编辑",()=>{_graphs.Remove(_effect);LoadGraph(_effect);})));
        bar.Controls.Add(Tool("应用",()=>Flush()));
        tab.Controls.Add(_canvas);tab.Controls.Add(eventTabs);tab.Controls.Add(bar);
        _canvas.Catalog=_actions;_canvas.Ask=Prompt;_canvas.Message=Note;
        _canvas.LayoutEdited=()=>{if(TryGetDiyDocument(out var doc,out _)&&doc is not null)RememberGraph(doc);_dirty=true;UpdateTitle();};
        _canvas.Changed=()=>{
            _graphDirty=true;Dirty();
            string label=$"{_effect+1} · {FlowCanvas.TriggerName(_canvas.Graph.On)}";
            if(_effect<eventNames.Count&&eventNames[_effect]!=label){
                _sync=true;try{eventNames[_effect]=label;RefreshEvents();}finally{_sync=false;}
            }
        };
        return tab;
    }
    TabPage BuildPreview()
    {
        var tab=new TabPage("实时预览"){BackColor=EditorBg};
        var controls=new Panel{Dock=DockStyle.Bottom,Height=148,Padding=new Padding(8)};
        foreach(var b in new[]{Tool("▶  一键试打",RunTrial),Tool("打开横屏组牌器",()=>OpenBuilder(false)),Tool("导入 PNG 插画",ImportArt)}){
            b.Dock=DockStyle.Bottom;b.AutoSize=false;b.Height=35;controls.Controls.Add(b);
        }
        controls.Controls.Add(_trials);_trials.DropDown+=(_,_)=>ReloadDecks();
        tab.Controls.Add(_preview);tab.Controls.Add(controls);return tab;
    }
    void ReloadDecks()
    {
        var name=_trials.SelectedItem?.ToString();
        _trials.Items.Clear();_trials.Items.Add("当前卡 × 20");
        foreach(var d in _service.ListV5Decks())_trials.Items.Add(d.Name);
        _trials.SelectedIndex=Math.Max(0,_trials.Items.IndexOf(name??""));
    }
    void Dirty(){_dirty=true;UpdateTitle();RefreshSoon();}
    void RefreshSoon(){_delay.Stop();_delay.Start();}
    void ConnectViews()
    {
        ReloadDecks();
        _editor.TextChanged+=(_,_)=>{ if(!_highlighting) RefreshSoon(); };
        _centerTabs.Deselected+=(_,e)=>{
            if(!_loading&&e.TabPageIndex==2&&!_graphDirty&&_canvas.Graph.IsRepresentable
                &&TryGetDiyDocument(out var doc,out var ignored)&&doc is not null)
                RememberGraph(doc);
        };
        _delay.Tick+=(_,_)=>{_delay.Stop();RefreshPreview();};
        FormClosed+=(_,_)=>{_delay.Dispose();foreach(var img in layers.Values)img.Dispose();_preview.Image?.Dispose();};
        foreach(var c in _formFields.Values.Append(_formBody))
            c.TextChanged+=(_,_)=>{if(!_sync&&!_loading&&_centerTabs.SelectedIndex==1){_formDirty=true;Dirty();}};
        _centerTabs.Deselecting+=(_,e)=>{if(!_loading&&!Flush())e.Cancel=true;};
        _centerTabs.Selecting+=(_,e)=>{
            if(_loading||e.TabPageIndex is not (1 or 2))return;
            // 新版 Orc 源码直接容错打开表单/节点图，不要求先写出可编译的完整卡牌。
            if(IsOrcMode)return;
            if(!TryGetDiyDocument(out var doc,out var error)||doc is null||doc.Root["head"] is not JsonObject){
                e.Cancel=true;Note("旧版 JSON .orcard 需要先修正格式才能打开表单和节点图 · "+(error.Length>0?error:"缺少卡牌 head"));
            }
        };
    }
    void SnapshotForm()
    {
        foreach(var k in _formFields.Keys)_original[k]=GetFormText(k);
        _original["body"]=_formBody.Text;_formDirty=false;
    }
    OrcxDiyDocument Draft()
    {
        if(IsOrcMode){_pendingOrcSource=null;var orcDoc=BuildOrcDraft(out var orcSource);_pendingOrcSource=orcSource;return orcDoc;}
        var doc=OrcxDiyDocument.Parse(_editor.Text);
        if(_formDirty){
            foreach(var k in _formFields.Keys){
                var value=GetFormText(k);
                if(value==_original[k])continue;
                if(k is "cost" or "opCost" or "attack" or "defense"){
                    if(!int.TryParse(value,out int n)||n<0)throw new InvalidDataException(k+" 必须是非负整数");
                    doc.SetHeadValue(k,n);
                }else if(k is "keywords" or "unitTypes"){
                    if(doc.Head[k] is JsonArray arr&&arr.Any(x=>x is not JsonValue))throw new InvalidDataException("复杂字段请在代码中修改");
                    doc.SetHeadValue(k,new JsonArray(value.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Select(x=>(JsonNode)JsonValue.Create(x)!).ToArray()));
                }else doc.SetHeadValue(k,value);
            }
            if(_formBody.Text!=_original["body"])doc.SetFirstBody(_formBody.Text);
        }
        if(_graphDirty){
            var g=_canvas.Graph;
            var warnings=OrcxEffectGraphCompiler.Compile(g).Warnings;
            if(warnings.Count>0)throw new InvalidDataException(warnings[0]);
            doc.SetEffectGraph(_effect,g,_actions);
        }
        return doc;
    }
    bool Flush()
    {
        if(!_canvas.FinishEdit())return false;
        _canvas.DismissPalette();
        if(!_formDirty&&!_graphDirty)return true;
        if(IsOrcMode)return FlushOrc();
        try{
            if(_editor.ReadOnly)throw new InvalidDataException("只读来源");
            var doc=Draft();
            if(_graphDirty){
                if(_canvas.Graph.Nodes.Any(n=>n.Kind!="action"&&!_canvas.Graph.Edges.Any(e=>e.FromNodeId==n.Id)))
                    throw new InvalidDataException("请连接或移除未使用的数据节点");
                var errors=OrcxEffectGraphCompiler.Validate(_canvas.Graph,_actions);
                if(errors.Count>0)throw new InvalidDataException(errors[0]);
            }
            if(_graphDirty)RememberGraph(doc);
            if(_formDirty)SnapshotForm();
            _graphDirty=false;_editor.Text=doc.Root.ToJsonString(new System.Text.Json.JsonSerializerOptions{WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});Note("已同步，Ctrl+S 保存");return true;
        }catch(Exception ex){Note("已保留当前编辑 · "+ex.Message);return false;}
    }
    OrcxEffectGraph ReadGraph(OrcxDiyDocument doc,int index)
    {
        var graph=doc.GetEffectGraph(index,_actions);
        if(IsOrcMode && (!graph.IsRepresentable || doc.GetEffectBody(index).Contains("if",StringComparison.Ordinal))){
            var result=_service.CompileOrcSource(_editor.Text,activeProject?.RootPath);
            if(result.Card!=null){
                var compiled=OrcxOrcDocument.ToDiyDocument(result.Card);
                if(compiled.GetEffectAt(index)?["on"]?.ToString()==doc.GetEffectAt(index)?["on"]?.ToString())
                    return compiled.GetEffectGraph(index,_actions);
            }
        }
        return graph;
    }
    void LoadGraph(int index,string? append=null)
    {
        _sync=true;
        try{
            if(!TryGetDiyDocument(out var d,out var error)||d is null)throw new InvalidDataException(error);
            eventNames.Clear();
            var effects=d.GetEffects();
            foreach(var e in effects)eventNames.Add($"{eventNames.Count+1} · {FlowCanvas.TriggerName(e["on"]?.ToString())}");
            if(append!=null)eventNames.Add($"{index+1} · {FlowCanvas.TriggerName(append)}");
            if(eventNames.Count==0)eventNames.Add("1 · 部署时");
            _effect=Math.Clamp(index,0,eventNames.Count-1);
            var models=new List<(int,OrcxEffectGraph,Point?,Dictionary<string,Point>?)>();
            for(int i=0;i<eventNames.Count;i++){
                bool cached=_graphs.TryGetValue(i,out var last)&&JsonNode.DeepEquals(last.Effect,d.GetEffectAt(i));
                var graph=append!=null&&i==index?new OrcxEffectGraph{On=append}:cached?last.Graph:ReadGraph(d,i);
                models.Add((i,OrcxEffectGraphSerializer.Clone(graph),cached?last.Entry:null,cached?last.Gates:null));
            }
            _canvas.SetLayers(_effect,models);
            if(append==null&&index==0)_canvas.Overview();
            RefreshEvents();_graphDirty=false;
            if(_canvas.Parent is TabPage page)foreach(var graphBar in page.Controls.OfType<FlowLayoutPanel>())graphBar.Enabled=!_editor.ReadOnly;

            Note(_canvas.Graph.IsRepresentable?"金色输出拖到动作顶部插入下一步 · 蓝线传值 · 双击组标题折叠 · Ctrl+C/V 复制粘贴":_canvas.Graph.UnrepresentableReason??"仅代码可编辑");
        }finally{_sync=false;}
    }
    void ImportArt()
    {
        if(_editor.ReadOnly||!Flush())return;
        var id=CurrentCardId();
        if(!Regex.IsMatch(id,@"^[a-zA-Z0-9_-]+$"))throw new InvalidDataException("无效卡牌 ID");
        using var open=new OpenFileDialog{Filter="PNG|*.png"};
        if(open.ShowDialog(this)!=DialogResult.OK)return;
        var folder=activeProject?.TexDir??_service.UserTexDir;
        Directory.CreateDirectory(folder);var dest=Path.Combine(folder,id+".png");
        if(File.Exists(dest)&&MessageBox.Show(this,"替换已有插画？","插画",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
        File.Copy(open.FileName,dest,true);lastFace=default;RefreshPreview();
    }
    (string?,string?) lastFace;
    readonly Dictionary<string,Bitmap> layers=new();
    void RefreshPreview()
    {
        try{
            // The face only uses the header. Never build the action catalog on a typing timer.
            OrcxDiyDocument d;
            if(IsOrcMode){
                var orc=OrcxOrcDocument.Parse(_editor.Text);
                ApplyFormToOrc(orc);
                d=orc.ToTolerantDiyDocument();
                d.Head["type"]=orc.CardType;
                d.Head["opCost"]=orc.GetHeadInt("opCost",0);
            }else d=_formDirty?Draft():OrcxDiyDocument.Parse(_editor.Text);
            var stamp=(activeProject?.TexDir,d.Head.ToJsonString());
            if(stamp==lastFace && _preview.Image!=null)return;
            string Get(string k)=>d.GetHeadText(k);
            var type=Get("type");bool unit=type=="unit";
            var bmp=new Bitmap(500,701);using var g=Graphics.FromImage(bmp);
            g.Clear(Color.FromArgb(60,78,74));
            void Layer(string name){
                var path=Path.Combine(AppContext.BaseDirectory,"Astral",name+".png");
                if(File.Exists(path)){if(!layers.TryGetValue(name,out var img)){using var src=Image.FromFile(path);layers[name]=img=new Bitmap(src,500,701);}g.DrawImageUnscaled(img,0,0);}
            }
            void Print(string t,int x,int y,int w,int h,float size,Brush? brush=null){
                using var font=new Font("Microsoft YaHei",size,FontStyle.Bold,GraphicsUnit.Pixel);
                using var f=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter};
                g.DrawString(t,font,brush??Brushes.AntiqueWhite,new Rectangle(x,y,w,h),f);
            }
            var id=Get("id");
            string? art=null;
            if(Regex.IsMatch(id,@"^[a-zA-Z0-9_-]+$"))art=Path.Combine(activeProject?.TexDir??_service.UserTexDir,id+".png");
            if(File.Exists(art)){using var img=Image.FromFile(art);float scale=Math.Max(476f/img.Width,430f/img.Height);
                g.SetClip(new Rectangle(12,98,476,430));g.DrawImage(img,250-img.Width*scale/2,313-img.Height*scale/2,img.Width*scale,img.Height*scale);g.ResetClip();}
            else Print(Get("faction"),10,110,480,370,46);
            Layer((unit?"unit":type=="counter"?"counter":"order")+"-master");
            Print(Get("name"),99,13,385,76,Math.Min(37,360f/Math.Max(1,Get("name").Length)));
            Print(Get("cost"),14,12,unit?50:72,76,53);
            if(unit){
                string badge=d.Head["unitTypes"]?[0]?.ToString()??"infantry";
                Layer("unit-"+(Regex.IsMatch(badge,"^[a-z-]+$")?badge:"infantry"));
                Print("K",59,12,30,40,27,Brushes.Orange);Print(Get("opCost"),60,49,30,32,22);
                Print(Get("attack"),99,480,60,68,43);Print(Get("defense"),341,480,60,68,43);
            }
            var kw=d.Head["keywords"] is JsonArray a?string.Join(" · ",a.Select(x=>x?.ToString() switch{
                "guard"=>"守护","heavyArmor1"=>"重甲 1","heavyArmor2"=>"重甲 2","heavyArmor3"=>"重甲 3",
                "blitz"=>"闪击","fury"=>"狂怒","ambush"=>"伏击","smokescreen"=>"烟幕",var k=>k})):"";
            var description=(kw+" "+Get("text")).Trim();
            int textSize=23;
            for(;textSize>14;textSize--){
                using var test=new Font("Microsoft YaHei",textSize,FontStyle.Bold,GraphicsUnit.Pixel);
                if(g.MeasureString(description,test,462).Height<=128)break;
            }
            Print(description,18,556,464,128,textSize,Brushes.Black);
            _preview.Image?.Dispose();_preview.Image=bmp;lastFace=stamp;
        }catch(Exception ex){Note("预览保留上次有效版本 · "+ex.Message);}
    }
}
