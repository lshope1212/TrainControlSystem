namespace TrainControl.Contracts.Messages;

/// <summary>
/// Ticket sales throughput for a line: tickets sold during the preceding simulation hour.
/// Direction: Track Model -> CTC.
/// </summary>
/// <remarks>
/// <see cref="Stations"/> is a complete snapshot of the line's stations (zero-sale stations included),
/// and <see cref="TicketsPerHour"/> is their sum. A line-level message with no stations
/// (an older sender) still carries a valid line total.
/// </remarks>
public class TicketSalesMessage
{
    public string LineId { get; set; } = string.Empty;

    public int TicketsPerHour { get; set; }

    public List<StationTicketSales> Stations { get; set; } = new List<StationTicketSales>();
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
