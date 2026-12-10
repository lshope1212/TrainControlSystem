namespace TrackModel.Core.Services;

public partial class TrackService
{
    /// <summary>Maximum starting queue per platform in the production passenger simulation.</summary>
    public const int MaxInitialWaitingPassengers = 50;

    private Random? _passengerRandom;
    private readonly Dictionary<string, int> _startupPassengerCounts = new(StringComparer.Ordinal);

    /// <summary>
    /// Gives each station platform a random starting queue of 0–50 passengers and makes generated
    /// ticket purchases add waiting passengers. Call alongside EnableSimulatedTicketSales.
    /// Explicit layout populations remain available to standalone services and test harnesses.
    /// </summary>
    public void EnableSimulatedPassengerArrivals(Random? random = null)
    {
        if (_passengerRandom is not null) return;
        _passengerRandom = random ?? new Random();
        StartPassengerRun(newLayout: true);
        Changed();
    }

    private void StartPassengerRun(bool newLayout)
    {
        if (newLayout) _startupPassengerCounts.Clear();
        if (_passengerRandom is null) return;

        foreach (var block in Layout.Blocks.Where(b => !string.IsNullOrWhiteSpace(b.StationName)))
        {
            if (!_startupPassengerCounts.TryGetValue(block.Id, out int count))
            {
                count = _passengerRandom.Next(0, MaxInitialWaitingPassengers + 1);
                _startupPassengerCounts.Add(block.Id, count);
            }
            // A reset restores this run's starting queues; it never replays earlier arrivals.
            block.WaitingPassengers = count;
        }
    }

    private void AddGeneratedPassengers(TicketSale sale)
    {
        if (_passengerRandom is null) return;
        var platforms = Layout.Blocks.Where(b => b.LineId == sale.LineId
            && string.Equals(b.StationName.Trim(), sale.StationId, StringComparison.OrdinalIgnoreCase)).ToList();
        if (platforms.Count == 0) return;

        // One purchase creates one waiting passenger, even when a station has several platform blocks.
        var platform = platforms[_passengerRandom.Next(0, platforms.Count)];
        platform.WaitingPassengers = (int)Math.Min(int.MaxValue, (long)platform.WaitingPassengers + sale.Count);
        platform.TicketsSold = (int)Math.Min(int.MaxValue, (long)platform.TicketsSold + sale.Count);
    }
}
