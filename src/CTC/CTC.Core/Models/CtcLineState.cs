namespace CTC.Core.Models;

/// <summary>
/// CTC's view of one transit line.
/// </summary>
public class CtcLineState
{
    public string LineId { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// The line's throughput: tickets sold during the preceding simulation hour. For a station snapshot CTC
    /// computes it as the sum of <see cref="StationTicketSalesPerHour"/>; only a line-level message without
    /// stations (an older sender or a TestUI) sets it directly.
    /// </summary>
    public int TicketSalesPerHour { get; set; }

    /// <summary>The Track Model run whose snapshot was last applied to this line; empty when none (or only line-level messages) was.</summary>
    public string TicketSalesRunId { get; set; } = string.Empty;

    /// <summary>The sequence of the last snapshot applied from <see cref="TicketSalesRunId"/>.</summary>
    public long TicketSalesSequence { get; set; }

    /// <summary>Tickets sold during the preceding simulation hour at each station, keyed by station ID
    /// (the trimmed station name). A station of <see cref="StationNames"/> missing here sold none.</summary>
    public IDictionary<string, int> StationTicketSalesPerHour { get; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The line's physical stations in layout order; blocks that share a station name are one station.</summary>
    public IReadOnlyList<string> StationNames =>
        Blocks.Select(block => block.StationName.Trim()).Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public int StationTicketSales(string stationName) =>
        StationTicketSalesPerHour.TryGetValue(stationName.Trim(), out var tickets) ? tickets : 0;

    public IList<CtcBlockState> Blocks { get; } = new List<CtcBlockState>();
}
