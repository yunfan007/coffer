namespace Coffer;

/// <summary>
/// 侧栏里的一项：深色底上用一条左侧主色竖条标识当前页，悬停略提亮，
/// 摆在哪、多大、写什么字都在设计器里定。
/// </summary>
internal sealed class RailButton : Control
{
    private bool _selected;
    private bool _hover;

    public RailButton()
    {
        SetStyle(
            ControlStyles.UserPaint
            | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw,
            true);

        BackColor = Theme.Rail;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
    }

    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected == value)
            {
                return;
            }

            _selected = value;
            Invalidate();
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hover = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = false;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Width <= 0 || Height <= 0)
        {
            return;
        }

        Graphics graphics = e.Graphics;
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;

        Color background = Selected ? Theme.RailSelected : _hover ? Theme.RailHover : Theme.Rail;
        using (var fill = new SolidBrush(background))
        {
            graphics.FillRectangle(fill, ClientRectangle);
        }

        if (Selected)
        {
            int barWidth = Math.Max(3, Theme.S(4));
            using var bar = new SolidBrush(Theme.Accent);
            graphics.FillRectangle(bar, 0, 0, Math.Min(barWidth, Width), Height);
        }

        TextRenderer.DrawText(
            graphics,
            Text,
            Font,
            ClientRectangle,
            Selected ? Theme.RailTextSelected : _hover ? Theme.Surface : Theme.RailText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}