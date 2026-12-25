namespace Coffer;

/// <summary>
/// 界面缩放层：把设计器里那套 96 DPI 的绝对坐标，按一个统一倍率搬到当前屏幕上。
///
/// 走自己的缩放而不是 WinForms 的 AutoScaleMode.Dpi，是因为 AutoScaleMode 只管控件外框，
/// 不管自绘控件里的字号与内缩；而且它把窗口按 DPI 一比一放大，300% 下 1224 宽的窗会变成
/// 3672 像素，比屏幕还宽。这里统一算一个倍率 k：既不大于系统 DPI 倍率，也必须让整窗塞进
/// 工作区，然后几何与字号一起乘 k，界面永远是设计稿的等比放大，不会这边撑破、那边错位。
/// </summary>
internal sealed class UiScale
{
    private const int DesignWidth = 1224;
    private const int DesignHeight = 570;

    private readonly Form _form;
    private readonly Dictionary<Control, Snapshot> _snapshots = new();
    private readonly List<Font> _appliedFonts = new();
    private readonly Size _baseClient;

    public UiScale(Form form)
    {
        _form = form;
        _baseClient = form.ClientSize;
        Capture(form);
    }

    /// <summary>当前实际使用的倍率，供探针与状态栏显示。</summary>
    public float Applied { get; private set; } = 1f;

    /// <summary>按当前屏幕与 DPI 重新算一遍并套上去。</summary>
    public void Refresh()
    {
        float dpi = _form.DeviceDpi;
        if (dpi <= 0)
        {
            dpi = 96f;
        }

        float dpiScale = dpi / 96f;

        Rectangle work = Screen.FromControl(_form).WorkingArea;
        float fitWidth = (work.Width - 24f) / DesignWidth;
        float fitHeight = (work.Height - 48f) / DesignHeight;
        float fit = Math.Min(fitWidth, fitHeight);

        // 先跟着系统 DPI 走；屏幕装不下就往回收，但不小于 100%，再小字就看不清了
        float geometry = Math.Min(dpiScale, fit);
        geometry = Math.Clamp(geometry, 1f, Math.Max(1f, dpiScale));

        // 字号用真实 DPI 折算：9pt 在 96 DPI 是 12px，在 192 DPI 是 24px，这里只要乘 k 就对齐
        float fontScale = geometry * 96f / _form.DeviceDpi;

        // 屏幕连 100% 的窗都放不下（小屏 + 大缩放）：不再缩字，改成页内滚动，至少每个控件都能摸到
        bool needsScroll = fit < 1f;

        Apply(geometry, fontScale, needsScroll);
    }

    private void Apply(float geometry, float fontScale, bool needsScroll)
    {
        Suspend(_form, true);

        Applied = geometry;
        Theme.SetScale(geometry, fontScale);

        _form.ClientSize = new Size(
            Math.Max(1, (int)Math.Round(_baseClient.Width * geometry)),
            Math.Max(1, (int)Math.Round(_baseClient.Height * geometry)));

        List<Font> previous = new(_appliedFonts);
        _appliedFonts.Clear();
        ApplyTo(_form, geometry, fontScale);

        // 所有控件都换上新字体后再释放上一轮由本类创建的字体实例
        foreach (Font font in previous)
        {
            font.Dispose();
        }

        foreach (Control control in Descendants(_form))
        {
            if (control is TabPage page)
            {
                page.AutoScroll = needsScroll;
            }
        }

        Suspend(_form, false);
        _form.PerformLayout();
        _form.Invalidate(true);
    }

    private static void Suspend(Control control, bool suspend)
    {
        if (suspend)
        {
            control.SuspendLayout();
            foreach (Control child in control.Controls)
            {
                Suspend(child, true);
            }
        }
        else
        {
            foreach (Control child in control.Controls)
            {
                Suspend(child, false);
            }

            control.ResumeLayout(false);
        }
    }

    private void ApplyTo(Control parent, float geometry, float fontScale)
    {
        foreach (Control child in parent.Controls)
        {
            Snapshot snapshot = SnapshotOf(child);

            // 字号：所有控件都换，自绘控件内部的文字跟着走。
            // 用构造时记下的字族名字新建，绝不复用可能已被释放的 Font 实例。
            var font = new Font(snapshot.FontFamilyName, snapshot.FontSize * fontScale, snapshot.FontStyle, GraphicsUnit.Point);
            _appliedFonts.Add(font);
            child.Font = font;

            child.Padding = ScalePadding(snapshot.Padding, geometry);
            child.Margin = ScalePadding(snapshot.Margin, geometry);

            if (child is TabPage)
            {
                // 页的尺寸由 TabControl 给，别插手
            }
            else if (child.Dock != DockStyle.None)
            {
                // 停靠的控件位置由布局器给，只把"厚度"换掉
                switch (child.Dock)
                {
                    case DockStyle.Left:
                    case DockStyle.Right:
                        child.Width = Scale(snapshot.Bounds.Width, geometry);
                        break;
                    case DockStyle.Top:
                    case DockStyle.Bottom:
                        child.Height = Scale(snapshot.Bounds.Height, geometry);
                        break;
                }
            }
            else if (parent is not TableLayoutPanel)
            {
                child.Location = new Point(
                    Scale(snapshot.Bounds.X, geometry),
                    Scale(snapshot.Bounds.Y, geometry));

                if (child is DateTimePicker)
                {
                    // 日期框的高跟着字号走，自己算
                    child.Width = Scale(snapshot.Bounds.Width, geometry);
                }
                else
                {
                    child.Size = new Size(
                        Scale(snapshot.Bounds.Width, geometry),
                        Scale(snapshot.Bounds.Height, geometry));
                }
            }

            if (child is TableLayoutPanel table)
            {
                ScaleTableStyles(table, snapshot, geometry);
            }

            ApplyTo(child, geometry, fontScale);
        }
    }

    private static void ScaleTableStyles(TableLayoutPanel table, Snapshot snapshot, float geometry)
    {
        for (int index = 0; index < table.RowStyles.Count && index < snapshot.Rows.Length; index++)
        {
            (SizeType type, float value) = snapshot.Rows[index];
            if (type == SizeType.Absolute)
            {
                table.RowStyles[index].SizeType = SizeType.Absolute;
                table.RowStyles[index].Height = (float)Math.Round(value * geometry, 2);
            }
        }

        for (int index = 0; index < table.ColumnStyles.Count && index < snapshot.Columns.Length; index++)
        {
            (SizeType type, float value) = snapshot.Columns[index];
            if (type == SizeType.Absolute)
            {
                table.ColumnStyles[index].SizeType = SizeType.Absolute;
                table.ColumnStyles[index].Width = (float)Math.Round(value * geometry, 2);
            }
        }
    }

    private Snapshot SnapshotOf(Control control)
    {
        if (_snapshots.TryGetValue(control, out Snapshot? snapshot))
        {
            return snapshot;
        }

        Font sourceFont = control.Font;
        snapshot = new Snapshot
        {
            Bounds = control.Bounds,
            FontFamilyName = sourceFont.FontFamily.Name,
            FontSize = sourceFont.Size,
            FontStyle = sourceFont.Style,
            Padding = control.Padding,
            Margin = control.Margin,
        };

        _snapshots[control] = snapshot;

        if (control is TableLayoutPanel table)
        {
            snapshot.Rows = table.RowStyles.Cast<RowStyle>().Select(r => (r.SizeType, r.Height)).ToArray();
            snapshot.Columns = table.ColumnStyles.Cast<ColumnStyle>().Select(c => (c.SizeType, c.Width)).ToArray();
        }

        return snapshot;
    }

    private void Capture(Control control)
    {
        SnapshotOf(control);
        foreach (Control child in control.Controls)
        {
            Capture(child);
        }
    }

    private static int Scale(int value, float geometry) => (int)Math.Round(value * geometry);

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (Control nested in Descendants(child))
            {
                yield return nested;
            }
        }
    }

    private static Padding ScalePadding(Padding padding, float geometry)
    {
        if (padding.All == 0)
        {
            return padding;
        }

        return new Padding(
            Scale(padding.Left, geometry),
            Scale(padding.Top, geometry),
            Scale(padding.Right, geometry),
            Scale(padding.Bottom, geometry));
    }

    private sealed class Snapshot
    {
        public Rectangle Bounds;
        public string FontFamilyName = "Microsoft YaHei UI";
        public float FontSize = Theme.BodySize;
        public FontStyle FontStyle = FontStyle.Regular;
        public Padding Padding;
        public Padding Margin;
        public (SizeType Type, float Value)[] Rows = Array.Empty<(SizeType, float)>();
        public (SizeType Type, float Value)[] Columns = Array.Empty<(SizeType, float)>();
    }
}

