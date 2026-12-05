using System.Windows;
using CTC.Core.Models;
using CTC.TestUI.Wpf.SampleData;
using CTC.Wpf.Layout;
using CTC.Wpf.ViewModels;

namespace CTC.Wpf.Tests;

/// <summary>Geometry of the read-only Red + Green overview (no WPF rendering).</summary>
[TestClass]
public class CombinedTerritoryLayoutTests
{
    /// <summary>The course fixture's blocks of the given lines, as the map receives them.</summary>
    private static List<BlockViewModel> CourseBlocks(params string[] lineIds)
    {
        var layout = SampleTrackLayout.Create();
        return layout.Lines
            .Where(line => lineIds.Length == 0 || lineIds.Contains(line.LineId))
            .SelectMany(line => line.Blocks.Select(definition =>
            {
                var state = new CtcBlockState
                {
                    BlockId = definition.BlockId,
                    BlockNumber = definition.BlockNumber,
                    Section = definition.Section,
                    LengthMeters = definition.LengthMeters,
                };
                foreach (var id in definition.ConnectedBlockIds)
                {
                    state.ConnectedBlockIds.Add(id);
                }

                return new BlockViewModel(state, line.LineId);
            }))
            .ToList();
    }

    private static BlockViewModel Block(string lineId, string blockId, int number, string section, params string[] connectedTo)
    {
        var state = new CtcBlockState { BlockId = blockId, BlockNumber = number, Section = section };
        foreach (var id in connectedTo)
        {
            state.ConnectedBlockIds.Add(id);
        }

        return new BlockViewModel(state, lineId);
    }

    private static HashSet<(string, string)> ConnectionSet(TerritoryLayout layout) =>
        layout.Connections.Select(c => (c.FromBlockId, c.ToBlockId)).ToHashSet();

    [TestMethod]
    public void CompleteCourseLayout_Places226UniqueRedAndGreenBlocks()
    {
        var blocks = CourseBlocks();

        var overview = CombinedTerritoryLayoutEngine.Compute(blocks);
        var placements = overview.Layout.Placements;

        Assert.HasCount(241, blocks, "Precondition: the fixture holds all three lines.");
        Assert.HasCount(226, placements);
        Assert.HasCount(226, placements.Keys.Distinct());
        Assert.IsFalse(overview.Layout.UsedFallback, "Every Red and Green section has overview geometry.");
        CollectionAssert.AreEquivalent(new[] { "GREEN", "RED" }, overview.LoadedLineIds.ToArray());
    }

    [TestMethod]
    public void EveryRedAndGreenBlockIsRepresented_AndBlueIsExcluded()
    {
        var blocks = CourseBlocks();

        var placements = CombinedTerritoryLayoutEngine.Compute(blocks).Layout.Placements;

        var red = blocks.Where(block => block.LineId == "RED").ToList();
        var green = blocks.Where(block => block.LineId == "GREEN").ToList();
        var blue = blocks.Where(block => block.LineId == "BLUE").ToList();
        Assert.HasCount(76, red);
        Assert.HasCount(150, green);
        Assert.HasCount(15, blue);
        Assert.IsTrue(red.All(block => placements.ContainsKey(block.BlockId)), "Every Red Line block is placed.");
        Assert.IsTrue(green.All(block => placements.ContainsKey(block.BlockId)), "Every Green Line block is placed.");
        Assert.IsFalse(blue.Any(block => placements.ContainsKey(block.BlockId)), "Blue Line blocks never appear on the overview.");
    }

    [TestMethod]
    public void RepeatedSectionLettersAndNumbers_AreDistinguishedByFullBlockId()
    {
        var overview = CombinedTerritoryLayoutEngine.Compute(CourseBlocks("RED", "GREEN"));
        var placements = overview.Layout.Placements;

        // Both lines have an A1, B5, C7 and C9: same section and number, different blocks in different places.
        foreach (var (red, green) in new[] { ("RED-C9", "GREEN-C9"), ("RED-A1", "GREEN-A1"), ("RED-B5", "GREEN-B5"), ("RED-C7", "GREEN-C7") })
        {
            Assert.IsTrue(placements.ContainsKey(red) && placements.ContainsKey(green), $"{red} and {green} are both placed.");
            Assert.IsGreaterThan(20.0, (placements[red].Midpoint - placements[green].Midpoint).Length, $"{red} and {green} are drawn apart.");
        }
    }

    [TestMethod]
    public void SyntheticLinesSharingSectionsAndNumbers_DoNotCollide()
    {
        // Two lines whose blocks have identical sections and numbers; only the full IDs differ.
        var blocks = new List<BlockViewModel>();
        foreach (var line in new[] { "RED", "GREEN" })
        {
            for (int n = 1; n <= 3; n++)
            {
                blocks.Add(Block(line, $"{line}-A{n}", n, "A", n > 1 ? $"{line}-A{n - 1}" : $"{line}-A2"));
            }
        }

        var placements = CombinedTerritoryLayoutEngine.Compute(blocks).Layout.Placements;

        Assert.HasCount(6, placements);
        foreach (int n in Enumerable.Range(1, 3))
        {
            Assert.AreNotEqual(placements[$"RED-A{n}"].Midpoint, placements[$"GREEN-A{n}"].Midpoint, $"A{n} of each line has its own spot.");
        }
    }

    [TestMethod]
    public void EachLineIsDrawnAsOnItsOwnMap_OnlyTranslated()
    {
        var blocks = CourseBlocks("RED", "GREEN");
        var overview = CombinedTerritoryLayoutEngine.Compute(blocks).Layout;

        foreach (var lineId in new[] { "RED", "GREEN" })
        {
            var single = TerritoryLayoutEngine.Compute(lineId, blocks.Where(block => block.LineId == lineId)).Placements;
            Vector? shift = null;
            foreach (var (blockId, placement) in single)
            {
                var combined = overview.Placements[blockId];
                Assert.HasCount(placement.Points.Count, combined.Points);
                for (int i = 0; i < placement.Points.Count; i++)
                {
                    var delta = combined.Points[i] - placement.Points[i];
                    shift ??= delta;
                    Assert.AreEqual(shift.Value.X, delta.X, 1e-6, $"{blockId} keeps its single-line shape.");
                    Assert.AreEqual(shift.Value.Y, delta.Y, 1e-6, $"{blockId} keeps its single-line shape.");
                }

                Assert.AreEqual(placement.LabelSide, combined.LabelSide);
                Assert.AreEqual(placement.BadgeSide, combined.BadgeSide);
            }
        }
    }

    [TestMethod]
    public void CompleteLayout_HasExactlyOneSharedYard_JoinedToTheEstablishedYardBlocks()
    {
        var blocks = CourseBlocks();
        var overview = CombinedTerritoryLayoutEngine.Compute(blocks).Layout;

        var yard = overview.Terminals.Single();
        Assert.AreEqual("YARD", yard.Label);
        CollectionAssert.AreEquivalent(new[] { "RED-C9", "GREEN-I57", "GREEN-K63" }, yard.BlockIds.ToArray());

        // The same associations as the single-line maps' own yards.
        var singleLineYardBlocks = new[] { "RED", "GREEN" }
            .SelectMany(lineId => TerritoryLayoutEngine.Compute(lineId, blocks.Where(block => block.LineId == lineId)).Terminals.Single().BlockIds);
        CollectionAssert.AreEquivalent(singleLineYardBlocks.ToArray(), yard.BlockIds.ToArray());

        // Visual only: the yard is neither a block placement nor an end of any connection.
        Assert.IsFalse(overview.Placements.ContainsKey("YARD"));
        Assert.IsFalse(overview.Connections.Any(c => c.FromBlockId == "YARD" || c.ToBlockId == "YARD"));
    }

    [TestMethod]
    public void EachLinesInternalConnections_ArePreserved()
    {
        var blocks = CourseBlocks("RED", "GREEN");
        var overview = ConnectionSet(CombinedTerritoryLayoutEngine.Compute(blocks).Layout);

        foreach (var lineId in new[] { "RED", "GREEN" })
        {
            var single = ConnectionSet(TerritoryLayoutEngine.Compute(lineId, blocks.Where(block => block.LineId == lineId)));
            Assert.IsNotEmpty(single);
            Assert.IsTrue(single.IsSubsetOf(overview), $"Every {lineId} connection is on the overview.");
        }

        int expected = new[] { "RED", "GREEN" }.Sum(lineId => TerritoryLayoutEngine.Compute(lineId, blocks.Where(block => block.LineId == lineId)).Connections.Count);
        Assert.HasCount(expected, overview, "And nothing else.");
    }

    [TestMethod]
    public void NoCrossLineConnections_AreIntroduced_EvenWhenDataPointsAcross()
    {
        var blocks = CourseBlocks("RED", "GREEN");
        var lineOf = blocks.ToDictionary(block => block.BlockId, block => block.LineId);

        // Even a (malformed) Red block naming a Green neighbour must not draw a link between the lines.
        blocks.Add(Block("RED", "RED-Z99", 99, "Z", "RED-A1", "GREEN-A1"));

        var overview = CombinedTerritoryLayoutEngine.Compute(blocks).Layout;
        lineOf["RED-Z99"] = "RED";

        Assert.IsTrue(overview.Connections.All(c => lineOf[c.FromBlockId] == lineOf[c.ToBlockId]), "Every connection stays within one line.");
        Assert.IsFalse(overview.Connections.Any(c => c.FromBlockId == "GREEN-A1" && c.ToBlockId == "RED-Z99" || c.FromBlockId == "RED-Z99" && c.ToBlockId == "GREEN-A1"));

        // Computing the overview leaves the blocks' own connectivity untouched.
        Assert.IsFalse(blocks.Where(block => block.LineId == "GREEN").Any(block => block.ConnectedBlockIds.Any(id => id.StartsWith("RED-"))));
    }

    [TestMethod]
    public void VisualCrossings_PairARedBlockOverAGreenBlock()
    {
        var overview = CombinedTerritoryLayoutEngine.Compute(CourseBlocks("RED", "GREEN"));

        // Red H over Green I and W, and the Red side track over Green I, as on the course drawing.
        Assert.IsGreaterThanOrEqualTo(3, overview.Crossings.Count);
        foreach (var crossing in overview.Crossings)
        {
            StringAssert.StartsWith(crossing.OverBlockId, "RED-");
            StringAssert.StartsWith(crossing.UnderBlockId, "GREEN-");
            Assert.IsTrue(overview.Layout.Bounds.Contains(crossing.Position));
        }

        Assert.IsTrue(overview.Crossings.Any(c => c.OverBlockId.StartsWith("RED-H") && c.UnderBlockId.StartsWith("GREEN-I")));
        Assert.IsTrue(overview.Crossings.Any(c => c.OverBlockId.StartsWith("RED-H") && c.UnderBlockId.StartsWith("GREEN-W")));
    }

    [TestMethod]
    public void AllGeometry_FallsWithinTheBounds()
    {
        var overview = CombinedTerritoryLayoutEngine.Compute(CourseBlocks());
        var bounds = overview.Layout.Bounds;

        Assert.IsTrue(bounds.Width > 0 && bounds.Height > 0 && double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height));
        Assert.AreEqual(0, bounds.X);
        Assert.AreEqual(0, bounds.Y);
        foreach (var placement in overview.Layout.Placements.Values)
        {
            foreach (var point in placement.Points.Append(placement.Midpoint))
            {
                Assert.IsTrue(bounds.Contains(point), $"{placement.BlockId} lies outside the bounds.");
            }
        }

        foreach (var terminal in overview.Layout.Terminals)
        {
            Assert.IsTrue(bounds.Contains(terminal.Position), "The yard lies inside the bounds.");
        }

        Assert.HasCount(2, overview.LineLabels);
        foreach (var label in overview.LineLabels)
        {
            Assert.IsTrue(bounds.Contains(label.Position), $"The {label.Text} label lies inside the bounds.");
        }
    }

    [TestMethod]
    public void OnlyRedLoaded_ShowsRed_WithTheYardJoinedToRedOnly()
    {
        var overview = CombinedTerritoryLayoutEngine.Compute(CourseBlocks("RED", "BLUE"));

        Assert.HasCount(76, overview.Layout.Placements);
        CollectionAssert.AreEqual(new[] { "RED" }, overview.LoadedLineIds.ToArray());
        CollectionAssert.AreEqual(new[] { "RED-C9" }, overview.Layout.Terminals.Single().BlockIds.ToArray());
        Assert.AreEqual("RED LINE", overview.LineLabels.Single().Text);
    }

    [TestMethod]
    public void OnlyGreenLoaded_ShowsGreen_WithTheYardJoinedToGreenOnly()
    {
        var overview = CombinedTerritoryLayoutEngine.Compute(CourseBlocks("GREEN"));

        Assert.HasCount(150, overview.Layout.Placements);
        CollectionAssert.AreEqual(new[] { "GREEN" }, overview.LoadedLineIds.ToArray());
        CollectionAssert.AreEquivalent(new[] { "GREEN-I57", "GREEN-K63" }, overview.Layout.Terminals.Single().BlockIds.ToArray());
        Assert.IsEmpty(overview.Crossings);
    }

    [TestMethod]
    public void NeitherLineLoaded_GivesAnEmptyOverview()
    {
        Assert.IsEmpty(CombinedTerritoryLayoutEngine.Compute(CourseBlocks("BLUE")).Layout.Placements);
        Assert.IsEmpty(CombinedTerritoryLayoutEngine.Compute([]).Layout.Placements);
        Assert.IsEmpty(CombinedTerritoryLayoutEngine.Compute(null).LoadedLineIds);
    }

    [TestMethod]
    public void IncompleteLayout_DrawsOnlyTheBlocksPresent()
    {
        // A partial Green Line without its yard exit and a Red Line with a section neither schematic knows.
        var blocks = CourseBlocks("RED", "GREEN").Where(block => block.BlockId != "GREEN-K63").ToList();
        blocks.Add(Block("RED", "RED-ZZ1", 201, "ZZ", "RED-ZZ2"));
        blocks.Add(Block("RED", "RED-ZZ2", 202, "ZZ", "RED-ZZ1"));

        var overview = CombinedTerritoryLayoutEngine.Compute(blocks).Layout;

        Assert.HasCount(blocks.Count, overview.Placements);
        Assert.IsFalse(overview.Placements.ContainsKey("GREEN-K63"), "A missing block is not drawn (never as clear track).");
        Assert.IsTrue(overview.UsedFallback);
        CollectionAssert.AreEquivalent(new[] { "RED-C9", "GREEN-I57" }, overview.Terminals.Single().BlockIds.ToArray());
        foreach (var placement in overview.Placements.Values)
        {
            Assert.IsTrue(placement.Points.All(overview.Bounds.Contains), $"{placement.BlockId} lies outside the bounds.");
        }
    }

    [TestMethod]
    public void Provider_MatchesOnlyTheRedAndGreenLines()
    {
        Assert.AreSame(CombinedTerritoryLayoutProvider.Red, CombinedTerritoryLayoutProvider.Find("RED"));
        Assert.AreSame(CombinedTerritoryLayoutProvider.Green, CombinedTerritoryLayoutProvider.Find("Green Line"));
        Assert.IsNull(CombinedTerritoryLayoutProvider.Find("BLUE"));
        Assert.IsNull(CombinedTerritoryLayoutProvider.Find(null));

        // The single-line schematics keep their own yards (the Track Controller shares those files).
        Assert.HasCount(1, TerritoryLayoutProvider.Red.Terminals);
        Assert.HasCount(1, TerritoryLayoutProvider.Green.Terminals);
        CollectionAssert.AreEqual(new[] { 9 }, CombinedTerritoryLayoutProvider.Red.YardBlockNumbers.ToArray());
        CollectionAssert.AreEqual(new[] { 57, 63 }, CombinedTerritoryLayoutProvider.Green.YardBlockNumbers.ToArray());
    }
}
