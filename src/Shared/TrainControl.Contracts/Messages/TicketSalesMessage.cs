namespace TrainControl.Contracts.Messages;

/// <summary>
/// Ticket sales throughput for a line: tickets sold during the preceding simulation hour.
/// Direction: Track Model -> CTC.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Stations"/> is a complete snapshot of the line's physical stations (zero-sale stations
/// included). It REPLACES the previous snapshot; it is never added to it. The receiver computes the line's
/// throughput as the sum of the station values. <see cref="TicketsPerHour"/> carries the same sum for
/// older receivers and for display; a receiver of a station snapshot does not rely on it.
/// </para>
/// <para>
/// A line-level message with no stations (an older sender, or a TestUI) still carries a valid line total
/// in <see cref="TicketsPerHour"/>; that is a separate compatibility path.
/// </para>
/// <para>
/// Ordering: the Track Model stamps every snapshot with its <see cref="RunId"/> and an increasing
/// <see cref="Sequence"/>, so a receiver can drop a delayed or repeated snapshot, and, after a system
/// reset, any snapshot of the run that preceded it. Both are empty/0 from older senders and TestUIs.
/// </para>
/// </remarks>
public class TicketSalesMessage
{
    public string LineId { get; set; } = string.Empty;

    /// <summary>The sum of <see cref="Stations"/>; for a message without stations, the line's total.</summary>
    public int TicketsPerHour { get; set; }

    public List<StationTicketSales> Stations { get; set; } = new List<StationTicketSales>();

    /// <summary>
    /// Identifies one Track Model simulation run: a new value whenever the Track Model starts, loads a
    /// layout or completes a system reset. Empty from senders that do not report it.
    /// </summary>
    public string RunId { get; set; } = string.Empty;

    /// <summary>
    /// Increases with every snapshot the Track Model creates within <see cref="RunId"/>. A receiver ignores
    /// a snapshot of the same run whose sequence is not higher than one it already applied for that line.
    /// 0 from senders that do not report it.
    /// </summary>
    public long Sequence { get; set; }
}

/// <summary>Tickets sold at one physical station during the preceding simulation hour.</summary>
public class StationTicketSales
{
    /// <summary>Unique within the line: the station's name from the layout, trimmed. One physical
    /// station listed on several blocks has one ID.</summary>
    public string StationId { get; set; } = string.Empty;

    public string StationName { get; set; } = string.Empty;

    public int TicketsPerHour { get; set; }
}
