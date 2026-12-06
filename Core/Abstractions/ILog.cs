namespace Coffer.Core.Abstractions;

/// <summary>核心层日志出口。严禁记录密码、密钥等敏感内容。</summary>
public interface ILog
{
    void Info(string message);

    void Warn(string message, Exception? error = null);

    void Error(string message, Exception? error = null);
}

public sealed class NullLog : ILog
{
    public static readonly NullLog Instance = new();

    private NullLog()
    {
    }

    public void Info(string message)
    {
    }

    public void Warn(string message, Exception? error = null)
    {
    }

    public void Error(string message, Exception? error = null)
    {
    }
}
