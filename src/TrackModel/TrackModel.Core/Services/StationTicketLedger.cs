namespace TrackModel.Core.Services;

/// <summary>One physical station of a line: blocks that share a station name are one station.</summary>
public readonly record struct TicketStation(string LineId, string StationId);

/// <summary>Tickets newly sold at one station at one moment of the run's elapsed simulation time.</summary>
public readonly record struct TicketSale(string LineId, string StationId, TimeSpan Elapsed, int Count);

/// <summary>
/// The Track Model's authoritative record of ticket sales: a timestamped sales history per physical station
/// and each station's rolling-hour total, on a monotonic elapsed-simulation-time basis.
/// </summary>
/// <remarks>
/// <para>
/// Time: the ledger never reads a wall clock. <see cref="ApplyClock"/> turns the shared simulation clock's
/// time of day into elapsed simulation time: only a continuous run of the same clock and timeline counts as
/// elapsed. A repeated or paused time adds nothing, and so does a deliberate jump (the clock's timeline
/// version changed, another clock took over, the time moved backwards, or a step larger than
/// <see cref="TicketSalesOptions.MaxContinuousClockStep"/>); such a reading only becomes the new baseline.
/// A small backwards step across midnight (23:59:30 -> 00:00:30) is elapsed time; the shared clock itself
/// stops at the end of the day, but a TestUI clock may roll over.
/// </para>
/// <para>
/// Generation (once <see cref="EnableGeneration"/> was called): every
/// <see cref="TicketSalesOptions.GenerationInterval"/> of elapsed time, each station draws its own number of
/// new tickets in [min, max] from one persistent random source. Batches are tied to elapsed time, not to clock
/// messages: if five intervals elapse between two readings, five batches are recorded (each at its own
/// time), exactly once; a reading that adds no elapsed time records none.
/// </para>
/// <para>
/// Rolling hour: a station's hourly tickets are the sales with elapsed time in (now - window, now]. The history
/// is a queue in time order: expiry only looks at its oldest entries, and per-station totals are kept up to date
/// on every record and expiry, so reading them never scans the history. Entries older than the window are
/// removed, so the history holds at most one window of sales.
/// </para>
/// <para>Not thread-safe: the Track Service serializes all calls.</para>
/// </remarks>
public sealed class StationTicketLedger
{
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    private readonly Queue<TicketSale> _history = new();
    private readonly Dictionary<TicketStation, long> _hourly = new(StationComparer.Instance);
    private List<TicketStation> _stations = [];
    private Random? _random;
    private TimeSpan _nextBatchAt;

    // The last clock reading (the baseline the next one is compared with). Initially an unidentified clock at
    // 00:00, the time a Track Service starts with; the shared clock's first state (it has an ID) is a new baseline.
    private string _clockId = string.Empty;
    private long _timelineVersion;
    private TimeSpan _lastTimeOfDay;

    // Generated purchases also bring customers into the Track Model's station queues when enabled.
    internal event Action<TicketSale>? TicketsGenerated;

    public StationTicketLedger(TicketSalesOptions? options = null)
    {
        Options = options ?? TicketSalesOptions.Default;
        Options.Validate();
        _nextBatchAt = Options.GenerationInterval;
    }

    public TicketSalesOptions Options { get; private set; }

    /// <summary>True once <see cref="EnableGeneration"/> was called: stations sell tickets on their own.</summary>
    public bool IsGenerating => _random is not null;

    /// <summary>Simulation time elapsed in this run (since the last <see cref="Reset"/>); never decreases within a run.</summary>
    public TimeSpan Elapsed { get; private set; }

    /// <summary>Generation intervals completed in this run (whether or not generation is enabled).</summary>
    public long ProcessedIntervals { get; private set; }

    /// <summary>The run's sales still inside the rolling window, oldest first.</summary>
    public IReadOnlyCollection<TicketSale> History => _history;

    /// <summary>The physical stations that generate tickets, in layout order.</summary>
    public IReadOnlyList<TicketStation> Stations => _stations;

    /// <summary>
    /// Starts random ticket generation with one persistent <paramref name="random"/> source (seed it for
    /// deterministic tests). The current run's history is kept.
    /// </summary>
    public void EnableGeneration(Random random, TicketSalesOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(random);
        if (options is not null)
        {
            options.Validate();
            Options = options;
        }

        _random = random;
        // The next interval boundary of this run after the current elapsed time.
        var interval = Options.GenerationInterval;
        _nextBatchAt = TimeSpan.FromTicks((Elapsed.Ticks / interval.Ticks + 1) * interval.Ticks);
    }

    /// <summary>
    /// A new run: no history, zero totals, zero elapsed time and no interval processed. Generation stays enabled
    /// (with the same random source). The last clock reading stays the baseline: the clock is independent of the
    /// run, so only time that passes after the reset counts (a system reset happens while the clock is paused,
    /// and the clock's own reset to its start time is a timeline change).
    /// </summary>
    public void Reset(IEnumerable<TicketStation> stations)
    {
        ArgumentNullException.ThrowIfNull(stations);
        _stations = stations.Distinct(StationComparer.Instance).ToList();
        _history.Clear();
        _hourly.Clear();
        Elapsed = TimeSpan.Zero;
        ProcessedIntervals = 0;
        _nextBatchAt = Options.GenerationInterval;
    }

    /// <summary>
    /// One reading of the simulation clock (see remarks). Returns true when any station's hourly total changed.
    /// </summary>
    /// <param name="timeOfDay">The clock's current time of day.</param>
    /// <param name="clockId">The clock instance; empty for a TestUI clock.</param>
    /// <param name="timelineVersion">Increases on every deliberate time discontinuity; 0 when not reported.</param>
    public bool ApplyClock(TimeSpan timeOfDay, string? clockId, long timelineVersion)
    {
        clockId ??= string.Empty;
        TimeSpan elapsed = TimeSpan.Zero;
        if (clockId == _clockId && timelineVersion == _timelineVersion)
        {
            elapsed = timeOfDay - _lastTimeOfDay;
            if (elapsed < TimeSpan.Zero)
            {
                // Only a short step over midnight is time passing; any other backwards step is a time setting.
                var rolledOver = timeOfDay + Day - _lastTimeOfDay;
                elapsed = _lastTimeOfDay < Day && timeOfDay < Day && rolledOver <= Options.MaxContinuousClockStep ? rolledOver : TimeSpan.Zero;
            }
            else if (elapsed > Options.MaxContinuousClockStep)
            {
                elapsed = TimeSpan.Zero; // a time setting, not hours of passenger activity
            }
        }

        _clockId = clockId;
        _timelineVersion = timelineVersion;
        _lastTimeOfDay = timeOfDay;
        return Advance(elapsed);
    }

    /// <summary>
    /// Advances the run's elapsed time by <paramref name="elapsed"/>: records one batch per completed generation
    /// interval (when generating) and expires sales that left the rolling window. True when a total changed.
    /// </summary>
    public bool Advance(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(elapsed), "Elapsed simulation time cannot be negative.");
        if (elapsed == TimeSpan.Zero) return false;

        Elapsed += elapsed;
        bool changed = false;
        while (_nextBatchAt <= Elapsed)
        {
            ProcessedIntervals++;
            // A batch already outside the window would expire at once; it changes nothing.
            if (_random is not null && _nextBatchAt > Elapsed - Options.RollingWindow)
            {
                changed |= GenerateBatch(_nextBatchAt);
            }

            _nextBatchAt += Options.GenerationInterval;
        }

        return Expire() | changed;
    }

    /// <summary>
    /// Records <paramref name="count"/> tickets sold now at a station (e.g. customers the Track Model operator
    /// recorded). Always changes the station's total.
    /// </summary>
    public void Record(string lineId, string stationId, int count)
    {
        if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count), "A sale needs a positive number of tickets.");
        Add(new TicketSale(lineId, stationId, Elapsed, count));
    }

    /// <summary>Tickets sold at the station during the preceding simulation hour (rolling window).</summary>
    public int TicketsLastHour(string lineId, string stationId) =>
        _hourly.TryGetValue(new TicketStation(lineId, stationId), out var tickets) ? (int)Math.Min(int.MaxValue, tickets) : 0;

    private bool GenerateBatch(TimeSpan at)
    {
        bool sold = false;
        foreach (var station in _stations)
        {
            // Each station draws independently, in layout order, from the one persistent source.
            int tickets = _random!.Next(Options.MinTicketsPerInterval, Options.MaxTicketsPerInterval + 1);
            if (tickets == 0) continue;
            var sale = new TicketSale(station.LineId, station.StationId, at, tickets);
            Add(sale);
            TicketsGenerated?.Invoke(sale);
            sold = true;
        }

        return sold;
    }

    private void Add(TicketSale sale)
    {
        _history.Enqueue(sale);
        var key = new TicketStation(sale.LineId, sale.StationId);
        _hourly[key] = _hourly.GetValueOrDefault(key) + sale.Count;
    }

    private bool Expire()
    {
        var cutoff = Elapsed - Options.RollingWindow; // a sale exactly at the cutoff is outside (now - window, now]
        bool expired = false;
        while (_history.TryPeek(out var sale) && sale.Elapsed <= cutoff)
        {
            _history.Dequeue();
            var key = new TicketStation(sale.LineId, sale.StationId);
            long remaining = _hourly[key] - sale.Count;
            if (remaining == 0) _hourly.Remove(key);
            else _hourly[key] = remaining;
            expired = true;
        }

        return expired;
    }

    /// <summary>Line IDs compare exactly; station IDs (trimmed names) ignore case, as everywhere else.</summary>
    private sealed class StationComparer : IEqualityComparer<TicketStation>
    {
        public static readonly StationComparer Instance = new();

        public bool Equals(TicketStation x, TicketStation y) =>
            string.Equals(x.LineId, y.LineId, StringComparison.Ordinal)
            && string.Equals(x.StationId, y.StationId, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode(TicketStation station) =>
            HashCode.Combine(StringComparer.Ordinal.GetHashCode(station.LineId ?? string.Empty),
                StringComparer.OrdinalIgnoreCase.GetHashCode(station.StationId ?? string.Empty));
    }
}
