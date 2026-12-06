using System.Text.Json.Serialization;

namespace TrainControl.Contracts.Messages;

/// <summary>
/// One explicit passenger-service stop of a train's route: the dispatcher made this particular visit of
/// <see cref="BlockId"/> a destination of the train's Active Movement Plan. Carried on
/// <see cref="TrainDispatchRequestMessage.ServiceStops"/> and <see cref="TrainRouteUpdateMessage.ServiceStops"/>.
/// </summary>
/// <remarks>
/// <para>
/// A station existing on the track is NOT an instruction to stop there. The Track Model marks a beacon as a
/// service stop (<see cref="BeaconMessage.IsServiceStop"/>) only for a station visit listed here, so trains pass
/// through every other station (they still obey speed limits, authority and every other safety rule, and may
/// stop anywhere for those reasons).
/// </para>
/// <para>
/// The visit is identified by its position in the message's own route (<see cref="RouteIndex"/>), not by the
/// block alone, so a route that passes the same block twice stops only on the designated visit.
/// </para>
/// </remarks>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ServiceStopInstruction
{
    /// <summary>Index into the carrying message's <c>RouteBlockIds</c> of the visit that is a stop.</summary>
    public int RouteIndex { get; set; }

    /// <summary>The block at <see cref="RouteIndex"/>; must match it (a mismatch is a malformed request).</summary>
    public string BlockId { get; set; } = string.Empty;

    /// <summary>How long the train stays after stopping, in simulation seconds; 0 = stop without an added wait.</summary>
    public double DwellSeconds { get; set; }
}
