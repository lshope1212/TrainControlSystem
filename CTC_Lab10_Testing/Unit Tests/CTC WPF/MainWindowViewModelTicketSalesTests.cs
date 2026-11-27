using CTC.Core.Interfaces;
using CTC.Core.Services;
using CTC.Wpf.ViewModels;
using TrainControl.Contracts.Messages;

namespace CTC.Wpf.Tests;

/// <summary>The Line Summary's per-station ticket sales breakdown.</summary>
[TestClass]
public class MainWindowViewModelTicketSalesTests
{
    private sealed class NullMessageSender : IMessageSender
    {
        public Task SendAsync<TMessage>(TMessage message, CancellationToken cancellationToken = default)
            where TMessage : class => Task.CompletedTask;
    }

    private static TrackLayoutMessage Layout() => new()
    {
        Lines =
        {
            new TrackLineDefinition
            {
                LineId = "GREEN", Name = "Green Line",
                Blocks =
                {
                    new TrackBlockDefinition { BlockId = "G1", BlockNumber = 1, StationName = "Pioneer", ConnectedBlockIds = { "G2" } },
                    new TrackBlockDefinition { BlockId = "G2", BlockNumber = 2, StationName = "Edgebrook", ConnectedBlockIds = { "G1" } },
                },
            },
            new TrackLineDefinition
            {
                LineId = "RED", Name = "Red Line",
                Blocks = { new TrackBlockDefinition { BlockId = "R1", BlockNumber = 1, StationName = "Shadyside" } },
            },
        },
    };

    private static TicketSalesMessage Sales(string lineId, params (string Station, int Tickets)[] stations) => new()
    {
        LineId = lineId,
        TicketsPerHour = stations.Sum(s => s.Tickets),
        Stations = stations.Select(s => new StationTicketSales { StationId = s.Station, StationName = s.Station, TicketsPerHour = s.Tickets }).ToList(),
    };

    private static Dictionary<string, int> Rows(MainWindowViewModel vm) =>
        vm.CurrentLineStationTicketSales.ToDictionary(row => row.StationName, row => row.TicketsPerHour);

    [TestMethod]
    public void Breakdown_ShowsSelectedLinesStations_UpdatesInPlace_AndFollowsLineSelection()
    {
        var service = new CTCService(new NullMessageSender());
        var vm = new MainWindowViewModel(service);
        service.ApplyTrackLayout(Layout());
        vm.SelectedLine = vm.AvailableLines.Single(line => line.LineId == "GREEN");

        CollectionAssert.AreEqual(new[] { "Pioneer", "Edgebrook" }, vm.CurrentLineStationTicketSales.Select(r => r.StationName).ToArray());
        Assert.IsTrue(vm.CurrentLineStationTicketSales.All(r => r.TicketsPerHour == 0));

        var pioneerRow = vm.CurrentLineStationTicketSales[0];
        service.ApplyTicketSales(Sales("GREEN", ("Pioneer", 10), ("Edgebrook", 20)));
        service.ApplyTicketSales(Sales("RED", ("Shadyside", 7)));
        Assert.AreSame(pioneerRow, vm.CurrentLineStationTicketSales[0], "rows update in place");
        Assert.AreEqual(10, Rows(vm)["Pioneer"]);
        Assert.AreEqual(20, Rows(vm)["Edgebrook"]);
        Assert.AreEqual(30, vm.CurrentLineTicketSalesPerHour);

        vm.SelectedLine = vm.AvailableLines.Single(line => line.LineId == "RED");
        CollectionAssert.AreEqual(new[] { "Shadyside" }, vm.CurrentLineStationTicketSales.Select(r => r.StationName).ToArray());
        Assert.AreEqual(7, Rows(vm)["Shadyside"]);
        Assert.AreEqual(7, vm.CurrentLineTicketSalesPerHour);
        StringAssert.Contains(vm.LineSummaryTitle, "Red Line");
    }
}
