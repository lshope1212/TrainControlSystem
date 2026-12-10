using TrackModel.Core.Models;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;
namespace TrackModel.Core.Interfaces;

public interface ITrackService
{
    TrackLayout Layout { get; }
    TimeSpan SystemTime { get; }
    int LayoutRevision { get; }
    event EventHandler? StateChanged;
    /// <summary>The simulation time changed (raised for every new time, also when no other state changed).</summary>
    event EventHandler? SystemTimeChanged;
    /// <summary>One atomic occupancy step of a train, raised while the layout shows exactly that step.</summary>
    event EventHandler<TrackOccupancyTransitionEventArgs>? OccupancyTransition;
    /// <summary>Placement, fault and retirement of trains tracked from position telemetry.</summary>
    event EventHandler<TrainTrackingEventArgs>? TrainTrackingChanged;
    IReadOnlyList<TrainTrackingSnapshot> TrackedTrains { get; }
    TrainTrackingSnapshot? FindTrackedTrain(string trainId);
    TrainPlacementResult RequestTrainPlacement(TrainDispatchRequestMessage request);
    bool CancelPendingPlacement(string dispatchRequestId, string reason);
    TrainPositionResult ApplyTrainPosition(TrainStateMessage message);
    TrainPlacementResult UpdateTrainRoute(TrainRouteUpdateMessage update);
    bool RetireTrain(string trainId, string reason);
    TrackBlock? FindBlock(string blockId);
    void LoadLayout(TrackLayout layout);

    /// <summary>Whole-system reset: the loaded layout back to its startup state (see <see cref="Services.TrackService.ResetToStartupState"/>).</summary>
    void ResetToStartupState() => LoadLayout(Layout);
    void ApplyCommand(TrackModelCommandMessage message);
    IReadOnlyList<string> ApplyCommands(IEnumerable<TrackModelCommandMessage> messages);
    IReadOnlyList<string> ApplyCommandBatch(TrackModelCommandBatchMessage batch, DateTimeOffset receivedAtUtc);
    int ExpireCommands(DateTimeOffset now);
    IReadOnlyDictionary<string, (string BlockId, double Speed, double Authority, string RequestId)> CaptureTrainCodes();
    void ApplyTrainUpdate(TrackModelTrainUpdateMessage message);
    void ApplyFailures(TrackModelFailureCommandMessage message);
    void ApplyTemperature(TrackModelTemperatureCommandMessage message);
    void SetEnvironmentTemperature(double temperatureCelsius);
    void ApplyPassengerDemand(TrackModelPassengerDemandMessage message);
    void RecordStationArrivals(string blockId, int count);
    bool ApplyPassengerExchange(PassengerExchangeMessage message);
    BeaconMessage? CreateTrainBeacon(string blockId);
    void SetSystemTime(TimeSpan time);
    /// <summary>Adopts a shared-clock state; ticket sales follow the simulation time that actually elapsed (see <see cref="Services.TrackService.ApplySystemTime"/>).</summary>
    void ApplySystemTime(SystemTimeMessage message);
    void SetMaintenance(string blockId, MaintenanceState state);
    TrackLayoutMessage CreateLayoutMessage();
    TrackModelBlockStateMessage CreateBlockState(string blockId);
    TrackModelTrainEnvironmentMessage CreateTrainEnvironment(string blockId);
    TicketSalesMessage CreateTicketSales(string lineId);
}
