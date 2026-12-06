using CTC.Core.Interfaces;
using CTC.Core.Services;
using TrackModel.Core.Models;
using TrackModel.Core.Services;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace TrainControl.Tests.CTC;

/// <summary>
/// In-process loop of the real <see cref="CTCService"/> and the real Track Model (<see cref="TrackService"/>) on the
/// production course layout, standing in for the Track Controller relay and the Train Model's position telemetry:
/// CTC's dispatches and route updates go to the Track Model, the Track Model's lifecycle stages and block
/// occupancy come back to CTC, and the test moves each train by reporting its cumulative front position (as the
/// Train Model does). Statuses are queued and delivered by <see cref="PumpAsync"/>, never re-entrantly.
/// </summary>
/// <remarks>
/// No movement authority is evaluated here (that is the Track Controller's job, covered by the integration tests);
/// the loop checks how CTC's plan and the Track Model's physical lifecycle work together: stop instructions,
/// beacons, yard returns, retirement and the footprint. Switches are set as each move needs them.
/// </remarks>
internal sealed class CourseLoop : IMessageSender
{
    public const double TrainLength = 32.2;

    private readonly Queue<TrainDispatchStatusMessage> _statuses = new();
    private readonly Dictionary<string, (long Sequence, double Front)> _positions = new(StringComparer.Ordinal);

    public CourseLoop(TimeSpan? startTime = null)
    {
        CourseTrackLayout.Load(Track);
        Ctc = new CTCService(this, Clock);
        Ctc.ApplyTrackLayout(Track.CreateLayoutMessage());
        Track.TrainTrackingChanged += (_, e) => Enqueue(e);
        PublishBlocks();
        Ctc.SetSystemTimeAsync(startTime ?? new TimeSpan(12, 0, 0)).GetAwaiter().GetResult();
    }

    public TrackService Track { get; } = new();

    public ManualClock Clock { get; } = new();

    public CTCService Ctc { get; }

    /// <summary>Everything CTC sent, in order.</summary>
    public List<object> Sent { get; } = [];

    /// <summary>Every status CTC received, in order.</summary>
    public List<TrainDispatchStatusMessage> Delivered { get; } = [];

    /// <summary>Every beacon the Track Model produced for a moving train's head, in order (one per read).</summary>
    public List<BeaconMessage> Beacons { get; } = [];

    public IEnumerable<TrainRouteUpdateMessage> RouteUpdates => Sent.OfType<TrainRouteUpdateMessage>();

    public IEnumerable<TrainDispatchRequestMessage> Dispatches => Sent.OfType<TrainDispatchRequestMessage>();

    public TimeSpan Now => Ctc.State.SystemTime;

    public Task SendAsync<TMessage>(TMessage message, CancellationToken cancellationToken = default)
        where TMessage : class
    {
        Sent.Add(message);
        switch (message)
        {
            case TrainDispatchRequestMessage dispatch:
                var placement = Track.RequestTrainPlacement(dispatch);
                if (placement.Outcome is TrainPlacementOutcome.Registered or TrainPlacementOutcome.AlreadyPending)
                {
                    Status(dispatch.RequestId, dispatch.TrainId, dispatch.StartBlockId, TrainDispatchStage.ActivationRequested, placement.Detail);

                    // The Train Model activates the train at position 0 and reports it at once.
                    _positions[dispatch.TrainId] = (1, 0);
                    Track.ApplyTrainPosition(new TrainStateMessage { TrainId = dispatch.TrainId, DispatchRequestId = dispatch.RequestId, TrainLengthMeters = TrainLength, Sequence = 1 });
                }
                else if (placement.Outcome == TrainPlacementOutcome.Rejected)
                {
                    Status(dispatch.RequestId, dispatch.TrainId, dispatch.StartBlockId, TrainDispatchStage.Rejected, placement.Detail, placement.IsRetryable);
                }

                break;

            case TrainRouteUpdateMessage update:
                var result = Track.UpdateTrainRoute(update);
                Status(update.RequestId, update.TrainId, update.RouteBlockIds.FirstOrDefault() ?? string.Empty,
                    result.Outcome == TrainPlacementOutcome.Rejected ? TrainDispatchStage.Rejected : TrainDispatchStage.RouteUpdated, result.Detail, result.IsRetryable, nameof(TrainRouteUpdateMessage));
                break;
        }

        return Task.CompletedTask;
    }

    /// <summary>Delivers queued statuses and the current block occupancy to CTC, then lets it synchronize its requests.</summary>
    public async Task PumpAsync()
    {
        for (int round = 0; round < 3; round++)
        {
            while (_statuses.TryDequeue(out var status))
            {
                Delivered.Add(status);
                Ctc.ApplyTrainDispatchStatus(status);
            }

            PublishBlocks();
            await Ctc.SynchronizeMovementRequestsAsync();
            if (_statuses.Count == 0)
            {
                break;
            }
        }
    }

    /// <summary>Advances the shared clock (CTC's dwell, yard-return planning), pumping before and after.</summary>
    public async Task TickAsync(double seconds = 1)
    {
        await PumpAsync();
        await Ctc.SetSystemTimeAsync(Now + TimeSpan.FromSeconds(seconds));
        await PumpAsync();
    }

    public TrainTrackingSnapshot Tracked(string trainId) => Track.FindTrackedTrain(trainId) ?? throw new AssertFailedException($"Train {trainId} is not tracked by the Track Model.");

    /// <summary>Cumulative position of the entry of planned-route index <paramref name="index"/>.</summary>
    public double EntryOf(string trainId, int index)
    {
        var route = Tracked(trainId).PlannedRoute;
        return route.Take(index).Sum(id => Track.FindBlock(id)!.LengthMeters);
    }

    /// <summary>The planned-route index of the first visit of <paramref name="blockId"/> at or after the train's head.</summary>
    public int IndexAhead(string trainId, string blockId, int occurrence = 1)
    {
        var tracked = Tracked(trainId);
        int head = Math.Max(0, tracked.TraversedPath.Count - 1);
        int seen = 0;
        for (int i = head; i < tracked.PlannedRoute.Count; i++)
        {
            if (tracked.PlannedRoute[i] == blockId && ++seen == occurrence)
            {
                return i;
            }
        }

        throw new AssertFailedException($"{blockId} (visit {occurrence}) is not ahead of train {trainId} on its route.");
    }

    /// <summary>Moves the train's front to <paramref name="fraction"/> of planned-route block <paramref name="index"/>, in small steps.</summary>
    public Task DriveToIndexAsync(string trainId, int index, double fraction = 0.5, double stepMeters = 15, double secondsPerStep = 1.5)
    {
        double target = EntryOf(trainId, index) + fraction * Track.FindBlock(Tracked(trainId).PlannedRoute[index])!.LengthMeters;
        return DriveToAsync(trainId, target, stepMeters, secondsPerStep);
    }

    /// <summary>Moves the train to the middle of the next visit of <paramref name="blockId"/>.</summary>
    public Task DriveToBlockAsync(string trainId, string blockId, int occurrence = 1, double fraction = 0.5) =>
        DriveToIndexAsync(trainId, IndexAhead(trainId, blockId, occurrence), fraction);

    /// <summary>
    /// Moves the train's front to the cumulative position <paramref name="front"/>, pumping and ticking after every step.
    /// The simulated time per step keeps the train below the speed limit of the block it is in (at most
    /// <paramref name="secondsPerStep"/> faster), as a real train would be: CTC's tracking rejects impossible speeds.
    /// </summary>
    public async Task DriveToAsync(string trainId, double front, double stepMeters = 15, double secondsPerStep = 1.5)
    {
        var (_, current) = _positions[trainId];
        while (current < front - 1e-9)
        {
            double step = Math.Min(stepMeters, front - current);
            double limit = Track.FindTrackedTrain(trainId) is { HeadBlockId.Length: > 0 } head ? Track.FindBlock(head.HeadBlockId)!.SpeedLimitMetersPerSecond : 10;
            double seconds = Math.Max(secondsPerStep * step / stepMeters, step / (0.8 * Math.Max(1, limit)));
            current += step;
            if (!await ReportAsync(trainId, current, speed: Math.Min(8, 0.8 * limit)))
            {
                return;
            }

            await Ctc.SetSystemTimeAsync(Now + TimeSpan.FromSeconds(Math.Ceiling(seconds * 10) / 10));
            await PumpAsync();
        }

        await ReportAsync(trainId, current, speed: 0);
        await PumpAsync();
    }

    /// <summary>One position report (switches ahead set as the route needs). False once the train is no longer tracked.</summary>
    public async Task<bool> ReportAsync(string trainId, double front, double speed)
    {
        if (Track.FindTrackedTrain(trainId) is not { } tracked)
        {
            return false;
        }

        AlignSwitches(tracked, front);
        var (sequence, previous) = _positions[trainId];
        long next = sequence + (long)Math.Ceiling(Math.Abs(front - previous) / 2.5) + 1;
        _positions[trainId] = (next, front);
        var outcome = Track.ApplyTrainPosition(new TrainStateMessage
        {
            TrainId = trainId,
            DispatchRequestId = tracked.DispatchRequestId,
            PositionMeters = front,
            TrainLengthMeters = TrainLength,
            SpeedMetersPerSecond = speed,
            Sequence = next,
        });
        if (outcome.Outcome is TrainPositionOutcome.Faulted or TrainPositionOutcome.Rejected)
        {
            throw new AssertFailedException($"Telemetry for train {trainId} at {front:0.0} m was not applied: {outcome.Detail}");
        }

        if (Track.FindTrackedTrain(trainId) is { HeadBlockId.Length: > 0 } now && Track.CreateTrainBeacon(now.HeadBlockId) is { } beacon
            && (Beacons.LastOrDefault(b => b.TrainId == trainId) is not { } last || last.StationName != beacon.StationName || last.IsServiceStop != beacon.IsServiceStop))
        {
            Beacons.Add(beacon);
        }

        await Task.CompletedTask;
        return true;
    }

    /// <summary>Sets each switch the train's front will cross up to <paramref name="front"/> so the move follows its route.</summary>
    private void AlignSwitches(TrainTrackingSnapshot tracked, double front)
    {
        var route = tracked.PlannedRoute;
        double entry = 0;
        for (int i = 0; i + 1 < route.Count; i++)
        {
            var block = Track.FindBlock(route[i])!;
            if (entry > front + 1)
            {
                break;
            }

            var next = Track.FindBlock(route[i + 1])!;
            if (i + 1 >= Math.Max(1, tracked.TraversedPath.Count))
            {
                SetFor(block, next.Id);
                SetFor(next, block.Id);
            }

            entry += block.LengthMeters;
        }
    }

    private static void SetFor(TrackBlock sw, string otherId)
    {
        if (!sw.HasSwitch)
        {
            return;
        }

        if (sw.NormalNextBlockId == otherId)
        {
            sw.Switch = SwitchPosition.Normal;
        }
        else if (sw.ReverseNextBlockId == otherId)
        {
            sw.Switch = SwitchPosition.Reverse;
        }
    }

    /// <summary>Every block's current state as the wayside reports it (non-periodic sender: never stale).</summary>
    public void PublishBlocks()
    {
        var statuses = Track.Layout.Blocks.Select(block => new BlockStatusMessage
        {
            BlockId = block.Id,
            Occupancy = block.ReportedOccupancy,
            Maintenance = block.IsClosed ? MaintenanceState.Closed : MaintenanceState.Open,
            Switch = block.HasSwitch ? block.Switch : SwitchPosition.Unknown,
        }).ToList();
        Ctc.ApplyBlockStatuses(statuses);
    }

    private void Enqueue(TrainTrackingEventArgs e)
    {
        var stage = e.Kind switch
        {
            TrainTrackingEventKind.Placed => TrainDispatchStage.Placed,
            TrainTrackingEventKind.Faulted => TrainDispatchStage.TrackingFault,
            TrainTrackingEventKind.Retired => TrainDispatchStage.Retired,
            TrainTrackingEventKind.EnteringYard => TrainDispatchStage.EnteringYard,
            _ => TrainDispatchStage.Rejected,
        };
        _statuses.Enqueue(new TrainDispatchStatusMessage
        {
            RequestId = e.DispatchRequestId,
            TrainId = e.TrainId,
            LineId = e.LineId,
            StartBlockId = e.StartBlockId,
            Stage = stage,
            IsRetryable = stage == TrainDispatchStage.Rejected,
            Detail = e.Detail,
            ReportedBy = "Track Model",
            ReportedAtUtc = Clock.GetUtcNow(),
            YardBlockId = e.YardBlockId,
        });
    }

    private void Status(string requestId, string trainId, string startBlockId, TrainDispatchStage stage, string detail, bool retryable = false, string requestType = nameof(TrainDispatchRequestMessage)) =>
        _statuses.Enqueue(new TrainDispatchStatusMessage
        {
            RequestId = requestId,
            RequestType = requestType,
            TrainId = trainId,
            LineId = string.Empty,
            StartBlockId = startBlockId,
            Stage = stage,
            IsRetryable = retryable,
            Detail = detail,
            ReportedBy = "Track Model",
            ReportedAtUtc = Clock.GetUtcNow(),
        });
}
