using System.Globalization;
using CTC.Core.Models;
using CTC.Core.Scheduling;
using TrainControl.Contracts.Enums;

namespace CTC.Core.Dispatching;

/// <summary>
/// What the dispatcher asks for in Manual Mode: start <paramref name="TrainId"/> on <paramref name="LineId"/>
/// now, from the yard entry <paramref name="StartBlockId"/>, to enter <paramref name="DestinationBlockId"/>
/// at <paramref name="RequestedArrivalTime"/> (time of simulation day). The departure time is not part of
/// the request: it is the shared simulation clock's time when the dispatch is made.
/// </summary>
public sealed record ManualDispatchRequest(
    string TrainId,
    string LineId,
    string StartBlockId,
    string DestinationBlockId,
    TimeSpan RequestedArrivalTime);

/// <summary>
/// Result of checking a <see cref="ManualDispatchRequest"/> against CTC's current state
/// (<see cref="ManualDispatchPlanner.Plan"/>): every reason it cannot be dispatched, the route CTC would
/// give the train and its timing. Computing it reserves nothing and sends nothing.
/// </summary>
public sealed class ManualDispatchPreview
{
    internal ManualDispatchPreview(ManualDispatchRequest request)
    {
        Request = request;
    }

    public ManualDispatchRequest Request { get; }

    /// <summary>Every dispatcher-readable reason the request cannot be dispatched now, in validation order; empty when it can.</summary>
    public IReadOnlyList<string> Problems => _problems;

    /// <summary>The first of <see cref="Problems"/>, or null when the request can be dispatched.</summary>
    public string? Problem => _problems.Count > 0 ? _problems[0] : null;

    public bool CanDispatch => _problems.Count == 0;

    /// <summary>Why the requested arrival cannot be met within permitted speeds (the train is then given the permitted maximum), or null.</summary>
    public string? TimingWarning { get; internal set; }

    /// <summary>The selected starting block is a yard entry that is safe to place a train in right now.</summary>
    public bool IsStartBlockAvailable { get; internal set; }

    /// <summary>Dispatcher-readable availability of the selected starting block, e.g. "Clear: available" or "Occupied".</summary>
    public string StartBlockStatus { get; internal set; } = "No starting block selected.";

    /// <summary>A legal route connects the starting block to the destination.</summary>
    public bool IsRouteValid => RouteBlockIds.Count > 1;

    /// <summary>The route CTC would dispatch the train on, starting block first and destination last; empty when there is none.</summary>
    public IReadOnlyList<string> RouteBlockIds { get; internal set; } = Array.Empty<string>();

    /// <summary>Number of block visits on the route (a block passed twice counts twice).</summary>
    public int BlockVisits => RouteBlockIds.Count;

    /// <summary>Distance from the start of the starting block to the start of the destination block, in meters.</summary>
    public double RouteDistanceMeters { get; internal set; }

    /// <summary>Highest speed permitted over the whole route (track limits and the vehicle maximum), in m/s; null without a route.</summary>
    public double? MaxPermittedSpeedMetersPerSecond { get; internal set; }

    /// <summary>Shortest time to the destination at <see cref="MaxPermittedSpeedMetersPerSecond"/>; null without a route.</summary>
    public TimeSpan? MinimumTravelTime { get; internal set; }

    /// <summary>The speed CTC would suggest if the train left now, in m/s (never above the permitted maximum); null when it cannot be planned.</summary>
    public double? SuggestedSpeedMetersPerSecond { get; internal set; }

    /// <summary>The departure time a dispatch made now would have: the shared clock's current time; null when the clock is unavailable.</summary>
    public TimeSpan? DepartureTime { get; internal set; }

    /// <summary>Dwell at the destination from the existing policy (<see cref="DwellTimePolicy"/>).</summary>
    public TimeSpan DestinationDwellTime { get; internal set; }

    /// <summary>The schedule-shaped plan the release reuses (start timed at departure, destination timed at arrival); null unless complete.</summary>
    internal ScheduledTrain? Train { get; set; }

    internal CtcLineState? Line { get; set; }

    /// <summary>The line's blocks for <see cref="Train"/>'s route, aligned with it.</summary>
    internal List<CtcBlockState>? Route { get; set; }

    internal void AddProblem(string problem) => _problems.Add(problem);

    private readonly List<string> _problems = [];
}

/// <summary>
/// Validation and planning for manual dispatch, shared by the dispatcher's preview and the dispatch
/// itself (<see cref="Services.CTCService.DispatchTrainManuallyAsync"/>), so both apply exactly the same
/// rules. It only reuses CTC's existing policies: train IDs (<see cref="TrainIds"/>), yard entries
/// (<see cref="YardEntries"/>), start-block safety (<see cref="AuthorityManager"/>), routing
/// (<see cref="RouteManager"/>), dwell (<see cref="DwellTimePolicy"/>) and speed (<see cref="SpeedPlanner"/>).
/// </summary>
/// <remarks>
/// The plan is expressed as a one-train <see cref="ScheduledTrain"/> (start timed at the departure, the
/// destination timed at the requested arrival with its default dwell, routed-through blocks untimed), the
/// same normalized form the Schedule Builder produces for a train timed only at its destination, so the
/// release, the Active Movement Plan and intermediate station handling are exactly those of a scheduled train.
/// It is never stored as a schedule or queued.
/// </remarks>
public static class ManualDispatchPlanner
{
    /// <summary>
    /// Wall time after which the last simulation time received is no longer a valid "now": the shared clock
    /// publishes about ten times a second, paused or running.
    /// </summary>
    public static readonly TimeSpan SystemTimeStaleAfter = TimeSpan.FromSeconds(3);

    private const string TimeFormat = @"hh\:mm\:ss";

    /// <summary>
    /// Checks <paramref name="request"/> against <paramref name="state"/> as of wall time <paramref name="nowUtc"/>
    /// and plans its route and timing. Never changes state.
    /// </summary>
    /// <param name="reservedTrainIds">Train IDs an outstanding dispatch operation holds that <paramref name="state"/> does not show yet.</param>
    public static ManualDispatchPreview Plan(CtcSystemState state, ManualDispatchRequest request, DateTimeOffset nowUtc, IReadOnlySet<string>? reservedTrainIds = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(request);

        var preview = new ManualDispatchPreview(request);
        string trainId = request.TrainId?.Trim() ?? string.Empty;
        string trainName = TrainIds.DisplayName(trainId);

        // 0. No dispatch while the system is being reset, or after a reset that did not complete.
        if (state.SystemReset.BlockingReason is { } resetReason)
        {
            preview.AddProblem(resetReason);
        }

        // 1. Mode.
        if (state.OperatingMode != CtcOperatingMode.Manual)
        {
            preview.AddProblem("Manual dispatch is available only in Manual Mode. Switch the CTC to Manual Mode first.");
        }

        // 2. Line.
        var line = string.IsNullOrWhiteSpace(request.LineId) ? null : state.FindLine(request.LineId);
        if (line is null)
        {
            preview.AddProblem(string.IsNullOrWhiteSpace(request.LineId) ? "Select a line." : $"Line '{request.LineId}' is not in CTC's track layout.");
        }

        preview.Line = line;

        // 3. Train ID.
        if (ValidateTrainId(state, trainId, reservedTrainIds) is { } trainError)
        {
            preview.AddProblem(trainError);
        }

        // 4./5. Starting block: a yard entry of the line, safe right now.
        CtcBlockState? start = null;
        if (line is not null)
        {
            string? startError = string.IsNullOrWhiteSpace(request.StartBlockId)
                ? "Select a starting block (one of the line's yard entries)."
                : YardEntries.Validate(line, request.StartBlockId, trainName.Trim(), state.Lines);
            if (startError is null)
            {
                start = line.Blocks.First(block => block.BlockId == request.StartBlockId);
                string? unsafeReason = DescribeUnsafeStart(state, start);
                preview.IsStartBlockAvailable = unsafeReason is null;
                preview.StartBlockStatus = unsafeReason ?? $"Starting block {YardEntries.Label(start)} is clear: available.";
                if (unsafeReason is not null)
                {
                    preview.AddProblem(unsafeReason);
                }
            }
            else
            {
                preview.StartBlockStatus = string.IsNullOrWhiteSpace(request.StartBlockId) ? "No starting block selected." : "Not a permitted starting block.";
                preview.AddProblem(startError);
            }
        }

        // 6. Destination.
        CtcBlockState? destination = null;
        if (line is not null)
        {
            if (string.IsNullOrWhiteSpace(request.DestinationBlockId))
            {
                preview.AddProblem("Select a destination block.");
            }
            else if (line.Blocks.FirstOrDefault(block => block.BlockId == request.DestinationBlockId) is not { } found)
            {
                preview.AddProblem($"Destination block {request.DestinationBlockId} is not on {LineName(line)}.");
            }
            else if (start is not null && found.BlockId == start.BlockId)
            {
                preview.AddProblem($"The destination must be a different block from the starting block {start.BlockId}.");
            }
            else
            {
                destination = found;
                preview.DestinationDwellTime = DwellTimePolicy.GetDefaultDwellTime(found);
            }
        }

        // 7. The departure is the shared clock's time now; without a current clock there is none.
        TimeSpan departure = state.SystemTime;
        if (state.SystemTimeReceivedAtUtc is not { } received)
        {
            preview.AddProblem("The simulation clock has not reported a time yet, so no departure time can be established. Start the shared simulation clock (Launcher).");
        }
        else if (nowUtc - received > SystemTimeStaleAfter)
        {
            preview.AddProblem(string.Format(
                CultureInfo.InvariantCulture,
                "The simulation clock has not reported for {0:0} s, so CTC has no current departure time. Check that the shared simulation clock (Launcher) is running.",
                (nowUtc - received).TotalSeconds));
        }
        else
        {
            preview.DepartureTime = departure;
        }

        // 8. Requested arrival.
        var arrival = request.RequestedArrivalTime;
        bool arrivalValid = arrival >= TimeSpan.Zero && arrival < TimeSpan.FromDays(1);
        if (!arrivalValid)
        {
            preview.AddProblem("Requested arrival time is invalid. Enter a time of day as HH:mm:ss.");
        }
        else if (arrival <= departure)
        {
            arrivalValid = false;
            preview.AddProblem($"Requested arrival time {arrival.ToString(TimeFormat, CultureInfo.InvariantCulture)} is not later than the departure time {departure.ToString(TimeFormat, CultureInfo.InvariantCulture)} (now).");
        }

        // 9. Route, with the same rules as every other route CTC plans.
        if (line is null || start is null || destination is null)
        {
            return preview;
        }

        var path = RouteManager.FindRoute(line, start.BlockId, destination.BlockId);
        if (path is null || path.Count < 2)
        {
            preview.AddProblem($"No valid route exists on {LineName(line)} from {start.BlockId} to {destination.BlockId} (in the line's direction of travel, without reversing).");
            return preview;
        }

        preview.RouteBlockIds = path.Select(block => block.BlockId).ToList();
        preview.RouteDistanceMeters = path.Take(path.Count - 1).Sum(block => block.LengthMeters);
        if (path.FirstOrDefault(block => block.SpeedLimitKilometersPerHour <= 0) is { } unlimited)
        {
            preview.AddProblem($"{trainName.Trim()} cannot be routed through {unlimited.BlockId}: the track layout gives it no speed limit.");
            return preview;
        }

        double maxSpeed = SpeedPlanner.GetMaxPermittedSpeedMetersPerSecond(path);
        preview.MaxPermittedSpeedMetersPerSecond = maxSpeed;
        preview.MinimumTravelTime = maxSpeed > 0 ? TimeSpan.FromSeconds(Math.Ceiling(preview.RouteDistanceMeters / maxSpeed)) : null;

        // 10./11. The plan, in the form the release already understands, and the speed it would suggest now.
        var train = new ScheduledTrain { TrainId = trainId, LineId = line.LineId };
        for (int i = 0; i < path.Count; i++)
        {
            bool isStart = i == 0;
            bool isDestination = i == path.Count - 1;
            train.Route.Add(new ScheduledRouteBlock
            {
                BlockId = path[i].BlockId,
                ArrivalTime = isStart ? departure : isDestination ? arrival : null,
                DwellTime = isDestination ? preview.DestinationDwellTime : TimeSpan.Zero,
            });
        }

        if (arrivalValid)
        {
            var route = path.ToList();
            var speed = SpeedPlanner.CalculateInitialSpeed(train, route, departure);
            preview.SuggestedSpeedMetersPerSecond = speed.SpeedMetersPerSecond;
            if (speed.ArrivalWarning is { } warning)
            {
                preview.TimingWarning = $"Requested arrival time may not be achievable within permitted speed limits: {warning}";
            }

            preview.Train = train;
            preview.Route = route;
        }

        return preview;
    }

    /// <summary>Dispatcher-readable reason <paramref name="trainId"/> cannot be used for a new train now, or null.</summary>
    public static string? ValidateTrainId(CtcSystemState state, string? trainId, IReadOnlySet<string>? reservedTrainIds = null)
    {
        ArgumentNullException.ThrowIfNull(state);

        if (string.IsNullOrWhiteSpace(trainId))
        {
            return "Select a train ID.";
        }

        if (!TrainIds.IsSupported(trainId))
        {
            return TrainIds.UnsupportedMessage(trainId);
        }

        string name = TrainIds.DisplayName(trainId);
        if (state.FindDispatchedTrain(trainId) is { } dispatched)
        {
            return $"{name} is already in use: it has been dispatched on {LineName(state, dispatched.LineId)}.";
        }

        if (state.DispatchQueue.FirstOrDefault(entry => entry.TrainId == trainId) is { } queued)
        {
            return $"{name} is already in use: it is reserved by a queued schedule on {LineName(state, queued.LineId)}.";
        }

        if (state.ScheduledTrains.FirstOrDefault(train => train.TrainId == trainId) is { } scheduled)
        {
            return $"{name} is already in use: it is in the loaded schedule for {LineName(state, scheduled.LineId)}.";
        }

        if (reservedTrainIds?.Contains(trainId) == true)
        {
            return $"{name} is already in use: another dispatch for it is in progress.";
        }

        return null;
    }

    /// <summary>
    /// Why no train may be placed in <paramref name="start"/> now, or null when it is safe: the same
    /// rule as releasing a scheduled train (<see cref="AuthorityManager.IsUnsafe"/>: not reported Clear,
    /// stale, closed or with a closure pending), plus another released train still awaiting placement
    /// there (the block is spoken for even though it still reports clear).
    /// </summary>
    public static string? DescribeUnsafeStart(CtcSystemState state, CtcBlockState start)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(start);

        string label = YardEntries.Label(start);
        string? reason = start switch
        {
            { IsStatusStale: true } => $"Starting block {label} status is stale (no recent Track Controller report), so it is treated as unknown and unsafe.",
            { ConfirmedMaintenanceState: MaintenanceState.Closed } => $"Starting block {label} is closed for maintenance.",
            { RequestedMaintenanceState: MaintenanceState.Closed } => $"Starting block {label} has a maintenance closure pending.",
            { Occupancy: OccupancyState.Occupied } => $"Starting block {label} is occupied.",
            { Occupancy: not OccupancyState.Clear } => $"Starting block {label} status is unknown (no Track Controller report yet).",
            _ => null,
        };

        if (reason is null && AuthorityManager.IsUnsafe(start))
        {
            reason = $"Starting block {label} is not safe to enter.";
        }

        if (reason is null && state.DispatchedTrains.FirstOrDefault(train =>
                train.ReleaseStatus == TrainReleaseStatus.AwaitingPlacement && train.ActiveRouteBlockIds.FirstOrDefault() == start.BlockId) is { } waiting)
        {
            reason = $"Starting block {label} is reserved: {TrainIds.DisplayName(waiting.TrainId)} is awaiting placement there.";
        }

        return reason;
    }

    private static string LineName(CtcLineState line) => string.IsNullOrWhiteSpace(line.Name) ? $"Line {line.LineId}" : line.Name;

    private static string LineName(CtcSystemState state, string lineId) => state.FindLine(lineId) is { } line ? LineName(line) : lineId;
}
