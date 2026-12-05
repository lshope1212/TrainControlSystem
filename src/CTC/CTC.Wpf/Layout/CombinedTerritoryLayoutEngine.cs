using System.Windows;
using CTC.Wpf.ViewModels;

namespace CTC.Wpf.Layout;

/// <summary>A line's name drawn on the overview (e.g. "GREEN LINE"), centred on <see cref="Position"/>.</summary>
public sealed record TerritoryLineLabel(string LineId, string Text, Point Position);

/// <summary>
/// Where a block of one line passes over a block of the other on the drawing. Purely visual (the lines
/// are not connected there); the map draws the upper line bridged over the lower one.
/// </summary>
/// <param name="Position">The crossing point, in layout units.</param>
/// <param name="OverBlockId">Block drawn on top (the inner Red Line).</param>
/// <param name="UnderBlockId">Block drawn underneath (the outer Green Line).</param>
/// <param name="OverDirection">Unit direction of the upper block's track at the crossing.</param>
public sealed record TerritoryLineCrossing(Point Position, string OverBlockId, string UnderBlockId, Vector OverDirection);

/// <summary>
/// Geometry of the Red + Green overview: one ordinary <see cref="TerritoryLayout"/> holding both lines'
/// placements (keyed by full BlockId, e.g. "RED-C9" and "GREEN-C9" never collide), both lines'
/// internal connections and the single shared yard terminal, plus the overview's line labels and the
/// points where the lines cross without connecting.
/// </summary>
public sealed class CombinedTerritoryLayout
{
    public static CombinedTerritoryLayout Empty { get; } = new CombinedTerritoryLayout(TerritoryLayout.Empty, [], [], []);

    public CombinedTerritoryLayout(
        TerritoryLayout layout,
        IReadOnlyList<TerritoryLineLabel> lineLabels,
        IReadOnlyList<string> loadedLineIds,
        IReadOnlyList<TerritoryLineCrossing> crossings)
    {
        Layout = layout;
        LineLabels = lineLabels;
        LoadedLineIds = loadedLineIds;
        Crossings = crossings;
    }

    /// <summary>Visual crossings between the two lines (never connections).</summary>
    public IReadOnlyList<TerritoryLineCrossing> Crossings { get; }

    /// <summary>Placements, connections, the shared yard and bounds, in the form the territory map draws.</summary>
    public TerritoryLayout Layout { get; }

    public IReadOnlyList<TerritoryLineLabel> LineLabels { get; }

    /// <summary>The overview lines (<see cref="CombinedTerritoryLayoutProvider.RedLineId"/>, ...) that had blocks to draw.</summary>
    public IReadOnlyList<string> LoadedLineIds { get; }
}

/// <summary>
/// Computes the read-only Red + Green overview from the blocks actually loaded. Each line is placed on
/// its own (blocks are grouped by line first, then by section within the line, because both lines reuse
/// section letters and block numbers) in the overview's shared coordinate system from
/// <see cref="CombinedTerritoryLayoutProvider"/>; the two are then normalized together once.
/// </summary>
/// <remarks>
/// Connections come only from each line's own blocks' ConnectedBlockIds, resolved against that same
/// line's placements, so no connection between the lines can be drawn. The shared yard is a visual
/// terminal like the single-line map's yards, joined to whichever of its associated blocks are loaded.
/// Blocks of any other line (Blue) are ignored. Reuses <see cref="TerritoryLayoutEngine"/>'s placement
/// steps, so a section is drawn exactly as on its single-line map, only shifted.
/// </remarks>
public static class CombinedTerritoryLayoutEngine
{
    public static CombinedTerritoryLayout Compute(IEnumerable<BlockViewModel>? blocks)
    {
        var blocksByLine = (blocks ?? [])
            .Where(block => block is not null)
            .Select(block => (Block: block, Line: CombinedTerritoryLayoutProvider.Find(block.LineId)))
            .Where(entry => entry.Line is not null)
            .GroupBy(entry => entry.Line!, entry => entry.Block)
            .ToDictionary(group => group.Key, group => (IReadOnlyCollection<BlockViewModel>)group.ToList());

        if (blocksByLine.Count == 0)
        {
            return CombinedTerritoryLayout.Empty;
        }

        var placements = new Dictionary<string, TerritoryBlockPlacement>();
        var placementsByLine = new Dictionary<TerritoryOverviewLine, Dictionary<string, TerritoryBlockPlacement>>();
        var unplacedByLine = new List<(TerritoryOverviewLine Line, List<IGrouping<string, BlockViewModel>> Sections)>();
        var loadedLines = CombinedTerritoryLayoutProvider.Lines.Where(blocksByLine.ContainsKey).ToList();

        foreach (var line in loadedLines)
        {
            var linePlacements = new Dictionary<string, TerritoryBlockPlacement>();
            var unplaced = TerritoryLayoutEngine.PlaceSections(line.Schematic, blocksByLine[line], linePlacements);
            placementsByLine[line] = linePlacements;
            unplacedByLine.Add((line, unplaced));
        }

        // Sections neither schematic knows (an imported or partial layout) go in generic rows underneath
        // everything, one line after the other.
        double fallbackTop = TerritoryLayoutEngine.FallbackTop(placementsByLine.Values.SelectMany(p => p.Values));
        bool usedFallback = false;
        foreach (var (line, sections) in unplacedByLine.Where(entry => entry.Sections.Count > 0))
        {
            fallbackTop = TerritoryLayoutEngine.PlaceFallbackSections(sections, fallbackTop, placementsByLine[line]);
            usedFallback = true;
        }

        var connections = new List<TerritoryConnection>();
        foreach (var line in loadedLines)
        {
            foreach (var (blockId, placement) in placementsByLine[line])
            {
                // BlockIds are unique across lines in CTC state (the layout reconciler enforces it); if a
                // malformed set repeated one anyway, the first line keeps the spot rather than both overlapping.
                placements.TryAdd(blockId, placement);
            }

            connections.AddRange(TerritoryLayoutEngine.BuildConnections(blocksByLine[line], placementsByLine[line]));
        }

        var terminals = BuildSharedYard(loadedLines, blocksByLine, placementsByLine);
        var labels = loadedLines.Select(line => new TerritoryLineLabel(line.LineId, line.DisplayName, line.LabelPosition)).ToList();

        var layout = TerritoryLayoutEngine.Normalize(placements, connections, terminals, usedFallback, labels.Select(label => label.Position).ToList(), out var offset);
        var shiftedLabels = labels.Select(label => label with { Position = label.Position + offset }).ToList();
        var crossings = FindCrossings(loadedLines, placementsByLine, layout);

        return new CombinedTerritoryLayout(layout, shiftedLabels, loadedLines.Select(line => line.LineId).ToList(), crossings);
    }

    /// <summary>
    /// Points where a later-drawn line (Red) crosses an earlier one (Green), from the final placements and the
    /// connector lines drawn between consecutive blocks (a crossing can fall in the gap between two blocks).
    /// Lines never connect, so every such point is a visual crossing only.
    /// </summary>
    private static List<TerritoryLineCrossing> FindCrossings(
        IReadOnlyList<TerritoryOverviewLine> lines,
        IReadOnlyDictionary<TerritoryOverviewLine, Dictionary<string, TerritoryBlockPlacement>> placementsByLine,
        TerritoryLayout layout)
    {
        var crossings = new List<TerritoryLineCrossing>();
        var tracks = lines.ToDictionary(line => line, line => DrawnTracks(placementsByLine[line].Keys.ToHashSet(), layout));
        for (int over = 1; over < lines.Count; over++)
        {
            for (int under = 0; under < over; under++)
            {
                foreach (var top in tracks[lines[over]])
                {
                    foreach (var bottom in tracks[lines[under]].Where(bottom => top.Bounds.IntersectsWith(bottom.Bounds)))
                    {
                        for (int i = 1; i < top.Points.Count; i++)
                        {
                            for (int j = 1; j < bottom.Points.Count; j++)
                            {
                                if (Intersect(top.Points[i - 1], top.Points[i], bottom.Points[j - 1], bottom.Points[j]) is { } point)
                                {
                                    var direction = top.Points[i] - top.Points[i - 1];
                                    direction.Normalize();
                                    crossings.Add(new TerritoryLineCrossing(point, top.BlockId, bottom.BlockId, direction));
                                }
                            }
                        }
                    }
                }
            }
        }

        return crossings;
    }

    private sealed record DrawnTrack(string BlockId, IReadOnlyList<Point> Points, Rect Bounds);

    /// <summary>Everything drawn for one line: each block's polyline and each connector (between the closest block ends, as drawn).</summary>
    private static List<DrawnTrack> DrawnTracks(HashSet<string> lineBlockIds, TerritoryLayout layout)
    {
        var tracks = layout.Placements.Values
            .Where(placement => lineBlockIds.Contains(placement.BlockId))
            .Select(placement => new DrawnTrack(placement.BlockId, placement.Points, Bounds(placement.Points)))
            .ToList();

        foreach (var connection in layout.Connections.Where(c => lineBlockIds.Contains(c.FromBlockId) && lineBlockIds.Contains(c.ToBlockId)))
        {
            var a = layout.Placements[connection.FromBlockId];
            var b = layout.Placements[connection.ToBlockId];
            Point[] aEnds = [a.Start, a.End], bEnds = [b.Start, b.End];
            var (from, to) = aEnds.SelectMany(p => bEnds.Select(q => (From: p, To: q))).MinBy(pair => (pair.From - pair.To).LengthSquared);
            if (from != to)
            {
                tracks.Add(new DrawnTrack(connection.FromBlockId, [from, to], Bounds([from, to])));
            }
        }

        return tracks;
    }

    private static Rect Bounds(IReadOnlyList<Point> points)
    {
        var rect = new Rect(points[0], points[0]);
        foreach (var point in points.Skip(1))
        {
            rect.Union(point);
        }

        return rect;
    }

    /// <summary>The intersection of segments ab and cd, or null when they do not cross.</summary>
    private static Point? Intersect(Point a, Point b, Point c, Point d)
    {
        Vector r = b - a, s = d - c;
        double denominator = Vector.CrossProduct(r, s);
        if (Math.Abs(denominator) < 1e-9)
        {
            return null;
        }

        double t = Vector.CrossProduct(c - a, s) / denominator;
        double u = Vector.CrossProduct(c - a, r) / denominator;
        return t is >= 0 and <= 1 && u is >= 0 and <= 1 ? a + r * t : null;
    }

    /// <summary>One YARD terminal joined to each loaded line's own yard blocks (matched by number within that line only).</summary>
    private static List<TerritoryTerminal> BuildSharedYard(
        IEnumerable<TerritoryOverviewLine> lines,
        IReadOnlyDictionary<TerritoryOverviewLine, IReadOnlyCollection<BlockViewModel>> blocksByLine,
        IReadOnlyDictionary<TerritoryOverviewLine, Dictionary<string, TerritoryBlockPlacement>> placementsByLine)
    {
        var blockIds = new List<string>();
        foreach (var line in lines)
        {
            foreach (int number in line.YardBlockNumbers)
            {
                var block = blocksByLine[line].FirstOrDefault(block => block.Number == number);
                if (block is not null && placementsByLine[line].ContainsKey(block.BlockId) && !blockIds.Contains(block.BlockId))
                {
                    blockIds.Add(block.BlockId);
                }
            }
        }

        // As on the single-line maps, a yard with nothing loaded next to it is not drawn.
        return blockIds.Count == 0
            ? []
            : [new TerritoryTerminal(CombinedTerritoryLayoutProvider.YardLabel, CombinedTerritoryLayoutProvider.YardPosition, blockIds)];
    }
}
