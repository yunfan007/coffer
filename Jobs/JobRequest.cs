using Coffer.Core.Abstractions;
using Coffer.Core.Results;
using Coffer.Core.Services;
using Coffer.Core.Time;
using Coffer.Features;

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
        // 网络时间查询最多阻塞数秒：只在文件确实需要校验许可时间时查询，永不过期文件直接本地放行。
        TrustedTime now = FileVault.NeedsTrustedTime(Request.InputPath)
            ? context.Clock.GetTrustedTimeAsync(cancellationToken).GetAwaiter().GetResult()
            : TrustedTime.FromLocal("无需校验许可时间");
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

/// <summary>把一组输入封装成可双击的自包含加密包（.exe）。</summary>
public sealed record SfxJob(
    IReadOnlyList<string> Inputs,
    string OutputExe,
    string Password,
    DateTime ExpiresAt,
    bool NeverExpires,
    bool Overwrite = false,
    string? IconPath = null) : JobRequest
{
    public override string Kind => "加密包";

    public override string DisplayName => Path.GetFileName(OutputExe);

    internal override OperationResult Execute(JobContext context, IProgress<ProgressReport> progress, CancellationToken cancellationToken)
        => SfxBuilder.Create(Inputs, OutputExe, Password, ExpiresAt, NeverExpires, Overwrite, IconPath, progress, cancellationToken);
}

/// <summary>保护一个单文件 Windows 程序，生成带原生加载器的保护版 exe。</summary>
public sealed record ProgramProtectJob(
    string InputExe,
    string OutputExe,
    bool Overwrite = false,
    string? IconPath = null) : JobRequest
{
    public override string Kind => "程序保护";

    public override string DisplayName => Path.GetFileName(InputExe);

    internal override OperationResult Execute(JobContext context, IProgress<ProgressReport> progress, CancellationToken cancellationToken)
        => ProgramProtector.Create(InputExe, OutputExe, Overwrite, IconPath, progress, cancellationToken);
}

/// <summary>把 Skill 目录封成带引导与解密器的加密 zip。</summary>
public sealed record SkillPackJob(
    string SkillDirectory,
    string OutputZip,
    string Password,
    bool Overwrite = false) : JobRequest
{
    public override string Kind => "Skill 加密";

    public override string DisplayName => new DirectoryInfo(SkillDirectory).Name;

    internal override OperationResult Execute(JobContext context, IProgress<ProgressReport> progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return SkillPackager.Pack(SkillDirectory, OutputZip, Password, Overwrite);
    }
}

/// <summary>解开加密 Skill 包，释放真实 Skill 目录。</summary>
public sealed record SkillUnpackJob(
    string PackageZip,
    string Password,
    string OutputDirectory,
    bool Overwrite = false) : JobRequest
{
    public override string Kind => "Skill 解密";

    public override string DisplayName => Path.GetFileName(PackageZip);

    internal override OperationResult Execute(JobContext context, IProgress<ProgressReport> progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return SkillPackager.Unpack(PackageZip, Password, OutputDirectory, Overwrite);
    }
}
