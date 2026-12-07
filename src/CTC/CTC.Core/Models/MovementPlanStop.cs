namespace CTC.Core.Models;

/// <summary>
/// One remaining stop (timed destination) in a dispatched train's Active Movement Plan:
/// <c>ARRIVE → dwell → DEPART → travel to the next stop</c>.
/// </summary>
public class MovementPlanStop
{
    public string BlockId { get; set; } = string.Empty;

    /// <summary>Time of simulation day the train is planned to ENTER <see cref="BlockId"/>.</summary>
    public TimeSpan ArrivalTime { get; set; }

    /// <summary>How long the train stays in the block before starting the next movement; zero means it does not stop.</summary>
    public TimeSpan DwellTime { get; set; }

    /// <summary>Planned departure: <c>ArrivalTime + DwellTime</c>. Dwell never moves the arrival itself.</summary>
    public TimeSpan DepartureTime => ArrivalTime + DwellTime;

    /// <summary>Position of <see cref="BlockId"/> in <see cref="DispatchedTrainState.ActiveRouteBlockIds"/>.</summary>
    public int RouteIndex { get; set; }

    /// <summary>
    /// Speed planned for the movement that ENDS at this stop. For the stop the train is
    /// currently travelling to, the speed CTC last sent; for later stops, the speed calculated
    /// from the previous stop's departure to this stop's arrival (sent when that movement starts).
    /// </summary>
    public double PlannedSpeedMetersPerSecond { get; set; }

    /// <summary>Why the movement ending here cannot be made on time (late or capped), or null.</summary>
    public string? TimingWarning { get; set; }

    /// <summary>
    /// CTC generated this stop as the train's automatic return to the yard (a yard exit block); it is an operational
    /// destination, never a passenger-service stop, and the dispatcher did not enter its time.
    /// </summary>
    public bool IsYardReturn { get; set; }

    /// <summary>
    /// <see cref="ArrivalTime"/> is CTC's estimate (travel at the planned speed), not a dispatcher-entered scheduled
    /// arrival: no lateness warning is ever derived from it.
    /// </summary>
    public bool IsArrivalEstimated { get; set; }

    /// <summary>An explicit passenger-service stop (sent to the track as a stop instruction): every stop except a generated yard return.</summary>
    public bool IsServiceStop => !IsYardReturn;
}
