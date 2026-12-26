using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Coffer.Core.Time;

/// <summary>
/// RFC 5905 的客户端模式（SNTP）：发一个 48 字节请求，用服务器回的四个时间戳算本地时钟偏差。
/// 只依赖 .NET 自带的 UDP，不引第三方库。
/// </summary>
internal static class SntpClient
{
    private const int NtpPort = 123;
    private const int PacketSize = 48;
    private const long SecondsBetween1900And1970 = 2_208_988_800;
    private const byte ModeServer = 4;
    private const byte ModeBroadcast = 5;
    private const byte LeapAlarm = 3;

    public static async Task<DateTime> QueryUtcAsync(string host, TimeSpan timeout, CancellationToken cancellationToken)
    {
        // 超时窗口要覆盖域名解析、发送和接收全流程，否则 DNS 卡住时会远超调用方预期。
        using var window = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        window.CancelAfter(timeout);
        try
        {
            IPAddress address = await ResolveIpv4Async(host, window.Token).ConfigureAwait(false);

            using var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Connect(address, NtpPort);

            byte[] request = new byte[PacketSize];
            request[0] = 0b0010_0011; // 闰秒标志 0、版本 4、模式 3（客户端）
            RandomNumberGenerator.Fill(request.AsSpan(40, 8)); // 客户端随机数，服务端原样回填

            long t1 = DateTime.UtcNow.Ticks;
            await udp.SendAsync((ReadOnlyMemory<byte>)request, window.Token).ConfigureAwait(false);

            UdpReceiveResult reply = await udp.ReceiveAsync(window.Token).ConfigureAwait(false);
            long t4 = DateTime.UtcNow.Ticks;

            return ParseReply(host, reply.Buffer, request, t1, t4);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"{host} 在 {timeout.TotalSeconds:0.#} 秒内没有应答。");
        }
    }

    private static DateTime ParseReply(string host, byte[] buffer, byte[] request, long t1, long t4)
    {
        ReadOnlySpan<byte> packet = buffer;
        if (packet.Length < PacketSize)
        {
            throw new InvalidDataException($"{host} 返回的包只有 {packet.Length} 字节。");
        }

        byte leap = (byte)(packet[0] >> 6);
        byte mode = (byte)(packet[0] & 0b0000_0111);
        int stratum = packet[1];

        if (mode is not (ModeServer or ModeBroadcast))
        {
            throw new InvalidDataException($"{host} 返回的不是服务端响应（模式 {mode}）。");
        }

        if (stratum is 0 or > 15)
        {
            throw new InvalidDataException($"{host} 未与上级时钟同步（stratum {stratum}{DescribeKissCode(packet)}）。");
        }

        if (leap == LeapAlarm)
        {
            throw new InvalidDataException($"{host} 报告时钟不可用（闰秒标志 3）。");
        }

        if (!packet.Slice(24, 8).SequenceEqual(request.AsSpan(40, 8)))
        {
            throw new InvalidDataException($"{host} 的响应与请求对不上，已丢弃。");
        }

        long t2 = ReadTimestamp(packet.Slice(32, 8));
        long t3 = ReadTimestamp(packet.Slice(40, 8));
        if (t2 == 0 || t3 == 0)
        {
            throw new InvalidDataException($"{host} 的接收或发送时间戳为空。");
        }

        // 偏差 = ((收到时刻 - 发出时刻) + (服务器发送 - 服务器收到)) / 2
        long offset = ((t2 - t1) + (t3 - t4)) / 2;
        return new DateTime(t4 + offset, DateTimeKind.Utc);
    }

    private static async Task<IPAddress> ResolveIpv4Async(string host, CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(host, out IPAddress? literal))
        {
            return literal;
        }

        IPAddress[] addresses = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        IPAddress? chosen = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                            ?? addresses.FirstOrDefault();

        return chosen ?? throw new SocketException((int)SocketError.HostNotFound);
    }

    /// <summary>NTP 时间戳是 1900 起的 64 位定点数：高 32 位秒、低 32 位小数，2036 年会折返一次。</summary>
    private static long ReadTimestamp(ReadOnlySpan<byte> field)
    {
        long seconds = ((long)field[0] << 24) | ((long)field[1] << 16) | ((long)field[2] << 8) | field[3];
        long fraction = ((long)field[4] << 24) | ((long)field[5] << 16) | ((long)field[6] << 8) | field[7];

        if (seconds < SecondsBetween1900And1970)
        {
            seconds += 1L << 32;
        }

        long whole = DateTime.UnixEpoch.Ticks + (seconds - SecondsBetween1900And1970) * TimeSpan.TicksPerSecond;
        long part = (fraction * TimeSpan.TicksPerSecond) >> 32;
        return whole + part;
    }

    private static string DescribeKissCode(ReadOnlySpan<byte> packet)
    {
        if ((packet[0] & 0b0000_0111) != ModeServer || packet[1] != 0)
        {
            return string.Empty;
        }

        string code = System.Text.Encoding.ASCII.GetString(packet.Slice(12, 4)).TrimEnd('\0');
        return string.IsNullOrWhiteSpace(code) ? string.Empty : $"，Kiss-o'-Death: {code}";
    }
}
