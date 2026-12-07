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

    private static TicketSalesMessage Snapshot(string lineId, long sequence, params (string Station, int Tickets)[] stations)
    {
        var message = Sales(lineId, stations);
        message.RunId = "run";
        message.Sequence = sequence;
        return message;
    }

    private static (CTCService Service, MainWindowViewModel ViewModel) Create(string selectedLineId = "GREEN")
    {
        var service = new CTCService(new NullMessageSender());
        var vm = new MainWindowViewModel(service);
        service.ApplyTrackLayout(Layout());
        vm.SelectedLine = vm.AvailableLines.Single(line => line.LineId == selectedLineId);
        return (service, vm);
    }

    [TestMethod]
    public void DisplayedThroughput_EqualsTheSumOfTheDisplayedStations_AndNotifiesBindings()
    {
        var (service, vm) = Create();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        var rowChanges = 0;
        foreach (var row in vm.CurrentLineStationTicketSales) row.PropertyChanged += (_, _) => rowChanges++;

        var conflicting = Snapshot("GREEN", 1, ("Pioneer", 45), ("Edgebrook", 72));
        conflicting.TicketsPerHour = 1; // the sender's total is not what CTC shows
        service.ApplyTicketSales(conflicting);

        Assert.AreEqual(117, vm.CurrentLineTicketSalesPerHour);
        Assert.AreEqual(vm.CurrentLineStationTicketSales.Sum(r => r.TicketsPerHour), vm.CurrentLineTicketSalesPerHour);
        Assert.Contains(nameof(MainWindowViewModel.CurrentLineTicketSalesPerHour), changed);
        Assert.AreEqual(2, rowChanges, "Both station rows raised a change for their new value.");

        service.ApplyTicketSales(Snapshot("GREEN", 2, ("Pioneer", 0), ("Edgebrook", 5))); // expiry lowers it
        Assert.AreEqual(5, vm.CurrentLineTicketSalesPerHour);
        Assert.AreEqual(0, Rows(vm)["Pioneer"], "A zero-sale station stays listed.");
    }

    [TestMethod]
    public void TheUnselectedLine_KeepsUpdating_AndSelectingItShowsItsLatestValues()
    {
        var (service, vm) = Create("GREEN");
        service.ApplyTicketSales(Snapshot("GREEN", 1, ("Pioneer", 10), ("Edgebrook", 20)));
        service.ApplyTicketSales(Snapshot("RED", 2, ("Shadyside", 3)));
        service.ApplyTicketSales(Snapshot("RED", 3, ("Shadyside", 8)));
        Assert.AreEqual(30, vm.CurrentLineTicketSalesPerHour, "Red snapshots never show on Green.");

        vm.SelectedLine = vm.AvailableLines.Single(line => line.LineId == "RED");
        Assert.AreEqual(8, vm.CurrentLineTicketSalesPerHour);
        Assert.AreEqual(8, Rows(vm)["Shadyside"]);

        service.ApplyTicketSales(Snapshot("GREEN", 4, ("Pioneer", 11), ("Edgebrook", 20)));
        vm.SelectedLine = vm.AvailableLines.Single(line => line.LineId == "GREEN");
        Assert.AreEqual(31, vm.CurrentLineTicketSalesPerHour);
    }

    [TestMethod]
    public void TheRedGreenOverview_ShowsTheOperationalLinesThroughput_NeverACombinedTotal()
    {
        var (service, vm) = Create("GREEN");
        service.ApplyTicketSales(Snapshot("GREEN", 1, ("Pioneer", 10), ("Edgebrook", 20)));
        service.ApplyTicketSales(Snapshot("RED", 2, ("Shadyside", 7)));

        vm.IsRedGreenOverview = true;

        Assert.AreEqual(30, vm.CurrentLineTicketSalesPerHour, "Green's own throughput, not 37.");
        CollectionAssert.AreEqual(new[] { "Pioneer", "Edgebrook" }, vm.CurrentLineStationTicketSales.Select(r => r.StationName).ToArray());
    }

    [TestMethod]
    public void SystemReset_ClearsTheDisplayedThroughputAndStations()
    {
        var (service, vm) = Create("GREEN");
        service.ApplyTicketSales(Snapshot("GREEN", 1, ("Pioneer", 10), ("Edgebrook", 20)));

        service.ResetOperations();

        Assert.AreEqual(0, vm.CurrentLineTicketSalesPerHour);
        CollectionAssert.AreEqual(new[] { "Pioneer", "Edgebrook" }, vm.CurrentLineStationTicketSales.Select(r => r.StationName).ToArray(), "The stations stay listed.");
        Assert.IsTrue(vm.CurrentLineStationTicketSales.All(r => r.TicketsPerHour == 0));
    }
}
