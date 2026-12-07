using CTC.Core.Models;

namespace CTC.Core.Scheduling;

/// <summary>
/// CTC's yard-return policy: a train that completed its service returns to the yard only at one of its line's yard
/// exits, the blocks the Track Model's layout marks <see cref="CtcBlockState.IsYardExit"/> (where a train may leave
/// the main line INTO the yard). CTC never infers one from yard entries, block numbers or switches, and never uses
/// another line's exit: Red and Green may share one yard, but a train keeps its line throughout its service.
/// </summary>
public static class YardExits
{
    /// <summary>The line's yard-exit blocks, in layout order; empty when its layout states none.</summary>
    public static IReadOnlyList<CtcBlockState> For(CtcLineState line)
    {
        ArgumentNullException.ThrowIfNull(line);

        return line.Blocks.Where(block => block.IsYardExit).ToList();
    }

    /// <summary>Why trains on <paramref name="line"/> cannot return to the yard automatically: its layout has no yard exits.</summary>
    public static string NoneConfiguredMessage(CtcLineState line)
    {
        ArgumentNullException.ThrowIfNull(line);

        string name = string.IsNullOrWhiteSpace(line.Name) ? $"Line {line.LineId}" : line.Name;
        return $"{name} has no yard-exit blocks in its track layout (IsYardExit), so CTC cannot route a train back to the yard on it.";
    }

    /// <summary>Dispatcher-readable name of the line's yard, e.g. "Green Line yard".</summary>
    public static string YardName(CtcLineState line)
    {
        ArgumentNullException.ThrowIfNull(line);

        return $"{(string.IsNullOrWhiteSpace(line.Name) ? $"Line {line.LineId}" : line.Name)} yard";
    }
}
