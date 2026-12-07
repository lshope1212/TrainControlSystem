using TrackModel.Core.Services;
using TrainControl.Contracts.Messages;

namespace TrainControl.Tests.TrackModel;

/// <summary>
/// The Track Model's randomized station ticket sales (<see cref="StationTicketLedger"/> through
/// <see cref="TrackService"/>): one generator per physical station, driven only by elapsed simulation time from
/// the shared clock, with a rolling one-hour history. Deterministic random sources throughout.
/// </summary>
[TestClass]
public class SimulatedTicketSalesTests
{
    private const string ClockId = "shared-clock";
    private static readonly TimeSpan Start = new(12, 0, 0);
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    /// <summary>A random source that always draws the same number (clamped to the requested range).</summary>
    private sealed class FixedRandom(int value) : Random
    {
        public int Draws { get; private set; }

        public override int Next(int minValue, int maxValue)
        {
            Draws++;
            return Math.Clamp(value, minValue, maxValue - 1);
        }
    }

    /// <summary>The course lines (Blue, Red, Green), generation on, and the shared clock's first state (the baseline) at 12:00.</summary>
    private static TrackService Course(Random random, TicketSalesOptions? options = null)
    {
        var track = new TrackService();
        CourseTrackLayout.Load(track);
        track.EnableSimulatedTicketSales(random, options);
        Clock(track, Start);
        return track;
    }

    /// <summary>A shared-clock state, as the Launcher sends it.</summary>
    private static void Clock(TrackService track, TimeSpan time, long timeline = 1, string clockId = ClockId, bool paused = false) =>
        track.ApplySystemTime(new SystemTimeMessage { SystemTime = time, TimelineVersion = timeline, ClockId = clockId, IsPaused = paused, SpeedMultiplier = 10 });

    private static int Total(TrackService track) => track.Layout.Blocks.Select(b => b.LineId).Distinct().Sum(line => track.CreateTicketSales(line).TicketsPerHour);

    private static int Station(TrackService track, string line, string station) => track.CreateTicketSales(line).Stations.Single(s => s.StationName == station).TicketsPerHour;

    private static int PhysicalStations(TrackService track, string line) =>
        track.Layout.Blocks.Where(b => b.LineId == line && b.StationName.Trim().Length > 0).Select(b => b.StationName.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count();

    // 1, 5
    [TestMethod]
    public void EveryPhysicalStationOfEveryLine_SellsTickets_WithNoTrainOnTheTrack()
    {
        var track = Course(new FixedRandom(3));
        Assert.AreEqual(0, Total(track), "A new run starts with no sales.");

        Clock(track, Start + Minute);

        Assert.IsFalse(track.Layout.Blocks.Any(b => b.IsOccupied), "No train runs.");
        foreach (var line in new[] { "Blue", "Red", "Green" })
        {
            var sales = track.CreateTicketSales(line);
            Assert.IsNotEmpty(sales.Stations);
            Assert.IsTrue(sales.Stations.All(s => s.TicketsPerHour == 3), $"Every {line} station sold its batch.");
            Assert.AreEqual(3 * PhysicalStations(track, line), sales.TicketsPerHour);
        }
    }

    // 2
    [TestMethod]
    public void LinesKeepIndependentHistories()
    {
        var track = new TrackService();
        CourseTrackLayout.Load(track);
        track.RecordStationArrivals("RED-7", 4); // Shadyside, Red

        Assert.AreEqual(4, track.CreateTicketSales("Red").TicketsPerHour);
        Assert.AreEqual(0, track.CreateTicketSales("Green").TicketsPerHour);
        Assert.AreEqual(0, track.CreateTicketSales("Blue").TicketsPerHour);

        track.EnableSimulatedTicketSales(new Random(5));
        Clock(track, Start);
        Clock(track, Start + TimeSpan.FromMinutes(30));
        foreach (var sale in track.TicketLedger.History)
        {
            var stations = track.Layout.Blocks.Where(b => b.LineId == sale.LineId).Select(b => b.StationName.Trim());
            Assert.Contains(sale.StationId, stations.ToList(), "A sale belongs to a station of its own line.");
        }

        foreach (var line in new[] { "Blue", "Red", "Green" })
        {
            Assert.AreEqual(track.TicketLedger.History.Where(s => s.LineId == line).Sum(s => s.Count), track.CreateTicketSales(line).TicketsPerHour);
        }
    }

    // 3
    [TestMethod]
    public void GeneratedTickets_RespectTheConfiguredRange()
    {
        var track = Course(new Random(2024));
        var counts = new List<int>();
        for (int minute = 1; minute <= 59; minute++)
        {
            var before = track.TicketLedger.History.Count;
            Clock(track, Start + minute * Minute);
            counts.AddRange(track.TicketLedger.History.Skip(before).Select(s => s.Count));
        }

        int stationIntervals = 59 * track.TicketLedger.Stations.Count;
        Assert.IsTrue(counts.All(c => c is >= 1 and <= 3), "A recorded batch is 1-3 tickets (0 records nothing).");
        CollectionAssert.IsSubsetOf(new[] { 1, 2, 3 }, counts.Distinct().ToArray(), "Every nonzero value of the range occurs.");
        Assert.IsLessThan(stationIntervals, counts.Count, "Some station-intervals sold nothing (the minimum, 0, is drawn).");

        var exact = Course(new Random(1), TicketSalesOptions.Default with { MinTicketsPerInterval = 2, MaxTicketsPerInterval = 2 });
        Clock(exact, Start + 3 * Minute);
        Assert.IsTrue(exact.CreateTicketSales("Green").Stations.All(s => s.TicketsPerHour == 6), "min = max = 2: exactly 2 per interval.");

        Assert.ThrowsExactly<ArgumentException>(() => new TrackService().EnableSimulatedTicketSales(new Random(), TicketSalesOptions.Default with { MinTicketsPerInterval = 4 }));
        Assert.ThrowsExactly<ArgumentException>(() => new TrackService().EnableSimulatedTicketSales(new Random(), TicketSalesOptions.Default with { GenerationInterval = TimeSpan.Zero }));
    }

    // 4
    [TestMethod]
    public void AStationOnSeveralBlocks_HasOneGeneratorAndOneHistory()
    {
        var track = Course(new FixedRandom(3));
        var central = track.Layout.Blocks.Where(b => b.LineId == "Green" && b.StationName.Trim() == "Central").ToList();
        Assert.IsGreaterThan(1, central.Count, "Setup: Central is listed on more than one Green block.");
        Assert.HasCount(1, track.TicketLedger.Stations.Where(s => s.LineId == "Green" && s.StationId == "Central"));

        Clock(track, Start + Minute);

        Assert.AreEqual(3, Station(track, "Green", "Central"), "One batch for the station, not one per block.");
        Assert.HasCount(1, track.CreateTicketSales("Green").Stations.Where(s => s.StationName == "Central"));
        Assert.IsTrue(central.All(b => b.StationTicketsPerHour == 3), "Each platform block shows the station's value.");
        var green = track.CreateTicketSales("Green");
        Assert.HasCount(green.Stations.Select(s => s.StationId).Distinct(StringComparer.OrdinalIgnoreCase).Count(), green.Stations);
        Assert.AreEqual(track.TicketLedger.Stations.Count, track.Layout.Blocks.Select(b => b.LineId).Distinct().Sum(line => PhysicalStations(track, line)));
    }

    // 6
    [TestMethod]
    public void RepeatedClockStates_DoNotDuplicatePurchases()
    {
        var random = new FixedRandom(2);
        var track = Course(random);
        Clock(track, Start + Minute);
        int sold = Total(track), draws = random.Draws;

        for (int i = 0; i < 50; i++) Clock(track, Start + Minute);

        Assert.AreEqual(sold, Total(track));
        Assert.AreEqual(draws, random.Draws, "No batch was drawn for a repeated time.");
        Assert.AreEqual(1, track.TicketLedger.ProcessedIntervals);
    }

    // 7
    [TestMethod]
    public void SkippedClockIntervals_AreEachProcessedOnce()
    {
        var track = Course(new FixedRandom(1));
        int stations = track.TicketLedger.Stations.Count;

        Clock(track, Start + TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(30)); // one state covering 5.5 minutes

        Assert.AreEqual(5, track.TicketLedger.ProcessedIntervals);
        CollectionAssert.AreEqual(Enumerable.Range(1, 5).Select(m => TimeSpan.FromMinutes(m)).ToArray(),
            track.TicketLedger.History.Select(s => s.Elapsed).Distinct().ToArray(), "Each batch carries its own interval's time.");
        Assert.AreEqual(5 * stations, Total(track));

        Clock(track, Start + TimeSpan.FromMinutes(6)); // the half minute carried over completes the 6th interval
        Assert.AreEqual(6, track.TicketLedger.ProcessedIntervals);
        Assert.AreEqual(6 * stations, Total(track));
    }

    // 8
    [TestMethod]
    public void WhilePaused_NothingIsSold_AndNothingExpires()
    {
        var track = Course(new FixedRandom(1));
        Clock(track, Start + TimeSpan.FromMinutes(59));
        int sold = Total(track);
        var history = track.TicketLedger.History.Count;

        // The clock keeps publishing the same paused time for as long as it stays paused.
        for (int i = 0; i < 500; i++) Clock(track, Start + TimeSpan.FromMinutes(59), paused: true);

        Assert.AreEqual(sold, Total(track), "No new sale and no expiry while paused.");
        Assert.AreEqual(history, track.TicketLedger.History.Count);
        Assert.AreEqual(TimeSpan.FromMinutes(59), track.TicketLedger.Elapsed);

        Clock(track, Start + TimeSpan.FromMinutes(61)); // resumed: minutes 60 and 61 sold, minute 1 expired
        Assert.AreEqual(61, track.TicketLedger.ProcessedIntervals);
        Assert.AreEqual(sold + track.TicketLedger.Stations.Count, Total(track));
    }

    // 9
    [TestMethod]
    public void AcceleratedClock_SellsOneBatchPerSimulatedInterval_NotPerClockMessage()
    {
        // 10x: the shared clock advances about 1 s of simulated time per 100 ms tick.
        var fine = Course(new Random(77));
        for (int tick = 1; tick <= 600; tick++) Clock(fine, Start + TimeSpan.FromSeconds(tick));

        // The same ten simulated minutes in three uneven states.
        var coarse = Course(new Random(77));
        Clock(coarse, Start + TimeSpan.FromSeconds(95));
        Clock(coarse, Start + TimeSpan.FromSeconds(431));
        Clock(coarse, Start + TimeSpan.FromMinutes(10));

        Assert.AreEqual(10, fine.TicketLedger.ProcessedIntervals);
        Assert.AreEqual(10, coarse.TicketLedger.ProcessedIntervals);
        CollectionAssert.AreEqual(fine.TicketLedger.History.ToArray(), coarse.TicketLedger.History.ToArray(), "Identical sales, however the time arrived.");
    }

    // 10
    [TestMethod]
    public void SalesOlderThanOneSimulationHour_Expire_AndThroughputCanDecrease()
    {
        var track = Course(new FixedRandom(1));
        int stations = track.TicketLedger.Stations.Count;
        Clock(track, Start + TimeSpan.FromMinutes(60));
        Assert.AreEqual(60 * stations, Total(track), "A full hour: 60 batches.");

        track.EnableSimulatedTicketSales(new FixedRandom(0)); // stations stop selling; old sales keep expiring
        Clock(track, Start + TimeSpan.FromMinutes(90));
        Assert.AreEqual(30 * stations, Total(track), "Minutes 1-30 left the window.");
        Clock(track, Start + TimeSpan.FromMinutes(150));
        Assert.AreEqual(0, Total(track));
        Assert.IsEmpty(track.TicketLedger.History, "Expired sales are removed, not kept.");
    }

    // 11
    [TestMethod]
    public void RollingWindow_IsNowMinusOneHourExclusive_ThroughNowInclusive()
    {
        var track = new TrackService();
        CourseTrackLayout.Load(track);
        Clock(track, Start);
        Clock(track, Start + TimeSpan.FromMinutes(10));
        track.RecordStationArrivals("10", 5); // Station B, at elapsed 10:00

        Assert.AreEqual(5, Station(track, "Blue", "Station B"), "A sale at 'now' is inside.");
        Clock(track, Start + TimeSpan.FromMinutes(70) - TimeSpan.FromTicks(1));
        Assert.AreEqual(5, Station(track, "Blue", "Station B"), "Just under an hour old: inside.");
        Clock(track, Start + TimeSpan.FromMinutes(70));
        Assert.AreEqual(0, Station(track, "Blue", "Station B"), "Exactly an hour old: outside.");
    }

    // 12
    [TestMethod]
    public void MidnightRollover_IsElapsedTime_NotARewind()
    {
        var track = new TrackService();
        CourseTrackLayout.Load(track);
        track.EnableSimulatedTicketSales(new FixedRandom(1));
        int stations = track.TicketLedger.Stations.Count;

        // A TestUI clock may roll over to 00:00 (the shared clock stops at 23:59:59).
        track.SetSystemTime(new TimeSpan(23, 59, 30));
        track.SetSystemTime(new TimeSpan(0, 0, 30));
        Assert.AreEqual(TimeSpan.FromMinutes(1), track.TicketLedger.Elapsed);
        Assert.AreEqual(stations, Total(track), "One interval across midnight.");

        // ... or count on past 24:00, as the Track Model TestUI's step does.
        track.SetSystemTime(new TimeSpan(23, 59, 30));
        track.SetSystemTime(TimeSpan.FromDays(1) + TimeSpan.FromSeconds(30));
        Assert.AreEqual(2, track.TicketLedger.ProcessedIntervals, "23:59:30 after 00:00:30 is a rewind (no time); then one more minute.");
        Assert.AreEqual(2 * stations, Total(track));
    }

    // 13
    [TestMethod]
    public void ClockConfigurationChanges_CreateNoPurchases_AndExpireNothing()
    {
        var track = Course(new FixedRandom(1));
        Clock(track, Start + TimeSpan.FromMinutes(10));
        int sold = Total(track);
        var history = track.TicketLedger.History.ToArray();

        Clock(track, new TimeSpan(17, 0, 0), timeline: 2);          // Set Time / start time configured: 5 h forward
        Clock(track, new TimeSpan(6, 0, 0), timeline: 3);           // set backwards
        Clock(track, new TimeSpan(5, 59, 0), timeline: 3);          // backwards within one timeline
        Clock(track, new TimeSpan(9, 0, 0), timeline: 3, clockId: "restarted-launcher");
        track.SetSystemTime(new TimeSpan(20, 0, 0));                // a TestUI typing a time far ahead

        Assert.AreEqual(TimeSpan.FromMinutes(10), track.TicketLedger.Elapsed, "None of these is elapsed simulation time.");
        Assert.AreEqual(sold, Total(track));
        CollectionAssert.AreEqual(history, track.TicketLedger.History.ToArray());

        // Running continues from the latest baseline: exactly the time that passes from there.
        track.SetSystemTime(new TimeSpan(20, 2, 0));
        Assert.AreEqual(12, track.TicketLedger.ProcessedIntervals);
    }

    // 14
    [TestMethod]
    public void Reset_ClearsAllSalesAndGenerationState_AndStartsANewRun()
    {
        var track = Course(new FixedRandom(2));
        track.RecordStationArrivals("10", 4);
        Clock(track, Start + TimeSpan.FromMinutes(42) + TimeSpan.FromSeconds(30));
        string run = track.TicketSalesRunId;
        Assert.AreNotEqual(0, Total(track));

        track.ResetToStartupState();

        Assert.AreEqual(0, Total(track));
        Assert.IsEmpty(track.TicketLedger.History);
        Assert.AreEqual(TimeSpan.Zero, track.TicketLedger.Elapsed);
        Assert.AreEqual(0, track.TicketLedger.ProcessedIntervals);
        Assert.IsTrue(track.Layout.Blocks.All(b => b.StationTicketsPerHour == 0));
        Assert.AreNotEqual(run, track.TicketSalesRunId);
        Assert.AreEqual(track.TicketSalesRunId, track.CreateTicketSales("Red").RunId);
        Assert.IsTrue(track.TicketLedger.IsGenerating, "Stations keep selling in the new run.");

        // The clock stays paused through the reset; then it returns to its start time (a new timeline).
        Clock(track, Start + TimeSpan.FromMinutes(42) + TimeSpan.FromSeconds(30), paused: true);
        Clock(track, new TimeSpan(8, 0, 0), timeline: 2, paused: true);
        Assert.AreEqual(0, Total(track), "No sales were carried over or generated for the jump.");
        Clock(track, new TimeSpan(8, 1, 0), timeline: 2);
        Assert.AreEqual(1, track.TicketLedger.ProcessedIntervals, "Generation starts afresh from the new run's first minute.");
        Assert.AreEqual(2 * track.TicketLedger.Stations.Count, Total(track));
    }

    // 15
    [TestMethod]
    public void BoardingAlightingAndDemand_NeitherSellNorUnsellTickets_AndGenerationLeavesWaitingAlone()
    {
        var track = Course(new FixedRandom(3));
        var waiting = track.Layout.Blocks.ToDictionary(b => b.Id, b => b.WaitingPassengers);
        Clock(track, Start + TimeSpan.FromMinutes(5));
        Assert.IsTrue(track.Layout.Blocks.All(b => b.WaitingPassengers == waiting[b.Id]), "Ticket purchases are not added to (or taken from) the waiting population.");
        int stationB = Station(track, "Blue", "Station B");
        var history = track.TicketLedger.History.ToArray();

        track.ApplyTrainUpdate(new() { TrainId = "001", CurrentBlockId = "10" });
        track.ApplyTrainUpdate(new() { TrainId = "001", CurrentBlockId = "10", BoardingPassengers = 5, DisembarkingPassengers = 2, ExchangeId = "x1" });
        track.ApplyPassengerDemand(new() { BlockId = "10", WaitingPassengers = 80 });

        Assert.AreEqual(stationB, Station(track, "Blue", "Station B"));
        CollectionAssert.AreEqual(history, track.TicketLedger.History.ToArray(), "Historical sales never change with boarding.");
        Assert.AreEqual(0, track.FindBlock("10")!.TicketsSold, "No arrival was recorded at the block.");
    }

    [TestMethod]
    public void History_StaysBoundedToOneWindow_OverALongRun()
    {
        var track = Course(new FixedRandom(1));
        for (int minute = 1; minute <= 10 * 60; minute++) Clock(track, Start + minute * Minute);

        Assert.HasCount(60 * track.TicketLedger.Stations.Count, track.TicketLedger.History, "Only the last hour is kept.");
        Assert.AreEqual(60 * track.TicketLedger.Stations.Count, Total(track), "Hourly, not cumulative.");
    }

    [TestMethod]
    public void ClockTicks_NotifyListenersOnlyWhenSalesChange()
    {
        var track = Course(new FixedRandom(1));
        int changes = 0, times = 0;
        track.StateChanged += (_, _) => changes++;
        track.SystemTimeChanged += (_, _) => times++;

        for (int tick = 1; tick <= 120; tick++) Clock(track, Start + TimeSpan.FromSeconds(tick)); // 2 minutes at 1 s per tick

        Assert.AreEqual(120, times, "Every new time is reported (the Track Model window shows it).");
        Assert.AreEqual(2, changes, "A full snapshot only when a minute's sales were recorded, not ten times a second.");
    }

    [TestMethod]
    public void Snapshot_IsComplete_ZeroStationsIncluded_AndStampedWithRunAndIncreasingSequence()
    {
        var track = new TrackService();
        CourseTrackLayout.Load(track);
        track.RecordStationArrivals("RED-7", 2);

        var first = track.CreateTicketSales("Red");
        var second = track.CreateTicketSales("Red");

        Assert.AreEqual("Red", first.LineId);
        Assert.HasCount(PhysicalStations(track, "Red"), first.Stations);
        Assert.IsTrue(first.Stations.All(s => s.StationId == s.StationName && s.StationId == s.StationId.Trim() && s.StationId.Length > 0));
        Assert.AreEqual(2, first.Stations.Single(s => s.StationId == "Shadyside").TicketsPerHour);
        Assert.IsTrue(first.Stations.Where(s => s.StationId != "Shadyside").All(s => s.TicketsPerHour == 0), "Zero-sale stations are listed.");
        Assert.AreEqual(first.Stations.Sum(s => s.TicketsPerHour), first.TicketsPerHour);
        Assert.AreEqual(track.TicketSalesRunId, first.RunId);
        Assert.AreEqual(first.RunId, second.RunId);
        Assert.IsGreaterThan(first.Sequence, second.Sequence);
    }
}
