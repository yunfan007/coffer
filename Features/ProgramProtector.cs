using System.Buffers;
using System.Buffers.Binary;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Coffer.Core.Results;
using Coffer.Core.Services;

namespace Coffer.Features;

/// <summary>
/// 程序加密保护：把一个单文件 Windows 可执行程序封装成 [原生加载器 stub][AES-256-CBC 密文][768 字节尾部清单]。
/// 尾部清单里是密文偏移/长度、IV、原始文件名、异或混淆后的 5 段密钥片和 HMAC-SHA256。
/// 密钥被分段混淆存放且不依赖任何用户密码，目的是提高静态分析与直接反编译的门槛（类似轻量 VMP 壳），
/// 不能替代真正的访问控制或高强度对抗。运行时由原生加载器解密到临时目录、启动目标、等待退出后清理。
/// </summary>
public static class ProgramProtector
{
    public const string TrailerMagicText = "COFFER-PROTECT1";
    public const int TrailerSize = 768;
    public const int HmacPrefixSize = 736;
    public const int StubMaxNameChars = 259;

    private const int BufferSize = 1024 * 1024;
    private const uint ShardSeedMultiplier = 0x9E3779B1u;
    private const uint ShardIndexMultiplier = 0x85EBCA6Bu;

    private static readonly byte[] TrailerMagic = BuildMagic();

    /// <summary>保护一个单文件 Windows .exe，输出 &lt;原名&gt;-protected.exe。</summary>
    public static OperationResult Create(
        string inputExe,
        string outputExe,
        bool overwrite = false,
        string? iconPath = null,
        IProgress<ProgressReport>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(inputExe))
        {
            return OperationResult.Fail(CofferError.InvalidArgument, "请选择要保护的 .exe 程序。");
        }

        if (string.IsNullOrWhiteSpace(outputExe))
        {
            return OperationResult.Fail(CofferError.InvalidArgument, "请指定输出 exe 路径。");
        }

        string inputFull;
        try
        {
            inputFull = Path.GetFullPath(inputExe);
        }
        catch (Exception ex)
        {
            return OperationResult.Fail(CofferError.InvalidArgument, "源程序路径不合法：" + ex.Message);
        }

        if (!File.Exists(inputFull))
        {
            return OperationResult.Fail(CofferError.InvalidArgument, "找不到要保护的程序文件。");
        }

        if (!inputFull.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return OperationResult.Fail(CofferError.InvalidArgument, "仅支持单文件 .exe 程序（不支持 .dll 等其它类型）。");
        }

        string outputFull;
        try
        {
            outputFull = Path.GetFullPath(outputExe);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return OperationResult.Fail(CofferError.InvalidArgument, "输出路径不合法。");
        }

        if (!outputFull.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            outputFull += ".exe";
        }

        if (Directory.Exists(outputFull))
        {
            return OperationResult.Fail(CofferError.InvalidArgument, "输出路径是一个目录，请填写 exe 文件名。");
        }

        if (string.Equals(inputFull, outputFull, StringComparison.OrdinalIgnoreCase))
        {
            return OperationResult.Fail(CofferError.InvalidArgument, "输出路径不能与源程序相同，请换一个输出目录或文件名。");
        }

        string? outputDir = Path.GetDirectoryName(outputFull);
        if (string.IsNullOrEmpty(outputDir))
        {
            return OperationResult.Fail(CofferError.InvalidArgument, "输出路径不合法。");
        }

        if (File.Exists(outputFull) && !overwrite)
        {
            return OperationResult.Fail(CofferError.Conflict, "输出文件已存在，请更换文件名或加 --overwrite。");
        }

        // 只有一开始就存在且明确允许覆盖时才在提交阶段替换，避免悄悄覆盖并发出现的新文件。
        bool overwriteAtCommit = overwrite && File.Exists(outputFull);

        if (!IconPatcher.TryLoad(iconPath, out IconFile? icon, out string? iconError))
        {
            return OperationResult.Fail(CofferError.InvalidArgument, iconError ?? "图标文件无效。");
        }

        bool createdOutputDirectory = !Directory.Exists(outputDir);
        OperationResult dirCheck = Core.IO.PathGuard.EnsureWritableDirectory(outputDir);
        if (!dirCheck.Succeeded)
        {
            if (createdOutputDirectory)
            {
                Core.IO.PathGuard.TryRemoveEmptyDirectory(outputDir);
            }

            return dirCheck;
        }

        bool committed = false;
        string buildPath = outputFull + ".building-" + Guid.NewGuid().ToString("N")[..8];
        byte[] key = RandomNumberGenerator.GetBytes(32);
        try
        {
            progress?.Report(new ProgressReport(ProgressPhase.Preparing, 0, 1, "检查目标程序…"));

            using (FileStream probe = new(inputFull, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan))
            {
                PeInfo info = InspectPe(probe);
                if (!info.Valid)
                {
                    return OperationResult.Fail(CofferError.InvalidArgument, info.Error ?? "不是有效的 Windows 可执行文件。");
                }

                // InspectPe 读过 PE 头，加密前必须回到文件开头，否则会漏掉前几百字节。
                probe.Position = 0;

                byte[] stub = LoadStub(info.Subsystem == 2);
                if (icon is not null)
                {
                    try
                    {
                        stub = IconPatcher.Apply(stub, icon);
                    }
                    catch (Exception ex)
                    {
                        return OperationResult.Fail(CofferError.IoFailure, "无法写入自定义图标：" + ex.Message);
                    }
                }

                byte[] iv = RandomNumberGenerator.GetBytes(16);
                uint maskSeed = BinaryPrimitives.ReadUInt32LittleEndian(RandomNumberGenerator.GetBytes(4));

                using var aes = Aes.Create();
                aes.KeySize = 256;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = key;
                aes.IV = iv;

                long plainLength = probe.Length;
                using ICryptoTransform encryptor = aes.CreateEncryptor();

                using var output = new FileStream(buildPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, BufferSize, FileOptions.SequentialScan);
                output.Write(stub);
                long cipherOffset = stub.Length;

                byte[] inBuffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                long done = 0;
                try
                {
                    using var crypto = new CryptoStream(output, encryptor, CryptoStreamMode.Write, leaveOpen: true);
                    int read;
                    while ((read = probe.Read(inBuffer, 0, BufferSize)) > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        crypto.Write(inBuffer, 0, read);
                        done += read;
                        progress?.Report(new ProgressReport(ProgressPhase.Processing, done, plainLength, "加密程序内容…"));
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    crypto.FlushFinalBlock();
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(inBuffer, clearArray: true);
                }

                output.Flush();
                long cipherLength = output.Position - cipherOffset;
                if (cipherLength <= 0 || cipherLength % 16 != 0)
                {
                    return OperationResult.Fail(CofferError.InternalFailure, "加密结果长度异常，未生成保护版程序。");
                }

                progress?.Report(new ProgressReport(ProgressPhase.Verifying, 0, 0, "写入分段密钥与完整性校验…"));

                string originalName = Path.GetFileName(inputFull);
                if (string.IsNullOrEmpty(originalName))
                {
                    originalName = "target.exe";
                }

                if (originalName.Length > StubMaxNameChars)
                {
                    string ext = Path.GetExtension(originalName);
                    int keep = Math.Max(1, StubMaxNameChars - ext.Length);
                    originalName = originalName[..keep] + ext;
                }

                byte[] prefix = new byte[HmacPrefixSize];
                TrailerMagic.CopyTo(prefix, 0);
                BinaryPrimitives.WriteUInt64LittleEndian(prefix.AsSpan(16), (ulong)cipherOffset);
                BinaryPrimitives.WriteUInt64LittleEndian(prefix.AsSpan(24), (ulong)cipherLength);
                iv.CopyTo(prefix, 32);
                BinaryPrimitives.WriteUInt32LittleEndian(prefix.AsSpan(48), maskSeed);
                byte[] nameBytes = Encoding.Unicode.GetBytes(originalName);
                BinaryPrimitives.WriteUInt32LittleEndian(prefix.AsSpan(52), (uint)originalName.Length);
                nameBytes.CopyTo(prefix, 56);

                // 主密钥拆成 5 段：前 4 段各为 32 字节随机数，第 5 段 = key XOR 前 4 段；每段再按固定公式异或混淆。
                // 加载器把 5 段还原后逐字节异或即可得到主密钥。
                byte[] shards = new byte[5 * 32];
                for (int i = 0; i < 4; i++)
                {
                    byte[] part = RandomNumberGenerator.GetBytes(32);
                    part.CopyTo(shards, i * 32);
                }

                for (int j = 0; j < 32; j++)
                {
                    shards[4 * 32 + j] = (byte)(key[j]
                        ^ shards[0 * 32 + j]
                        ^ shards[1 * 32 + j]
                        ^ shards[2 * 32 + j]
                        ^ shards[3 * 32 + j]);
                }

                for (int i = 0; i < 5; i++)
                {
                    for (int j = 0; j < 32; j++)
                    {
                        uint mask = unchecked(maskSeed + (uint)i * ShardSeedMultiplier + (uint)j * ShardIndexMultiplier);
                        prefix[576 + i * 32 + j] = (byte)(shards[i * 32 + j] ^ (byte)(mask & 0xFF));
                    }
                }

                // HMAC-SHA256(key, 清单前 736 字节 || 完整密文)
                output.Position = cipherOffset;
                using (IncrementalHash hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key))
                {
                    hmac.AppendData(prefix);
                    byte[] hmacBuffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                    try
                    {
                        long remaining = cipherLength;
                        while (remaining > 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            int want = (int)Math.Min(hmacBuffer.Length, remaining);
                            int got = output.Read(hmacBuffer, 0, want);
                            if (got <= 0)
                            {
                                return OperationResult.Fail(CofferError.IoFailure, "写回校验信息时读取密文失败。");
                            }

                            hmac.AppendData(hmacBuffer, 0, got);
                            remaining -= got;
                        }
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(hmacBuffer, clearArray: true);
                    }

                    byte[] digest = hmac.GetHashAndReset();
                    output.Position = output.Length;
                    output.Write(prefix);
                    output.Write(digest);
                }

                output.Flush();

                cancellationToken.ThrowIfCancellationRequested();
            }

            try
            {
                // 同卷原子替换：直接覆盖目标，避免先删旧文件后移动失败导致旧输出丢失。
                File.Move(buildPath, outputFull, overwrite: overwriteAtCommit);
                committed = true;
            }
            catch (Exception ex)
            {
                return OperationResult.Fail(CofferError.OutputNotWritable, "无法写入输出文件：" + ex.Message);
            }

            long outputSize = new FileInfo(outputFull).Length;
            progress?.Report(new ProgressReport(ProgressPhase.Finalizing, 1, 1, "程序保护完成"));
            return OperationResult.Ok($"已生成受保护程序 {Path.GetFileName(outputFull)}", outputFull, outputSize);
        }
        catch (OperationCanceledException)
        {
            return OperationResult.Fail(CofferError.Cancelled, "操作已取消，未生成保护版程序。");
        }
        catch (UnauthorizedAccessException)
        {
            return OperationResult.Fail(CofferError.OutputNotWritable, "没有权限读取源程序或写入输出目录。");
        }
        catch (IOException ex)
        {
            return OperationResult.Fail(CofferError.IoFailure, "读写失败：" + ex.Message);
        }
        catch (Exception ex)
        {
            return OperationResult.Fail(CofferError.InternalFailure, "程序保护失败：" + ex.Message);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            try
            {
                if (File.Exists(buildPath))
                {
                    File.Delete(buildPath);
                }
            }
            catch
            {
                // 忽略清理失败，避免掩盖原始错误
            }

            if (!committed && createdOutputDirectory)
            {
                Core.IO.PathGuard.TryRemoveEmptyDirectory(outputDir);
            }
        }
    }

    /// <summary>根据源 exe 的 PE 可选头子系统选择 GUI 或控制台加载器。</summary>
    private static byte[] LoadStub(bool gui)
    {
        string resource = gui ? "Coffer.protect-stub-gui.exe" : "Coffer.protect-stub-console.exe";
        using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource);
        if (stream is null)
        {
            throw new InvalidOperationException("缺少保护加载器资源：" + resource);
        }

        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static byte[] BuildMagic()
    {
        byte[] magic = new byte[16];
        Encoding.ASCII.GetBytes(TrailerMagicText).CopyTo(magic, 0);
        return magic;
    }

    private readonly record struct PeInfo(bool Valid, ushort Subsystem, string? Error);

    private static PeInfo InspectPe(Stream stream)
    {
        byte[] dos = new byte[64];
        if (stream.Read(dos, 0, dos.Length) != dos.Length || dos[0] != (byte)'M' || dos[1] != (byte)'Z')
        {
            return new PeInfo(false, 0, "不是有效的 Windows 可执行文件（缺少 MZ 头）。");
        }

        int peOffset = BinaryPrimitives.ReadInt32LittleEndian(dos.AsSpan(0x3C, 4));
        if (peOffset < 0x40 || peOffset + 24L + 70L > stream.Length)
        {
            return new PeInfo(false, 0, "PE 头偏移不合法，文件可能已损坏。");
        }

        stream.Position = peOffset;
        byte[] header = new byte[24 + 70];
        if (stream.Read(header, 0, header.Length) != header.Length)
        {
            return new PeInfo(false, 0, "PE 头不完整，文件可能已损坏。");
        }

        if (header[0] != (byte)'P' || header[1] != (byte)'E' || header[2] != 0 || header[3] != 0)
        {
            return new PeInfo(false, 0, "不是有效的 PE 可执行文件。");
        }

        ushort characteristics = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(22, 2));
        if ((characteristics & 0x2000) != 0)
        {
            return new PeInfo(false, 0, "暂不支持保护 DLL，请选择单文件 .exe 程序。");
        }

        ushort optionalMagic = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(24, 2));
        if (optionalMagic != 0x10B && optionalMagic != 0x20B)
        {
            return new PeInfo(false, 0, "不支持的 PE 可选头格式。");
        }

        ushort subsystem = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(24 + 68, 2));
        if (subsystem != 2 && subsystem != 3)
        {
            return new PeInfo(false, 0, "仅支持 Windows 图形界面或控制台 .exe（不支持驱动等子系统）。");
        }

        return new PeInfo(true, subsystem, null);
    }
}