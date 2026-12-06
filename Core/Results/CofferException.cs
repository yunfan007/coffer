namespace Coffer.Core.Results;

/// <summary>核心层内部用于携带错误分类的异常，不对外暴露。</summary>
internal sealed class CofferException : Exception
{
    public CofferException(CofferError error, string message, Exception? inner = null)
        : base(message, inner)
        => Error = error;

    public CofferError Error { get; }
}
