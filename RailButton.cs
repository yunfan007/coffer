namespace Coffer;

/// <summary>
/// 侧栏里的一项。平时只有文字，鼠标经过淡一档底色，选中时白底加 1px 描边，
/// 和分组框、按钮用同一套系统色，摆在哪、多大、写什么字都在设计器里定。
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
        if (Selected)
        {
            using var fill = new SolidBrush(Theme.Surface);
            using var pen = new Pen(Theme.Border);
            e.Graphics.FillRectangle(fill, ClientRectangle);
            e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }
        else if (_hover)
        {
            using var fill = new SolidBrush(Theme.Track);
            e.Graphics.FillRectangle(fill, ClientRectangle);
        }

        TextRenderer.DrawText(
            e.Graphics,
            Text,
            Font,
            ClientRectangle,
            Selected ? Theme.Ink : Theme.Muted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}
