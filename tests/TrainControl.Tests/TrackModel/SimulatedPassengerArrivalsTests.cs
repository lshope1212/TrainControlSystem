using TrackModel.Core.Services;
using TrainControl.Contracts.Messages;

namespace TrainControl.Tests.TrackModel;

[TestClass]
public class SimulatedPassengerArrivalsTests
{
    private sealed class FixedRandom(int value) : Random
    {
        public override int Next(int minValue, int maxValue) => Math.Clamp(value, minValue, maxValue - 1);
    }

    private static TrackService Create(Random? passengers = null)
    {
        var track = new TrackService();
        CourseTrackLayout.Load(track);
        track.EnableSimulatedPassengerArrivals(passengers ?? new Random(1140));
        track.EnableSimulatedTicketSales(new FixedRandom(3));
        Clock(track, 0);
        return track;
    }

    private static void Clock(TrackService track, int minutes, long timeline = 1) =>
        track.ApplySystemTime(new SystemTimeMessage
        {
            ClockId = "passenger-clock", TimelineVersion = timeline,
            SystemTime = TimeSpan.FromHours(12) + TimeSpan.FromMinutes(minutes)
        });

    [TestMethod]
    public void StartingQueuesVaryAcrossStations_AndStayBetweenZeroAndFifty()
    {
        var track = Create();
        var stations = track.Layout.Blocks.Where(b => b.StationName.Length > 0).ToList();
        Assert.IsTrue(stations.All(b => b.WaitingPassengers is >= 0 and <= 50));
        Assert.IsGreaterThan(1, stations.Select(b => b.WaitingPassengers).Distinct().Count());
        Assert.IsTrue(track.Layout.Blocks.Where(b => b.StationName.Length == 0).All(b => b.WaitingPassengers == 0));
        Assert.IsTrue(track.Layout.Blocks.All(b => b.TicketsSold == 0 && b.StationTicketsPerHour == 0));

        foreach (int endpoint in new[] { 0, 50 })
            Assert.IsTrue(Create(new FixedRandom(endpoint)).Layout.Blocks
                .Where(b => b.StationName.Length > 0).All(b => b.WaitingPassengers == endpoint));
    }

    [TestMethod]
    public void GeneratedPurchasesReplenishQueuesOncePerPhysicalStation_AndDoNotReplayOnPauseOrTimeJump()
    {
        var track = Create(new FixedRandom(0));
        Clock(track, 5);
        foreach (var station in track.TicketLedger.Stations)
        {
            var platforms = track.Layout.Blocks.Where(b => b.LineId == station.LineId
                && b.StationName.Trim() == station.StationId).ToList();
            Assert.AreEqual(15, platforms.Sum(b => b.WaitingPassengers), "Five batches of three, shared across all platforms.");
            Assert.AreEqual(15, platforms.Sum(b => b.TicketsSold));
            Assert.AreEqual(15, track.StationTicketsPerHour(station.LineId, station.StationId));
        }
        int waiting = track.Layout.Blocks.Sum(b => b.WaitingPassengers);
        Clock(track, 5);
        Clock(track, 30, timeline: 2);
        Assert.AreEqual(waiting, track.Layout.Blocks.Sum(b => b.WaitingPassengers));
    }

    [TestMethod]
    public void BoardingConsumesRandomDemand_AndNewArrivalsRemainWaitingAfterADuplicateExchange()
    {
        var track = Create(new FixedRandom(7));
        track.ApplyTrainUpdate(new() { TrainId = "001", CurrentBlockId = "10" });
        var exchange = new PassengerExchangeMessage { TrainId = "001", Boarded = 7 };
        Assert.IsTrue(track.ApplyPassengerExchange(exchange));
        Assert.AreEqual(0, track.FindBlock("10")!.WaitingPassengers);
        Clock(track, 1);
        Assert.IsFalse(track.ApplyPassengerExchange(exchange));
        Assert.AreEqual(3, track.FindBlock("10")!.WaitingPassengers);
        Assert.AreEqual(7, track.FindBlock("10")!.BoardingPassengers);
        Assert.AreEqual(3, track.StationTicketsPerHour("Blue", "Station B"));
    }

    [TestMethod]
    public void ResetRestoresRandomStartingQueues_AndNewLayoutsGetFreshBoundedQueues()
    {
        var track = Create();
        var starting = track.Layout.Blocks.ToDictionary(b => b.Id, b => b.WaitingPassengers);
        Clock(track, 5);
        track.ResetToStartupState();
        Assert.IsTrue(track.Layout.Blocks.All(b => b.WaitingPassengers == starting[b.Id]));
        Assert.IsTrue(track.Layout.Blocks.All(b => b.TicketsSold == 0 && b.BoardingPassengers == 0));
        Clock(track, 5);
        Assert.IsTrue(track.Layout.Blocks.All(b => b.WaitingPassengers == starting[b.Id]));
        Clock(track, 6);
        Assert.AreEqual(starting.Values.Sum() + 3 * track.TicketLedger.Stations.Count,
            track.Layout.Blocks.Sum(b => b.WaitingPassengers));

        BlueLineTrackLayout.Load(track);
        Assert.IsTrue(track.Layout.Blocks.Where(b => b.StationName.Length > 0)
            .All(b => b.WaitingPassengers is >= 0 and <= 50));
    }
}
