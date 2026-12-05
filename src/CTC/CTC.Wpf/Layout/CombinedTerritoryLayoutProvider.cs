using System.Windows;

namespace CTC.Wpf.Layout;

/// <summary>
/// One line of the Red + Green overview: its schematic in the overview's shared coordinate system,
/// where its name label goes, and which of its blocks the shared yard is drawn joined to.
/// </summary>
/// <param name="LineId">The line's ID (<c>CtcLineState.LineId</c>), e.g. "RED".</param>
/// <param name="DisplayName">Label drawn on the overview, e.g. "RED LINE".</param>
/// <param name="Schematic">Section paths, already placed in the overview's coordinate system.</param>
/// <param name="LabelPosition">Centre of the line's name label, in overview layout units.</param>
/// <param name="YardBlockNumbers">Block numbers (of THIS line) joined to the shared yard; visual only.</param>
public sealed record TerritoryOverviewLine(
    string LineId,
    string DisplayName,
    TerritoryLineSchematic Schematic,
    Point LabelPosition,
    IReadOnlyList<int> YardBlockNumbers);

/// <summary>
/// Geometry of the CTC's read-only Red + Green overview (presentation only, CTC-specific: the Track
/// Controller's linked layout files are not touched).
/// </summary>
/// <remarks>
/// <para>
/// The Red and Green schematics in <see cref="TerritoryLayoutProvider"/> were traced from the same combined
/// course drawing (Track Layout &amp; Vehicle Data vF5) at the same scale (3 x 2), which is why their yard
/// terminals sit almost on top of each other. The single-line map normalizes each line to its own origin,
/// so those normalized layouts cannot be overlaid; the overview instead starts from the schematics' shared
/// reference coordinates, moves the Red Line slightly (see <see cref="RedReferenceOffset"/>) so its
/// crossings with the Green Line fall on plain blocks, and draws one yard to the right where both lines'
/// yard leads meet. The lines still cross visually (Red H over Green I and W, the Red S side track over
/// Green I) as on the course drawing; those are not connections, and the map draws them bridged.
/// </para>
/// <para>
/// The yard's block associations are reused from the single-line schematics (Red 9; Green 57 and 63), so
/// the overview never disagrees with the single-line maps. The yard is not a block and joins nothing.
/// </para>
/// </remarks>
public static class CombinedTerritoryLayoutProvider
{
    public const string RedLineId = "RED";
    public const string GreenLineId = "GREEN";
    public const string YardLabel = "YARD";

    /// <summary>Red Line offset from the shared reference coordinates, in reference-drawing units.</summary>
    /// <remarks>
    /// Unshifted, the Red H section crosses the Green W section exactly at Inglewood (W132), whose name
    /// then overlaps Steel Plaza (Red H35), and the Red side track below Green I nearly touches W.
    /// 42 units left moves the W crossing onto plain W blocks (W136/W137); 6 units up centres that side
    /// track between Green I and W. The shape of each section is unchanged.
    /// </remarks>
    private static readonly Vector RedReferenceOffset = new Vector(-42, -6);

    /// <summary>Where the single shared yard is drawn, in overview layout units.</summary>
    public static Point YardPosition { get; } = new Point(1425, 455);

    public static TerritoryOverviewLine Red { get; } = new TerritoryOverviewLine(
        RedLineId,
        "RED LINE",
        Translate(TerritoryLayoutProvider.Red, RedReferenceOffset),
        new Point(1445, 200),
        YardBlocksOf(TerritoryLayoutProvider.Red));

    public static TerritoryOverviewLine Green { get; } = new TerritoryOverviewLine(
        GreenLineId,
        "GREEN LINE",
        TerritoryLayoutProvider.Green,
        new Point(140, 40),
        YardBlocksOf(TerritoryLayoutProvider.Green));

    /// <summary>The overview's lines, in drawing order (the inner Red Line is drawn over the outer Green Line).</summary>
    public static IReadOnlyList<TerritoryOverviewLine> Lines { get; } = [Green, Red];

    /// <summary>
    /// The overview line a CTC line ID belongs to (matched as the single-line map matches it, so "RED",
    /// "red" or "Red Line" all match); null for any other line, e.g. Blue, which the overview never shows.
    /// </summary>
    public static TerritoryOverviewLine? Find(string? lineId) => TerritoryLayoutProvider.Find(lineId)?.Key switch
    {
        RedLineId => Red,
        GreenLineId => Green,
        _ => null,
    };

    /// <summary>True when blocks of <paramref name="lineId"/> belong on the overview.</summary>
    public static bool IsOverviewLine(string? lineId) => Find(lineId) is not null;

    private static IReadOnlyList<int> YardBlocksOf(TerritoryLineSchematic schematic) =>
        schematic.Terminals.Where(terminal => terminal.Label == YardLabel).SelectMany(terminal => terminal.BlockNumbers).Distinct().ToList();

    /// <summary>The schematic moved by <paramref name="offset"/> reference units (its own yard is dropped: the overview has one shared yard).</summary>
    private static TerritoryLineSchematic Translate(TerritoryLineSchematic schematic, Vector offset) => schematic with
    {
        Sections = schematic.Sections
            .Select(section => section with { Points = section.Points.Select(point => point + offset).ToList() })
            .ToList(),
        Terminals = [],
    };
}
