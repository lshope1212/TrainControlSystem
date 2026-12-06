using CTC.Core.Dispatching;
using CTC.Core.Models;
using TrackModel.Core.Models;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace TrainControl.Integration.Tests;

/// <summary>
/// Explicit station stops and automatic yard retirement with every production module over isolated pipes (course
/// deployment, bundled PLC, CTC, Track Model, Train Model physics and the software Train Controller), on the Red
/// Line: Train 001 is manually dispatched from the yard entry RED-9 to Swissville (RED-21). It passes Herron Ave
/// (RED-16) without a station stop, stops at Swissville with its doors open for the dwell, then CTC sends it back
/// to the Red Line yard exit (RED-9) and the Track Model retires it once it has left the main line. Nothing moves
/// the train or sets a switch on its behalf; the shared clock runs at 10x.
/// </summary>
[TestClass]
public sealed class ServiceStopAndYardRetirementIntegrationTests
{
    [TestMethod]
    [Timeout(1_500_000, CooperativeCancellation = true)]
    public async Task RedTrain_PassesHerronAve_StopsAtSwissville_ThenReturnsToTheYardAndIsRetired()
    {
        await using var run = await DispatchedRun.StartAsync("Red", ["RED-9"], clockMultiplier: 10,
            manualDispatch: (ctc, now) => ctc.DispatchTrainManuallyAsync(new ManualDispatchRequest("001", "Red", "RED-9", "RED-21", now + TimeSpan.FromSeconds(90))));
        var system = run.System;

        var registered = (await system.OnTrackModel(track => track.FindTrackedTrain("001")))!;
        Assert.AreEqual("RED-21", registered.PlannedRoute[^1]);
        Assert.Contains("RED-16", registered.PlannedRoute.ToList(), "Herron Ave is on the route.");
        CollectionAssert.AreEqual(new[] { registered.PlannedRoute.Count - 1 }, registered.ServiceStopRouteIndices.ToArray(), "Swissville is the only stop instruction.");

        var stops = new List<string>();
        var doorBlocks = new List<string>();
        var announcements = new List<string>();
        bool stopped = false;
        int seenCommands = 0;
        string lastHead = "RED-9";

        async Task SampleAsync()
        {
            var state = await run.TrainModel.StateAsync("001");
            var tracked = await system.OnTrackModel(track => track.FindTrackedTrain("001"));
            if (tracked?.Status == TrainTrackingStatus.Faulted)
            {
                Assert.Fail($"The Track Model faulted the train: {tracked.Fault}");
            }

            if (tracked is { HeadBlockId.Length: > 0 })
            {
                lastHead = tracked.HeadBlockId;
            }

            if (state is not null && tracked is not null)
            {
                bool isStopped = Math.Abs(state.VelocityMetersPerSecond) < 0.05 && state.PositionMeters > 1;
                if (isStopped && !stopped)
                {
                    stops.Add(lastHead);
                }

                stopped = isStopped;
            }

            var commands = run.TrainController.Sink.Sent.Where(command => command.TrainId == "TRAIN-001" || command.TrainId == "001").ToList();
            foreach (var command in commands.Skip(seenCommands))
            {
                if ((command.LeftDoorsOpenCommand || command.RightDoorsOpenCommand) && (doorBlocks.Count == 0 || doorBlocks[^1] != lastHead))
                {
                    doorBlocks.Add(lastHead);
                }

                if (command.StationAnnouncement.Length > 0 && (announcements.Count == 0 || announcements[^1] != command.StationAnnouncement))
                {
                    announcements.Add(command.StationAnnouncement);
                }
            }

            seenCommands = commands.Count;
        }

        // Service: to Swissville, through Herron Ave.
        await LiveSystem.UntilAsync(async () =>
            {
                await SampleAsync();
                var train = await run.Train();
                return train is { Phase: TrainMovementPhase.Dwelling, CurrentBlockId: "RED-21" } && doorBlocks.Contains("RED-21");
            },
            "Train 001 reaches Swissville and opens its doors there.", TimeSpan.FromMinutes(8));

        Assert.IsFalse(stops.Contains("RED-16"), "No stop at Herron Ave (not a destination). Stops: " + string.Join(", ", stops));
        Assert.IsFalse(doorBlocks.Contains("RED-16"), "No doors at Herron Ave.");
        Assert.IsTrue(announcements.Any(a => a.Contains("Herron Ave") && a.Contains("does not stop")), "Herron Ave announced as pass-through: " + string.Join(" | ", announcements));
        Assert.IsTrue(announcements.Contains("Arrived at Swissville."), string.Join(" | ", announcements));

        // Yard return after the dwell, then retirement at the Red Line yard exit.
        await LiveSystem.UntilAsync(async () =>
            {
                await SampleAsync();
                var train = await run.Train();
                return train is null || train.Purpose == TrainMovementPurpose.ReturnToYard;
            },
            "CTC starts Train 001's yard return after the Swissville dwell.", TimeSpan.FromMinutes(3));
        var returning = await run.Train();
        if (returning is not null)
        {
            Assert.AreEqual("RED-9", returning.YardExitBlockId);
            Assert.IsTrue(returning.ActiveRouteBlockIds.All(id => id.StartsWith("RED-", StringComparison.Ordinal)));
        }

        int stopsBeforeReturn = stops.Count;
        await LiveSystem.UntilAsync(async () =>
            {
                await SampleAsync();
                return await system.OnCtc(ctc => ctc.State.FindDispatchedTrain("001") is null && ctc.State.RetiredTrains.Any(r => r.TrainId == "001"));
            },
            "Train 001 returns to the yard and CTC removes it after the Track Model retires it.", TimeSpan.FromMinutes(15));

        var record = await system.OnCtc(ctc => ctc.State.RetiredTrains.Single(r => r.TrainId == "001"));
        Assert.AreEqual("RED-9", record.YardBlockId);
        Assert.IsNull(await system.OnTrackModel(track => track.FindTrackedTrain("001")), "The Track Model no longer tracks it.");
        Assert.IsFalse(await system.OnTrackModel(track => track.Layout.Blocks.Any(block => block.LineId == "Red" && block.IsOccupied)), "The Red Line is clear again.");
        Assert.IsFalse(doorBlocks.Skip(1).Any(), "No passenger stop on the yard return: " + string.Join(", ", doorBlocks));
        Console.WriteLine($"Stops: {string.Join(", ", stops)} (return began after {stopsBeforeReturn}); announcements: {string.Join(" | ", announcements)}");

        // The retired train is out of service everywhere: CTC's requests are cancelled, the Train Model no longer
        // steps it, and the Train Controller stops commanding it.
        await LiveSystem.UntilAsync(() => system.OnCtc(ctc => ctc.State.RetiredTrainCancellations.Count == 0), "CTC's cancellations of the retired train's requests are delivered.");
        await Task.Delay(TimeSpan.FromSeconds(2));
        var position = (await run.TrainModel.StateAsync("001"))?.PositionMeters;
        int commandsAfter = run.TrainController.Sink.Sent.Count;
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.AreEqual(position, (await run.TrainModel.StateAsync("001"))?.PositionMeters, "No physics updates for the retired train.");
        Assert.AreEqual(commandsAfter, run.TrainController.Sink.Sent.Count, "No further controller commands.");
    }
}
