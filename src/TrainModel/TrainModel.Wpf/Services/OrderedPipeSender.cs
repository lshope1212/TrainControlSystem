using System.Threading.Channels;
using TrainControl.Common.Communication;

namespace TrainModel.Wpf.Services;

/// <summary>
/// One ordered, bounded send queue per destination pipe. Replaces "fire and forget" sends
/// (one Task.Run per message), which made many clients compete for the single-instance pipe
/// server at once: messages queued for seconds and arrived out of order. Here a single
/// consumer per pipe sends in order; when a neighbour is slow or absent, the oldest
/// queued messages are dropped instead of piling up.
/// </summary>
public sealed class OrderedPipeSender
{
    /// <summary>Short connect timeout: a missing neighbour must not hold the queue for seconds.</summary>
    public const int ConnectTimeoutMilliseconds = 250;

    private const int Capacity = 512;
    private readonly Dictionary<string, Channel<object>> _queues = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    // Messages taken from a queue whose send has not finished yet (see FlushAsync).
    private int _sending;

    /// <summary>
    /// Completes once every message queued so far has been sent or dropped (true), or after
    /// <paramref name="timeout"/> (false). A whole-system reset uses it so that nothing of the previous
    /// run is still on its way to a neighbour when the reset is confirmed.
    /// </summary>
    public async Task<bool> FlushAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!IsIdle())
        {
            if (DateTime.UtcNow > deadline)
            {
                return false;
            }

            // Polls the queues' own state; the condition decides, not the delay.
            await Task.Delay(10, cancellationToken).ConfigureAwait(false);
        }

        return true;
    }

    private bool IsIdle()
    {
        lock (_gate)
        {
            return Volatile.Read(ref _sending) == 0
                && _queues.Values.All(queue => queue.Reader.Count == 0)
                && _latestOrder.Values.All(order => order.Count == 0);
        }
    }

    public void Enqueue(string pipeName, object message)
    {
        ArgumentNullException.ThrowIfNull(message);
        Channel<object> queue;
        lock (_gate)
        {
            if (!_queues.TryGetValue(pipeName, out queue!))
            {
                queue = Channel.CreateBounded<object>(new BoundedChannelOptions(Capacity)
                {
                    FullMode = BoundedChannelFullMode.DropOldest,
                    SingleReader = true,
                });
                _queues[pipeName] = queue;
                _ = Task.Run(() => DrainAsync(pipeName, queue.Reader));
            }
        }

        queue.Writer.TryWrite(message);
    }

    private async Task DrainAsync(string pipeName, ChannelReader<object> reader)
    {
        while (await reader.WaitToReadAsync().ConfigureAwait(false))
        {
            object? message;
            lock (_gate)
            {
                // Taken and counted together, so FlushAsync never sees it neither queued nor sending.
                if (!reader.TryRead(out message))
                {
                    continue;
                }

                Interlocked.Increment(ref _sending);
            }

            try
            {
                await NamedPipeTransport.SendAsync(pipeName, message, CancellationToken.None, ConnectTimeoutMilliseconds).ConfigureAwait(false);
            }
            catch
            {
                // No listener / transient failure: drop this message. The train runs standalone
                // whether or not a neighbour (or the TestUI) is listening.
            }
            finally
            {
                Interlocked.Decrement(ref _sending);
            }
        }
    }

    // ---- Latest-per-key queue (used for per-train controller states) ----
    private readonly Dictionary<string, Dictionary<string, object>> _latest = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _latestOrder = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SemaphoreSlim> _latestSignal = new(StringComparer.Ordinal);

    /// <summary>
    /// Keeps only the NEWEST message per key (e.g. per train) for this pipe: if the receiver is
    /// slower than the step rate, older states of the same train are replaced instead of queued,
    /// so the receiver always gets fresh data and nothing piles up (no lag after a pause).
    /// </summary>
    public void EnqueueLatest(string pipeName, string key, object message)
    {
        ArgumentNullException.ThrowIfNull(message);
        SemaphoreSlim signal;
        bool start = false;
        lock (_gate)
        {
            if (!_latest.TryGetValue(pipeName, out var map))
            {
                map = new Dictionary<string, object>(StringComparer.Ordinal);
                _latest[pipeName] = map;
                _latestOrder[pipeName] = new List<string>();
                _latestSignal[pipeName] = new SemaphoreSlim(0);
                start = true;
            }

            if (!map.ContainsKey(key))
            {
                _latestOrder[pipeName].Add(key);
            }

            map[key] = message;
            signal = _latestSignal[pipeName];
        }

        if (start)
        {
            _ = Task.Run(() => DrainLatestAsync(pipeName));
        }

        signal.Release();
    }

    private async Task DrainLatestAsync(string pipeName)
    {
        var signal = _latestSignal[pipeName];
        while (true)
        {
            await signal.WaitAsync().ConfigureAwait(false);
            while (true)
            {
                object? message = null;
                lock (_gate)
                {
                    var order = _latestOrder[pipeName];
                    if (order.Count > 0)
                    {
                        var key = order[0];
                        order.RemoveAt(0);
                        _latest[pipeName].Remove(key, out message);
                        Interlocked.Increment(ref _sending);
                    }
                }

                if (message is null) break;
                try
                {
                    await NamedPipeTransport.SendAsync(pipeName, message, CancellationToken.None, ConnectTimeoutMilliseconds).ConfigureAwait(false);
                }
                catch
                {
                    // Receiver absent / transient: drop; a newer state follows on the next step.
                }
                finally
                {
                    Interlocked.Decrement(ref _sending);
                }
            }
        }
    }
}
