using TrackModel.Core.Models;
using TrackModel.Core.Services;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace TrainControl.Tests.TrackModel;

/// <summary>
/// The Track Model's part of explicit station stops and yard retirement, on the production course layout: a beacon
/// is a service stop only for a station visit registered as a stop for that train (by route position), route
/// updates replace stop instructions, yard exits come from the layout, and a train on a yard return leaves the main
/// line past its yard exit and is retired only once its rear has cleared it.
/// </summary>
[TestClass]
public sealed class ExplicitStopAndYardRetirementTests
{
    private const double Length = 32.2;

    private static TrackService Course()
    {
        var track = new TrackService();
        CourseTrackLayout.Load(track);
        return track;
    }

    private static IEnumerable<string> Green(int from, int to) =>
        (from <= to ? Enumerable.Range(from, to - from + 1) : Enumerable.Range(to, from - to + 1).Reverse()).Select(n => $"GREEN-{n}");

    private sealed class Driver(TrackService track, string trainId, string dispatchId)
    {
        private long _sequence = 1;

        public double Front { get; private set; }

        public TrainPositionResult To(double front)
        {
            TrainPositionResult result = new(TrainPositionOutcome.Applied, string.Empty);
            while (Front < front - 1e-9)
            {
                Front = Math.Min(front, Front + 10);
                Align();
                result = track.ApplyTrainPosition(new TrainStateMessage { TrainId = trainId, DispatchRequestId = dispatchId, PositionMeters = Front, TrainLengthMeters = Length, SpeedMetersPerSecond = 5, Sequence = _sequence += 5 });
                if (result.Outcome is TrainPositionOutcome.Retired or TrainPositionOutcome.Faulted or TrainPositionOutcome.Rejected)
                {
                    break;
                }
            }

            return result;
        }

        public double EntryOf(int index) => track.FindTrackedTrain(trainId)!.PlannedRoute.Take(index).Sum(id => track.FindBlock(id)!.LengthMeters);

        public BeaconMessage? Beacon() => track.FindTrackedTrain(trainId) is { HeadBlockId.Length: > 0 } t ? track.CreateTrainBeacon(t.HeadBlockId) : null;

        private void Align()
        {
            var route = track.FindTrackedTrain(trainId)!.PlannedRoute;
            for (int i = 0; i + 1 < route.Count; i++)
            {
                if (EntryOf(i) > Front + 1) break;
                foreach (var (sw, other) in new[] { (route[i], route[i + 1]), (route[i + 1], route[i]) })
                {
                    var block = track.FindBlock(sw)!;
                    if (block.HasSwitch && block.NormalNextBlockId == other) block.Switch = SwitchPosition.Normal;
                    else if (block.HasSwitch && block.ReverseNextBlockId == other) block.Switch = SwitchPosition.Reverse;
                }
            }
        }
    }

    private static Driver Place(TrackService track, string trainId, IEnumerable<string> route, params (int Index, double Dwell)[] stops)
    {
        var blocks = route.ToList();
        string dispatchId = "d-" + trainId;
        var placed = track.RequestTrainPlacement(new TrainDispatchRequestMessage
        {
            RequestId = dispatchId,
            TrainId = trainId,
            LineId = track.FindBlock(blocks[0])!.LineId,
            StartBlockId = blocks[0],
            RouteBlockIds = blocks,
            ServiceStops = stops.Select(stop => new ServiceStopInstruction { RouteIndex = stop.Index, BlockId = blocks[stop.Index], DwellSeconds = stop.Dwell }).ToList(),
        });
        Assert.AreEqual(TrainPlacementOutcome.Registered, placed.Outcome, placed.Detail);
        Assert.AreEqual(TrainPositionOutcome.Placed, track.ApplyTrainPosition(new TrainStateMessage { TrainId = trainId, DispatchRequestId = dispatchId, TrainLengthMeters = Length, Sequence = 1 }).Outcome);
        return new Driver(track, trainId, dispatchId);
    }

    // ---- layout metadata ----

    [TestMethod]
    public void CourseLayout_StatesTheYardExits_SeparatelyFromTheYardEntries()
    {
        var track = Course();
        CollectionAssert.AreEquivalent(new[] { "RED-9", "GREEN-57" }, track.Layout.Blocks.Where(b => b.IsYardExit).Select(b => b.Id).ToArray());
        CollectionAssert.AreEquivalent(new[] { "1", "RED-9", "GREEN-63" }, track.Layout.Blocks.Where(b => b.IsYardEntry).Select(b => b.Id).ToArray());

        var definitions = track.CreateLayoutMessage().Lines.SelectMany(line => line.Blocks).ToList();
        Assert.IsTrue(definitions.Single(b => b.BlockId == "GREEN-57").IsYardExit, "Published to CTC.");
        Assert.IsFalse(definitions.Single(b => b.BlockId == "GREEN-63").IsYardExit, "Where trains leave the yard is not where they return to it.");
    }

    // ---- explicit stops ----

    [TestMethod]
    public void Beacon_IsAServiceStop_OnlyForTheDesignatedStation()
    {
        var track = Course();
        var route = Green(63, 74).ToList(); // Glenbury 65 and Dormont 73 on the way
        var driver = Place(track, "001", route, (route.IndexOf("GREEN-73"), 20));

        driver.To(driver.EntryOf(route.IndexOf("GREEN-64")) + 5);
        var glenbury = driver.Beacon()!;
        Assert.AreEqual("Glenbury", glenbury.StationName);
        Assert.IsFalse(glenbury.IsServiceStop, "A station the dispatcher did not designate is passed through.");

        driver.To(driver.EntryOf(route.IndexOf("GREEN-72")) + 5);
        var dormont = driver.Beacon()!;
        Assert.AreEqual("Dormont", dormont.StationName);
        Assert.IsTrue(dormont.IsServiceStop);
        Assert.AreEqual(20.0, dormont.DwellSeconds);
    }

    [TestMethod]
    public void TwoTrainsAtTheSameStation_GetTheirOwnStopInstruction()
    {
        var track = Course();
        var route = Green(63, 70).ToList();
        var stopping = Place(track, "001", route, (route.IndexOf("GREEN-65"), 45));
        stopping.To(stopping.EntryOf(1) + 5);
        Assert.IsTrue(stopping.Beacon()!.IsServiceStop);
        stopping.To(stopping.EntryOf(3) + 10); // its rear has left 63 and 64
        Assert.IsFalse(track.FindBlock("GREEN-63")!.IsOccupied || track.FindBlock("GREEN-64")!.IsOccupied);

        var passing = Place(track, "003", route);
        passing.To(passing.EntryOf(1) + 5);
        Assert.AreEqual("Glenbury", passing.Beacon()!.StationName);
        Assert.IsFalse(passing.Beacon()!.IsServiceStop, "Only the train told to stop there stops.");
    }

    [TestMethod]
    public void RepeatedVisit_StopsOnlyOnTheDesignatedVisit()
    {
        // N (77-85) is passed once each way; Mt Lebanon (77) is visited twice. Only the second visit is a stop.
        var track = Course();
        var route = Green(76, 85).Concat(Green(86, 100)).Concat(Green(85, 77)).ToList();
        int first = route.IndexOf("GREEN-77");
        int second = route.LastIndexOf("GREEN-77");
        Assert.AreNotEqual(first, second);
        var driver = Place(track, "001", route, (second, 30));

        Assert.AreEqual("Mt Lebanon", driver.Beacon()!.StationName, "Placed in 76 with 77 ahead.");
        Assert.IsFalse(driver.Beacon()!.IsServiceStop, "The first pass of Mt Lebanon is not the designated visit.");

        driver.To(driver.EntryOf(second - 1) + 5);
        var beacon = driver.Beacon()!;
        Assert.AreEqual("Mt Lebanon", beacon.StationName);
        Assert.IsTrue(beacon.IsServiceStop, "The designated (second) visit is.");
    }

    [TestMethod]
    public void RouteUpdate_ReplacesStopInstructions_SoARemovedDestinationIsPassed()
    {
        var track = Course();
        var route = Green(63, 74).ToList();
        var driver = Place(track, "001", route, (route.IndexOf("GREEN-65"), 45));
        driver.To(5);

        // The dispatcher replaced Glenbury with Dormont.
        var rest = route.ToList();
        var update = track.UpdateTrainRoute(new TrainRouteUpdateMessage
        {
            RequestId = "u1", TrainId = "001", LineId = "Green", RouteBlockIds = rest,
            ServiceStops = [new ServiceStopInstruction { RouteIndex = rest.IndexOf("GREEN-73"), BlockId = "GREEN-73", DwellSeconds = 10 }],
        });
        Assert.AreEqual(TrainPlacementOutcome.Registered, update.Outcome, update.Detail);

        driver.To(driver.EntryOf(1) + 5);
        Assert.IsFalse(driver.Beacon()!.IsServiceStop, "Glenbury no longer causes a stop.");
        driver.To(driver.EntryOf(route.IndexOf("GREEN-72")) + 5);
        Assert.IsTrue(driver.Beacon()!.IsServiceStop);
    }

    [TestMethod]
    public void MalformedStopInstruction_IsRefused()
    {
        var track = Course();
        var route = Green(63, 66).ToList();
        var result = track.RequestTrainPlacement(new TrainDispatchRequestMessage
        {
            RequestId = "d1", TrainId = "001", LineId = "Green", StartBlockId = "GREEN-63", RouteBlockIds = route,
            ServiceStops = [new ServiceStopInstruction { RouteIndex = 2, BlockId = "GREEN-73" }],
        });
        Assert.AreEqual(TrainPlacementOutcome.Rejected, result.Outcome);
    }

    [TestMethod]
    public void PassengerExchange_IsRefusedAtAPassThroughStation()
    {
        var track = Course();
        var route = Green(63, 66).ToList();
        var driver = Place(track, "001", route);
        driver.To(driver.EntryOf(2) + 25);
        track.ApplyTrainPosition(new TrainStateMessage { TrainId = "001", DispatchRequestId = "d-001", PositionMeters = driver.Front, TrainLengthMeters = Length, Sequence = 1000 });

        Assert.ThrowsExactly<InvalidOperationException>(() => track.ApplyPassengerExchange(new PassengerExchangeMessage { TrainId = "001", Boarded = 1 }));
    }

    // ---- yard return and retirement ----

    private static (TrackService Track, Driver Driver, List<TrainTrackingEventArgs> Events) OnYardReturn()
    {
        var track = Course();
        var events = new List<TrainTrackingEventArgs>();
        track.TrainTrackingChanged += (_, e) => events.Add(e);
        var route = Green(48, 57).ToList();
        // Placed for the test at 48 (as if it had just served Inglewood), then given its yard return.
        var placed = track.RequestTrainPlacement(new TrainDispatchRequestMessage { RequestId = "d-001", TrainId = "001", LineId = "Green", StartBlockId = "GREEN-48", RouteBlockIds = route });
        Assert.AreEqual(TrainPlacementOutcome.Registered, placed.Outcome, placed.Detail);
        track.ApplyTrainPosition(new TrainStateMessage { TrainId = "001", DispatchRequestId = "d-001", TrainLengthMeters = Length, Sequence = 1 });
        var driver = new Driver(track, "001", "d-001");
        var update = track.UpdateTrainRoute(new TrainRouteUpdateMessage { RequestId = "y1", TrainId = "001", LineId = "Green", RouteBlockIds = route, RetireAtRouteEnd = true });
        Assert.AreEqual(TrainPlacementOutcome.Registered, update.Outcome, update.Detail);
        return (track, driver, events);
    }

    [TestMethod]
    public void YardReturn_ToABlockThatIsNotAYardExit_IsRefused()
    {
        var track = Course();
        var route = Green(48, 56).ToList();
        track.RequestTrainPlacement(new TrainDispatchRequestMessage { RequestId = "d-001", TrainId = "001", LineId = "Green", StartBlockId = "GREEN-48", RouteBlockIds = route });
        track.ApplyTrainPosition(new TrainStateMessage { TrainId = "001", DispatchRequestId = "d-001", TrainLengthMeters = Length, Sequence = 1 });

        var result = track.UpdateTrainRoute(new TrainRouteUpdateMessage { RequestId = "y1", TrainId = "001", LineId = "Green", RouteBlockIds = route, RetireAtRouteEnd = true });

        Assert.AreEqual(TrainPlacementOutcome.Rejected, result.Outcome);
        StringAssert.Contains(result.Detail, "not a yard exit");
    }

    [TestMethod]
    public void YardReturn_GetsTheYardLeadAuthority_OnlyInItsExitBlock_WithAFullWaysideCode()
    {
        var (track, driver, _) = OnYardReturn();
        var exit = track.FindBlock("GREEN-57")!;
        driver.To(driver.EntryOf(9) + 10);

        exit.AuthorityMeters = exit.LengthMeters;
        exit.CommandedSpeedMetersPerSecond = 5;
        Assert.AreEqual(exit.LengthMeters + Length + TrackService.YardLeadClearanceMeters, track.CreateTrainEnvironment("GREEN-57").AuthorityMeters, 1e-9);

        exit.AuthorityMeters = 20; // the wayside does not authorize the whole block: no yard lead
        Assert.AreEqual(20, track.CreateTrainEnvironment("GREEN-57").AuthorityMeters, 1e-9);
    }

    [TestMethod]
    public void YardReturn_PastTheBoundary_CommitsRetirement_AndRetiresOnlyWhenTheRearHasCleared()
    {
        var (track, driver, events) = OnYardReturn();
        double boundary = driver.EntryOf(9) + track.FindBlock("GREEN-57")!.LengthMeters;

        driver.To(boundary - 2);
        Assert.IsFalse(events.Any(e => e.Kind == TrainTrackingEventKind.EnteringYard), "Approaching the yard-adjacent block retires nothing.");

        driver.To(boundary + 5);
        var entering = events.Single(e => e.Kind == TrainTrackingEventKind.EnteringYard);
        Assert.AreEqual("GREEN-57", entering.YardBlockId);
        Assert.IsTrue(track.FindTrackedTrain("001")!.EnteringYard);
        Assert.IsTrue(track.FindBlock("GREEN-57")!.IsOccupied, "Its rear is still on the main line: the block stays occupied.");
        Assert.AreEqual("001", track.FindBlock("GREEN-57")!.TrainId);

        var replan = track.UpdateTrainRoute(new TrainRouteUpdateMessage { RequestId = "u2", TrainId = "001", LineId = "Green", RouteBlockIds = ["GREEN-57", "GREEN-58"] });
        Assert.AreEqual(TrainPlacementOutcome.Rejected, replan.Outcome, "Retirement is committed: no re-plan can also commit.");

        var result = driver.To(boundary + Length + 1);

        Assert.AreEqual(TrainPositionOutcome.Retired, result.Outcome, result.Detail);
        var retired = events.Single(e => e.Kind == TrainTrackingEventKind.Retired);
        Assert.AreEqual("GREEN-57", retired.YardBlockId);
        Assert.AreEqual("d-001", retired.DispatchRequestId);
        Assert.IsNull(track.FindTrackedTrain("001"));
        Assert.IsFalse(track.Layout.Blocks.Any(b => b.TrainId == "001" || (b.IsOccupied && b.LineId == "Green")), "Its footprint is gone; nothing else was cleared or left occupied.");

        // Late telemetry of the retired train moves nothing, and a second retirement is a no-op.
        var late = track.ApplyTrainPosition(new TrainStateMessage { TrainId = "001", DispatchRequestId = "d-001", PositionMeters = boundary + 40, TrainLengthMeters = Length, Sequence = 99999 });
        Assert.AreEqual(TrainPositionOutcome.Rejected, late.Outcome);
        Assert.IsFalse(track.RetireTrain("001", "duplicate"));
        Assert.HasCount(1, events.Where(e => e.Kind == TrainTrackingEventKind.Retired).ToList());
    }

    [TestMethod]
    public void ServiceRouteAfterAYardReturn_CancelsTheRetirement()
    {
        var (track, driver, events) = OnYardReturn();
        driver.To(driver.EntryOf(8) + 10);

        var service = track.UpdateTrainRoute(new TrainRouteUpdateMessage
        {
            RequestId = "u2", TrainId = "001", LineId = "Green", RouteBlockIds = [.. Green(56, 65)],
            ServiceStops = [new ServiceStopInstruction { RouteIndex = 9, BlockId = "GREEN-65", DwellSeconds = 45 }],
        });
        Assert.AreEqual(TrainPlacementOutcome.Registered, service.Outcome, service.Detail);
        Assert.IsFalse(track.FindTrackedTrain("001")!.RetireAtRouteEnd);

        double boundary = driver.EntryOf(9) + track.FindBlock("GREEN-57")!.LengthMeters;
        driver.To(boundary + Length + 5);
        Assert.IsFalse(events.Any(e => e.Kind is TrainTrackingEventKind.EnteringYard or TrainTrackingEventKind.Retired), "It carries on in service instead.");
        Assert.AreEqual("GREEN-58", track.FindTrackedTrain("001")!.HeadBlockId);
    }

    [TestMethod]
    public void RetiringOneTrain_LeavesAnotherTrainsFootprintAlone()
    {
        var (track, driver, _) = OnYardReturn();
        var other = Place(track, "003", Green(63, 66));
        other.To(other.EntryOf(1) + 10);
        var occupiedBefore = track.FindTrackedTrain("003")!.OccupiedBlockIds.ToArray();

        double boundary = driver.EntryOf(9) + track.FindBlock("GREEN-57")!.LengthMeters;
        Assert.AreEqual(TrainPositionOutcome.Retired, driver.To(boundary + Length + 1).Outcome);

        CollectionAssert.AreEqual(occupiedBefore, track.FindTrackedTrain("003")!.OccupiedBlockIds.ToArray());
        Assert.IsTrue(occupiedBefore.All(id => track.FindBlock(id)!.IsOccupied && track.FindBlock(id)!.TrainId == "003"));
    }
}
