namespace CTC.Core.Models;

/// <summary>
/// CTC's view of one transit line.
/// </summary>
public class CtcLineState
{
    public string LineId { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public int TicketSalesPerHour { get; set; }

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
