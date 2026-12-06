using System.Text.Json.Serialization;

namespace TrainControl.Contracts.Messages;

/// <summary>
/// The dispatcher re-planned a placed train's route. Direction: CTC -> Track Controller -> Track Model.
/// </summary>
/// <remarks>
/// <para>
/// The Track Model maps a train's cumulative position onto the route registered at placement. When CTC
/// changes the route of a train already on the track, it sends the new route from the block CTC
/// currently places the train in. The Track Model keeps everything the train already traversed (its
/// cumulative boundaries never change) and replaces only the route ahead of the train's front, after
/// checking that the new route continues from where the train physically is and uses valid connections
/// and switch branches. A route that cannot be reconciled is rejected and the old route stays in force.
/// </para>
/// <para>
/// Not a movement authorization. Answered with <see cref="TrainDispatchStatusMessage"/>
/// (<see cref="Enums.TrainDispatchStage.RouteUpdated"/> or <see cref="Enums.TrainDispatchStage.Rejected"/>),
/// correlated by <see cref="RequestId"/>; a retry reuses the ID.
/// </para>
/// </remarks>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class TrainRouteUpdateMessage
{
    public string RequestId { get; set; } = string.Empty;

    /// <summary>Canonical three-digit train ID.</summary>
    public string TrainId { get; set; } = string.Empty;

    public string LineId { get; set; } = string.Empty;

    /// <summary>Ordered route from the block CTC currently places the train in.</summary>
    public List<string> RouteBlockIds { get; set; } = [];

    /// <summary>
    /// The visits of <see cref="RouteBlockIds"/> that are explicit passenger-service stops (by index into this
    /// route). They replace every stop instruction the train had ahead of its front: a stop that is no longer
    /// listed is cancelled. Empty: no service stop on the new route.
    /// </summary>
    public List<ServiceStopInstruction> ServiceStops { get; set; } = [];

    /// <summary>
    /// The route is a return to the yard: its last block is a yard exit (<see cref="TrackBlockDefinition.IsYardExit"/>),
    /// and the train is to leave the main line there and be retired once it has physically cleared the main line.
    /// The Track Model refuses it when the last block is not a yard exit of the train's line. False for every
    /// service route (and a later service route cancels a pending yard return that has not committed yet).
    /// </summary>
    public bool RetireAtRouteEnd { get; set; }
}
