using System.Drawing.Drawing2D;

namespace Coffer;

public enum ButtonVariant
{
    Primary,
    Secondary,
}

/// <summary>扁平按钮：直角 1px 描边，自己画默认/悬停/按下/禁用四态，聚焦交给系统虚线框。</summary>
public sealed class FlatButton : Control
{
    private bool _hover;
    private bool _pressed;

    public FlatButton()
        : this(string.Empty)
    {
    }

    public FlatButton(string text)
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.Selectable,
            true);

        Text = text;
        Height = Theme.ButtonHeight;
        Font = Theme.Body;
        BackColor = Theme.Canvas;
        ForeColor = Theme.Ink;
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.PushButton;
    }

    [System.ComponentModel.DefaultValue(ButtonVariant.Secondary)]
    public ButtonVariant Variant { get; set; } = ButtonVariant.Secondary;

    public override Size GetPreferredSize(Size proposedSize)
    {
        int width = TextRenderer.MeasureText(Text, Font).Width + Theme.S(28);
        return new Size(Math.Max(width, Theme.S(76)), Theme.ButtonHeight);
    }

    protected override bool IsInputKey(Keys keyData)
        => keyData is Keys.Space or Keys.Enter || base.IsInputKey(keyData);

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.None;

        if (Width <= 0 || Height <= 0)
        {
            return;
        }

        (Color background, Color foreground, Color border) = ResolveColors();

        using (var brush = new SolidBrush(background))
        {
            graphics.FillRectangle(brush, ClientRectangle);
        }

        if (border != Color.Transparent)
        {
            using var pen = new Pen(border);
            graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        TextRenderer.DrawText(
            graphics,
            Text,
            Font,
            ClientRectangle,
            foreground,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        if (Focused && Enabled)
        {
            ControlPaint.DrawFocusRectangle(
                graphics,
                new Rectangle(Theme.S(3), Theme.S(3), Width - Theme.S(7), Height - Theme.S(7)),
                foreground,
                background);
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        _pressed = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            _pressed = true;
            Focus();
            Invalidate();
        }

        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        _pressed = false;
        Invalidate();
        base.OnMouseUp(e);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        if (!Enabled)
        {
            _hover = false;
            _pressed = false;
        }

        Cursor = Enabled ? Cursors.Hand : Cursors.Default;
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void OnGotFocus(EventArgs e)
    {
        Invalidate();
        base.OnGotFocus(e);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        Invalidate();
        base.OnLostFocus(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Space or Keys.Enter)
        {
            e.Handled = true;
            OnClick(EventArgs.Empty);
        }

        base.OnKeyDown(e);
    }

    private (Color Background, Color Foreground, Color Border) ResolveColors()
    {
        if (!Enabled)
        {
            return (Theme.Canvas, Theme.DisabledText, Theme.Border);
        }

        if (Variant == ButtonVariant.Primary)
        {
            return (_pressed ? Theme.AccentPressed : _hover ? Theme.AccentHover : Theme.Accent, Color.White, Theme.Accent);
        }

        return (_pressed ? Theme.Track : _hover ? Theme.Hover : Theme.Surface, Theme.Ink, Theme.ControlBorder);
    }
}
