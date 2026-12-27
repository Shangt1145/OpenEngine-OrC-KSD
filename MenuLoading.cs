using System.Diagnostics;
using System.Drawing.Drawing2D;

// Visible during WebView creation. No minimum delay or simulated percentages.
internal sealed class MenuLoading : Control
{
    private readonly Stopwatch clock=Stopwatch.StartNew();
    private readonly System.Windows.Forms.Timer pulse=new(){Interval=33};
    private readonly Font title=new("Microsoft YaHei UI",12,FontStyle.Bold);
    internal MenuLoading()
    {
        Dock=DockStyle.Fill;
        BackColor=Color.FromArgb(22,22,20);
        DoubleBuffered=true;
        pulse.Tick+=(_,_)=>Invalidate();
        VisibleChanged+=(_,_)=>pulse.Enabled=Visible;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        float s=Math.Min(Width/1280f,Height/720f);
        if(s<=0) return;
        g.TranslateTransform(Width/2f,Height/2f);
        g.ScaleTransform(s,s);
        using var trim=new Pen(Color.FromArgb(216,179,113),2);
        using var paper=new SolidBrush(Color.FromArgb(50,50,44));
        using var light=new SolidBrush(Color.FromArgb(239,229,203));
        double t=clock.Elapsed.TotalSeconds;
        for(int i=-1;i<=1;i++)
        {
            var state=g.Save();
            g.TranslateTransform(i*52,-41+Math.Abs(i)*8-8*(float)Math.Sin(t*4-i*.82));
            g.RotateTransform(i*10);
            g.FillRectangle(paper,-45,-63,90,126);
            g.DrawRectangle(trim,-45,-63,90,126);
            g.DrawRectangle(trim,-39,-57,78,114);
            g.RotateTransform(45);
            g.DrawRectangle(trim,-11,-11,22,22);
            g.Restore(state);
        }
        using var center=new StringFormat{Alignment=StringAlignment.Center};
        g.DrawString(string.IsNullOrEmpty(Text)?"正在准备总部":Text,title,light,0,71,center);
        g.DrawLine(Pens.DimGray,-135,115,135,115);
        float x=-35-100*(float)Math.Cos(t*3);
        g.DrawLine(trim,x,115,x+70,115);
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing) {pulse.Dispose();title.Dispose();}
        base.Dispose(disposing);
    }
}
