using TrainControl.Contracts.Enums;
using TrackModel.Core.Models;
using TrainControl.Common.Identity;
using TrainControl.Contracts.Messages;

namespace TrackModel.Core.Services;

public partial class TrackService
{
    // The existing Train Model message has no exchange ID or station context. Conservatively
    // accept one exchange per stationary visit, not arbitrary repeated mutations of the platform.
    // A future identified exchange contract is needed for multiple exchanges at one stop and for
    // recognizing reports delayed until a different stop. This is not an exactly-once protocol.
    private readonly Dictionary<string, (TrackBlock Block, int Boarded, int Alighted, int LeftBehind)> _passengerStops = [];

    /// <summary>New customers entering a station: one ticket per arrival, independent of boarding. The sale is
    /// recorded in the station's rolling-hour history now (in elapsed simulation time), like a generated sale.
    /// Initial layout populations and replacement demand snapshots are not new arrival events.</summary>
    public void RecordStationArrivals(string blockId, int count)
    {
        var station = RequireBlock(blockId);
        if (string.IsNullOrWhiteSpace(station.StationName))
            throw new ArgumentException("Customers must arrive at a station block.");
        if (count <= 0) throw new ArgumentException("Station arrivals must be a positive whole number.");
        if (count > int.MaxValue - station.WaitingPassengers || count > int.MaxValue - station.TicketsSold)
            throw new ArgumentException("Station passenger or ticket totals are too large.");

        station.WaitingPassengers += count;
        station.TicketsSold += count;
        _tickets.Record(station.LineId, StationId(station), count);
        RefreshStationTickets();
        Changed();
    }

    /// <summary>Applies the unchanged Train Model's exchange without moving its train or selling
    /// tickets. False means an identical report was already recorded at this stationary visit.</summary>
    public bool ApplyPassengerExchange(PassengerExchangeMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (string.IsNullOrWhiteSpace(message.TrainId)) throw new ArgumentException("Train ID is required.");
        if (message.Boarded < 0 || message.Alighted < 0 || message.LeftBehind < 0)
            throw new ArgumentException("Passenger counts cannot be negative.");

        var trainId = PassengerTrainId(message.TrainId);
        var heads = Layout.Blocks.Where(b => b.IsOccupied && b.IsTrainHead && PassengerTrainId(b.TrainId) == trainId).ToList();
        if (heads.Count != 1) throw new InvalidOperationException("Passenger exchange needs exactly one known train head.");
        var station = heads[0];
        if (string.IsNullOrWhiteSpace(station.StationName)) throw new ArgumentException("Passenger exchange requires a station block.");
        if (station.ActualSpeedMetersPerSecond != 0) throw new ArgumentException("Passenger exchange requires a stopped train.");
        if (_trains.TryGetValue(trainId, out var tracked) && tracked.Status != TrainTrackingStatus.Active)
            throw new InvalidOperationException("Passenger exchange requires an active tracked train.");
        // A dispatched train exchanges passengers only at an explicit service stop, never at a station it passes
        // through on its route (even when it had to stop there for a safety reason). Its placement block is not a
        // route visit the dispatcher can designate, so it is not checked.
        if (tracked is not null && tracked.HeadIndex > 0 && ServiceStopAt(trainId, tracked.HeadIndex) is null)
            throw new InvalidOperationException($"Train {trainId} is not instructed to stop for passengers at {station.StationName}; no exchange at a pass-through station.");

        if (_passengerStops.TryGetValue(trainId, out var previous))
        {
            if (previous.Boarded == message.Boarded && previous.Alighted == message.Alighted && previous.LeftBehind == message.LeftBehind)
                return false;
            throw new InvalidOperationException("An unlabelled exchange was already recorded at this stop; another needs an exchange ID.");
        }
        if (message.Boarded > station.WaitingPassengers)
            throw new ArgumentException("Boarding exceeds the passengers waiting at this station.");
        if (message.Boarded > int.MaxValue - station.BoardingPassengers || message.Alighted > int.MaxValue - station.DisembarkingPassengers)
            throw new ArgumentException("Station passenger totals are too large.");
        // LeftBehind describes the Train Model's offer at exchange time. Do not replace the
        // current waiting population with it: other customers may have arrived meanwhile.
        if (message.Boarded == 0 && message.Alighted == 0) return false;
        station.WaitingPassengers -= message.Boarded;
        station.BoardingPassengers += message.Boarded;
        station.DisembarkingPassengers += message.Alighted;
        _passengerStops[trainId] = (station, message.Boarded, message.Alighted, message.LeftBehind);
        Changed();
        return true;
    }

    /// <summary>
    /// Beacon read by the train whose HEAD is in <paramref name="blockId"/>, or null.
    /// <list type="bullet">
    /// <item>A block with an explicitly surveyed beacon (Beacon + BeaconDistanceToStopMeters) uses it,
    ///       unless the train is coming FROM the target station (it is behind the train).</item>
    /// <item>Otherwise the beacon is DERIVED from the layout: the block right before a station, in the
    ///       train's direction of travel, announces that station. Direction comes from the block the
    ///       train entered from (a station behind the train is never announced). The distance is to
    ///       the middle of the station block (end of this block + half the station block), read on
    ///       entry to this block; the platform side is the station's workbook "Station Side".</item>
    /// </list>
    /// The course layouts carry no surveyed beacons, so without the derived rule no train would ever
    /// receive station information.
    /// <para>
    /// A station on the track is never by itself an instruction to stop. The beacon is a service stop
    /// (<see cref="BeaconMessage.IsServiceStop"/>, with the instructed dwell) only when the announced station visit
    /// is one of the explicit stops registered for the train's route (<see cref="TrainDispatchRequestMessage.ServiceStops"/>,
    /// <see cref="TrainRouteUpdateMessage.ServiceStops"/>), identified by its position on the route, so a block
    /// visited twice is a stop only on the designated visit and two trains passing the same station get their own
    /// answer. A train on a yard return, a train placed outside dispatch and a train not on its registered route
    /// pass through every station. For a tracked train the station ahead is its route's next block.
    /// </para>
    /// </summary>
    public BeaconMessage? CreateTrainBeacon(string blockId)
    {
        var block = RequireBlock(blockId);
        if (!block.IsOccupied || !block.IsTrainHead || block.StationName.Length > 0)
            return null;

        var position = RoutePosition(block.TrainId);
        if (block.HasBeacon && block.BeaconDistanceToStopMeters is { } surveyed
            && block.BeaconTargetBlockId != block.TrainEntryBlockId)
        {
            var target = FindBlock(block.BeaconTargetBlockId);
            int targetIndex = position is { } p ? IndexAhead(p.Route, p.Head, block.BeaconTargetBlockId) : -1;
            return WithStopIntent(new()
            {
                TrainId = block.TrainId,
                StationName = target?.StationName ?? block.Beacon,
                DistanceToStopMeters = surveyed,
                Side = block.BeaconPlatformSide != PlatformSide.None ? block.BeaconPlatformSide : target?.StationSide ?? PlatformSide.None,
            }, targetIndex);
        }

        TrackBlock? station;
        int stationIndex = -1;
        if (position is { } tracked && tracked.Head + 1 < tracked.Route.Count)
        {
            // The route says where the train goes next (switches included); only that block can be announced.
            station = FindBlock(tracked.Route[tracked.Head + 1]) is { StationName.Length: > 0 } next ? next : null;
            stationIndex = tracked.Head + 1;
        }
        else
        {
            var ahead = block.ConnectedBlockIds
                .Where(id => id != block.TrainEntryBlockId)
                .Select(FindBlock)
                .Where(b => b is not null && b.StationName.Length > 0)
                .ToList();
            station = ahead.Count == 1 ? ahead[0] : null; // no station ahead, or ambiguous (e.g. just placed between two stations)
        }

        if (station is null)
            return null;

        return WithStopIntent(new()
        {
            TrainId = block.TrainId,
            StationName = station.StationName,
            DistanceToStopMeters = block.LengthMeters + station.LengthMeters / 2.0,
            Side = station.StationSide,
        }, stationIndex);
    }

    /// <summary>Marks <paramref name="beacon"/> as a service stop when its train is instructed to stop at route index <paramref name="routeIndex"/>.</summary>
    private BeaconMessage WithStopIntent(BeaconMessage beacon, int routeIndex)
    {
        if (routeIndex >= 0 && ServiceStopAt(beacon.TrainId, routeIndex) is { } dwell)
        {
            beacon.IsServiceStop = true;
            beacon.DwellSeconds = dwell;
        }

        return beacon;
    }

    /// <summary>The first index after <paramref name="head"/> where <paramref name="route"/> visits <paramref name="blockId"/>; -1 when none.</summary>
    private static int IndexAhead(IReadOnlyList<string> route, int head, string blockId)
    {
        for (int i = head + 1; i < route.Count; i++)
        {
            if (route[i] == blockId) return i;
        }

        return -1;
    }

    private static string PassengerTrainId(string id) => TrainIdConvention.TryNormalize(id, out var canonical) ? canonical : id;

    private void ForgetCompletedPassengerStops()
    {
        foreach (var (trainId, stop) in _passengerStops.ToArray())
            if (!Layout.Blocks.Contains(stop.Block) || !stop.Block.IsOccupied || !stop.Block.IsTrainHead
                || PassengerTrainId(stop.Block.TrainId) != trainId || stop.Block.ActualSpeedMetersPerSecond != 0)
                _passengerStops.Remove(trainId);
    }
}
