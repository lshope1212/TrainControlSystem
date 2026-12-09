namespace TrainControlSystem.Launcher.Wpf.Services;

/// <summary>
/// A top-level window belonging to a module process, as seen when choosing that module's main window.
/// <paramref name="NormalBounds"/> is the window's restored (not minimized or maximized) rectangle.
/// </summary>
public readonly record struct WindowCandidate(IntPtr Handle, PixelRect NormalBounds);

/// <summary>
/// A window's saved placement (restored rectangle and minimized / maximized state), opaque to callers. Captured
/// before Presentation Mode first moves a window and put back when it exits.
/// </summary>
public sealed class SavedPlacement
{
    public SavedPlacement(object state) => State = state;

    internal object State { get; }
}

/// <summary>
/// The operating-system window operations Presentation Mode needs. The module windows live in other processes,
/// so these work on window handles; nothing here starts, stops or talks to a module.
/// </summary>
public interface IModuleWindowManager
{
    /// <summary>The display Presentation Mode should use: the one showing the Launcher's window.</summary>
    PresentationArea GetPresentationArea();

    /// <summary>The main window of the given process, or <see cref="IntPtr.Zero"/> if it has none yet.</summary>
    IntPtr FindMainWindow(int processId);

    /// <summary>True while the handle still names a live window.</summary>
    bool IsWindow(IntPtr window);

    /// <summary>The window's current placement, or null if the window is gone.</summary>
    SavedPlacement? CapturePlacement(IntPtr window);

    /// <summary>Puts a window back where <see cref="CapturePlacement"/> found it, without activating it.</summary>
    void RestorePlacement(IntPtr window, SavedPlacement placement);

    /// <summary>
    /// Restores the window if minimized or maximized, moves its visible frame onto <paramref name="visibleBounds"/>
    /// (the window's own minimum size still applies) and brings it, or the dialog it is showing, to the front.
    /// Returns false if the window no longer exists.
    /// </summary>
    bool ShowAt(IntPtr window, PixelRect visibleBounds);

    /// <summary>Brings a window to the front without moving it. Returns false if it no longer exists.</summary>
    bool Activate(IntPtr window);

    /// <summary>Places the navigation bar, always on top, at the given bounds.</summary>
    void PositionBar(IntPtr barWindow, PixelRect bounds);
}
