using TrackModel.Core.Models;
using TrainControl.Contracts.Messages;

namespace TrackModel.Core.Services;

/// <summary>
/// Station ticket sales: the Track Model is their authoritative source (see <see cref="StationTicketLedger"/>).
/// </summary>
/// <remarks>
/// <para>
/// Each physical station of the loaded layout (blocks sharing a station name are one station) sells tickets on
/// its own once <see cref="EnableSimulatedTicketSales"/> was called (the production app does): a random 0-3
/// tickets every simulated minute by default (<see cref="TicketSalesOptions"/>), driven only by the shared
/// simulation clock. Ticket purchases are independent of trains and boarding: a station sells tickets while
/// no train runs, and boarding or alighting never sells or un-sells one. When simulated passenger arrivals
/// are enabled, each generated purchase also adds one customer to a platform's waiting population.
/// Customers the operator records (<see cref="RecordStationArrivals"/>) are sales too, in the same history.
/// </para>
/// <para>
/// A new run (<see cref="LoadLayout"/>, so also a whole-system reset) starts with no history, zero throughput,
/// no processed interval and a new <see cref="TicketSalesRunId"/>, so CTC can tell its
/// snapshots from those of the previous run.
/// </para>
/// </remarks>
public partial class TrackService
{
    private readonly StationTicketLedger _tickets = new();
    private long _ticketSnapshotSequence;

    /// <summary>Raised whenever <see cref="SystemTime"/> changes, also when nothing else did (the shared clock ticks ten times a second).</summary>
    public event EventHandler? SystemTimeChanged;

    /// <summary>The station ticket-sales record of the current run (history, rolling totals, elapsed time).</summary>
    public StationTicketLedger TicketLedger => _tickets;

    /// <summary>Identifies the current simulation run on every <see cref="TicketSalesMessage"/>.</summary>
    public string TicketSalesRunId { get; private set; } = NewRunId();

    /// <summary>
    /// Every physical station starts selling tickets on its own (see remarks). <paramref name="random"/> is the
    /// one persistent random source (a fixed seed makes tests deterministic); <paramref name="options"/>
    /// defaults to <see cref="TicketSalesOptions.Default"/>. The current run's history is kept.
    /// </summary>
    public void EnableSimulatedTicketSales(Random? random = null, TicketSalesOptions? options = null)
    {
        _tickets.EnableGeneration(random ?? new Random(), options);
        Changed();
    }

    /// <summary>A clock reading without timeline information (a TestUI clock, a layout loader); see <see cref="ApplySystemTime"/>.</summary>
    public void SetSystemTime(TimeSpan time) => ApplySystemTime(new SystemTimeMessage { SystemTime = time });

    /// <summary>
    /// Adopts the simulation clock's time. Ticket generation and expiry follow the simulation time that
    /// actually ELAPSED (see <see cref="StationTicketLedger.ApplyClock"/>): nothing while paused or for a repeated
    /// time, every completed interval exactly once however many intervals one reading covers, and nothing for a
    /// deliberate time change (start time configured, time set, clock reset), a backwards step or a new clock.
    /// </summary>
    /// <remarks>
    /// The shared clock sends its state ten times a second; republishing the whole track for each would flood
    /// every module. So state listeners are notified only when a station's hourly sales changed (or for a time
    /// typed into a TestUI, which expects its echo); <see cref="SystemTimeChanged"/> reports every new time.
    /// </remarks>
    public void ApplySystemTime(SystemTimeMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var time = message.SystemTime;
        if (time < TimeSpan.Zero) throw new ArgumentException("System time cannot be negative.");

        bool timeChanged = time != SystemTime;
        SystemTime = time;
        bool salesChanged = _tickets.ApplyClock(time, message.ClockId, message.TimelineVersion);
        if (salesChanged) RefreshStationTickets();
        if (timeChanged) SystemTimeChanged?.Invoke(this, EventArgs.Empty);
        if (salesChanged || string.IsNullOrEmpty(message.ClockId)) Changed();
    }

    /// <summary>Tickets sold at <paramref name="stationName"/> (a physical station of <paramref name="lineId"/>) during the preceding simulation hour.</summary>
    public int StationTicketsPerHour(string lineId, string stationName) => _tickets.TicketsLastHour(lineId, stationName.Trim());

    /// <summary>
    /// A complete snapshot of <paramref name="lineId"/>'s ticket sales: every physical station once, in layout
    /// order, zero-sale stations included, with its rolling-hour tickets; the line total is their sum. Stamped with
    /// the run and an increasing sequence.
    /// </summary>
    public TicketSalesMessage CreateTicketSales(string lineId)
    {
        var stations = StationsOf(lineId).Select(s => new StationTicketSales
        {
            StationId = s.Id, StationName = s.Name, TicketsPerHour = _tickets.TicketsLastHour(lineId, s.Id),
        }).ToList();
        var tickets = stations.Sum(s => (long)s.TicketsPerHour);
        return new()
        {
            LineId = lineId,
            TicketsPerHour = (int)Math.Min(int.MaxValue, tickets),
            Stations = stations,
            RunId = TicketSalesRunId,
            Sequence = ++_ticketSnapshotSequence,
        };
    }

    /// <summary>A new ticket-sales run for the current layout (see remarks).</summary>
    private void StartTicketSalesRun()
    {
        _tickets.Reset(Layout.Blocks.Select(b => b.LineId).Distinct()
            .SelectMany(line => StationsOf(line).Select(s => new TicketStation(line, s.Id))));
        TicketSalesRunId = NewRunId();
        RefreshStationTickets();
    }

    /// <summary>Copies each station's hourly sales onto its blocks for display.</summary>
    private void RefreshStationTickets()
    {
        foreach (var block in Layout.Blocks)
            block.StationTicketsPerHour = string.IsNullOrWhiteSpace(block.StationName) ? 0 : _tickets.TicketsLastHour(block.LineId, StationId(block));
    }

    /// <summary>The line's physical stations in layout order. Blocks that share a station name are one station.</summary>
    private List<(string Id, string Name)> StationsOf(string lineId) =>
        Layout.Blocks.Where(b => b.LineId == lineId && !string.IsNullOrWhiteSpace(b.StationName))
            .Select(b => (Id: StationId(b), Name: b.StationName.Trim()))
            .DistinctBy(s => s.Id, StringComparer.OrdinalIgnoreCase).ToList();

    private static string StationId(TrackBlock station) => station.StationName.Trim();

    private static string NewRunId() => Guid.NewGuid().ToString("N");
}
