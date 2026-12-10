using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace De6.Desktop;

internal static class Visuals
{
    public static readonly Color Navy = Color.FromArgb(16, 30, 51);
    public static readonly Color Teal = Color.FromArgb(0, 125, 119);
    public static readonly Color Ink = Color.FromArgb(29, 43, 63);
    public static readonly Color Muted = Color.FromArgb(98, 113, 132);
    public static readonly Color Surface = Color.FromArgb(242, 246, 250);
    public static readonly Color Border = Color.FromArgb(219, 228, 237);
    public static GraphicsPath Round(Rectangle b, int radius = 10)
    {
        var path = new GraphicsPath();
        int d = Math.Max(1, Math.Min(radius * 2, Math.Min(b.Width, b.Height)));
        path.AddArc(b.X,b.Y,d,d,180,90); path.AddArc(b.Right-d,b.Y,d,d,270,90);
        path.AddArc(b.Right-d,b.Bottom-d,d,d,0,90); path.AddArc(b.X,b.Bottom-d,d,d,90,90);
        path.CloseFigure(); return path;
    }
    public static void Style(Button button, bool primary = false, bool danger = false)
    {
        button.Height = 36; button.FlatStyle = FlatStyle.Flat; button.Cursor = Cursors.Hand;
        button.UseVisualStyleBackColor = false; button.Font = new Font("Segoe UI",9.5f,FontStyle.Bold);
        button.BackColor = primary ? Teal : danger ? Color.FromArgb(255,241,241) : Color.White;
        button.ForeColor = primary ? Color.White : danger ? Color.FromArgb(170,49,63) : Ink;
        button.FlatAppearance.BorderColor = Border; button.FlatAppearance.BorderSize = 1;
        button.Padding = new Padding(8,0,8,0); button.Margin = new Padding(0,3,8,3);
        if (button is ActionButton action) action.Primary = primary;
    }
    public static void Grid(DataGridView grid)
    {
        grid.BorderStyle = BorderStyle.None; grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.GridColor = Border; grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(230,238,245);
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Ink;
        grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI",9,FontStyle.Bold);
        grid.ColumnHeadersHeight = 34; grid.RowTemplate.Height = 38;
        grid.DefaultCellStyle.Padding = new Padding(7,5,7,5);
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(220,241,237);
        grid.DefaultCellStyle.SelectionForeColor = Ink;
        grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(248,250,252);
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
    }
}

internal sealed class ActionButton : Button
{
    private bool hover, pressed;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool Primary { get; set; }
    public ActionButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
    protected override void OnMouseEnter(EventArgs e) { hover=true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover=pressed=false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { pressed=true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { pressed=false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.Clear(Parent?.BackColor ?? Visuals.Surface);
        if (Width < 3 || Height < 3) return;
        var rect = new Rectangle(1,1,Width-3,Height-3);
        using var shape=Visuals.Round(rect,9);
        Color fill=!Enabled ? Color.FromArgb(233,238,243) : pressed ? ControlPaint.Dark(BackColor,.12f) : hover ? (Primary ? ControlPaint.Light(BackColor,.12f) : Color.FromArgb(232,244,242)) : BackColor;
        using var brush=new SolidBrush(fill); e.Graphics.FillPath(brush,shape);
        using var border=new Pen(Enabled && Primary ? fill : Visuals.Border); e.Graphics.DrawPath(border,shape);
        TextRenderer.DrawText(e.Graphics,Text,Font,Rectangle.Inflate(rect,-5,-1),Enabled ? ForeColor : Color.FromArgb(137,149,163),TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics,Rectangle.Inflate(rect,-5,-5));
    }
}

internal class SurfacePanel : Panel
{
    public SurfacePanel() { DoubleBuffered=true; BackColor=Color.White; Padding=new Padding(14); }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e); e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        if (Width<3 || Height<3) return;
        using var path=Visuals.Round(new Rectangle(0,0,Width-1,Height-1),12);
        using var pen=new Pen(Visuals.Border); e.Graphics.DrawPath(pen,path);
    }
}
