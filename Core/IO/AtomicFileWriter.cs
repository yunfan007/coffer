namespace Coffer.Core.IO;

/// <summary>
/// 先写临时文件，全部校验通过后再原子改名。任何异常/取消都会删除半成品，
/// 保证输出目录里不会出现“看起来成功、其实损坏”的文件。
/// </summary>
internal sealed class AtomicFileWriter : IDisposable
{
    private const string TempSuffix = ".cfrpart";
    private bool _committed;

    public AtomicFileWriter(string finalPath)
    {
        FinalPath = finalPath;
        TempPath = finalPath + TempSuffix;

        if (File.Exists(TempPath))
        {
            File.Delete(TempPath);
        }

        Stream = new FileStream(
            TempPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            64 * 1024,
            FileOptions.SequentialScan);
    }

    public string FinalPath { get; }

    public string TempPath { get; }

    public FileStream Stream { get; }

    public void Commit()
    {
        if (_committed)
        {
            return;
        }

        Stream.Flush(flushToDisk: true);
        Stream.Dispose();
        File.Move(TempPath, FinalPath, overwrite: true);
        _committed = true;
    }

    public void Dispose()
    {
        if (_committed)
        {
            return;
        }

        try
        {
            Stream.Dispose();
        }
        catch (Exception)
        {
            // 已在异常路径上，忽略关闭失败
        }

        try
        {
            if (File.Exists(TempPath))
            {
                File.Delete(TempPath);
            }
        }
        catch (Exception)
        {
            // 临时文件残留不影响结果正确性
        }
    }
}
