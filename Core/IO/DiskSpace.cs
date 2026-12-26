using Coffer.Core.Results;

namespace Coffer.Core.IO;

internal static class DiskSpace
{
    private const long SafetyMargin = 8L * 1024 * 1024;

    public static OperationResult EnsureFreeSpace(string directory, long requiredBytes)
    {
        try
        {
            string root = Path.GetPathRoot(Path.GetFullPath(directory)) ?? string.Empty;
            if (root.Length == 0)
            {
                return OperationResult.Ok(string.Empty);
            }

            var drive = new DriveInfo(root);
            if (!drive.IsReady)
            {
                return OperationResult.Ok(string.Empty);
            }

            long available = drive.AvailableFreeSpace;
            long needed = requiredBytes > long.MaxValue - SafetyMargin
                ? long.MaxValue
                : requiredBytes + SafetyMargin;
            if (requiredBytes > 0 && available < needed)
            {
                return OperationResult.Fail(
                    CofferError.InsufficientSpace,
                    $"磁盘空间不足：需要约 {FormatSize(requiredBytes)}，当前可用 {FormatSize(available)}。");
            }

            return OperationResult.Ok(string.Empty);
        }
        catch (Exception)
        {
            // 无法判断空间时不阻断任务，交给真实写入去报错
            return OperationResult.Ok(string.Empty);
        }
    }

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
