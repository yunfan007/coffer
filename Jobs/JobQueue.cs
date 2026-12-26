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

        // 先计入等待数再入队：工作线程一取到任务就会减一，后加会出现短暂的负数。
        Interlocked.Increment(ref _pending);
        try
        {
            if (!_queue.TryAdd(ticket))
            {
                Interlocked.Decrement(ref _pending);
                ticket.Reject($"任务队列已满（最多 {Capacity} 个），请等待现有任务完成。", queueFull: true);
                return ticket;
            }
        }
        catch (InvalidOperationException)
        {
            // Dispose 已经调用 CompleteAdding，与这里的检查存在竞态。
            Interlocked.Decrement(ref _pending);
            ticket.Reject("程序正在退出，无法接受新任务。");
            return ticket;
        }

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
        // 这里必须先发布 _disposed，再用完整屏障读取 _running；工作线程发布 _running 后
        // 也会用完整屏障复查 _disposed，二者配合避免“刚出队但还没登记为运行中”的漏取消。
        Volatile.Read(ref _running)?.Cancel();
        while (_queue.TryTake(out JobTicket? queued))
        {
            queued.Cancel();
        }

        // 工作线程若还在收尾（例如刚好卡在磁盘写入），不能释放它正在枚举的队列，
        // 否则 GetConsumingEnumerable 下一轮可能抛 ObjectDisposedException；留给进程退出回收即可。
        if (_worker.Join(TimeSpan.FromSeconds(3)))
        {
            _queue.Dispose();
        }
    }

    private void WorkerLoop()
    {
        foreach (JobTicket ticket in _queue.GetConsumingEnumerable())
        {
            Interlocked.Decrement(ref _pending);
            Volatile.Write(ref _current, 1);
            Interlocked.Exchange(ref _running, ticket);
            if (Volatile.Read(ref _disposed) == 1)
            {
                ticket.Cancel();
            }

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
                Interlocked.Exchange(ref _running, null);
                Volatile.Write(ref _current, 0);
            }
        }
    }
}
