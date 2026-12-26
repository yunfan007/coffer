namespace Coffer.Core.IO;

/// <summary>
/// 先写临时文件，全部校验通过后再原子改名。任何异常/取消都会删除半成品，
/// 保证输出目录里不会出现“看起来成功、其实损坏”的文件。
/// </summary>
internal sealed class AtomicFileWriter : IDisposable
{
    private const string TempSuffix = ".cfrpart";
    private readonly bool _overwrite;
    private bool _committed;

    /// <param name="finalPath">最终输出路径。</param>
    /// <param name="overwrite">
    /// 仅当调用方明确选择了覆盖策略且目标文件确实已存在时为 true；
    /// 自动改名/失败策略下提交时若目标文件中途出现，宁可失败也不静默覆盖。
    /// </param>
    public AtomicFileWriter(string finalPath, bool overwrite = false)
    {
        FinalPath = finalPath;
        TempPath = finalPath + TempSuffix;
        _overwrite = overwrite;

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
        File.Move(TempPath, FinalPath, overwrite: _overwrite);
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
