namespace Coffer.Core.Results;

/// <summary>
/// 统一结果对象。核心层不弹窗、不依赖 UI，只返回分类与可直接展示的中文说明。
/// </summary>
public sealed record OperationResult(
    CofferError Error,
    string Message,
    string? OutputPath = null,
    long BytesProcessed = 0)
{
    public bool Succeeded => Error == CofferError.None;

    public static OperationResult Ok(string message, string? outputPath = null, long bytes = 0)
        => new(CofferError.None, message, outputPath, bytes);

    public static OperationResult Fail(CofferError error, string message, string? outputPath = null)
        => new(error, message, outputPath);
}
