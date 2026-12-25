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

        // 注意：旧字体可能仍被控件或 UiScale 快照引用，绝不能在这里 Dispose，
        // 否则尚未创建句柄的 TextBox 一建句柄就会因访问已释放的 Font 抛
        // ArgumentException("Parameter is not valid.")。旧实例交给 GC 回收即可。
        _body = null;
        _bodySmall = null;
    }

    public static int ControlHeight => S(28);

    public static int ButtonHeight => S(28);

    public static int PagePadding => S(16);

    // 画布与表面：浅灰蓝底 + 白色卡片，侧栏用深石板色压住视觉重心
    public static readonly Color Canvas = Color.FromArgb(0xF4, 0xF6, 0xFA);
    public static readonly Color Surface = Color.FromArgb(0xFF, 0xFF, 0xFF);
    public static readonly Color Border = Color.FromArgb(0xDC, 0xE3, 0xED);
    public static readonly Color ControlBorder = Color.FromArgb(0xC5, 0xCE, 0xDC);
    public static readonly Color Track = Color.FromArgb(0xE6, 0xEB, 0xF2);
    public static readonly Color Hover = Color.FromArgb(0xEE, 0xF3, 0xFB);

    // 文字
    public static readonly Color Ink = Color.FromArgb(0x1F, 0x29, 0x37);
    public static readonly Color Muted = Color.FromArgb(0x64, 0x74, 0x8B);

    // 主色（默认按钮与聚焦框）
    public static readonly Color Accent = Color.FromArgb(0x25, 0x63, 0xEB);
    public static readonly Color AccentHover = Color.FromArgb(0x1D, 0x4E, 0xD8);
    public static readonly Color AccentPressed = Color.FromArgb(0x1E, 0x40, 0xAF);
    public static readonly Color AccentSoft = Color.FromArgb(0xDB, 0xEA, 0xFE);

    // 语义色
    public static readonly Color Success = Color.FromArgb(0x15, 0x80, 0x3D);
    public static readonly Color Warning = Color.FromArgb(0xB4, 0x53, 0x09);
    public static readonly Color Danger = Color.FromArgb(0xDC, 0x26, 0x26);

    public static readonly Color DisabledText = Color.FromArgb(0x94, 0xA3, 0xB8);

    // 侧栏
    public static readonly Color Rail = Color.FromArgb(0x1E, 0x29, 0x3B);
    public static readonly Color RailHover = Color.FromArgb(0x2A, 0x3A, 0x52);
    public static readonly Color RailSelected = Color.FromArgb(0x33, 0x41, 0x55);
    public static readonly Color RailText = Color.FromArgb(0xCB, 0xD5, 0xE1);
    public static readonly Color RailTextMuted = Color.FromArgb(0x94, 0xA3, 0xB8);
    public static readonly Color RailTextSelected = Color.FromArgb(0xFF, 0xFF, 0xFF);
    public static readonly Color RailDivider = Color.FromArgb(0x33, 0x41, 0x55);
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
