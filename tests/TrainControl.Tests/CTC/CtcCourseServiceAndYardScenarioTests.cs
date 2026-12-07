using CTC.Core.Dispatching;
using CTC.Core.Models;
using CTC.Core.Scheduling;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace TrainControl.Tests.CTC;

/// <summary>
/// Reproducible scenarios on the real Red and Green topology, with CTC and the Track Model working together
/// (<see cref="CourseLoop"/>): trains stop only at their explicit destinations, pass every other station, return
/// to their own line's nearest yard exit after the final dwell, and disappear from active service only when the
/// Track Model retires them past the yard boundary. Scenario letters follow the WP3 validation plan.
/// </summary>
[TestClass]
public sealed class CtcCourseServiceAndYardScenarioTests
{
    private static List<CtcStateChangedEventArgs> Record(CourseLoop loop)
    {
        var events = new List<CtcStateChangedEventArgs>();
        loop.Ctc.StateChanged += (_, e) => events.Add(e);
        return events;
    }

    private static ScheduledTrain GreenSchedule(CourseLoop loop, string trainId, string departure, params (string Block, string Time, string? Dwell)[] stops)
    {
        var template = ScheduleTemplateFactory.Create(loop.Ctc.State.FindLine("Green")!, [trainId]);
        template.Rows.Single(row => row.BlockId == "GREEN-63").SetTrainTime(0, departure);
        foreach (var (block, time, dwell) in stops)
        {
            var row = template.Rows.Single(r => r.BlockId == block);
            row.SetTrainTime(0, time);
            if (dwell is not null)
            {
                row.TrainDwellTimes[0] = dwell;
            }
        }

        var result = ScheduleTemplateConverter.Convert(template);
        Assert.IsTrue(result.IsSuccess, result.ErrorMessage);
        return result.Trains.Single();
    }

    private static async Task ManualDispatchAsync(CourseLoop loop, string trainId, string lineId, string start, string destination)
    {
        loop.Ctc.SetOperatingMode(CtcOperatingMode.Manual);
        await loop.Ctc.DispatchTrainManuallyAsync(new ManualDispatchRequest(trainId, lineId, start, destination, loop.Now + TimeSpan.FromHours(1)));
        await loop.PumpAsync();
        Assert.IsTrue(loop.Ctc.State.FindDispatchedTrain(trainId)!.CurrentBlockOccupancyObserved, "Setup: the train is placed and detected.");
    }

    /// <summary>Ticks the clock until <paramref name="done"/> holds (bounded).</summary>
    private static async Task TickUntilAsync(CourseLoop loop, Func<bool> done, int maxSeconds = 120)
    {
        for (int s = 0; s < maxSeconds && !done(); s++)
        {
            await loop.TickAsync(1);
        }

        Assert.IsTrue(done(), "Condition not reached in time.");
    }

    /// <summary>Drives the train through its yard return past the yard boundary until the Track Model retires it.</summary>
    private static async Task DriveIntoTheYardAsync(CourseLoop loop, string trainId)
    {
        var tracked = loop.Tracked(trainId);
        Assert.IsTrue(tracked.RetireAtRouteEnd, "The Track Model knows this route is a yard return.");
        int exitIndex = tracked.PlannedRoute.Count - 1;
        double boundary = loop.EntryOf(trainId, exitIndex) + loop.Track.FindBlock(tracked.PlannedRoute[exitIndex])!.LengthMeters;
        await loop.DriveToAsync(trainId, boundary + CourseLoop.TrainLength + 5);
        await loop.PumpAsync();
    }

    private static void AssertRetiredCleanly(CourseLoop loop, string trainId, string lineId, string yardBlock, List<CtcStateChangedEventArgs> events)
    {
        Assert.IsNull(loop.Ctc.State.FindDispatchedTrain(trainId), "Removed from the active Dispatched Trains.");
        var record = loop.Ctc.State.RetiredTrains.Single(r => r.TrainId == trainId);
        Assert.AreEqual(yardBlock, record.YardBlockId);
        Assert.AreEqual(lineId, record.LineId);
        Assert.IsTrue(events.Any(e => e.Kind == CtcStateChangeKind.TrainRetired && e.TrainId == trainId && e.Message!.Contains($"retired to the {lineId} Line yard")));
        Assert.IsNull(loop.Track.FindTrackedTrain(trainId), "The Track Model no longer tracks it.");
        Assert.IsFalse(loop.Track.Layout.Blocks.Any(b => b.TrainId == trainId), "No footprint left behind.");
        Assert.IsEmpty(loop.Ctc.State.RetiredTrainCancellations, "Its requests were cancelled at the Track Controller.");
        var cancelled = loop.Sent.OfType<MovementSuggestionMessage>().Where(m => !m.IsActive && m.TrainId == trainId).Select(m => m.RequestId).ToHashSet();
        var lastActive = loop.Sent.OfType<MovementSuggestionMessage>().Last(m => m.IsActive && m.TrainId == trainId);
        Assert.Contains(lastActive.RequestId, cancelled, "Its last movement request is withdrawn.");
    }

    // ---- Scenario A: one scheduled destination ----

    [TestMethod]
    public async Task ScenarioA_ScheduledGreenTrain_StopsOnlyAtItsDestination_ThenReturnsToTheYardAndRetires()
    {
        var loop = new CourseLoop();
        var events = Record(loop);
        loop.Ctc.QueueSchedule([GreenSchedule(loop, "001", "12:00:10", ("GREEN-48", "13:30:00", null))]);
        await loop.TickAsync(15);

        // One explicit stop: Inglewood (48), at the end of the route. Every other station is untimed.
        var dispatch = loop.Dispatches.Single();
        var stop = dispatch.ServiceStops.Single();
        Assert.AreEqual("GREEN-48", stop.BlockId);
        Assert.AreEqual(dispatch.RouteBlockIds.Count - 1, stop.RouteIndex);
        Assert.AreEqual(45.0, stop.DwellSeconds, "The default station dwell for an explicit station destination.");

        await loop.DriveToBlockAsync("001", "GREEN-48");
        var train = loop.Ctc.State.FindDispatchedTrain("001")!;
        Assert.AreEqual(TrainMovementPhase.Dwelling, train.Phase);

        // Every station passed on the way was announced as pass-through; only Inglewood at 48 is a stop.
        var beacons = loop.Beacons.Where(b => b.TrainId == "001").ToList();
        Assert.IsGreaterThan(8, beacons.Count, "The route passes many stations.");
        Assert.IsTrue(beacons.SkipLast(1).All(b => !b.IsServiceStop), "No intermediate station stop: " + string.Join(", ", beacons.Where(b => b.IsServiceStop).Select(b => b.StationName)));
        Assert.AreEqual("Inglewood", beacons[^1].StationName);
        Assert.IsTrue(beacons[^1].IsServiceStop);
        Assert.IsTrue(beacons.Any(b => b.StationName == "Inglewood" && !b.IsServiceStop), "Inglewood at 132 (same name, other block) was passed through.");

        await TickUntilAsync(loop, () => train.Purpose == TrainMovementPurpose.ReturnToYard, 60);
        Assert.AreEqual("GREEN-57", train.YardExitBlockId, "Green's yard exit, not its yard entry (GREEN-63).");
        var yardUpdate = loop.RouteUpdates.Last();
        Assert.IsTrue(yardUpdate.RetireAtRouteEnd);
        Assert.IsEmpty(yardUpdate.ServiceStops);
        Assert.AreEqual("GREEN-57", yardUpdate.RouteBlockIds[^1]);
        Assert.IsTrue(loop.Delivered.Any(s => s.RequestId == yardUpdate.RequestId && s.Stage == TrainDispatchStage.RouteUpdated));

        await DriveIntoTheYardAsync(loop, "001");

        var returnBeacons = loop.Beacons.Where(b => b.TrainId == "001").Skip(beacons.Count).ToList();
        Assert.IsTrue(returnBeacons.Any(b => b.StationName == "Overbrook"), "It passed Overbrook (57) on the way into the yard.");
        Assert.IsTrue(returnBeacons.All(b => !b.IsServiceStop), "No passenger stop on the yard return.");
        AssertRetiredCleanly(loop, "001", "Green", "GREEN-57", events);
        Assert.IsTrue(loop.Ctc.State.FindLine("Green")!.Blocks.All(b => b.Occupancy == OccupancyState.Clear), "CTC sees the whole line clear again.");
    }

    // ---- Scenario B: several scheduled destinations ----

    [TestMethod]
    public async Task ScenarioB_MultipleScheduledDestinations_OnlyThoseStop_AndTheYardReturnFollowsTheLast()
    {
        var loop = new CourseLoop();
        var events = Record(loop);
        loop.Ctc.QueueSchedule([GreenSchedule(loop, "001", "12:00:10",
            ("GREEN-65", "12:05:00", null),
            ("GREEN-88", "12:20:00", "20"),
            ("GREEN-141", "13:00:00", "0"))]);
        await loop.TickAsync(15);

        var stops = loop.Dispatches.Single().ServiceStops;
        CollectionAssert.AreEqual(new[] { "GREEN-65", "GREEN-88", "GREEN-141" }, stops.Select(s => s.BlockId).ToArray());
        CollectionAssert.AreEqual(new[] { 45.0, 20.0, 0.0 }, stops.Select(s => s.DwellSeconds).ToArray(), "Default, custom and zero dwell are all carried as explicit stops.");

        var train = loop.Ctc.State.FindDispatchedTrain("001")!;
        await loop.DriveToBlockAsync("001", "GREEN-65");
        await TickUntilAsync(loop, () => train.Phase == TrainMovementPhase.EnRoute && train.TargetBlockId == "GREEN-88", 60);
        await loop.DriveToBlockAsync("001", "GREEN-88");
        Assert.AreEqual(TrainMovementPurpose.Service, train.Purpose, "Not returning after an intermediate destination.");
        await TickUntilAsync(loop, () => train.TargetBlockId == "GREEN-141", 40);
        await loop.DriveToBlockAsync("001", "GREEN-141");

        var beacons = loop.Beacons.Where(b => b.TrainId == "001").ToList();
        CollectionAssert.AreEqual(new[] { "Glenbury", "Poplar", "Central" }, beacons.Where(b => b.IsServiceStop).Select(b => b.StationName).ToArray());
        Assert.IsTrue(beacons.Any(b => b.StationName == "Dormont" && !b.IsServiceStop));
        Assert.IsTrue(beacons.Any(b => b.StationName == "Castle Shannon" && !b.IsServiceStop));
        Assert.IsTrue(beacons.Count(b => b.StationName == "Mt Lebanon" && !b.IsServiceStop) >= 2, "Mt Lebanon (77) is passed on both visits of N.");

        // Zero final dwell: the yard return starts on the next time update.
        await loop.TickAsync(1);
        Assert.AreEqual(TrainMovementPurpose.ReturnToYard, train.Purpose,
            $"phase {train.Phase}, block {train.CurrentBlockId}, stops {string.Join(",", train.Stops.Select(x => x.BlockId))}, wait '{train.YardReturnWaitReason}', tracking {train.LocationTracking.State}: {train.LocationTracking.Explanation}; last: {string.Join(" | ", events.TakeLast(6).Select(e => e.Message))}");
        await DriveIntoTheYardAsync(loop, "001");
        AssertRetiredCleanly(loop, "001", "Green", "GREEN-57", events);
    }

    // ---- Scenario C: manual dispatch ----

    [TestMethod]
    public async Task ScenarioC_ManualDispatch_PassesIntermediateStations_StopsAtTheDestination_ReturnsAndRetires()
    {
        var loop = new CourseLoop();
        var events = Record(loop);
        await ManualDispatchAsync(loop, "001", "Green", "GREEN-63", "GREEN-73");

        var stop = loop.Dispatches.Single().ServiceStops.Single();
        Assert.AreEqual("GREEN-73", stop.BlockId);

        await loop.DriveToBlockAsync("001", "GREEN-73");
        var train = loop.Ctc.State.FindDispatchedTrain("001")!;
        Assert.AreEqual(TrainMovementPhase.Dwelling, train.Phase);
        var beacons = loop.Beacons.Where(b => b.TrainId == "001").ToList();
        Assert.IsFalse(beacons.Single(b => b.StationName == "Glenbury").IsServiceStop);
        Assert.IsTrue(beacons.Single(b => b.StationName == "Dormont").IsServiceStop);

        await TickUntilAsync(loop, () => train.Purpose == TrainMovementPurpose.ReturnToYard, 60);
        await DriveIntoTheYardAsync(loop, "001");
        AssertRetiredCleanly(loop, "001", "Green", "GREEN-57", events);
    }

    // ---- Scenario D: the dispatcher overrides the yard return ----

    [TestMethod]
    public async Task ScenarioD_NewDestinationDuringTheYardReturn_ResumesService_ThenReturnsAgain()
    {
        var loop = new CourseLoop();
        var events = Record(loop);
        await ManualDispatchAsync(loop, "001", "Green", "GREEN-63", "GREEN-48");
        await loop.DriveToBlockAsync("001", "GREEN-48");
        var train = loop.Ctc.State.FindDispatchedTrain("001")!;
        await TickUntilAsync(loop, () => train.Purpose == TrainMovementPurpose.ReturnToYard, 60);
        await loop.DriveToBlockAsync("001", "GREEN-52");

        await loop.Ctc.UpdateMovementPlanStopAsync("001", 0, "GREEN-65", loop.Now + TimeSpan.FromMinutes(10), TimeSpan.FromSeconds(30));
        await loop.PumpAsync();

        Assert.AreEqual(TrainMovementPurpose.Service, train.Purpose);
        var update = loop.RouteUpdates.Last();
        Assert.IsFalse(update.RetireAtRouteEnd, "The yard return is cancelled at the Track Model too.");
        Assert.AreEqual("GREEN-65", update.ServiceStops.Single().BlockId);
        Assert.IsFalse(loop.Tracked("001").RetireAtRouteEnd);

        // It runs through the yard exit (Overbrook, 57) as an ordinary pass-through station and on to Glenbury.
        await loop.DriveToBlockAsync("001", "GREEN-65");
        Assert.IsNotNull(loop.Ctc.State.FindDispatchedTrain("001"), "Not retired at the yard exit it passed.");
        Assert.AreEqual(TrainMovementPhase.Dwelling, train.Phase);
        var recent = loop.Beacons.Where(b => b.TrainId == "001").TakeLast(2).ToList();
        Assert.IsFalse(recent[0].IsServiceStop, "Overbrook passed through.");
        Assert.AreEqual("Glenbury", recent[1].StationName);
        Assert.IsTrue(recent[1].IsServiceStop);

        await TickUntilAsync(loop, () => train.Purpose == TrainMovementPurpose.ReturnToYard, 60);
        await DriveIntoTheYardAsync(loop, "001");
        AssertRetiredCleanly(loop, "001", "Green", "GREEN-57", events);
    }

    // ---- Scenario E: simultaneous trains on Red and Green ----

    [TestMethod]
    public async Task ScenarioE_RedAndGreenTrains_RetireIndependently_EachIntoItsOwnLinesYard()
    {
        var loop = new CourseLoop();
        var events = Record(loop);
        await ManualDispatchAsync(loop, "001", "Green", "GREEN-63", "GREEN-65");
        await ManualDispatchAsync(loop, "003", "Red", "RED-9", "RED-7");
        var green = loop.Ctc.State.FindDispatchedTrain("001")!;
        var red = loop.Ctc.State.FindDispatchedTrain("003")!;

        await loop.DriveToBlockAsync("001", "GREEN-65");
        await loop.DriveToBlockAsync("003", "RED-7");
        await TickUntilAsync(loop, () => green.Purpose == TrainMovementPurpose.ReturnToYard && red.Purpose == TrainMovementPurpose.ReturnToYard, 60);

        Assert.AreEqual("GREEN-57", green.YardExitBlockId);
        Assert.AreEqual("RED-9", red.YardExitBlockId);
        Assert.IsTrue(green.ActiveRouteBlockIds.All(id => id.StartsWith("GREEN-", StringComparison.Ordinal)), "Never routed onto the Red Line.");
        Assert.IsTrue(red.ActiveRouteBlockIds.All(id => id.StartsWith("RED-", StringComparison.Ordinal)), "Never routed onto the Green Line.");

        await DriveIntoTheYardAsync(loop, "003");
        AssertRetiredCleanly(loop, "003", "Red", "RED-9", events);

        // The Green train is untouched by the Red retirement.
        Assert.AreSame(green, loop.Ctc.State.FindDispatchedTrain("001"));
        Assert.AreEqual(TrainMovementPurpose.ReturnToYard, green.Purpose);
        Assert.IsNotNull(green.MovementRequest);
        Assert.IsTrue(loop.Track.Layout.Blocks.Any(b => b.TrainId == "001"));

        await DriveIntoTheYardAsync(loop, "001");
        AssertRetiredCleanly(loop, "001", "Green", "GREEN-57", events);
        Assert.HasCount(2, loop.Ctc.State.RetiredTrains);
    }

    // ---- Ticket sales belong to stations, not trains ----

    [TestMethod]
    public async Task TicketSales_KeepAccumulatingWhileTrainsRun_AndARetirementLeavesThemUntouched()
    {
        var loop = new CourseLoop();
        var events = Record(loop);
        loop.Track.EnableSimulatedTicketSales(new Random(31));
        var minute = 0;
        void ClockMinutes(int minutes)
        {
            // The Track Model follows the shared clock's elapsed simulation time; CTC receives its complete snapshots.
            for (int i = 0; i < minutes; i++)
            {
                minute++;
                loop.Track.ApplySystemTime(new SystemTimeMessage { SystemTime = new TimeSpan(12, minute, 0), ClockId = "clock", TimelineVersion = 1 });
            }

            foreach (var line in new[] { "Red", "Green", "Blue" }) loop.Ctc.ApplyTicketSales(loop.Track.CreateTicketSales(line));
        }

        loop.Track.ApplySystemTime(new SystemTimeMessage { SystemTime = new TimeSpan(12, 0, 0), ClockId = "clock", TimelineVersion = 1 });
        ClockMinutes(10);
        int redBefore = loop.Ctc.State.FindLine("Red")!.TicketSalesPerHour;
        Assert.IsGreaterThan(0, redBefore, "Setup: Red stations sold tickets before any train ran.");

        await ManualDispatchAsync(loop, "003", "Red", "RED-9", "RED-7");
        var red = loop.Ctc.State.FindDispatchedTrain("003")!;
        await loop.DriveToBlockAsync("003", "RED-7");
        await TickUntilAsync(loop, () => red.Purpose == TrainMovementPurpose.ReturnToYard, 60);

        var historyBefore = loop.Track.TicketLedger.History.ToArray();
        var salesBefore = loop.Ctc.State.Lines.ToDictionary(l => l.LineId, l => l.TicketSalesPerHour);
        await DriveIntoTheYardAsync(loop, "003");
        AssertRetiredCleanly(loop, "003", "Red", "RED-9", events);
        foreach (var line in new[] { "Red", "Green", "Blue" }) loop.Ctc.ApplyTicketSales(loop.Track.CreateTicketSales(line));

        CollectionAssert.AreEqual(historyBefore, loop.Track.TicketLedger.History.ToArray(), "The retirement changed no station's sales history.");
        foreach (var line in loop.Ctc.State.Lines)
        {
            Assert.AreEqual(salesBefore[line.LineId], line.TicketSalesPerHour, $"{line.LineId} throughput is unchanged by the retirement.");
        }

        ClockMinutes(5);
        Assert.AreEqual(15, loop.Track.TicketLedger.ProcessedIntervals, "Sales continue after the retirement.");
        var redLine = loop.Ctc.State.FindLine("Red")!;
        Assert.AreEqual(redLine.StationNames.Sum(redLine.StationTicketSales), redLine.TicketSalesPerHour);
    }

    // ---- sample schedules for the WP3 demonstration ----

    private static string SampleCsv(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TrainControlSystem.sln")))
        {
            dir = dir.Parent;
        }

        return File.ReadAllText(Path.Combine(dir!.FullName, "src", "CTC", "CTC.Wpf", "SampleData", name));
    }

    [TestMethod]
    public void SampleCsvA_ImportsAsOneExplicitDestination_WithUntimedIntermediateStations()
    {
        var loop = new CourseLoop();
        var import = ScheduleCsvImporter.Import(loop.Ctc.State.FindLine("Green")!, SampleCsv("GreenScenarioA_SingleDestination.csv"));
        Assert.IsTrue(import.IsSuccess, import.ErrorMessage);
        var train = ScheduleTemplateConverter.Convert(import.Template!).Trains.Single();

        CollectionAssert.AreEqual(new[] { "GREEN-48" }, MovementPlanner.CreateStops(train).Select(stop => stop.BlockId).ToArray());
        var green = loop.Ctc.State.FindLine("Green")!;
        var untimedStations = train.Route.Skip(1).SkipLast(1).Where(block => green.Blocks.Single(b => b.BlockId == block.BlockId).StationName.Length > 0).ToList();
        Assert.IsGreaterThan(10, untimedStations.Count, "The route passes many stations...");
        Assert.IsTrue(untimedStations.All(block => !block.IsTimed && block.DwellTime == TimeSpan.Zero), "...none of them timed or given a dwell.");
    }

    [TestMethod]
    public void SampleCsvB_ImportsThreeExplicitDestinations_WithDefaultCustomAndZeroDwell()
    {
        var loop = new CourseLoop();
        var import = ScheduleCsvImporter.Import(loop.Ctc.State.FindLine("Green")!, SampleCsv("GreenScenarioB_MultipleDestinations.csv"));
        Assert.IsTrue(import.IsSuccess, import.ErrorMessage);
        var stops = MovementPlanner.CreateStops(ScheduleTemplateConverter.Convert(import.Template!).Trains.Single());

        CollectionAssert.AreEqual(new[] { "GREEN-65", "GREEN-88", "GREEN-141" }, stops.Select(stop => stop.BlockId).ToArray());
        CollectionAssert.AreEqual(new[] { 45.0, 20.0, 0.0 }, stops.Select(stop => stop.DwellTime.TotalSeconds).ToArray());
    }

    [TestMethod]
    public async Task RerouteThatDropsADesignatedStation_MakesItAPassThroughStation()
    {
        var loop = new CourseLoop();
        loop.Ctc.QueueSchedule([GreenSchedule(loop, "001", "12:00:10", ("GREEN-65", "12:05:00", null), ("GREEN-73", "12:10:00", null))]);
        await loop.TickAsync(15);
        CollectionAssert.AreEqual(new[] { "GREEN-65", "GREEN-73" }, loop.Dispatches.Single().ServiceStops.Select(s => s.BlockId).ToArray());

        // Still in GREEN-63: the dispatcher replaces Glenbury with the non-station block GREEN-66 (later stops are dropped).
        await loop.Ctc.UpdateMovementPlanStopAsync("001", 0, "GREEN-66", loop.Now + TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10));
        await loop.PumpAsync();

        var update = loop.RouteUpdates.Last();
        CollectionAssert.AreEqual(new[] { "GREEN-66" }, update.ServiceStops.Select(s => s.BlockId).ToArray(), "The old stop instructions are replaced.");
        await loop.DriveToBlockAsync("001", "GREEN-64");
        var glenbury = loop.Beacons.Last(b => b.TrainId == "001");
        Assert.AreEqual("Glenbury", glenbury.StationName);
        Assert.IsFalse(glenbury.IsServiceStop, "The station that was a destination no longer causes a stop.");
    }

    // ---- reset during a yard return ----

    [TestMethod]
    public async Task Reset_DuringAYardReturn_LeavesCtcAndTheTrackModelClean()
    {
        var loop = new CourseLoop();
        await ManualDispatchAsync(loop, "001", "Green", "GREEN-63", "GREEN-48");
        await loop.DriveToBlockAsync("001", "GREEN-48");
        var train = loop.Ctc.State.FindDispatchedTrain("001")!;
        await TickUntilAsync(loop, () => train.Purpose == TrainMovementPurpose.ReturnToYard, 60);

        await loop.Ctc.ResetOperationsAsync();
        loop.Track.ResetToStartupState();
        await loop.PumpAsync();

        Assert.IsEmpty(loop.Ctc.State.DispatchedTrains);
        Assert.IsEmpty(loop.Ctc.State.RetiredTrainCancellations);
        Assert.IsEmpty(loop.Track.TrackedTrains);
        Assert.IsFalse(loop.Track.Layout.Blocks.Any(b => b.IsOccupied));
    }
}
