namespace Coffer.Core.Time;

/// <summary>
/// 用于校验许可时间的时间基准。IsSynchronized 为 false 时说明只能退回本机时钟，
/// 界面必须提示“本机时间可能被修改”。
/// </summary>
public sealed record TrustedTime(DateTime LocalNow, bool IsSynchronized, string Source)
{
    public static TrustedTime FromLocal(string reason)
        => new(DateTime.Now, false, reason);
}
