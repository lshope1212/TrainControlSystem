namespace TrackModel.Core.Services;

/// <summary>
/// The one place the station ticket-sales simulation is configured (see <see cref="StationTicketLedger"/>).
/// </summary>
public sealed record TicketSalesOptions
{
    /// <summary>The production values: every station sells 0 to 3 tickets each simulated minute; throughput covers the preceding simulated hour.</summary>
    public static TicketSalesOptions Default { get; } = new TicketSalesOptions();

    /// <summary>Simulation time between two ticket-purchase batches at each station.</summary>
    public TimeSpan GenerationInterval { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Fewest new tickets one station sells in one interval (inclusive).</summary>
    public int MinTicketsPerInterval { get; init; } = 0;

    /// <summary>Most new tickets one station sells in one interval (inclusive).</summary>
    public int MaxTicketsPerInterval { get; init; } = 3;

    /// <summary>Hourly throughput counts the sales in (now - window, now].</summary>
    public TimeSpan RollingWindow { get; init; } = TimeSpan.FromHours(1);

    /// <summary>
    /// The largest step of the clock's time of day that is accepted as elapsed simulation time when the
    /// clock does not report a timeline change itself (a TestUI clock). A bigger step is a time setting,
    /// not passenger activity. The shared clock reports every deliberate jump through its timeline version.
    /// </summary>
    public TimeSpan MaxContinuousClockStep { get; init; } = TimeSpan.FromHours(1);

    /// <exception cref="ArgumentException">A value is out of range.</exception>
    public void Validate()
    {
        if (GenerationInterval <= TimeSpan.Zero) throw new ArgumentException("The ticket generation interval must be positive.");
        if (MinTicketsPerInterval < 0 || MaxTicketsPerInterval < MinTicketsPerInterval || MaxTicketsPerInterval == int.MaxValue)
            throw new ArgumentException("Tickets per interval need 0 <= minimum <= maximum < int.MaxValue.");
        if (RollingWindow <= TimeSpan.Zero) throw new ArgumentException("The rolling window must be positive.");
        if (MaxContinuousClockStep <= TimeSpan.Zero) throw new ArgumentException("The largest continuous clock step must be positive.");
    }
}
