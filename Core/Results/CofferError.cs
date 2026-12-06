namespace Coffer.Core.Results;

/// <summary>
/// 失败原因分类。界面只按分类决定提示样式与后续动作，不解析文本。
/// </summary>
public enum CofferError
{
    None = 0,
    InvalidArgument,
    InputNotFound,
    OutputNotWritable,
    InsufficientSpace,
    InvalidFormat,
    UnsupportedVersion,
    WrongPassword,
    Expired,
    Corrupted,
    Conflict,
    Cancelled,
    IoFailure,
    ArchiveFailure,
    InternalFailure,
}
