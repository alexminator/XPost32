using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;

namespace XPost32Monitor.Utils;

/// <summary>
/// Fits a window into the work area of the monitor it sits on. The XAML sizes are
/// device-independent pixels, and a size that reads well on a 1080p desk (1080x800,
/// or the 980x760 image viewer) is wider and taller than a 1366x768 laptop at 125 %
/// scaling: the window ran past the taskbar and its title bar - the only close
/// button - ended up off screen. The test is always against the monitor's own work
/// area, because a per-monitor-DPI app can move between screens with different
/// scaling without being restarted.
/// </summary>
public static class WindowSizing
{
    /// <summary>
    /// Gap kept on every side of the work area, so the frame and its shadow stay
    /// reachable and the window does not sit flush against the screen or the taskbar.
    /// </summary>
    private const double Margin = 24;

    /// <summary>
    /// Hooks the window so it shrinks on open and again when the set of monitors or
    /// their resolution changes. <paramref name="fillHeight"/> is for the main window
    /// only: on the first open its height uses the work area less one gap per edge, so
    /// a 1080p screen is not left with empty space below the log. Later screen changes
    /// only shrink, so a height the user picked survives. Dialogs keep their XAML height
    /// as a preference.
    /// </summary>
    public static void FitToScreen(Window window, bool fillHeight = false)
    {
        // The window is already visible here, so a size change can leave the frame
        // (and its title bar) outside the work area; Fit re-clamps the position.
        window.Opened += (_, _) => Fit(window, grow: fillHeight);
        window.Screens.Changed += (_, _) => Fit(window, grow: false);
    }

    private static void Fit(Window window, bool grow)
    {
        Screen? screen = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary;
        if (screen is null)
        {
            return;
        }

        double scaling = screen.Scaling > 0 ? screen.Scaling : 1.0;
        PixelRect work = screen.WorkingArea;

        // WorkingArea is in physical pixels (it already excludes the taskbar); the
        // layout is in DIPs, so the two only meet after dividing by the scaling.
        // The margin is taken twice so the result keeps one gap on each side.
        double availableWidth = Math.Max(320, work.Width / scaling - 2 * Margin);
        double availableHeight = Math.Max(240, work.Height / scaling - 2 * Margin);

        // A minimum larger than the screen would pin the window past its edges.
        if (window.MinWidth > availableWidth)
        {
            window.MinWidth = availableWidth;
        }

        if (window.MinHeight > availableHeight)
        {
            window.MinHeight = availableHeight;
        }

        // Maximized/fullscreen already fills the work area; resizing there would only
        // fight the window manager. The position is left to the OS as well.
        if (window.WindowState != WindowState.Normal)
        {
            return;
        }

        double currentWidth = window.Bounds.Width > 0 ? window.Bounds.Width : window.Width;
        double currentHeight = window.Bounds.Height > 0 ? window.Bounds.Height : window.Height;

        double targetWidth = Math.Min(currentWidth, availableWidth);
        double targetHeight = grow ? availableHeight : Math.Min(currentHeight, availableHeight);

        if (Math.Abs(targetWidth - currentWidth) > 0.5)
        {
            window.Width = targetWidth;
        }

        if (Math.Abs(targetHeight - currentHeight) > 0.5)
        {
            window.Height = targetHeight;
        }

        KeepInsideWorkArea(window, screen, scaling, targetWidth, targetHeight);
    }

    /// <summary>
    /// CenterOwner/CenterScreen position a dialog with its <em>old</em> size; shrinking
    /// it afterwards (the image viewer opened at 980x760 on a 768-row screen) left the
    /// frame above the work area and the close button unreachable. Position is in
    /// physical pixels like WorkingArea, so the target size is scaled before comparing.
    /// </summary>
    private static void KeepInsideWorkArea(
        Window window,
        Screen screen,
        double scaling,
        double width,
        double height)
    {
        Thickness decoration = window.WindowDecorationMargin;

        double frameWidth = (width + decoration.Left + decoration.Right) * scaling;
        double frameHeight = (height + decoration.Top + decoration.Bottom) * scaling;

        PixelRect work = screen.WorkingArea;
        PixelPoint position = window.Position;

        // Extra top inset: whether Position means the frame or the client corner varies
        // between backends, and only the frame contains the title bar. Pushing down by
        // the decoration height is harmless in the other interpretation.
        int minX = work.X;
        int minY = work.Y + (int)Math.Round(decoration.Top * scaling);
        int maxX = Math.Max(minX, work.X + work.Width - (int)Math.Round(frameWidth));
        int maxY = Math.Max(minY, work.Y + work.Height - (int)Math.Round(frameHeight));

        int x = Math.Clamp(position.X, minX, maxX);
        int y = Math.Clamp(position.Y, minY, maxY);

        if (x != position.X || y != position.Y)
        {
            window.Position = new PixelPoint(x, y);
        }
    }
}
