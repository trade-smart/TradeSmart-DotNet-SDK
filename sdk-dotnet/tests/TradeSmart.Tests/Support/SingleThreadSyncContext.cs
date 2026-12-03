using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;

namespace TradeSmartOnline.Sdk.Tests.Support;

/// <summary>
/// A <see cref="SynchronizationContext"/> with exactly one thread, as a WinForms or WPF UI thread has: every
/// continuation posted to it runs on that thread, in order, and only while the thread is not blocked. A blocking call
/// on that thread that waits for a task whose continuation was captured by the context therefore never returns (the
/// classic UI deadlock), which is what <see cref="Run"/> detects.
/// </summary>
/// <remarks>
/// The context's thread is a dedicated background thread standing in for the UI thread; the test thread only watches it
/// with a time limit, so a deadlock fails the test instead of hanging the run.
/// </remarks>
internal sealed class SingleThreadSyncContext : SynchronizationContext
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];

    /// <summary>The context's only thread.</summary>
    public Thread? Thread { get; private set; }

    /// <summary>
    /// Runs <paramref name="body"/> on the context's thread with the context installed, pumping posted continuations until
    /// the task it returns completes. Throws what the body threw.
    /// </summary>
    /// <exception cref="TimeoutException">The body did not complete within <paramref name="timeout"/> (a deadlock).</exception>
    public static void Run(Func<SingleThreadSyncContext, Task> body, TimeSpan timeout)
    {
        var context = new SingleThreadSyncContext();
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            SetSynchronizationContext(context);
            context.Thread = System.Threading.Thread.CurrentThread;
            try
            {
                Task task = body(context);
                task.ContinueWith(_ => context._queue.CompleteAdding(), TaskScheduler.Default);
                foreach ((SendOrPostCallback callback, object? state) in context._queue.GetConsumingEnumerable())
                {
                    callback(state);
                }

                task.GetAwaiter().GetResult();
            }
            catch (Exception e)
            {
                failure = ExceptionDispatchInfo.Capture(e);
            }
        })
        {
            IsBackground = true,
            Name = "test-ui-thread",
        };
        thread.Start();
        if (!thread.Join(timeout))
        {
            throw new TimeoutException("the code on the single-threaded context did not finish within " + timeout);
        }

        failure?.Throw();
    }

    /// <summary>Runs a blocking <paramref name="body"/> on the context's thread; see <see cref="Run"/>.</summary>
    public static void RunBlocking(Action body, TimeSpan timeout) => Run(
        _ =>
        {
            body();
            return Task.CompletedTask;
        },
        timeout);

    public override void Post(SendOrPostCallback d, object? state)
    {
        try
        {
            _queue.Add((d, state));
        }
        catch (InvalidOperationException)
        {
            // The body has finished: the "window" is closed, as a UI thread that exited.
        }
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        if (System.Threading.Thread.CurrentThread == Thread)
        {
            d(state);
            return;
        }

        using var done = new ManualResetEventSlim();
        Post(
            s =>
            {
                try
                {
                    d(s);
                }
                finally
                {
                    done.Set();
                }
            },
            state);
        done.Wait();
    }

    public override SynchronizationContext CreateCopy() => this;
}
