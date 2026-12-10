using MovementResult = (TrainControl.Contracts.Messages.MovementSuggestionMessage Request, double AuthorizedSpeedMetersPerSecond, double AuthorizedAuthorityMeters, string Status, string Reason);
using System.Diagnostics;
using TrainControl.Contracts.Messages;
using TrackController.Contracts.Messages;
using TrackController.Core.Diagnostics;
using TrackController.Core.Control;
using TrainControl.Contracts.Enums;

namespace TrackController.Core.Services;

/// <summary>Evaluates track conditions and rejects movement or equipment commands that violate protection rules.</summary>
public sealed partial class TrackControllerService
{
    /// <summary>
    /// One complete evaluation of the current inputs. Afterwards it is marked reusable by
    /// <see cref="GetSnapshot"/> only when it left every carried-over state as it found it (see
    /// TrackControllerService.EvaluationReuse.cs).
    /// </summary>
    private void Reevaluate()
    {
        long started = Stopwatch.GetTimestamp();
        _reusable = false;
        int blockCount = _blocks.Count, stagedCount = _staged.Count;
        var previousResults = _lastResults;
        CaptureCarriedState();
        try
        {
            try
            {
                ReevaluateNow();
            }
            catch (PlcDiversityException)
            {
                // ExecutePlc has unloaded the failed program. Rebuild the entire snapshot with
                // no PLC: zero movement, no continuations, red signals and closed crossings.
                ReevaluateNow();
            }
            _reusable = stagedCount == _staged.Count && SameResults(previousResults, _lastResults) && CarriedStateUnchanged(blockCount);
            _reuseUntil = _reusable ? NextTimeDependentChange(_snapshot.EvaluatedAtUtc) : default;
        }
        finally
        {
            EvaluationCount++;
            PerformanceMetrics.Evaluations.RecordSince(started);
        }
    }

    private void ReevaluateNow()
    {
        var now = _clock.GetUtcNow();
        if (!_paused && !_configuration.AutomaticOperation)
        {
            _simulationSeconds += Math.Max(0, (now - _lastPulse).TotalSeconds) * _multiplier;
        }

        _lastPulse = now;
        PruneStaged();
        PruneObstructionBuffers();
        // What the live CTC routes need of each switch, before any switch is commanded.
        var switchDemands = ComputeSwitchDemands();
        foreach (var block in _blocks.Values.Where(block => _configuration.CoordinatedRoutes || _owned.Contains(block.Definition.BlockId)))
        {
            block.CommandedSignal = SignalState.Red;
            if (block.Definition.HasCrossing)
            {
                bool required = CrossingRequired(block) || block.ManualCrossingClosed;
                bool plcClose = _hardwareMode;
                if (_hardwareMode && _plc is not null)
                {
                    var inputs = PlcInputs();
                    inputs["active_route"] = [_requests.Values.Any(request => IsActive(request) && GetRequestPath(request).Contains(block.Definition.BlockId))];
                    inputs["manual_crossing_close"] = [block.ManualCrossingClosed];
                    IReadOnlyDictionary<string, bool[]>? outputs = null;
                    foreach (string id in block.Definition.CrossingProtectionBlockIds)
                    {
                        SetBlockInputs(inputs, GetBlock(id));
                        outputs = ExecutePlc(inputs);
                        inputs["crossing_needed_in"] = outputs["crossing_needed"];
                    }
                    plcClose = (outputs ?? ExecutePlc(inputs))["crossing_close"][0];
                }
                block.CommandedCrossing = required || plcClose ? CrossingState.Closed : CrossingState.Open;
            }

            if (block.Definition.NormalNextBlockId is not null)
            {
                if (_owned.Contains(block.Definition.BlockId))
                {
                    CommandSwitch(block, switchDemands.GetValueOrDefault(block.Definition.BlockId), now);
                }
                else
                {
                    // A coordinating peer assesses the reported alignment. Only the owner commands the switch.
                    block.CommandedSwitch = IsFresh(block) ? block.Feedback!.Switch : SwitchPosition.Unknown;
                }
            }
        }

        // 1. Route preparation: command proceed aspects for routes that are safe apart from the signals'
        //    own reported aspects. This grants nothing; step 2 still needs the Track Model's report.
        var prepared = PrepareSignals();

        // 2. Authorization: PLC (or software) scan plus independent checks, both on reported aspects.
        var candidates = _requests.Values.Select(request => _hardwareMode ? EvaluateVital(request) : EvaluateSoftware(request)).ToList();

        var authorizations = new List<MovementResult>();
        foreach (var authorization in candidates)
        {
            var result = authorization;
            foreach (string id in _hardwareMode ? Enumerable.Empty<string>() : GetCoveredBlocks(authorization))
            {
                var block = GetBlock(id);
                if (block.Definition.HasSignal && (block.CommandedSignal == SignalState.Yellow || block.Feedback?.Signal == SignalState.Yellow))
                {
                    result = result with
                    {
                        AuthorizedSpeedMetersPerSecond = Math.Min(result.AuthorizedSpeedMetersPerSecond, 5),
                        Status = result.AuthorizedAuthorityMeters > 0 ? "Restricted" : "Withheld"
                    };
                }

                if (block.Definition.HasSignal && (block.ManualRed || block.Feedback?.Signal is not (SignalState.Green or SignalState.SuperGreen or SignalState.Yellow)))
                {
                    result = Stop(result, $"Waiting for proceed signal feedback at block {id}{SignalWaitDetail(block)}.");
                }

                if (block.Definition.HasCrossing && block.Feedback?.Crossing != CrossingState.Closed)
                {
                    result = Stop(result, $"Waiting for crossing {id} to report closed.");
                }
            }

            // Coordinated runtimes return live assessments. The router holds the jointly issued
            // limit; holding a more permissive private assessment here would create false stops.
            if (!_configuration.CoordinatedRoutes) result = HoldBlockAuthority(result);
            if (!IsAuthorizationSafe(result))
            {
                result = Stop(result, "Independent safety check withheld authority.");
            }

            if (!_configuration.CoordinatedRoutes) RememberBlockAuthority(result);
            authorizations.Add(result);
        }

        // Rejected PLC candidates cannot leave a proceed aspect behind. A signal stays permissive only for a
        // granted authority or a route this very evaluation prepared; nothing carries over between evaluations.
        var permittedBlocks = authorizations.Where(authorization => authorization.AuthorizedAuthorityMeters > 0)
            .SelectMany(GetCoveredBlocks).ToHashSet(StringComparer.Ordinal);
        permittedBlocks.UnionWith(prepared);
        foreach (var block in _blocks.Values.Where(block => _owned.Contains(block.Definition.BlockId) && block.Definition.HasSignal))
        {
            if (!permittedBlocks.Contains(block.Definition.BlockId))
            {
                block.CommandedSignal = SignalState.Red;
            }
        }
        ArmApproachLocks(_lastResults, authorizations, now);
        _lastResults = authorizations;
        var buffers = authorizations.Where(result => result.AuthorizedAuthorityMeters > 0)
            .ToDictionary(result => result.Request.RequestId, result => FindObstructionBuffer(result.Request));
        var continuations = ComputeContinuations(authorizations);
        foreach (var (id, continuation) in continuations.ToArray())
            if (buffers.GetValueOrDefault(continuation.PredecessorRequestId) is { } buffer && buffer.Blocks.Contains(id))
                continuations[id] = continuation with { ObstructionSpeedHold = true, ObstructionBlockId = buffer.ObstructionId };
        var resultsByBlock = authorizations.ToDictionary(result => result.Request.TargetBlockId);
        var blockStatuses = _blocks.Values.Where(block => _configuration.CoordinatedRoutes || _owned.Contains(block.Definition.BlockId) || _neighbors.Contains(block.Definition.BlockId)).Select(block =>
        {
            var definition = block.Definition;
            var feedback = block.Feedback;
            bool fresh = IsFresh(block);
            resultsByBlock.TryGetValue(definition.BlockId, out var movement);
            var request = movement.Request;
            var buffer = request is null ? null : buffers.GetValueOrDefault(request.RequestId);
            bool bufferStop = buffer?.Blocks.Contains(definition.BlockId) == true;
            return new WaysideBlockStatus(definition.BlockId, definition.LengthMeters, definition.SpeedLimitMetersPerSecond,
                definition.NextBlockIds.AsReadOnly(), definition.MapX, definition.MapY, definition.NormalNextBlockId is not null,
                definition.HasSignal, definition.HasCrossing, feedback?.Occupancy ?? OccupancyState.Unknown,
                feedback?.IsClosed == true ? "Closed" : block.Maintenance, fresh, _owned.Contains(definition.BlockId) ? IsReserved(block) : null,
                block.CommandedSwitch, feedback?.Switch ?? SwitchPosition.Unknown, block.CommandedSignal,
                feedback?.Signal ?? SignalState.Unknown, block.CommandedCrossing, feedback?.Crossing ?? CrossingState.Unknown,
                fresh ? feedback?.ActualSpeedMetersPerSecond : null,
                !fresh ? "Feedback unavailable" : feedback!.IsClosed ? "Closed" : block.Maintenance != "Open" ? block.Maintenance : "Current",
                definition.StationName)
            {
                Request = request is null ? null : new MovementSuggestionMessage
                {
                    RequestId = request.RequestId, TrainId = request.TrainId, TargetBlockId = request.TargetBlockId,
                    EntryBlockId = request.EntryBlockId, PathBlockIds = [.. request.PathBlockIds], AuthorityReference = request.AuthorityReference,
                    SuggestedSpeedMetersPerSecond = request.SuggestedSpeedMetersPerSecond, SuggestedAuthorityMeters = request.SuggestedAuthorityMeters,
                    PredecessorRequestId = request.PredecessorRequestId
                },
                AuthorizedSpeedMetersPerSecond = movement.AuthorizedSpeedMetersPerSecond,
                AuthorizedAuthorityMeters = movement.AuthorizedAuthorityMeters,
                ObstructionSpeedHold = bufferStop,
                ObstructionBlockId = bufferStop ? buffer!.ObstructionId : "",
                MovementStatus = bufferStop ? "Restricted" : movement.Status ?? "",
                MovementReason = bufferStop ? $"Zero-speed buffer before block {buffer!.ObstructionId}; authority remains protected." : movement.Reason ?? "",
                SwitchAlignment = block.SwitchStatus,
                Continuation = continuations.GetValueOrDefault(definition.BlockId)
            };
        }).ToArray();

        // The evaluation's validity: its own lease, capped by every granted authority's feedback and request
        // expiries (kept apart so a reused evaluation's validity is computed exactly the same way).
        var grantExpiry = DateTimeOffset.MaxValue;
        foreach (var authorization in authorizations.Where(authorization => authorization.AuthorizedAuthorityMeters > 0))
        {
            var requestExpiry = _requests[authorization.Request.TargetBlockId].Received.AddSeconds(_configuration.RequestTimeoutSeconds);
            if (requestExpiry < grantExpiry)
            {
                grantExpiry = requestExpiry;
            }

            foreach (string id in GetCoveredBlocks(authorization))
            {
                var block = GetBlock(id);
                var measuredExpiry = block.Feedback!.ObservedAtUtc.AddSeconds(_configuration.FeedbackTimeoutSeconds);
                var receivedExpiry = block.Received.AddSeconds(_configuration.FeedbackTimeoutSeconds);
                if (measuredExpiry < grantExpiry)
                {
                    grantExpiry = measuredExpiry;
                }

                if (receivedExpiry < grantExpiry)
                {
                    grantExpiry = receivedExpiry;
                }
            }
        }

        _grantExpiry = grantExpiry;
        var validUntil = now + SnapshotLease;
        if (grantExpiry < validUntil)
        {
            validUntil = grantExpiry;
        }

        _snapshot = new WaysideSnapshotMessage(_configuration.WaysideId, _configuration.LineName, now, validUntil, _simulationSeconds, _paused, _multiplier, _hardwareMode, _maintenanceMode, _plcName, _plcStatus, Array.AsReadOnly(blockStatuses.Where(block => _owned.Contains(block.BlockId)).ToArray()))
        {
            RouteAssessments = _configuration.CoordinatedRoutes ? blockStatuses.Where(block => block.Request is not null || block.Continuation is not null).ToArray() : [],
            NeighborObservations = blockStatuses.Where(block => _neighbors.Contains(block.BlockId)).Select(block => block with
            {
                Request = null, AuthorizedAuthorityMeters = 0, AuthorizedSpeedMetersPerSecond = 0, Continuation = null,
                CommandedSwitch = SwitchPosition.Unknown, CommandedSignal = SignalState.Unknown, CommandedCrossing = CrossingState.Unknown,
                Occupancy = block.IsFresh ? block.Occupancy : OccupancyState.Unknown,
                ReportedSignal = block.IsFresh ? block.ReportedSignal : SignalState.Unknown,
                ReportedSwitch = block.IsFresh ? block.ReportedSwitch : SwitchPosition.Unknown,
                ReportedCrossing = block.IsFresh ? block.ReportedCrossing : CrossingState.Unknown
            }).ToArray()
        };
    }

    /// <summary>Standalone no-PLC comparison mode only; routed PC/Pi territories use EvaluateVital.</summary>
    private MovementResult EvaluateSoftware((MovementSuggestionMessage Value, DateTimeOffset Received) receivedRequest, bool clearance = false)
    {
        var request = receivedRequest.Value;
        MovementResult output = (request, 0, 0, "Withheld", "");
        if (_paused)
        {
            return Stop(output, _configuration.AutomaticOperation ? "Controller not ready." : "Simulation paused.");
        }

        if (_maintenanceMode)
        {
            return Stop(output, "Maintenance mode is active.");
        }

        if (!IsActive(receivedRequest))
        {
            return Stop(output, "CTC request expired; refresh it or submit a new target block and route.");
        }

        if (_retiredRequests.Contains(request.RequestId))
        {
            return Stop(output, "Target block cleared; a new request and current target block are required.");
        }

        if (GetBlock(request.TargetBlockId).Feedback?.Occupancy != OccupancyState.Occupied)
        {
            return Stop(output, "Target block is not occupied. Submit a new origin after movement.");
        }

        var path = GetRequestPath(receivedRequest).ToArray();
        if (_requests.Values.Any(other => other != receivedRequest && IsActive(other) && !_retiredRequests.Contains(other.Value.RequestId) && GetRequestPath(other).Intersect(path).Any()))
        {
            return Stop(output, "Conflicting active movement requests overlap this route.");
        }

        double limit = GetScanAuthorityLimit(request, clearance);
        double distance = 0, speed = request.SuggestedSpeedMetersPerSecond;
        string reason = "Requested route protected.";
        for (int i = 0; i < path.Length; i++)
        {
            var block = GetBlock(path[i]);
            if (!IsFresh(block) || block.Feedback!.Occupancy == OccupancyState.Unknown)
            {
                return Stop(output, $"Block {path[i]} feedback is missing, stale, or unknown.");
            }


            if (block.Definition.NormalNextBlockId is not null)
            {
                if (block.CommandedSwitch != block.Feedback.Switch || block.Feedback.Switch == SwitchPosition.Unknown)
                {
                    return Stop(output, $"Waiting for switch {path[i]} alignment feedback ({SwitchWaitDetail(block)}).");
                }

                if (GetRouteExit(request, i) is { } next)
                {
                    string? connected = block.Feedback.Switch == SwitchPosition.Normal ? block.Definition.NormalNextBlockId : block.Definition.ReverseNextBlockId;
                    string? previous = i > 0 ? path[i - 1] : request.EntryBlockId;
                    bool aligned = block.Definition.StemBlockId is { } stem ? (previous == stem && next == connected) || (previous == connected && next == stem) : connected == next;
                    if (!aligned)
                    {
                        return Stop(output, $"Switch {path[i]} connects to {connected}; this request needs {next} ({SwitchWaitDetail(block)}).");
                    }
                }
            }

            if (block.Feedback.IsClosed || block.Maintenance == "Closed" || (i > 0 && block.Maintenance != "Open") || (i > 0 && block.Feedback.Occupancy != OccupancyState.Clear))
            {
                reason = $"Authority ends before block {path[i]} ({(block.Maintenance != "Open" ? block.Maintenance : "occupied")}).";
                break;
            }

            // This locates a fixed route endpoint from a known block boundary, not from an inferred train position.
            distance += block.Definition.LengthMeters;
            speed = Math.Min(speed, block.Definition.SpeedLimitMetersPerSecond);
            if (block.Definition.HasSignal && block.Feedback.Signal == SignalState.Yellow)
            {
                speed = Math.Min(speed, 5);
            }

            if (distance >= limit)
            {
                break;
            }
        }

        distance = Math.Min(distance, limit);
        if (distance <= 0 || speed <= 0)
        {
            return Stop(output, "Zero speed or no available authority.");
        }

        return output with
        {
            AuthorizedAuthorityMeters = distance,
            AuthorizedSpeedMetersPerSecond = speed,
            Status = distance < request.SuggestedAuthorityMeters || speed < request.SuggestedSpeedMetersPerSecond ? "Restricted" : "Approved",
            Reason = reason
        };
    }

    /// <summary>
    /// Route preparation, the step between "route requested" and "authority granted". A signal receives
    /// its proceed command only when (a) the PLC clearance scan, which is the normal scan except that a
    /// signal's own reported aspect does not stop it, would protect the route through that signal, and
    /// (b) the independent route check passes on everything but signal proof. Occupancy, freshness,
    /// faults, closures, switch alignment, crossings, conflicts, pause, maintenance, manual red and the
    /// request lease all still apply. The aspects are recomputed from scratch on every evaluation, so a
    /// cancelled, expired, superseded or newly unsafe request leaves its signals Red at once.
    /// </summary>
    /// <returns>The owned signal blocks commanded to a proceed aspect by this preparation.</returns>
    private HashSet<string> PrepareSignals()
    {
        var prepared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var request in _requests.Values)
        {
            var (candidate, aspect) = _hardwareMode ? EvaluateVitalClearance(request) : EvaluateSoftwareClearance(request);
            if (candidate.AuthorizedAuthorityMeters <= 0 || aspect is not (SignalState.Green or SignalState.Yellow)
                || !IsAuthorizationSafe(candidate, requireSignalProof: false))
            {
                continue;
            }

            foreach (string id in GetCoveredBlocks(candidate))
            {
                var block = GetBlock(id);
                if (block.Definition.HasSignal && !block.ManualRed && _owned.Contains(id))
                {
                    block.CommandedSignal = aspect;
                    prepared.Add(id);
                }
            }
        }

        return prepared;
    }

    /// <summary>Software comparison mode's clearance candidate: its scan does not read signals, so it is the evaluation itself.</summary>
    private (MovementResult Candidate, SignalState Aspect) EvaluateSoftwareClearance((MovementSuggestionMessage Value, DateTimeOffset Received) request)
    {
        var candidate = EvaluateSoftware(request, clearance: true);
        double limit = GetAuthorityLimit(request.Value);
        double carried = GetScanAuthorityLimit(request.Value, clearance: false);
        if (candidate.AuthorizedAuthorityMeters <= 0 && carried < limit)
        {
            // Equipment being prepared beyond a successor's endpoint must not reset the signals
            // on its still-safe carried route. Recheck that prefix before clearing any of them.
            candidate = EvaluateSoftware(request);
            limit = carried;
        }
        return (candidate, candidate.AuthorizedAuthorityMeters < limit ? SignalState.Yellow : SignalState.Green);
    }

    /// <summary>Checks movement limits and current conditions for a previously validated request route.</summary>
    /// <param name="requireSignalProof">
    /// False only for route preparation: the route's signals need not yet be commanded or reported at
    /// proceed. Every authority that is granted is checked with true (commanded AND reported proceed).
    /// </param>
    private bool IsAuthorizationSafe(MovementResult output, bool requireSignalProof = true)
    {
        if (!double.IsFinite(output.AuthorizedAuthorityMeters) || !double.IsFinite(output.AuthorizedSpeedMetersPerSecond) || output.AuthorizedAuthorityMeters < 0 || output.AuthorizedSpeedMetersPerSecond < 0)
        {
            return false;
        }

        if (output.AuthorizedAuthorityMeters == 0)
        {
            return output.AuthorizedSpeedMetersPerSecond == 0;
        }

        if (output.AuthorizedSpeedMetersPerSecond <= 0 || output.AuthorizedAuthorityMeters > GetAuthorityLimit(output.Request) || output.AuthorizedSpeedMetersPerSecond > output.Request.SuggestedSpeedMetersPerSecond)
        {
            return false;
        }

        var sequence = GetRequestPath(output.Request).ToArray();
        double remaining = output.AuthorizedAuthorityMeters;
        for (int i = 0; i < sequence.Length && (i == 0 || remaining > 0.000001); i++)
        {
            var block = _blocks[sequence[i]];
            if (!IsFresh(block))
            {
                return false;
            }

            var definition = block.Definition;
            var feedback = block.Feedback!;
            if (feedback.IsClosed || (i == 0 ? feedback.Occupancy != OccupancyState.Occupied : feedback.Occupancy != OccupancyState.Clear) || block.Maintenance == "Closed" || (i > 0 && block.Maintenance != "Open") || output.AuthorizedSpeedMetersPerSecond > definition.SpeedLimitMetersPerSecond)
            {
                return false;
            }

            if (definition.HasCrossing && (block.CommandedCrossing != CrossingState.Closed || feedback.Crossing != CrossingState.Closed))
            {
                return false;
            }

            if (requireSignalProof && definition.HasSignal && (block.CommandedSignal is not (SignalState.Green or SignalState.SuperGreen or SignalState.Yellow) || feedback.Signal is not (SignalState.Green or SignalState.SuperGreen or SignalState.Yellow)))
            {
                return false;
            }

            // Never clear a signal the Track Model cannot show (e.g. power failure reports Unknown).
            if (definition.HasSignal && (block.ManualRed || feedback.Signal is not (SignalState.Red or SignalState.Yellow or SignalState.Green or SignalState.SuperGreen)))
            {
                return false;
            }

            if (requireSignalProof && definition.HasSignal && (block.CommandedSignal == SignalState.Yellow || feedback.Signal == SignalState.Yellow) && output.AuthorizedSpeedMetersPerSecond > 5)
            {
                return false;
            }

            remaining -= definition.LengthMeters;
            if (remaining > 0.000001 && i + 1 >= sequence.Length)
            {
                return false;
            }

            if (definition.NormalNextBlockId is not null)
            {
                if (block.CommandedSwitch == SwitchPosition.Unknown || block.CommandedSwitch != feedback.Switch)
                {
                    return false;
                }

                var exit = feedback.Switch == SwitchPosition.Normal ? definition.NormalNextBlockId : definition.ReverseNextBlockId;
                if (GetRouteExit(output.Request, i) is { } next)
                {
                    string? entry = i > 0 ? sequence[i - 1] : output.Request.EntryBlockId;
                    if (definition.StemBlockId is { } stem)
                    {
                        if (!((entry == stem && next == exit) || (entry == exit && next == stem)))
                        {
                            return false;
                        }
                    }
                    else if (next != exit)
                    {
                        return false;
                    }
                }
            }
        }

        return remaining <= 0.000001;
    }

    private IEnumerable<string> GetCoveredBlocks(MovementResult authorization)
    {
        double remaining = authorization.AuthorizedAuthorityMeters;
        bool first = true;
        foreach (string id in GetRequestPath(authorization.Request))
        {
            if (remaining <= 0 || (!first && remaining <= 0.000001))
            {
                yield break;
            }

            first = false;
            yield return id;
            remaining -= GetBlock(id).Definition.LengthMeters;
        }
    }

    private static MovementResult Stop(MovementResult authorization, string reason) => authorization with
    {
        AuthorizedAuthorityMeters = 0,
        AuthorizedSpeedMetersPerSecond = 0,
        Status = "Withheld",
        Reason = reason
    };

}
