namespace CTC.Core.Models;

/// <summary>
/// How the CTC office starts trains (see <see cref="CtcSystemState.OperatingMode"/>). Only the WAY a
/// train's journey is initiated differs; every train, whichever way it was dispatched, then runs under
/// the same route, speed, authority, placement and Track Controller safety rules.
/// </summary>
/// <remarks>
/// Independent of maintenance: neither mode opens or closes blocks, moves switches or relaxes any
/// block, switch or occupancy restriction.
/// </remarks>
public enum CtcOperatingMode
{
    /// <summary>
    /// The default at start-up: queued schedules are released when the shared simulation time reaches
    /// each train's departure time (and its start block is safe).
    /// </summary>
    Automatic = 0,

    /// <summary>
    /// The dispatcher starts individual trains immediately (<see cref="Services.CTCService.DispatchTrainManuallyAsync"/>).
    /// Queued schedules are kept but no scheduled train is released; trains already dispatched, and
    /// physical dispatches already initiated, carry on exactly as before.
    /// </summary>
    Manual,
}
