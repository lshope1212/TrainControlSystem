using TrackModel.Core.Services;

namespace TrainControl.Tests.TrackModel;

[TestClass]
public class SimulatedTicketSalesTests
{
    private static TrackService Create()
    {
        var track = new TrackService();
        CourseTrackLayout.Load(track);
        track.EnableSimulatedTicketSales(new Random(123));
        return track;
    }

    [TestMethod]
    public void EstimateIsJustAboveWaiting_AndNeverCreatesCustomers()
    {
        var track = Create();
        foreach (var station in track.Layout.Blocks.Where(b => b.StationName.Length > 0))
        {
            Assert.AreEqual(station.InitialWaitingPassengers, station.WaitingPassengers);
            Assert.IsTrue(station.TicketsSold - station.WaitingPassengers is >= 1 and <= 5);
        }
        Assert.IsFalse(track.Layout.Blocks.Any(b => b.IsOccupied));
    }

    [TestMethod]
    public void ClockTicksPauseAndRewindDoNotAccumulateSalesOrWaiting()
    {
        var track = Create();
        int estimate = track.FindBlock("10")!.TicketsSold;
        for (int i = 0; i < 1000; i++) track.SetSystemTime(track.SystemTime + TimeSpan.FromSeconds(1));
        track.SetSystemTime(track.SystemTime);
        track.SetSystemTime(TimeSpan.Zero);
        Assert.AreEqual(24, track.FindBlock("10")!.WaitingPassengers);
        Assert.AreEqual(estimate, track.FindBlock("10")!.TicketsSold);
    }

    [TestMethod]
    public void WaitingChangesKeepTheSameSmallMargin_AndResetRestoresStartupPopulation()
    {
        var track = Create();
        int margin = track.FindBlock("10")!.TicketsSold - track.FindBlock("10")!.WaitingPassengers;
        track.ApplyPassengerDemand(new() { BlockId = "10", WaitingPassengers = 7 });
        Assert.AreEqual(7 + margin, track.FindBlock("10")!.TicketsSold);
        track.RecordStationArrivals("10", 3);
        Assert.AreEqual(10 + margin, track.FindBlock("10")!.TicketsSold);
        track.LoadLayout(track.Layout);
        Assert.AreEqual(24, track.FindBlock("10")!.WaitingPassengers);
        Assert.IsTrue(track.FindBlock("10")!.TicketsSold is >= 25 and <= 29);
    }

    [TestMethod]
    public void PhysicalStationAndLineTotalsSumTheirPlatformEstimates()
    {
        var track = Create();
        var sales = track.CreateTicketSales("Green");
        foreach (var station in sales.Stations)
            Assert.AreEqual(track.Layout.Blocks.Where(b => b.LineId == "Green" && b.StationName.Trim() == station.StationId).Sum(b => b.TicketsSold), station.TicketsPerHour);
        Assert.AreEqual(sales.Stations.Sum(s => s.TicketsPerHour), sales.TicketsPerHour);
    }

    [TestMethod]
    public void LargeWaitingCountCannotOverflowTheEstimate()
    {
        var track = Create();
        track.ApplyPassengerDemand(new() { BlockId = "10", WaitingPassengers = int.MaxValue });
        Assert.AreEqual(int.MaxValue, track.FindBlock("10")!.TicketsSold);
        Assert.AreEqual(int.MaxValue, track.CreateTicketSales("Blue").TicketsPerHour);
    }
}
