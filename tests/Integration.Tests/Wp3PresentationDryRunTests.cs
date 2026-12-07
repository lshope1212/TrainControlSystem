using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using CTC.Core.Models;
using CTC.Core.Scheduling;
using CTC.Wpf.ViewModels;
using TrackController.Core.Services;
using TrackController.Runtime;
using TrainControl.Common.Communication;
using TrainControl.Common.Identity;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;
using TrainControl.SystemClock;
using TrainControlSystem.Launcher.Wpf.Services;
using TrainController.Abstractions.Fleet;
using TrainController.Abstractions.Inputs;
using TrainController.Abstractions.Outputs;
using TrainController.Hardware.Pi;
using TrainController.Integration;
using TrainController.Integration.Communication;
using TrainController.Integration.Hardware;
using TrainController.Integration.State;
using TrackControllerViewModel = TrackController.Wpf.ViewModels.MainWindowViewModel;

namespace TrainControl.Integration.Tests;

/// <summary>
/// WP3 final presentation dry run (Documentation/WP3_Presentation_Readiness). Every production module runs over
/// isolated pipes exactly as in the presentation: the Launcher's shared clock host (Run, Pause, 1x/10x, Set Time,
/// Reset System), CTC (with its Manual Dispatch and Schedule Builder view models), the Track Controller through its
/// operator view model with the WP3 demo deployment (GL-H, Dormont return and crossing GREEN-108, executed by the
/// Track Controller Pi runtime over TCP), the Track Model, the Train Model view model with real physics, and the
/// Train Controller with the software controller for odd trains and the Raspberry Pi hardware controller program
/// (served over loopback TCP, a SIMULATED Pi, not the physical one) for Train 002.
/// </summary>
/// <remarks>
/// The continuous test keeps state between scenarios (no reset between them) and records each presentation step as
/// a checkpoint with its rubric item, so one run gives the whole verification matrix. It fails at the end if any
/// checkpoint failed or a safety violation was observed. Nothing in the harness moves a train, sets a switch, a
/// signal, a crossing, an occupancy or an authority: it only performs what an operator does in a module window
/// (or, for the Track Model temperature, what Demo_Assets/Send-TrackModelTemperature.ps1 sends) and observes.
/// </remarks>
[TestClass]
public sealed class Wp3PresentationDryRunTests
{
    internal static readonly TimeSpan DayStart = new(9, 0, 0);

    internal static string RepoRoot
    {
        get
        {
            string folder = Environment.GetEnvironmentVariable("WP3_REPO_ROOT") is { Length: > 0 } root ? root : AppContext.BaseDirectory;
            while (!File.Exists(Path.Combine(folder, "TrainControlSystem.sln")))
            {
                folder = Path.GetDirectoryName(folder) ?? throw new AssertInconclusiveException("Repository root not found.");
            }

            return folder;
        }
    }

    internal static string DemoAssets => Path.Combine(RepoRoot, "Documentation", "WP3_Presentation_Readiness", "Demo_Assets");

    internal static string SchedulePath => Path.Combine(DemoAssets, "wp3-green-schedule.csv");

    internal static string PlcPath => Path.Combine(DemoAssets, "wp3-wayside.plc");

    internal static string DeploymentPath => Path.Combine(DemoAssets, "wp3-green-pi.deployment.json");

    // =====================================================================================================
    // Demo assets
    // =====================================================================================================

    /// <summary>The schedule file loads through the Schedule Builder as Train 002 once 001 and 003 are taken, from the yard, with its stops.</summary>
    [TestMethod]
    public void DemoSchedule_LoadsInTheScheduleBuilder_AsTrain002_FromTheYard_WithItsStops()
    {
        var ctc = new CTC.Core.Services.CTCService(new NoSender());
        var track = new TrackModel.Core.Services.TrackService();
        TrackModel.Core.Services.CourseTrackLayout.Load(track);
        ctc.ApplyTrackLayout(track.CreateLayoutMessage());
        var green = ctc.State.FindLine("Green")!;

        // Scenario 1 takes 001 and 003 first (the manual dispatches); 002 is the lowest free ID left.
        var available = TrainIds.AvailableIds(ctc.State).Where(id => id is not "001" and not "003").ToArray();
        var imported = ScheduleCsvImporter.Import(green, File.ReadAllText(SchedulePath), available);
        Assert.IsTrue(imported.IsSuccess, imported.ErrorMessage);
        Assert.IsEmpty(imported.TrainsNeedingStartSelection, "Train 002 starts at the only Green yard entry, GREEN-63.");
        var converted = ScheduleTemplateConverter.Convert(imported.Template!);
        Assert.IsTrue(converted.IsSuccess, converted.ErrorMessage);
        var train = converted.Trains.Single();
        Assert.AreEqual("002", train.TrainId);
        Assert.AreEqual("GREEN-63", train.Route[0].BlockId);
        Assert.AreEqual(new TimeSpan(9, 6, 0), train.Route[0].ArrivalTime);
        var stops = train.Route.Where(block => block.ArrivalTime is not null).Select(block => (block.BlockId, block.ArrivalTime, block.DwellTime)).ToArray();
        CollectionAssert.AreEqual(
            new[] { ("GREEN-63", (TimeSpan?)new TimeSpan(9, 6, 0), TimeSpan.Zero), ("GREEN-65", new TimeSpan(9, 7, 30), TimeSpan.FromSeconds(20)), ("GREEN-73", new TimeSpan(9, 10, 30), TimeSpan.FromSeconds(7200)) },
            stops);
        Assert.AreEqual("GREEN-73", train.Route[^1].BlockId, "The importer routes it GREEN-63 .. GREEN-73 along the direction of travel.");
    }

    /// <summary>The demo PLC is the bundled Boolean-only program, and the demo deployment's copies equal the bundled files.</summary>
    [TestMethod]
    public void DemoPlcAndDeploymentFiles_AreTheBundledBooleanProgramAndMaps()
    {
        string samples = Path.Combine(RepoRoot, "src", "TrackController", "TrackController.Wpf", "Samples");
        Assert.AreEqual(File.ReadAllText(Path.Combine(samples, "wayside.plc")), File.ReadAllText(PlcPath), "wp3-wayside.plc is the bundled wayside.plc.");
        foreach (string file in new[] { "blue-line-track-map.json", "blue-line-project-territories.json", "red-line-track-map.json", "red-line-project-territories.json", "green-line-track-map.json", "green-line-project-territories.json" })
        {
            Assert.AreEqual(File.ReadAllText(Path.Combine(samples, file)), File.ReadAllText(Path.Combine(DemoAssets, file)), $"Demo_Assets/{file} matches the bundled copy (refresh it if the sample changed).");
        }

        // Boolean-only: the header, and every statement is a Boolean assignment of AND / OR / NOT / true / false.
        var lines = File.ReadAllLines(PlcPath).Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith('#')).ToList();
        Assert.AreEqual("plc boolean_v1", lines[0]);
        foreach (string statement in lines.Skip(1))
        {
            StringAssert.Matches(statement, new System.Text.RegularExpressions.Regex(@"^[a-z_][a-z0-9_]*\s*=\s*(\(|\)|\s|and|or|not|true|false|[a-z_][a-z0-9_]*)+$"), "Only Boolean variables and AND/OR/NOT.");
        }
    }

    /// <summary>The demo deployment loads through the production reader with every block owned and exactly one Green territory (GL-H) on the Pi.</summary>
    [TestMethod]
    public void DemoDeployment_LoadsWithOneGreenTerritoryOnThePi()
    {
        var plan = WaysideDeployment.Read(DeploymentPath);
        Assert.HasCount(16, plan.Territories);
        var json = JsonNode.Parse(File.ReadAllText(DeploymentPath))!;
        var pi = json["territories"]!.AsArray().Where(node => (string?)node!["execution"] == "Pi").ToList();
        Assert.HasCount(1, pi, "Exactly one territory runs on the Pi.");
        Assert.AreEqual("wayside-green-h", (string?)pi[0]!["territoryId"]);
        Assert.AreEqual("192.168.50.2", (string?)pi[0]!["host"]);
        Assert.AreEqual(11405, (int)pi[0]!["port"]!);
        var greenH = plan.Territories.Single(territory => territory.Id == "wayside-green-h");
        var owned = greenH.Configuration.OwnedBlockIds ?? greenH.Configuration.Blocks.Select(block => block.BlockId).ToList();
        CollectionAssert.Contains(owned.ToList(), "GREEN-108", "The Pi territory controls crossing GREEN-108.");
    }

    // =====================================================================================================
    // Continuous presentation: Scenario 0 -> 5 on one running system
    // =====================================================================================================

    [TestMethod]
    [Timeout(2_400_000, CooperativeCancellation = true)]
    public async Task ContinuousPresentation_Scenarios0To5_ThenResetAndRunAgain()
    {
        await using var rig = await Wp3Rig.StartAsync();
        var r = rig.Report;
        await using var observer = new Wp3Observer(rig);

        // ------------------------------------------------------------------ Scenario 0: the system comes up
        r.Section("Scenario 0 - startup");
        await r.Check("S0.1", "9.0", "All five module components run and the Track Controller loaded the WP3 deployment (16 waysides, GL-H on the Pi)",
            async () => (await rig.WaysideThread.GetAsync(() => rig.Wayside.Status)).Contains("loaded", StringComparison.OrdinalIgnoreCase)
                && await rig.WaysideThread.GetAsync(() => rig.Wayside.ExecutionRows.Count) == 16, TimeSpan.FromSeconds(30));
        await r.Check("S0.2", "1.2", "Clock starts paused at 12:00:00, CTC receives it",
            () => Task.FromResult(rig.Clock.Current.IsPaused && rig.Clock.Current.SystemTime == new TimeSpan(12, 0, 0)), TimeSpan.FromSeconds(5));
        await rig.ClockAsync(SimulationClockCommand.ConfigureStartTime, DayStart);
        await r.Check("S0.3", "1.2", "CTC Set Time 09:00:00 moves the clock and makes it the start time",
            () => Task.FromResult(rig.Clock.Current.SystemTime == DayStart && rig.Clock.Current.StartTime == DayStart), TimeSpan.FromSeconds(5));
        var reset = await rig.ResetSystemAsync();
        await r.Check("S0.4", "-", $"Reset System completes with all five modules confirming (stage {reset.Stage}: {reset.Detail})",
            () => Task.FromResult(reset.Stage == SystemResetStage.Completed), TimeSpan.FromSeconds(1));
        await r.Check("S0.5", "6.3", "After the reset CTC has fresh Green feedback again (GREEN-63 clear)",
            () => rig.System.OnCtc(ctc => ctc.State.FindBlock("GREEN-63") is { Occupancy: OccupancyState.Clear, IsStatusStale: false }), TimeSpan.FromSeconds(30));
        await r.Check("S0.6", "6.9", "The Pi territory GL-H (crossing GREEN-108) reports fresh feedback over TCP",
            async () => await rig.WaysideThread.GetAsync(() => rig.Wayside.Snapshot.Blocks.Single(block => block.BlockId == "GREEN-108").IsFresh), TimeSpan.FromSeconds(30));

        // Scenario 2 step 1 (6.7) is done here, before anything moves: loading a PLC needs Track Controller maintenance
        // mode, which withdraws every train's authority (dry run: every moving train emergency-braked).
        await rig.WaysideThread.DoAsync(() => rig.Wayside.IsMaintenanceMode = true);
        await rig.WaitAsync("Track Controller maintenance mode", () => rig.WaysideThread.GetAsync(() => rig.Wayside.Snapshot.IsMaintenanceMode), TimeSpan.FromSeconds(10));
        await rig.WaysideThread.DoAsync(() => rig.Wayside.SelectedPlcTerritory = rig.Wayside.ExecutionRows.Single(row => row.Id == "wayside-green-f"));
        await rig.WaysideThread.StartAsync(() => rig.Wayside.LoadSelectedPlcAsync(PlcPath));
        await r.Check("S2.1", "6.7/6.6", "The demo PLC file (Boolean only) loads into GL-F (switches 77/85) in maintenance mode, before any train runs",
            async () => (await rig.WaysideThread.GetAsync(() => rig.Wayside.Status)).Contains("PLC sent", StringComparison.OrdinalIgnoreCase), TimeSpan.FromSeconds(10));
        await rig.WaysideThread.DoAsync(() => rig.Wayside.IsMaintenanceMode = false);
        await r.Check("S2.1b", "6.7", "Track Controller leaves maintenance mode; GL-F evaluates the new PLC",
            async () => !await rig.WaysideThread.GetAsync(() => rig.Wayside.Snapshot.IsMaintenanceMode) && (await rig.WaysideThread.GetAsync(() => rig.Wayside.PlcSummary)).Length > 0, TimeSpan.FromSeconds(10));
        r.Log($"PLC status: {await rig.WaysideThread.GetAsync(() => rig.Wayside.PlcSummary)}");

        await rig.ClockAsync(SimulationClockCommand.SetSpeed, speed: 1);
        await rig.ClockAsync(SimulationClockCommand.Run);
        var wall = Stopwatch.StartNew();
        var simAtRun = rig.Clock.Current.SystemTime;
        await Task.Delay(TimeSpan.FromSeconds(5));
        double rate = (rig.Clock.Current.SystemTime - simAtRun).TotalSeconds / wall.Elapsed.TotalSeconds;
        await r.Check("S0.7", "1.2", $"Run at 1x advances at wall-clock speed (measured {rate:0.00} simulated s per wall s)",
            () => Task.FromResult(rate is > 0.9 and < 1.1), TimeSpan.FromSeconds(1));
        await r.Check("S0.8", "1.2", "CTC and the Train Model follow the shared clock",
            async () => Math.Abs((await rig.System.OnCtc(ctc => ctc.State.SystemTime) - rig.Clock.Current.SystemTime).TotalSeconds) < 1.0, TimeSpan.FromSeconds(5));

        // ------------------------------------------------------------------ Scenario 1: dispatch and schedule
        r.Section("Scenario 1 - morning service");
        await rig.System.OnCtc(ctc => { ctc.SetOperatingMode(CtcOperatingMode.Manual); return 0; });
        var manual = await rig.System.OnCtc(ctc => new ManualDispatchViewModel(ctc) { Line = ctc.State.FindLine("Green") });
        string defaultFirst = await rig.System.OnCtc(_ => manual.SelectedTrainId ?? "");
        await r.Check("S1.1a", "2.0", $"Manual Dispatch offers Train 001 first (offered {defaultFirst})", () => Task.FromResult(defaultFirst == "001"), TimeSpan.FromSeconds(1));
        var arrival001 = await rig.System.OnCtc(ctc => ctc.State.SystemTime + TimeSpan.FromMinutes(4));
        string dispatch001 = await rig.ManualDispatchAsync(manual, "001", "GREEN-63", "GREEN-73", arrival001);
        r.Log($"Manual Dispatch Train 001 GREEN-63 -> GREEN-73 (Dormont) arriving {arrival001:hh\\:mm\\:ss}: {dispatch001}");
        await r.Check("S1.1", "2.0", "Train 001 dispatched with destination station and arrival time; detected on track",
            async () => (await rig.Train("001"))?.ReleaseStatus == TrainReleaseStatus.DetectedOnTrack, TimeSpan.FromSeconds(30));
        await r.Check("S1.2", "2.1/6.0", "CTC's suggested speed is within the civil limits and its authority within the route; the Track Controller holds the same request and grants no more",
            async () =>
            {
                var t = await rig.Train("001");
                if (t?.MovementRequest is not { IsMovementAuthorized: true } request) return false;
                var block = await rig.WaysideThread.GetAsync(() => rig.Wayside.Snapshot.Blocks.SingleOrDefault(b => b.BlockId == t.CurrentBlockId));
                double routeLength = await rig.System.OnCtc(ctc => t.ActiveRouteBlockIds.Skip(t.ActiveRouteIndex).Sum(id => ctc.State.FindBlock(id)!.LengthMeters));
                double limit = await rig.System.OnCtc(ctc => t.ActiveRouteBlockIds.Skip(t.ActiveRouteIndex).Min(id => ctc.State.FindBlock(id)!.SpeedLimitKilometersPerHour) / 3.6);
                r.Log($"  001 suggested {t.SuggestedSpeedMetersPerSecond:0.00} m/s / {t.SuggestedAuthorityMeters:0} m; TC block {block?.BlockId} authorized {block?.AuthorizedSpeedMetersPerSecond:0.00} m/s / {block?.AuthorizedAuthorityMeters:0} m; route {routeLength:0} m, lowest limit {limit:0.00} m/s");
                return block?.Request?.RequestId == request.RequestId
                    && t.SuggestedSpeedMetersPerSecond <= limit + 0.6 && t.SuggestedAuthorityMeters <= routeLength + 1
                    && request.AuthorizedSpeedMetersPerSecond <= t.SuggestedSpeedMetersPerSecond + 1e-6 && request.AuthorizedAuthorityMeters <= t.SuggestedAuthorityMeters + 1e-6;
            }, TimeSpan.FromSeconds(30));
        await r.Check("S1.3", "2.5/3.4/6.3/6.4", "GREEN-64 turns occupied in the Track Model, the Track Controller and CTC (one block, three UIs)",
            async () => await rig.System.OnTrackModel(track => track.FindBlock("GREEN-64")!.IsOccupied)
                && await rig.WaysideThread.GetAsync(() => rig.Wayside.Snapshot.Blocks.Single(b => b.BlockId == "GREEN-64").Occupancy) == OccupancyState.Occupied
                && await rig.System.OnCtc(ctc => ctc.State.FindBlock("GREEN-64")!.Occupancy) == OccupancyState.Occupied, TimeSpan.FromSeconds(90));
        await r.Check("S1.3b", "2.5", "CTC tracks Train 001 into GREEN-65 (block-by-block tracking from occupancy)",
            async () => (await rig.Train("001"))?.CurrentBlockId is "GREEN-65" or "GREEN-66" or "GREEN-67", TimeSpan.FromSeconds(90));

        // Second manual dispatch, to a block: on the Red Line, so it never shares the Green loop with Train 001.
        var red = await rig.System.OnCtc(ctc => new ManualDispatchViewModel(ctc) { Line = ctc.State.FindLine("Red") });
        string defaultSecond = await rig.System.OnCtc(_ => red.SelectedTrainId ?? "");
        r.Log($"Manual Dispatch now offers Train {defaultSecond} by default (the dry run selects 003 so that 002 stays free for the schedule).");
        await r.Check("S1.4a", "2.3", "Manual Dispatch offers 002 by default for the second train: the operator must pick 003", () => Task.FromResult(defaultSecond == "002"), TimeSpan.FromSeconds(1));
        var arrival003 = await rig.System.OnCtc(ctc => ctc.State.SystemTime + TimeSpan.FromMinutes(2));
        string dispatch003 = await rig.ManualDispatchAsync(red, "003", "RED-9", "RED-6", arrival003);
        r.Log($"Manual Dispatch Train 003 RED-9 -> block RED-6 arriving {arrival003:hh\\:mm\\:ss}: {dispatch003}");
        await r.Check("S1.4", "2.3", "Train 003 dispatched to a specific block (RED-6) and detected",
            async () => (await rig.Train("003"))?.ReleaseStatus == TrainReleaseStatus.DetectedOnTrack, TimeSpan.FromSeconds(60));

        await rig.System.OnCtc(ctc => { ctc.SetOperatingMode(CtcOperatingMode.Automatic); return 0; });
        var builder = await rig.System.OnCtc(ctc => new ScheduleBuilderViewModel(ctc) { Line = ctc.State.FindLine("Green") });
        var loaded = await rig.System.OnCtc(_ =>
        {
            builder.LoadCsv(File.ReadAllText(SchedulePath), Path.GetFileName(SchedulePath));
            string status = builder.StatusMessage;
            builder.QueueScheduleCommand.Execute(null);
            return (status, builder.StatusMessage);
        });
        r.Log($"Schedule Builder: {loaded.status} | {loaded.StatusMessage}");
        await r.Check("S1.5", "2.2/2.6", "Automatic mode + schedule file: Train 002 queued at 09:06:00 from GREEN-63",
            () => rig.System.OnCtc(ctc => ctc.OperatingMode == CtcOperatingMode.Automatic
                && (ctc.State.DispatchQueue.Any(entry => entry.TrainId == "002") || ctc.State.FindDispatchedTrain("002") is not null)), TimeSpan.FromSeconds(5));

        await r.Check("S1.6", "2.8/3.2", "Throughput: Green tickets/hour > 0, equals the sum of its stations, and the Track Model's station counts match CTC",
            async () =>
            {
                var ctcView = await rig.System.OnCtc(ctc => (Total: ctc.State.FindLine("Green")!.TicketSalesPerHour, Sum: ctc.State.FindLine("Green")!.StationTicketSalesPerHour.Values.Sum(),
                    Red: ctc.State.FindLine("Red")!.TicketSalesPerHour, Stations: ctc.State.FindLine("Green")!.StationTicketSalesPerHour.ToDictionary(kv => kv.Key, kv => kv.Value)));
                var trackView = await rig.System.OnTrackModel(track => track.Layout.Blocks.Where(b => b.LineId == "Green" && b.StationName.Length > 0)
                    .GroupBy(b => b.StationName).ToDictionary(g => g.Key, g => g.First().StationTicketsPerHour));
                bool match = trackView.All(kv => ctcView.Stations.TryGetValue(kv.Key, out int v) && v == kv.Value);
                if (ctcView.Total > 0) r.Log($"  Green throughput {ctcView.Total}/h (stations sum {ctcView.Sum}), Red {ctcView.Red}/h, Track Model matches: {match}");
                return ctcView.Total > 0 && ctcView.Total == ctcView.Sum && match && ctcView.Red > 0;
            }, TimeSpan.FromSeconds(150));

        await rig.ClockAsync(SimulationClockCommand.Pause);
        await Task.Delay(1500);
        var frozen = await rig.SnapshotMotionAsync();
        await Task.Delay(3000);
        var still = await rig.SnapshotMotionAsync();
        r.Log($"Paused: {frozen} -> {still}");
        await r.Check("S1.7", "1.3", "Pause: clock, CTC time, Train Model positions and the Train Controller's time all stop",
            () => Task.FromResult(rig.Clock.Current.IsPaused && frozen.SameAs(still)), TimeSpan.FromSeconds(1));
        await rig.ClockAsync(SimulationClockCommand.Run);
        await r.Check("S1.7b", "1.3", "Run resumes: time and the trains move again",
            async () => !(await rig.SnapshotMotionAsync()).SameTimeAs(still), TimeSpan.FromSeconds(5));

        await rig.ClockAsync(SimulationClockCommand.SetSpeed, speed: 10);
        wall.Restart();
        simAtRun = rig.Clock.Current.SystemTime;
        await Task.Delay(TimeSpan.FromSeconds(4));
        rate = (rig.Clock.Current.SystemTime - simAtRun).TotalSeconds / wall.Elapsed.TotalSeconds;
        await r.Check("S1.8", "1.4", $"10x advances ten times faster (measured {rate:0.0} simulated s per wall s)", () => Task.FromResult(rate is > 8.5 and < 11), TimeSpan.FromSeconds(1));

        // Back to 1x before Train 001 reaches Dormont, so the station stop is shown in real time.
        await rig.WaitAsync("Train 001 approaches Dormont (GREEN-71)", async () => (await rig.Train("001"))?.CurrentBlockId is "GREEN-71" or "GREEN-72" or "GREEN-73", TimeSpan.FromSeconds(60));
        await rig.ClockAsync(SimulationClockCommand.SetSpeed, speed: 1);
        await r.Check("S1.8b", "1.4", "Back to 1x", () => Task.FromResult(rig.Clock.Current.SpeedMultiplier == 1), TimeSpan.FromSeconds(3));

        // ------------------------------------------------------------------ Scenario 3 (part): Train 001's station stop
        await r.Check("S1.11", "2.0/4.9", "Train 001 stops at Dormont (GREEN-73), CTC shows it arrived/dwelling",
            async () => (await rig.Train("001")) is { CurrentBlockId: "GREEN-73", Phase: TrainMovementPhase.Arrived or TrainMovementPhase.Dwelling }
                && (await rig.TrainModel.StateAsync("001"))?.VelocityMetersPerSecond < 0.05, TimeSpan.FromSeconds(120));
        var stop73 = await rig.TrainModel.StateAsync("001");
        var platform = await rig.System.OnTrackModel(track => (track.FindBlock("GREEN-73")!.BoardingPassengers, track.FindBlock("GREEN-73")!.DisembarkingPassengers, track.FindBlock("GREEN-73")!.WaitingPassengers));
        r.Log($"Stopped at Dormont: beacon {stop73?.BeaconStationName}/{stop73?.BeaconPlatformSide} stop={stop73?.BeaconServiceStop} dwell={stop73?.BeaconDwellSeconds}; doors L{stop73?.LeftDoorOpen} R{stop73?.RightDoorOpen}; Track Model waiting {platform.WaitingPassengers}");
        await r.Check("S5.8a", "4.9/4.8/5.6", "At Dormont the right-side (platform) doors open and the left stay closed",
            async () => (await rig.TrainModel.StateAsync("001")) is { RightDoorOpen: true, LeftDoorOpen: false }, TimeSpan.FromSeconds(15));
        bool automaticExchange = await rig.WaitAsync("automatic passenger exchange at Dormont", async () => (await rig.TrainModel.StateAsync("001"))?.LastExchangeStation.Length > 0, TimeSpan.FromSeconds(15));
        r.Log($"Automatic exchange during the dwell: {automaticExchange}");
        string exchange = await rig.TrainModel.OnUiAsync(vm => { vm.SelectedTrainId = "001"; vm.AlightingCount = "0"; vm.ExchangePassengersCommand.Execute(null); return vm.ExchangeResult; });
        r.Log($"Train Model 'Exchange passengers' button: {exchange}");
        await r.Check("S3.5", "3.3/5.2", "Passengers board at Dormont (automatic or the Train Model's exchange button) and the Track Model shows the boarding count",
            async () => (await rig.TrainModel.StateAsync("001"))?.PassengerCount > 0
                && await rig.System.OnTrackModel(track => track.FindBlock("GREEN-73")!.BoardingPassengers) > 0, TimeSpan.FromSeconds(20));
        var afterExchange = await rig.System.OnTrackModel(track => (track.FindBlock("GREEN-73")!.BoardingPassengers, track.FindBlock("GREEN-73")!.DisembarkingPassengers, track.FindBlock("GREEN-73")!.WaitingPassengers));
        r.Log($"After the exchange: Track Model boarding {afterExchange.BoardingPassengers}, disembarking {afterExchange.DisembarkingPassengers}, waiting {afterExchange.WaitingPassengers}; Train 001 carries {(await rig.TrainModel.StateAsync("001"))?.PassengerCount}");
        await r.Check("S1.12", "-", "After its final dwell Train 001 returns to the yard automatically (purpose ReturnToYard) and moves",
            async () => (await rig.Train("001"))?.Purpose == TrainMovementPurpose.ReturnToYard && (await rig.TrainModel.StateAsync("001"))?.VelocityMetersPerSecond > 0.5, TimeSpan.FromSeconds(120));

        await rig.ClockAsync(SimulationClockCommand.SetSpeed, speed: 10);
        await r.Check("S1.9", "2.6/4.10", "Train 002 is dispatched automatically by the schedule (09:06:00) and detected on track",
            async () => (await rig.Train("002"))?.ReleaseStatus == TrainReleaseStatus.DetectedOnTrack, TimeSpan.FromSeconds(90));
        await r.Check("S1.10", "4.10", "Train 002 is a Hardware train driven by the Pi controller program over TCP (link active, not fail-safe, power commanded)",
            () => Task.FromResult(rig.Slot("002").ControllerType == ControllerType.Hardware && rig.PiLinkState is HardwareConnectionState.Active or HardwareConnectionState.Ready
                && rig.Slot("002").LastOutput is { IsFailSafe: false, Commands.PowerCommandWatts: > 0 }), TimeSpan.FromSeconds(90));

        // ------------------------------------------------------------------ Scenario 2: wayside safety
        r.Section("Scenario 2 - wayside safety");
        await rig.ClockAsync(SimulationClockCommand.SetSpeed, speed: 10); // transit to the loop: Train 001 runs at 4.2 m/s here
        await r.Check("S2.2", "6.1/3.8", "PLC moves switch GREEN-85 to Reverse for Train 001's return through the loop; Track Model and CTC show Reverse",
            async () => await rig.System.OnTrackModel(track => track.FindBlock("GREEN-85")!.Switch) == SwitchPosition.Reverse
                && await rig.System.OnCtc(ctc => ctc.State.FindBlock("GREEN-85")!.Switch) == SwitchPosition.Reverse, TimeSpan.FromSeconds(150));
        await r.Check("S2.2b", "6.1/3.8", "PLC moves switch GREEN-77 to Reverse for Train 001's return toward GREEN-101",
            async () => await rig.System.OnTrackModel(track => track.FindBlock("GREEN-77")!.Switch) == SwitchPosition.Reverse, TimeSpan.FromSeconds(90));
        r.Log($"Switch history: {observer.SwitchHistory()}");
        await r.Check("S2.4", "6.5", "Crossing GREEN-108 (Pi territory) is closed (lights/gates down) when Train 001 reaches it",
            () => Task.FromResult(observer.CrossingClosedWhenTrainArrived("GREEN-108", "001")), TimeSpan.FromSeconds(240));
        await r.Check("S2.4b", "6.5", "Crossing GREEN-108 reopens after Train 001 has passed",
            () => Task.FromResult(observer.CrossingReopenedAfterPassage("GREEN-108", "001")), TimeSpan.FromSeconds(120));
        r.Log($"Crossing/signal history: {observer.CrossingHistory()}");
        await r.Check("S2.3", "6.2/3.8", "Signal at GREEN-108 changes aspect around Train 001's passage (Track Model reports it; the Train Controller's traffic light shows aspects)",
            () => Task.FromResult(observer.SignalChanges("GREEN-108") >= 2), TimeSpan.FromSeconds(5));
        r.Log($"Train 001 traffic lights seen by the Train Controller: {string.Join(",", observer.TrafficLightsSeen("001"))}");

        // Maintenance closure ahead of Train 001.
        string closeBlock = await rig.BlockAheadAsync("001", minimumBlocks: 4);
        r.Log($"Maintenance: closing {closeBlock} ahead of Train 001 (in {(await rig.Train("001"))?.CurrentBlockId}).");
        await rig.System.OnCtcAsync(ctc => ctc.CloseBlockAsync(closeBlock));
        observer.MarkUnsafe(closeBlock, "closed for maintenance");
        await r.Check("S2.6", "2.4", $"CTC closes {closeBlock}: the Track Controller confirms Closed and CTC shows it",
            async () => await rig.System.OnCtc(ctc => ctc.State.FindBlock(closeBlock)!.ConfirmedMaintenanceState) == MaintenanceState.Closed, TimeSpan.FromSeconds(30));
        DateTime? standingSince = null;
        await r.Check("S2.6b", "2.4/6.9", $"Train 001 stops in the block before {closeBlock} (stands for 2 s) and never enters it",
            async () =>
            {
                var tracked = await rig.System.OnTrackModel(track => track.FindTrackedTrain("001"));
                var route = tracked?.PlannedRoute.ToList() ?? [];
                int head = route.IndexOf(tracked?.HeadBlockId ?? "");
                bool adjacent = head >= 0 && head + 1 < route.Count && route[head + 1] == closeBlock;
                bool standing = adjacent && (await rig.TrainModel.StateAsync("001"))?.VelocityMetersPerSecond < 0.05;
                standingSince = standing ? standingSince ?? DateTime.UtcNow : null;
                return standing && DateTime.UtcNow - standingSince > TimeSpan.FromSeconds(2);
            }, TimeSpan.FromSeconds(180));

        // Every Green switch is reserved by Train 001's granted route now, so the Track Controller rightly refuses a CTC switch command there.
        await rig.System.OnCtcAsync(ctc => ctc.SetSwitchPositionAsync("GREEN-13", SwitchPosition.Reverse));
        await Task.Delay(3000);
        var ack13 = await rig.System.OnCtc(ctc => (Pending: ctc.State.FindBlock("GREEN-13")!.PendingSwitchRequestId, Switch: ctc.State.FindBlock("GREEN-13")!.Switch));
        r.Log($"CTC switch command GREEN-13 (on Train 001's route): CTC status lines [{string.Join(" | ", rig.System.CtcStatuses.Where(x => x.Contains("GREEN-13")).TakeLast(3))}]; CTC pending request '{ack13.Pending}', CTC shows {ack13.Switch}; Track Model GREEN-13 {await rig.System.OnTrackModel(track => track.FindBlock("GREEN-13")!.Switch)}");
        // RED-52 is on no train's route: CTC (block maintenance on, as the CTC UI requires Maintenance Mode for Toggle Switch) sets it Reverse.
        await rig.System.OnCtcAsync(ctc => ctc.CloseBlockAsync("RED-52"));
        await rig.WaitAsync("RED-52 closed", () => rig.System.OnCtc(ctc => ctc.State.FindBlock("RED-52")!.ConfirmedMaintenanceState == MaintenanceState.Closed), TimeSpan.FromSeconds(20));
        await rig.System.OnCtcAsync(ctc => ctc.SetSwitchPositionAsync("RED-52", SwitchPosition.Reverse));
        await r.Check("S2.7", "2.7", "CTC sets switch RED-52 (block in maintenance) Reverse through the Track Controller; the Track Model throws it and CTC receives the report",
            async () => await rig.System.OnTrackModel(track => track.FindBlock("RED-52")!.Switch) == SwitchPosition.Reverse
                && await rig.System.OnCtc(ctc => ctc.State.FindBlock("RED-52")!.Switch) == SwitchPosition.Reverse, TimeSpan.FromSeconds(30));

        int ebBefore = observer.EmergencyBrakes.Count;
        r.Log($"Track Controller maintenance mode for the manual switch; trains moving: [{string.Join(", ", await rig.MovingTrainsAsync())}]");
        await rig.WaysideThread.DoAsync(() => rig.Wayside.IsMaintenanceMode = true);
        await rig.WaitAsync("Track Controller maintenance mode", () => rig.WaysideThread.GetAsync(() => rig.Wayside.Snapshot.IsMaintenanceMode), TimeSpan.FromSeconds(10));
        await rig.WaysideThread.DoAsync(() =>
        {
            rig.Wayside.ManualTarget = "RED-52";
            rig.Wayside.ManualAction = "Switch normal";
            rig.Wayside.SendManualCommand.Execute(null);
        });
        await r.Check("S2.8", "6.8", "Manual switch RED-52 Reverse -> Normal from the Track Controller UI in maintenance mode; the Track Model throws it and CTC shows it",
            async () => await rig.System.OnTrackModel(track => track.FindBlock("RED-52")!.Switch) == SwitchPosition.Normal
                && await rig.System.OnCtc(ctc => ctc.State.FindBlock("RED-52")!.Switch) == SwitchPosition.Normal, TimeSpan.FromSeconds(30));
        await rig.WaysideThread.DoAsync(() => rig.Wayside.IsMaintenanceMode = false);
        await rig.WaitAsync("Track Controller leaves maintenance mode", async () => !await rig.WaysideThread.GetAsync(() => rig.Wayside.Snapshot.IsMaintenanceMode), TimeSpan.FromSeconds(10));
        await rig.System.OnCtcAsync(ctc => ctc.ReopenBlockAsync("RED-52"));
        var windowEbs = observer.EmergencyBrakes.Skip(ebBefore).ToList();
        r.Log($"Emergency brakes during the Track Controller maintenance window: {(windowEbs.Count == 0 ? "none" : string.Join(" | ", windowEbs))}");
        await r.Check("S2.8c", "-", "With every train standing, the Track Controller maintenance window emergency-brakes no train", () => Task.FromResult(windowEbs.Count == 0), TimeSpan.FromSeconds(1));

        await rig.System.OnCtcAsync(ctc => ctc.ReopenBlockAsync(closeBlock));
        await rig.WaitAsync($"{closeBlock} reopened", async () =>
        {
            bool open = await rig.WaysideThread.GetAsync(() => rig.Wayside.Snapshot.Blocks.Single(b => b.BlockId == closeBlock).Maintenance == "Open");
            if (open) observer.ClearUnsafe(closeBlock); // the Track Controller confirmed it: entering is allowed from now on
            return open;
        }, TimeSpan.FromSeconds(30));
        await r.Check("S2.9", "2.4", $"Reopen {closeBlock}: confirmed Open in CTC and Train 001 continues past it",
            async () => await rig.System.OnCtc(ctc => ctc.State.FindBlock(closeBlock)!.ConfirmedMaintenanceState) == MaintenanceState.Open && observer.Entered("001", closeBlock), TimeSpan.FromSeconds(120));

        // ------------------------------------------------------------------ Scenario 3: track and environment
        r.Section("Scenario 3 - track and environment");
        await rig.ClockAsync(SimulationClockCommand.SetSpeed, speed: 1); // demonstrations at 1x (10x produced authority emergency brakes at line speed)
        var b108 = await rig.System.OnTrackModel(track => track.FindBlock("GREEN-108")!);
        r.Log($"GREEN-108 properties: length {b108.LengthMeters} m, grade {b108.GradePercent} %, elevation {b108.ElevationMeters} m, limit {b108.SpeedLimitMetersPerSecond * 3.6:0} km/h, direction {b108.TravelDirection}, crossing {b108.HasCrossing}, heater {b108.HasHeater}");
        await r.Check("S3.2", "3.1", "Track Model block data: length, grade, elevation, speed limit, direction, crossing, heater (GREEN-108)",
            () => Task.FromResult(b108.LengthMeters > 0 && b108.HasCrossing && b108.TravelDirection.Length > 0), TimeSpan.FromSeconds(1));
        await r.Check("S3.3", "3.5/5.3", "Track circuit: the speed and authority on Train 001's head block in the Track Model are what the Train Model received",
            async () =>
            {
                var head = await rig.System.OnTrackModel(track => track.FindTrackedTrain("001") is { } tt ? track.FindBlock(tt.HeadBlockId) : null);
                var s = await rig.TrainModel.StateAsync("001");
                if (head is null || s is null) return false;
                bool ok = Math.Abs(head.CommandedSpeedMetersPerSecond - s.CommandedSpeedMetersPerSecond) < 0.01 && s.CommandedAuthorityMeters > 0 && head.AuthorityMeters > 0;
                if (ok) r.Log($"  Track Model {head.Id}: {head.CommandedSpeedMetersPerSecond:0.00} m/s, {head.AuthorityMeters:0} m; Train Model: {s.CommandedSpeedMetersPerSecond:0.00} m/s, {s.CommandedAuthorityMeters:0} m");
                return ok;
            }, TimeSpan.FromSeconds(30));
        await r.Check("S3.4", "3.2", "Stations have ticket sales and waiting passengers in the Track Model",
            () => rig.System.OnTrackModel(track => track.Layout.Blocks.Any(b => b.LineId == "Green" && b.StationTicketsPerHour > 0) && track.Layout.Blocks.Any(b => b.LineId == "Green" && b.WaitingPassengers > 0)), TimeSpan.FromSeconds(10));

        await rig.SetTemperatureAsync(-6.7, "Green"); // 20 °F
        await r.Check("S3.6", "3.6/3.7", "20 °F on the Green Line (Send-TrackModelTemperature.ps1 message): every heated Green block's heater turns on",
            () => rig.System.OnTrackModel(track => track.Layout.Blocks.Where(b => b.LineId == "Green" && b.HasHeater).All(b => b.HeaterOn || b.PowerFailure)
                && track.Layout.Blocks.Any(b => b.LineId == "Green" && b.HasHeater)), TimeSpan.FromSeconds(30));
        await rig.SetTemperatureAsync(20, "Green");
        await r.Check("S3.6b", "3.7", "Back to 68 °F: heaters turn off",
            () => rig.System.OnTrackModel(track => track.Layout.Blocks.Where(b => b.LineId == "Green").All(b => !b.HeaterOn)), TimeSpan.FromSeconds(30));

        foreach (var (fault, label) in new[] { (FailureRecoveryIntegrationTests.TrackFault.BrokenRail, "broken rail"), (FailureRecoveryIntegrationTests.TrackFault.TrackCircuit, "track circuit failure"), (FailureRecoveryIntegrationTests.TrackFault.Power, "power failure") })
        {
            string block = await rig.FreeBlockAsync();
            observer.MarkUnsafe(block, label);
            await FailureRecoveryIntegrationTests.InjectAsync(rig.System, block, fault);
            await r.Check($"S3.7-{fault}", "3.9", $"{label} on {block} (no train): Track Model lists it, the Track Controller and CTC show it occupied/unsafe",
                async () => await rig.System.OnTrackModel(track => track.FindBlock(block) is { } b && (b.BrokenRail || b.TrackCircuitFailure || b.PowerFailure))
                    && await rig.WaysideThread.GetAsync(() => rig.Wayside.Snapshot.Blocks.Single(x => x.BlockId == block).Occupancy) != OccupancyState.Clear
                    && await rig.System.OnCtc(ctc => ctc.State.FindBlock(block)!.Occupancy) != OccupancyState.Clear, TimeSpan.FromSeconds(30));
            await r.Check($"S3.7-{fault}-auth", "3.9", $"No authority reaches into {block} while it has a {label}",
                async () => !await rig.WaysideThread.GetAsync(() => rig.Wayside.Snapshot.Blocks.Any(x => x.Request is not null && x.BlockId != block && GrantReaches(rig, x, block))), TimeSpan.FromSeconds(5));
            await FailureRecoveryIntegrationTests.InjectAsync(rig.System, block, null);
            await r.Check($"S3.7-{fault}-clear", "3.9", $"{label} cleared: {block} clear again in the Track Model, the Track Controller and CTC",
                async () => await rig.System.OnCtc(ctc => ctc.State.FindBlock(block)!.Occupancy) == OccupancyState.Clear
                    && await rig.WaysideThread.GetAsync(() => rig.Wayside.Snapshot.Blocks.Single(x => x.BlockId == block).Occupancy) == OccupancyState.Clear, TimeSpan.FromSeconds(30));
            observer.ClearUnsafe(block);
        }

        // ------------------------------------------------------------------ Scenario 4: inside the train (Train 001)
        r.Section("Scenario 4 - inside the train");
        await r.Check("S4.1", "5.0", "Train 001 under power: P > 0, v > 0 and acceleration reported by the Train Model",
            async () =>
            {
                var s = await rig.TrainModel.StateAsync("001");
                var power = rig.Slot("001").LastOutput?.Commands.PowerCommandWatts ?? 0;
                bool ok = s is { VelocityMetersPerSecond: > 1 } && power > 0 && s.AccelerationMetersPerSecondSquared != 0;
                if (ok) r.Log($"  001 v={s!.VelocityMetersPerSecond:0.00} m/s a={s.AccelerationMetersPerSecondSquared:0.000} m/s² grade={s.GradePercent:0.0}% P={power:0} W passengers={s.PassengerCount}; F=P/v={power / s.VelocityMetersPerSecond:0} N");
                return ok;
            }, TimeSpan.FromSeconds(120));
        var display = await rig.TrainModel.OnUiAsync(vm => { vm.SelectedTrainId = "001"; return (vm.LengthDisplay, vm.HeightDisplay, vm.TotalWeightDisplay, vm.MaxCapacityCrewDisplay, vm.OnboardLoadDisplay, vm.ActualSpeedDisplay, vm.PowerCommandDisplay); });
        r.Log($"Train Model display: length {display.LengthDisplay}, height {display.HeightDisplay}, weight {display.TotalWeightDisplay}, capacity/crew {display.MaxCapacityCrewDisplay}, onboard {display.OnboardLoadDisplay}, speed {display.ActualSpeedDisplay}, power {display.PowerCommandDisplay}");
        await r.Check("S4.2", "5.1/5.2", "Train Model shows length, height, mass, crew and passenger count for Train 001",
            () => Task.FromResult(display.LengthDisplay != "--" && display.HeightDisplay != "--" && display.MaxCapacityCrewDisplay.Contains("crew") && display.OnboardLoadDisplay != "--"), TimeSpan.FromSeconds(1));
        await r.Check("S4.5", "5.7", "Beacon information received by Train 001 (station name and platform side)",
            () => Task.FromResult(observer.BeaconsSeen("001").Count > 0), TimeSpan.FromSeconds(5));
        r.Log($"Beacons seen by Train 001: {string.Join(", ", observer.BeaconsSeen("001").Take(8))}");

        await rig.TrainModel.OnUiAsync(vm => { vm.SelectedTrainId = "001"; vm.PassengerEmergencyBrakeCommand.Execute(null); return 0; });
        await r.Check("S4.8", "5.8", "Passenger emergency brake: Train 001 stops with the emergency brake",
            async () => (await rig.TrainModel.StateAsync("001")) is { EmergencyBrakeEngaged: true } || observer.EmergencyBrakes.Any(e => e.StartsWith("001") && e.Contains("Passenger")), TimeSpan.FromSeconds(30));
        await rig.WaitStandingAsync("001", TimeSpan.FromSeconds(60));
        rig.Slot("001").Driver.PressEmergencyBrakeReset();
        await r.Check("S4.8b", "5.8/4.2", "Driver's E-brake reset releases it once stopped and Train 001 moves again",
            async () => (await rig.TrainModel.StateAsync("001")) is { EmergencyBrakeEngaged: false, VelocityMetersPerSecond: > 0.5 }, TimeSpan.FromSeconds(60));

        foreach (var (command, expected, name) in new[] { ("engine", ControllerFailure.Engine, "engine"), ("signal", ControllerFailure.SignalPickup, "signal pickup"), ("brake", ControllerFailure.Brake, "brake") })
        {
            await rig.WaitMovingAsync("001", TimeSpan.FromSeconds(60));
            await rig.TrainModel.OnUiAsync(vm =>
            {
                vm.SelectedTrainId = "001";
                (command switch { "engine" => vm.ToggleEngineFailureCommand, "signal" => vm.ToggleSignalFailureCommand, _ => vm.ToggleBrakeFailureCommand }).Execute(null);
                return 0;
            });
            if (command == "brake")
            {
                rig.Slot("001").Driver.ServiceBrakeRequested = true; // a brake failure shows only when the brake is used
            }

            await r.Check($"S4.10-{command}", "5.95", $"{name} failure: the Train Controller detects it (failure lamp) and stops Train 001",
                () => Task.FromResult((rig.Slot("001").LastOutput?.Display.Failures ?? ControllerFailure.None).HasFlag(expected)), TimeSpan.FromSeconds(45));
            await rig.WaitStandingAsync("001", TimeSpan.FromSeconds(60));
            await rig.TrainModel.OnUiAsync(vm =>
            {
                vm.SelectedTrainId = "001";
                (command switch { "engine" => vm.ToggleEngineFailureCommand, "signal" => vm.ToggleSignalFailureCommand, _ => vm.ToggleBrakeFailureCommand }).Execute(null);
                return 0;
            });
            rig.Slot("001").Driver.ServiceBrakeRequested = false;
            await Task.Delay(1500);
            bool latched = (rig.Slot("001").LastOutput?.Display.Failures ?? ControllerFailure.None).HasFlag(expected);
            rig.Slot("001").Driver.PressResetFailures();
            await Task.Delay(500);
            if (rig.Slot("001").LastOutput?.Display.EmergencyBrakeLatched == true)
            {
                rig.Slot("001").Driver.PressEmergencyBrakeReset();
            }

            await r.Check($"S4.10-{command}-reset", "5.95", $"{name} failure fixed in the Train Model (still latched before the reset: {latched}), Reset failures: Train 001 resumes",
                async () => (rig.Slot("001").LastOutput?.Display.Failures ?? ControllerFailure.None) == ControllerFailure.None
                    && (await rig.TrainModel.StateAsync("001"))?.VelocityMetersPerSecond > 0.5, TimeSpan.FromSeconds(60));
        }

        // ------------------------------------------------------------------ Scenario 5: the cab (Train 001, then 002)
        r.Section("Scenario 5 - driver and engineer");
        await rig.WaitMovingAsync("001", TimeSpan.FromSeconds(60));
        await r.Check("S5.1", "4.0/4.6", "Automatic: setpoint follows the commanded speed; remaining authority > 0 and shown",
            () => Task.FromResult(rig.Slot("001").LastOutput is { } o && o.Display.CommandedSpeedMetersPerSecond > 0 && o.Display.RemainingAuthorityMeters > 0
                && o.Display.SetpointSpeedMetersPerSecond <= o.Display.CommandedSpeedMetersPerSecond + 1e-6), TimeSpan.FromSeconds(30));
        rig.Slot("001").SetEngineerSettings(kp: 50_000, ki: 5_000);
        await r.Check("S5.3", "4.4", "Engineer sets Kp/Ki and they apply", () => Task.FromResult(rig.Slot("001").Engineer.Kp == 50_000 && rig.Slot("001").Engineer.Ki == 5_000), TimeSpan.FromSeconds(1));
        rig.Slot("001").SetEngineerSettings(kp: EngineerSettings.DefaultKp, ki: EngineerSettings.DefaultKi);
        await r.Check("S5.3b", "4.4", "Gains restored to 100 000 / 10 000", () => Task.FromResult(rig.Slot("001").Engineer.Kp == EngineerSettings.DefaultKp), TimeSpan.FromSeconds(1));

        rig.Slot("001").Driver.Mode = OperatingMode.Manual;
        rig.Slot("001").Driver.RequestedSpeedMetersPerSecond = 3.0;
        await r.Check("S5.4", "4.5", "Manual: driver requests 3 m/s (6.7 mph); setpoint 3 m/s",
            () => Task.FromResult(rig.Slot("001").LastOutput?.Display.SetpointSpeedMetersPerSecond is > 2.9 and < 3.1), TimeSpan.FromSeconds(15));
        rig.Slot("001").Driver.RequestedSpeedMetersPerSecond = 100.0;
        await r.Check("S5.4b", "4.5", "Manual: an excessive request is capped at the commanded speed (safety limit enforced)",
            () => Task.FromResult(rig.Slot("001").LastOutput is { } o && o.Display.SetpointSpeedMetersPerSecond <= o.Display.CommandedSpeedMetersPerSecond + 1e-6), TimeSpan.FromSeconds(15));
        rig.Slot("001").Driver.ClearRequestedSpeed();
        rig.Slot("001").Driver.ServiceBrakeRequested = true;
        await r.Check("S5.5", "4.3", "Driver service brake applied", () => Task.FromResult(rig.Slot("001").LastOutput?.Commands.ServiceBrakeCommand == true), TimeSpan.FromSeconds(10));
        rig.Slot("001").Driver.ServiceBrakeRequested = false;
        rig.Slot("001").Driver.PressEmergencyBrake();
        await r.Check("S5.5b", "4.2", "Driver emergency brake applied", () => Task.FromResult(rig.Slot("001").LastOutput?.Commands.EmergencyBrakeCommand == true), TimeSpan.FromSeconds(10));
        await rig.WaitStandingAsync("001", TimeSpan.FromSeconds(60));
        rig.Slot("001").Driver.PressEmergencyBrakeReset();
        rig.Slot("001").Driver.Mode = OperatingMode.Automatic;
        await r.Check("S5.5c", "4.2", "E-brake reset once stopped; back in Automatic Train 001 moves again",
            async () => (await rig.TrainModel.StateAsync("001")) is { EmergencyBrakeEngaged: false, VelocityMetersPerSecond: > 0.5 }, TimeSpan.FromSeconds(60));
        rig.Slot("001").Driver.LeftDoorsOpenRequested = true;
        await Task.Delay(2000);
        await r.Check("S5.7", "4.8", "Door interlock: a door request while moving keeps the doors closed",
            async () => (await rig.TrainModel.StateAsync("001")) is { LeftDoorOpen: false, VelocityMetersPerSecond: > 0.5 }, TimeSpan.FromSeconds(1));
        rig.Slot("001").Driver.LeftDoorsOpenRequested = false;
        rig.Slot("001").Driver.CabinTemperatureSetpointCelsius = 18.0;
        rig.Slot("001").Driver.ExteriorLightsRequested = !rig.Slot("001").Driver.ExteriorLightsRequested;
        bool lightsWanted = rig.Slot("001").Driver.ExteriorLightsRequested;
        await r.Check("S5.6", "4.1/5.4", "Cabin setpoint 64.4 °F reaches the Train Model and the cabin temperature moves toward it",
            async () => rig.Slot("001").LastOutput?.Commands.CabinTemperatureSetpointCelsius == 18.0 && (await rig.TrainModel.StateAsync("001"))?.CabinTemperatureCelsius < 20.5, TimeSpan.FromSeconds(60));
        await r.Check("S5.7b", "4.7/5.5", "Exterior lights toggle reaches the Train Model",
            async () => (await rig.TrainModel.StateAsync("001"))?.ExteriorLightsOn == lightsWanted, TimeSpan.FromSeconds(15));

        // Station service: Train 001 (returning to the yard) is given a new destination, the next station ahead.
        string? nextStation = await rig.NextStationAheadAsync("001", minimumMeters: 600);
        r.Log($"Re-planning Train 001 to stop at {nextStation}.");
        if (nextStation is not null)
        {
            string station = nextStation;
            await rig.System.OnCtcAsync(ctc => ctc.UpdateMovementPlanStopAsync("001", 0, station, ctc.State.SystemTime + TimeSpan.FromMinutes(4), TimeSpan.FromSeconds(20)));
        }

        int announcementsBefore = observer.Announcements("001").Count();
        await r.Check("S5.8", "4.9/5.7", $"Approaching {nextStation}: beacon received and station announced",
            () => Task.FromResult(observer.Announcements("001").Count() > announcementsBefore), TimeSpan.FromSeconds(180));
        await r.Check("S5.8b", "4.9/4.8", $"Train 001 stops at {nextStation} with the platform-side doors open, dwells and departs",
            async () => observer.StoppedAt("001", nextStation ?? "?") && (await rig.TrainModel.StateAsync("001"))?.VelocityMetersPerSecond > 0.5, TimeSpan.FromSeconds(180));
        r.Log($"Announcements: {string.Join(" | ", observer.Announcements("001").Distinct().TakeLast(6))}; door events: {string.Join(" | ", observer.DoorEvents.Where(e => e.StartsWith("001")).TakeLast(6))}");

        // Safety-critical architecture: Train 002 (simulated Pi) loses its link while it stands at Dormont; Train 001 keeps running.
        var t002 = await rig.Train("002");
        r.Log($"Train 002 before the hardware demonstration: {t002?.CurrentBlockId} {t002?.Phase} {t002?.Purpose}; Pi link {rig.PiLinkState}; fail-safe {rig.Slot("002").LastOutput?.IsFailSafe}");
        await r.Check("S5.9a", "4.10", "Train 002 waits at Dormont under the Pi controller (link active, not fail-safe)",
            () => Task.FromResult(rig.Slot("002").LastOutput is { IsFailSafe: false } && rig.PiLinkState is HardwareConnectionState.Active or HardwareConnectionState.Ready), TimeSpan.FromSeconds(30));
        await rig.WaitMovingAsync("001", TimeSpan.FromSeconds(120));
        int ebs001 = observer.EmergencyBrakes.Count(e => e.StartsWith("001"));
        var linkLost = Stopwatch.StartNew();
        await rig.StopPiAsync();
        await r.Check("S5.9", "4.10", "Pi link lost: Train 002 fails safe (emergency brake, power 0) within the timeout",
            () => Task.FromResult(rig.Slot("002").LastOutput is { IsFailSafe: true, Commands.EmergencyBrakeCommand: true, Commands.PowerCommandWatts: 0 }), TimeSpan.FromSeconds(10));
        r.Log($"Train 002 fail-safe {linkLost.ElapsedMilliseconds} ms after the Pi stopped; causes {rig.Slot("002").LastOutput?.Display.EmergencyBrakeCauses}; link {rig.PiLinkState}; Train Model EB {(await rig.TrainModel.StateAsync("002"))?.EmergencyBrakeEngaged}");
        await Task.Delay(3000);
        await r.Check("S5.9b", "4.10", "Train 001 keeps running normally during Train 002's link loss (no new emergency brake)",
            async () => (await rig.TrainModel.StateAsync("001"))?.VelocityMetersPerSecond > 0.5 && observer.EmergencyBrakes.Count(e => e.StartsWith("001")) == ebs001, TimeSpan.FromSeconds(10));
        await rig.StartPiAsync();
        await rig.WaitAsync("Pi link reconnects", () => Task.FromResult(rig.PiLinkState is not HardwareConnectionState.Faulted and not HardwareConnectionState.Disconnected), TimeSpan.FromSeconds(10));
        await Task.Delay(TimeSpan.FromSeconds(3));
        bool latchedAfterReconnect = rig.Slot("002").LastOutput?.IsFailSafe == true;
        rig.Slot("002").Driver.PressResetFailures();
        await Task.Delay(500);
        if (rig.Slot("002").LastOutput?.Display.EmergencyBrakeLatched == true)
        {
            rig.Slot("002").Driver.PressEmergencyBrakeReset();
        }

        await r.Check("S5.9c", "4.10", $"Pi back (still latched before Reset failures: {latchedAfterReconnect}) + Reset failures: Train 002 leaves fail-safe under the Pi",
            () => Task.FromResult(rig.Slot("002").LastOutput is { IsFailSafe: false, Commands.EmergencyBrakeCommand: false }), TimeSpan.FromSeconds(30));
        r.Log($"Train 002 after recovery: link {rig.PiLinkState}, failures {rig.Slot("002").LastOutput?.Display.Failures}, causes {rig.Slot("002").LastOutput?.Display.EmergencyBrakeCauses}");

        // Optional finale: the dispatcher shortens Train 002's long Dormont dwell (only once Train 001 is clear of GREEN-77..101).
        bool clearOfLoop = observer.Entered("001", "GREEN-101");
        t002 = await rig.Train("002");
        r.Log($"Train 001 clear of the loop: {clearOfLoop}; Train 002 {t002?.CurrentBlockId} {t002?.Phase}");
        if (clearOfLoop && t002 is { Phase: TrainMovementPhase.Dwelling or TrainMovementPhase.Arrived, CurrentStop: { } dwellStop })
        {
            await rig.System.OnCtcAsync(ctc => ctc.UpdateMovementPlanStopAsync("002", 0, dwellStop.BlockId, dwellStop.ArrivalTime, TimeSpan.FromSeconds(5)));
        }

        await r.Check("S5.9d", "4.10", "Train 002 departs Dormont under the Pi controller after its dwell is shortened",
            async () => (await rig.TrainModel.StateAsync("002"))?.VelocityMetersPerSecond > 1.0 && rig.Slot("002").LastOutput is { IsFailSafe: false }, TimeSpan.FromSeconds(120));

        await r.Check("S5.10", "6.9", "GL-H (Pi runtime) still reports fresh feedback at the end of the presentation",
            async () => await rig.WaysideThread.GetAsync(() => rig.Wayside.Snapshot.Blocks.Single(b => b.BlockId == "GREEN-105").IsFresh), TimeSpan.FromSeconds(10));

        // ------------------------------------------------------------------ Reset after the presentation, with failures still active
        r.Section("Reset System after the presentation (failures still active)");
        string resetFault = await rig.FreeBlockAsync();
        await FailureRecoveryIntegrationTests.InjectAsync(rig.System, resetFault, FailureRecoveryIntegrationTests.TrackFault.BrokenRail);
        await rig.TrainModel.OnUiAsync(vm => { vm.SelectedTrainId = "001"; vm.ToggleEngineFailureCommand.Execute(null); return 0; });
        await rig.System.OnCtcAsync(ctc => ctc.CloseBlockAsync("GREEN-140"));
        await rig.SetTemperatureAsync(-6.7, "Green");
        await Task.Delay(2000);
        var reset2 = await rig.ResetSystemAsync();
        await r.Check("R.1", "-", $"Reset System completes after the full run with failures, a closure and two trains on the line ({reset2.Stage}: {reset2.Detail})",
            () => Task.FromResult(reset2.Stage == SystemResetStage.Completed), TimeSpan.FromSeconds(1));
        await Task.Delay(2000);
        var after = await rig.System.OnTrackModel(track => (Failures: track.Layout.Blocks.Where(b => b.BrokenRail || b.TrackCircuitFailure || b.PowerFailure).Select(b => b.Id).ToList(),
            Tracked: track.TrackedTrains.Count, Switch13: track.FindBlock("GREEN-13")!.Switch, Switch85: track.FindBlock("GREEN-85")!.Switch,
            Heaters: track.Layout.Blocks.Count(b => b.HeaterOn), Closed: track.Layout.Blocks.Count(b => b.IsClosed),
            Tickets: track.Layout.Blocks.Sum(b => b.StationTicketsPerHour)));
        var ctcAfter = await rig.System.OnCtc(ctc => (Trains: ctc.State.DispatchedTrains.Count, Queue: ctc.State.DispatchQueue.Count, Schedule: ctc.State.ScheduledTrains.Count,
            Closed140: ctc.State.FindBlock("GREEN-140")!.ConfirmedMaintenanceState, Requested140: ctc.State.FindBlock("GREEN-140")!.RequestedMaintenanceState,
            Green: ctc.State.FindLine("Green")!.TicketSalesPerHour, Mode: ctc.OperatingMode));
        r.Log($"After reset: Track Model failures [{string.Join(",", after.Failures)}], tracked trains {after.Tracked}, GREEN-13 {after.Switch13}, GREEN-85 {after.Switch85}, heaters on {after.Heaters}, closed blocks {after.Closed}, station tickets {after.Tickets}; "
            + $"Train Model roster [{string.Join(",", await rig.TrainModel.RosterAsync())}]; CTC trains {ctcAfter.Trains}, queue {ctcAfter.Queue}, schedule {ctcAfter.Schedule}, GREEN-140 {ctcAfter.Closed140}/{ctcAfter.Requested140}, Green throughput {ctcAfter.Green}, mode {ctcAfter.Mode}; "
            + $"TC 001 failures {rig.Slot("001").LastOutput?.Display.Failures}; TC maintenance {await rig.WaysideThread.GetAsync(() => rig.Wayside.Snapshot.IsMaintenanceMode)}; clock {rig.Clock.Current.SystemTime} paused={rig.Clock.Current.IsPaused} x{rig.Clock.Current.SpeedMultiplier}");
        await r.Check("R.2", "-", "No train remains in CTC, the Track Model or the Train Model; queue and schedule empty; the clock is back at 09:00:00, paused, 1x",
            async () => ctcAfter.Trains == 0 && ctcAfter.Queue == 0 && ctcAfter.Schedule == 0 && after.Tracked == 0
                && (await rig.TrainModel.RosterAsync()).Length == 0 && rig.Clock.Current.IsPaused && rig.Clock.Current.SystemTime == DayStart && rig.Clock.Current.SpeedMultiplier == 1, TimeSpan.FromSeconds(30));
        await r.Check("R.3", "-", $"Track failures, closures and heaters are cleared by Reset System (failures left: {after.Failures.Count}, closed: {after.Closed}, heaters on: {after.Heaters})",
            () => Task.FromResult(after.Failures.Count == 0 && after.Closed == 0 && after.Heaters == 0), TimeSpan.FromSeconds(1));
        await r.Check("R.3b", "-", "CTC shows GREEN-140 open again after the reset (maintenance cleared)",
            () => rig.System.OnCtc(ctc => ctc.State.FindBlock("GREEN-140")!.ConfirmedMaintenanceState == MaintenanceState.Open), TimeSpan.FromSeconds(20));
        await r.Check("R.4", "-", "Train Controller failure latches are clean after Reset System",
            () => Task.FromResult(rig.Slot("001").LastOutput is null or { Display.Failures: ControllerFailure.None }), TimeSpan.FromSeconds(1));
        await rig.ClockAsync(SimulationClockCommand.SetSpeed, speed: 10);
        await rig.ClockAsync(SimulationClockCommand.Run);
        await r.Check("R.5", "-", "After the reset the Green feedback is fresh again",
            () => rig.System.OnCtc(ctc => ctc.State.FindBlock("GREEN-63") is { Occupancy: OccupancyState.Clear, IsStatusStale: false }), TimeSpan.FromSeconds(30));
        await rig.System.OnCtc(ctc => { ctc.SetOperatingMode(CtcOperatingMode.Manual); return 0; });
        var manual2 = await rig.System.OnCtc(ctc => new ManualDispatchViewModel(ctc) { Line = ctc.State.FindLine("Green") });
        string again = await rig.ManualDispatchAsync(manual2, "001", "GREEN-63", "GREEN-73", await rig.System.OnCtc(ctc => ctc.State.SystemTime + TimeSpan.FromMinutes(4)));
        r.Log($"Second run: {again}");
        await r.Check("R.6", "-", "Second run: Train 001 dispatched again with the same ID and reaches GREEN-65",
            async () => (await rig.Train("001"))?.CurrentBlockId is "GREEN-65" or "GREEN-66" or "GREEN-67" or "GREEN-68", TimeSpan.FromSeconds(90));
        var builder2 = await rig.System.OnCtc(ctc => new ScheduleBuilderViewModel(ctc) { Line = ctc.State.FindLine("Green") });
        await rig.System.OnCtc(ctc => { ctc.SetOperatingMode(CtcOperatingMode.Automatic); builder2.LoadCsv(File.ReadAllText(SchedulePath), "wp3-green-schedule.csv"); builder2.QueueScheduleCommand.Execute(null); return 0; });
        await r.Check("R.7", "-", "Second run: the schedule reloads and Train 002 is dispatched again by the Pi controller",
            async () => (await rig.Train("002"))?.ReleaseStatus == TrainReleaseStatus.DetectedOnTrack && rig.Slot("002").LastOutput is { IsFailSafe: false }, TimeSpan.FromSeconds(90));

        // ------------------------------------------------------------------ Verdict
        r.Log($"Emergency brakes over the run: {(observer.EmergencyBrakes.IsEmpty ? "none" : string.Join(" | ", observer.EmergencyBrakes))}");
        r.Log($"Safety violations: {(observer.Violations.IsEmpty ? "none" : string.Join(" | ", observer.Violations))}");
        r.Finish();
        Assert.IsEmpty(observer.Violations, string.Join(" | ", observer.Violations));
        Assert.IsEmpty(r.Failed, "Failed checkpoints: " + string.Join(" | ", r.Failed));
    }

    /// <summary>
    /// WP3 dry-run finding (Remaining_Issues.md WP3-01): two Green trains returning to the yard through the GREEN-77..85
    /// section, which a train uses outbound (77 -> 85) and again inbound (85 -> 77) around the GREEN-86..100 loop. Train 003
    /// is dispatched (GREEN-63 -> GREEN-70, then its automatic yard return) when Train 001 is in <paramref name="leaderBlock"/>.
    /// Both must leave the loop (enter GREEN-101). GREEN-66: 003 follows 001 in the same direction (passed in the dry run).
    /// GREEN-86: 001 is already in the loop when 003 requests the section in the opposite direction (deadlocked in the dry run).
    /// </summary>
    [TestMethod]
    [TestCategory("WP3-KnownIssue")]
    [Timeout(1_200_000, CooperativeCancellation = true)]
    [DataRow("GREEN-66")]
    [DataRow("GREEN-86")]
    public async Task TwoGreenTrainsReturningToTheYard_BothLeaveTheLoop(string leaderBlock)
    {
        await using var rig = await Wp3Rig.StartAsync();
        var r = rig.Report;
        await using var observer = new Wp3Observer(rig);
        await rig.ClockAsync(SimulationClockCommand.ConfigureStartTime, DayStart);
        Assert.AreEqual(SystemResetStage.Completed, (await rig.ResetSystemAsync()).Stage);
        await rig.WaitAsync("fresh feedback", () => rig.System.OnCtc(ctc => ctc.State.FindBlock("GREEN-63") is { Occupancy: OccupancyState.Clear, IsStatusStale: false }), TimeSpan.FromSeconds(30));
        await rig.ClockAsync(SimulationClockCommand.SetSpeed, speed: 10);
        await rig.ClockAsync(SimulationClockCommand.Run);
        await rig.System.OnCtc(ctc => { ctc.SetOperatingMode(CtcOperatingMode.Manual); return 0; });
        var manual = await rig.System.OnCtc(ctc => new ManualDispatchViewModel(ctc) { Line = ctc.State.FindLine("Green") });
        r.Log(await rig.ManualDispatchAsync(manual, "001", "GREEN-63", "GREEN-73", await rig.System.OnCtc(ctc => ctc.State.SystemTime + TimeSpan.FromMinutes(4))));
        await rig.WaitAsync($"Train 001 in {leaderBlock}", () => Task.FromResult(observer.Entered("001", leaderBlock)), TimeSpan.FromMinutes(5));
        r.Log(await rig.ManualDispatchAsync(manual, "003", "GREEN-63", "GREEN-70", await rig.System.OnCtc(ctc => ctc.State.SystemTime + TimeSpan.FromMinutes(4))));
        bool first = await rig.WaitAsync("Train 001 leaves the loop (GREEN-101)", () => Task.FromResult(observer.Entered("001", "GREEN-101")), TimeSpan.FromMinutes(8));
        bool second = await rig.WaitAsync("Train 003 leaves the loop (GREEN-101)", () => Task.FromResult(observer.Entered("003", "GREEN-101")), TimeSpan.FromMinutes(6));
        r.Log($"Switch history: {observer.SwitchHistory()}");
        r.Log($"Emergency brakes: {string.Join(" | ", observer.EmergencyBrakes)}");
        r.Finish();
        Assert.IsEmpty(observer.Violations, string.Join(" | ", observer.Violations));
        Assert.IsTrue(first && second, $"Both trains leave the loop (001: {first}, 003: {second}).");
    }

    /// <summary>
    /// WP3 dry-run diagnostic: one train alone on the Red Line near line speed, first at 1x and then at 10x; counts the
    /// authority-violation emergency brakes it makes at each speed (dry-run finding WP3-07).
    /// </summary>
    [TestMethod]
    [TestCategory("WP3-Diagnostic")]
    [Timeout(900_000, CooperativeCancellation = true)]
    public async Task SingleTrainNearLineSpeed_EmergencyBrakesAtOneAndTenTimes()
    {
        await using var rig = await Wp3Rig.StartAsync();
        var r = rig.Report;
        await using var observer = new Wp3Observer(rig);
        await rig.ClockAsync(SimulationClockCommand.ConfigureStartTime, DayStart);
        Assert.AreEqual(SystemResetStage.Completed, (await rig.ResetSystemAsync()).Stage);
        await rig.WaitAsync("fresh feedback", () => rig.System.OnCtc(ctc => ctc.State.FindBlock("RED-9") is { Occupancy: OccupancyState.Clear, IsStatusStale: false }), TimeSpan.FromSeconds(30));
        await rig.ClockAsync(SimulationClockCommand.SetSpeed, speed: 1);
        await rig.ClockAsync(SimulationClockCommand.Run);
        await rig.System.OnCtc(ctc => { ctc.SetOperatingMode(CtcOperatingMode.Manual); return 0; });
        var manual = await rig.System.OnCtc(ctc => new ManualDispatchViewModel(ctc) { Line = ctc.State.FindLine("Red") });
        r.Log(await rig.ManualDispatchAsync(manual, "003", "RED-9", "RED-24", await rig.System.OnCtc(ctc => ctc.State.SystemTime + TimeSpan.FromMinutes(2))));
        await Task.Delay(TimeSpan.FromSeconds(150));
        var atOne = observer.EmergencyBrakes.ToList();
        r.Log($"1x: {atOne.Count} emergency brake(s): {string.Join(" | ", atOne)}");
        await rig.ClockAsync(SimulationClockCommand.SetSpeed, speed: 10);
        await Task.Delay(TimeSpan.FromSeconds(60));
        var atTen = observer.EmergencyBrakes.Skip(atOne.Count).ToList();
        r.Log($"10x: {atTen.Count} emergency brake(s): {string.Join(" | ", atTen)}");
        r.Finish();
        Assert.IsEmpty(observer.Violations, string.Join(" | ", observer.Violations));
    }

    private static bool GrantReaches(Wp3Rig rig, TrackController.Contracts.Messages.WaysideBlockStatus status, string block)
    {
        // The granted authority (from the target block's entry) reaches the far end of the faulted block's predecessor and into it.
        var path = new[] { status.BlockId }.Concat(status.Request!.PathBlockIds).ToList();
        int index = path.IndexOf(block);
        if (index <= 0) return false;
        double before = path.Take(index).Sum(id => rig.Lengths.GetValueOrDefault(id));
        return status.AuthorizedAuthorityMeters > before + 0.01;
    }

    internal sealed class NoSender : CTC.Core.Interfaces.IMessageSender
    {
        public Task SendAsync<TMessage>(TMessage message, CancellationToken cancellationToken = default)
            where TMessage : class => Task.CompletedTask;
    }
}

/// <summary>Checkpoint recorder: every presentation step with its rubric item, PASS/FAIL, simulated time and detail.</summary>
internal sealed class Wp3Report(Func<TimeSpan> simTime)
{
    private readonly Stopwatch _wall = Stopwatch.StartNew();
    private readonly List<string> _rows = [];
    private readonly StringBuilder _log = new();

    public List<string> Failed { get; } = [];

    public void Section(string title) => Log($"==== {title} ====");

    public void Log(string text)
    {
        string line = $"[{_wall.Elapsed:mm\\:ss} wall | {simTime():hh\\:mm\\:ss} sim] {text}";
        lock (_log)
        {
            _log.AppendLine(line);
            if (Environment.GetEnvironmentVariable("WP3_DRYRUN_LOG") is { Length: > 0 } path)
            {
                File.AppendAllText(path + ".live", line + Environment.NewLine);
            }
        }

        Console.WriteLine(line);
    }

    public async Task<bool> Check(string id, string rubric, string description, Func<Task<bool>> condition, TimeSpan timeout)
    {
        var started = _wall.Elapsed;
        bool ok = false;
        string error = string.Empty;
        while (true)
        {
            try
            {
                ok = await condition();
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ": " + ex.Message;
            }

            if (ok || _wall.Elapsed - started > timeout) break;
            await Task.Delay(100);
        }

        string verdict = ok ? "PASS" : "FAIL";
        string row = $"| {id} | {rubric} | {verdict} | {simTime():hh\\:mm\\:ss} | {(_wall.Elapsed - started).TotalSeconds:0.0} s | {description}{(ok || error.Length == 0 ? "" : " (" + error + ")")} |";
        lock (_rows) _rows.Add(row);
        if (!ok) Failed.Add($"{id} {description}");
        Log($"{verdict} {id} [{rubric}] {description}{(ok || error.Length == 0 ? "" : " - " + error)}");
        return ok;
    }

    public void Finish()
    {
        var summary = new StringBuilder();
        summary.AppendLine("| Step | Rubric | Result | Sim time | Took | Check |");
        summary.AppendLine("| --- | --- | --- | --- | --- | --- |");
        lock (_rows) foreach (string row in _rows) summary.AppendLine(row);
        Console.WriteLine(summary);
        string? path = Environment.GetEnvironmentVariable("WP3_DRYRUN_LOG");
        if (!string.IsNullOrWhiteSpace(path))
        {
            lock (_log) File.WriteAllText(path, _log + Environment.NewLine + summary);
        }
    }
}

/// <summary>Every production module plus the Launcher clock host, the Track Controller Pi runtime (GL-H) and a loopback Pi Train Controller.</summary>
internal sealed class Wp3Rig : IAsyncDisposable
{
    private readonly CancellationTokenSource _clockStop = new();
    private readonly CancellationTokenSource _tcStop = new();
    private Task? _clockRun;
    private Task? _tcListen;
    private HardwareControllerServer? _pi;
    private int _piPort;

    public required LiveSystem System { get; init; }
    public required DispatcherThread WaysideThread { get; init; }
    public required TrackControllerViewModel Wayside { get; init; }
    public required PiRuntimeServer WaysidePi { get; init; }
    public required LiveTrainModel TrainModel { get; init; }
    public required TrainControllerSubsystem TrainController { get; init; }
    public required TcpHardwareTrainControllerBackend PiLink { get; init; }
    public required SimulationClockHost Clock { get; init; }
    public required string ClockPipe { get; init; }
    public required Wp3Report Report { get; init; }
    public required IReadOnlyDictionary<string, double> Lengths { get; init; }

    /// <summary>The Train Controller's Pi link state, as its Main UI's PI LINK status shows it.</summary>
    public HardwareConnectionState PiLinkState => PiLink.ConnectionState;

    public static async Task<Wp3Rig> StartAsync()
    {
        var system = new LiveSystem();
        string clockPipe = system.TrackModelPipe + ".Clock";

        // Track Controller Pi runtime for GL-H on loopback (stands in for TrackController.Pi on 192.168.50.2:11405).
        var waysidePi = new PiRuntimeServer(0);
        waysidePi.Start();
        string deployment = system.CopySamples(folder =>
        {
            foreach (string file in Directory.GetFiles(Wp3PresentationDryRunTests.DemoAssets))
            {
                File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), overwrite: true);
            }

            LiveSystem.EditJson(Path.Combine(folder, "wp3-green-pi.deployment.json"), json =>
            {
                var pi = json["territories"]!.AsArray().Single(node => (string?)node!["territoryId"] == "wayside-green-h")!;
                pi["host"] = "127.0.0.1";
                pi["port"] = waysidePi.Port;
            });
        });
        deployment = Path.Combine(deployment, "wp3-green-pi.deployment.json");

        var waysideThread = new DispatcherThread("Track Controller UI");
        string[] waysidePipes = [system.TrackControllerPipe, system.CtcPipe, system.TrackModelPipe, system.TrackControllerPipe + ".Monitor"];
        var wayside = await waysideThread.GetAsync(() => new TrackControllerViewModel(new TrackControllerService(), waysidePipes, clockPipe));
        await waysideThread.StartAsync(() => wayside.LoadDeploymentAsync(deployment));

        await system.StartCtcAsync(clockPipe: clockPipe);
        await system.StartTrackModelAsync(allLines: true, prepare: track => track.EnableSimulatedTicketSales()); // as TrackModel.Wpf's App does
        var trainModel = await LiveTrainModel.StartAsync(system, clockPipe);

        // Train Controller as TrainController.Wpf composes it, with its Pi endpoint on loopback.
        var pi = new HardwareControllerServer(IPAddress.Loopback, 0, new HardwareRequestHandler());
        pi.Start();
        var link = new TcpHardwareTrainControllerBackend(HardwareLinkOptions.Default with { Host = "127.0.0.1", Port = pi.Port });
        var sink = new LiveTrainController.PipeCommandSink(system.TrainModelPipe);
        var subsystem = TrainControllerSubsystem.Create(hardwareBackend: link, trainModelSink: sink);
        var receiver = new TrainControllerPipeReceiver(subsystem, clockPipe, participantName: system.TrainControllerPipe);

        var clock = new SimulationClockHost(
            new SimulationClockEndpoints(
                clockPipe,
                [("CTC", system.CtcPipe), ("Train Model", system.TrainModelPipe), ("Track Model", system.TrackModelPipe)],
                [
                    new SystemResetTarget("CTC", system.CtcPipe),
                    new SystemResetTarget("Track Controller", system.TrackControllerPipe, TimeSpan.FromSeconds(30)),
                    new SystemResetTarget("Track Model", system.TrackModelPipe),
                    new SystemResetTarget("Train Model", system.TrainModelPipe),
                    new SystemResetTarget("Train Controller", system.TrainControllerPipe, TimeSpan.FromSeconds(30)),
                ],
                SingleInstanceMutexName: null),
            resetTimeout: TimeSpan.FromSeconds(30));
        var lengths = await system.OnTrackModel(track => track.Layout.Blocks.ToDictionary(b => b.Id, b => b.LengthMeters));
        var rig = new Wp3Rig
        {
            System = system, WaysideThread = waysideThread, Wayside = wayside, WaysidePi = waysidePi, TrainModel = trainModel,
            TrainController = subsystem, PiLink = link, Clock = clock, ClockPipe = clockPipe, Lengths = lengths,
            Report = new Wp3Report(() => clock.Current.SystemTime),
        };
        rig._pi = pi;
        rig._piPort = pi.Port;
        rig._tcListen = NamedPipeTransport.ListenAsync(system.TrainControllerPipe, envelope => receiver.HandleAsync(envelope, rig._tcStop.Token), _ => { }, rig._tcStop.Token);
        rig._clockRun = Task.Run(() => clock.RunAsync(rig._clockStop.Token));
        await LiveSystem.UntilAsync(() => system.OnCtc(ctc => ctc.State.FindBlock("GREEN-63") is { Occupancy: OccupancyState.Clear } && ctc.State.SystemTimeReceivedAtUtc is not null),
            "CTC has the layout, live wayside feedback and the shared clock.", TimeSpan.FromSeconds(60));
        return rig;
    }

    public TrainRuntimeSlot Slot(string trainId) => TrainController.Registry.Get(TrainIdConvention.ToTrainControllerLabel(trainId));

    public Task ClockAsync(SimulationClockCommand command, TimeSpan? time = null, double? speed = null) =>
        NamedPipeTransport.SendAsync(ClockPipe, new SimulationTimeControlMessage { Command = command, SystemTime = time, SpeedMultiplier = speed });

    public Task<DispatchedTrainState?> Train(string trainId) => System.OnCtc(ctc => ctc.State.FindDispatchedTrain(trainId));

    public async Task<SystemResetStatus> ResetSystemAsync()
    {
        long? before = Clock.SystemReset?.ResetId;
        await ClockAsync(SimulationClockCommand.ResetSystem);
        await LiveSystem.UntilAsync(() => Task.FromResult(Clock.SystemReset is { Stage: not SystemResetStage.InProgress } reset && reset.ResetId != before),
            "the system reset finishes (completed or failed).", TimeSpan.FromSeconds(120));
        return Clock.SystemReset!;
    }

    /// <summary>The CTC Manual Dispatch tab: train, yard entry, destination, arrival, Dispatch Train. Returns its status line.</summary>
    public async Task<string> ManualDispatchAsync(ManualDispatchViewModel vm, string trainId, string start, string destination, TimeSpan arrival)
    {
        await System.OnCtc(_ =>
        {
            vm.SelectedTrainId = trainId;
            vm.SelectedStartBlockId = start;
            vm.SelectedDestinationBlockId = destination;
            vm.RequestedArrivalTimeText = arrival.ToString(@"hh\:mm\:ss");
            vm.DispatchTrainCommand.Execute(null);
            return 0;
        });
        await LiveSystem.UntilAsync(() => System.OnCtc(ctc => ctc.State.FindDispatchedTrain(trainId) is not null), $"CTC dispatches Train {trainId}.", TimeSpan.FromSeconds(30));
        return await System.OnCtc(_ => vm.DispatchStatus);
    }

    public Task SetTemperatureAsync(double celsius, string line) =>
        System.OnTrackModel(track => track.Layout.Blocks.Where(b => b.LineId == line).Select(b => b.Id).ToList())
            .ContinueWith(async ids =>
            {
                foreach (string id in ids.Result)
                {
                    await System.SendToTrackModelAsync(new TrackModelTemperatureCommandMessage { BlockId = id, TemperatureCelsius = celsius });
                }
            }).Unwrap();

    public async Task<MotionSnapshot> SnapshotMotionAsync()
    {
        var positions = new Dictionary<string, double>();
        foreach (string id in await TrainModel.RosterAsync())
        {
            positions[id] = (await TrainModel.StateAsync(id))?.PositionMeters ?? double.NaN;
        }

        return new MotionSnapshot(Clock.Current.SystemTime, await System.OnCtc(ctc => ctc.State.SystemTime), TrainController.Engine.SimulationTimeSeconds, positions);
    }

    public async Task<List<string>> MovingTrainsAsync()
    {
        var moving = new List<string>();
        foreach (string id in await TrainModel.RosterAsync())
        {
            if ((await TrainModel.StateAsync(id))?.VelocityMetersPerSecond > 0.5 && await System.OnTrackModel(track => track.FindTrackedTrain(id) is not null)) moving.Add(id);
        }

        return moving;
    }

    /// <summary>Waits for a condition without failing the run; logs when it did not happen in time.</summary>
    public async Task<bool> WaitAsync(string what, Func<Task<bool>> condition, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout)
        {
            try
            {
                if (await condition()) return true;
            }
            catch (Exception)
            {
                // keep waiting
            }

            await Task.Delay(100);
        }

        Report.Log($"(wait) {what}: not within {timeout.TotalSeconds:0} s");
        return false;
    }

    public Task<bool> WaitStandingAsync(string trainId, TimeSpan timeout) =>
        WaitAsync($"Train {trainId} stands", async () => (await TrainModel.StateAsync(trainId))?.VelocityMetersPerSecond < 0.05, timeout);

    public Task<bool> WaitMovingAsync(string trainId, TimeSpan timeout) =>
        WaitAsync($"Train {trainId} moves", async () => (await TrainModel.StateAsync(trainId))?.VelocityMetersPerSecond > 1.0, timeout);

    /// <summary>A block on the train's route at least <paramref name="minimumBlocks"/> ahead of its head and not occupied.</summary>
    public async Task<string> BlockAheadAsync(string trainId, int minimumBlocks)
    {
        var tracked = await System.OnTrackModel(track => track.FindTrackedTrain(trainId));
        var route = tracked!.PlannedRoute.ToList();
        int head = route.IndexOf(tracked.HeadBlockId);
        for (int i = head + minimumBlocks; i < route.Count; i++)
        {
            string id = route[i];
            if (!await System.OnTrackModel(track => track.FindBlock(id)!.IsOccupied || track.FindBlock(id)!.HasSwitch || track.FindBlock(id)!.StationName.Length > 0)) return id;
        }

        return route[^1];
    }

    /// <summary>A Green block far from every train (for a failure demonstration that strands no one): GREEN-120..GREEN-137 or GREEN-40..GREEN-50.</summary>
    public async Task<string> FreeBlockAsync()
    {
        var occupiedOrAhead = new HashSet<string>();
        foreach (var tracked in await System.OnTrackModel(track => track.TrackedTrains.ToList()))
        {
            int head = tracked.PlannedRoute.ToList().IndexOf(tracked.HeadBlockId);
            foreach (string id in tracked.PlannedRoute.Skip(Math.Max(0, head - 2)).Take(25)) occupiedOrAhead.Add(id);
            foreach (string id in tracked.OccupiedBlockIds) occupiedOrAhead.Add(id);
        }

        foreach (int n in Enumerable.Range(120, 18).Concat(Enumerable.Range(40, 11)))
        {
            string id = $"GREEN-{n}";
            if (!occupiedOrAhead.Contains(id) && !await System.OnTrackModel(track => track.FindBlock(id)!.HasSwitch || track.FindBlock(id)!.IsOccupied)) return id;
        }

        throw new InvalidOperationException("No free Green block for the failure demonstration.");
    }

    /// <summary>The next station block on the train's route at least <paramref name="minimumMeters"/> ahead.</summary>
    public async Task<string?> NextStationAheadAsync(string trainId, double minimumMeters)
    {
        var tracked = await System.OnTrackModel(track => track.FindTrackedTrain(trainId));
        if (tracked is null) return null;
        var route = tracked.PlannedRoute.ToList();
        int head = route.IndexOf(tracked.HeadBlockId);
        double distance = 0;
        for (int i = head + 1; i < route.Count; i++)
        {
            string id = route[i];
            distance += Lengths.GetValueOrDefault(id);
            if (distance >= minimumMeters && await System.OnTrackModel(track => track.FindBlock(id)!.StationName.Length > 0 && !track.FindBlock(id)!.IsYardExit)) return id;
        }

        return null;
    }

    /// <summary>Stops the (simulated) Raspberry Pi Train Controller program, as unplugging the cable or `systemctl stop` does.</summary>
    public async Task StopPiAsync()
    {
        if (_pi is not null)
        {
            await _pi.DisposeAsync();
            _pi = null;
        }
    }

    /// <summary>Starts it again on the same port (`systemctl start train-controller`): a fresh program state.</summary>
    public Task StartPiAsync()
    {
        _pi = new HardwareControllerServer(IPAddress.Loopback, _piPort, new HardwareRequestHandler());
        _pi.Start();
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _clockStop.CancelAsync();
        await _tcStop.CancelAsync();
        try
        {
            if (_clockRun is not null) await _clockRun.WaitAsync(TimeSpan.FromSeconds(5));
            if (_tcListen is not null) await _tcListen.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
        {
        }

        await PiLink.DisposeAsync();
        if (_pi is not null) await _pi.DisposeAsync();
        await TrainModel.DisposeAsync();
        await WaysideThread.StartAsync(async () => await Wayside.DisposeAsync());
        await WaysidePi.DisposeAsync();
        await System.DisposeAsync();
        _clockStop.Dispose();
        _tcStop.Dispose();
    }
}

internal sealed record MotionSnapshot(TimeSpan Clock, TimeSpan Ctc, double TrainControllerSeconds, IReadOnlyDictionary<string, double> Positions)
{
    public bool SameTimeAs(MotionSnapshot other) => Clock == other.Clock && Ctc == other.Ctc;

    public bool SameAs(MotionSnapshot other) => SameTimeAs(other) && Math.Abs(TrainControllerSeconds - other.TrainControllerSeconds) < 1e-9
        && Positions.All(kv => other.Positions.TryGetValue(kv.Key, out double p) && Math.Abs(p - kv.Value) < 0.01);

    public override string ToString() => $"clock {Clock:hh\\:mm\\:ss\\.f}, CTC {Ctc:hh\\:mm\\:ss\\.f}, TC {TrainControllerSeconds:0.0} s, "
        + string.Join(", ", Positions.Select(kv => $"{kv.Key}@{kv.Value:0.0} m"));
}

/// <summary>Samples every module every 100 ms (wall) and records what the presentation shows and any safety violation.</summary>
internal sealed class Wp3Observer : IAsyncDisposable
{
    private static readonly string[] Switches = ["GREEN-13", "GREEN-28", "GREEN-77", "GREEN-85"];
    private static readonly string[] Crossings = ["GREEN-19", "GREEN-108"];
    private readonly Wp3Rig _rig;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private readonly ConcurrentDictionary<string, bool> _eb = new(), _doorL = new(), _doorR = new(), _stopped = new();
    private readonly ConcurrentDictionary<string, string> _last = new();
    private readonly ConcurrentDictionary<string, HashSet<string>> _entered = new(), _footAtUnsafe = new();
    private readonly ConcurrentDictionary<string, List<string>> _announce = new(), _beacons = new(), _lights = new(), _stopsAt = new();
    private readonly ConcurrentQueue<string> _switchHistory = new(), _crossingHistory = new();
    private readonly ConcurrentDictionary<string, int> _signalChanges = new();
    private readonly ConcurrentDictionary<string, (bool Closed, string Heads)> _crossingClosedWith = new();

    public Wp3Observer(Wp3Rig rig)
    {
        _rig = rig;
        _loop = Task.Run(LoopAsync);
    }

    public ConcurrentQueue<string> EmergencyBrakes { get; } = new();

    public ConcurrentQueue<string> Violations { get; } = new();

    public ConcurrentQueue<string> DoorEvents { get; } = new();

    public ConcurrentDictionary<string, string> Unsafe { get; } = new();

    public void MarkUnsafe(string blockId, string why)
    {
        Unsafe[blockId] = why;
        var footprints = _rig.System.OnTrackModel(track => track.TrackedTrains.ToDictionary(t => t.TrainId, t => t.OccupiedBlockIds.ToHashSet())).GetAwaiter().GetResult();
        _footAtUnsafe[blockId] = footprints.Where(kv => kv.Value.Contains(blockId)).Select(kv => kv.Key).ToHashSet();
    }

    public void ClearUnsafe(string blockId) => Unsafe.TryRemove(blockId, out _);

    public bool Entered(string trainId, string blockId) => _entered.TryGetValue(trainId, out var set) && set.Contains(blockId);

    public string SwitchHistory() => string.Join("; ", _switchHistory);

    public string CrossingHistory() => string.Join("; ", _crossingHistory);

    public int SignalChanges(string blockId) => _signalChanges.GetValueOrDefault(blockId);

    public List<string> TrafficLightsSeen(string trainId) => _lights.GetOrAdd(trainId, _ => []).Distinct().ToList();

    public IEnumerable<string> Announcements(string trainId) => _announce.GetOrAdd(trainId, _ => []).ToList();

    public List<string> BeaconsSeen(string trainId) => _beacons.GetOrAdd(trainId, _ => []).Distinct().ToList();

    public bool StoppedAt(string trainId, string blockId) => _stopsAt.GetOrAdd(trainId, _ => []).Contains(blockId);

    /// <summary>The crossing was closed while <paramref name="trainId"/>'s head entered the crossing block (the gates were down when it arrived).</summary>
    public bool CrossingClosedWhenTrainArrived(string crossing, string trainId) => _crossingAtArrival.TryGetValue($"{crossing}/{trainId}", out var state) && state == "Closed";

    /// <summary>After <paramref name="trainId"/> occupied and then left the crossing block, the crossing reopened.</summary>
    public bool CrossingReopenedAfterPassage(string crossing, string trainId) => _crossingAfterPassage.ContainsKey($"{crossing}/{trainId}");

    private readonly ConcurrentDictionary<string, string> _crossingAtArrival = new(), _crossingAfterPassage = new();

    private string _lastState = string.Empty;
    private DateTime _nextState = DateTime.MinValue;

    /// <summary>Every 5 s of wall time (when it changed): each train's position, speed, authority and CTC view.</summary>
    private async Task LogStateAsync()
    {
        if (DateTime.UtcNow < _nextState) return;
        _nextState = DateTime.UtcNow.AddSeconds(5);
        var ctc = await _rig.System.OnCtc(c => c.State.DispatchedTrains.Select(t => $"{t.TrainId}:{t.CurrentBlockId}/{t.Phase}/{t.Purpose}/{t.TrackingStatus}"
            + $" req={(t.MovementRequest is { } m ? $"{m.Authorization}:{m.AuthorizedAuthorityMeters:0}m" : "none")}"
            + (t.NextSegmentWaitReason.Length > 0 ? $" wait='{t.NextSegmentWaitReason}'" : "") + (t.YardReturnWaitReason.Length > 0 ? $" yard='{t.YardReturnWaitReason}'" : "")).ToList());
        var parts = new List<string>();
        foreach (string id in await _rig.TrainModel.RosterAsync())
        {
            var s = await _rig.TrainModel.StateAsync(id);
            var tracked = await _rig.System.OnTrackModel(t => t.FindTrackedTrain(id));
            var o = _rig.Slot(id).LastOutput;
            parts.Add($"{id}@{tracked?.HeadBlockId}[{string.Join(",", tracked?.OccupiedBlockIds ?? [])}] v={s?.VelocityMetersPerSecond:0.0} auth={s?.CommandedAuthorityMeters:0} cmd={s?.CommandedSpeedMetersPerSecond:0.0}{(s?.EmergencyBrakeEngaged == true ? " EB" : "")}{(s?.ServiceBrakeEngaged == true ? " SB" : "")}{(o?.IsFailSafe == true ? " FAILSAFE" : "")}");
        }

        var reasons = await _rig.System.OnCtc(c => c.State.DispatchedTrains.Select(t => (t.TrainId, t.CurrentBlockId)).ToList());
        var wayside = await _rig.WaysideThread.GetAsync(() => reasons.Select(x => (x.TrainId, Block: _rig.Wayside.Snapshot.Blocks.FirstOrDefault(b => b.BlockId == x.CurrentBlockId)))
            .Where(x => x.Block is not null).Select(x => $"{x.TrainId}:{x.Block!.MovementStatus} '{x.Block.MovementReason}'").ToList());
        string line = string.Join(" | ", parts) + " || CTC " + string.Join(" | ", ctc) + " || TC " + string.Join(" | ", wayside);
        string comparable = System.Text.RegularExpressions.Regex.Replace(line, @"v=[0-9.]+|auth=[0-9]+|:[0-9]+m", "");
        if (comparable != _lastState)
        {
            _lastState = comparable;
            _rig.Report.Log("STATE " + line);
        }
    }

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await LogStateAsync();
                await SampleAsync();
                await Task.Delay(100, _stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                _last["error"] = ex.Message;
            }
        }
    }

    private async Task SampleAsync()
    {
        var track = await _rig.System.OnTrackModel(t => (
            Trains: t.TrackedTrains.ToDictionary(x => x.TrainId, x => (x.HeadBlockId, Foot: x.OccupiedBlockIds.ToList())),
            Switches: Switches.ToDictionary(id => id, id => t.FindBlock(id)!.Switch),
            Crossings: Crossings.ToDictionary(id => id, id => (t.FindBlock(id)!.Crossing, t.FindBlock(id)!.Signal)),
            Limits: t.Layout.Blocks.ToDictionary(b => b.Id, b => b.SpeedLimitMetersPerSecond),
            Stations: t.Layout.Blocks.Where(b => b.StationName.Length > 0).Select(b => b.Id).ToHashSet()));
        string heads = string.Join(",", track.Trains.Select(kv => $"{kv.Key}@{kv.Value.HeadBlockId}"));

        foreach (var (id, position) in track.Switches)
        {
            if (_last.TryGetValue("sw" + id, out var previous) && previous != position.ToString()) _switchHistory.Enqueue($"{id} {previous}->{position} [{heads}] {_rig.Clock.Current.SystemTime:hh\\:mm\\:ss}");
            _last["sw" + id] = position.ToString();
        }

        foreach (var (id, (crossing, signal)) in track.Crossings)
        {
            if (!_last.TryGetValue("x" + id, out var previous) || previous != crossing.ToString()) _crossingHistory.Enqueue($"{id} {crossing} [{heads}] {_rig.Clock.Current.SystemTime:hh\\:mm\\:ss}");
            _last["x" + id] = crossing.ToString();
            if (_last.TryGetValue("sig" + id, out var prevSignal) && prevSignal != signal.ToString())
            {
                _signalChanges.AddOrUpdate(id, 1, (_, n) => n + 1);
                _crossingHistory.Enqueue($"{id} signal {prevSignal}->{signal} [{heads}]");
            }

            _last["sig" + id] = signal.ToString();
        }

        foreach (var (trainId, (head, foot)) in track.Trains)
        {
            foreach (var (crossingId, (crossingState, _)) in track.Crossings)
            {
                string key = $"{crossingId}/{trainId}";
                if (foot.Contains(crossingId)) _crossingAtArrival.TryAdd(key, crossingState.ToString());
                else if (_crossingAtArrival.ContainsKey(key) && crossingState == CrossingState.Open) _crossingAfterPassage.TryAdd(key, _rig.Clock.Current.SystemTime.ToString());
            }

            var entered = _entered.GetOrAdd(trainId, _ => []);
            lock (entered) foreach (string b in foot) entered.Add(b);
            foreach (var (block, why) in Unsafe)
            {
                if (foot.Contains(block) && !(_footAtUnsafe.TryGetValue(block, out var at) && at.Contains(trainId)))
                {
                    Violations.Enqueue($"Train {trainId} entered {block} while it was {why} ({_rig.Clock.Current.SystemTime:hh\\:mm\\:ss})");
                    Unsafe.TryRemove(block, out _);
                }
            }

            var state = await _rig.TrainModel.StateAsync(trainId);
            if (state is null) continue;
            double limit = foot.Select(b => track.Limits.GetValueOrDefault(b, 100)).DefaultIfEmpty(100).Max();
            if (state.VelocityMetersPerSecond > limit + 0.5)
            {
                Violations.Enqueue($"Train {trainId} at {state.VelocityMetersPerSecond:0.00} m/s above every occupied block's limit ({limit:0.00}) in [{string.Join(",", foot)}]");
            }

            var output = _rig.Slot(trainId).LastOutput;
            bool eb = state.EmergencyBrakeEngaged;
            if (eb && !_eb.GetValueOrDefault(trainId))
            {
                EmergencyBrakes.Enqueue($"{trainId} EB at {head} {state.VelocityMetersPerSecond:0.0} m/s causes [{output?.Display.EmergencyBrakeCauses}] failsafe={output?.IsFailSafe} {_rig.Clock.Current.SystemTime:hh\\:mm\\:ss}");
            }

            _eb[trainId] = eb;
            if (state.LeftDoorOpen != _doorL.GetValueOrDefault(trainId)) DoorEvents.Enqueue($"{trainId} L {(state.LeftDoorOpen ? "open" : "closed")} at {head}");
            if (state.RightDoorOpen != _doorR.GetValueOrDefault(trainId)) DoorEvents.Enqueue($"{trainId} R {(state.RightDoorOpen ? "open" : "closed")} at {head}");
            _doorL[trainId] = state.LeftDoorOpen;
            _doorR[trainId] = state.RightDoorOpen;
            bool stopped = state.VelocityMetersPerSecond < 0.05;
            if (stopped && !_stopped.GetValueOrDefault(trainId) && track.Stations.Contains(head))
            {
                var stops = _stopsAt.GetOrAdd(trainId, _ => []);
                lock (stops) stops.Add(head);
            }

            _stopped[trainId] = stopped;
            if (!string.IsNullOrWhiteSpace(state.StationAnnouncement)) Add(_announce, trainId, state.StationAnnouncement);
            if (!string.IsNullOrWhiteSpace(state.BeaconStationName)) Add(_beacons, trainId, $"{state.BeaconStationName}/{state.BeaconPlatformSide}");
            if (output is not null) Add(_lights, trainId, output.Display.TrafficLight.ToString());
        }
    }

    private static void Add(ConcurrentDictionary<string, List<string>> map, string key, string value)
    {
        var list = map.GetOrAdd(key, _ => []);
        lock (list)
        {
            if (list.Count == 0 || list[^1] != value) list.Add(value);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        try
        {
            await _loop;
        }
        catch (OperationCanceledException)
        {
        }

        _stop.Dispose();
    }
}
