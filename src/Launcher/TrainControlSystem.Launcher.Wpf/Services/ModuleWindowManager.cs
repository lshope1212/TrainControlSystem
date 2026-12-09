using System.ComponentModel;
using System.Runtime.InteropServices;

namespace TrainControlSystem.Launcher.Wpf.Services;

/// <summary>
/// Win32 implementation of <see cref="IModuleWindowManager"/>. The modules are separate processes, so their
/// windows are found by process id (<c>EnumWindows</c>) and moved with the standard window APIs
/// (<c>ShowWindow</c>, <c>SetWindowPos</c>, <c>SetForegroundWindow</c>). No window is reparented or embedded.
/// </summary>
/// <remarks>
/// <para>
/// <b>DPI.</b> The Launcher and modules are system-DPI-aware WPF apps. Every call here runs with the thread
/// temporarily switched to per-monitor-v2 awareness, so all coordinates are physical pixels on every display,
/// whatever its scale, and the bar and module windows line up exactly on a projector with a different scale.
/// </para>
/// <para>
/// <b>Foreground rules.</b> Windows lets the foreground process hand the foreground to another window. The
/// Launcher is the foreground process whenever the presenter clicks the navigation bar, so a plain
/// <c>SetForegroundWindow</c> works and no focus-stealing workarounds are needed. Handles are looked up
/// afresh on every click, so a restarted module is found by its new window, and a stale handle is never used.
/// </para>
/// </remarks>
public sealed class ModuleWindowManager : IModuleWindowManager
{
    private readonly Func<IntPtr> _anchorWindow;

    /// <param name="anchorWindow">
    /// The Launcher's own window: Presentation Mode uses the display that window is on.
    /// </param>
    public ModuleWindowManager(Func<IntPtr> anchorWindow)
    {
        _anchorWindow = anchorWindow ?? throw new ArgumentNullException(nameof(anchorWindow));
    }

    public PresentationArea GetPresentationArea()
    {
        using var dpiScope = DpiScope.PerMonitor();

        var monitor = Native.MonitorFromWindow(_anchorWindow(), Native.MONITOR_DEFAULTTONEAREST);
        var info = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        if (monitor == IntPtr.Zero || !Native.GetMonitorInfo(monitor, ref info))
        {
            // No monitor information (should not happen): fall back to the primary 1920x1080 target.
            return new PresentationArea(new PixelRect(0, 0, 1920, 1040), 1.0);
        }

        var scale = Native.GetDpiForMonitor(monitor, Native.MDT_EFFECTIVE_DPI, out var dpiX, out _) == 0 && dpiX > 0
            ? dpiX / 96.0
            : 1.0;

        return new PresentationArea(info.rcWork.ToPixelRect(), scale);
    }

    public IntPtr FindMainWindow(int processId)
    {
        using var dpiScope = DpiScope.PerMonitor();

        var candidates = new List<WindowCandidate>();
        Native.EnumWindows((window, _) =>
        {
            if (Native.GetWindowThreadProcessId(window, out var owner) != 0 && owner == processId &&
                Native.IsWindowVisible(window) &&
                Native.GetWindow(window, Native.GW_OWNER) == IntPtr.Zero &&
                (Native.GetWindowLongPtr(window, Native.GWL_EXSTYLE).ToInt64() & Native.WS_EX_TOOLWINDOW) == 0)
            {
                var placement = Native.WINDOWPLACEMENT.Create();
                var bounds = Native.GetWindowPlacement(window, ref placement)
                    ? placement.rcNormalPosition.ToPixelRect()
                    : default;
                candidates.Add(new WindowCandidate(window, bounds));
            }

            return true;
        }, IntPtr.Zero);

        return SelectMainWindow(candidates);
    }

    /// <summary>
    /// Picks a module's main window from its visible, unowned top-level windows: the largest one. Dialogs are
    /// owned by their window and so are never candidates; this also skips any small unowned popup.
    /// </summary>
    public static IntPtr SelectMainWindow(IEnumerable<WindowCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        var best = IntPtr.Zero;
        long bestArea = -1;
        foreach (var candidate in candidates)
        {
            if (candidate.Handle != IntPtr.Zero && candidate.NormalBounds.Area > bestArea)
            {
                best = candidate.Handle;
                bestArea = candidate.NormalBounds.Area;
            }
        }

        return best;
    }

    public bool IsWindow(IntPtr window) => window != IntPtr.Zero && Native.IsWindow(window);

    public SavedPlacement? CapturePlacement(IntPtr window)
    {
        using var dpiScope = DpiScope.PerMonitor();

        var placement = Native.WINDOWPLACEMENT.Create();
        return IsWindow(window) && Native.GetWindowPlacement(window, ref placement)
            ? new SavedPlacement(placement)
            : null;
    }

    public void RestorePlacement(IntPtr window, SavedPlacement placement)
    {
        if (!IsWindow(window) || Native.IsHungAppWindow(window) || placement.State is not Native.WINDOWPLACEMENT saved)
        {
            return;
        }

        using var dpiScope = DpiScope.PerMonitor();

        // Put the window back without activating it where Windows allows (a maximized window is always shown
        // active), so leaving Presentation Mode does not shuffle focus between the modules.
        saved.showCmd = saved.showCmd switch
        {
            Native.SW_SHOWMINIMIZED => Native.SW_SHOWMINNOACTIVE,
            Native.SW_SHOWMAXIMIZED => Native.SW_SHOWMAXIMIZED,
            _ => Native.SW_SHOWNOACTIVATE
        };
        saved.length = Marshal.SizeOf<Native.WINDOWPLACEMENT>();
        Native.SetWindowPlacement(window, ref saved);
    }

    public bool ShowAt(IntPtr window, PixelRect visibleBounds)
    {
        // A module whose UI thread is not responding would block these cross-process calls: leave it alone.
        if (!IsWindow(window) || Native.IsHungAppWindow(window))
        {
            return false;
        }

        using var dpiScope = DpiScope.PerMonitor();

        if (Native.IsIconic(window) || Native.IsZoomed(window))
        {
            Native.ShowWindow(window, Native.SW_RESTORE);
        }

        var target = KeepOffNeighbouringDisplays(
            PresentationLayout.WindowRectFor(visibleBounds, GetFrameInsets(window)), visibleBounds);

        // Twice: if the move crosses onto a display with another scale, the module rescales itself on arrival,
        // and the second call settles it at the intended size. The module's own minimum size still applies.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            Native.SetWindowPos(window, Native.HWND_TOP, target.Left, target.Top, target.Width, target.Height,
                Native.SWP_SHOWWINDOW | Native.SWP_NOOWNERZORDER);
        }

        return Activate(window);
    }

    public bool Activate(IntPtr window)
    {
        if (!IsWindow(window))
        {
            return false;
        }

        // If the module is showing a dialog (its main window disabled), activate the dialog, as the taskbar does.
        var popup = Native.GetLastActivePopup(window);
        var target = popup != IntPtr.Zero && Native.IsWindowVisible(popup) ? popup : window;
        Native.SetForegroundWindow(target);
        return true;
    }

    public void PositionBar(IntPtr barWindow, PixelRect bounds)
    {
        if (!IsWindow(barWindow))
        {
            return;
        }

        using var dpiScope = DpiScope.PerMonitor();

        Native.SetWindowPos(barWindow, Native.HWND_TOPMOST, bounds.Left, bounds.Top, bounds.Width, bounds.Height,
            Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
    }

    /// <summary>
    /// Clamps the window rectangle on any side where another display lies just beyond the target display, so the
    /// invisible frame border never reaches onto it (see <see cref="PresentationLayout.KeepOffNeighbouringDisplays"/>).
    /// </summary>
    private static PixelRect KeepOffNeighbouringDisplays(PixelRect windowRect, PixelRect visibleBounds)
    {
        var bounds = new Native.RECT
        {
            Left = visibleBounds.Left, Top = visibleBounds.Top, Right = visibleBounds.Right, Bottom = visibleBounds.Bottom
        };
        var monitor = Native.MonitorFromRect(ref bounds, Native.MONITOR_DEFAULTTONEAREST);
        var info = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        if (monitor == IntPtr.Zero || !Native.GetMonitorInfo(monitor, ref info))
        {
            return windowRect;
        }

        var display = info.rcMonitor.ToPixelRect();

        // True if any display other than this one overlaps the strip of the window rectangle beyond this edge.
        bool HasNeighbour(int left, int top, int right, int bottom)
        {
            if (right <= left || bottom <= top)
            {
                return false;
            }

            var strip = new Native.RECT { Left = left, Top = top, Right = right, Bottom = bottom };
            var other = Native.MonitorFromRect(ref strip, Native.MONITOR_DEFAULTTONULL);
            return other != IntPtr.Zero && other != monitor;
        }

        return PresentationLayout.KeepOffNeighbouringDisplays(windowRect, display,
            left: HasNeighbour(windowRect.Left, windowRect.Top, display.Left, windowRect.Bottom),
            top: HasNeighbour(windowRect.Left, windowRect.Top, windowRect.Right, display.Top),
            right: HasNeighbour(display.Right, windowRect.Top, windowRect.Right, windowRect.Bottom),
            bottom: HasNeighbour(windowRect.Left, display.Bottom, windowRect.Right, windowRect.Bottom));
    }

    private static FrameInsets GetFrameInsets(IntPtr window)
    {
        if (!Native.GetWindowRect(window, out var windowRect) ||
            Native.DwmGetWindowAttribute(window, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out var frame,
                Marshal.SizeOf<Native.RECT>()) != 0)
        {
            return FrameInsets.None;
        }

        return PresentationLayout.InsetsBetween(windowRect.ToPixelRect(), frame.ToPixelRect());
    }

    /// <summary>Switches the calling thread to per-monitor-v2 DPI awareness until disposed.</summary>
    private readonly struct DpiScope : IDisposable
    {
        private readonly IntPtr _previous;

        private DpiScope(IntPtr previous) => _previous = previous;

        public static DpiScope PerMonitor()
        {
            try
            {
                return new DpiScope(Native.SetThreadDpiAwarenessContext(Native.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2));
            }
            catch (Exception ex) when (ex is EntryPointNotFoundException or Win32Exception)
            {
                return default; // Older Windows: coordinates stay in the process's own DPI space.
            }
        }

        public void Dispose()
        {
            if (_previous != IntPtr.Zero)
            {
                Native.SetThreadDpiAwarenessContext(_previous);
            }
        }
    }

    private static class Native
    {
        public const int MONITOR_DEFAULTTONULL = 0;
        public const int MONITOR_DEFAULTTONEAREST = 2;
        public const int MDT_EFFECTIVE_DPI = 0;
        public const uint GW_OWNER = 4;
        public const int GWL_EXSTYLE = -20;
        public const long WS_EX_TOOLWINDOW = 0x80;
        public const int SW_SHOWNORMAL = 1;
        public const int SW_SHOWMINIMIZED = 2;
        public const int SW_SHOWMAXIMIZED = 3;
        public const int SW_SHOWNOACTIVATE = 4;
        public const int SW_SHOWMINNOACTIVE = 7;
        public const int SW_RESTORE = 9;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_SHOWWINDOW = 0x0040;
        public const uint SWP_NOOWNERZORDER = 0x0200;
        public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        public static readonly IntPtr HWND_TOP = IntPtr.Zero;
        public static readonly IntPtr HWND_TOPMOST = new(-1);
        public static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new(-4);

        public delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left, Top, Right, Bottom;

            public readonly PixelRect ToPixelRect() => new(Left, Top, Right, Bottom);
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X, Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct WINDOWPLACEMENT
        {
            public int length;
            public int flags;
            public int showCmd;
            public POINT ptMinPosition;
            public POINT ptMaxPosition;
            public RECT rcNormalPosition;

            public static WINDOWPLACEMENT Create() => new() { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public int dwFlags;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindow(IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsIconic(IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsZoomed(IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsHungAppWindow(IntPtr window);

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindow(IntPtr window, uint command);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        public static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

        [DllImport("user32.dll")]
        public static extern IntPtr GetLastActivePopup(IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShowWindow(IntPtr window, int command);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetForegroundWindow(IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetWindowRect(IntPtr window, out RECT rect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetWindowPlacement(IntPtr window, ref WINDOWPLACEMENT placement);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetWindowPlacement(IntPtr window, ref WINDOWPLACEMENT placement);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromWindow(IntPtr window, int flags);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromRect(ref RECT rect, int flags);

        [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

        [DllImport("user32.dll")]
        public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

        [DllImport("shcore.dll")]
        public static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out RECT value, int size);
    }
}
