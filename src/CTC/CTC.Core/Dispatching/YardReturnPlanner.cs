using CTC.Core.Models;
using CTC.Core.Routing;
using CTC.Core.Scheduling;

namespace CTC.Core.Dispatching;

/// <summary>The yard return chosen for a train: the legal route from its current block to the nearest yard exit of its line.</summary>
/// <param name="RouteBlockIds">From the train's current block to the yard exit (just the current block when it is already at one).</param>
/// <param name="DistanceMeters">Track distance to the yard boundary (the far end of the exit block).</param>
public sealed record YardReturnPlan(IReadOnlyList<string> RouteBlockIds, string ExitBlockId, double DistanceMeters);

/// <summary>
/// Chooses where a train that completed its service returns to the yard. Pure: reads CTC state, sends nothing.
/// </summary>
/// <remarks>
/// <para>
/// The candidates are the yard exits of the train's own line (<see cref="YardExits"/>, from the Track Model's layout;
/// never hard-coded block numbers, never another line). For each, the legal route from the train's supported current
/// block, continuing in the direction it entered that block, is found with the line's real topology
/// (<see cref="RoutePlanner.FindShortestRoute"/>: direction of travel, legal switch connections, no reversing). The
/// shortest by total track distance wins. A route that avoids blocks closed (or requested closed) for maintenance is
/// preferred; if none exists the closed block is accepted, since closures are temporary and movement authority keeps
/// the train out of them until they reopen. Occupancy is not considered here for the same reason: authority, the Track
/// Controller and the normal obstruction recovery handle it.
/// </para>
/// <para>
/// The distance to an exit counts the exit block itself: the yard boundary is its far end, in the direction of travel.
/// </para>
/// </remarks>
public static class YardReturnPlanner
{
    /// <summary>The nearest legal yard return for a train in <paramref name="currentBlockId"/>, or null with a dispatcher-readable <paramref name="problem"/>.</summary>
    /// <param name="enteredFromBlockId">The block the train entered its current block from (its direction of travel); null or empty when unknown.</param>
    public static YardReturnPlan? Plan(CtcLineState line, string currentBlockId, string? enteredFromBlockId, out string? problem)
    {
        ArgumentNullException.ThrowIfNull(line);

        var exits = YardExits.For(line);
        if (exits.Count == 0)
        {
            problem = YardExits.NoneConfiguredMessage(line);
            return null;
        }

        var blocks = line.Blocks.ToDictionary(block => block.BlockId, StringComparer.Ordinal);
        if (string.IsNullOrEmpty(currentBlockId) || !blocks.ContainsKey(currentBlockId))
        {
            problem = $"its current block {currentBlockId} is not on {line.Name}.";
            return null;
        }

        var topology = LineTopology.From(line);
        string? entry = string.IsNullOrEmpty(enteredFromBlockId) ? null : enteredFromBlockId;
        double LengthOf(string id) => blocks.TryGetValue(id, out var block) ? block.LengthMeters : 0.0;
        var closed = line.Blocks
            .Where(block => block.BlockId != currentBlockId
                && (block.ConfirmedMaintenanceState == TrainControl.Contracts.Enums.MaintenanceState.Closed
                    || block.RequestedMaintenanceState == TrainControl.Contracts.Enums.MaintenanceState.Closed))
            .Select(block => block.BlockId)
            .ToHashSet(StringComparer.Ordinal);

        // Ranked by (crosses a closed block, distance); ties keep layout order.
        YardReturnPlan? best = null;
        bool bestCrossesClosure = false;
        foreach (var exit in exits)
        {
            var found = RoutePlanner.FindShortestRoute(topology, currentBlockId, exit.BlockId, entry, LengthOf, closed.Count == 0 ? null : closed)
                ?? (closed.Count == 0 ? null : RoutePlanner.FindShortestRoute(topology, currentBlockId, exit.BlockId, entry, LengthOf));
            if (found is not { } route)
            {
                continue;
            }

            // The boundary is at the exit block's far end; a train already in the exit block still has that block to go.
            double distance = route.Route.Count == 1 ? exit.LengthMeters : route.DistanceMeters;
            bool crossesClosure = route.Route.Skip(1).Any(closed.Contains);
            if (best is null
                || (!crossesClosure && bestCrossesClosure)
                || (crossesClosure == bestCrossesClosure && distance < best.DistanceMeters - 1e-9))
            {
                best = new YardReturnPlan(route.Route, exit.BlockId, distance);
                bestCrossesClosure = crossesClosure;
            }
        }

        if (best is null)
        {
            string names = string.Join(", ", exits.Select(exit => exit.BlockId));
            problem = $"no legal route leads from {currentBlockId}{(entry is null ? string.Empty : $" (travelling from {entry})")} to any of {line.Name}'s yard exits ({names}) without reversing or leaving the line.";
            return null;
        }

        problem = null;
        return best;
    }
}
