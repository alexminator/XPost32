namespace XPost32Monitor.Utils;

/// <summary>
/// Decides whether the log should keep following new entries or stay put because the user
/// scrolled away. Ported from the original app.
/// </summary>
public sealed class AutoScrollTracker
{
    // Layout jitter (virtualization, resizes) must not toggle auto-scroll on and off.
    private const double BottomThreshold = 4;

    private double _lastOffsetY;

    public bool AutoScroll { get; private set; } = true;

    public void OnScrollChanged(double offsetY, double extentHeight, double viewportHeight)
    {
        if (offsetY < _lastOffsetY)
        {
            // Our own ScrollToEnd only ever moves forward, so a backward move is the user
            // dragging the scrollbar up.
            AutoScroll = false;
        }
        else if (offsetY >= extentHeight - viewportHeight - BottomThreshold)
        {
            AutoScroll = true;
        }

        _lastOffsetY = offsetY;
    }

    /// <summary>
    /// Back to following, as after the button or a cleared log. The last offset has to
    /// go too: the list it described is gone, and the next scroll event (0, or the top
    /// of a much shorter log) would otherwise read as the user scrolling up and switch
    /// auto-scroll straight back off.
    /// </summary>
    public void Reset()
    {
        AutoScroll = true;
        _lastOffsetY = 0;
    }
}
