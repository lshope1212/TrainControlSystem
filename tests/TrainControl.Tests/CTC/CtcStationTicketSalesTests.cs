using CTC.Core.Services;
using TrainControl.Contracts.Messages;

namespace TrainControl.Tests.CTC;

/// <summary>CTC's per-station hourly ticket sales from the Track Model.</summary>
[TestClass]
public class CtcStationTicketSalesTests
{
    internal static TrackLayoutMessage Layout() => new()
    {
        Lines =
        {
            new TrackLineDefinition
            {
                LineId = "GREEN", Name = "Green Line",
                Blocks =
                {
                    new TrackBlockDefinition { BlockId = "G1", BlockNumber = 1, StationName = "Pioneer", ConnectedBlockIds = { "G2" } },
                    new TrackBlockDefinition { BlockId = "G2", BlockNumber = 2, ConnectedBlockIds = { "G1", "G3" } },
                    new TrackBlockDefinition { BlockId = "G3", BlockNumber = 3, StationName = "Edgebrook", ConnectedBlockIds = { "G2", "G4" } },
                    new TrackBlockDefinition { BlockId = "G4", BlockNumber = 4, StationName = "Pioneer", ConnectedBlockIds = { "G3" } },
                },
            },
            new TrackLineDefinition
            {
                LineId = "RED", Name = "Red Line",
                Blocks = { new TrackBlockDefinition { BlockId = "R1", BlockNumber = 1, StationName = "Shadyside" } },
            },
        },
    };

    internal static TicketSalesMessage Sales(string lineId, params (string Station, int Tickets)[] stations) => new()
    {
        LineId = lineId,
        TicketsPerHour = stations.Sum(s => s.Tickets),
        Stations = stations.Select(s => new StationTicketSales { StationId = s.Station, StationName = s.Station, TicketsPerHour = s.Tickets }).ToList(),
    };

    private static CTCService Service()
    {
        var service = new CTCService(new FakeMessageSender());
        service.ApplyTrackLayout(Layout());
        return service;
    }

    [TestMethod]
    public void Stations_AreListedOncePerPhysicalStation_WithZeroBeforeAnySales()
    {
        var green = Service().State.FindLine("GREEN")!;

        CollectionAssert.AreEqual(new[] { "Pioneer", "Edgebrook" }, green.StationNames.ToArray());
        Assert.AreEqual(0, green.StationTicketSales("Pioneer"));
        Assert.AreEqual(0, green.StationTicketSales("Edgebrook"));
    }

    [TestMethod]
    public void Sales_UpdateTheCorrectLineAndStations_AndReplaceStaleValues()
    {
        var service = Service();
        service.ApplyTicketSales(Sales("GREEN", ("Pioneer", 10), ("Edgebrook", 20)));
        service.ApplyTicketSales(Sales("RED", ("Shadyside", 5)));

        var green = service.State.FindLine("GREEN")!;
        Assert.AreEqual(10, green.StationTicketSales("Pioneer"));
        Assert.AreEqual(20, green.StationTicketSales("Edgebrook"));
        Assert.AreEqual(30, green.TicketSalesPerHour);
        Assert.AreEqual(5, service.State.FindLine("RED")!.StationTicketSales("Shadyside"));

        service.ApplyTicketSales(Sales("GREEN", ("Pioneer", 25), ("Edgebrook", 20)));
        Assert.AreEqual(25, green.StationTicketSales("Pioneer"));
        Assert.AreEqual(45, green.TicketSalesPerHour);

        service.ApplyTicketSales(Sales("GREEN", ("Pioneer", 0), ("Edgebrook", 0))); // expired
        Assert.AreEqual(0, green.StationTicketSales("Pioneer"));
        Assert.AreEqual(0, green.TicketSalesPerHour);
        Assert.AreEqual(5, service.State.FindLine("RED")!.TicketSalesPerHour, "other lines are untouched");
    }

    [TestMethod]
    public void LineLevelMessage_StillSetsTheTotal()
    {
        var service = Service();
        service.ApplyTicketSales(Sales("GREEN", ("Pioneer", 10)));
        service.ApplyTicketSales(new TicketSalesMessage { LineId = "GREEN", TicketsPerHour = 99 });

        var green = service.State.FindLine("GREEN")!;
        Assert.AreEqual(99, green.TicketSalesPerHour);
        Assert.AreEqual(0, green.StationTicketSales("Pioneer"), "a new snapshot replaces stale station values");
    }

    [TestMethod]
    public void InvalidSnapshots_AreRejectedWithoutChangingState_AndUnknownStationsAreIgnored()
    {
        var service = Service();
        service.ApplyTicketSales(Sales("GREEN", ("Pioneer", 10), ("Nowhere", 3)));
        var green = service.State.FindLine("GREEN")!;
        Assert.AreEqual(10, green.StationTicketSales("Pioneer"));
        Assert.IsFalse(green.StationTicketSalesPerHour.ContainsKey("Nowhere"));

        Assert.ThrowsExactly<ArgumentException>(() => service.ApplyTicketSales(Sales("GREEN", ("Pioneer", 1), ("pioneer", 2))));
        Assert.ThrowsExactly<ArgumentException>(() => service.ApplyTicketSales(Sales("GREEN", ("Pioneer", -1))));
        Assert.ThrowsExactly<ArgumentException>(() => service.ApplyTicketSales(new TicketSalesMessage { LineId = "GREEN", TicketsPerHour = -1 }));
        Assert.AreEqual(10, green.StationTicketSales("Pioneer"));
    }

    [TestMethod]
    public void ResetOperations_ClearsStationSales()
    {
        var service = Service();
        service.ApplyTicketSales(Sales("GREEN", ("Pioneer", 10)));
        service.ResetOperations();
        Assert.AreEqual(0, service.State.FindLine("GREEN")!.StationTicketSales("Pioneer"));
    }
}
