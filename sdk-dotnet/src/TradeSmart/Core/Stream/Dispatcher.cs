using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Logging;

namespace TradeSmartOnline.Sdk.Core.Streaming;

/// <summary>
/// The stream's dispatcher (contract §9.7, §9.8): one background thread, <c>tradesmart-callbacks</c>, that
/// takes the entries of a <see cref="Backlog{TControl}"/> one at a time, in arrival order, and hands each to a handler,
/// which runs the user's event handlers. The reader only appends to the backlog, so a slow or blocked handler never
/// delays reading, heartbeats or reconnects.
/// </summary>
/// <typeparam name="TControl">The backlog's control entries' type.</typeparam>
internal sealed class Dispatcher<TControl>
    where TControl : class
{
    /// <summary>The thread's name.</summary>
    public const string ThreadName = "tradesmart-callbacks";

    private readonly Backlog<TControl> _backlog;
    private readonly Func<BacklogItem<TControl>> _claim;
    private readonly Action<BacklogItem<TControl>> _handle;
    private readonly Action _finished;
    private readonly SdkLog _log;
    private readonly Thread _thread;
    private readonly Latch _ended = new();
    private int _started;
    private volatile bool _halted;

    /// <summary>A dispatcher; its thread starts with <see cref="Start"/>.</summary>
    /// <param name="backlog">The entries to dispatch.</param>
    /// <param name="claim">
    /// Takes the next entry once one is waiting (or the backlog ended): the owner pops it with
    /// <see cref="Backlog{TControl}.TryTake"/> under its own lock, so popping and recording the entry as in flight are one
    /// step that an abandonment (which drains under the same lock) never splits; <see cref="BacklogItemKind.End"/> when
    /// nothing is left.
    /// </param>
    /// <param name="handle">What to do with each entry (on the dispatcher thread); its exceptions are logged.</param>
    /// <param name="finished">Called once the backlog has ended and every entry was handled (not after <see cref="Halt"/>).</param>
    /// <param name="log">Where a handler failure is logged (<c>tradesmart.stream</c>).</param>
    public Dispatcher(
        Backlog<TControl> backlog,
        Func<BacklogItem<TControl>> claim,
        Action<BacklogItem<TControl>> handle,
        Action finished,
        SdkLog log)
    {
        _backlog = backlog;
        _claim = claim;
        _handle = handle;
        _finished = finished;
        _log = log;
        _thread = new Thread(Run) { IsBackground = true, Name = ThreadName };
    }

    /// <summary>Whether the calling thread is this dispatcher's thread.</summary>
    public bool IsCurrentThread => Thread.CurrentThread == _thread;

    /// <summary>Whether <see cref="Halt"/> was called.</summary>
    public bool IsHalted => _halted;

    /// <summary>Set once the thread has ended (or <see cref="Halt"/> was called before it started).</summary>
    public Latch Ended => _ended;

    /// <summary>Starts the thread; later calls do nothing.</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 0)
        {
            _thread.Start();
        }
    }

    /// <summary>
    /// Stops taking entries: the thread ends after the entry it is handling (if any), without calling the finished
    /// callback. Used when the handlers are given up on.
    /// </summary>
    public void Halt()
    {
        _halted = true;
        _backlog.End(); // wakes a waiting Take()
        if (Interlocked.Exchange(ref _started, 1) == 0)
        {
            _ended.Set(); // never started: nothing will run
        }
    }

    private void Run()
    {
        try
        {
            while (!_halted)
            {
                _backlog.WaitForEntry();
                if (_halted)
                {
                    break;
                }

                BacklogItem<TControl> item = _claim();
                if (_halted || item.Kind == BacklogItemKind.End)
                {
                    break;
                }

                try
                {
                    _handle(item);
                }
                catch (Exception e) // defensive: every handler error is caught where it runs
                {
                    _log.Write(LogCategory.Stream, LogLevel.Error, "stream dispatcher failed: " + e.GetType().Name);
                }
            }

            if (!_halted)
            {
                _finished();
            }
        }
        catch (Exception e) // defensive: the thread never dies with an unhandled exception
        {
            _log.Write(LogCategory.Stream, LogLevel.Error, "stream dispatcher failed: " + e.GetType().Name);
        }
        finally
        {
            _ended.Set();
        }
    }
}

/// <summary>
/// A one-shot signal that a blocking caller waits on with a time limit and an async caller awaits. It is set from SDK
/// threads only and never needs the caller's <see cref="SynchronizationContext"/>, so a blocking wait on a UI thread
/// cannot deadlock.
/// </summary>
internal sealed class Latch
{
    private readonly object _sync = new();
    private readonly TaskCompletionSource _task = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _set;

    /// <summary>Whether <see cref="Set"/> was called.</summary>
    public bool IsSet
    {
        get
        {
            lock (_sync)
            {
                return _set;
            }
        }
    }

    /// <summary>Completes once set (its continuations run asynchronously).</summary>
    public Task Task => _task.Task;

    /// <summary>Sets the latch; later calls do nothing.</summary>
    public void Set()
    {
        lock (_sync)
        {
            if (_set)
            {
                return;
            }

            _set = true;
            Monitor.PulseAll(_sync);
        }

        _task.TrySetResult();
    }

    /// <summary>Waits up to <paramref name="timeout"/> (<see cref="Timeout.InfiniteTimeSpan"/>: no limit).</summary>
    /// <returns>Whether it is set.</returns>
    public bool Wait(TimeSpan timeout)
    {
        bool forever = timeout == Timeout.InfiniteTimeSpan;
        long deadline = forever ? 0 : Environment.TickCount64 + (long)Math.Ceiling(timeout.TotalMilliseconds);
        lock (_sync)
        {
            while (!_set)
            {
                if (forever)
                {
                    Monitor.Wait(_sync);
                    continue;
                }

                long left = deadline - Environment.TickCount64;
                if (left <= 0)
                {
                    return false;
                }

                Monitor.Wait(_sync, (int)Math.Min(left, int.MaxValue));
            }

            return true;
        }
    }
}
