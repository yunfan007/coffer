using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using Coffer.Core.Abstractions;
using Coffer.Core.Crypto;
using Coffer.Core.Format;
using Coffer.Core.IO;
using Coffer.Core.Results;
using Coffer.Core.Time;

namespace Coffer.Core.Services;

/// <summary>
/// 保险箱核心：写入与读取 .cfr 文件。
/// 约定：失败一律返回结构化结果；输出文件只在完整性校验通过后才出现在目标目录。
/// </summary>
public sealed class FileVault
{
    private readonly ILog _log;

    public FileVault(ILog? log = null) => _log = log ?? NullLog.Instance;

    /// <summary>
    /// 只有需要判断许可时间的容器才值得查询网络时钟；永不过期、文件缺失或文件头无效时
    /// 直接返回 false，让解密流程省掉一次最多数秒的 NTP 查询并立即给出真实结果。
    /// </summary>
    public static bool NeedsTrustedTime(string? inputPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(inputPath) || !File.Exists(inputPath))
            {
                return false;
            }

            using var input = new FileStream(
                inputPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                4096,
                FileOptions.SequentialScan);
            HeaderReadResult header = HeaderReader.Read(input);
            return header.Ok && header.Header is not null && !header.Header.NeverExpires;
        }
        catch (Exception)
        {
            // 读取文件头失败时交给 Decrypt 报告具体错误，不因为预检再触发网络查询。
            return false;
        }
    }

    public OperationResult Encrypt(
        EncryptRequest request,
        IProgress<ProgressReport>? progress = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return EncryptCore(request, progress, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            _log.Info("加密已取消");
            return OperationResult.Fail(CofferError.Cancelled, "操作已取消，未生成任何文件。");
        }
        catch (CofferException ex)
        {
            _log.Warn($"加密失败：{ex.Message}");
            return OperationResult.Fail(ex.Error, ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            _log.Error("加密失败：没有访问权限", ex);
            return OperationResult.Fail(CofferError.OutputNotWritable, "没有权限访问源文件或输出目录。");
        }
        catch (IOException ex)
        {
            _log.Error("加密失败：读写异常", ex);
            return OperationResult.Fail(CofferError.IoFailure, "读写失败，文件可能被其它程序占用或磁盘异常。");
        }
        catch (CryptographicException ex)
        {
            _log.Error("加密失败：加密组件异常", ex);
            return OperationResult.Fail(CofferError.InternalFailure, "加密组件异常，请重试或更换输出目录。");
        }
        catch (Exception ex)
        {
            _log.Error("加密失败：未预期异常", ex);
            return OperationResult.Fail(CofferError.InternalFailure, "发生未预期的错误：" + ex.Message);
        }
    }

    public OperationResult Decrypt(
        DecryptRequest request,
        TrustedTime now,
        IProgress<ProgressReport>? progress = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return DecryptCore(request, now, progress, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            _log.Info("解密已取消");
            return OperationResult.Fail(CofferError.Cancelled, "操作已取消，未生成任何文件。");
        }
        catch (CofferException ex)
        {
            _log.Warn($"解密失败：{ex.Message}");
            return OperationResult.Fail(ex.Error, ex.Message);
        }
        catch (CryptographicException ex)
        {
            _log.Error("解密失败：数据或密钥异常", ex);
            return OperationResult.Fail(CofferError.Corrupted, "解密失败：数据损坏，或密码与文件不匹配。");
        }
        catch (UnauthorizedAccessException ex)
        {
            _log.Error("解密失败：没有访问权限", ex);
            return OperationResult.Fail(CofferError.OutputNotWritable, "没有权限访问源文件或输出目录。");
        }
        catch (IOException ex)
        {
            _log.Error("解密失败：读写异常", ex);
            return OperationResult.Fail(CofferError.IoFailure, "读写失败，文件可能被其它程序占用或磁盘异常。");
        }
        catch (Exception ex)
        {
            _log.Error("解密失败：未预期异常", ex);
            return OperationResult.Fail(CofferError.InternalFailure, "发生未预期的错误：" + ex.Message);
        }
    }

    private OperationResult EncryptCore(
        EncryptRequest request,
        IProgress<ProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Password))
        {
            throw new CofferException(CofferError.InvalidArgument, "密码不能为空。");
        }

        if (request.Password.Length > KeyMaterial.MaxPasswordLength)
        {
            throw new CofferException(CofferError.InvalidArgument, $"密码过长（最多 {KeyMaterial.MaxPasswordLength} 个字符）。");
        }

        if (string.IsNullOrWhiteSpace(request.InputPath) || !File.Exists(request.InputPath))
        {
            throw new CofferException(CofferError.InputNotFound, "源文件不存在，可能已被移动或删除。");
        }

        var info = new FileInfo(request.InputPath);
        if (info.Length > FormatLimits.MaxSupportedLength)
        {
            throw new CofferException(CofferError.InvalidArgument, "文件过大，超出当前版本支持的范围。");
        }

        long expiresAtTicks = 0;
        if (!request.NeverExpires)
        {
            DateTime expiresAt = request.ExpiresAt;
            if (expiresAt.Kind == DateTimeKind.Unspecified)
            {
                expiresAt = DateTime.SpecifyKind(expiresAt, DateTimeKind.Local);
            }

            // 统一换算到 UTC 再比较：直接拿 DateTime 与原值比较会忽略 Kind，
            // 调用方传入 UTC 时间时在非零时区会被错当成已过期或仍有效。
            if (expiresAt.ToUniversalTime() <= DateTime.UtcNow)
            {
                throw new CofferException(CofferError.InvalidArgument, "许可时间必须晚于当前时间。");
            }

            expiresAtTicks = expiresAt.ToUniversalTime().Ticks;
        }

        string originalName = Path.GetFileName(request.InputPath);
        if (Encoding.UTF8.GetByteCount(originalName) > FormatLimits.MaxNameBytes)
        {
            throw new CofferException(CofferError.InvalidArgument, "文件名过长，无法写入文件头。");
        }

        // 参数与许可时间都校验通过后才创建输出目录，失败时不留下空目录。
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

        // 建目录之后仍可能在打开源文件、校验磁盘余量或写入过程中失败；
        // 只有真正提交成功才保留本次新建的输出目录，否则离开时把空目录清掉。
        bool committed = false;
        try
        {
            string stem = Path.GetFileNameWithoutExtension(originalName);
            if (string.IsNullOrWhiteSpace(stem))
            {
                stem = "加密文件";
            }

            string? finalPath = PathGuard.ResolveOutputPath(
                request.OutputDirectory,
                stem + FormatLimits.Extension,
                request.Collision,
                out string? conflict);
            if (finalPath is null)
            {
                throw new CofferException(CofferError.Conflict, conflict ?? "输出目录中已存在同名文件。");
            }

            // 源文件本身以 .cfr 结尾且与输出同名时，Overwrite 也不能覆盖正在读取的源文件；
            // 与解密路径一致，改为自动改名保留源文件。
            if (string.Equals(Path.GetFullPath(finalPath), Path.GetFullPath(request.InputPath), StringComparison.OrdinalIgnoreCase))
            {
                finalPath = PathGuard.ResolveOutputPath(
                    request.OutputDirectory,
                    stem + FormatLimits.Extension,
                    CollisionPolicy.Rename,
                    out conflict);
                if (finalPath is null ||
                    string.Equals(Path.GetFullPath(finalPath), Path.GetFullPath(request.InputPath), StringComparison.OrdinalIgnoreCase))
                {
                    throw new CofferException(CofferError.Conflict, "输出路径与源文件相同，请更换输出目录或文件名。");
                }
            }

            OperationResult spaceCheck = DiskSpace.EnsureFreeSpace(request.OutputDirectory, info.Length + 64 * 1024);
            if (!spaceCheck.Succeeded)
            {
                return spaceCheck;
            }

            using var input = new FileStream(
                request.InputPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                64 * 1024,
                FileOptions.SequentialScan);

            // 只有明确选择“覆盖”且目标原本就存在时才允许提交时替换；自动改名/失败策略下不静默覆盖并发出现的新文件。
            bool overwriteAtCommit = request.Collision == CollisionPolicy.Overwrite && File.Exists(finalPath);
            using var writer = new AtomicFileWriter(finalPath, overwriteAtCommit);
            var reporter = new ProgressReporter(progress);
            reporter.Report(ProgressPhase.Preparing, 0, info.Length, force: true);

            WritePackage(input, writer.Stream, originalName, info.Length, request.Password, request.NeverExpires, expiresAtTicks, reporter, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            reporter.Report(ProgressPhase.Finalizing, info.Length, info.Length, force: true);
            cancellationToken.ThrowIfCancellationRequested();
            writer.Commit();
            committed = true;

            _log.Info($"加密完成：{originalName} → {Path.GetFileName(finalPath)}（{DiskSpace.FormatSize(info.Length)}）");
            return OperationResult.Ok($"已加密为 {Path.GetFileName(finalPath)}", finalPath, info.Length);
        }
        finally
        {
            if (!committed && createdOutputDirectory)
            {
                PathGuard.TryRemoveEmptyDirectory(request.OutputDirectory);
            }
        }
    }

    private OperationResult DecryptCore(
        DecryptRequest request,
        TrustedTime now,
        IProgress<ProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Password))
        {
            throw new CofferException(CofferError.InvalidArgument, "请输入解密密码。");
        }

        if (request.Password.Length > KeyMaterial.MaxPasswordLength)
        {
            throw new CofferException(CofferError.InvalidArgument, $"密码过长（最多 {KeyMaterial.MaxPasswordLength} 个字符）。");
        }

        if (string.IsNullOrWhiteSpace(request.InputPath) || !File.Exists(request.InputPath))
        {
            throw new CofferException(CofferError.InputNotFound, "找不到要解密的文件。");
        }

        using var input = new FileStream(
            request.InputPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            64 * 1024,
            FileOptions.SequentialScan);

        HeaderReadResult headerResult = HeaderReader.Read(input);
        if (!headerResult.Ok)
        {
            throw new CofferException(headerResult.Error, headerResult.Message ?? "无法解析文件头。");
        }

        FormatHeader header = headerResult.Header!;

        (byte[] encryptionKey, byte[] macKey) = KeyMaterial.Derive(request.Password, header.Salt, header.Iterations);
        using var keyScope = KeyScope.Hold(encryptionKey, macKey);
        byte[] keyCheck = KeyMaterial.ComputeKeyCheck(macKey, header.Salt, header.Iv);
        if (!CryptographicOperations.FixedTimeEquals(keyCheck, header.KeyCheck))
        {
            throw new CofferException(CofferError.WrongPassword, "密码不正确。");
        }

        long cipherLength = (header.PlainLength / 16 + 1) * 16;
        long expectedLength = headerResult.TotalLength + cipherLength + 32;
        if (input.Length != expectedLength)
        {
            throw new CofferException(CofferError.Corrupted, "文件大小与文件头记录不一致，文件可能已被截断或修改。");
        }

        string finalPath = BuildOutputPath(
            request.OutputDirectory,
            PathGuard.SanitizeFileName(header.FileName),
            request.InputPath,
            request.Collision,
            out bool overwriteAtCommit);

        OperationResult spaceCheck = DiskSpace.EnsureFreeSpace(request.OutputDirectory, header.PlainLength);
        if (!spaceCheck.Succeeded)
        {
            return spaceCheck;
        }

        // 文件头、密码与长度校验都通过后再创建输出目录。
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

        // 完整性校验要到读完整个密文才能确认；若失败且输出目录是本次新建的，离开时把空目录一并清掉。
        bool committed = false;
        try
        {
            using var writer = new AtomicFileWriter(finalPath, overwriteAtCommit);
            using var aes = Aes.Create();
            aes.Key = encryptionKey;
            aes.IV = header.Iv;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;

            using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, macKey);
            hmac.AppendData(headerResult.Raw);

            input.Position = headerResult.TotalLength;

            using var limited = new LimitedReadStream(input, cipherLength, leaveOpen: true);
            using var tee = new HmacReadStream(limited, hmac);
            using var crypto = new CryptoStream(tee, aes.CreateDecryptor(), CryptoStreamMode.Read, leaveOpen: true);

            var reporter = new ProgressReporter(progress);
            reporter.Report(ProgressPhase.Processing, 0, header.PlainLength, force: true);

            // 统一使用租来的 1MB 缓冲，并以 Span<byte> 切片读写，避免额外拷贝与逐字节 API
            byte[] rented = ArrayPool<byte>.Shared.Rent(FormatLimits.BufferSize);
            try
            {
                Span<byte> buffer = rented.AsSpan(0, FormatLimits.BufferSize);
                long remaining = header.PlainLength;
                long done = 0;
                while (remaining > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    int want = (int)Math.Min(buffer.Length, remaining);
                    int read = crypto.Read(buffer[..want]);
                    if (read <= 0)
                    {
                        throw new CofferException(CofferError.Corrupted, "数据不完整，文件已损坏。");
                    }

                    writer.Stream.Write(buffer[..read]);
                    done += read;
                    remaining -= read;
                    reporter.Report(ProgressPhase.Processing, done, header.PlainLength);
                }

                reporter.Report(ProgressPhase.Verifying, header.PlainLength, header.PlainLength, force: true);

                if (!StreamUtil.DrainToEnd(crypto))
                {
                    throw new CofferException(CofferError.Corrupted, "读取尾部数据失败，文件已损坏。");
                }

                var expectedTag = new byte[32];
                if (!StreamUtil.TryReadExactly(input, expectedTag))
                {
                    throw new CofferException(CofferError.Corrupted, "完整性校验值缺失，文件已被截断。");
                }

                byte[] actualTag = hmac.GetHashAndReset();
                if (!CryptographicOperations.FixedTimeEquals(expectedTag, actualTag))
                {
                    throw new CofferException(CofferError.Corrupted, "完整性校验失败：文件已被篡改或损坏。");
                }

                // 密码和完整性都过了才看许可时间：密码错的人不该从提示里看出文件是否过期
                EnsureNotExpired(header, now);

                writer.Commit();
                committed = true;

                _log.Info($"解密完成：{Path.GetFileName(request.InputPath)} → {Path.GetFileName(finalPath)}");
                return OperationResult.Ok($"已解密为 {Path.GetFileName(finalPath)}", finalPath, header.PlainLength);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            }
        }
        finally
        {
            if (!committed && createdOutputDirectory)
            {
                PathGuard.TryRemoveEmptyDirectory(request.OutputDirectory);
            }
        }
    }

    private static void WritePackage(
        Stream input,
        Stream output,
        string fileName,
        long length,
        string password,
        bool neverExpires,
        long expiresAtUtcTicks,
        ProgressReporter reporter,
        CancellationToken cancellationToken)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] iv = RandomNumberGenerator.GetBytes(16);
        (byte[] encryptionKey, byte[] macKey) = KeyMaterial.Derive(password, salt, KeyMaterial.DefaultIterations);
        using var keyScope = KeyScope.Hold(encryptionKey, macKey);

        var header = new FormatHeader
        {
            PlainLength = length,
            NeverExpires = neverExpires,
            ExpiresAtUtcTicks = expiresAtUtcTicks,
            Salt = salt,
            Iterations = KeyMaterial.DefaultIterations,
            Iv = iv,
            KeyCheck = KeyMaterial.ComputeKeyCheck(macKey, salt, iv),
            FileName = fileName,
        };

        byte[] headerBytes = header.Serialize();
        output.Write(headerBytes, 0, headerBytes.Length);

        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, macKey);
        hmac.AppendData(headerBytes);

        using var aes = Aes.Create();
        aes.Key = encryptionKey;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;

        using (var tee = new HmacTeeStream(output, hmac))
        using (var crypto = new CryptoStream(tee, aes.CreateEncryptor(), CryptoStreamMode.Write, leaveOpen: true))
        {
            byte[] rented = ArrayPool<byte>.Shared.Rent(FormatLimits.BufferSize);
            try
            {
                Span<byte> buffer = rented.AsSpan(0, FormatLimits.BufferSize);
                long done = 0;
                int read;
                while ((read = input.Read(buffer)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    crypto.Write(buffer[..read]);
                    done += read;
                    reporter.Report(ProgressPhase.Processing, done, length);
                }

                crypto.FlushFinalBlock();

                if (done != length)
                {
                    throw new CofferException(CofferError.InvalidArgument, "源文件在加密过程中被修改，已中止。");
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            }
        }

        byte[] tag = hmac.GetHashAndReset();
        output.Write(tag, 0, tag.Length);
    }

    private void EnsureNotExpired(FormatHeader header, TrustedTime now)
    {
        if (header.NeverExpires)
        {
            return;
        }

        DateTime expiry = new(header.ExpiresAtUtcTicks, DateTimeKind.Utc);
        if (expiry < now.LocalNow.ToUniversalTime())
        {
            throw new CofferException(CofferError.Expired, $"文件已过期（许可至 {expiry.ToLocalTime():yyyy-MM-dd HH:mm}），无法解密。");
        }

        if (!now.IsSynchronized)
        {
            _log.Warn($"许可时间使用{now.Source}校验，网络时间不可用，校验结果可能受本机时钟影响。");
        }
    }

    private sealed class KeyScope : IDisposable
    {
        private readonly byte[][] _keys;

        private KeyScope(byte[][] keys) => _keys = keys;

        public static KeyScope Hold(params byte[][] keys) => new(keys);

        public void Dispose()
        {
            foreach (byte[] key in _keys)
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
    }

    private static string BuildOutputPath(
        string directory,
        string fileName,
        string inputPath,
        CollisionPolicy policy,
        out bool overwriteAtCommit)
    {
        string? path = PathGuard.ResolveOutputPath(directory, fileName, policy, out string? error);
        if (path is null)
        {
            throw new CofferException(CofferError.Conflict, error ?? "输出文件已存在。");
        }

        overwriteAtCommit = policy == CollisionPolicy.Overwrite && File.Exists(path);
        if (string.Equals(Path.GetFullPath(path), Path.GetFullPath(inputPath), StringComparison.OrdinalIgnoreCase))
        {
            path = PathGuard.ResolveOutputPath(directory, fileName, CollisionPolicy.Rename, out error);
            if (path is null ||
                string.Equals(Path.GetFullPath(path), Path.GetFullPath(inputPath), StringComparison.OrdinalIgnoreCase))
            {
                throw new CofferException(CofferError.Conflict, "输出路径与源文件相同，请更换输出目录或文件名。");
            }

            overwriteAtCommit = false;
        }

        return path;
    }
}
