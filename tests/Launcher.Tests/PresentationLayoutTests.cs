using System.IO;
using System.Text.RegularExpressions;
using TrainControlSystem.Launcher.Wpf.Services;

namespace Launcher.Tests;

[TestClass]
public sealed class PresentationLayoutTests
{
    [TestMethod]
    public void At1920x1080And100Percent_BarIsAThinStripAtTheTop_AndModulesGetTheRest()
    {
        // 1920x1080 with the Windows 11 taskbar (48 px) at the bottom.
        var area = new PresentationArea(new PixelRect(0, 0, 1920, 1032), 1.0);

        var bar = PresentationLayout.BarBounds(area);
        var module = PresentationLayout.ModuleBounds(area);

        Assert.AreEqual(new PixelRect(0, 0, 1920, 46), bar);
        Assert.AreEqual(new PixelRect(0, 46, 1920, 1032), module);
        Assert.AreEqual(bar.Bottom, module.Top, "The module window starts exactly where the bar ends.");
    }

    [TestMethod]
    public void BarHeight_ScalesWithTheDisplay()
    {
        Assert.AreEqual(46, PresentationLayout.BarHeightPixels(1.0));
        Assert.AreEqual(58, PresentationLayout.BarHeightPixels(1.25));
        Assert.AreEqual(69, PresentationLayout.BarHeightPixels(1.5));
        Assert.AreEqual(46, PresentationLayout.BarHeightPixels(0), "An unknown scale is treated as 100 %.");
    }

    [TestMethod]
    public void OnASecondDisplay_TheBarAndModulesUseThatDisplaysCoordinates()
    {
        // A projector to the right of the laptop, and one to the left (negative coordinates), at 150 %.
        foreach (var work in new[] { new PixelRect(1920, 0, 3840, 1032), new PixelRect(-1920, -120, 0, 912) })
        {
            var area = new PresentationArea(work, 1.5);

            var bar = PresentationLayout.BarBounds(area);
            var module = PresentationLayout.ModuleBounds(area);

            Assert.AreEqual(new PixelRect(work.Left, work.Top, work.Right, work.Top + 69), bar);
            Assert.AreEqual(new PixelRect(work.Left, work.Top + 69, work.Right, work.Bottom), module);
        }
    }

    [TestMethod]
    public void OnATinyWorkArea_TheBarNeverExceedsIt_AndModuleBoundsAreNeverInverted()
    {
        var area = new PresentationArea(new PixelRect(0, 0, 800, 30), 1.0);

        Assert.AreEqual(new PixelRect(0, 0, 800, 30), PresentationLayout.BarBounds(area));
        Assert.AreEqual(0, PresentationLayout.ModuleBounds(area).Height);
    }

    [TestMethod]
    public void WindowRect_IsGrownByTheInvisibleFrameSoTheVisibleEdgesLandOnTheTarget()
    {
        var visible = new PixelRect(0, 46, 1920, 1032);
        var insets = new FrameInsets(7, 0, 7, 7);

        Assert.AreEqual(new PixelRect(-7, 46, 1927, 1039), PresentationLayout.WindowRectFor(visible, insets));
        Assert.AreEqual(visible, PresentationLayout.WindowRectFor(visible, FrameInsets.None));
    }

    [TestMethod]
    public void WindowRect_NeverReachesOntoANeighbouringDisplay_ButMayPassAnEdgeWithNothingBeyond()
    {
        // Laptop screen to the left of a 2560x1440 projector: only the left edge has a neighbour.
        var display = new PixelRect(0, 0, 2560, 1440);
        var window = new PixelRect(-7, 46, 2567, 1399);

        Assert.AreEqual(new PixelRect(0, 46, 2567, 1399),
            PresentationLayout.KeepOffNeighbouringDisplays(window, display, left: true, top: false, right: false, bottom: false));
        Assert.AreEqual(window,
            PresentationLayout.KeepOffNeighbouringDisplays(window, display, left: false, top: false, right: false, bottom: false));
        Assert.AreEqual(new PixelRect(0, 46, 2560, 1399),
            PresentationLayout.KeepOffNeighbouringDisplays(window, display, left: true, top: true, right: true, bottom: true),
            "A side already inside the display is left alone.");
    }

    [TestMethod]
    public void FrameInsets_AreTheDifferenceBetweenWindowRectAndVisibleFrame_NeverNegative()
    {
        var window = new PixelRect(93, 40, 1007, 747);
        var visible = new PixelRect(100, 40, 1000, 740);

        Assert.AreEqual(new FrameInsets(7, 0, 7, 7), PresentationLayout.InsetsBetween(window, visible));
        Assert.AreEqual(FrameInsets.None, PresentationLayout.InsetsBetween(visible, window));
    }

    /// <summary>
    /// The primary presentation target: every production module window's minimum size (read from its XAML,
    /// unchanged by Presentation Mode) fits beneath the bar on a 1920x1080 display at 100 %.
    /// </summary>
    [TestMethod]
    public void EveryModulesMinimumSize_FitsBeneathTheBar_At1920x1080()
    {
        var module = PresentationLayout.ModuleBounds(new PresentationArea(new PixelRect(0, 0, 1920, 1032), 1.0));

        foreach (var (name, minWidth, minHeight) in ModuleMinimumSizes())
        {
            Assert.IsLessThanOrEqualTo(module.Width, minWidth, $"{name} MinWidth {minWidth} exceeds {module.Width}.");
            Assert.IsLessThanOrEqualTo(module.Height, minHeight, $"{name} MinHeight {minHeight} exceeds {module.Height}.");
        }
    }

    private static IEnumerable<(string Name, double MinWidth, double MinHeight)> ModuleMinimumSizes()
    {
        var root = RepositoryRoot();
        string[] windows =
        [
            "src/CTC/CTC.Wpf/MainWindow.xaml",
            "src/TrackController/TrackController.Wpf/MainWindow.xaml",
            "src/TrackModel/TrackModel.Wpf/MainWindow.xaml",
            "src/TrainModel/TrainModel.Wpf/MainWindow.xaml",
            "src/TrainController/TrainController.Wpf/MainWindow.xaml"
        ];

        foreach (var relative in windows)
        {
            // The <Window ...> start tag only, so MinWidth on controls inside it is not picked up.
            var xaml = File.ReadAllText(Path.Combine(root, relative));
            var tag = xaml[..xaml.IndexOf('>', xaml.IndexOf("<Window", StringComparison.Ordinal))];
            yield return (relative, Attribute(tag, "MinWidth"), Attribute(tag, "MinHeight"));
        }
    }

    private static double Attribute(string tag, string name)
    {
        var match = Regex.Match(tag, $@"\b{name}=""(\d+(?:\.\d+)?)""");
        return match.Success ? double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "TrainControlSystem.sln")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Repository root not found.");
    }
}

[TestClass]
public sealed class MainWindowSelectionTests
{
    [TestMethod]
    public void TheLargestVisibleUnownedWindowIsTheModulesMainWindow()
    {
        var main = new WindowCandidate(new IntPtr(10), PixelRect.FromSize(0, 0, 1600, 960));
        var popup = new WindowCandidate(new IntPtr(20), PixelRect.FromSize(100, 100, 300, 200));

        Assert.AreEqual(new IntPtr(10), ModuleWindowManager.SelectMainWindow([popup, main]));
        Assert.AreEqual(new IntPtr(10), ModuleWindowManager.SelectMainWindow([main, popup]));
    }

    [TestMethod]
    public void NoWindowsYet_MeansNoMainWindow()
    {
        Assert.AreEqual(IntPtr.Zero, ModuleWindowManager.SelectMainWindow([]));
        Assert.AreEqual(IntPtr.Zero, ModuleWindowManager.SelectMainWindow(
            [new WindowCandidate(IntPtr.Zero, PixelRect.FromSize(0, 0, 100, 100))]));
    }

    [TestMethod]
    public void AWindowWithUnknownBounds_IsStillFoundWhenItIsTheOnlyOne()
    {
        Assert.AreEqual(new IntPtr(5), ModuleWindowManager.SelectMainWindow([new WindowCandidate(new IntPtr(5), default)]));
    }
}
