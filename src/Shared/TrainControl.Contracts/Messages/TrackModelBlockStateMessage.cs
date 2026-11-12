
using TrainControl.Contracts.Enums;

namespace TrainControl.Contracts.Messages;

/// <summary>Track Model -> Track Controller. An occupied track circuit can indicate a train or an obstruction.</summary>
public sealed record TrackModelBlockStateMessage
{
    /// <summary>Measurement time, preserved through queues and translated for the Pi clock.</summary>
    public DateTimeOffset ObservedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>
    /// An externally reported CTC reservation of this block; true is honoured as a reservation. The
    /// Track Model leaves it empty: CTC reservations are the Track Controller's accepted movement
    /// requests, so the Track Controller does not rely on this field for switch protection.
    /// </summary>
    public bool? IsReservedByCtc { get; set; }
    public double? ActualSpeedMetersPerSecond { get; set; }

    public Guid SnapshotId { get; set; }
    public string BlockId { get; set; } = string.Empty;
    public OccupancyState Occupancy { get; set; }

    public bool IsClosed { get; set; }
    public SwitchPosition Switch { get; set; }
    public SignalState Signal { get; set; }
    public CrossingState Crossing { get; set; }
}
