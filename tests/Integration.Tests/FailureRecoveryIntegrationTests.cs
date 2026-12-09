using System.Collections.Concurrent;
using CTC.Core.Interfaces;
using CTC.Core.Models;
using CTC.Core.Tracking;
using TrainControl.Common.Communication;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;
using TrainController.Abstractions.Outputs;

namespace TrainControl.Integration.Tests;

/// <summary>
/// Integrated failure recovery on real physics: Train 001 is dispatched by CTC and driven by every production
/// module over isolated pipes (CTC, Track Controller with the course deployment and bundled PLC, Track Model,
/// Train Model physics and the software Train Controller). Failures are injected and cleared exactly as the
/// Track Model's (or Train Model's) failure controls do it; nothing moves the train, sets a position or a
/// velocity, injects authority or edits CTC's plan. The harness only observes.
/// </summary>
/// <remarks>
/// <para>Route (Green Line, from the yard): GREEN-63 .. GREEN-76, 1600 m, no switches, signals or crossings.
/// Glenbury (GREEN-65) and Dormont (GREEN-73) are intermediate stops; GREEN-76 is the destination.</para>
/// <para>Each test asserts that during the failure the train stops short of the affected block (never enters it),
/// that CTC never attributes the fault's occupancy to the train, and that after the repair authority returns through
/// the normal CTC → Track Controller → Track Model → Train Model → Train Controller path, braking releases, traction
/// is commanded, the train physically moves again and completes its ORIGINAL plan without a redispatch, re-plan or reset.</para>
/// </remarks>
[TestClass]
public sealed partial class FailureRecoveryIntegrationTests
{
    internal static readonly string[] Route =
    [
        "GREEN-63", "GREEN-64", "GREEN-65", "GREEN-66", "GREEN-67", "GREEN-68", "GREEN-69",
        "GREEN-70", "GREEN-71", "GREEN-72", "GREEN-73", "GREEN-74", "GREEN-75", "GREEN-76",
    ];

    private const string Destination = "GREEN-76";

    /// <summary>A timed block of the schedule: seconds after departure and dwell.</summary>
    internal sealed record Stop(string BlockId, double ArrivalSeconds, double DwellSeconds = 0);

    /// <summary>
    /// Glenbury and Dormont (20 s dwell each) and the destination: feasible at the Green Line's limits with margin.
    /// (A 0 s dwell makes CTC re-plan the departure while the train is still braking into the platform; its existing
    /// cancel-then-reissue then gives the moving train a momentary zero. That pre-existing behavior is outside failure recovery.)
    /// </summary>
    internal static readonly Stop[] StandardStops = [new("GREEN-65", 45, 20), new("GREEN-73", 200, 20), new(Destination, 270)];

    /// <summary>Only the destination: one movement from the yard to GREEN-76.</summary>
    internal static readonly Stop[] DirectStops = [new(Destination, 260)];

    /// <summary>The same stops, 2.25x faster in simulated time (for the 1x clock): still within every block's limit.</summary>
    internal static readonly Stop[] FastStops = [new("GREEN-65", 20, 10), new("GREEN-73", 125, 10), new(Destination, 180)];

    internal static ScheduledTrain ScheduledTrainOf(Stop[] stops, string trainId = "001", double departureOffsetSeconds = 0, string[]? route = null)
    {
        route ??= Route;
        var departs = DispatchedRun.Departure + TimeSpan.FromSeconds(departureOffsetSeconds);
        var scheduled = new ScheduledTrain { TrainId = trainId, LineId = "Green" };
        foreach (string block in route)
        {
            var stop = stops.FirstOrDefault(candidate => candidate.BlockId == block);
            scheduled.Route.Add(new ScheduledRouteBlock
            {
                BlockId = block,
                ArrivalTime = block == route[0] ? departs : stop is null ? null : departs + TimeSpan.FromSeconds(stop.ArrivalSeconds),
                DwellTime = TimeSpan.FromSeconds(stop?.DwellSeconds ?? 0),
            });
        }

        return scheduled;
    }

    internal static Func<CTC.Core.Services.CTCService, IReadOnlyList<ScheduledTrain>> ScheduleOf(Stop[] stops) => _ => [ScheduledTrainOf(stops)];

    // =====================================================================================================
    // Observation helpers (read-only: the harness inspects state, production modules keep their boundaries)
    // =====================================================================================================

    /// <summary>Samples every module every 50 ms (wall) and keeps a history for safety assertions and a readable log.</summary>
    internal sealed class Observer : IAsyncDisposable
    {
        private readonly DispatchedRun _run;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        private readonly List<string> _log = [];
        private string _lastLine = string.Empty;
        private DateTime _nextLog = DateTime.MinValue;

        public Observer(DispatchedRun run, params string[] trainIds)
        {
            _run = run;
            TrainIds = trainIds.Length == 0 ? ["001"] : trainIds;
            run.System.OnCtc(ctc =>
            {
                ctc.StateChanged += (_, e) =>
                {
                    if (e.Kind is CtcStateChangeKind.MovementRequestUpdated or CtcStateChangeKind.TrainMovementPhaseChanged or CtcStateChangeKind.TrainTrackingStatusChanged
                        && e.Message is { Length: > 0 } message)
                    {
                        Console.WriteLine($"[{run.Clock.Now:hh\\:mm\\:ss\\.f}] CTC: {message}");
                    }
                };
                return 0;
            }).GetAwaiter().GetResult();
            _loop = Task.Run(LoopAsync);
        }

        private readonly Dictionary<string, int> _ebSeen = new(StringComparer.Ordinal);

        public string[] TrainIds { get; }

        /// <summary>Blocks whose failure is currently injected (maintained by the test).</summary>
        public ConcurrentDictionary<string, string> ActiveFaults { get; } = new();

        /// <summary>Safety violations seen (a train physically inside a faulted block it entered after the fault, two trains in one block, ...).</summary>
        public ConcurrentQueue<string> Violations { get; } = new();

        /// <summary>Every CTC location (train, block) in order.</summary>
        public ConcurrentDictionary<string, List<string>> CtcBlocks { get; } = new();

        /// <summary>Every distinct "phase@stop" CTC reported for each train, in order (e.g. "Dwelling@GREEN-73").</summary>
        public ConcurrentDictionary<string, List<string>> Phases { get; } = new();

        /// <summary>Blocks each train physically occupied at the moment a fault was injected (it may legitimately stay there).</summary>
        public ConcurrentDictionary<string, HashSet<string>> OccupiedAtInjection { get; } = new();

        public int Samples;

        /// <summary>Train Controller commands sent before each train's front first entered <see cref="Destinations"/>.</summary>
        public ConcurrentDictionary<string, int> SentBeforeDestination { get; } = new();

        /// <summary>Destination block per train (default GREEN-76).</summary>
        public ConcurrentDictionary<string, string> Destinations { get; } = new();

        private async Task LoopAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    await SampleAsync();
                    await Task.Delay(50, _stop.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Module shutting down; keep sampling until disposed.
                    await Task.Delay(50);
                }
            }
        }

        private async Task SampleAsync()
        {
            var system = _run.System;
            var footprints = await system.OnTrackModel(track => TrainIds.ToDictionary(id => id, id => track.FindTrackedTrain(id)?.OccupiedBlockIds.ToArray() ?? []));
            var ctc = await system.OnCtc(service => TrainIds.ToDictionary(id => id, id => service.State.FindDispatchedTrain(id) is { } train
                ? (train.CurrentBlockId, train.LocationTracking.State, train.Phase, Stop: train.CurrentStop?.BlockId ?? string.Empty, Request: train.MovementRequest?.Plan.TargetBlockId, Auth: train.MovementRequest?.AuthorizedAuthorityMeters ?? 0, Path: string.Join(",", train.MovementRequest?.Plan.PathBlockIds ?? []), Limit: train.AuthorityLimitRouteIndex, End: train.MovementEndRouteIndex)
                : (string.Empty, TrainTrackingState.Lost, TrainMovementPhase.EnRoute, string.Empty, null, 0d, string.Empty, -1, -1)));
            var grants = system.Wayside!.LatestSnapshot.Authorizations.Where(block => block.AuthorizedAuthorityMeters > 0).Select(block => block.Request!).ToArray();
            Interlocked.Increment(ref Samples);

            foreach (string id in TrainIds)
            {
                var blocks = CtcBlocks.GetOrAdd(id, _ => []);
                lock (blocks)
                {
                    if (ctc[id].CurrentBlockId.Length > 0 && (blocks.Count == 0 || blocks[^1] != ctc[id].CurrentBlockId)) blocks.Add(ctc[id].CurrentBlockId);
                }

                var phases = Phases.GetOrAdd(id, _ => []);
                lock (phases)
                {
                    string phase = $"{ctc[id].Phase}@{ctc[id].Stop}";
                    if (ctc[id].CurrentBlockId.Length > 0 && (phases.Count == 0 || phases[^1] != phase)) phases.Add(phase);
                }

                if (grants.Count(request => request.TrainId == id) > 1)
                {
                    Violations.Enqueue($"Train {id} holds two granted wayside requests at once: {string.Join(", ", grants.Where(request => request.TrainId == id).Select(request => request.TargetBlockId + "/" + request.RequestId))}.");
                }

                foreach (string block in footprints[id])
                {
                    if (ActiveFaults.TryGetValue(block, out string? fault)
                        && !(OccupiedAtInjection.TryGetValue(id, out var before) && before.Contains(block)))
                    {
                        Violations.Enqueue($"Train {id} physically entered {block} while it had a {fault}.");
                    }
                }

                foreach (string other in TrainIds.Where(other => string.CompareOrdinal(other, id) > 0))
                {
                    if (footprints[id].Intersect(footprints[other]).FirstOrDefault() is { } shared)
                    {
                        Violations.Enqueue($"Trains {id} and {other} both occupy {shared}.");
                    }
                }
            }

            // Every emergency-brake command, the moment it is seen, with what each module holds.
            var sent = _run.TrainController.Sink.Sent.ToArray();
            foreach (string id in TrainIds)
            {
                // The footprint lists the rear first: the front has entered once the destination appears in it.
                string destination = Destinations.GetValueOrDefault(id, Destination);
                if (!SentBeforeDestination.ContainsKey(id) && footprints[id].Contains(destination))
                {
                    SentBeforeDestination[id] = sent.Length;
                    Console.WriteLine($"[{_run.Clock.Now:hh\\:mm\\:ss\\.f}] {id}'s front enters its destination {destination}.");
                }
            }

            foreach (string id in TrainIds)
            {
                int ebCount = sent.Count(command => command.TrainId == id && command.EmergencyBrakeCommand);
                if (ebCount > _ebSeen.GetValueOrDefault(id))
                {
                    _ebSeen[id] = ebCount;
                    var state = await _run.TrainModel.StateAsync(id);
                    var c = ctc[id];
                    var waysides = string.Join(", ", system.Wayside!.LatestSnapshot.Authorizations.Where(block => block.Request?.TrainId == id)
                        .Select(block => $"{block.BlockId}:{block.Request!.RequestId[..6]}={block.AuthorizedAuthorityMeters:0}"));
                    Console.WriteLine($"[{_run.Clock.Now:hh\\:mm\\:ss\\.f}] EB #{ebCount} {id}: TM pos {state?.PositionMeters:0.0} v {state?.VelocityMetersPerSecond:0.0} auth {state?.CommandedAuthorityMeters:0} "
                        + $"[{string.Join("+", footprints[id])}] | CTC {c.CurrentBlockId} req {c.Request}->{c.Path} auth {c.Auth:0} | wayside {waysides} | {ControllerOutput(_run, id)?.Display.EmergencyBrakeCauses}");
                }
            }

            if (DateTime.UtcNow >= _nextLog)
            {
                _nextLog = DateTime.UtcNow.AddSeconds(2);
                var parts = new List<string>();
                foreach (string id in TrainIds)
                {
                    var state = await _run.TrainModel.StateAsync(id);
                    var command = _run.TrainController.Sink.Sent.LastOrDefault(sent => sent.TrainId == id);
                    var c = ctc[id];
                    parts.Add($"{id}: TM pos {state?.PositionMeters:0} v {state?.VelocityMetersPerSecond:0.0} auth {state?.CommandedAuthorityMeters:0} cmdV {state?.CommandedSpeedMetersPerSecond:0.0} "
                        + $"[{string.Join("+", footprints[id])}] | CTC {c.CurrentBlockId} {c.State} {c.Phase} req {c.Request}->{c.Path} auth {c.Auth:0} seg {c.Limit}/{c.End} "
                        + $"| TC P {command?.PowerCommandWatts:0} sb {command?.ServiceBrakeCommand} eb {command?.EmergencyBrakeCommand}"
                        + (ControllerOutput(_run, id) is { } output && (output.Commands.EmergencyBrakeCommand || output.IsFailSafe || output.Display.Failures != ControllerFailure.None)
                            ? $" [EB {output.Display.EmergencyBrakeCauses} failures {output.Display.Failures} failsafe {output.IsFailSafe} {output.Display.FaultReason} {string.Join("; ", output.Display.Alerts)}]"
                            : string.Empty));
                }

                string line = $"[{_run.Clock.Now:hh\\:mm\\:ss}] " + string.Join(" || ", parts);
                if (line != _lastLine)
                {
                    _lastLine = line;
                    lock (_log) _log.Add(line);
                    Console.WriteLine(line);
                }
            }
        }

        /// <summary>Records what each train occupies right now and then marks <paramref name="blockId"/> faulted.</summary>
        public async Task MarkFaultAsync(string blockId, string description)
        {
            var footprints = await _run.System.OnTrackModel(track => TrainIds.ToDictionary(id => id, id => track.FindTrackedTrain(id)?.OccupiedBlockIds.ToArray() ?? []));
            foreach (var (id, blocks) in footprints)
            {
                OccupiedAtInjection.AddOrUpdate(id, _ => [.. blocks], (_, set) => { set.UnionWith(blocks); return set; });
            }

            ActiveFaults[blockId] = description;
        }

        public void ClearFault(string blockId) => ActiveFaults.TryRemove(blockId, out _);

        public string[] PhaseHistory(string trainId = "001")
        {
            var phases = Phases.GetOrAdd(trainId, _ => []);
            lock (phases) return [.. phases];
        }

        public string[] Ctc(string trainId = "001")
        {
            var blocks = CtcBlocks.GetOrAdd(trainId, _ => []);
            lock (blocks) return [.. blocks];
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            try
            {
                await _loop;
            }
            catch (Exception)
            {
            }

            _stop.Dispose();
        }
    }

    public enum TrackFault
    {
        BrokenRail,
        TrackCircuit,
        Power,
    }

    internal static Task InjectAsync(LiveSystem system, string blockId, TrackFault? fault) =>
        system.SendToTrackModelAsync(new TrackModelFailureCommandMessage
        {
            BlockId = blockId,
            BrokenRail = fault == TrackFault.BrokenRail,
            TrackCircuitFailure = fault == TrackFault.TrackCircuit,
            PowerFailure = fault == TrackFault.Power,
        });

    internal static Task<DispatchedTrainState> CtcTrain(DispatchedRun run, string trainId = "001") => run.System.OnCtc(ctc => ctc.State.FindDispatchedTrain(trainId)!);

    internal static async Task<(double Position, double Velocity, double Authority, string Head, string[] Footprint)> PhysicalAsync(DispatchedRun run, string trainId = "001")
    {
        var state = await run.TrainModel.StateAsync(trainId);
        var tracked = await run.System.OnTrackModel(track => track.FindTrackedTrain(trainId));
        return (state?.PositionMeters ?? double.NaN, state?.VelocityMetersPerSecond ?? double.NaN, state?.CommandedAuthorityMeters ?? double.NaN,
            tracked?.HeadBlockId ?? string.Empty, tracked?.OccupiedBlockIds.ToArray() ?? []);
    }

    internal static TrainControllerOutput? ControllerOutput(DispatchedRun run, string trainId = "001") =>
        run.TrainController.Subsystem.Registry.Get(TrainControl.Common.Identity.TrainIdConvention.ToTrainControllerLabel(trainId)).LastOutput;

    /// <summary>CTC tracks the train in <paramref name="blockId"/> with the movement toward its current stop planned (not pending).</summary>
    internal static Task UntilCtcAtAsync(DispatchedRun run, string blockId, TimeSpan timeout, string trainId = "001", bool planned = true) =>
        LiveSystem.UntilAsync(async () => await CtcTrain(run, trainId) is { } train && train.CurrentBlockId == blockId
                && (!planned || (train.Phase == TrainMovementPhase.EnRoute && !train.IsLegSuggestionPending && train.MovementRequest is { IsMovementAuthorized: true })),
            $"CTC tracks Train {trainId} in {blockId}{(planned ? " with its movement planned and granted" : string.Empty)}.", timeout);

    /// <summary>The train is physically standing (below 0.05 m/s) for <paramref name="settle"/> of wall time.</summary>
    internal static async Task UntilStandingAsync(DispatchedRun run, TimeSpan timeout, string because, string trainId = "001", TimeSpan? settle = null)
    {
        DateTime? since = null;
        var hold = settle ?? TimeSpan.FromSeconds(1.5);
        await LiveSystem.UntilAsync(async () =>
            {
                var (_, velocity, _, _, _) = await PhysicalAsync(run, trainId);
                if (velocity > 0.05)
                {
                    since = null;
                    return false;
                }

                since ??= DateTime.UtcNow;
                return DateTime.UtcNow - since >= hold;
            },
            because, timeout);
    }

    /// <summary>The Train Controller is commanding positive traction with no brake, sent after <paramref name="sentBefore"/> commands.</summary>
    internal static Task UntilTractionAsync(DispatchedRun run, int sentBefore, TimeSpan timeout, string because, string trainId = "001") =>
        LiveSystem.UntilAsync(() => Task.FromResult(run.TrainController.Sink.Sent.Skip(sentBefore)
                .Any(command => command.TrainId == trainId && command.PowerCommandWatts > 0 && !command.ServiceBrakeCommand && !command.EmergencyBrakeCommand)),
            because, timeout);

    /// <summary>
    /// The train completes its plan at the destination: CTC tracks it there (Completed) and the Track Model has its front
    /// there. Completing the service is now followed, on the next clock update, by the automatic return to the yard
    /// (planned FROM the destination, so its route starts there); a train already on that return has completed its plan.
    /// </summary>
    internal static Task UntilDestinationAsync(DispatchedRun run, TimeSpan timeout, string trainId = "001", string destination = Destination) =>
        LiveSystem.UntilAsync(async () => await CtcTrain(run, trainId) is { } train && train.ActiveRouteBlockIds.Count > 0
                && ((train.Phase == TrainMovementPhase.Completed && train.CurrentBlockId == destination && (await PhysicalAsync(run, trainId)).Head == destination)
                    || (train.Purpose == TrainMovementPurpose.ReturnToYard && train.ActiveRouteBlockIds[0] == destination)),
            $"Train {trainId} completes its original plan at {destination}.", timeout);

    internal static bool NoGrantInto(LiveSystem system, string blockId) =>
        !system.Wayside!.LatestSnapshot.Authorizations.Any(block => block.AuthorizedAuthorityMeters > 0 && (block.Request!.PathBlockIds.Contains(blockId) || block.BlockId == blockId));

    internal static bool GrantInto(LiveSystem system, string blockId) =>
        system.Wayside!.LatestSnapshot.Authorizations.Any(block => block.AuthorizedAuthorityMeters > 0 && block.Request!.PathBlockIds.Contains(blockId));

    /// <summary>
    /// What every recovery test asserts once the train is standing short of an injected track fault: it never entered the
    /// block, CTC never attributed the fault's occupancy to it, and nothing grants authority into the block.
    /// </summary>
    internal static async Task AssertHeldShortOfAsync(DispatchedRun run, Observer observer, string faultBlock, string trainId = "001", bool faultReportsOccupancy = true)
    {
        var physical = await PhysicalAsync(run, trainId);
        var train = await CtcTrain(run, trainId);
        int faultIndex = Route.ToList().IndexOf(faultBlock);
        CollectionAssert.DoesNotContain(physical.Footprint, faultBlock, $"Train {trainId} stopped short of {faultBlock} (footprint {string.Join("+", physical.Footprint)}).");
        Assert.AreNotEqual(faultBlock, train.CurrentBlockId, "CTC never attributes the fault's occupancy to the train.");
        Assert.IsLessThan(faultIndex, train.ActiveRouteIndex, "CTC has not advanced the train into or beyond the faulted block.");
        if (faultReportsOccupancy)
        {
            Assert.AreEqual(OccupancyState.Occupied, await run.System.OnCtc(ctc => ctc.State.FindBlock(faultBlock)!.Occupancy), "CTC sees the faulted block as occupied (unsafe).");
        }

        Assert.IsTrue(NoGrantInto(run.System, faultBlock), "The Track Controller grants no authority into the faulted block.");
        Assert.IsFalse(run.System.CtcSent!.Delivered.OfType<MovementSuggestionMessage>().Any(message => message.IsActive && message.TrainId == trainId && message.TargetBlockId == faultBlock),
            "CTC never requested a movement from the faulted block.");
        Assert.IsEmpty(observer.Violations, string.Join(" | ", observer.Violations));
    }

    /// <summary>After a repair: authority returns, braking releases, traction is commanded and the train moves again.</summary>
    internal static async Task AssertResumesAsync(DispatchedRun run, string nextBlock, int sentBefore, TimeSpan timeout, string trainId = "001")
    {
        await LiveSystem.UntilAsync(() => Task.FromResult(GrantInto(run.System, nextBlock)), $"the Track Controller grants Train {trainId} authority into {nextBlock} again.", timeout);
        await UntilTractionAsync(run, sentBefore, timeout, $"the Train Controller releases its brakes and commands traction for Train {trainId}.", trainId);
        double start = (await PhysicalAsync(run, trainId)).Position;
        await LiveSystem.UntilAsync(async () => (await PhysicalAsync(run, trainId)) is { Velocity: > 0.5 } now && now.Position > start + 2,
            $"Train {trainId} physically moves again.", timeout);
        var output = ControllerOutput(run, trainId)!;
        Assert.AreEqual(EmergencyBrakeCause.None, output.Display.EmergencyBrakeCauses, "No emergency-brake cause remains latched.");
    }

    // =====================================================================================================
    // Scenarios A, B, C (and J): a track fault ahead of a moving train
    // =====================================================================================================

    /// <summary>
    /// The train departs Glenbury (its movement toward Dormont planned with nothing unsafe ahead), then <paramref name="fault"/>
    /// appears in GREEN-69, 200+ m ahead. It must stop short, wait, and after the repair continue through Dormont to GREEN-76.
    /// </summary>
    private static async Task FaultAheadOfAMovingTrainAsync(TrackFault fault, double clockMultiplier, Stop[]? stops = null)
    {
        const string faultBlock = "GREEN-69";
        double scale = 5 / clockMultiplier;
        var timeout = TimeSpan.FromSeconds(Math.Max(40, 60 * scale));
        await using var run = await DispatchedRun.StartAsync("Green", Route, schedule: ScheduleOf(stops ?? StandardStops), clockMultiplier: clockMultiplier);
        await using var observer = new Observer(run);

        // 1-4. Dispatched and moving under valid speed and authority; past Glenbury with its next movement planned.
        await UntilTractionAsync(run, 0, TimeSpan.FromSeconds(20), "the Train Controller commands traction after the dispatch.");
        await UntilCtcAtAsync(run, "GREEN-66", timeout);
        var before = await CtcTrain(run);
        Assert.AreEqual("GREEN-73", before.CurrentStop!.BlockId, "The train has departed Glenbury toward Dormont.");
        Assert.AreEqual(Route.Length - 1, before.MovementEndRouteIndex, "Nothing ahead was unsafe when the movement was planned: it may reach the destination.");
        var dormont = before.CurrentStop;
        var scheduledArrival = dormont.ArrivalTime;

        // 5. The fault appears ahead of the moving train.
        Assert.IsGreaterThan(0.5, (await PhysicalAsync(run)).Velocity, "The train is moving when the fault appears.");
        int sentAtInjection = run.TrainController.Sink.Sent.Count;
        await observer.MarkFaultAsync(faultBlock, fault.ToString());
        await InjectAsync(run.System, faultBlock, fault);

        // 6-7. The Track Model reports it (anonymous occupancy); the wayside withholds authority into it.
        await LiveSystem.UntilAsync(() => run.System.OnCtc(ctc => ctc.State.FindBlock(faultBlock)!.Occupancy == OccupancyState.Occupied), "the fault reaches CTC as occupancy.");
        await LiveSystem.UntilAsync(() => Task.FromResult(NoGrantInto(run.System, faultBlock)), "no authority reaches the faulted block.");

        // 8-9. The train stops short; CTC keeps it where it is.
        await UntilStandingAsync(run, timeout, "the train stops before the faulted block.");
        await Task.Delay(TimeSpan.FromSeconds(2 * scale));
        await AssertHeldShortOfAsync(run, observer, faultBlock);
        var held = await CtcTrain(run);
        Assert.AreNotEqual(TrainTrackingState.Lost, held.LocationTracking.State, "CTC does not lose the train while it waits.");
        Assert.AreEqual("GREEN-73", held.CurrentStop!.BlockId, "The plan still leads to Dormont.");
        Assert.AreEqual(scheduledArrival, held.CurrentStop.ArrivalTime);

        // 10-14. Repaired: authority returns through the normal path and the train moves again.
        int sentBefore = run.TrainController.Sink.Sent.Count;
        await InjectAsync(run.System, faultBlock, null);
        observer.ClearFault(faultBlock);
        await AssertResumesAsync(run, faultBlock, sentBefore, timeout);

        // 15. The ORIGINAL plan is completed: through Dormont to GREEN-76.
        await UntilDestinationAsync(run, TimeSpan.FromSeconds(Math.Max(60, 120 * scale)));
        await LiveSystem.UntilAsync(() => Task.FromResult(observer.Ctc().Contains(Destination)), "the observer has sampled the arrival.");
        await Task.Delay(TimeSpan.FromSeconds(3)); // the train comes to rest at its destination (or starts its yard return)
        string[] observed = observer.Ctc();
        Console.WriteLine("CTC path: " + string.Join(" -> ", observed));

        // The original plan's path, up to the destination; afterwards the train continues on its automatic yard return.
        string[] ctcPath = observed[..(Array.IndexOf(observed, Destination) + 1)];
        CollectionAssert.AreEqual(Route.SkipWhile(block => block != ctcPath[0]).ToArray(), ctcPath, "CTC followed the train block by block, never skipping or revisiting one.");
        Assert.IsEmpty(observer.Violations, string.Join(" | ", observer.Violations));
        Assert.AreEqual(1, run.System.CtcSent!.Delivered.OfType<TrainDispatchRequestMessage>().Select(message => message.TrainId).Distinct().Count(), "No redispatch.");
        await AssertOriginalPlanCompletedAsync(run, observer, sentAtInjection, sentBefore);
        var final = await CtcTrain(run);
        Assert.AreEqual(TrainTrackingState.Tracking, final.LocationTracking.State, "Tracking is not left uncertain or lost.");
    }

    /// <summary>
    /// Dormont was registered as a stop on the way, and no emergency brake was commanded outside the failure itself (before the
    /// fault appeared, or at any time after the repair).
    /// </summary>
    internal static async Task AssertOriginalPlanCompletedAsync(DispatchedRun run, Observer observer, int sentAtInjection, int sentAtRepair, string trainId = "001", string intermediateStop = "GREEN-73")
    {
        await LiveSystem.UntilAsync(() => Task.FromResult(observer.SentBeforeDestination.ContainsKey(trainId)), "the observer has sampled the destination entry.");
        string[] phases = observer.PhaseHistory(trainId);
        Console.WriteLine($"CTC phases of {trainId}: " + string.Join(" -> ", phases));
        Assert.IsTrue(phases.Any(phase => phase == $"Dwelling@{intermediateStop}" || phase == $"Arrived@{intermediateStop}"), $"CTC registered the intermediate stop {intermediateStop}.");
        var sent = run.TrainController.Sink.Sent.Where(command => command.TrainId == trainId).ToArray();
        var all = run.TrainController.Sink.Sent.ToArray();
        Assert.IsFalse(all.Take(sentAtInjection).Any(command => command.TrainId == trainId && command.EmergencyBrakeCommand), "No emergency brake before the failure.");

        // Up to the front's entry into the destination block. (On entering it CTC completes the plan and cancels the request
        // while the train may still be rolling to its stop: pre-existing behavior, outside failure recovery; reported below.)
        Assert.IsTrue(observer.SentBeforeDestination.TryGetValue(trainId, out int atDestination), "The observer saw the destination entry.");
        Assert.IsFalse(all.Take(atDestination).Skip(sentAtRepair).Any(command => command.TrainId == trainId && command.EmergencyBrakeCommand), "No emergency brake after the repair (no false zero while resuming).");
        int atArrival = all.Skip(atDestination).Count(command => command.TrainId == trainId && command.EmergencyBrakeCommand);
        Console.WriteLine($"Emergency-brake commands after entering the destination: {atArrival}.");
        Assert.IsNotEmpty(sent);
    }

    [TestMethod]
    [Timeout(300_000, CooperativeCancellation = true)]
    public Task A_BrokenRailAheadOfAMovingTrain_StopsShort_ThenResumesAndCompletesItsRoute() => FaultAheadOfAMovingTrainAsync(TrackFault.BrokenRail, 5);

    [TestMethod]
    [Timeout(300_000, CooperativeCancellation = true)]
    public Task B_TrackCircuitFailureAhead_IsNeverTakenForTheTrain_ThenTheTrainResumes() => FaultAheadOfAMovingTrainAsync(TrackFault.TrackCircuit, 5);

    [TestMethod]
    [Timeout(300_000, CooperativeCancellation = true)]
    public Task C_PowerFailureAhead_RestrictsMovement_UntilPowerAndFeedbackReturn() => FaultAheadOfAMovingTrainAsync(TrackFault.Power, 5);

    // =====================================================================================================
    // Scenario E: the obstruction is there before the movement's authority is first calculated
    // =====================================================================================================

    /// <param name="obstruction">The block failed before the dispatch.</param>
    private static async Task ObstructionBeforeTheMovementAsync(string obstruction)
    {
        var timeout = TimeSpan.FromSeconds(60);
        await using var run = await DispatchedRun.StartAsync("Green", Route, schedule: ScheduleOf(DirectStops),
            prepareTrack: track => track.ApplyFailures(new TrackModelFailureCommandMessage { BlockId = obstruction, BrokenRail = true }));
        await using var observer = new Observer(run);
        await observer.MarkFaultAsync(obstruction, "broken rail present at dispatch");

        int obstructionIndex = Route.ToList().IndexOf(obstruction);
        var released = await CtcTrain(run);
        Assert.AreEqual(obstructionIndex - 1, released.MovementEndRouteIndex, "The first movement's authority was calculated up to the obstruction.");
        await LiveSystem.UntilAsync(async () => (await CtcTrain(run)).MovementRequest is { } request && request.Plan.PathBlockIds.Count == obstructionIndex - 1,
            "CTC requests authority only up to the obstruction.");

        await UntilStandingAsync(run, timeout, "the train stands short of the obstruction.", settle: TimeSpan.FromSeconds(3));
        await AssertHeldShortOfAsync(run, observer, obstruction);
        Assert.AreEqual(Route[obstructionIndex - 1], (await PhysicalAsync(run)).Head, "The train used the shortened authority up to the obstruction.");

        int sentBefore = run.TrainController.Sink.Sent.Count;
        await InjectAsync(run.System, obstruction, null);
        observer.ClearFault(obstruction);

        // CTC reassesses the remaining route without a dispatcher re-plan and requests the additional authority.
        await LiveSystem.UntilAsync(async () => (await CtcTrain(run)).MovementRequest is { } request && request.Plan.PathBlockIds.Contains(obstruction),
            "CTC requests authority beyond the cleared obstruction.", timeout);
        await AssertResumesAsync(run, obstruction, sentBefore, timeout);
        await UntilDestinationAsync(run, TimeSpan.FromSeconds(120));
        Assert.IsEmpty(observer.Violations, string.Join(" | ", observer.Violations));
    }

    [TestMethod]
    [Timeout(300_000, CooperativeCancellation = true)]
    public Task E1_ObstructionBeforeTheFirstMovement_ShortenedAuthority_IsExtendedOnceItClears() => ObstructionBeforeTheMovementAsync("GREEN-66");

    [TestMethod]
    [Timeout(300_000, CooperativeCancellation = true)]
    public Task E2_ObstructionRightAfterTheStartBlock_NoUsableAuthority_IsExtendedOnceItClears() => ObstructionBeforeTheMovementAsync("GREEN-64");

    // =====================================================================================================
    // Scenario D: maintenance closure and reopening through CTC
    // =====================================================================================================

    [TestMethod]
    [Timeout(300_000, CooperativeCancellation = true)]
    public async Task D_MaintenanceClosureAhead_IsConfirmed_TheTrainWaits_AndReopeningLetsItContinue()
    {
        const string closed = "GREEN-69";
        var timeout = TimeSpan.FromSeconds(60);
        await using var run = await DispatchedRun.StartAsync("Green", Route, schedule: ScheduleOf(StandardStops));
        await using var observer = new Observer(run);
        await UntilCtcAtAsync(run, "GREEN-66", timeout);
        int sentAtInjection = run.TrainController.Sink.Sent.Count;

        // The dispatcher closes the block through CTC; the Track Controller confirms the closure.
        await observer.MarkFaultAsync(closed, "maintenance closure");
        await run.System.OnCtcAsync(ctc => ctc.CloseBlockAsync(closed));
        await LiveSystem.UntilAsync(() => run.System.OnCtc(ctc => ctc.State.FindBlock(closed)!.ConfirmedMaintenanceState == MaintenanceState.Closed),
            "the Track Controller confirms the closure to CTC.");
        await LiveSystem.UntilAsync(() => Task.FromResult(NoGrantInto(run.System, closed)), "no authority reaches the closed block.");

        await UntilStandingAsync(run, timeout, "the train waits short of the closed block.");
        await Task.Delay(TimeSpan.FromSeconds(2));
        await AssertHeldShortOfAsync(run, observer, closed, faultReportsOccupancy: false);

        // Reopened through CTC: confirmed open, authority returns, the train continues.
        int sentAtRepair = run.TrainController.Sink.Sent.Count;
        await run.System.OnCtcAsync(ctc => ctc.ReopenBlockAsync(closed));
        await LiveSystem.UntilAsync(() => run.System.OnCtc(ctc => ctc.State.FindBlock(closed)!.ConfirmedMaintenanceState == MaintenanceState.Open),
            "the Track Controller confirms the reopening.");
        observer.ClearFault(closed);
        await AssertResumesAsync(run, closed, sentAtRepair, timeout);
        await UntilDestinationAsync(run, TimeSpan.FromSeconds(120));
        Assert.IsEmpty(observer.Violations, string.Join(" | ", observer.Violations));
        await AssertOriginalPlanCompletedAsync(run, observer, sentAtInjection, sentAtRepair);
    }

    // =====================================================================================================
    // Scenario F: a failure on the block the train occupies
    // =====================================================================================================

    [TestMethod]
    [Timeout(300_000, CooperativeCancellation = true)]
    [DataRow(TrackFault.TrackCircuit)]
    [DataRow(TrackFault.BrokenRail)]
    public async Task F_FailureUnderTheTrain_StopsIt_KeepsItTracked_AndItResumesAfterTheRepair(TrackFault fault)
    {
        const string occupied = "GREEN-66";
        var timeout = TimeSpan.FromSeconds(60);
        await using var run = await DispatchedRun.StartAsync("Green", Route, schedule: ScheduleOf(StandardStops));
        await using var observer = new Observer(run);
        await UntilCtcAtAsync(run, occupied, timeout);
        await LiveSystem.UntilAsync(async () => (await PhysicalAsync(run)).Footprint is [occupied], "the whole train is in GREEN-66.", timeout);

        await InjectAsync(run.System, occupied, fault);
        await LiveSystem.UntilAsync(async () => (await run.TrainModel.StateAsync("001"))!.CommandedAuthorityMeters == 0,
            "the train's track circuit gives it no authority on the failed block.", timeout);
        await UntilStandingAsync(run, timeout, "the train stops on the failed block.");
        await Task.Delay(TimeSpan.FromSeconds(3));

        // Not lost, not duplicated, not moved: CTC keeps it in its block; one train in the Track Model.
        var physical = await PhysicalAsync(run);
        var train = await CtcTrain(run);
        Console.WriteLine($"Held: physical {physical.Head} [{string.Join("+", physical.Footprint)}], CTC {train.CurrentBlockId} {train.LocationTracking.State}: {train.LocationTracking.Explanation}");
        CollectionAssert.Contains(physical.Footprint, train.CurrentBlockId, "CTC's location is a block the train physically occupies.");
        Assert.AreNotEqual(TrainTrackingState.Lost, train.LocationTracking.State, "CTC does not lose the train.");
        Assert.AreEqual(1, await run.System.OnTrackModel(track => track.Layout.Blocks.Count(block => block.IsTrainHead && block.TrainId == "001")), "One train, one head.");
        Assert.AreEqual(0, (await run.TrainModel.StateAsync("001"))!.CommandedAuthorityMeters, "No authority reaches a train on a failed block.");
        Assert.IsEmpty(observer.Violations, string.Join(" | ", observer.Violations));

        int sentAtRepair = run.TrainController.Sink.Sent.Count;
        await InjectAsync(run.System, occupied, null);
        string next = Route[Route.ToList().IndexOf(physical.Head) + 1];
        await AssertResumesAsync(run, next, sentAtRepair, timeout);
        await UntilDestinationAsync(run, TimeSpan.FromSeconds(120));
        Assert.IsEmpty(observer.Violations, string.Join(" | ", observer.Violations));
        // Up to the front's entry into the destination (see AssertOriginalPlanCompletedAsync on the arrival itself).
        await LiveSystem.UntilAsync(() => Task.FromResult(observer.SentBeforeDestination.ContainsKey("001")), "the observer has sampled the destination entry.");
        Assert.IsFalse(run.TrainController.Sink.Sent.Take(observer.SentBeforeDestination["001"]).Skip(sentAtRepair).Any(command => command.EmergencyBrakeCommand), "No emergency brake after the repair.");
    }

    // =====================================================================================================
    // Scenario G: two trains, the follower restricted by the leader's occupancy
    // =====================================================================================================

    [TestMethod]
    [Timeout(420_000, CooperativeCancellation = true)]
    public async Task G_TwoTrains_TheFollowerWaitsBehindTheLeader_AndBothContinueWhenTheWayClears()
    {
        // The follower is Train 003: even-numbered trains are the fleet's Raspberry Pi (Hardware) trains, which hold a
        // fail-safe emergency brake while no Pi is connected.
        string[] followerRoute = Route[..11]; // GREEN-63 .. Dormont (GREEN-73)
        const string faultBlock = "GREEN-72";
        var timeout = TimeSpan.FromSeconds(90);
        await using var run = await DispatchedRun.StartAsync("Green", Route, schedule: _ =>
            [ScheduledTrainOf(StandardStops), ScheduledTrainOf([new("GREEN-65", 45, 20), new("GREEN-73", 200)], "003", departureOffsetSeconds: 40, route: followerRoute)]);
        run.TrainController.Subsystem.Registry.Get("TRAIN-003").SetEngineerSettings(kp: 20_000, ki: 0);
        await using var observer = new Observer(run, "001", "003");

        // The leader is stopped ahead by a fault.
        await UntilCtcAtAsync(run, "GREEN-68", timeout);
        await observer.MarkFaultAsync(faultBlock, "broken rail");
        await InjectAsync(run.System, faultBlock, TrackFault.BrokenRail);

        // The follower is dispatched once the yard entry is clear and closes up behind the standing leader.
        await LiveSystem.UntilAsync(async () => (await run.System.OnCtc(ctc => ctc.State.FindDispatchedTrain("003")))?.ReleaseStatus == TrainReleaseStatus.DetectedOnTrack,
            "CTC dispatches the follower.", timeout);
        await UntilStandingAsync(run, timeout, "the leader stands short of the fault.");
        await LiveSystem.UntilAsync(async () => (await PhysicalAsync(run, "003")).Position > 50, "the follower moves off.", timeout);
        await UntilStandingAsync(run, timeout, "the follower stands behind the leader.", "003", TimeSpan.FromSeconds(3));
        await AssertHeldShortOfAsync(run, observer, faultBlock);

        var leader = await PhysicalAsync(run, "001");
        var follower = await PhysicalAsync(run, "003");
        Console.WriteLine($"Leader [{string.Join("+", leader.Footprint)}], follower [{string.Join("+", follower.Footprint)}]");
        Assert.IsFalse(leader.Footprint.Intersect(follower.Footprint).Any(), "The trains never share a block.");
        var followerGrant = run.System.Wayside!.LatestSnapshot.Authorizations.Where(block => block.Request!.TrainId == "003" && block.AuthorizedAuthorityMeters > 0)
            .SelectMany(block => block.Request!.PathBlockIds.Prepend(block.BlockId)).ToArray();
        Assert.IsFalse(followerGrant.Intersect(leader.Footprint).Any(), $"No authority for the follower reaches any block of the leader's footprint ({string.Join(",", followerGrant)}).");

        // The fault is repaired: the leader goes on, and the follower receives more authority behind it.
        int sentAtRepair = run.TrainController.Sink.Sent.Count;
        await InjectAsync(run.System, faultBlock, null);
        observer.ClearFault(faultBlock);
        await AssertResumesAsync(run, faultBlock, sentAtRepair, timeout);
        await LiveSystem.UntilAsync(async () => (await PhysicalAsync(run, "003")).Position > follower.Position + 20, "the follower continues automatically.", timeout);
        await UntilDestinationAsync(run, TimeSpan.FromSeconds(150));
        await UntilDestinationAsync(run, TimeSpan.FromSeconds(150), "003", "GREEN-73");
        Assert.IsEmpty(observer.Violations, string.Join(" | ", observer.Violations));
    }

    // =====================================================================================================
    // Scenario H: delayed beyond the scheduled arrival
    // =====================================================================================================

    [TestMethod]
    [Timeout(300_000, CooperativeCancellation = true)]
    public async Task H_DelayedPastItsArrivalTime_KeepsItsPlanAndTimes_AndStillCompletesIt()
    {
        const string faultBlock = "GREEN-69";
        var timeout = TimeSpan.FromSeconds(60);
        await using var run = await DispatchedRun.StartAsync("Green", Route, schedule: ScheduleOf(StandardStops));
        await using var observer = new Observer(run);
        await UntilCtcAtAsync(run, "GREEN-66", timeout);
        var dormantArrival = DispatchedRun.Departure + TimeSpan.FromSeconds(200);
        var finalArrival = DispatchedRun.Departure + TimeSpan.FromSeconds(270);

        int sentAtInjection = run.TrainController.Sink.Sent.Count;
        await observer.MarkFaultAsync(faultBlock, "broken rail");
        await InjectAsync(run.System, faultBlock, TrackFault.BrokenRail);
        await UntilStandingAsync(run, timeout, "the train stops before the fault.");

        // The clock runs past Dormont's arrival time while the train waits.
        await LiveSystem.UntilAsync(() => run.System.OnCtc(ctc => ctc.State.SystemTime > dormantArrival + TimeSpan.FromSeconds(20)), "the clock passes Dormont's arrival time.", timeout);
        var held = await CtcTrain(run);
        CollectionAssert.AreEqual(new[] { "GREEN-73", Destination }, held.Stops.Select(stop => stop.BlockId).ToArray(), "The remaining plan is retained.");
        Assert.AreEqual(dormantArrival, held.Stops[0].ArrivalTime, "The scheduled arrival is not overwritten.");
        Assert.AreEqual(TimeSpan.FromSeconds(20), held.Stops[0].DwellTime, "The dwell is retained.");
        Assert.AreEqual(finalArrival, held.Stops[1].ArrivalTime);
        await AssertHeldShortOfAsync(run, observer, faultBlock);

        int sentAtRepair = run.TrainController.Sink.Sent.Count;
        await InjectAsync(run.System, faultBlock, null);
        observer.ClearFault(faultBlock);
        await AssertResumesAsync(run, faultBlock, sentAtRepair, timeout);

        // Late at Dormont: arrival recorded after the scheduled time, the dwell is still observed, the final leg warns it is late.
        await LiveSystem.UntilAsync(async () => (await CtcTrain(run)) is { Phase: not TrainMovementPhase.EnRoute, CurrentStop.BlockId: "GREEN-73" }, "CTC registers the late arrival at Dormont.", timeout);
        var atDormont = await CtcTrain(run);
        Assert.IsGreaterThan(dormantArrival, atDormont.ActualArrivalTime!.Value, "The actual arrival is later than scheduled.");
        Assert.AreEqual(dormantArrival, atDormont.CurrentStop!.ArrivalTime, "The scheduled arrival is still the original one.");
        Assert.AreEqual(atDormont.ActualArrivalTime + TimeSpan.FromSeconds(20), atDormont.ReadyToDepartTime, "The full dwell is required after the late arrival.");

        await LiveSystem.UntilAsync(async () => (await CtcTrain(run)) is { Phase: TrainMovementPhase.EnRoute, CurrentStop.BlockId: Destination } t && !t.IsLegSuggestionPending,
            "the train departs Dormont toward its destination.", timeout);
        var lastLeg = await CtcTrain(run);
        Assert.AreEqual(finalArrival, lastLeg.CurrentStop!.ArrivalTime, "The destination's scheduled arrival is not overwritten.");
        Assert.IsNotNull(lastLeg.CurrentStop.TimingWarning, "The final leg carries a timing warning.");
        StringAssert.Contains(lastLeg.CurrentStop.TimingWarning, "already passed");
        double limit = await run.System.OnCtc(ctc => Route.Skip(10).Min(id => ctc.State.FindBlock(id)!.SpeedLimitKilometersPerHour)) / 3.6;
        Assert.IsLessThanOrEqualTo(limit + 1e-6, lastLeg.SuggestedSpeedMetersPerSecond, "Catching up never exceeds the civil speed limit.");

        await UntilDestinationAsync(run, TimeSpan.FromSeconds(120));
        Assert.IsEmpty(observer.Violations, string.Join(" | ", observer.Violations));
        await AssertOriginalPlanCompletedAsync(run, observer, sentAtInjection, sentAtRepair);
    }

    // =====================================================================================================
    // Scenario I: Train Model (onboard) failures: restrictive while active, the driver's Reset after the repair
    // =====================================================================================================

    public enum OnboardFault
    {
        Engine,
        Brake,
        SignalPickup,
    }

    [TestMethod]
    [Timeout(300_000, CooperativeCancellation = true)]
    [DataRow(OnboardFault.Engine)]
    [DataRow(OnboardFault.SignalPickup)]
    [DataRow(OnboardFault.Brake)]
    public async Task I_OnboardFailure_StopsTheTrain_StaysLatchedAfterTheRepair_AndTheDriversResetResumesIt(OnboardFault fault)
    {
        var timeout = TimeSpan.FromSeconds(60);
        const string forcingFault = "GREEN-69";
        await using var run = await DispatchedRun.StartAsync("Green", Route, schedule: ScheduleOf(StandardStops));
        await using var observer = new Observer(run);
        await UntilCtcAtAsync(run, "GREEN-66", timeout);
        await LiveSystem.UntilAsync(async () => (await PhysicalAsync(run)).Velocity > 3, "the train is running.", timeout);
        var expected = fault switch
        {
            OnboardFault.Engine => ControllerFailure.Engine,
            OnboardFault.Brake => ControllerFailure.Brake,
            _ => ControllerFailure.SignalPickup,
        };

        await SendTrainFailureAsync(run, fault, active: true);
        if (fault == OnboardFault.Brake)
        {
            // A brake failure shows only when the brake is used: a track fault ahead makes the train brake for it.
            await observer.MarkFaultAsync(forcingFault, "broken rail");
            await InjectAsync(run.System, forcingFault, TrackFault.BrokenRail);
        }

        await LiveSystem.UntilAsync(() => Task.FromResult((ControllerOutput(run)?.Display.Failures ?? ControllerFailure.None).HasFlag(expected)),
            $"the Train Controller detects the {fault} failure.", timeout);
        await UntilStandingAsync(run, timeout, "the train is stopped by the failure handling.", settle: TimeSpan.FromSeconds(2));

        // Repaired in the Train Model: the controller keeps the failure latched and the train stopped until the driver resets it.
        await SendTrainFailureAsync(run, fault, active: false);
        if (fault == OnboardFault.Brake)
        {
            await InjectAsync(run.System, forcingFault, null);
            observer.ClearFault(forcingFault);
        }

        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.IsTrue(ControllerOutput(run)!.Display.Failures.HasFlag(expected), "The failure stays latched until the driver's Reset failures.");
        Assert.IsLessThan(0.05, (await PhysicalAsync(run)).Velocity, "The train does not move on its own after the repair.");

        int sentAtReset = run.TrainController.Sink.Sent.Count;
        run.TrainController.Subsystem.Registry.Get("TRAIN-001").Driver.PressResetFailures();
        await LiveSystem.UntilAsync(() => Task.FromResult(ControllerOutput(run)!.Display.Failures == ControllerFailure.None), "the driver's reset clears the failure.", timeout);
        await UntilTractionAsync(run, sentAtReset, timeout, "the Train Controller resumes traction.");
        await LiveSystem.UntilAsync(async () => (await PhysicalAsync(run)).Velocity > 0.5, "the train moves again.", timeout);
        await UntilDestinationAsync(run, TimeSpan.FromSeconds(120));
        Assert.IsEmpty(observer.Violations, string.Join(" | ", observer.Violations));
    }

    private static Task SendTrainFailureAsync(DispatchedRun run, OnboardFault fault, bool active) =>
        NamedPipeTransport.SendAsync(run.System.TrainModelPipe, new TrainFailureMessage
        {
            TrainId = "001",
            EngineFailure = active && fault == OnboardFault.Engine,
            BrakeFailure = active && fault == OnboardFault.Brake,
            SignalPickupFailure = active && fault == OnboardFault.SignalPickup,
        });

    // =====================================================================================================
    // Scenario J: the same recovery at 1x, 5x and 10x
    // =====================================================================================================

    [TestMethod]
    [Timeout(600_000, CooperativeCancellation = true)]
    [DataRow(1.0)]
    [DataRow(5.0)]
    [DataRow(10.0)]
    public Task J_BrokenRailRecovery_AtEachSimulationSpeed(double clockMultiplier) => FaultAheadOfAMovingTrainAsync(TrackFault.BrokenRail, clockMultiplier, FastStops);

    // =====================================================================================================
    // The WP3 demonstration schedule (docs/integration/failure-recovery-demo-schedule.csv)
    // =====================================================================================================

    [TestMethod]
    public void DemoScheduleCsv_ImportsThroughTheCtcImporter_AsThisRouteWithItsStopsAndDwell()
    {
        string folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "TrainControlSystem.sln")))
        {
            folder = Path.GetDirectoryName(folder) ?? throw new AssertInconclusiveException("Repository root not found.");
        }

        string csv = File.ReadAllText(Path.Combine(folder, "docs", "integration", "failure-recovery-demo-schedule.csv"));
        var track = new TrackModel.Core.Services.TrackService();
        TrackModel.Core.Services.CourseTrackLayout.Load(track);
        var ctc = new CTC.Core.Services.CTCService(new NoSender());
        ctc.ApplyTrackLayout(track.CreateLayoutMessage());

        var imported = CTC.Core.Scheduling.ScheduleCsvImporter.Import(ctc.State.FindLine("Green")!, csv);
        Assert.IsTrue(imported.IsSuccess, imported.ErrorMessage);
        Assert.IsEmpty(imported.TrainsNeedingStartSelection, "Train 001 starts at the yard entry GREEN-63.");
        var converted = CTC.Core.Scheduling.ScheduleTemplateConverter.Convert(imported.Template!);
        Assert.IsTrue(converted.IsSuccess, converted.ErrorMessage);

        var train = converted.Trains.Single();
        Assert.AreEqual("001", train.TrainId);
        CollectionAssert.AreEqual(Route, train.Route.Select(block => block.BlockId).ToArray(), "The importer routes it GREEN-63 .. GREEN-76.");
        var expected = ScheduledTrainOf(StandardStops);
        CollectionAssert.AreEqual(expected.Route.Select(block => (block.BlockId, block.ArrivalTime, block.DwellTime)).ToArray(),
            train.Route.Select(block => (block.BlockId, block.ArrivalTime, block.DwellTime)).ToArray(), "The same stops, times and dwell as the automated recovery tests.");
    }

    private sealed class NoSender : IMessageSender
    {
        public Task SendAsync<TMessage>(TMessage message, CancellationToken cancellationToken = default)
            where TMessage : class => Task.CompletedTask;
    }
}
