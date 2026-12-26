using Coffer.Core.Results;

namespace Coffer.Jobs;

public enum JobState
{
    Queued,
    Running,
    Succeeded,
    Failed,
    Cancelled,
}

/// <summary>
/// 任务票据：调用方拿到的唯一句柄。事件统一切回创建时的 UI 上下文，
/// 界面订阅后无需再关心线程问题。
/// </summary>
public sealed class JobTicket
{
    private readonly JobRequest _request;
    private readonly SynchronizationContext? _ui;
    private readonly CancellationTokenSource _cancellation = new();

    private int _completedRaised;

    internal JobTicket(JobRequest request, SynchronizationContext? ui)
    {
        _request = request;
        _ui = ui;
    }

    public event Action<ProgressReport>? ProgressChanged;

    public event Action<JobTicket>? Completed;

    public JobRequest Request => _request;

    public JobState State { get; private set; } = JobState.Queued;

    public OperationResult? Result { get; private set; }

    /// <summary>是否因队列暂时已满被拒绝（调用方可以稍后重试，而不是当作任务失败）。</summary>
    public bool RejectedBecauseFull { get; private set; }

    public void Cancel()
    {
        try
        {
            _cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 任务已结束
        }
    }

    internal void Reject(string message, bool queueFull = false)
    {
        RejectedBecauseFull = queueFull;
        Result = OperationResult.Fail(CofferError.InternalFailure, message);
        State = JobState.Failed;
        RaiseCompleted();
    }

    internal void Fail(string message)
    {
        Result ??= OperationResult.Fail(CofferError.InternalFailure, message);
        State = JobState.Failed;
        RaiseCompleted();
    }

    internal void Run(JobContext context)
    {
        State = JobState.Running;

        try
        {
            Result = _request.Execute(context, new TicketProgress(this), _cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            Result = OperationResult.Fail(CofferError.Cancelled, "操作已取消。");
        }
        catch (Exception ex)
        {
            context.Log.Error($"任务「{_request.Kind} {_request.DisplayName}」异常", ex);
            Result = OperationResult.Fail(CofferError.InternalFailure, "发生未预期的错误：" + ex.Message);
        }

        State = Result!.Error switch
        {
            CofferError.Cancelled => JobState.Cancelled,
            _ when Result.Succeeded => JobState.Succeeded,
            _ => JobState.Failed,
        };

        RaiseCompleted();
    }

    private void Publish(ProgressReport report)
    {
        if (_ui is null || SynchronizationContext.Current == _ui)
        {
            ProgressChanged?.Invoke(report);
            return;
        }

        _ui.Post(_ => ProgressChanged?.Invoke(report), null);
    }

    private void RaiseCompleted()
    {
        if (Interlocked.Exchange(ref _completedRaised, 1) == 1)
        {
            return;
        }

        Action<JobTicket> raise = ticket => Completed?.Invoke(ticket);
        if (_ui is null)
        {
            raise(this);
        }
        else
        {
            // 即使当前就在 UI 线程，也异步投递，避免入队时同步回调打乱调用方的状态机
            _ui.Post(ticket => raise((JobTicket)ticket!), this);
        }
    }

    private sealed class TicketProgress : IProgress<ProgressReport>
    {
        private readonly JobTicket _ticket;

        public TicketProgress(JobTicket ticket) => _ticket = ticket;

        public void Report(ProgressReport value) => _ticket.Publish(value);
    }
}
