namespace TrainControl.Contracts.Messages;

/// <summary>
/// Static, non-presentation description of one block within a line.
/// Contains no UI coordinates or styling.
/// </summary>
public class TrackBlockDefinition
{
    public string BlockId { get; set; } = string.Empty;

    public int BlockNumber { get; set; }

    public string Section { get; set; } = string.Empty;

    public double LengthMeters { get; set; }
    public double ElevationMeters { get; set; }
    public double GradePercent { get; set; }
    public double SpeedLimitMetersPerSecond { get; set; }
    public string TravelDirection { get; set; } = "Bidirectional";
    public bool HasHeater { get; set; }
    public string Beacon { get; set; } = string.Empty;
    public string BeaconTargetBlockId { get; set; } = string.Empty;
    public string NormalNextBlockId { get; set; } = string.Empty;
    public string ReverseNextBlockId { get; set; } = string.Empty;

    /// <summary>Civil speed limit of the block, in km/h as given by the track data.</summary>
    public double SpeedLimitKilometersPerHour { get; set; }

    /// <summary>Empty when the block has no station.</summary>
    public string StationName { get; set; } = string.Empty;

    public bool HasSwitch { get; set; }

    public bool HasSignal { get; set; }

    public bool HasCrossing { get; set; }

    /// <summary>IDs of blocks this block connects to.</summary>
    public List<string> ConnectedBlockIds { get; set; } = new List<string>();

    /// <summary>
    /// True when a train leaving the yard enters the main line in this block, so CTC may dispatch
    /// (start a route) here. Set only from explicit layout data; never inferred from block number,
    /// switches or stations. A producer that does not send it (false everywhere) leaves the line
    /// with no yard entries, and CTC then refuses to schedule on it.
    /// </summary>
    public bool IsYardEntry { get; set; }

    /// <summary>
    /// True when a train may leave the main line INTO the yard from this block: the block's far end, in the
    /// train's direction of travel, is a legal yard retirement boundary. Not the same as <see cref="IsYardEntry"/>
    /// (where trains come OUT of the yard). Set only from explicit layout data; a line with none has no automatic
    /// yard return, and its trains wait at their last destination with an explanation.
    /// </summary>
    public bool IsYardExit { get; set; }
}
