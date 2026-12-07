using TrackModel.Core.Services;
using TrainControl.Contracts.Messages;

namespace TrainControl.Tests.TrackModel;

/// <summary>Per-station rolling-hour ticket sales in the Track Model.</summary>
[TestClass]
public class StationTicketSalesTests
{
    private static TrackService Course()
    {
        var track = new TrackService();
        CourseTrackLayout.Load(track);
        return track;
    }

    private static int Station(TicketSalesMessage sales, string name) => sales.Stations.Single(s => s.StationName == name).TicketsPerHour;

    [TestMethod]
    public void Sales_AreAttributedPerStation_AndLineTotalIsTheirSum()
    {
        var track = Course();
        track.RecordStationArrivals("10", 10); // Blue: Station B
        track.RecordStationArrivals("10", 15);
        track.RecordStationArrivals("15", 20); // Blue: Station C
        track.RecordStationArrivals("RED-7", 4);

        var blue = track.CreateTicketSales("Blue");
        Assert.AreEqual(25, Station(blue, "Station B"));
        Assert.AreEqual(20, Station(blue, "Station C"));
        Assert.AreEqual(45, blue.TicketsPerHour);
        Assert.AreEqual(blue.Stations.Sum(s => s.TicketsPerHour), blue.TicketsPerHour);

        var red = track.CreateTicketSales("Red");
        Assert.AreEqual(4, red.TicketsPerHour);
        Assert.AreEqual(4, Station(red, "Shadyside"));
        Assert.IsTrue(red.Stations.Where(s => s.StationName != "Shadyside").All(s => s.TicketsPerHour == 0));
        Assert.AreEqual(0, track.CreateTicketSales("Green").TicketsPerHour);
    }

    [TestMethod]
    public void EveryPhysicalStationAppearsOnce_IncludingZeroSaleStations()
    {
        var track = Course();
        track.RecordStationArrivals("GREEN-39", 3);  // Central, first platform
        track.RecordStationArrivals("GREEN-141", 5); // Central, second platform: same station

        var green = track.CreateTicketSales("Green");
        Assert.HasCount(green.Stations.Select(s => s.StationId).Distinct(StringComparer.OrdinalIgnoreCase).Count(), green.Stations);
        Assert.HasCount(1, green.Stations.Where(s => s.StationName == "Central"));
        Assert.AreEqual(8, Station(green, "Central"));
        Assert.AreEqual(0, Station(green, "Pioneer"));
        Assert.HasCount(8, track.CreateTicketSales("Red").Stations);
    }

    [TestMethod]
    public void Sales_ExpireAfterOneSimulationHour_WithoutChangingCumulativeTickets()
    {
        var track = Course();
        var start = track.SystemTime;
        track.RecordStationArrivals("10", 10);
        track.SetSystemTime(start + TimeSpan.FromMinutes(30));
        track.RecordStationArrivals("15", 20);

        track.SetSystemTime(start + TimeSpan.FromHours(1) - TimeSpan.FromSeconds(1));
        Assert.AreEqual(30, track.CreateTicketSales("Blue").TicketsPerHour);

        track.SetSystemTime(start + TimeSpan.FromHours(1)); // the cutoff itself expires the first sale
        var blue = track.CreateTicketSales("Blue");
        Assert.AreEqual(0, Station(blue, "Station B"));
        Assert.AreEqual(20, Station(blue, "Station C"));

        track.SetSystemTime(start + TimeSpan.FromMinutes(90));
        Assert.IsTrue(track.CreateTicketSales("Blue").Stations.All(s => s.TicketsPerHour == 0));
        Assert.AreEqual(10, track.FindBlock("10")!.TicketsSold);
        Assert.AreEqual(20, track.FindBlock("15")!.TicketsSold);
    }

    [TestMethod]
    public void RewindingTime_NeitherSellsNorExpires_AndReloadingTheLayoutClearsHourlySales()
    {
        var track = Course();
        track.RecordStationArrivals("10", 10);
        // A rewind is a time setting, not elapsed time: the sale neither expires nor is it forgotten.
        track.SetSystemTime(track.SystemTime - TimeSpan.FromMinutes(1));
        Assert.AreEqual(10, track.CreateTicketSales("Blue").TicketsPerHour);
        track.SetSystemTime(track.SystemTime + TimeSpan.FromMinutes(59));
        Assert.AreEqual(10, track.CreateTicketSales("Blue").TicketsPerHour, "59 minutes elapsed since the sale.");
        track.SetSystemTime(track.SystemTime + TimeSpan.FromMinutes(1));
        Assert.AreEqual(0, track.CreateTicketSales("Blue").TicketsPerHour, "An hour elapsed since the sale.");

        track.RecordStationArrivals("10", 7);
        CourseTrackLayout.Load(track);
        Assert.IsTrue(track.CreateTicketSales("Blue").Stations.All(s => s.TicketsPerHour == 0));
    }

    [TestMethod]
    public void BoardingInitialWaitingAndDemandReplacement_SellNoTickets()
    {
        var track = Course();
        Assert.AreEqual(0, track.CreateTicketSales("Blue").TicketsPerHour, "initial waiting passengers are not sales");
        track.ApplyPassengerDemand(new() { BlockId = "10", WaitingPassengers = 50 });
        Assert.AreEqual(0, track.CreateTicketSales("Blue").TicketsPerHour, "demand replacement is not a sale");

        track.RecordStationArrivals("10", 12);
        track.ApplyTrainUpdate(new() { TrainId = "001", CurrentBlockId = "10" });
        track.ApplyPassengerExchange(new() { TrainId = "001", Boarded = 10, Alighted = 1 });
        Assert.AreEqual(12, Station(track.CreateTicketSales("Blue"), "Station B"), "boarding sells no more tickets");
    }
}
