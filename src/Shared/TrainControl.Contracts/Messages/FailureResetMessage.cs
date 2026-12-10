namespace TrainControl.Contracts.Messages;

/// <summary>
/// Sent by the Train Model to the Train Controller to command a failure reset for one train.
/// In this simulation the Train Model's Murphy console is the authority for injecting AND
/// clearing faults, so when the console clears a train's failures it tells the Train Controller
/// to reset that train's latched failures too (equivalent to the driver pressing the controller's
/// "Reset failures"). The controller still applies its own accept/reject logic — this does not
/// force a reset while a failure condition genuinely persists; it just requests one.
/// </summary>
public class FailureResetMessage
{
    public string TrainId { get; set; } = string.Empty;
}
