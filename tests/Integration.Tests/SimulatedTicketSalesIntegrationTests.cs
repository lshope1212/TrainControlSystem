using TrainControl.Contracts.Messages;

namespace TrainControl.Integration.Tests;

[TestClass]
public class SimulatedTicketSalesIntegrationTests
{
    [TestMethod]
    public async Task CtcReceivesBoundedEstimates_WithoutIncreasingWaitingPassengers()
    {
        await using var system = new LiveSystem();
        await system.StartCtcAsync();
        await system.StartTrackModelAsync(prepare: track => track.EnableSimulatedTicketSales(new Random(123)));
        int estimate = await system.OnTrackModel(track => track.FindBlock("10")!.TicketsSold);
        await LiveSystem.UntilAsync(() => system.OnCtc(ctc => ctc.State.FindLine("Blue") is { } line
            && line.StationTicketSales("Station B") == estimate
            && line.TicketSalesPerHour == line.StationTicketSales("Station B") + line.StationTicketSales("Station C")),
            "CTC receives the station estimates and their matching line total.");
        await system.OnTrackModel(track =>
        {
            for (int i = 0; i < 120; i++) track.SetSystemTime(track.SystemTime + TimeSpan.FromSeconds(1));
            return true;
        });
        Assert.AreEqual(24, await system.OnTrackModel(track => track.FindBlock("10")!.WaitingPassengers));
        Assert.AreEqual(estimate, await system.OnTrackModel(track => track.FindBlock("10")!.TicketsSold));
        await system.SendToTrackModelAsync(new TrackModelTrainUpdateMessage
        { TrainId = "001", CurrentBlockId = "10", BoardingPassengers = 3, ExchangeId = "estimate-follows-waiting" });
        await LiveSystem.UntilAsync(() => system.OnCtc(ctc => ctc.State.FindLine("Blue")!.StationTicketSales("Station B") == estimate - 3),
            "CTC's simulated estimate follows the reduced waiting population.");
        Assert.AreEqual(21, await system.OnTrackModel(track => track.FindBlock("10")!.WaitingPassengers));
    }
}
