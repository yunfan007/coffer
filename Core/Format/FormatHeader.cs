using System.Buffers.Binary;
using System.Text;

namespace Coffer.Core.Format;

/// <summary>
/// Coffer 文件格式 v1。固定头 78 字节 + 文件名，负载为 AES-256-CBC 密文，
/// 末尾追加 32 字节 HMAC-SHA256（覆盖文件头与全部密文）。
///
/// [0..4)   magic "COFR"
/// [4]      格式版本 = 1
/// [5]      标志位：bit0 = 永不过期
/// [6..8)   保留
/// [8..16)  明文长度
/// [16..24) 许可到期时间（UTC ticks；永不过期时为 0）
/// [24..40) salt
/// [40..44) PBKDF2 迭代次数
/// [44..60) IV
/// [60..76) 密码校验值
/// [76..78) 文件名长度
/// [78..)   文件名 UTF-8
/// </summary>
internal sealed class FormatHeader
{
    public const int FixedSize = 78;
    public const int MaxNameBytes = 4096;
    public const byte CurrentVersion = 1;
    public const byte FlagNeverExpires = 0b0000_0001;
    public const byte KnownFlags = FlagNeverExpires;

    public static ReadOnlySpan<byte> Magic => "COFR"u8;

    public required long PlainLength { get; init; }

    public required bool NeverExpires { get; init; }

    public required long ExpiresAtUtcTicks { get; init; }

    public required byte[] Salt { get; init; }

    public required int Iterations { get; init; }

    public required byte[] Iv { get; init; }

    public required byte[] KeyCheck { get; init; }

    public required string FileName { get; init; }

    public int TotalLength => FixedSize + Encoding.UTF8.GetByteCount(FileName);

    public byte[] Serialize()
    {
        byte[] nameBytes = Encoding.UTF8.GetBytes(FileName);
        if (nameBytes.Length is 0 or > MaxNameBytes)
        {
            throw new ArgumentException("文件名长度不合法。", nameof(FileName));
        }

        var buffer = new byte[FixedSize + nameBytes.Length];
        Magic.CopyTo(buffer);
        buffer[4] = CurrentVersion;
        buffer[5] = NeverExpires ? FlagNeverExpires : (byte)0;

        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(8), PlainLength);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(16), NeverExpires ? 0 : ExpiresAtUtcTicks);
        Salt.CopyTo(buffer, 24);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(40), Iterations);
        Iv.CopyTo(buffer, 44);
        KeyCheck.CopyTo(buffer, 60);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(76), (ushort)nameBytes.Length);
        nameBytes.CopyTo(buffer, FixedSize);

        return buffer;
    }

    public static FormatHeader Parse(ReadOnlySpan<byte> raw)
    {
        int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(raw[76..]);

        return new FormatHeader
        {
            NeverExpires = (raw[5] & FlagNeverExpires) != 0,
            PlainLength = BinaryPrimitives.ReadInt64LittleEndian(raw[8..]),
            ExpiresAtUtcTicks = BinaryPrimitives.ReadInt64LittleEndian(raw[16..]),
            Salt = raw.Slice(24, 16).ToArray(),
            Iterations = BinaryPrimitives.ReadInt32LittleEndian(raw[40..]),
            Iv = raw.Slice(44, 16).ToArray(),
            KeyCheck = raw.Slice(60, 16).ToArray(),
            FileName = Encoding.UTF8.GetString(raw.Slice(FixedSize, nameLength)),
        };
    }
}
