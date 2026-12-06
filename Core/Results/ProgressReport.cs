namespace Coffer.Core.Results;

public enum ProgressPhase
{
    Preparing,
    Processing,
    Verifying,
    Finalizing,
}

/// <summary>
/// 进度快照。Total &lt;= 0 表示总量未知，界面应显示不确定进度。
/// </summary>
public readonly record struct ProgressReport(ProgressPhase Phase, long Done, long Total, string? Detail = null)
{
    public bool IsIndeterminate => Total <= 0;

    public double Fraction => Total <= 0 ? 0d : Math.Clamp((double)Done / Total, 0d, 1d);

    public int Percent => Total <= 0 ? 0 : (int)Math.Round(Fraction * 100);
}
