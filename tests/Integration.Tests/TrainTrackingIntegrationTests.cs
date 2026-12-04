using System.Collections.Concurrent;
using CTC.Core.Models;
using CTC.Core.Tracking;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;
using TrainControl.SystemClock;

namespace TrainControl.Integration.Tests;

/// <summary>
/// CTC's evidence-based train tracking through every production message path: CTC, the Track Controller (automatic
/// operation, course deployment) and the Track Model over real pipes. Trains are moved block by block through the
/// Track Model (as its position reports would), and failures are injected exactly as the Track Model's failure
/// commands do it, so CTC sees only the anonymous occupancy and authorization reports it sees in production.
/// The harness may read the Track Model's physical train positions to check the inference; CTC never does.
/// </summary>
[TestClass]
public sealed class TrainTrackingIntegrationTests
{
    private static readonly TimeSpan Departure = new TimeSpan(9, 0, 30);

    /// <summary>Green, from its yard entry in its direction of travel: 100, 100, 200 (Glenbury), 200, 100, 100 m.</summary>
    private static readonly string[] Green = ["GREEN-63", "GREEN-64", "GREEN-65", "GREEN-66", "GREEN-67", "GREEN-68"];

    private sealed record Run(string TrainId, string Line, string[] Route, string[]? TimedStops = null, TimeSpan? Departs = null);

    /// <summary>All modules up on the course network; <paramref name="runs"/> scheduled (not yet released).</summary>
    private static async Task<LiveSystem> StartAsync(params Run[] runs)
    {
        var system = new LiveSystem();
        await system.StartTrackControllerAsync(LiveSystem.CourseDeployment, automaticOperation: true);
        await system.StartCtcAsync();
        await system.StartTrackModelAsync(allLines: true);
        string[] lines = runs.Select(run => run.Line).Distinct().ToArray();
        await LiveSystem.UntilAsync(() => system.OnCtc(ctc => lines.All(line => ctc.State.FindLine(line) is not null)), "CTC loads the layout.");
        await LiveSystem.UntilAsync(() => system.OnCtc(ctc => lines.SelectMany(line => ctc.State.FindLine(line)!.Blocks).All(block => block.Occupancy == OccupancyState.Clear)), "the lines report clear.");
        return system;
    }

    private static Task Schedule(LiveSystem system, params Run[] runs) => system.OnCtc(ctc =>
    {
        ctc.QueueSchedule(runs.Select(run =>
        {
            var departs = run.Departs ?? Departure;
            var scheduled = new ScheduledTrain { TrainId = run.TrainId, LineId = run.Line };
            for (int i = 0; i < run.Route.Length; i++)
            {
                bool timed = i == 0 || i == run.Route.Length - 1 || (run.TimedStops?.Contains(run.Route[i]) ?? false);
                scheduled.Route.Add(new ScheduledRouteBlock { BlockId = run.Route[i], ArrivalTime = timed ? departs + TimeSpan.FromSeconds(40 * i) : null });
            }

            return scheduled;
        }).ToList());
        return 0;
    });

    /// <summary>Releases the scheduled trains due at <paramref name="time"/> (clock paused) and places each in its start block.</summary>
    private static async Task ReleaseAndPlaceAsync(LiveSystem system, TimeSpan time, params Run[] runs)
    {
        await system.SendToCtcAsync(new SystemTimeMessage { SystemTime = time, SpeedMultiplier = 1, IsPaused = true });
        foreach (var run in runs)
        {
            await LiveSystem.UntilAsync(() => system.OnCtc(ctc => ctc.State.FindDispatchedTrain(run.TrainId)?.ReleaseStatus == TrainReleaseStatus.AwaitingPlacement), $"{run.TrainId} is released.");
            await MoveAsync(system, run.TrainId, run.Route[0]);
            await LiveSystem.UntilAsync(() => system.OnCtc(ctc => ctc.State.FindDispatchedTrain(run.TrainId) is { LocationTracking.State: TrainTrackingState.Tracking, MovementRequest.Delivery: MovementRequestDelivery.Delivered }),
                $"CTC detects {run.TrainId} at {run.Route[0]} and requests its movement.");
        }
    }

    /// <summary>Every CTC state change from now on (raised on CTC's thread, collected for assertions).</summary>
    private static async Task<ConcurrentQueue<CtcStateChangedEventArgs>> RecordChangesAsync(LiveSystem system)
    {
        var changes = new ConcurrentQueue<CtcStateChangedEventArgs>();
        await system.OnCtc(ctc =>
        {
            ctc.StateChanged += (_, e) => changes.Enqueue(e);
            return 0;
        });
        return changes;
    }

    private static Task MoveAsync(LiveSystem system, string trainId, string blockId) =>
        system.SendToTrackModelAsync(new TrackModelTrainUpdateMessage { TrainId = trainId, CurrentBlockId = blockId });

    private static Task FailAsync(LiveSystem system, string blockId, bool brokenRail = true) =>
        system.SendToTrackModelAsync(new TrackModelFailureCommandMessage { BlockId = blockId, BrokenRail = brokenRail });

    private static Task<DispatchedTrainState> Train(LiveSystem system, string trainId = "001") => system.OnCtc(ctc => ctc.State.FindDispatchedTrain(trainId)!);

    private static Task<OccupancyState> CtcOccupancy(LiveSystem system, string blockId) => system.OnCtc(ctc => ctc.State.FindBlock(blockId)!.Occupancy);

    /// <summary>Where the Track Model physically has the train's front (test oracle only; CTC never reads it).</summary>
    private static Task<string?> PhysicalHead(LiveSystem system, string trainId) => system.OnTrackModel(track =>
        track.FindTrackedTrain(trainId)?.HeadBlockId
        ?? (track.Layout.Blocks.FirstOrDefault(block => block.TrainId == trainId && block.IsTrainHead) ?? track.Layout.Blocks.FirstOrDefault(block => block.TrainId == trainId))?.Id);

    /// <summary>The train's request is granted with authority reaching <paramref name="nextBlockId"/> (and so its successor is prepared).</summary>
    private static Task UntilGrantedIntoAsync(LiveSystem system, string trainId, string nextBlockId) =>
        LiveSystem.UntilAsync(async () =>
            {
                var train = await Train(system, trainId);
                return train.MovementRequest is { IsMovementAuthorized: true } request
                    && request.Plan.PathBlockIds.FirstOrDefault() == nextBlockId
                    && request.AuthorizedAuthorityMeters > (await system.OnCtc(ctc => ctc.State.FindBlock(request.Plan.TargetBlockId)!.LengthMeters)) + 1e-6;
            },
            $"{trainId}'s grant reaches {nextBlockId}.", TimeSpan.FromSeconds(15));

    private static Task UntilTrackedAtAsync(LiveSystem system, string trainId, string blockId) =>
        LiveSystem.UntilAsync(async () => (await Train(system, trainId)) is { CurrentBlockId: var current, LocationTracking.State: TrainTrackingState.Tracking } && current == blockId,
            $"CTC tracks {trainId} at {blockId}.", TimeSpan.FromSeconds(15));

    /// <summary>No wayside grant reaches into <paramref name="blockId"/> (its target may be the block only if a train stands there).</summary>
    private static bool NoGrantInto(LiveSystem system, string blockId) =>
        !system.Wayside!.LatestSnapshot.Authorizations.Any(block => block.AuthorizedAuthorityMeters > 0 && block.Request!.PathBlockIds.Contains(blockId));

    // ---------------------------------------------------------------- Scenario 1: normal operation

    [TestMethod]
    public async Task NormalGreenLineOperation_TracksEveryTransition_AndHandsAuthorityOver_WithoutUncertainty()
    {
        var run = new Run("001", "Green", Green, TimedStops: ["GREEN-65"]);
        await using var system = await StartAsync(run);
        await Schedule(system, run);
        var changes = await RecordChangesAsync(system);
        await ReleaseAndPlaceAsync(system, Departure, run);
        var states = new List<string>();

        for (int i = 1; i < Green.Length; i++)
        {
            await UntilGrantedIntoAsync(system, "001", Green[i]);
            await LiveSystem.UntilAsync(async () => (await Train(system)).StagedMovementRequest is { Acknowledgement: RequestAcknowledgementOutcome.PreparedAsSuccessor }, $"the successor for {Green[i]} is prepared.");
            var staged = (await Train(system)).StagedMovementRequest!;
            await MoveAsync(system, "001", Green[i]);
            await UntilTrackedAtAsync(system, "001", Green[i]);
            if (i < Green.Length - 1)
            {
                // At the destination the plan is complete and the train holds no request any more.
                await LiveSystem.UntilAsync(async () => (await Train(system)).MovementRequest?.RequestId == staged.RequestId, $"CTC adopts the prepared successor at {Green[i]}.");
            }

            var train = await Train(system);
            states.Add($"{train.CurrentBlockId}:{train.LocationTracking.State}");
            Assert.AreEqual(Green[i], await PhysicalHead(system, "001"), "The inference matches the physical train.");
            Assert.AreEqual(i, train.ActiveRouteIndex);
            if (Green[i] == "GREEN-65")
            {
                Assert.AreNotEqual(TrainMovementPhase.EnRoute, train.Phase, "Arrival at the intermediate stop Glenbury is registered.");
                await system.SendToCtcAsync(new SystemTimeMessage { SystemTime = Departure + TimeSpan.FromMinutes(5), SpeedMultiplier = 1, IsPaused = true });
                await LiveSystem.UntilAsync(async () => (await Train(system)).Phase == TrainMovementPhase.EnRoute, "the train departs Glenbury after its dwell.");
            }
        }

        var final = await Train(system);
        Assert.AreEqual("GREEN-68", final.CurrentBlockId);
        Assert.AreNotEqual(TrainMovementPhase.EnRoute, final.Phase, "The train reaches its destination.");
        Assert.IsTrue(states.All(state => state.EndsWith(":Tracking", StringComparison.Ordinal)), string.Join(", ", states));
        var tracking = changes.Where(e => e.Kind is CtcStateChangeKind.TrainTrackingStatusChanged or CtcStateChangeKind.TrainLocationAmbiguous).Select(e => e.Message).ToList();
        Assert.IsEmpty(tracking, "No tracking uncertainty in normal operation: " + string.Join(" | ", tracking));
    }

    // ---------------------------------------------------------------- Scenario 2: failure ahead of a moving train

    [TestMethod]
    public async Task BrokenRailAhead_IsNeverTakenForTheTrain_StaysUnsafe_AndTrackingRecoversAfterItIsRepaired()
    {
        var run = new Run("001", "Green", Green, TimedStops: ["GREEN-65"]);
        await using var system = await StartAsync(run);
        await Schedule(system, run);
        await ReleaseAndPlaceAsync(system, Departure, run);
        await UntilGrantedIntoAsync(system, "001", "GREEN-64");

        // A broken rail at Glenbury, inside the granted route: the wayside withdraws or shortens the grant.
        await FailAsync(system, "GREEN-65");
        await LiveSystem.UntilAsync(async () => await CtcOccupancy(system, "GREEN-65") == OccupancyState.Occupied, "CTC sees GREEN-65 occupied (the fault).");
        await LiveSystem.UntilAsync(() => Task.FromResult(NoGrantInto(system, "GREEN-65")), "no grant reaches the faulted block.");

        // The train had authority into GREEN-64 and moves there; GREEN-65 ahead is still "occupied".
        await MoveAsync(system, "001", "GREEN-64");
        await UntilTrackedAtAsync(system, "001", "GREEN-64");
        await Task.Delay(TimeSpan.FromSeconds(1.5)); // several wayside evaluations

        var train = await Train(system);
        Assert.AreEqual("GREEN-64", train.CurrentBlockId, "No definitive advance into the faulted block.");
        Assert.AreEqual(1, train.ActiveRouteIndex);
        Assert.AreEqual(TrainMovementPhase.EnRoute, train.Phase, "No false arrival at Glenbury.");
        Assert.AreEqual("GREEN-65", train.CurrentStop!.BlockId);
        Assert.AreEqual(OccupancyState.Occupied, await CtcOccupancy(system, "GREEN-65"), "The faulted block stays occupied and unsafe.");
        Assert.IsTrue(NoGrantInto(system, "GREEN-65"), "No movement authority reaches the faulted block.");
        Assert.IsFalse(system.CtcSent!.Delivered.OfType<MovementSuggestionMessage>().Any(m => m.IsActive && m.TargetBlockId == "GREEN-65"), "CTC never requests a movement from the faulted block.");

        // Repaired: CTC's request covers GREEN-65 again, the train moves there and arrives normally.
        await FailAsync(system, "GREEN-65", brokenRail: false);
        await UntilGrantedIntoAsync(system, "001", "GREEN-65");
        await MoveAsync(system, "001", "GREEN-65");
        await UntilTrackedAtAsync(system, "001", "GREEN-65");
        Assert.AreNotEqual(TrainMovementPhase.EnRoute, (await Train(system)).Phase, "The real arrival at Glenbury is registered.");
    }

    [TestMethod]
    public async Task FailureOnTheNextBlock_WithNoAuthorityIntoIt_IsRepresentedAsUncertain_AndClearsWithoutAPhantomMove()
    {
        var run = new Run("001", "Green", Green, TimedStops: ["GREEN-64"]);
        await using var system = await StartAsync(run);

        // The dispatcher closes GREEN-64 first, so the train's authority never reaches it.
        await system.OnCtcAsync(ctc => ctc.CloseBlockAsync("GREEN-64"));
        await LiveSystem.UntilAsync(() => system.OnCtc(ctc => ctc.State.FindBlock("GREEN-64")!.ConfirmedMaintenanceState == MaintenanceState.Closed), "GREEN-64 is closed.");
        await Schedule(system, run);
        await ReleaseAndPlaceAsync(system, Departure, run);
        await LiveSystem.UntilAsync(async () => (await Train(system)).MovementRequest is { Authorization: not MovementAuthorizationState.None }, "the wayside decides on the request within GREEN-63.");

        // Something makes GREEN-64 report Occupied. CTC cannot know it is a failure, and nothing supports the train
        // having moved there: it says so instead of moving the train.
        await FailAsync(system, "GREEN-64");
        await LiveSystem.UntilAsync(async () => (await Train(system)).LocationTracking.State == TrainTrackingState.Uncertain, "CTC marks the tracking uncertain.");
        var uncertain = await Train(system);
        Assert.AreEqual("GREEN-63", uncertain.CurrentBlockId, "The last supported block is kept.");
        Assert.AreEqual("GREEN-64", uncertain.LocationTracking.Pending!.BlockId);
        Assert.AreEqual(TrainMovementPhase.EnRoute, uncertain.Phase, "No arrival at a stop from unresolved occupancy.");
        Assert.AreEqual("GREEN-63", await PhysicalHead(system, "001"));
        Assert.IsTrue(NoGrantInto(system, "GREEN-64"));
        await Assert.ThrowsAsync<Exception>(() => system.OnCtcAsync(ctc => ctc.UpdateDispatchedTrainPlanAsync("001", "GREEN-68", Departure + TimeSpan.FromMinutes(10))),
            "A re-plan from an unsupported location is refused.");

        // The failure clears: tracking recovers at GREEN-63 with no phantom advance.
        await FailAsync(system, "GREEN-64", brokenRail: false);
        await UntilTrackedAtAsync(system, "001", "GREEN-63");
        var recovered = await Train(system);
        Assert.AreEqual(0, recovered.ActiveRouteIndex);
        StringAssert.Contains(recovered.LocationTracking.Explanation, "Tracking recovered");
    }

    [TestMethod]
    public async Task IndistinguishableFault_OnTheNextBlock_IsCorrected_WhenItClearsBehindATrainThatNeverLeft()
    {
        var run = new Run("001", "Green", Green);
        await using var system = await StartAsync(run);
        await Schedule(system, run);
        await ReleaseAndPlaceAsync(system, Departure, run);
        await UntilGrantedIntoAsync(system, "001", "GREEN-64");
        await MoveAsync(system, "001", "GREEN-64");
        await UntilTrackedAtAsync(system, "001", "GREEN-64");
        await UntilGrantedIntoAsync(system, "001", "GREEN-65");

        // A failure in GREEN-65 while the train holds authority into it reads exactly like the train entering it.
        await FailAsync(system, "GREEN-65");
        await LiveSystem.UntilAsync(async () => await CtcOccupancy(system, "GREEN-65") == OccupancyState.Occupied, "CTC sees GREEN-65 occupied.");
        await Task.Delay(TimeSpan.FromSeconds(1));
        Console.WriteLine($"While the fault is present CTC shows {(await Train(system)).CurrentBlockId} ({(await Train(system)).LocationTracking.State}): {(await Train(system)).LocationTracking.Explanation}");
        Assert.AreEqual("GREEN-64", await PhysicalHead(system, "001"));

        // Cleared: GREEN-65 clears while GREEN-64 stayed occupied and GREEN-66 stayed clear. CTC is back at GREEN-64
        // with tracking supported and a fresh movement request the wayside grants.
        await FailAsync(system, "GREEN-65", brokenRail: false);
        await UntilTrackedAtAsync(system, "001", "GREEN-64");
        await UntilGrantedIntoAsync(system, "001", "GREEN-65");
        var train = await Train(system);
        Assert.AreEqual(1, train.ActiveRouteIndex);
        Assert.AreEqual("GREEN-64", train.MovementRequest!.Plan.TargetBlockId);

        // And it continues normally.
        await MoveAsync(system, "001", "GREEN-65");
        await UntilTrackedAtAsync(system, "001", "GREEN-65");
    }

    // ---------------------------------------------------------------- Scenario 3: two trains on one line

    [TestMethod]
    public async Task TwoTrainsOnTheGreenLine_AreTrackedIndependently_WithSafeSpacing()
    {
        var first = new Run("001", "Green", Green);
        var second = new Run("002", "Green", Green, Departs: Departure + TimeSpan.FromMinutes(1));
        await using var system = await StartAsync(first, second);
        await Schedule(system, first, second);
        var changes = await RecordChangesAsync(system);
        await ReleaseAndPlaceAsync(system, Departure, first);

        foreach (string block in new[] { "GREEN-64", "GREEN-65" })
        {
            await UntilGrantedIntoAsync(system, "001", block);
            await MoveAsync(system, "001", block);
            await UntilTrackedAtAsync(system, "001", block);
        }

        // The second train leaves the yard once GREEN-63 is clear, behind the first.
        await ReleaseAndPlaceAsync(system, Departure + TimeSpan.FromMinutes(1), second);
        Assert.AreEqual("GREEN-65", (await Train(system, "001")).CurrentBlockId);

        // Both move at once.
        await UntilGrantedIntoAsync(system, "001", "GREEN-66");
        await UntilGrantedIntoAsync(system, "002", "GREEN-64");
        await Task.WhenAll(MoveAsync(system, "001", "GREEN-66"), MoveAsync(system, "002", "GREEN-64"));
        await UntilTrackedAtAsync(system, "001", "GREEN-66");
        await UntilTrackedAtAsync(system, "002", "GREEN-64");

        Assert.AreEqual(await PhysicalHead(system, "001"), (await Train(system, "001")).CurrentBlockId);
        Assert.AreEqual(await PhysicalHead(system, "002"), (await Train(system, "002")).CurrentBlockId);
        Assert.IsFalse(changes.Any(e => e.Kind is CtcStateChangeKind.TrainLocationAmbiguous or CtcStateChangeKind.TrainTrackingStatusChanged),
            "No ambiguity or uncertainty: each occupancy has one possible train. " + string.Join(" | ", changes.Where(e => e.Kind == CtcStateChangeKind.TrainTrackingStatusChanged).Select(e => e.Message)));

        // The follower never gets authority into the leader's block.
        var follower = (await Train(system, "002")).MovementRequest!;
        Assert.IsFalse(follower.Plan.PathBlockIds.Contains("GREEN-66"));
    }

    // ---------------------------------------------------------------- Scenario 4: three lines at once

    [TestMethod]
    public async Task DisturbanceOnTheRedLine_DoesNotDisturbTrainsOnTheBlueAndGreenLines()
    {
        Run[] runs =
        [
            new("001", "Blue", ["1", "2", "3", "4"]),
            new("003", "Red", PhysicalDispatchIntegrationTests.RedRoute),
            new("005", "Green", Green),
        ];
        await using var system = await StartAsync(runs);
        await Schedule(system, runs);
        await ReleaseAndPlaceAsync(system, Departure, runs);

        // A failure ahead of the Red train (beyond its next block) while all three move.
        await FailAsync(system, "RED-7");
        await LiveSystem.UntilAsync(async () => await CtcOccupancy(system, "RED-7") == OccupancyState.Occupied, "CTC sees RED-7 occupied.");
        foreach (var run in runs)
        {
            await UntilGrantedIntoAsync(system, run.TrainId, run.Route[1]);
        }

        await Task.WhenAll(runs.Select(run => MoveAsync(system, run.TrainId, run.Route[1])));
        foreach (var run in runs)
        {
            await UntilTrackedAtAsync(system, run.TrainId, run.Route[1]);
        }

        Assert.AreEqual("RED-8", (await Train(system, "003")).CurrentBlockId, "The Red train is tracked up to its supported block, never into the fault.");
        Assert.IsTrue(NoGrantInto(system, "RED-7"));
        foreach (string id in new[] { "001", "005" })
        {
            var train = await Train(system, id);
            Assert.AreEqual(TrainTrackingState.Tracking, train.LocationTracking.State, $"{id}: {train.LocationTracking.Explanation}");
            Assert.AreEqual(await PhysicalHead(system, id), train.CurrentBlockId);
        }

        // The Green train continues normally while the Red fault persists.
        await UntilGrantedIntoAsync(system, "005", "GREEN-65");
        await MoveAsync(system, "005", "GREEN-65");
        await UntilTrackedAtAsync(system, "005", "GREEN-65");
    }

    // ---------------------------------------------------------------- Scenario 5: reset during uncertain tracking

    [TestMethod]
    [Timeout(600_000, CooperativeCancellation = true)]
    public async Task ResetDuringUncertainTracking_ClearsAllTrackingState_AndTheSameTrainIdTracksNormallyAgain()
    {
        await using var rig = await ResetRig.StartAsync();
        await rig.ClockAsync(SimulationClockCommand.ConfigureStartTime, ResetRig.StartTime);
        await LiveSystem.UntilAsync(() => rig.System.OnCtc(ctc => ctc.State.SystemTime == ResetRig.StartTime), "CTC shows 08:00:00.");

        // Uncertain tracking: GREEN-64 is closed, so the train's authority never reaches it, then it reports Occupied.
        await rig.System.OnCtcAsync(ctc => ctc.CloseBlockAsync("GREEN-64"));
        await LiveSystem.UntilAsync(() => rig.System.OnCtc(ctc => ctc.State.FindBlock("GREEN-64")!.ConfirmedMaintenanceState == MaintenanceState.Closed), "GREEN-64 is closed.");
        await rig.DispatchManuallyAsync();
        await LiveSystem.UntilAsync(async () => (await rig.Train()) is { LocationTracking.State: TrainTrackingState.Tracking, MovementRequest.Authorization: not MovementAuthorizationState.None },
            "CTC detects Train 001 and the wayside decides on its request.", TimeSpan.FromSeconds(30));
        await FailAsync(rig.System, "GREEN-64");
        await LiveSystem.UntilAsync(async () => (await rig.Train())?.LocationTracking is { State: TrainTrackingState.Uncertain, Pending.BlockId: "GREEN-64" }, "CTC's tracking of Train 001 is uncertain.");
        var before = (await rig.Train())!;

        var reset = await rig.ResetSystemAsync();
        Assert.AreEqual(SystemResetStage.Completed, reset.Stage, reset.Detail);
        await rig.AssertCleanAsync("001");
        await rig.UntilFreshClearFeedbackAsync();
        await rig.UntilFreshClearFeedbackAsync("GREEN-64");

        // The same train ID again: a new train state with no tracking history, tracked normally to GREEN-65.
        await rig.DispatchManuallyAsync();
        var fresh = (await rig.Train())!;
        Assert.AreNotSame(before, fresh);
        Assert.AreEqual(TrainTrackingState.AwaitingPlacement, fresh.LocationTracking.State);
        Assert.IsNull(fresh.LocationTracking.Pending);
        Assert.IsEmpty(fresh.LocationTracking.AuthorityHistory);
        await rig.ClockAsync(SimulationClockCommand.SetSpeed, speed: 10);
        await rig.ClockAsync(SimulationClockCommand.Run);
        await rig.UntilTrainReachesAsync("GREEN-65", TimeSpan.FromSeconds(120));
        var after = (await rig.Train())!;
        Assert.AreEqual(TrainTrackingState.Tracking, after.LocationTracking.State, after.LocationTracking.Explanation);
        Assert.DoesNotContain("Unexpected occupancy", after.LocationTracking.Explanation);
    }
}
