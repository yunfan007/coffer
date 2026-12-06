using System.Diagnostics;
using Coffer.Core.Results;

namespace Coffer.Core.Services;

/// <summary>限制进度上报频率，避免大文件把 UI 线程淹没。</summary>
internal sealed class ProgressReporter
{
    private readonly IProgress<ProgressReport>? _sink;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly int _intervalMs;

    private long _lastReportMs = long.MinValue;

    public ProgressReporter(IProgress<ProgressReport>? sink, int intervalMs = 120)
    {
        _sink = sink;
        _intervalMs = intervalMs;
    }

    public void Report(ProgressPhase phase, long done, long total, bool force = false)
    {
        if (_sink is null)
        {
            return;
        }

        long now = _clock.ElapsedMilliseconds;
        if (!force && now - _lastReportMs < _intervalMs)
        {
            return;
        }

        _lastReportMs = now;
        _sink.Report(new ProgressReport(phase, done, total));
    }
}
