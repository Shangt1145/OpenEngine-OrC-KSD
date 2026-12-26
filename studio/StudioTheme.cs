namespace OrC.Studio;
public sealed partial class StudioMainForm
{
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
            ItemSize=new Size(100,31);Padding=new Point(11,4);
            SelectedIndexChanged+=(_,_)=>Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e){
            e.Graphics.Clear(Bg);
            for(int i=0;i<TabCount;i++){
                var r=GetTabRect(i);bool active=SelectedIndex==i;
                using var fill=new SolidBrush(active?PanelBg:EditorBg);e.Graphics.FillRectangle(fill,r);
                if(active){using var pen=new Pen(Gold,2);e.Graphics.DrawLine(pen,r.Left,r.Bottom-2,r.Right,r.Bottom-2);}
                TextRenderer.DrawText(e.Graphics,TabPages[i].Text,Font,r,active?Gold:Dim,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
            }
        }
    }
    void ApplyTheme(Control.ControlCollection children)
    {
        foreach(Control c in children){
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
