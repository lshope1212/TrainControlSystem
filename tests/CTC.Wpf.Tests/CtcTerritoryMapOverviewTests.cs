using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using CTC.Core.Models;
using CTC.Core.Tracking;
using CTC.TestUI.Wpf.SampleData;
using CTC.Wpf.Controls;
using CTC.Wpf.ViewModels;
using TrainControl.Contracts.Enums;

namespace CTC.Wpf.Tests;

/// <summary>Non-visual behaviour of the territory map in its read-only Red + Green overview mode (no pixel testing).</summary>
[TestClass]
public class CtcTerritoryMapOverviewTests
{
    /// <summary>The CTC block state behind each adapter this test created, to simulate live status reports.</summary>
    private readonly Dictionary<BlockViewModel, CtcBlockState> _states = [];

    private ObservableCollection<BlockViewModel> CourseBlocks(params string[] lineIds)
    {
        var blocks = new ObservableCollection<BlockViewModel>();
        foreach (var line in SampleTrackLayout.Create().Lines.Where(line => lineIds.Contains(line.LineId)))
        {
            foreach (var definition in line.Blocks)
            {
                var state = new CtcBlockState
                {
                    BlockId = definition.BlockId,
                    BlockNumber = definition.BlockNumber,
                    Section = definition.Section,
                    StationName = definition.StationName ?? string.Empty,
                    HasSwitch = definition.HasSwitch,
                    HasSignal = definition.HasSignal,
                    HasCrossing = definition.HasCrossing,
                };
                foreach (var id in definition.ConnectedBlockIds)
                {
                    state.ConnectedBlockIds.Add(id);
                }

                var block = new BlockViewModel(state, line.LineId);
                _states[block] = state;
                blocks.Add(block);
            }
        }

        return blocks;
    }

    private static CtcTerritoryMap Overview(ObservableCollection<BlockViewModel> blocks, IEnumerable<TerritoryTrainMarker>? markers = null)
    {
        var map = new CtcTerritoryMap
        {
            DisplayMode = TerritoryDisplayMode.RedGreenOverview,
            IsBlockSelectionEnabled = false,
            Blocks = blocks,
            TrainMarkers = markers is null ? null : new ObservableCollection<TerritoryTrainMarker>(markers),
            Zoom = 1,
        };
        map.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        map.Arrange(new Rect(map.DesiredSize));
        return map;
    }

    /// <summary>A live status change as CTC applies it: the state changes, then the adapter refreshes.</summary>
    private void SetBlockStatus(BlockViewModel block, Action<CtcBlockState> change)
    {
        change(_states[block]);
        block.Refresh();
    }

    private static string ToolTipText(object toolTip) =>
        string.Join("\n", ((StackPanel)toolTip).Children.OfType<TextBlock>().Select(text => text.Text));

    [STATestMethod]
    public void Overview_DrawsBothLines_InOneSchematic()
    {
        var map = Overview(CourseBlocks("BLUE", "RED", "GREEN"));

        Assert.HasCount(226, map.CurrentLayout.Placements);
        Assert.HasCount(1, map.CurrentLayout.Terminals);
        Assert.IsNotNull(map.CurrentOverviewLayout);
        Assert.HasCount(2, map.CurrentOverviewLayout.LineLabels);
    }

    [STATestMethod]
    public void SelectedLineMode_StillSelectsTheClickedBlock()
    {
        var blocks = CourseBlocks("GREEN");
        var map = new CtcTerritoryMap { Blocks = blocks, LineId = "GREEN", Zoom = 1 };
        map.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        map.Arrange(new Rect(map.DesiredSize));
        var target = blocks.Single(block => block.BlockId == "GREEN-K65");

        Assert.IsTrue(map.CanSelectBlocks);
        Assert.IsTrue(map.SelectBlockAt(map.CurrentLayout.Placements["GREEN-K65"].Midpoint));
        Assert.AreSame(target, map.SelectedBlock, "Clicking a block on the selected-line map selects it, as before.");
        Assert.IsNull(map.CurrentOverviewLayout, "A single-line map has no overview geometry.");
    }

    [STATestMethod]
    public void OverviewClicks_NeverChangeTheOperationalSelection()
    {
        var blocks = CourseBlocks("RED", "GREEN");
        var map = Overview(blocks);
        var operational = blocks.Single(block => block.BlockId == "GREEN-A2");
        map.SelectedBlock = operational;

        Assert.IsFalse(map.CanSelectBlocks);
        var target = map.CurrentLayout.Placements["RED-H27"].Midpoint;
        Assert.IsNotNull(map.HitTestBlock(target), "Precondition: the point is on a block's track (hover finds it).");

        Assert.IsFalse(map.SelectBlockAt(target));
        Assert.AreSame(operational, map.SelectedBlock, "A click on the overview leaves the selection alone.");

        // Even with selection nominally enabled, the overview mode itself is read-only.
        map.IsBlockSelectionEnabled = true;
        Assert.IsFalse(map.CanSelectBlocks);
        Assert.IsFalse(map.SelectBlockAt(target));
        Assert.AreSame(operational, map.SelectedBlock);
    }

    [STATestMethod]
    public void ZoomScrollAndFit_RemainAvailableInTheOverview()
    {
        var map = Overview(CourseBlocks("RED", "GREEN"));
        var viewer = new ScrollViewer
        {
            Width = 600,
            Height = 400,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = map,
        };
        viewer.Measure(new Size(600, 400));
        viewer.Arrange(new Rect(0, 0, 600, 400));

        Assert.IsTrue(map.IsEnabled && map.IsHitTestVisible, "The map is not disabled wholesale.");
        Assert.IsTrue(CtcTerritoryMap.ZoomInCommand.CanExecute(null, map));
        Assert.IsTrue(CtcTerritoryMap.ZoomOutCommand.CanExecute(null, map));
        Assert.IsTrue(CtcTerritoryMap.FitCommand.CanExecute(null, map));

        double before = map.Zoom;
        CtcTerritoryMap.ZoomInCommand.Execute(null, map);
        Assert.IsGreaterThan(before, map.Zoom);

        CtcTerritoryMap.FitCommand.Execute(null, map);
        viewer.UpdateLayout();
        Assert.IsLessThan(1.0, map.Zoom, "Fit shrinks the large combined schematic into the viewport.");
        Assert.IsLessThanOrEqualTo(600.0, map.DesiredSize.Width + 1);

        for (int i = 0; i < 3; i++)
        {
            CtcTerritoryMap.ZoomInCommand.Execute(null, map);
        }

        viewer.UpdateLayout();
        Assert.IsGreaterThan(viewer.ViewportWidth, viewer.ExtentWidth, "Zoomed in, the overview scrolls.");
        viewer.ScrollToHorizontalOffset(100);
        viewer.UpdateLayout();
        Assert.IsGreaterThan(0.0, viewer.HorizontalOffset);
    }

    [STATestMethod]
    public void HoverTooltips_IdentifyTheLineAndBlockUnambiguously()
    {
        var blocks = CourseBlocks("RED", "GREEN");
        var markers = new[] { new TerritoryTrainMarker("001", "GREEN", "GREEN-C9", TrainTrackingState.Tracking) };
        var map = Overview(blocks, markers);
        var red = blocks.Single(block => block.BlockId == "RED-C9");
        var green = blocks.Single(block => block.BlockId == "GREEN-C9");

        Assert.AreSame(red, map.HitTestBlock(map.CurrentLayout.Placements["RED-C9"].Midpoint), "Hover finds the Red block.");

        string redTip = ToolTipText(map.BuildToolTip(red));
        string greenTip = ToolTipText(map.BuildToolTip(green));

        StringAssert.StartsWith(redTip, "Red Line · Block C9");
        StringAssert.Contains(redTip, "Line: Red Line");
        StringAssert.Contains(redTip, "Block ID: RED-C9");
        StringAssert.StartsWith(greenTip, "Green Line · Block C9 — Edgebrook");
        StringAssert.Contains(greenTip, "Station: Edgebrook");
        StringAssert.Contains(greenTip, "Train: Train 001 (tracking)");
        Assert.IsFalse(redTip.Contains("Train:"), "No train is claimed for the Red block.");
        StringAssert.Contains(greenTip, "Read-only overview");
    }

    [STATestMethod]
    public void Tooltips_ShowEquipmentAndMaintenance_WithoutChangingState()
    {
        var blocks = CourseBlocks("RED", "GREEN");
        var map = Overview(blocks);
        var block = blocks.First(b => b.LineId == "RED" && b.HasSwitch);
        SetBlockStatus(block, state =>
        {
            state.Switch = SwitchPosition.Reverse;
            state.RequestedMaintenanceState = MaintenanceState.Closed;
        });
        var selected = map.SelectedBlock;

        string tip = ToolTipText(map.BuildToolTip(block));

        StringAssert.Contains(tip, "Switch: Reverse");
        StringAssert.Contains(tip, "awaiting Track Controller", "A pending closure is shown as pending, not closed.");
        Assert.AreSame(selected, map.SelectedBlock);
        Assert.AreEqual(MaintenanceState.Open, block.MaintenanceState);
    }

    [STATestMethod]
    public void LiveStatusChanges_Redraw_WithoutRecomputingGeometry()
    {
        var blocks = CourseBlocks("RED", "GREEN");
        var markers = new ObservableCollection<TerritoryTrainMarker>();
        var map = Overview(blocks);
        map.TrainMarkers = markers;
        var layout = map.CurrentLayout;
        int computations = map.LayoutComputationCount;

        foreach (var block in blocks.Take(40))
        {
            SetBlockStatus(block, state => state.Occupancy = OccupancyState.Occupied);
        }

        SetBlockStatus(blocks.Single(b => b.BlockId == "GREEN-K65"), state => state.ConfirmedMaintenanceState = MaintenanceState.Closed);
        markers.Add(new TerritoryTrainMarker("001", "GREEN", "GREEN-K65", TrainTrackingState.Tracking));
        markers.Clear();

        Assert.AreSame(layout, map.CurrentLayout, "Status and marker updates keep the cached geometry.");
        Assert.AreEqual(computations, map.LayoutComputationCount);

        blocks.RemoveAt(0);
        Assert.AreNotSame(layout, map.CurrentLayout, "A topology change recomputes it.");
        Assert.AreEqual(computations + 1, map.LayoutComputationCount);
    }

    [STATestMethod]
    public void MaintenanceAndOccupancy_KeepTheirMeaning()
    {
        var blocks = CourseBlocks("RED", "GREEN");
        var map = Overview(blocks);
        var closed = blocks.Single(b => b.BlockId == "RED-H27");
        SetBlockStatus(closed, state =>
        {
            state.Occupancy = OccupancyState.Clear;
            state.ConfirmedMaintenanceState = MaintenanceState.Closed;
            state.RequestedMaintenanceState = MaintenanceState.Closed;
        });

        string tip = ToolTipText(map.BuildToolTip(closed));

        StringAssert.Contains(tip, "Occupancy: Clear", "A closure is not drawn or described as occupancy.");
        StringAssert.Contains(tip, "Maintenance: Closed");
        Assert.IsFalse(closed.IsMaintenanceRequestPending);
        Assert.AreEqual(OccupancyState.Clear, closed.OccupancyState);
    }

    [STATestMethod]
    public void TrainMarkers_RespectTrackingConfidence_AndNeverLabelAnonymousOccupancy()
    {
        var blocks = CourseBlocks("RED", "GREEN");
        SetBlockStatus(blocks.Single(b => b.BlockId == "RED-H27"), state => state.Occupancy = OccupancyState.Occupied);
        var markers = new[]
        {
            new TerritoryTrainMarker("001", "GREEN", "GREEN-K65", TrainTrackingState.Tracking),
            new TerritoryTrainMarker("003", "RED", "RED-H30", TrainTrackingState.Uncertain),
            new TerritoryTrainMarker("005", "GREEN", "GREEN-A2", TrainTrackingState.Lost),
        };
        var map = Overview(blocks, markers);

        Assert.IsEmpty(map.MarkersAt("RED-H27"), "Occupied without a CTC-tracked train: no train is shown.");
        Assert.AreEqual("001", map.MarkersAt("GREEN-K65").Single().Label);
        Assert.AreEqual("003 · last supported", map.MarkersAt("RED-H30").Single().Label);
        Assert.AreEqual("005 · last known", map.MarkersAt("GREEN-A2").Single().Label);
        StringAssert.Contains(ToolTipText(map.BuildToolTip(blocks.Single(b => b.BlockId == "RED-H30"))), "last supported location");
    }

    [STATestMethod]
    public void EmptyOverview_HasNoGeometry_AndItsOwnMessage()
    {
        var map = Overview(CourseBlocks("BLUE"));
        map.EmptyMessage = "Neither the Red nor the Green Line is loaded.";

        Assert.IsEmpty(map.CurrentLayout.Placements);
        Assert.AreEqual("Neither the Red nor the Green Line is loaded.", map.EmptyMessage);
    }

    [STATestMethod]
    public void RepeatedModeAndCollectionChanges_DoNotDuplicateBlockSubscriptions()
    {
        var blocks = CourseBlocks("RED", "GREEN");
        var map = Overview(blocks);
        var block = blocks[0];
        var field = typeof(ViewModelBase).GetField(nameof(ViewModelBase.PropertyChanged), BindingFlags.Instance | BindingFlags.NonPublic)!;
        int Handlers() => (field.GetValue(block) as Delegate)?.GetInvocationList().Length ?? 0;
        int initial = Handlers();

        for (int i = 0; i < 20; i++)
        {
            map.DisplayMode = TerritoryDisplayMode.SelectedLine;
            map.DisplayMode = TerritoryDisplayMode.RedGreenOverview;
            map.Blocks = null;
            map.Blocks = blocks;
        }

        Assert.AreEqual(initial, Handlers());

        map.Blocks = null;
        Assert.AreEqual(initial - 1, Handlers(), "Replacing the collection detaches from its blocks.");
    }
}
