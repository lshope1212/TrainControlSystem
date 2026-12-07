using TrainControl.Common.Communication;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;
using TrainControl.SystemClock;
using TrainControlSystem.Launcher.Wpf.Services;

namespace TrainControl.Integration.Tests;

/// <summary>
/// Station ticket sales end to end over the production pipes: the Track Model generates them from the simulation
/// clock it receives, publishes complete station snapshots, and CTC computes each line's throughput from them.
/// </summary>
[TestClass]
public class SimulatedTicketSalesIntegrationTests
{
    private static readonly string[] Lines = ["Red", "Green", "Blue"];

    /// <summary>True when CTC shows exactly the Track Model's current station values for <paramref name="line"/>, and their sum.</summary>
    private static async Task<bool> CtcMatchesTrackModelAsync(LiveSystem system, string line)
    {
        var expected = await system.OnTrackModel(track => track.Layout.Blocks.Where(b => b.LineId == line && b.StationName.Trim().Length > 0)
            .Select(b => b.StationName.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(name => name, name => track.StationTicketsPerHour(line, name), StringComparer.OrdinalIgnoreCase));
        return await system.OnCtc(ctc => ctc.State.FindLine(line) is { } state
            && expected.All(pair => state.StationTicketSalesPerHour.TryGetValue(pair.Key, out var tickets) && tickets == pair.Value)
            && state.TicketSalesPerHour == expected.Values.Sum());
    }

    private static async Task<bool> AllLinesMatchAsync(LiveSystem system)
    {
        foreach (var line in Lines)
        {
            if (!await CtcMatchesTrackModelAsync(system, line)) return false;
        }

        return true;
    }

    [TestMethod]
    public async Task SalesFollowTheClock_ReachCtcAsCompleteStationSnapshots_AndStaleRepeatedOrPreResetOnesNeverCount()
    {
        await using var system = new LiveSystem();
        await system.StartCtcAsync();
        await system.StartTrackModelAsync(allLines: true, prepare: track => track.EnableSimulatedTicketSales(new Random(11)));

        // Initial zero snapshots, every physical station listed (zero-sale stations included).
        await LiveSystem.UntilAsync(() => system.OnCtc(ctc => Lines.All(line => ctc.State.FindLine(line) is { TicketSalesRunId.Length: > 0 } state
                && state.TicketSalesPerHour == 0 && state.StationNames.All(name => state.StationTicketSalesPerHour.ContainsKey(name)))),
            "CTC receives a complete zero snapshot of every line.");
        string run = await system.OnTrackModel(track => track.TicketSalesRunId);
        Assert.IsTrue(await system.OnCtc(ctc => ctc.State.Lines.All(l => l.TicketSalesRunId == run)));

        // The shared clock's states arrive on the Track Model's pipe: 10x, ~1 simulated second per state.
        long sequence = 0;
        Task Clock(TimeSpan time, bool paused = false, long? seq = null) => system.SendToTrackModelAsync(new SystemTimeMessage
        {
            SystemTime = time, ClockId = "launcher", Sequence = seq ?? ++sequence, TimelineVersion = 1, IsPaused = paused, SpeedMultiplier = 10,
        });
        var start = new TimeSpan(12, 0, 0);
        await Clock(start);
        for (int second = 10; second <= 300; second += 10) await Clock(start + TimeSpan.FromSeconds(second));

        await LiveSystem.UntilAsync(() => system.OnTrackModel(track => track.TicketLedger.ProcessedIntervals == 5), "five simulated minutes were processed.");
        await LiveSystem.UntilAsync(() => AllLinesMatchAsync(system), "CTC shows every station's sales and their sum, per line.");
        Assert.IsGreaterThan(0, await system.OnCtc(ctc => ctc.State.FindLine("Green")!.TicketSalesPerHour), "Green stations sold tickets with no train running.");
        Assert.IsGreaterThan(0, await system.OnCtc(ctc => ctc.State.FindLine("Red")!.TicketSalesPerHour));

        // Paused (the same time, re-sent) and an out-of-date clock state: nothing is sold.
        for (int i = 0; i < 20; i++) await Clock(start + TimeSpan.FromSeconds(300), paused: true);
        await Clock(start + TimeSpan.FromMinutes(30), seq: 3); // an older state of the same clock
        await Task.Delay(500);
        Assert.AreEqual(5, await system.OnTrackModel(track => track.TicketLedger.ProcessedIntervals));

        // A repeated or delayed snapshot (same run, not newer) reaching CTC changes nothing.
        var (green, seq) = await system.OnCtc(ctc => (ctc.State.FindLine("Green")!.TicketSalesPerHour, ctc.State.FindLine("Green")!.TicketSalesSequence));
        await system.SendToCtcAsync(new TicketSalesMessage
        {
            LineId = "Green", RunId = run, Sequence = seq, TicketsPerHour = 500,
            Stations = [new StationTicketSales { StationId = "Central", StationName = "Central", TicketsPerHour = 500 }],
        });
        await system.SendToCtcAsync(new TicketSalesMessage { LineId = "Green", RunId = run, Sequence = seq - 1, Stations = [] });
        await Task.Delay(300);
        Assert.AreEqual(green, await system.OnCtc(ctc => ctc.State.FindLine("Green")!.TicketSalesPerHour));

        // CTC misses snapshots while it is down; a restarted CTC recovers from the next complete one.
        await system.StopCtcAsync();
        for (int second = 310; second <= 480; second += 10) await Clock(start + TimeSpan.FromSeconds(second));
        await system.StartCtcAsync();
        await LiveSystem.UntilAsync(() => system.OnTrackModel(track => track.TicketLedger.ProcessedIntervals == 8), "eight minutes processed.");
        await LiveSystem.UntilAsync(() => AllLinesMatchAsync(system), "the restarted CTC is current again.");

        // CTC's part of a system reset comes first: the Track Model's run, not reset yet, can no longer repopulate it.
        await system.OnCtc(ctc => { ctc.ResetOperations(); return true; });
        for (int second = 490; second <= 600; second += 10) await Clock(start + TimeSpan.FromSeconds(second));
        await LiveSystem.UntilAsync(() => system.OnTrackModel(track => track.TicketLedger.ProcessedIntervals == 10), "the old run keeps selling until the Track Model resets.");
        await Task.Delay(1000); // its snapshots reach CTC (100 ms debounce) and are ignored
        Assert.IsTrue(await system.OnCtc(ctc => ctc.State.Lines.All(l => l.TicketSalesPerHour == 0 && l.StationTicketSalesPerHour.Values.All(v => v == 0))),
            "Snapshots of the previous run cannot repopulate the reset throughput.");

        // The Track Model resets: a new run, starting from zero, is accepted and accumulates normally.
        await system.OnTrackModel(track => { track.ResetToStartupState(); return true; });
        string newRun = await system.OnTrackModel(track => track.TicketSalesRunId);
        Assert.AreNotEqual(run, newRun);
        await LiveSystem.UntilAsync(() => system.OnCtc(ctc => ctc.State.Lines.All(l => l.TicketSalesRunId == newRun && l.TicketSalesPerHour == 0)), "CTC adopts the new run's zero snapshot.");
        for (int second = 610; second <= 720; second += 10) await Clock(start + TimeSpan.FromSeconds(second));
        await LiveSystem.UntilAsync(() => system.OnTrackModel(track => track.TicketLedger.ProcessedIntervals == 2), "the new run counts its own minutes from zero.");
        await LiveSystem.UntilAsync(() => AllLinesMatchAsync(system), "CTC follows the new run.");
        Assert.IsGreaterThan(0, await system.OnCtc(ctc => ctc.State.Lines.Sum(l => l.TicketSalesPerHour)));
    }

    [TestMethod]
    public async Task WithTheLaunchersClock_SalesAccumulateAt10x_StopWhilePaused_AndResetSystemReturnsCtcToZero()
    {
        await using var system = new LiveSystem();
        string clockPipe = system.TrackModelPipe + ".Clock"; // where the isolated Track Model confirms its reset
        await system.StartCtcAsync(clockPipe: clockPipe);
        await system.StartTrackModelAsync(allLines: true, prepare: track => track.EnableSimulatedTicketSales(new Random(5)));
        var clock = new SimulationClockHost(
            new SimulationClockEndpoints(
                clockPipe,
                [("CTC", system.CtcPipe), ("Track Model", system.TrackModelPipe)],
                [new SystemResetTarget("CTC", system.CtcPipe), new SystemResetTarget("Track Model", system.TrackModelPipe)],
                SingleInstanceMutexName: null),
            resetTimeout: TimeSpan.FromSeconds(30));
        using var clockStop = new CancellationTokenSource();
        var clockRun = Task.Run(() => clock.RunAsync(clockStop.Token));
        Task Control(SimulationClockCommand command, double? speed = null) =>
            NamedPipeTransport.SendAsync(clockPipe, new SimulationTimeControlMessage { Command = command, SpeedMultiplier = speed });

        try
        {
            await LiveSystem.UntilAsync(() => system.OnCtc(ctc => ctc.State.SystemTimeReceivedAtUtc is not null && ctc.State.FindLine("Green")?.TicketSalesRunId.Length > 0),
                "CTC has the clock and the Track Model's first snapshot.", TimeSpan.FromSeconds(30));
            await Task.Delay(1000);
            Assert.AreEqual(0, await system.OnTrackModel(track => track.TicketLedger.ProcessedIntervals), "A paused clock sells nothing.");
            Assert.AreEqual(0, await system.OnCtc(ctc => ctc.State.Lines.Sum(l => l.TicketSalesPerHour)), "Zero throughput at start-up.");

            await Control(SimulationClockCommand.SetSpeed, 10);
            await Control(SimulationClockCommand.Run);
            await LiveSystem.UntilAsync(() => system.OnTrackModel(track => track.TicketLedger.ProcessedIntervals >= 2),
                "two simulated minutes pass (about 12 s at 10x).", TimeSpan.FromSeconds(60));
            await Control(SimulationClockCommand.Pause);
            await Task.Delay(1000);

            // Generation followed SIMULATED time: one interval per elapsed simulated minute.
            var (elapsed, intervals) = await system.OnTrackModel(track => (track.TicketLedger.Elapsed, track.TicketLedger.ProcessedIntervals));
            Assert.AreEqual((long)(elapsed.Ticks / TimeSpan.FromMinutes(1).Ticks), intervals);
            await LiveSystem.UntilAsync(() => AllLinesMatchAsync(system), "CTC shows the Track Model's sales.");
            Assert.IsGreaterThan(0, await system.OnCtc(ctc => ctc.State.Lines.Sum(l => l.TicketSalesPerHour)));

            // Paused: no generation, no expiry.
            var frozen = await system.OnCtc(ctc => ctc.State.Lines.ToDictionary(l => l.LineId, l => l.TicketSalesPerHour));
            await Task.Delay(2000);
            Assert.AreEqual(intervals, await system.OnTrackModel(track => track.TicketLedger.ProcessedIntervals));
            Assert.AreEqual(elapsed, await system.OnTrackModel(track => track.TicketLedger.Elapsed));
            CollectionAssert.AreEquivalent(frozen, await system.OnCtc(ctc => ctc.State.Lines.ToDictionary(l => l.LineId, l => l.TicketSalesPerHour)));

            // Reset System, as CTC's button requests it.
            string run = await system.OnTrackModel(track => track.TicketSalesRunId);
            await Control(SimulationClockCommand.ResetSystem);
            await LiveSystem.UntilAsync(() => Task.FromResult(clock.SystemReset is { Stage: not SystemResetStage.InProgress }), "the reset finishes.", TimeSpan.FromSeconds(60));
            Assert.AreEqual(SystemResetStage.Completed, clock.SystemReset!.Stage, clock.SystemReset.Detail);
            await LiveSystem.UntilAsync(() => system.OnCtc(ctc => ctc.State.Lines.All(l => l.TicketSalesPerHour == 0 && l.StationTicketSalesPerHour.Values.All(v => v == 0))),
                "CTC shows zero throughput after the reset.");
            Assert.AreNotEqual(run, await system.OnTrackModel(track => track.TicketSalesRunId), "The Track Model started a new run.");
            Assert.AreEqual(0, await system.OnTrackModel(track => track.TicketLedger.ProcessedIntervals));

            // The clock jumped back to its start time (a timeline change): no sales for that jump. Running again sells from zero.
            await Control(SimulationClockCommand.SetSpeed, 10);
            await Control(SimulationClockCommand.Run);
            await LiveSystem.UntilAsync(() => system.OnTrackModel(track => track.TicketLedger.ProcessedIntervals >= 1),
                "the new run's first simulated minute passes.", TimeSpan.FromSeconds(60));
            await Control(SimulationClockCommand.Pause);
            await Task.Delay(1000);
            var restarted = await system.OnTrackModel(track => (track.TicketLedger.Elapsed, track.TicketLedger.ProcessedIntervals));
            Assert.IsLessThan(TimeSpan.FromMinutes(5), restarted.Elapsed, "Only the time run since the reset counts.");
            await LiveSystem.UntilAsync(() => AllLinesMatchAsync(system), "CTC follows the new run.");
        }
        finally
        {
            await clockStop.CancelAsync();
            try { await clockRun; } catch (OperationCanceledException) { }
        }
    }
}
