using TrainControl.Contracts.Enums;
namespace TrainControl.Contracts.Messages;

/// <summary>
/// Wayside beacon payload delivered to the train at a station approach.
/// Content is the team's to define within the 128-character budget; this
/// typed form carries the fields the Train Model and Train Controller use.
/// Distances are metric (meters) on the wire, per the internal-SI convention.
/// </summary>
public class BeaconMessage
{
    public string TrainId { get; set; } = string.Empty;

    /// <summary>Name of the next station this beacon announces.</summary>
    public string StationName { get; set; } = string.Empty;

    /// <summary>Distance from the beacon to the stopping point, in meters.</summary>
    public double DistanceToStopMeters { get; set; }

    /// <summary>Platform side passengers board/alight on at this station.</summary>
    public PlatformSide Side { get; set; } = PlatformSide.None;

    /// <summary>Optional announcement text to display/play on approach.</summary>
    public string Announcement { get; set; } = string.Empty;

    /// <summary>
    /// Identifies one beacon READ (the train passing over the beacon). Resends of the same read keep
    /// the value; the next pass, even of the same station, gets a new one. 0 = not provided.
    /// </summary>
    public long ReadSequence { get; set; }

    /// <summary>
    /// True only when THIS train is instructed to make a passenger-service stop at the announced station
    /// (the visit is an explicit destination of its Active Movement Plan). False: the station is announced for
    /// information and the train passes through; no station braking, dwell, doors or passenger exchange.
    /// The Track Model may resend the same read with a changed value when the train's plan changes.
    /// </summary>
    public bool IsServiceStop { get; set; }

    /// <summary>For a service stop: how long the train stays after it has stopped, in simulation seconds.</summary>
    public double DwellSeconds { get; set; }
}

/// <summary>Which side of the train the station platform is on.</summary>
