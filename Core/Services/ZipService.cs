using System.Buffers;
using System.IO.Compression;
using Coffer.Core.Abstractions;
using Coffer.Core.Format;
using Coffer.Core.IO;
using Coffer.Core.Results;

namespace Coffer.Core.Services;

public sealed record CompressRequest(
    string SourceDirectory,
    string OutputDirectory,
    CollisionPolicy Collision = CollisionPolicy.Rename);

public sealed record DecompressRequest(
    string ArchivePath,
    string OutputDirectory,
    CollisionPolicy Collision = CollisionPolicy.Rename);

/// <summary>
/// 打包/解包。解压先落到同盘暂存目录并逐条校验条目路径，防 Zip Slip；
/// 合并阶段先完整预检冲突再落位，覆盖前把旧文件移入暂存备份，任一步失败或取消都会回滚，
/// 保证目标目录不会留下半截文件或只覆盖了一半的结果。
/// </summary>
public sealed class ZipService
{
    private readonly ILog _log;

    public ZipService(ILog? log = null) => _log = log ?? NullLog.Instance;

    public OperationResult Compress(
        CompressRequest request,
        IProgress<ProgressReport>? progress = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return CompressCore(request, progress, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            _log.Info("压缩已取消");
            return OperationResult.Fail(CofferError.Cancelled, "操作已取消，未生成压缩包。");
        }
        catch (CofferException ex)
        {
            _log.Warn($"压缩失败：{ex.Message}");
            return OperationResult.Fail(ex.Error, ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            _log.Error("压缩失败：没有访问权限", ex);
            return OperationResult.Fail(CofferError.OutputNotWritable, "没有权限读取源文件夹或写入输出目录。");
        }
        catch (IOException ex)
        {
            _log.Error("压缩失败：读写异常", ex);
            return OperationResult.Fail(CofferError.ArchiveFailure, "压缩失败，文件可能被占用或磁盘异常。");
        }
        catch (Exception ex)
        {
            _log.Error("压缩失败：未预期异常", ex);
            return OperationResult.Fail(CofferError.InternalFailure, "发生未预期的错误：" + ex.Message);
        }
    }

    public OperationResult Decompress(
        DecompressRequest request,
        IProgress<ProgressReport>? progress = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return DecompressCore(request, progress, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            _log.Info("解压已取消");
            return OperationResult.Fail(CofferError.Cancelled, "操作已取消，未写入任何文件。");
        }
        catch (CofferException ex)
        {
            _log.Warn($"解压失败：{ex.Message}");
            return OperationResult.Fail(ex.Error, ex.Message);
        }
        catch (InvalidDataException ex)
        {
            _log.Error("解压失败：压缩包损坏", ex);
            return OperationResult.Fail(CofferError.ArchiveFailure, "压缩包已损坏或不是受支持的 ZIP 格式。");
        }
        catch (UnauthorizedAccessException ex)
        {
            _log.Error("解压失败：没有访问权限", ex);
            return OperationResult.Fail(CofferError.OutputNotWritable, "没有权限写入输出目录。");
        }
        catch (IOException ex)
        {
            _log.Error("解压失败：读写异常", ex);
            return OperationResult.Fail(CofferError.ArchiveFailure, "解压失败，文件可能被占用或磁盘异常。");
        }
        catch (Exception ex)
        {
            _log.Error("解压失败：未预期异常", ex);
            return OperationResult.Fail(CofferError.InternalFailure, "发生未预期的错误：" + ex.Message);
        }
    }

    private OperationResult CompressCore(
        CompressRequest request,
        IProgress<ProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.SourceDirectory) || !Directory.Exists(request.SourceDirectory))
        {
            throw new CofferException(CofferError.InputNotFound, "要压缩的文件夹不存在。");
        }

        string sourceRoot = Path.GetFullPath(request.SourceDirectory);
        if (!string.IsNullOrWhiteSpace(request.OutputDirectory))
        {
            string outputCandidate;
            try
            {
                outputCandidate = Path.GetFullPath(request.OutputDirectory);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw new CofferException(CofferError.InvalidArgument, "输出路径不合法。");
            }

            if (PathGuard.IsSameOrWithin(sourceRoot, outputCandidate))
            {
                throw new CofferException(CofferError.InvalidArgument, "输出目录不能位于待压缩文件夹内部，否则会把压缩包本身打进去。");
            }
        }

        List<string> files;
        List<string> directories;
        try
        {
            DirectoryScanner.Scan(sourceRoot, out files, out directories);
        }
        catch (UnauthorizedAccessException)
        {
            throw new CofferException(CofferError.OutputNotWritable, "部分子文件夹无权访问，压缩已中止。");
        }

        if (files.Count == 0 && directories.Count == 0)
        {
            throw new CofferException(CofferError.InvalidArgument, "该文件夹是空的，没有可压缩的内容。");
        }

        // 源文件夹确认有内容且可访问后再创建输出目录，失败时不留下空目录。
        bool createdOutputDirectory = !Directory.Exists(request.OutputDirectory);
        OperationResult directoryCheck = PathGuard.EnsureWritableDirectory(request.OutputDirectory);
        if (!directoryCheck.Succeeded)
        {
            if (createdOutputDirectory)
            {
                PathGuard.TryRemoveEmptyDirectory(request.OutputDirectory);
            }

            return directoryCheck;
        }

        // 建目录后仍可能因文件被占用、取消或磁盘异常而失败，未提交时把本次新建的空目录清掉。
        bool committed = false;
        try
        {
            long totalBytes = 0;
            foreach (string file in files)
            {
                totalBytes += new FileInfo(file).Length;
            }

            string archiveName = $"Coffer_{DateTime.Now:yyyy.MM.dd_HHmm}_Compress.zip";
            string? finalPath = PathGuard.ResolveOutputPath(request.OutputDirectory, archiveName, request.Collision, out string? conflict);
            if (finalPath is null)
            {
                throw new CofferException(CofferError.Conflict, conflict ?? "输出目录中已存在同名压缩包。");
            }

            // ZIP 即使使用压缩，也可能因大量条目或不可压缩数据比源文件略大，预留条目头与压缩余量。
            long zipOverhead = Math.Max(64 * 1024, files.Count * 256L);
            long requiredSpace = totalBytes > long.MaxValue - zipOverhead ? long.MaxValue : totalBytes + zipOverhead;
            OperationResult spaceCheck = DiskSpace.EnsureFreeSpace(request.OutputDirectory, requiredSpace);
            if (!spaceCheck.Succeeded)
            {
                return spaceCheck;
            }

            using var writer = new AtomicFileWriter(finalPath, request.Collision == CollisionPolicy.Overwrite && File.Exists(finalPath));

            var reporter = new ProgressReporter(progress);
            reporter.Report(ProgressPhase.Processing, 0, totalBytes, force: true);

            byte[] buffer = ArrayPool<byte>.Shared.Rent(FormatLimits.BufferSize);
            try
            {
                long done = 0;
                using (var archive = new ZipArchive(writer.Stream, ZipArchiveMode.Create, leaveOpen: true))
                {
                    foreach (string file in files)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        string relative = Path.GetRelativePath(sourceRoot, file).Replace('\\', '/');
                        ZipArchiveEntry entry = archive.CreateEntry(relative, CompressionLevel.Optimal);
                        ZipTimestamp.Set(entry, File.GetLastWriteTime(file));

                        using Stream entryStream = entry.Open();
                        using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan);
                        int read;
                        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            entryStream.Write(buffer, 0, read);
                            done += read;
                            reporter.Report(ProgressPhase.Processing, done, totalBytes);
                        }
                    }

                    // 保留空目录结构
                    foreach (string directory in directories)
                    {
                        if (!Directory.EnumerateFileSystemEntries(directory).Any())
                        {
                            string relative = Path.GetRelativePath(sourceRoot, directory).Replace('\\', '/');
                            archive.CreateEntry(relative + "/");
                        }
                    }
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }

            reporter.Report(ProgressPhase.Finalizing, totalBytes, totalBytes, force: true);
            writer.Commit();
            committed = true;

            string summary = files.Count > 0
                ? $"已压缩 {files.Count} 个文件（{DiskSpace.FormatSize(totalBytes)}）"
                : $"已压缩空文件夹结构（{directories.Count} 个文件夹）";
            _log.Info($"压缩完成：{sourceRoot} → {Path.GetFileName(finalPath)}（{files.Count} 个文件，{DiskSpace.FormatSize(totalBytes)}）");
            return OperationResult.Ok(summary, finalPath, totalBytes);
        }
        finally
        {
            if (!committed && createdOutputDirectory)
            {
                PathGuard.TryRemoveEmptyDirectory(request.OutputDirectory);
            }
        }
    }

    private OperationResult DecompressCore(
        DecompressRequest request,
        IProgress<ProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.ArchivePath) || !File.Exists(request.ArchivePath))
        {
            throw new CofferException(CofferError.InputNotFound, "找不到要解压的压缩包。");
        }

        using ZipArchive archive = ZipFile.OpenRead(request.ArchivePath);
        if (archive.Entries.Count == 0)
        {
            throw new CofferException(CofferError.InvalidArgument, "压缩包是空的，没有可解压的内容。");
        }

        string outputRoot = Path.GetFullPath(request.OutputDirectory);
        string stagingRoot = Path.Combine(outputRoot, ".Coffer-extract-" + Guid.NewGuid().ToString("N")[..8]);
        string stagingPrefix = stagingRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        long totalBytes = 0;
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if (!PathGuard.IsSafeArchiveEntry(entry.FullName))
            {
                throw new CofferException(CofferError.Corrupted, $"压缩包包含不安全的路径：{entry.FullName}");
            }

            if (entry.Length < 0 || totalBytes > long.MaxValue - entry.Length)
            {
                throw new CofferException(CofferError.Corrupted, "压缩包记录的解压大小异常。");
            }

            totalBytes += entry.Length;

            // 条目名里的空段（a//b）、. 段与重复分隔符落盘后都会规范化到同一路径。
            // 必须在写任何文件前按规范化后的绝对路径查重并检查文件/目录结构冲突，
            // 否则同名文件会在暂存目录里被后写入的条目静默覆盖，冲突结构会到写盘中途才报错。
            string relative = entry.FullName.Replace('\\', '/');
            string destination = Path.GetFullPath(Path.Combine(stagingRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!destination.StartsWith(stagingPrefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new CofferException(CofferError.Corrupted, $"压缩包包含越界路径：{entry.FullName}");
            }

            if (relative.EndsWith('/'))
            {
                if (seenFiles.Contains(destination))
                {
                    throw new CofferException(CofferError.Corrupted, $"压缩包内文件与文件夹路径冲突：{entry.FullName}");
                }

                seenDirectories.Add(destination);
                continue;
            }

            if (!seenFiles.Add(destination))
            {
                throw new CofferException(CofferError.Corrupted, $"压缩包包含重复的条目路径：{entry.FullName}");
            }

            if (seenDirectories.Contains(destination))
            {
                throw new CofferException(CofferError.Corrupted, $"压缩包内文件与文件夹路径冲突：{entry.FullName}");
            }

            string? parent = Path.GetDirectoryName(destination);
            while (parent is not null && parent.StartsWith(stagingPrefix, StringComparison.OrdinalIgnoreCase))
            {
                if (seenFiles.Contains(parent))
                {
                    throw new CofferException(CofferError.Corrupted, $"压缩包内文件与文件夹路径冲突：{entry.FullName}");
                }

                seenDirectories.Add(parent);
                parent = Path.GetDirectoryName(parent);
            }
        }

        OperationResult spaceCheck = DiskSpace.EnsureFreeSpace(request.OutputDirectory, totalBytes);
        if (!spaceCheck.Succeeded)
        {
            return spaceCheck;
        }

        // 压缩包能打开且路径、重复与结构冲突全部预检通过后再创建输出目录和暂存目录。
        bool createdOutputDirectory = !Directory.Exists(request.OutputDirectory);
        OperationResult directoryCheck = PathGuard.EnsureWritableDirectory(request.OutputDirectory);
        if (!directoryCheck.Succeeded)
        {
            if (createdOutputDirectory)
            {
                PathGuard.TryRemoveEmptyDirectory(request.OutputDirectory);
            }

            return directoryCheck;
        }

        // 预检通过后仍可能在展开条目（CRC 校验失败、取消、磁盘异常）或合并阶段失败；
        // 未真正提交时把本次新建且已清空暂存的输出目录一并删除，已有目录保持原样。
        bool completed = false;
        byte[]? buffer = null;
        try
        {
            Directory.CreateDirectory(stagingRoot);

            var reporter = new ProgressReporter(progress);
            reporter.Report(ProgressPhase.Processing, 0, totalBytes, force: true);

            buffer = ArrayPool<byte>.Shared.Rent(FormatLimits.BufferSize);
            long done = 0;
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string relative = entry.FullName.Replace('\\', '/');
                string destination = Path.Combine(stagingRoot, relative.Replace('/', Path.DirectorySeparatorChar));

                if (!PathGuard.IsWithin(stagingRoot, destination))
                {
                    throw new CofferException(CofferError.Corrupted, $"压缩包包含越界路径：{entry.FullName}");
                }

                if (relative.EndsWith('/'))
                {
                    Directory.CreateDirectory(destination);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

                using Stream entryStream = entry.Open();
                using var target = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.SequentialScan);
                uint crcState = Crc32.Initial;
                int read;
                while ((read = entryStream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    target.Write(buffer, 0, read);
                    crcState = Crc32.Update(crcState, buffer.AsSpan(0, read));
                    done += read;
                    reporter.Report(ProgressPhase.Processing, done, totalBytes);
                }

                // .NET 的 ZipArchive 读取条目不主动核对 CRC-32，损坏数据会被静默写出并报告成功。
                if (Crc32.Finish(crcState) != unchecked((uint)entry.Crc32))
                {
                    throw new CofferException(CofferError.Corrupted, $"压缩包条目校验失败（CRC-32 不匹配）：{entry.FullName}");
                }

                target.Flush(flushToDisk: true);
            }

            reporter.Report(ProgressPhase.Finalizing, totalBytes, totalBytes, force: true);

            int moved = MergeStaging(stagingRoot, outputRoot, request.Collision, cancellationToken);
            reporter.Report(ProgressPhase.Finalizing, totalBytes, totalBytes, force: true);
            completed = true;

            _log.Info($"解压完成：{Path.GetFileName(request.ArchivePath)} → {outputRoot}（{moved} 个文件）");
            return OperationResult.Ok($"已解压 {moved} 个文件到 {outputRoot}", outputRoot, totalBytes);
        }
        finally
        {
            if (buffer is not null)
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }

            TryDeleteDirectory(stagingRoot);
            if (!completed && createdOutputDirectory)
            {
                PathGuard.TryRemoveEmptyDirectory(outputRoot);
            }
        }
    }

    private int MergeStaging(string stagingRoot, string outputRoot, CollisionPolicy policy, CancellationToken cancellationToken)
    {
        // 第一步：只做只读预检，把目录冲突、同名冲突和最终落位路径全部算清楚，此时不碰目标目录。
        var destinationDirectories = new List<string>();
        foreach (string directory in Directory.EnumerateDirectories(stagingRoot, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string relative = Path.GetRelativePath(stagingRoot, directory);
            string destination = Path.Combine(outputRoot, relative);
            if (File.Exists(destination))
            {
                throw new CofferException(CofferError.Conflict, $"目标路径已被同名文件占用，无法创建文件夹：{relative}");
            }

            destinationDirectories.Add(destination);
        }

        var planned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var moves = new List<(string Source, string Destination, bool Overwrite)>();
        foreach (string file in Directory.EnumerateFiles(stagingRoot, "*", SearchOption.AllDirectories)
                     .OrderBy(path => Path.GetRelativePath(stagingRoot, path), StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();

            string relative = Path.GetRelativePath(stagingRoot, file);
            string fullDestination = Path.Combine(outputRoot, relative);
            string? resolved = PathGuard.ResolveOutputPath(
                Path.GetDirectoryName(fullDestination)!,
                Path.GetFileName(fullDestination),
                policy,
                out string? error,
                planned);

            if (resolved is null)
            {
                throw new CofferException(CofferError.Conflict, error ?? "目标目录中存在同名文件。");
            }

            planned.Add(resolved);
            moves.Add((file, resolved, policy == CollisionPolicy.Overwrite && File.Exists(resolved)));
        }

        // 第二步：创建目录并落位文件。覆盖旧文件前先移入暂存目录备份；任何一步失败都逆序回滚。
        var createdDirectories = new List<string>();
        var placed = new List<(string Destination, string? BackupPath, bool HasNewFile)>();
        string? backupRoot = null;
        bool completed = false;
        try
        {
            foreach (string directory in destinationDirectories.OrderBy(CountDepth).ThenBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                    createdDirectories.Add(directory);
                }
            }

            foreach ((string source, string destination, bool overwrite) in moves)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string? backupPath = null;
                if (File.Exists(destination))
                {
                    if (!overwrite)
                    {
                        throw new CofferException(CofferError.Conflict, $"目标文件在解压期间被占用：{Path.GetFileName(destination)}");
                    }

                    backupRoot ??= Path.Combine(stagingRoot, ".coffer-backup-" + Guid.NewGuid().ToString("N")[..8]);
                    Directory.CreateDirectory(backupRoot);
                    backupPath = Path.Combine(backupRoot, Guid.NewGuid().ToString("N"));
                    File.Move(destination, backupPath, overwrite: false);
                }
                else if (Directory.Exists(destination))
                {
                    throw new CofferException(CofferError.Conflict, $"目标路径已被同名文件夹占用：{Path.GetFileName(destination)}");
                }

                placed.Add((destination, backupPath, false));
                File.Move(source, destination, overwrite: false);
                placed[^1] = (destination, backupPath, true);
            }

            completed = true;
            return moves.Count;
        }
        finally
        {
            if (!completed)
            {
                RollbackPlaced(placed, createdDirectories);
            }
        }
    }

    private static int CountDepth(string path)
        => path.Count(ch => ch == Path.DirectorySeparatorChar || ch == Path.AltDirectorySeparatorChar);

    private void RollbackPlaced(
        List<(string Destination, string? BackupPath, bool HasNewFile)> placed,
        List<string> createdDirectories)
    {
        for (int index = placed.Count - 1; index >= 0; index--)
        {
            (string destination, string? backupPath, bool hasNewFile) = placed[index];
            try
            {
                if (hasNewFile && File.Exists(destination))
                {
                    File.Delete(destination);
                }

                if (backupPath is not null && File.Exists(backupPath))
                {
                    File.Move(backupPath, destination, overwrite: true);
                }
            }
            catch (Exception ex)
            {
                _log.Error($"解压回滚失败：{destination}", ex);
            }
        }

        foreach (string directory in createdDirectories.OrderByDescending(CountDepth).ThenByDescending(path => path.Length))
        {
            try
            {
                if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                {
                    Directory.Delete(directory);
                }
            }
            catch (Exception)
            {
                // 目录里已有外部写入或其他进程占用时保持原样
            }
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception)
        {
            // 暂存目录清理失败不影响结果
        }
    }
}
