namespace TrainControlSystem.Launcher.Wpf.Services;

/// <summary>A rectangle in physical screen pixels (the units Win32 window APIs use).</summary>
public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;

    public int Height => Bottom - Top;

    public long Area => (long)Math.Max(0, Width) * Math.Max(0, Height);

    public static PixelRect FromSize(int left, int top, int width, int height) =>
        new(left, top, left + width, top + height);
}

/// <summary>
/// The display Presentation Mode uses: its work area (the screen minus the taskbar) in physical pixels and its
/// display scale (1.0 at 100 %, 1.5 at 150 %).
/// </summary>
public readonly record struct PresentationArea(PixelRect WorkArea, double Scale);

/// <summary>
/// The space a window's frame takes outside the visible edges Windows draws: on Windows 10/11 a normal window's
/// rectangle includes invisible resize borders, so positioning by the raw rectangle leaves a visible gap.
/// </summary>
public readonly record struct FrameInsets(int Left, int Top, int Right, int Bottom)
{
    public static FrameInsets None => default;
}

/// <summary>
/// Pure layout arithmetic for Presentation Mode: where the navigation bar goes and where a module window goes
/// beneath it. Kept free of Win32 so it can be unit tested.
/// </summary>
public static class PresentationLayout
{
    /// <summary>Height of the navigation bar in device-independent units (scaled by the display scale).</summary>
    public const double BarHeightDip = 46;

    /// <summary>The bar's height in physical pixels on a display with the given scale.</summary>
    public static int BarHeightPixels(double scale) =>
        (int)Math.Round(BarHeightDip * (scale > 0 ? scale : 1.0), MidpointRounding.AwayFromZero);

    /// <summary>The bar spans the full width of the work area, at its top.</summary>
    public static PixelRect BarBounds(PresentationArea area)
    {
        var work = area.WorkArea;
        var height = Math.Min(BarHeightPixels(area.Scale), Math.Max(0, work.Height));
        return new PixelRect(work.Left, work.Top, work.Right, work.Top + height);
    }

    /// <summary>
    /// The visible bounds a module window should occupy: the rest of the work area beneath the bar.
    /// </summary>
    public static PixelRect ModuleBounds(PresentationArea area)
    {
        var work = area.WorkArea;
        var bar = BarBounds(area);
        return new PixelRect(work.Left, bar.Bottom, work.Right, Math.Max(bar.Bottom, work.Bottom));
    }

    /// <summary>
    /// The window rectangle to pass to SetWindowPos so the window's <em>visible</em> frame lands on
    /// <paramref name="visibleBounds"/>: grown by the invisible frame borders on each side.
    /// </summary>
    public static PixelRect WindowRectFor(PixelRect visibleBounds, FrameInsets insets) =>
        new(visibleBounds.Left - insets.Left,
            visibleBounds.Top - insets.Top,
            visibleBounds.Right + insets.Right,
            visibleBounds.Bottom + insets.Bottom);

    /// <summary>
    /// Keeps a window rectangle from crossing onto a neighbouring display. Growing it by the invisible frame
    /// pushes it a few pixels past the display's edge; where another display sits on that side (for example a
    /// laptop screen beside the projector), Windows would treat the window as spanning two displays and rescale
    /// it between their DPIs. On those sides the rectangle is clamped to the display, at the cost of the few
    /// invisible-border pixels; on sides with nothing beyond, it may extend past the edge as maximized windows do.
    /// </summary>
    public static PixelRect KeepOffNeighbouringDisplays(
        PixelRect windowRect, PixelRect display, bool left, bool top, bool right, bool bottom) =>
        new(left ? Math.Max(windowRect.Left, display.Left) : windowRect.Left,
            top ? Math.Max(windowRect.Top, display.Top) : windowRect.Top,
            right ? Math.Min(windowRect.Right, display.Right) : windowRect.Right,
            bottom ? Math.Min(windowRect.Bottom, display.Bottom) : windowRect.Bottom);

    /// <summary>
    /// Insets between a window's full rectangle and its visible (DWM extended frame) bounds. Negative values,
    /// which only an unusual frame would produce, are treated as zero.
    /// </summary>
    public static FrameInsets InsetsBetween(PixelRect windowRect, PixelRect visibleBounds) =>
        new(Math.Max(0, visibleBounds.Left - windowRect.Left),
            Math.Max(0, visibleBounds.Top - windowRect.Top),
            Math.Max(0, windowRect.Right - visibleBounds.Right),
            Math.Max(0, windowRect.Bottom - visibleBounds.Bottom));
}
