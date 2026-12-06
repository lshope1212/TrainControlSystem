namespace CTC.Core.Models;

/// <summary>
/// Where a dispatched train is in its Active Movement Plan, relative to
/// <see cref="DispatchedTrainState.CurrentStop"/>: <c>EnRoute → Arrived/Dwelling → EnRoute (next stop) … → Completed</c>.
/// </summary>
/// <remarks>
/// Driven only by what CTC already receives: occupancy (the train entering its stop block,
/// see <see cref="Tracking.TrainLocationTracker"/>) and SystemTime updates (the dwell elapsing).
/// CTC has no clock of its own.
/// </remarks>
public enum TrainMovementPhase
{
    /// <summary>Travelling toward the current stop.</summary>
    EnRoute = 0,

    /// <summary>
    /// In the current stop block, with its dwell finished (or zero), ready to proceed: the next
    /// movement starts on the next SystemTime update (or is retried there if sending failed).
    /// </summary>
    Arrived,

    /// <summary>In the current stop block, waiting for its dwell time to elapse.</summary>
    Dwelling,

    /// <summary>
    /// Service complete: at the final stop with its dwell finished. CTC plans the train's automatic return to the
    /// yard from here (on the next SystemTime update); while no legal yard route can be planned (no yard exit on the
    /// line, tracking not supported, a refused route) it stays here, holding no movement request, with
    /// <see cref="DispatchedTrainState.YardReturnWaitReason"/> explaining why ("Awaiting Yard Route").
    /// </summary>
    Completed,

    /// <summary>
    /// On its yard return, in its yard exit block: waiting for the Track Model to confirm the train has left the main
    /// line. It keeps its movement request (it must still be able to move into the yard). Until the Track Model reports
    /// the train passing the yard boundary (<see cref="DispatchedTrainState.RetirementCommitted"/>) the dispatcher may
    /// still give it a new destination.
    /// </summary>
    RetirementPending,
}
