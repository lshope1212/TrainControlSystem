using TrainControl.Contracts.Messages;
using TrainController.Abstractions.Inputs;
using TrainController.Abstractions.Outputs;

namespace TrainController.Integration.Mapping;

/// <summary>
/// Translates between the cross-subsystem Train Model contracts and the Train Controller's
/// internal records. Field-for-field, SI in and SI out; no behavior.
/// </summary>
public static class TrainModelContractMapper
{
    /// <param name="message">Latest Train Model status for one train.</param>
    /// <param name="beaconNewlyReceived">
    /// Whether a beacon reception arrived for this tick. The Train Model interface does not yet
    /// define how a reception is signalled, so the Normal-Mode input adapter (not this contract)
    /// supplies it once that mechanism is agreed.
    /// </param>
    /// <param name="authorityUpdated">
    /// Whether this status carries a NEW authority value. Like beacon receptions, the Train Model
    /// interface has not defined how updates are signalled, so the adapter supplies it.
    /// </param>
    /// <param name="lastCommands">The controller's previous commands for this train. The Train Model no
    /// longer reports door / light states: doors and lights always follow the commands (no door
    /// or light failures are modelled), so the last commanded states are used as the actual ones.</param>
    public static TrainModelInput ToModelInput(TrainModelStatusMessage message, bool beaconNewlyReceived, bool authorityUpdated, TrainModelCommand? lastCommands = null)
    {
        ArgumentNullException.ThrowIfNull(message);

        return new TrainModelInput
        {
            IsActive = message.IsActive,
            ActualSpeedMetersPerSecond = message.ActualSpeedMetersPerSecond,
            CommandedSpeedMetersPerSecond = message.CommandedSpeedMetersPerSecond,
            // The Train Model relays the COMMANDED authority (from the start of the block the train
            // is in); the controller recalibrates on a new value and counts it down itself.
            RemainingAuthorityMeters = message.CommandedAuthorityMeters,
            AuthorityUpdateReceived = authorityUpdated,
            TrackSignalValid = message.TrackSignalValid,
            TrafficLight = message.TrafficLight,
            Beacon = new BeaconData
            {
                IsValid = message.BeaconValid,
                IsNewlyReceived = beaconNewlyReceived,
                NextStationName = message.NextStationName ?? string.Empty,
                DistanceToStationMeters = message.DistanceToNextStationMeters,
                PlatformSide = message.PlatformSide,
                IsServiceStop = message.BeaconValid && message.BeaconServiceStop,
                DwellSeconds = message.BeaconValid && message.BeaconServiceStop ? message.BeaconDwellSeconds : null,
            },
            PassengerEmergencyBrakeRequested = message.PassengerEmergencyBrakeRequested,
            LeftDoorsOpen = lastCommands?.LeftDoorsOpenCommand ?? false,
            RightDoorsOpen = lastCommands?.RightDoorsOpenCommand ?? false,
            ExteriorLightsOn = lastCommands?.ExteriorLightsCommand ?? false,
            CabinTemperatureCelsius = message.CabinTemperatureCelsius,
        };
    }

    public static TrainControllerCommandMessage ToCommandMessage(TrainControllerOutput output)
    {
        ArgumentNullException.ThrowIfNull(output);

        var commands = output.Commands;

        return new TrainControllerCommandMessage
        {
            TrainId = output.TrainId,
            TickId = output.TickId,
            PowerCommandWatts = commands.PowerCommandWatts,
            ServiceBrakeCommand = commands.ServiceBrakeCommand,
            EmergencyBrakeCommand = commands.EmergencyBrakeCommand,
            LeftDoorsOpenCommand = commands.LeftDoorsOpenCommand,
            RightDoorsOpenCommand = commands.RightDoorsOpenCommand,
            ExteriorLightsCommand = commands.ExteriorLightsCommand,
            CabinTemperatureSetpointCelsius = commands.CabinTemperatureSetpointCelsius,
            StationAnnouncement = commands.StationAnnouncement,
        };
    }
}
