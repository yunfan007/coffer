using Coffer.Core.Abstractions;
using Coffer.Core.Results;
using Coffer.Core.Services;
using Coffer.Core.Time;

namespace Coffer.Jobs;

/// <summary>工作线程可用的服务集合，任务只依赖它，不直接碰界面。</summary>
public sealed record JobContext(FileVault Vault, ZipService Zip, NetworkClock Clock, ILog Log);

/// <summary>一条待执行的任务。Execute 在后台工作线程上串行执行。</summary>
public abstract record JobRequest
{
    public abstract string Kind { get; }

    public abstract string DisplayName { get; }

    internal abstract OperationResult Execute(
        JobContext context,
        IProgress<ProgressReport> progress,
        CancellationToken cancellationToken);
}

public sealed record EncryptJob(EncryptRequest Request) : JobRequest
{
    public override string Kind => "加密";

    public override string DisplayName => Path.GetFileName(Request.InputPath);

    internal override OperationResult Execute(JobContext context, IProgress<ProgressReport> progress, CancellationToken cancellationToken)
        => context.Vault.Encrypt(Request, progress, cancellationToken);
}

public sealed record DecryptJob(DecryptRequest Request) : JobRequest
{
    public override string Kind => "解密";

    public override string DisplayName => Path.GetFileName(Request.InputPath);

    internal override OperationResult Execute(JobContext context, IProgress<ProgressReport> progress, CancellationToken cancellationToken)
    {
        // 网络时间查询最多阻塞数秒，放在工作线程上完成，绝不占用 UI 线程
        TrustedTime now = context.Clock.GetTrustedTimeAsync(cancellationToken).GetAwaiter().GetResult();
        return context.Vault.Decrypt(Request, now, progress, cancellationToken);
    }
}

public sealed record CompressJob(CompressRequest Request) : JobRequest
{
    public override string Kind => "压缩";

    public override string DisplayName => new DirectoryInfo(Request.SourceDirectory).Name;

    internal override OperationResult Execute(JobContext context, IProgress<ProgressReport> progress, CancellationToken cancellationToken)
        => context.Zip.Compress(Request, progress, cancellationToken);
}

public sealed record DecompressJob(DecompressRequest Request) : JobRequest
{
    public override string Kind => "解压";

    public override string DisplayName => Path.GetFileName(Request.ArchivePath);

    internal override OperationResult Execute(JobContext context, IProgress<ProgressReport> progress, CancellationToken cancellationToken)
        => context.Zip.Decompress(Request, progress, cancellationToken);
}
