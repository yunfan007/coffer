using System.Drawing.Drawing2D;
using Coffer.Core.Results;

namespace Coffer;

/// <summary>进度条：一行状态文案 + 1px 描边的方角进度条，总量未知时用流动块。</summary>
public sealed class ProgressStrip : Control
{
    private readonly System.Windows.Forms.Timer _animation;
    private int _marquee;
    private int _percent;

    public ProgressStrip()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);

        Height = 32;
        Visible = false;
        Margin = new Padding(0, 0, 0, 8);

        _animation = new System.Windows.Forms.Timer { Interval = 40 };
        _animation.Tick += (_, _) =>
        {
            _marquee = (_marquee + 6) % 120;
            Invalidate();
        };
    }

    public string StatusText { get; private set; } = string.Empty;

    public bool Indeterminate { get; private set; }

    public void ShowProgress(ProgressReport report, string prefix)
    {
        if (!Visible)
        {
            Visible = true;
        }

        Indeterminate = report.IsIndeterminate;
        _percent = report.Percent;

        string size = report.Total > 0
            ? $"{Theme.FormatSize(report.Done)} / {Theme.FormatSize(report.Total)}"
            : Theme.FormatSize(report.Done);

        StatusText = string.IsNullOrEmpty(prefix) ? size : $"{prefix} · {size}";

        if (Indeterminate)
        {
            if (!_animation.Enabled)
            {
                _animation.Start();
            }
        }
        else
        {
            _animation.Stop();
        }

        Invalidate();
    }

    public void Reset()
    {
        _animation.Stop();
        Visible = false;
        StatusText = string.Empty;
        _percent = 0;
        Indeterminate = false;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.None;

        var textRect = new Rectangle(0, 0, Width - 56, 18);
        TextRenderer.DrawText(
            graphics,
            StatusText,
            Theme.BodySmall,
            textRect,
            Theme.Muted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        string percentText = Indeterminate ? "处理中" : $"{_percent}%";
        TextRenderer.DrawText(
            graphics,
            percentText,
            Theme.BodySmall,
            new Rectangle(Width - 64, 0, 64, 18),
            Theme.Ink,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        var track = new Rectangle(0, 24, Width - 1, 7);
        using (var brush = new SolidBrush(Theme.Track))
        {
            graphics.FillRectangle(brush, track);
        }

        Rectangle fill = Rectangle.Empty;
        if (Indeterminate)
        {
            int chunkWidth = Math.Max(48, (int)(Width * 0.28f));
            int offset = (int)((Width + chunkWidth) * (_marquee / 120f)) - chunkWidth;
            int left = Math.Max(0, offset);
            int right = Math.Min(Width - 1, left + chunkWidth);
            if (right > left)
            {
                fill = new Rectangle(left, 24, right - left, 7);
            }
        }
        else if (_percent > 0)
        {
            fill = new Rectangle(0, 24, Math.Max(4, (int)((Width - 1) * (_percent / 100f))), 7);
        }

        if (fill.Width > 0)
        {
            using var brush = new SolidBrush(Theme.Accent);
            graphics.FillRectangle(brush, fill);
        }

        using (var pen = new Pen(Theme.Border))
        {
            graphics.DrawRectangle(pen, 0, 24, Width - 1, 7);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _animation.Dispose();
        }

        base.Dispose(disposing);
    }
}
