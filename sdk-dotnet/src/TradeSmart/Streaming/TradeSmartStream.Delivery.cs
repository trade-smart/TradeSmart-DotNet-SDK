using System.Globalization;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Core.Streaming;
using TradeSmartOnline.Sdk.Models;

namespace TradeSmartOnline.Sdk.Streaming;

/// <summary>
/// Delivery (contract §9.7, §9.8): the engine's sink, which only enqueues, and the dispatcher thread
/// (<c>tradesmart-callbacks</c>), which raises the events in order, awaits <see cref="MessageAsync"/>, starts
/// <see cref="StateChangedAsync"/>, passes each message on to <see cref="ReadAllAsync"/>, and is given up on at close.
/// </summary>
public sealed partial class TradeSmartStream
{
    // --- internals: the engine's sink (under the engine's lock: only enqueue)

    private void OnEngineEvent(StreamEvent streamEvent)
    {
        switch (streamEvent)
        {
            case StreamEvent.Received received:
                // Else nobody consumes it (§9.7); a live option chain follows the touchline messages the client gets.
                if (HasHandlers || _channel.Active || (!_chains.IsEmpty && received.Message is TouchlineAck or TouchlineFeed))
                {
                    _backlog.Put(received.Message, received.Wire);
                }

                break;
            case StreamEvent.StateChanged changed:
                StreamState state = changed.State;
                _backlog.PutBarrier(Control.State(state));
                if (state == StreamState.CONNECTED)
                {
                    _everConnected = true;
                    _wasConnected = true;
                    _backlog.PutBarrier(Control.Connected);
                    if (_connectedBefore)
                    {
                        _backlog.PutBarrier(Control.Reconnected);
                    }

                    _connectedBefore = true;
                }
                else if (state is StreamState.RECONNECTING or StreamState.CLOSED && _wasConnected)
                {
                    _wasConnected = false; // one Disconnected per disconnection
                    _backlog.PutBarrier(Control.Disconnected);
                }

                break;
            case StreamEvent.Ended ended:
                DropChains(); // the stream has ended: its chains go with it, no u
                _terminal = ended.Error;
                if (ended.Error is { } error)
                {
                    _backlog.PutBarrier(Control.Failed(error));
                }

                _backlog.End(); // the dispatcher runs what waits, then ends
                _engineEnded.Set();
                break;
        }
    }

    // --- internals: the dispatcher thread (§9.7, §9.8)

    /// <summary>
    /// Pops the next entry and records a message as in flight in one step under <see cref="_delivery"/>, the lock
    /// <see cref="Abandon"/> drains under, so a message is always either still waiting or in flight: never lost.
    /// </summary>
    private BacklogItem<Control> Claim()
    {
        lock (_delivery)
        {
            if (_abandoned || !_backlog.TryTake(out BacklogItem<Control> item))
            {
                return new BacklogItem<Control>(BacklogItemKind.End, null, null, null);
            }

            if (item.Kind == BacklogItemKind.Message)
            {
                _inFlight = item.Message;
                _inFlightWire = item.Wire;
            }

            return item;
        }
    }

    private void Handle(BacklogItem<Control> item)
    {
        if (!_inHandler.Value)
        {
            // Once, on the dispatcher thread: every task a handler starts inherits the mark, so a StopAsync() or
            // RunForeverAsync() awaited inside an async handler is recognised (waiting there would wait for itself).
            _inHandler.Value = true;
        }

        if (item.Kind == BacklogItemKind.Message)
        {
            Deliver(item.Message!, item.Wire);
        }
        else if (item.Control is { } control)
        {
            Run(control);
        }
    }

    private void Deliver(StreamMessage message, IReadOnlyDictionary<string, object?>? wire)
    {
        if (_stopRequested)
        {
            lock (_delivery)
            {
                CountSkipped(message);
            }
        }
        else
        {
            Raise("Message", Message, message, report: true);
            if (!_dispatcher.IsHalted)
            {
                CallMessageAsync(message);
            }

            if (_dispatcher.IsHalted)
            {
                return; // abandoned meanwhile: Abandon() passed it on
            }

            switch (message)
            {
                case TouchlineAck or TouchlineFeed:
                    Raise("Touchline", Touchline, message, report: true);
                    NotifyChains(wire); // Updated follows the client's own handler (§9.9)
                    break;
                case DepthAck or DepthFeed:
                    Raise("Depth", Depth, message, report: true);
                    break;
                case Models.OrderUpdate update:
                    Raise("OrderUpdate", OrderUpdate, update, report: true);
                    break;
                case PositionAck or PositionUpdate:
                    Raise("Position", Position, message, report: true);
                    break;
            }
        }

        lock (_delivery)
        {
            if (_abandoned)
            {
                return; // Abandon() already passed it on
            }

            _inFlight = null;
            _inFlightWire = null;
            _channel.Offer(message, wire);
        }
    }

    private void Run(Control control)
    {
        switch (control.Kind)
        {
            case ControlKind.State:
                Raise("StateChanged", StateChanged, control.StreamState, report: false);
                StartStateAsync(control.StreamState);
                break;
            case ControlKind.Connected:
                Raise("Connected", Connected);
                break;
            case ControlKind.Reconnected:
                Raise("Reconnected", Reconnected);
                break;
            case ControlKind.Disconnected:
                Raise("Disconnected", Disconnected);
                break;
            case ControlKind.Failed:
            case ControlKind.Refused:
                ReportError(control.Error!);
                break;
            case ControlKind.Chain:
                if (!_stopRequested)
                {
                    RunChain(control.Chain!);
                }

                break;
        }
    }

    /// <summary>The dispatcher has handled every entry of the ended backlog.</summary>
    private void Finished()
    {
        LogSkipped();
        _channel.End(_terminal);
        _deliveryDone.Set();
    }

    /// <summary>
    /// Gives up on a dispatcher still inside a handler <c>CLOSE_TIMEOUT</c> after close: no handler runs any more, and the
    /// message in flight and those waiting still reach <see cref="ReadAllAsync"/>, which then ends.
    /// </summary>
    private void Abandon()
    {
        lock (_delivery)
        {
            if (_abandoned)
            {
                return;
            }

            _abandoned = true;
            _dispatcher.Halt();
            _awaiting?.Set();
            if (_inFlight is { } message)
            {
                _channel.Offer(message, _inFlightWire);
                _inFlight = null;
                _inFlightWire = null;
            }

            foreach (BacklogItem<Control> item in _backlog.Drain())
            {
                if (item.Kind == BacklogItemKind.Message)
                {
                    CountSkipped(item.Message!);
                    _channel.Offer(item.Message!, item.Wire);
                }
            }
        }

        _log.Write(
            LogCategory.Stream,
            LogLevel.Warning,
            "a stream handler is still running " + OneDecimal(Protocol.CloseTimeout)
                + "s after close; the remaining handlers were abandoned");
        LogSkipped();
        _channel.End(_terminal);
        _deliveryDone.Set();
    }

    /// <summary>A message that never reaches the handlers (the stream was stopped). Under <see cref="_delivery"/>.</summary>
    private void CountSkipped(StreamMessage message)
    {
        if (!HasHandlers)
        {
            return;
        }

        _skipped++;
        if (message is Models.OrderUpdate or PositionUpdate)
        {
            _skippedUpdates++;
        }
    }

    private void LogSkipped()
    {
        long skipped;
        long updates;
        lock (_delivery)
        {
            if (_skipLogged || _skipped == 0)
            {
                return;
            }

            _skipLogged = true;
            (skipped, updates) = (_skipped, _skippedUpdates);
        }

        // An async consumer (MessageAsync) is told at Warning, as the async stream of the contract does (§9.7), so
        // order updates it never received are seen at the default level; event handlers only at Debug (§9.8).
        _log.Write(
            LogCategory.Stream,
            _messageAsync is null ? LogLevel.Debug : LogLevel.Warning,
            "stream stopped: " + skipped.ToString(CultureInfo.InvariantCulture)
                + " received messages were not delivered to the callbacks ("
                + updates.ToString(CultureInfo.InvariantCulture) + " order/position updates)");
    }

    /// <summary>Calls <see cref="MessageAsync"/> and waits for its task (until done, or abandoned at close).</summary>
    private void CallMessageAsync(StreamMessage message)
    {
        if (_messageAsync is not { } handler)
        {
            return;
        }

        Task? task;
        try
        {
            task = handler(message);
        }
        catch (Exception e) // user code
        {
            Failed("MessageAsync", e, report: true);
            return;
        }

        if (task is null)
        {
            return;
        }

        if (!task.IsCompleted)
        {
            var done = new Latch();
            lock (_delivery)
            {
                if (_abandoned)
                {
                    return;
                }

                _awaiting = done;
            }

            _ = task.ContinueWith(
                static (_, state) => ((Latch)state!).Set(),
                done,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            done.Wait(Timeout.InfiniteTimeSpan);
            lock (_delivery)
            {
                _awaiting = null;
                if (_abandoned || !task.IsCompleted)
                {
                    return;
                }
            }
        }

        if (TaskError(task) is { } error)
        {
            Failed("MessageAsync", error, report: true);
        }
    }

    /// <summary>Calls <see cref="StateChangedAsync"/>; its task runs on its own and is tracked for the close.</summary>
    private void StartStateAsync(StreamState state)
    {
        if (_stateChangedAsync is not { } handler)
        {
            return;
        }

        Task? task;
        try
        {
            task = handler(state);
        }
        catch (Exception e) // user code
        {
            Failed("StateChangedAsync", e, report: false);
            return;
        }

        if (task is null)
        {
            return;
        }

        Task tracked = task.ContinueWith(
            static (finished, owner) =>
            {
                var stream = (TradeSmartStream)owner!;
                if (TaskError(finished) is { } error)
                {
                    stream.Failed("StateChangedAsync", error, report: false);
                }
            },
            this,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        _stateTasks.TryAdd(tracked, 0);
        _ = tracked.ContinueWith(
            static (done, owner) => ((TradeSmartStream)owner!)._stateTasks.TryRemove(done, out _),
            this,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static Exception? TaskError(Task task) => task.Status switch
    {
        TaskStatus.Faulted => task.Exception!.InnerException ?? task.Exception,
        TaskStatus.Canceled => new TaskCanceledException(task),
        _ => null,
    };

    private void Raise<T>(string name, EventHandler<T>? handlers, T argument, bool report)
    {
        if (handlers is null)
        {
            return;
        }

        foreach (EventHandler<T> handler in Delegate.EnumerateInvocationList(handlers))
        {
            try
            {
                handler(this, argument);
            }
            catch (Exception e) // user code: logged, reported, and the stream goes on
            {
                Failed(name, e, report);
            }
        }
    }

    private void Raise(string name, EventHandler? handlers)
    {
        if (handlers is null)
        {
            return;
        }

        foreach (EventHandler handler in Delegate.EnumerateInvocationList(handlers))
        {
            try
            {
                handler(this, EventArgs.Empty);
            }
            catch (Exception e) // user code
            {
                Failed(name, e, report: true);
            }
        }
    }

    /// <summary>A handler failed: logged at ERROR (its type only), then passed to <see cref="Error"/> when <paramref name="report"/>.</summary>
    private void Failed(string name, Exception error, bool report)
    {
        _log.Write(LogCategory.Stream, LogLevel.Error, name + " handler raised: " + error.GetType().Name);
        if (report)
        {
            ReportError(error);
        }
    }

    private void ReportError(Exception error)
    {
        if (Error is not { } handlers)
        {
            return;
        }

        foreach (EventHandler<Exception> handler in Delegate.EnumerateInvocationList(handlers))
        {
            try
            {
                handler(this, error);
            }
            catch (Exception e) // user code: only logged
            {
                _log.Write(LogCategory.Stream, LogLevel.Error, "Error handler raised: " + e.GetType().Name);
            }
        }
    }

}
