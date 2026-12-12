namespace Coffer;

/// <summary>
/// 设计令牌：颜色直接取系统色，间距取 8 的倍数，控件 28px 高、直角描边。
/// 桌面程序跟着系统配色走，不另造一套网页色板。
/// 这里的像素值都是 96 DPI 下的设计值，实际尺寸统一乘 <see cref="Scale"/>。
/// </summary>
internal static class Theme
{
    private static float _scale = 1f;
    private static float _fontScale = 1f;
    private static Font? _body;
    private static Font? _bodySmall;

    /// <summary>几何倍率：设计像素 → 设备像素。</summary>
    public static float Scale => _scale;

    /// <summary>字号倍率：设计字号 → 实际字号（已把 DPI 折算进去）。</summary>
    public static float FontScale => _fontScale;

    /// <summary>按当前倍率换算一个设计像素值。</summary>
    public static int S(int designPixels) => Math.Max(1, (int)Math.Round(designPixels * _scale));

    /// <summary>按当前倍率换算一个设计像素值，允许得 0（描边、内缩这类）。</summary>
    public static int S0(int designPixels) => (int)Math.Round(designPixels * _scale);

    public static float SF(float designPixels) => designPixels * _scale;

    /// <summary>由界面缩放层调用：几何倍率与字号倍率一起换。</summary>
    public static void SetScale(float geometryScale, float fontScale)
    {
        _scale = geometryScale > 0 ? geometryScale : 1f;
        _fontScale = fontScale > 0 ? fontScale : _scale;
        _body?.Dispose();
        _body = null;
        _bodySmall?.Dispose();
        _bodySmall = null;
    }

    public static int ControlHeight => S(28);

    public static int ButtonHeight => S(28);

    public static int PagePadding => S(16);

    // 画布与表面
    public static readonly Color Canvas = SystemColors.Control;
    public static readonly Color Surface = SystemColors.Window;
    public static readonly Color Border = SystemColors.ControlDark;
    public static readonly Color ControlBorder = SystemColors.ControlDark;
    public static readonly Color Track = SystemColors.ControlLight;
    public static readonly Color Hover = SystemColors.ControlLight;

    // 文字
    public static readonly Color Ink = SystemColors.ControlText;
    public static readonly Color Muted = SystemColors.GrayText;

    // 主色（默认按钮与聚焦框）
    public static readonly Color Accent = SystemColors.Highlight;
    public static readonly Color AccentHover = Color.FromArgb(0x00, 0x5A, 0x9E);
    public static readonly Color AccentPressed = Color.FromArgb(0x00, 0x3C, 0x6E);
    public static readonly Color AccentSoft = Color.FromArgb(0xCC, 0xE8, 0xFF);
    // 语义色：只用深色字与描边，底色跟画布走
    public static readonly Color Success = Color.FromArgb(0x0F, 0x6B, 0x2E);
    public static readonly Color Warning = Color.FromArgb(0x8A, 0x5A, 0x00);
    public static readonly Color Danger = Color.FromArgb(0xA8, 0x1D, 0x14);

    public static readonly Color DisabledText = SystemColors.GrayText;

    public const float BodySize = 9F;
    public const float BodySmallSize = 8.25F;

    public static Font Body => _body ??= new Font("Microsoft YaHei UI", BodySize * _fontScale);

    public static Font BodySmall => _bodySmall ??= new Font("Microsoft YaHei UI", BodySmallSize * _fontScale);

    /// <summary>把字节数格式化为界面可读文本。</summary>
    public static string FormatSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} B" : $"{value:0.##} {units[unit]}";
    }
}
