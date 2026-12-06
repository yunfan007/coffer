using System.Buffers.Binary;
using Coffer.Core.IO;
using Coffer.Core.Results;

namespace Coffer.Core.Format;

internal sealed class HeaderReadResult
{
    public CofferError Error { get; init; }

    public string? Message { get; init; }

    public short FormatVersion { get; init; }

    /// <summary>整个文件头占用的字节数（含 magic、固定字段与文件名）。</summary>
    public long TotalLength { get; init; }

    public byte[] Raw { get; init; } = Array.Empty<byte>();

    public FormatHeader? Header { get; init; }

    public bool Ok => Error == CofferError.None;

    public static HeaderReadResult Fail(CofferError error, string message)
        => new() { Error = error, Message = message };
}

internal static class HeaderReader
{
    public static HeaderReadResult Read(Stream stream)
    {
        Span<byte> fixedPart = stackalloc byte[FormatHeader.FixedSize];
        if (!StreamUtil.TryReadExactly(stream, fixedPart))
        {
            return HeaderReadResult.Fail(CofferError.InvalidFormat, "文件太小，不是有效的 Coffer 加密文件。");
        }

        if (!fixedPart[..FormatHeader.Magic.Length].SequenceEqual(FormatHeader.Magic))
        {
            return HeaderReadResult.Fail(CofferError.InvalidFormat, "不是有效的 Coffer 加密文件（文件标识不匹配）。");
        }

        short version = fixedPart[4];
        if (version != FormatHeader.CurrentVersion)
        {
            return HeaderReadResult.Fail(
                CofferError.UnsupportedVersion,
                $"文件由更新版本的 Coffer 创建（格式 v{version}），请升级程序后再试。");
        }

        byte flags = fixedPart[5];
        if ((flags & ~FormatHeader.KnownFlags) != 0)
        {
            return HeaderReadResult.Fail(CofferError.InvalidFormat, "文件头包含未知标志位，可能已被篡改。");
        }

        int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(fixedPart[76..]);
        if (nameLength is 0 or > FormatLimits.MaxNameBytes)
        {
            return HeaderReadResult.Fail(CofferError.InvalidFormat, "文件头中的文件名长度异常。");
        }

        var nameBytes = new byte[nameLength];
        if (!StreamUtil.TryReadExactly(stream, nameBytes))
        {
            return HeaderReadResult.Fail(CofferError.Corrupted, "文件头不完整，文件可能已被截断。");
        }

        var raw = new byte[FormatHeader.FixedSize + nameLength];
        fixedPart.CopyTo(raw);
        nameBytes.CopyTo(raw, FormatHeader.FixedSize);

        FormatHeader header = FormatHeader.Parse(raw);

        if (header.PlainLength < 0 || header.PlainLength > FormatLimits.MaxSupportedLength)
        {
            return HeaderReadResult.Fail(CofferError.InvalidFormat, "文件头记录的数据长度无效。");
        }

        if (header.Iterations < Crypto.KeyMaterial.MinIterations ||
            header.Iterations > Crypto.KeyMaterial.MaxIterations)
        {
            return HeaderReadResult.Fail(CofferError.InvalidFormat, "文件头中的密钥派生参数超出安全范围，已拒绝解析。");
        }

        if (!header.NeverExpires &&
            (header.ExpiresAtUtcTicks <= 0 || header.ExpiresAtUtcTicks > DateTime.MaxValue.Ticks))
        {
            return HeaderReadResult.Fail(CofferError.InvalidFormat, "文件头中的许可时间无效。");
        }

        return new HeaderReadResult
        {
            FormatVersion = version,
            TotalLength = raw.Length,
            Raw = raw,
            Header = header,
        };
    }
}
