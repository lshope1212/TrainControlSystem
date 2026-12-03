using TrainControl.Contracts.Messages;

namespace TrainControl.SystemClock;

/// <summary>
/// Decides whether a received <see cref="SystemTimeMessage"/> is current, so that a delayed (older)
/// clock state, or a TestUI's stand-in clock, can never overwrite the shared clock's newer state.
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item>A message from the shared clock (non-empty <see cref="SystemTimeMessage.ClockId"/>) is
///   accepted unless its <see cref="SystemTimeMessage.Sequence"/> is lower than one already accepted
///   from the same clock. A repeated sequence (the clock re-publishing an unchanged state) is current.
///   A different clock ID (the Launcher was restarted) starts a new ordering.</item>
///   <item>A message without a clock ID comes from a TestUI. It is accepted only while no shared
///   clock state has been received for <see cref="AuthoritativeTimeout"/>, so in integrated operation
///   the Launcher stays the only clock source.</item>
/// </list>
/// Not thread-safe: the caller applies messages one at a time, in arrival order.
/// </remarks>
public sealed class SystemTimeMessageFilter
{
    /// <summary>The shared clock publishes about ten times a second; this long without one means it is gone.</summary>
    public static readonly TimeSpan DefaultAuthoritativeTimeout = TimeSpan.FromSeconds(2);

    private string _clockId = string.Empty;
    private long _sequence = long.MinValue;
    private DateTimeOffset? _lastAuthoritativeAtUtc;

    public SystemTimeMessageFilter(TimeSpan? authoritativeTimeout = null)
    {
        AuthoritativeTimeout = authoritativeTimeout ?? DefaultAuthoritativeTimeout;
    }

    public TimeSpan AuthoritativeTimeout { get; }

    /// <summary>The shared clock whose state was last accepted; empty before any.</summary>
    public string ClockId => _clockId;

    /// <summary>Highest sequence accepted from <see cref="ClockId"/>.</summary>
    public long Sequence => _sequence;

    /// <summary>Accepts <paramref name="message"/> (and records it) or explains why it is not current.</summary>
    public bool TryAccept(SystemTimeMessage message, DateTimeOffset nowUtc, out string? rejection)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (string.IsNullOrEmpty(message.ClockId))
        {
            if (_lastAuthoritativeAtUtc is { } last && nowUtc - last < AuthoritativeTimeout)
            {
                rejection = "Ignored a clock state from a test clock: the shared simulation clock (Launcher) is running.";
                return false;
            }

            rejection = null;
            return true;
        }

        if (message.ClockId == _clockId && message.Sequence < _sequence)
        {
            rejection = $"Ignored an out-of-date clock state (sequence {message.Sequence} after {_sequence}).";
            return false;
        }

        _clockId = message.ClockId;
        _sequence = message.Sequence;
        _lastAuthoritativeAtUtc = nowUtc;
        rejection = null;
        return true;
    }
}
