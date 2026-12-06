using System.Drawing.Drawing2D;

namespace Coffer;

/// <summary>分组框：1px 直角描边 + 左上标题，和系统 GroupBox 一个路数。</summary>
public sealed class GroupPanel : Panel
{
    private string _title = string.Empty;

    public GroupPanel()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);

        BackColor = Theme.Canvas;
        Margin = new Padding(0);
        Padding = new Padding(16, 32, 16, 12);
        Size = new Size(1008, 200);
    }

    public string Title
    {
        get => _title;
        set
        {
            _title = value ?? string.Empty;
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.None;

        using (var brush = new SolidBrush(Theme.Canvas))
        {
            graphics.FillRectangle(brush, ClientRectangle);
        }

        // 标题骑在上边框上，留出缺口，和系统 GroupBox 一样
        int titleWidth = TextRenderer.MeasureText(_title, Theme.Body).Width;
        int gapLeft = 8;
        int gapRight = _title.Length == 0 ? gapLeft : gapLeft + titleWidth + 6;
        int top = 7;

        using (var pen = new Pen(Theme.Border))
        {
            graphics.DrawLine(pen, 0, top, gapLeft, top);
            graphics.DrawLine(pen, gapRight, top, Width - 1, top);
            graphics.DrawLine(pen, 0, top, 0, Height - 1);
            graphics.DrawLine(pen, Width - 1, top, Width - 1, Height - 1);
            graphics.DrawLine(pen, 0, Height - 1, Width - 1, Height - 1);
        }

        if (_title.Length > 0)
        {
            int textHeight = TextRenderer.MeasureText(_title, Theme.Body).Height;
            TextRenderer.DrawText(
                graphics,
                _title,
                Theme.Body,
                new Rectangle(gapLeft + 3, 0, Math.Max(1, Width - gapLeft - 3), textHeight),
                Theme.Ink,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }
}
