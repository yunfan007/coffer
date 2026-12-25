using System.Drawing.Drawing2D;

namespace Coffer;

public enum BannerKind
{
    Info,
    Success,
    Warning,
    Danger,
}

/// <summary>内联状态条：1px 语义色描边 + 一行说明，右侧可挂一个动作链接。</summary>
public sealed class InlineBanner : Control
{
    private string _message = string.Empty;
    private string? _actionText;
    private Rectangle _actionRect;
    private bool _actionHover;

    public InlineBanner()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);

        Height = Theme.S(36);
        Margin = new Padding(0, 0, 0, Theme.S(8));
        BackColor = Theme.Canvas;
    }

    /// <summary>始终占位：结果栏出现或消失都不会引起布局重排，窗口尺寸保持不动。</summary>
    public bool HasMessage => _message.Length > 0;

    public event Action? ActionClicked;

    public BannerKind Kind { get; private set; } = BannerKind.Info;

    public void Show(BannerKind kind, string message, string? actionText = null)
    {
        Kind = kind;
        _message = message;
        _actionText = actionText;
        Visible = true;
        Cursor = Cursors.Default;
        Invalidate();
    }

    public void Clear()
    {
        _message = string.Empty;
        _actionText = null;
        _actionHover = false;
        Cursor = Cursors.Default;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.None;

        using (var brush = new SolidBrush(Theme.Canvas))
        {
            graphics.FillRectangle(brush, ClientRectangle);
        }

        if (!HasMessage || Width <= 0 || Height <= 0)
        {
            _actionRect = Rectangle.Empty;
            return;
        }

        Color accent = Kind switch
        {
            BannerKind.Success => Theme.Success,
            BannerKind.Warning => Theme.Warning,
            BannerKind.Danger => Theme.Danger,
            _ => Theme.Accent,
        };

        using (var pen = new Pen(accent))
        {
            graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        int actionWidth = 0;
        if (!string.IsNullOrEmpty(_actionText))
        {
            actionWidth = TextRenderer.MeasureText(_actionText, Font).Width + Theme.S(8);
            _actionRect = new Rectangle(Width - actionWidth - Theme.S(12), 0, actionWidth, Height);
        }
        else
        {
            _actionRect = Rectangle.Empty;
        }

        var textRect = new Rectangle(
            Theme.S(12),
            0,
            Width - Theme.S(12) - (actionWidth > 0 ? actionWidth + Theme.S(18) : Theme.S(12)),
            Height);
        TextRenderer.DrawText(
            graphics,
            _message,
            Font,
            textRect,
            Theme.Ink,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        if (!string.IsNullOrEmpty(_actionText))
        {
            TextRenderer.DrawText(
                graphics,
                _actionText,
                Font,
                _actionRect,
                accent,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            if (_actionHover)
            {
                int textWidth = TextRenderer.MeasureText(_actionText, Font).Width;
                int underlineY = Height / 2 + Theme.S(9);
                using var pen = new Pen(accent);
                graphics.DrawLine(pen, _actionRect.Right - textWidth, underlineY, _actionRect.Right, underlineY);
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        bool hover = !_actionRect.IsEmpty && _actionRect.Contains(e.Location);
        if (hover != _actionHover)
        {
            _actionHover = hover;
            Cursor = hover ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (_actionHover)
        {
            _actionHover = false;
            Cursor = Cursors.Default;
            Invalidate();
        }

        base.OnMouseLeave(e);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (!_actionRect.IsEmpty && _actionRect.Contains(e.Location))
        {
            ActionClicked?.Invoke();
        }

        base.OnMouseClick(e);
    }
}
