using System.IO.Compression;

namespace Coffer.Core.IO;

/// <summary>
/// ZIP 的 DOS 时间戳只支持 1980-01-01 到 2107-12-31；文件系统里更早或更晚的时间
/// 直接写入 ZipArchiveEntry.LastWriteTime 会抛异常，因此统一钳制到合法区间。
/// </summary>
internal static class ZipTimestamp
{
    private static readonly DateTime MinValue = new(1980, 1, 1, 0, 0, 0, DateTimeKind.Local);
    private static readonly DateTime MaxValue = new(2107, 12, 31, 23, 59, 58, DateTimeKind.Local);

    public static DateTime Clamp(DateTime value)
    {
        if (value.Kind == DateTimeKind.Utc)
        {
            value = value.ToLocalTime();
        }
        else if (value.Kind == DateTimeKind.Unspecified)
        {
            value = DateTime.SpecifyKind(value, DateTimeKind.Local);
        }

        if (value < MinValue)
        {
            return MinValue;
        }

        if (value > MaxValue)
        {
            return MaxValue;
        }

        return value;
    }

    public static void Set(ZipArchiveEntry entry, DateTime value)
        => entry.LastWriteTime = Clamp(value);
}