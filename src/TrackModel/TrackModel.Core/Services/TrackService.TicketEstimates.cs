namespace TrackModel.Core.Services;

public partial class TrackService
{
    private Random? _ticketEstimateRandom;
    private readonly Dictionary<string, int> _ticketEstimateMargins = [];

    /// <summary>Presentation simulation: ticket sales are waiting plus a small stable random
    /// margin. This is a snapshot estimate, not a cumulative count or an hourly measurement.
    /// The production app opts in; manual ledger behavior remains available to standalone users.</summary>
    public void EnableSimulatedTicketSales(Random? random = null)
    {
        _ticketEstimateRandom = random ?? Random.Shared;
        _ticketEstimateMargins.Clear();
        Changed();
    }

    private void RefreshSimulatedTicketSales()
    {
        if (_ticketEstimateRandom is null) return;
        foreach (var block in Layout.Blocks.Where(b => !string.IsNullOrWhiteSpace(b.StationName)))
        {
            if (!_ticketEstimateMargins.TryGetValue(block.Id, out int margin))
                _ticketEstimateMargins[block.Id] = margin = _ticketEstimateRandom.Next(1, 6);
            block.TicketsSold = (int)Math.Min(int.MaxValue, (long)block.WaitingPassengers + margin);
        }
    }
}
