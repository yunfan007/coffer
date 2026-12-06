namespace Coffer;

/// <summary>
/// 设计令牌：颜色直接取系统色，间距取 8 的倍数，控件 28px 高、直角描边。
/// 桌面程序跟着系统配色走，不另造一套网页色板。
/// </summary>
internal static class Theme
{
    public const int ControlHeight = 28;
    public const int ButtonHeight = 28;
    public const int PagePadding = 16;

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

    public static readonly Font Body = new("Microsoft YaHei UI", 9F);
    public static readonly Font BodySmall = new("Microsoft YaHei UI", 8.25F);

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
