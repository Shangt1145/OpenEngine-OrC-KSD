namespace OrC.Studio;
public sealed partial class StudioMainForm
{
    static readonly Color Accent=Color.FromArgb(101,220,195);
    sealed class CommandButton : Button
    {
        bool hot,down;
        public CommandButton(){
            AutoSize=true;FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;
            Padding=new Padding(7,3,7,3);Margin=new Padding(2,1,2,1);
            Cursor=Cursors.Hand;DoubleBuffered=true;
        }
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hot=true;Invalidate();}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hot=down=false;Invalidate();}
        protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);down=true;Invalidate();}
        protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);down=false;Invalidate();}
        protected override void OnPaint(PaintEventArgs e){
            var main=Text.StartsWith("▶")||Text=="保存";
            var color=down?Color.FromArgb(49,93,98):hot?Color.FromArgb(55,72,83):main?Accent:PanelBg;
            e.Graphics.Clear(Parent?.BackColor??Bg);
            var r=Rectangle.Inflate(ClientRectangle,-1,-1);
            using var path=new System.Drawing.Drawing2D.GraphicsPath();
            foreach(var (x,y,start) in new[]{(r.Left,r.Top,180),(r.Right-10,r.Top,270),(r.Right-10,r.Bottom-10,0),(r.Left,r.Bottom-10,90)})
                path.AddArc(x,y,10,10,start,90);
            path.CloseFigure();e.Graphics.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var fill=new SolidBrush(color);e.Graphics.FillPath(fill,path);
            TextRenderer.DrawText(e.Graphics,Text,Font,r,!Enabled?Dim:main&&!hot&&!down?InkText:Tag is string?ForeColor:Fg,
                TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
            if(Focused&&ShowFocusCues)e.Graphics.DrawPath(Pens.Goldenrod,path);
        }
        static readonly Color InkText=Color.FromArgb(15,33,32);
    }
    Control MenuButton(string caption,params (string Label,Action Run)[] items){
        var button=Tool(caption+"  ▾",()=>{});
        var menu=new ContextMenuStrip{ShowImageMargin=false,BackColor=PanelBg,ForeColor=Fg,Renderer=new ToolStripProfessionalRenderer(new MenuColors())};
        foreach(var item in items){
            var entry=menu.Items.Add(item.Label);entry.Padding=new Padding(12,7,12,7);
            entry.Click+=(_,_)=>SafeRun(item.Run);
        }
        button.Click+=(_,_)=>menu.Show(button,new Point(0,button.Height));
        button.Disposed+=(_,_)=>menu.Dispose();return button;
    }
    sealed class MenuColors:ProfessionalColorTable{
        public override Color MenuItemSelected=>Color.FromArgb(48,82,85);
        public override Color MenuItemBorder=>Accent;
        public override Color MenuBorder=>PanelBg;
        public override Color ToolStripDropDownBackground=>PanelBg;
    }
    Control CommandBar(){
        var bar=new Panel{Dock=DockStyle.Fill,BackColor=Color.FromArgb(15,20,26),Padding=new Padding(14,8,14,8),Margin=Padding.Empty};
        var commands=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false,AutoScroll=true};
        var brand=new Label{Dock=DockStyle.Left,Width=206,Image=EngineIcon.ToBitmap(),ImageAlign=ContentAlignment.MiddleLeft,Text="       ORC   /   STUDIO",Font=new Font("Segoe UI",13,FontStyle.Bold),ForeColor=Accent,TextAlign=ContentAlignment.MiddleLeft};
        commands.Controls.AddRange(new Control[]{
            MenuButton("工程",("新建工程",NewProjectDialog),("打开目录",OpenProjectDirDialog),("新建 Mod",NewModInCurrent),("整包校验",CheckWholeProject)),
            MenuButton("卡包",("导出卡包",PackCurrentDialog),("安装卡包",InstallOrcpackDialog),("解包为工程",UnpackToProjectDialog)),
            MenuButton("视图",("资源树    F6",()=>ToggleSide(0)),("卡面与检查器    F7",()=>ToggleSide(2))),
            MenuButton("编辑",("查找与替换    Ctrl+F",ShowFindReplace),("转换为 Orc",ConvertCurrentJsonToOrc),("删除当前卡牌",DeleteSelectedSourceFile),("高级试打",LaunchTrialDialog)),
            Tool("＋ 新建卡",NewCardInCurrent),Tool("校验",ValidateCurrent),Tool("保存",SaveCurrent)});
        var trial=Tool("▶   试打",RunTrial);trial.Dock=DockStyle.Right;trial.AutoSize=false;trial.Width=128;
        brand.Disposed+=(_,_)=>brand.Image?.Dispose();
        bar.Controls.Add(commands);bar.Controls.Add(brand);bar.Controls.Add(trial);
        return bar;
    }
    sealed class StudioCombo : ComboBox
    {
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if((m.Msg!=15&&m.Msg!=0x318&&m.Msg!=0x317)||!IsHandleCreated)return;
            using var g=m.Msg!=15&&m.WParam!=IntPtr.Zero?Graphics.FromHdc(m.WParam):CreateGraphics();
            using var bg=new SolidBrush(PanelBg);
            using var edge=new Pen(Color.FromArgb(67,83,92),2);
            int x=Width-SystemInformation.VerticalScrollBarWidth-3,y=Height/2;
            g.FillRectangle(bg,x,0,Width-x,Height);
            g.DrawRectangle(edge,1,1,Width-2,Height-2);
            g.DrawLines(Pens.Wheat,new Point[]{new(x+4,y-2),new(x+9,y+3),new(x+14,y-2)});
        }
    }
    sealed class StudioTabs : TabControl
    {
        public StudioTabs(){
            SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint,true);
            ItemSize=new Size(90,39);Padding=new Point(11,4);
            SelectedIndexChanged+=(_,_)=>Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e){
            e.Graphics.Clear(Bg);
            for(int i=0;i<TabCount;i++){
                var r=GetTabRect(i);bool active=SelectedIndex==i;
                using var fill=new SolidBrush(active?PanelBg:EditorBg);e.Graphics.FillRectangle(fill,r);
                if(active){using var pen=new Pen(Accent,3);e.Graphics.DrawLine(pen,r.Left,r.Bottom-2,r.Right,r.Bottom-2);}
                TextRenderer.DrawText(e.Graphics,TabPages[i].Text,Font,r,active?Accent:Dim,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
            }
        }
    }
    void ApplyTheme(Control.ControlCollection children)
    {
        foreach(Control c in children){
            if(c is FlowCanvas)continue;
            if(c is TextBoxBase text){text.BorderStyle=BorderStyle.None;text.BackColor=EditorBg;text.ForeColor=Fg;}
            if(c is ListBox list)list.BorderStyle=BorderStyle.None;
            if(c is Button b){b.FlatStyle=FlatStyle.Flat;b.FlatAppearance.BorderColor=Color.FromArgb(65,76,84);b.FlatAppearance.MouseOverBackColor=Color.FromArgb(56,72,79);}
            if(c is ComboBox cb){
                cb.FlatStyle=FlatStyle.Flat;
                if(cb.DropDownStyle==ComboBoxStyle.DropDownList){
                    cb.DrawMode=DrawMode.OwnerDrawFixed;cb.ItemHeight=23;
                    cb.DrawItem+=(_,e)=>{
                        using var brush=new SolidBrush(e.State.HasFlag(DrawItemState.Selected)?Color.FromArgb(50,66,74):PanelBg);
                        e.Graphics.FillRectangle(brush,e.Bounds);
                        if(e.Index>=0)TextRenderer.DrawText(e.Graphics,cb.GetItemText(cb.Items[e.Index]),cb.Font,e.Bounds,Fg,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
                    };
                }
            }
            if(c is TabPage t)t.UseVisualStyleBackColor=false;
            if(c.HasChildren)ApplyTheme(c.Controls);
        }
    }
}
