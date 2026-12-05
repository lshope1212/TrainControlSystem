using CTC.Core.Models;
using CTC.Core.Tracking;

namespace CTC.Wpf.ViewModels;

/// <summary>
/// A presentation-only train label for the territory overview: the block CTC's own tracker places a
/// dispatched train in (<see cref="DispatchedTrainState.CurrentBlockId"/>) and how well its evidence
/// supports that. Never a measured position and never sent anywhere.
/// </summary>
/// <remarks>
/// Markers exist only for trains CTC dispatched and has seen on the track, so an occupied block
/// without a marker (another train's unexplained occupancy, a track failure reporting occupied) stays
/// anonymous occupancy. Uncertain and lost trains keep their marker at the last supported / last known
/// block and say so; it is never shown as a confirmed current position.
/// </remarks>
public sealed record TerritoryTrainMarker(string TrainId, string LineId, string BlockId, TrainTrackingState TrackingState)
{
    /// <summary>Short text drawn on the map, e.g. "001", "001 · last supported", "001 · last known".</summary>
    public string Label => TrackingState switch
    {
        TrainTrackingState.Uncertain => $"{TrainId} · last supported",
        TrainTrackingState.Lost => $"{TrainId} · last known",
        _ => TrainId,
    };

    /// <summary>Tooltip text, e.g. "Train 001 (tracking)" or "Train 001: last supported location (tracking uncertain)".</summary>
    public string Description => TrackingState switch
    {
        TrainTrackingState.Uncertain => $"{TrainIds.DisplayName(TrainId)}: last supported location (tracking uncertain)",
        TrainTrackingState.Lost => $"{TrainIds.DisplayName(TrainId)}: last known location only (tracking lost)",
        _ => $"{TrainIds.DisplayName(TrainId)} (tracking)",
    };

    /// <summary>
    /// The marker for a dispatched train, or null when CTC has no supported block to show: the train is
    /// still awaiting placement (released but not yet seen at its start block) or its block is unknown.
    /// </summary>
    public static TerritoryTrainMarker? From(DispatchedTrainState train)
    {
        ArgumentNullException.ThrowIfNull(train);

        if (!train.CurrentBlockOccupancyObserved
            || string.IsNullOrEmpty(train.CurrentBlockId)
            || train.LocationTracking.State == TrainTrackingState.AwaitingPlacement)
        {
            return null;
        }

        return new TerritoryTrainMarker(train.TrainId, train.LineId, train.CurrentBlockId, train.LocationTracking.State);
    }
}
