using System.Collections.Concurrent;
namespace Coffer.Jobs;

/// <summary>
/// 单工作线程的串行任务队列。所有磁盘操作按入队顺序执行，
/// 避免多个任务同时读写同一目录；队列有界，满时立即拒绝并给出提示。
/// </summary>
public sealed class JobQueue : IDisposable
{
    private const int Capacity = 64;

    private readonly BlockingCollection<JobTicket> _queue = new(new ConcurrentQueue<JobTicket>(), Capacity);
    private readonly Thread _worker;
    private readonly JobContext _context;

    private int _pending;
    private int _current;
    private int _disposed;
    private JobTicket? _running;

    public JobQueue(JobContext context)
    {
        _context = context;

        _worker = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "Coffer.JobQueue",
        };
        _worker.Start();
    }

    /// <summary>等待执行的任务数（不含正在执行的那一个）。</summary>
    public int PendingCount => Volatile.Read(ref _pending);

    public bool IsBusy => Volatile.Read(ref _current) == 1;

    public int CapacityLimit => Capacity;

    public JobTicket Enqueue(JobRequest request, SynchronizationContext? uiContext)
    {
        var ticket = new JobTicket(request, uiContext);

        if (Volatile.Read(ref _disposed) == 1)
        {
            ticket.Reject("程序正在退出，无法接受新任务。");
            return ticket;
        }

        if (!_queue.TryAdd(ticket))
        {
            ticket.Reject($"任务队列已满（最多 {Capacity} 个），请等待现有任务完成。");
            return ticket;
        }

        Interlocked.Increment(ref _pending);
        return ticket;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        _queue.CompleteAdding();

        // 退出时别让工作线程把当前那个大文件写完：正在跑的、还在排队的都先取消，
        // 工作线程下一块数据就收手，临时文件也会被删掉，关窗口不用等它。
        _running?.Cancel();
        while (_queue.TryTake(out JobTicket? queued))
        {
            queued.Cancel();
        }

        _worker.Join(TimeSpan.FromSeconds(3));
        _queue.Dispose();
    }

    private void WorkerLoop()
    {
        foreach (JobTicket ticket in _queue.GetConsumingEnumerable())
        {
            Interlocked.Decrement(ref _pending);
            Volatile.Write(ref _current, 1);
            _running = ticket;

            try
            {
                ticket.Run(_context);
            }
            catch (Exception ex)
            {
                ticket.Fail($"任务执行失败：{ex.Message}");
            }
            finally
            {
                _running = null;
                Volatile.Write(ref _current, 0);
            }
        }
    }
}
