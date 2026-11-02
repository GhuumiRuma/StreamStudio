using System.Collections.Concurrent;

namespace StreamStudio.Engine.Runtime;

/// <summary>
/// The engine's main thread: one queue that runs our own work, async continuations and libobs "UI tasks" in order,
/// like the Qt main thread in OBS Studio. Every call into libobs that OBS Studio would make from its UI thread is
/// made from here.
/// </summary>
internal sealed unsafe class EngineDispatcher : SynchronizationContext
{
    private static EngineDispatcher? s_current;

    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
    private readonly ConcurrentQueue<ObsTask> _obsTasks = new();
    private int _threadId = -1;
    private volatile bool _obsShuttingDown;

    public static EngineDispatcher? Instance => Volatile.Read(ref s_current);

    public bool IsDispatcherThread => Environment.CurrentManagedThreadId == _threadId;

    /// <summary>The UI task handler to pass to <c>obs_set_ui_task_handler</c>.</summary>
    public static delegate* unmanaged<delegate* unmanaged<nint, void>, nint, byte, void> UiTaskHandler => &OnObsUiTask;

    /// <summary>Runs <paramref name="entry"/> on the calling thread and keeps dispatching until it completes.</summary>
    public void Run(Func<Task> entry)
    {
        _threadId = Environment.CurrentManagedThreadId;
        Volatile.Write(ref s_current, this);
        SetSynchronizationContext(this);
        Task task;
        try
        {
            task = entry();
        }
        catch (Exception ex)
        {
            task = Task.FromException(ex);
        }

        task.ContinueWith(
            static (_, state) => ((BlockingCollection<(SendOrPostCallback, object?)>)state!).CompleteAdding(),
            _queue,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        foreach (var (callback, state) in _queue.GetConsumingEnumerable())
        {
            Execute(callback, state);
        }

        SetSynchronizationContext(null);
        task.GetAwaiter().GetResult();
    }

    public override void Post(SendOrPostCallback d, object? state)
    {
        try
        {
            _queue.Add((d, state));
        }
        catch (InvalidOperationException)
        {
            // The dispatcher has finished; the process is on its way out.
            ThreadPool.UnsafeQueueUserWorkItem(static s => s.d(s.state), (d, state), preferLocal: false);
        }
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        if (IsDispatcherThread)
        {
            d(state);
            return;
        }

        using var done = new ManualResetEventSlim();
        Exception? error = null;
        Post(_ =>
        {
            try
            {
                d(state);
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                done.Set();
            }
        }, null);
        done.Wait();
        if (error is not null)
        {
            throw new InvalidOperationException("A dispatched action failed.", error);
        }
    }

    public override SynchronizationContext CreateCopy() => this;

    /// <summary>Runs <paramref name="func"/> on the dispatcher thread (inline when already there).</summary>
    public Task<T> InvokeAsync<T>(Func<T> func)
    {
        if (IsDispatcherThread)
        {
            try
            {
                return Task.FromResult(func());
            }
            catch (Exception ex)
            {
                return Task.FromException<T>(ex);
            }
        }

        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(_ =>
        {
            try
            {
                completion.SetResult(func());
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        }, null);
        return completion.Task;
    }

    public Task InvokeAsync(Action action) => InvokeAsync(() =>
    {
        action();
        return true;
    });

    /// <summary>
    /// Call on the dispatcher thread right before <c>obs_shutdown</c>: runs the libobs UI tasks already queued,
    /// then makes later ones that a libobs thread waits for run on that thread (the main thread is busy inside
    /// <c>obs_shutdown</c>), and drops the rest, as OBS Studio does once its event loop has stopped.
    /// </summary>
    public void BeginObsShutdown()
    {
        DrainObsTasks();
        _obsShuttingDown = true;
        DrainObsTasks();
    }

    private void Execute(SendOrPostCallback callback, object? state)
    {
        try
        {
            callback(state);
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error("dispatcher", "A queued action failed.", ex);
        }
    }

    private void QueueObsTask(nint task, nint param, bool wait)
    {
        // Like OBS Studio's handler: run directly when already on the main thread.
        if (IsDispatcherThread)
        {
            RunObsTask(task, param);
            return;
        }

        if (_obsShuttingDown)
        {
            if (wait)
            {
                RunObsTask(task, param);
            }

            return;
        }

        var done = wait ? new ManualResetEventSlim() : null;
        _obsTasks.Enqueue(new ObsTask(task, param, done));
        Post(static s => ((EngineDispatcher)s!).DrainObsTasks(), this);
        if (_obsShuttingDown)
        {
            DrainObsTasks();
        }

        if (done is not null)
        {
            done.Wait();
            done.Dispose();
        }
    }

    private void DrainObsTasks()
    {
        while (_obsTasks.TryDequeue(out var item))
        {
            if (item.Done is null && _obsShuttingDown)
            {
                continue;
            }

            RunObsTask(item.Task, item.Param);
            item.Done?.Set();
        }
    }

    private static void RunObsTask(nint task, nint param)
    {
        try
        {
            ((delegate* unmanaged<nint, void>)task)(param);
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error("dispatcher", "A libobs UI task failed.", ex);
        }
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static void OnObsUiTask(delegate* unmanaged<nint, void> task, nint param, byte wait)
    {
        try
        {
            var dispatcher = Instance;
            if (dispatcher is null)
            {
                task(param);
                return;
            }

            dispatcher.QueueObsTask((nint)task, param, wait != 0);
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error("dispatcher", "Could not run a libobs UI task.", ex);
        }
    }

    private readonly record struct ObsTask(nint Task, nint Param, ManualResetEventSlim? Done);
}
