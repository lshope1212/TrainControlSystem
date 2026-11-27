using CTC.Core.Dispatching;
using CTC.Core.Exceptions;
using CTC.Core.Models;
using TrackModel.Core.Models;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace TrainControl.Integration.Tests;

/// <summary>
/// Manual Mode with every production module over isolated pipes: the dispatcher's manual dispatch goes CTC ->
/// Track Controller -> Track Model -> Train Model like any physical dispatch, the train drives on CTC's normal
/// speed and authority (granted by the Track Controller), CTC tracks it by anonymous occupancy to its destination,
/// and neither a dispatcher re-plan nor switching modes interrupts it. Scheduled departures stay suspended in
/// Manual Mode and leave, through the normal checks, once Automatic Mode resumes.
/// </summary>
[TestClass]
public sealed class ManualDispatchIntegrationTests
{
    /// <summary>Green, from the yard entry in the direction of travel, no switches or crossings; Glenbury (65) is passed.</summary>
    private static readonly string[] GreenToGreen68 = ["GREEN-63", "GREEN-64", "GREEN-65", "GREEN-66", "GREEN-67", "GREEN-68"];

    private static readonly string[] GreenToGreen70 = [.. GreenToGreen68, "GREEN-69", "GREEN-70"];

    /// <summary>A scheduled Red train (002) due shortly after the manual dispatch, held by Manual Mode.</summary>
    private static IReadOnlyList<ScheduledTrain> RedSchedule(CTC.Core.Services.CTCService ctc)
    {
        var train = new ScheduledTrain { TrainId = "002", LineId = "Red" };
        string[] route = ["RED-9", "RED-8", "RED-7", "RED-6", "RED-5", "RED-4"];
        for (int i = 0; i < route.Length; i++)
        {
            train.Route.Add(new ScheduledRouteBlock
            {
                BlockId = route[i],
                ArrivalTime = i == 0 ? DispatchedRun.Departure + TimeSpan.FromSeconds(20) : i == route.Length - 1 ? DispatchedRun.Departure + TimeSpan.FromSeconds(260) : null,
            });
        }

        return [train];
    }

    [TestMethod]
    [Timeout(300_000, CooperativeCancellation = true)]
    public async Task ManualDispatch_IsPlacedThroughTheTrackController_DrivesToItsDestination_AndModeSwitchesAndARePlanDoNotInterruptIt()
    {
        await using var run = await DispatchedRun.StartAsync(
            "Green",
            ["GREEN-63"],
            schedule: RedSchedule,
            clockMultiplier: 10,
            manualDispatch: (ctc, now) => ctc.DispatchTrainManuallyAsync(new ManualDispatchRequest("001", "Green", "GREEN-63", "GREEN-68", now + TimeSpan.FromSeconds(150))));
        var system = run.System;

        // 1. Placed through the real Track Controller path: CTC delivered one physical dispatch, the Track Model
        //    registered exactly CTC's route, and CTC detected the train from its start block's occupancy.
        var dispatch = system.CtcSent!.Delivered.OfType<TrainDispatchRequestMessage>().Single(message => message.TrainId == "001");
        CollectionAssert.AreEqual(GreenToGreen68, dispatch.RouteBlockIds.ToArray());
        var registered = (await system.OnTrackModel(track => track.FindTrackedTrain("001")))!;
        CollectionAssert.AreEqual(GreenToGreen68, registered.PlannedRoute.ToArray());
        Assert.IsEmpty(await system.OnCtc(ctc => ctc.State.ScheduledTrains.Where(train => train.TrainId == "001").ToList()), "No schedule was made for the manual train.");

        // 2. Normal speed and authority: the Track Controller grants CTC's request, never faster than suggested.
        await LiveSystem.UntilAsync(async () => (await run.Train())!.MovementRequest is { IsMovementAuthorized: true }, "the Track Controller authorizes the manual train's movement.", TimeSpan.FromSeconds(30));
        var granted = (await run.Train())!.MovementRequest!;
        Assert.IsGreaterThan(0.0, granted.AuthorizedAuthorityMeters);
        Assert.IsLessThanOrEqualTo(granted.Plan.SpeedMetersPerSecond + 1e-9, granted.AuthorizedSpeedMetersPerSecond);
        Assert.IsLessThanOrEqualTo(11.12, (await run.Train())!.SuggestedSpeedMetersPerSecond, "Never above the route's 40 km/h civil limit.");

        // 3. CTC tracks it by occupancy; meanwhile the scheduled Red departure (due 20 s after the dispatch) is held.
        var seen = await run.FollowUntilAsync("GREEN-65", TimeSpan.FromSeconds(90));
        Assert.IsGreaterThan(DispatchedRun.Departure + TimeSpan.FromSeconds(30), run.Clock.Now, "The Red train is overdue by now.");
        var held = await system.OnCtc(ctc => (Queued: ctc.State.DispatchQueue.Select(entry => entry.TrainId).ToArray(), Dispatched: ctc.State.FindDispatchedTrain("002") is not null));
        CollectionAssert.AreEqual(new[] { "002" }, held.Queued, "Manual Mode suspends the scheduled departure ...");
        Assert.IsFalse(held.Dispatched, "... and nothing released it.");

        // 4. The dispatcher re-plans the moving train (a further destination), exactly as for a scheduled train.
        await system.OnCtcAsync(ctc => ctc.UpdateMovementPlanStopAsync("001", 0, "GREEN-70", ctc.State.SystemTime + TimeSpan.FromSeconds(150), TimeSpan.Zero));
        Assert.AreEqual("GREEN-70", (await run.Train())!.TargetBlockId);
        await LiveSystem.UntilAsync(async () => (await system.OnTrackModel(track => track.FindTrackedTrain("001")))!.PlannedRoute.LastOrDefault() == "GREEN-70",
            "the Track Model receives the re-planned route.");

        // 5. Switching back to Automatic while the train moves changes nothing for it, and releases the overdue train.
        string requestBefore = (await run.Train())!.MovementRequest!.RequestId;
        await system.OnCtc(ctc =>
        {
            ctc.SetOperatingMode(CtcOperatingMode.Automatic);
            return 0;
        });
        Assert.AreEqual(requestBefore, (await run.Train())!.MovementRequest?.RequestId, "The mode switch did not replace or cancel the train's request.");
        await LiveSystem.UntilAsync(() => system.OnCtc(ctc => ctc.State.FindDispatchedTrain("002") is not null && ctc.State.DispatchQueue.Count == 0),
            "the overdue Red train leaves through the normal queue processing.");

        // 6. The manual train reaches its destination, tracked block by block, then a mode switch mid-run again changes nothing.
        await system.OnCtc(ctc =>
        {
            ctc.SetOperatingMode(CtcOperatingMode.Manual);
            return 0;
        });
        seen = await run.FollowUntilAsync("GREEN-70", TimeSpan.FromSeconds(150), seen);
        CollectionAssert.AreEqual(GreenToGreen70, seen.ToArray(), "CTC advanced the manual train one block at a time along its route.");
        var final = (await run.Train())!;
        Assert.AreEqual("GREEN-70", final.CurrentBlockId);
        await LiveSystem.UntilAsync(async () => (await run.Train())!.Phase != TrainMovementPhase.EnRoute, "CTC registers the arrival at GREEN-70.", TimeSpan.FromSeconds(30));
        var tracked = (await system.OnTrackModel(track => track.FindTrackedTrain("001")))!;
        Assert.AreEqual(TrainTrackingStatus.Active, tracked.Status, tracked.Fault);
        Assert.AreEqual("GREEN-70", tracked.HeadBlockId);
    }

    [TestMethod]
    public async Task ManualDispatch_OntoAnOccupiedOrMaintenanceClosedStartBlock_IsRejected_AndNothingIsSent()
    {
        await using var system = new LiveSystem();
        await system.StartTrackControllerAsync(LiveSystem.CourseDeployment);
        await system.StartCtcAsync();
        await system.StartTrackModelAsync(allLines: true);
        await LiveSystem.UntilAsync(() => system.OnCtc(ctc => ctc.State.FindBlock("GREEN-63")?.Occupancy == OccupancyState.Clear && ctc.State.FindBlock("RED-9")?.Occupancy == OccupancyState.Clear),
            "CTC sees both yard entries clear.");
        await system.SendToCtcAsync(new SystemTimeMessage { SystemTime = DispatchedRun.Departure, SpeedMultiplier = 1, IsPaused = true });
        await LiveSystem.UntilAsync(() => system.OnCtc(ctc => ctc.State.SystemTimeReceivedAtUtc is not null), "CTC follows the (paused) shared clock.");
        await system.OnCtc(ctc =>
        {
            ctc.SetOperatingMode(CtcOperatingMode.Manual);
            return 0;
        });
        var arrival = DispatchedRun.Departure + TimeSpan.FromMinutes(5);

        // Occupied: something is in the Green yard entry.
        await system.SendToTrackModelAsync(new TrackModelTrainUpdateMessage { TrainId = "X", CurrentBlockId = "GREEN-63" });
        await LiveSystem.UntilAsync(() => system.OnCtc(ctc => ctc.State.FindBlock("GREEN-63")!.Occupancy == OccupancyState.Occupied), "CTC sees GREEN-63 occupied.");
        await system.SendToCtcAsync(new SystemTimeMessage { SystemTime = DispatchedRun.Departure, SpeedMultiplier = 1, IsPaused = true });
        var occupied = await RejectedAsync(system, new ManualDispatchRequest("001", "Green", "GREEN-63", "GREEN-68", arrival));
        StringAssert.Contains(occupied, "is occupied");

        // Maintenance-closed: the Track Controller confirms the Red yard entry closed.
        await system.OnCtcAsync(ctc => ctc.CloseBlockAsync("RED-9"));
        await LiveSystem.UntilAsync(() => system.OnCtc(ctc => ctc.State.FindBlock("RED-9")!.ConfirmedMaintenanceState == MaintenanceState.Closed), "the Track Controller confirms RED-9 closed.");
        await system.SendToCtcAsync(new SystemTimeMessage { SystemTime = DispatchedRun.Departure, SpeedMultiplier = 1, IsPaused = true });
        var closed = await RejectedAsync(system, new ManualDispatchRequest("001", "Red", "RED-9", "RED-4", arrival));
        StringAssert.Contains(closed, "closed for maintenance");

        Assert.IsEmpty(system.CtcSent!.Delivered.OfType<TrainDispatchRequestMessage>(), "No physical dispatch reached the Track Controller.");
        Assert.IsEmpty(await system.OnCtc(ctc => ctc.State.DispatchedTrains.ToList()));
        Assert.IsNull(await system.OnTrackModel(track => track.FindTrackedTrain("001")));
    }

    private static async Task<string> RejectedAsync(LiveSystem system, ManualDispatchRequest request)
    {
        try
        {
            await system.OnCtcAsync(ctc => ctc.DispatchTrainManuallyAsync(request));
        }
        catch (DispatchException ex)
        {
            return ex.Message;
        }

        Assert.Fail($"The manual dispatch of {request.TrainId} from {request.StartBlockId} was accepted.");
        return string.Empty;
    }
}
