using System.Threading;
using System.Threading.Tasks;

namespace SapLauncher.Services;

/// <summary>
/// 全局登录串行队列。
/// 手工双击、右键登录、批量登录统一按先来后到逐个执行：
/// 避免多个 sapshcut 并发请求互相抢占 SAP Logon，同时不拒绝用户的连续点击。
/// </summary>
public sealed class LoginQueue
{
    private sealed class WorkItem
    {
        public required Func<CancellationToken, Task> Work { get; init; }
        public required CancellationToken Token { get; init; }
        public required SynchronizationContext? Context { get; init; }
        public required TaskCompletionSource Done { get; init; }
    }

    /// <summary>相邻两次登录的最小间隔：SAP GUI 刚建完会话时立刻再发 sapshcut 易被静默丢弃。</summary>
    private const int InterItemDelayMs = 1000;

    private readonly object _gate = new();
    private readonly Queue<WorkItem> _items = new();
    private bool _running;

    /// <summary>尚未开始执行的任务数（不含正在执行的那个）。</summary>
    public int PendingCount { get { lock (_gate) return _items.Count; } }

    /// <summary>是否有登录任务正在执行或排队。</summary>
    public bool IsRunning { get { lock (_gate) return _running; } }

    /// <summary>入队一个登录任务；返回该任务执行完成的 Task。</summary>
    public Task EnqueueAsync(Func<CancellationToken, Task> work, CancellationToken ct = default)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _items.Enqueue(new WorkItem
            {
                Work = work,
                Token = ct,
                Context = SynchronizationContext.Current,
                Done = done
            });
            if (_running) return done.Task;
            _running = true;
        }
        _ = DrainAsync();
        return done.Task;
    }

    private async Task DrainAsync()
    {
        while (true)
        {
            WorkItem item;
            lock (_gate)
            {
                if (_items.Count == 0)
                {
                    _running = false;
                    return;
                }
                item = _items.Dequeue();
            }

            try
            {
                if (!item.Token.IsCancellationRequested)
                    await RunInCallerContextAsync(item).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 批量登录点「停止」时取消排队项，属正常路径
            }
            catch (Exception ex)
            {
                Log.Error("排队登录任务异常", ex);
            }
            finally
            {
                // 始终正常完成外层 Task，避免无人 await 时产生未观察异常
                item.Done.TrySetResult();
            }

            lock (_gate)
            {
                if (_items.Count == 0)
                {
                    _running = false;
                    return;
                }
            }
            // 给 SAP GUI 留出会话建立/队列清空的缓冲，再发下一个登录请求
            await Task.Delay(InterItemDelayMs).ConfigureAwait(false);
        }
    }

    /// <summary>在入队时所在的上下文（WPF 主线程 / 线程池）执行任务，保证 UI 操作不跨线程。</summary>
    private static Task RunInCallerContextAsync(WorkItem item)
    {
        var ctx = item.Context;
        if (ctx is null || ReferenceEquals(SynchronizationContext.Current, ctx))
            return item.Work(item.Token);

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ctx.Post(async _ =>
        {
            try
            {
                await item.Work(item.Token).ConfigureAwait(false);
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }, null);
        return tcs.Task;
    }
}
