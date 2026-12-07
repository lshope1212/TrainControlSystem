using CTC.Core.Models;
using CTC.Core.Services;
using TrainControl.Contracts.Messages;

namespace TrainControl.Tests.CTC;

/// <summary>
/// CTC's line throughput: the sum of the Track Model's station snapshot, each snapshot replacing the previous one,
/// with stale, repeated and pre-reset snapshots ignored.
/// </summary>
[TestClass]
public class CtcThroughputTests
{
    private const string Run = "run-1";

    /// <summary>Green: Pioneer (blocks G1 and G4) and Edgebrook (G3). Red: Shadyside.</summary>
    private static CTCService Service()
    {
        var service = new CTCService(new FakeMessageSender());
        service.ApplyTrackLayout(CtcStationTicketSalesTests.Layout());
        return service;
    }

    private static TicketSalesMessage Snapshot(string lineId, long sequence, params (string Station, int Tickets)[] stations)
    {
        var message = CtcStationTicketSalesTests.Sales(lineId, stations);
        message.RunId = Run;
        message.Sequence = sequence;
        return message;
    }

    private static CtcLineState Green(CTCService service) => service.State.FindLine("GREEN")!;

    private static CtcLineState Red(CTCService service) => service.State.FindLine("RED")!;

    [TestMethod]
    public void Throughput_IsTheSumOfTheStations()
    {
        var service = Service();
        Assert.IsTrue(service.ApplyTicketSales(Snapshot("GREEN", 1, ("Pioneer", 45), ("Edgebrook", 72))));
        Assert.AreEqual(117, Green(service).TicketSalesPerHour);
        Assert.AreEqual(Green(service).StationNames.Sum(Green(service).StationTicketSales), Green(service).TicketSalesPerHour);
    }

    [TestMethod]
    public void RedAndGreen_AreIndependent()
    {
        var service = Service();
        service.ApplyTicketSales(Snapshot("GREEN", 1, ("Pioneer", 45), ("Edgebrook", 72)));
        service.ApplyTicketSales(Snapshot("RED", 2, ("Shadyside", 24)));
        Assert.AreEqual(117, Green(service).TicketSalesPerHour);
        Assert.AreEqual(24, Red(service).TicketSalesPerHour);

        service.ApplyTicketSales(Snapshot("RED", 3, ("Shadyside", 30)));
        Assert.AreEqual(117, Green(service).TicketSalesPerHour, "A Red snapshot never changes Green.");
        Assert.AreEqual(30, Red(service).TicketSalesPerHour);
    }

    [TestMethod]
    public void Snapshots_ReplaceEachOther_NeverAccumulate()
    {
        var service = Service();
        service.ApplyTicketSales(Snapshot("GREEN", 1, ("Pioneer", 10), ("Edgebrook", 20)));
        Assert.AreEqual(30, Green(service).TicketSalesPerHour);
        service.ApplyTicketSales(Snapshot("GREEN", 2, ("Pioneer", 12), ("Edgebrook", 23)));
        Assert.AreEqual(35, Green(service).TicketSalesPerHour, "35, not 65.");
        Assert.AreEqual(12, Green(service).StationTicketSales("Pioneer"));
    }

    [TestMethod]
    public void Throughput_DecreasesAsSalesExpire()
    {
        var service = Service();
        service.ApplyTicketSales(Snapshot("GREEN", 1, ("Pioneer", 40), ("Edgebrook", 20)));
        service.ApplyTicketSales(Snapshot("GREEN", 2, ("Pioneer", 15), ("Edgebrook", 0)));
        Assert.AreEqual(15, Green(service).TicketSalesPerHour);
        Assert.AreEqual(0, Green(service).StationTicketSales("Edgebrook"));
    }

    [TestMethod]
    public void UnknownStationsAndOtherLinesStations_NeverInflateThroughput()
    {
        var service = Service();
        service.ApplyTicketSales(Snapshot("GREEN", 1, ("Pioneer", 10), ("Nowhere", 500), ("Shadyside", 7)));
        Assert.AreEqual(10, Green(service).TicketSalesPerHour);
        Assert.IsFalse(Green(service).StationTicketSalesPerHour.ContainsKey("Nowhere"));
        Assert.IsFalse(Green(service).StationTicketSalesPerHour.ContainsKey("Shadyside"), "Shadyside is a Red station.");
        Assert.AreEqual(0, Red(service).TicketSalesPerHour);
    }

    [TestMethod]
    public void DuplicateAndInvalidStations_AreRejected_WithoutChangingAnything()
    {
        var service = Service();
        service.ApplyTicketSales(Snapshot("GREEN", 1, ("Pioneer", 10), ("Edgebrook", 5)));

        Assert.ThrowsExactly<ArgumentException>(() => service.ApplyTicketSales(Snapshot("GREEN", 2, ("Pioneer", 1), (" PIONEER ", 2))));
        Assert.ThrowsExactly<ArgumentException>(() => service.ApplyTicketSales(Snapshot("GREEN", 3, ("Pioneer", -1))));
        Assert.ThrowsExactly<ArgumentException>(() => service.ApplyTicketSales(Snapshot("GREEN", 4, ("", 3))));
        var negativeSequence = Snapshot("GREEN", -5, ("Pioneer", 1));
        Assert.ThrowsExactly<ArgumentException>(() => service.ApplyTicketSales(negativeSequence));
        Assert.ThrowsExactly<ArgumentException>(() => service.ApplyTicketSales(Snapshot("BLUE", 5, ("Pioneer", 1))), "unknown line");

        Assert.AreEqual(15, Green(service).TicketSalesPerHour);
        Assert.AreEqual(10, Green(service).StationTicketSales("Pioneer"));
        Assert.AreEqual(1, Green(service).TicketSalesSequence, "A rejected snapshot does not advance the ordering.");
    }

    [TestMethod]
    public void AConflictingIncomingLineTotal_DoesNotOverrideTheStationSum()
    {
        var service = Service();
        var message = Snapshot("GREEN", 1, ("Pioneer", 10), ("Edgebrook", 20));
        message.TicketsPerHour = 999;
        service.ApplyTicketSales(message);
        Assert.AreEqual(30, Green(service).TicketSalesPerHour);
    }

    [TestMethod]
    public void RepeatedAndOlderSnapshots_AreIgnored_AndALostSnapshotDoesNotPreventRecovery()
    {
        var service = Service();
        service.ApplyTicketSales(Snapshot("GREEN", 5, ("Pioneer", 10), ("Edgebrook", 20)));

        Assert.IsFalse(service.ApplyTicketSales(Snapshot("GREEN", 5, ("Pioneer", 10), ("Edgebrook", 20))), "a duplicate");
        Assert.IsFalse(service.ApplyTicketSales(Snapshot("GREEN", 3, ("Pioneer", 1), ("Edgebrook", 1))), "a delayed older snapshot");
        Assert.AreEqual(30, Green(service).TicketSalesPerHour, "Neither added to nor replaced the newer values.");

        // Snapshots 6-8 were lost: the next complete one brings CTC fully up to date.
        Assert.IsTrue(service.ApplyTicketSales(Snapshot("GREEN", 9, ("Pioneer", 4), ("Edgebrook", 6))));
        Assert.AreEqual(10, Green(service).TicketSalesPerHour);
    }

    [TestMethod]
    public void SystemReset_ClearsThroughput_AndThePreviousRunCannotRepopulateIt()
    {
        var service = Service();
        service.ApplyTicketSales(Snapshot("GREEN", 7, ("Pioneer", 10), ("Edgebrook", 20)));
        service.ApplyTicketSales(Snapshot("RED", 8, ("Shadyside", 9)));

        service.ResetOperations();

        foreach (var line in service.State.Lines)
        {
            Assert.AreEqual(0, line.TicketSalesPerHour);
            Assert.IsTrue(line.StationNames.All(station => line.StationTicketSales(station) == 0));
        }

        // The previous run's snapshots, still in flight or re-sent, even with higher sequences.
        Assert.IsFalse(service.ApplyTicketSales(Snapshot("GREEN", 9, ("Pioneer", 11), ("Edgebrook", 21))));
        Assert.IsFalse(service.ApplyTicketSales(Snapshot("RED", 10, ("Shadyside", 9))));
        Assert.AreEqual(0, Green(service).TicketSalesPerHour);
        Assert.AreEqual(0, Red(service).TicketSalesPerHour);

        // The Track Model's new run: its first (zero) snapshot and later sales apply normally.
        var zero = Snapshot("GREEN", 1, ("Pioneer", 0), ("Edgebrook", 0));
        zero.RunId = "run-2";
        Assert.IsTrue(service.ApplyTicketSales(zero));
        var next = Snapshot("GREEN", 2, ("Pioneer", 2), ("Edgebrook", 1));
        next.RunId = "run-2";
        Assert.IsTrue(service.ApplyTicketSales(next));
        Assert.AreEqual(3, Green(service).TicketSalesPerHour);
    }

    [TestMethod]
    public void ANewTrackModelRun_IsAccepted_EvenWithALowerSequence()
    {
        var service = Service();
        service.ApplyTicketSales(Snapshot("GREEN", 900, ("Pioneer", 10)));
        var restarted = Snapshot("GREEN", 1, ("Pioneer", 3));
        restarted.RunId = "track-model-restarted";
        Assert.IsTrue(service.ApplyTicketSales(restarted), "A restarted Track Model (new run) starts its own ordering.");
        Assert.AreEqual(3, Green(service).TicketSalesPerHour);
    }

    [TestMethod]
    public void LineLevelCompatibilityPath_IsSeparateFromStationAggregation()
    {
        var service = Service();
        // A sender without stations and without a run (an older sender, the CTC TestUI): the line total as given.
        Assert.IsTrue(service.ApplyTicketSales(new TicketSalesMessage { LineId = "GREEN", TicketsPerHour = 99 }));
        Assert.AreEqual(99, Green(service).TicketSalesPerHour);

        // A Track Model snapshot of a run is always aggregated from its stations, even an empty one.
        Assert.IsTrue(service.ApplyTicketSales(new TicketSalesMessage { LineId = "GREEN", TicketsPerHour = 99, RunId = Run, Sequence = 1 }));
        Assert.AreEqual(0, Green(service).TicketSalesPerHour);
    }
}
