namespace CTC.Wpf.ViewModels;

/// <summary>
/// What the Territory Overview panel draws. A presentation choice only: it never changes the operating
/// line (<see cref="MainWindowViewModel.SelectedLine"/>), which keeps scoping every operational panel.
/// </summary>
public enum TerritoryDisplayMode
{
    /// <summary>The interactive schematic of the line chosen in the Current Line selector (the default).</summary>
    SelectedLine = 0,

    /// <summary>A read-only schematic of the Red and Green Lines together, with their shared visual yard.</summary>
    RedGreenOverview,
}
