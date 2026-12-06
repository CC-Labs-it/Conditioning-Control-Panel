namespace ConditioningControlPanel.Services;

/// <summary>
/// Pure position rule for a per-window bubble's frame move. The legacy renderer used to set
/// <c>Window.Left</c> then <c>Window.Top</c> every frame: two SetWindowPos calls, and each one makes
/// the layered window's HwndTarget block on a render-thread round trip (DUCE SyncFlush). Under a
/// heavy load that was about 80 % of the UI thread. The bubble now moves with ONE native
/// SetWindowPos per frame, in physical pixels, and only when the rounded pixel spot changed.
/// WPF still learns the new spot from WM_MOVE, so <c>Window.Left/Top</c> stay true for any reader.
/// </summary>
internal static class BubbleWindowMove
{
    /// <summary>Sentinel for "never moved yet": the first frame always moves.</summary>
    public const int Unset = int.MinValue;

    /// <summary>DIP spot (laid out as physical / <paramref name="dpiScale"/>) back to physical px,
    /// the same rounding the bubble's screen pin uses. Negative desktops round the same way.</summary>
    public static (int X, int Y) ToPx(double leftDip, double topDip, double dpiScale)
    {
        if (!(dpiScale > 0) || double.IsNaN(dpiScale) || double.IsInfinity(dpiScale)) dpiScale = 1.0;
        return ((int)System.Math.Round(leftDip * dpiScale), (int)System.Math.Round(topDip * dpiScale));
    }

    /// <summary>True when the window has to move this frame.</summary>
    public static bool Changed(int x, int y, int lastX, int lastY) => x != lastX || y != lastY;
}
