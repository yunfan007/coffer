namespace Coffer.Core.Format;

public static class FormatLimits
{
    /// <summary>加密/解密流式缓冲区：固定 1MB，循环里按 Span&lt;byte&gt; 切片读写。</summary>
    public const int BufferSize = 1024 * 1024;

    /// <summary>文件头中文件名允许的最大字节数。</summary>
    public const int MaxNameBytes = 4096;

    /// <summary>文件头长度上限（含文件名），用于拒绝恶意构造的超长头部。</summary>
    public const int MaxHeaderBytes = FormatHeader.FixedSize + MaxNameBytes;

    /// <summary>为长度计算预留的安全余量。</summary>
    public const long MaxSupportedLength = long.MaxValue - 2 * BufferSize;

    /// <summary>加密文件扩展名。</summary>
    public const string Extension = ".cfr";
}
