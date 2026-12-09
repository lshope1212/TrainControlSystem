using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace TrackController.Core.Services;

public sealed partial class TrackControllerService
{
    // A temporary speed restriction, not a shorter authority. Keep it separate from the
    // PLC's validated route/speed ceiling so handoffs cannot latch the stop after repair.
    private sealed record ObstructionBuffer(string ObstructionId, HashSet<string> Blocks);
    private readonly Dictionary<(string Train, string Obstruction), double> _bufferMinimums = new();

    // Conservative project operating envelope: 0.6 m/s² effective braking (including grade),
    // two simulated seconds of pickup/control delay, and 5 m clearance. No position telemetry.
    internal const double BufferBrakeDeceleration = 0.6;
    internal const double BufferResponseSeconds = 2;
    internal const double BufferClearanceMeters = 5;

    private bool IsObstruction(Block block) => block.Maintenance != "Open"
        || block.Feedback?.IsClosed == true || !IsFresh(block)
        || block.Feedback?.Occupancy != OccupancyState.Clear;

    private void PruneObstructionBuffers()
    {
        foreach (var key in _bufferMinimums.Keys.ToArray())
            if (!_blocks.TryGetValue(key.Obstruction, out var block) || !IsObstruction(block))
                _bufferMinimums.Remove(key);
    }

    private ObstructionBuffer? FindObstructionBuffer(MovementSuggestionMessage request)
    {
        var route = new[] { request.TargetBlockId }.Concat(request.PathBlockIds).ToArray();
        int end = Array.FindIndex(route, 1, id => IsObstruction(GetBlock(id)));
        string? obstruction = end >= 0 ? route[end] : null;
        if (end < 0)
        {
            // CTC normally removes the unsafe block from its request. Inspect only the
            // unambiguous continuation of the requested route, never an unrelated switch branch.
            end = route.Length;
            var last = GetBlock(route[^1]);
            string? entry = route.Length > 1 ? route[^2] : request.EntryBlockId;
            var next = last.Definition.NextBlockIds.Where(id => id != entry && !route.Contains(id)).ToArray();
            if (last.Definition.StemBlockId is { } stem && entry is not null)
            {
                string? selected = entry == stem
                    ? last.Feedback?.Switch switch
                    {
                        SwitchPosition.Normal => last.Definition.NormalNextBlockId,
                        SwitchPosition.Reverse => last.Definition.ReverseNextBlockId,
                        _ => null
                    }
                    : stem;
                next = selected is not null && next.Contains(selected) ? [selected] : [];
            }
            if (next.Length == 1 && IsObstruction(GetBlock(next[0]))) obstruction = next[0];
        }
        if (obstruction is null) return null;

        // The origin length is the user's minimum. Braking may need more, especially
        // for several short blocks. Keep the largest requirement until this obstruction clears;
        // entering a shorter block or replacing a CTC request must not release the stop early.
        double speed = Math.Max(request.SuggestedSpeedMetersPerSecond,
            route.Take(end).Max(id => GetBlock(id).Definition.SpeedLimitMetersPerSecond));
        double minimum = Math.Max(GetBlock(request.TargetBlockId).Definition.LengthMeters,
            speed * speed / (2 * BufferBrakeDeceleration) + speed * BufferResponseSeconds + BufferClearanceMeters);
        var key = (string.IsNullOrWhiteSpace(request.TrainId) ? request.RequestId : request.TrainId, obstruction);
        minimum = Math.Max(minimum, _bufferMinimums.GetValueOrDefault(key));
        _bufferMinimums[key] = minimum;
        var buffer = new HashSet<string>(StringComparer.Ordinal);
        double length = 0;
        for (int i = end - 1; i >= 0 && length < minimum; i--)
        {
            buffer.Add(route[i]);
            length += GetBlock(route[i]).Definition.LengthMeters;
        }
        return new(obstruction, buffer);
    }
}
