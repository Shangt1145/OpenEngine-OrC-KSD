using System.Text.Json.Nodes;
using Kards.Ui.OrcxBridge;

namespace OrC.Studio;

public sealed partial class StudioMainForm
{
    Task startup=Task.CompletedTask;
    string? catalogRoot;
    async Task InitializeWorkspaceAsync(){
        try{
            InitializeSources();
            var root=_currentProject?.RootPath;
            Note("正在载入工程动作…");
            // Keep window painting and moving while the catalog scans mod scripts.
            foreach(Control c in Controls)if(c!=_statusLabel)c.Enabled=false;
            var loaded=await Task.Run(()=>_service.GetActionCatalog(root));
            if(IsDisposed||Disposing)return;
            catalogRoot=root;
            _actions.AddRange(loaded);RenderActionList();
            Note($"就绪    /    {_actions.Count} 个动作     ·     F6 资源树     F7 检查器");
            OpenInitialFile();
        }catch(Exception ex){if(!IsDisposed)Warn("工程加载失败",ex);}
        finally{if(!IsDisposed)foreach(Control c in Controls)c.Enabled=true;}
    }
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd,int attr,ref int value,int size);
    [System.Runtime.InteropServices.DllImport("uxtheme.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int SetWindowTheme(IntPtr hwnd,string subApp,string? subId);
    protected override void OnHandleCreated(EventArgs e){
        base.OnHandleCreated(e);
        int dark=1,ink=0x1A140F;
        DwmSetWindowAttribute(Handle,20,ref dark,4);
        DwmSetWindowAttribute(Handle,35,ref ink,4);
    }
    TableLayoutPanel columns=null!;
    readonly TreeView tree=new(){Dock=DockStyle.Fill,BorderStyle=BorderStyle.None,BackColor=EditorBg,ForeColor=Fg,
        ItemHeight=29,ShowLines=false,ShowPlusMinus=false,ShowRootLines=false,FullRowSelect=true,HideSelection=false,ShowNodeToolTips=true};
    readonly FlowLayoutPanel docBar=new(){Dock=DockStyle.Top,Height=43,WrapContents=false,AutoScroll=true,BackColor=EditorBg};
    readonly FlowLayoutPanel inspector=new(){Dock=DockStyle.Bottom,Height=138,AutoScroll=true,Padding=new Padding(6),Visible=false,BackColor=EditorBg};
    record DraftTab(string Source,int View,int Effect,Dictionary<int,(JsonObject Effect,OrcxEffectGraph Graph,Point Entry,Dictionary<string,Point> Gates)> Layout);
    readonly Dictionary<string,DraftTab> drafts=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,OrcxProjectInfo?> projects=new(StringComparer.OrdinalIgnoreCase);
    OrcxProjectInfo? activeProject;
    Button? activeTab;
    void ToggleSide(int i){
        var col=columns.ColumnStyles[i];
        col.Width=col.Width>0?0:i==0?220:306;
    }
    void SetupWorkspace(){
        foreach(var control in new Control[]{tree,_editor,_errorList,_actionList,_triggerList,_formBody})
            control.HandleCreated+=(_,_)=>SetWindowTheme(control.Handle,"DarkMode_Explorer",null);
        KeyPreview=true;
        KeyDown+=(_,e)=>{
            if(e.KeyCode is Keys.F6 or Keys.F7){ToggleSide(e.KeyCode==Keys.F6?0:2);e.SuppressKeyPress=true;}
        };
        var treeMenu=new ContextMenuStrip();
        treeMenu.Items.Add("删除卡牌/文件",null,(_,_)=>SafeRun(DeleteSelectedSourceFile));
        tree.ContextMenuStrip=treeMenu;
        tree.NodeMouseClick+=(_,e)=>{
            if(e.Button==MouseButtons.Right){if(e.Node is {} rn)tree.SelectedNode=rn;return;}
            if(e.Button!=MouseButtons.Left)return;
            if(e.Node.Tag is string path)SafeRun(()=>OpenFile(path));
            else if(e.Clicks==1)e.Node.Toggle();
        };
        tree.KeyDown+=(_,e)=>{
            if(e.KeyCode==Keys.Delete && tree.SelectedNode?.Tag is string){e.SuppressKeyPress=true;SafeRun(DeleteSelectedSourceFile);}
            else if(e.KeyCode==Keys.Enter && tree.SelectedNode?.Tag is string p)SafeRun(()=>OpenFile(p));
        };
        _canvas.Inspect=Inspect;
        _centerTabs.SelectedIndexChanged+=(_,_)=>Inspect();
        _errorList.Visible=false;
        _projectLabel.Height=28;_projectLabel.ForeColor=Dim;_projectLabel.AutoEllipsis=true;
        tree.AfterCollapse+=(_,e)=>{if(e.Node is {} n)n.Text="▸  "+n.Name;};
        tree.AfterExpand+=(_,e)=>{if(e.Node is {} n)n.Text="▾  "+n.Name;};
        RenderTabs();
    }
    void DeleteSelectedSourceFile(){
        var path=(tree.SelectedNode?.Tag as string)??_currentFilePath;
        if(string.IsNullOrWhiteSpace(path)||!File.Exists(path)){Note("请先在资源树选择要删除的卡牌或文件");return;}
        if(_service.IsReadOnlySourcePath(path)){WarnText("只读来源（官方卡/已安装卡包）不能删除。");return;}
        var name=Path.GetFileName(path);
        if(MessageBox.Show(this,$"确认删除 {name}？\n删除后不可恢复，牌组中引用它的卡牌会失效。","删除卡牌/文件",MessageBoxButtons.YesNo,MessageBoxIcon.Warning)!=DialogResult.Yes)return;
        try{
            _service.DeleteSourceFile(path);
            drafts.Remove(path);projects.Remove(path);
            if(string.Equals(_currentFilePath,path,StringComparison.OrdinalIgnoreCase)){
                _loading=true;
                try{
                    _currentFilePath=null;_dirty=false;_formDirty=_graphDirty=false;_graphs.Clear();
                    _editor.Text="";_errorList.Items.Clear();_errorList.Visible=false;
                    _centerTabs.SelectedIndex=0;UpdateTitle();
                }finally{_loading=false;}
            }
            RefreshFileList();
            _statusLabel.Text="已删除："+name;
            Note("已删除："+name);
        }catch(Exception ex){Warn("删除失败",ex);}
    }
    void RebuildTree(){
        tree.BeginUpdate();
        try{
            tree.Nodes.Clear();
            foreach(var item in _sourceItems){
                var nodes=tree.Nodes;
                var parts=item.RelativePath.Replace((char)92,'/').Split('/');
                foreach(var folder in parts.Prepend(parts[^1].EndsWith(".orcard")?"卡牌":"脚本与资源").SkipLast(1)){
                    var group=nodes[folder]??nodes.Add(folder,"▸  "+folder);
                    group.ForeColor=Accent;nodes=group.Nodes;
                }
                nodes.Add(new TreeNode("  "+Path.GetFileNameWithoutExtension(parts[^1])){Tag=item.FullPath,ToolTipText=item.RelativePath});
            }
            tree.ExpandAll();
            if(tree.Nodes.Count>0)tree.TopNode=tree.Nodes[0];
        }finally{tree.EndUpdate();}
    }
    bool Stash(){
        if(_currentFilePath is not {} path){
            return !_dirty || MessageBox.Show(this,"放弃未命名编辑内容？","打开文件",MessageBoxButtons.YesNo)==DialogResult.Yes;
        }
        if(!Flush())return false;
        if(_dirty){
            if(_centerTabs.SelectedIndex==2 && _canvas.Graph.IsRepresentable && TryGetDiyDocument(out var doc,out _) && doc!=null)RememberGraph(doc);
            drafts[path]=new(_editor.Text,_centerTabs.SelectedIndex,_effect,new(_graphs));
        }
        return true;
    }
    void UpdateTabMark(){
        if(activeTab?.Tag is string path && path==_currentFilePath)
            activeTab.Text=(_dirty?"●  ":"")+Path.GetFileNameWithoutExtension(path);
    }
    void RenderTabs(){
        docBar.SuspendLayout();
        while(docBar.Controls.Count>0)docBar.Controls[0].Dispose();
        activeTab=null;
        foreach(var path in projects.Keys){
            var tab=Tool((drafts.ContainsKey(path)?"●  ":"")+Path.GetFileNameWithoutExtension(path),()=>{if(path!=_currentFilePath)OpenFile(path);});
            tab.Tag=path;tab.Margin=new Padding(2,2,0,2);
            if(path==_currentFilePath){activeTab=tab;tab.BackColor=PanelBg;tab.ForeColor=Accent;UpdateTabMark();}
            else tab.ForeColor=Dim;
            docBar.Controls.Add(tab);
            var close=Tool("×",()=>CloseTab(path));close.AutoSize=false;close.Width=27;close.Height=32;close.Padding=Padding.Empty;close.Margin=new Padding(0,2,4,2);docBar.Controls.Add(close);
        }
        docBar.Visible=projects.Count>0;
        docBar.ResumeLayout(true);
        if(activeTab!=null)docBar.ScrollControlIntoView(activeTab);
    }
    void CloseTab(string path){
        bool current=path==_currentFilePath;
        if(current&&!Flush())return;
        if((current?_dirty:drafts.ContainsKey(path))&&MessageBox.Show(this,"放弃修改并关闭 "+Path.GetFileName(path)+"？","关闭标签",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
        projects.Remove(path);drafts.Remove(path);
        if(current){
            _loading=true;
            try{
                _dirty=_formDirty=_graphDirty=false;_currentFilePath=null;activeProject=null;
                _centerTabs.SelectedIndex=0;_editor.Clear();_graphs.Clear();_errorList.Items.Clear();
                _preview.Image?.Dispose();_preview.Image=null;_delay.Stop();
            }finally{_loading=false;}
            if(projects.Keys.LastOrDefault() is {} next){OpenFile(next);return;}
            UpdateTitle();
        }
        RenderTabs();
    }
    void Inspect(){
        inspector.SuspendLayout();
        while(inspector.Controls.Count>0)inspector.Controls[0].Dispose();
        inspector.Visible=_centerTabs.SelectedIndex==2 && _canvas.Selected!=null;

        if(_centerTabs.SelectedIndex==2 && _canvas.Selected is {} n){
            inspector.Controls.Add(new Label{Width=260,Height=24,Text="节点属性    /    "+_canvas.NodeName(n),ForeColor=Accent,AutoEllipsis=true});
            foreach(var (text,edit) in _canvas.PropertiesOf(n)){
                var b=Tool(text,edit);b.Enabled=_canvas.Enabled;b.AutoSize=false;b.Width=252;b.Height=29;b.TextAlign=ContentAlignment.MiddleLeft;
                inspector.Controls.Add(b);
            }
        }
        inspector.ResumeLayout(true);
    }
}

internal sealed partial class FlowCanvas
{
    internal Action Inspect=()=>{};
    internal IEnumerable<(string,Action)> PropertiesOf(OrcxGraphNode n){
        if(n.Kind!="action"){yield return ("值    "+n.Op,()=>{Reveal(n);Edit(n,Box(n).Location);});yield break;}
        foreach(var key in KeysOf(n)){
            var value=inputs.GetValueOrDefault((n.Id,key))?.Op??n.Args.GetValueOrDefault(key,"");
            yield return ($"{PinName(n,key)}   ·   {LabelOf(InputType(n,key))}     {Pretty(value)}",()=>{Reveal(n);Edit(n,pins[(n.Id,key)]);});
        }
        yield return ("◇   编辑条件",EditBranch);
    }
}
