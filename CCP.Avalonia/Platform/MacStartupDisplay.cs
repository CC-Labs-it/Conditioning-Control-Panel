using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>One startup snapshot, using Avalonia coordinates throughout.</summary>
internal static class MacStartupDisplay
{
    private static bool Usable(PixelRect rect) =>
        rect.Width > 0 && rect.Height > 0 &&
        (long)rect.X + rect.Width <= int.MaxValue && (long)rect.Y + rect.Height <= int.MaxValue;

    // Keep the panel and splash on the primary. With no usable primary, a
    // currently active CCP window can break a tie between live screens.
    internal static int Pick(IReadOnlyList<PixelRect> bounds, int primary) =>
        Pick(bounds, primary, LocalKeyScreen);

    internal static int Pick(IReadOnlyList<PixelRect> bounds, int primary, Func<PixelRect?> keyScreen)
    {
        if (primary >= 0 && primary < bounds.Count && Usable(bounds[primary])) return primary;
        int first = -1, count = 0;
        for (int i = 0; i < bounds.Count; ++i)
        {
            if (!Usable(bounds[i])) continue;
            if (first < 0) first = i;
            ++count;
        }
        if (count < 2 || keyScreen() is not { } key || !Usable(key)) return first;

        // A stale or mirrored rectangle cannot identify a unique screen.
        int match = -1;
        for (int i = 0; i < bounds.Count; ++i)
        {
            if (bounds[i] != key) continue;
            if (match >= 0) return first;
            match = i;
        }
        return match >= 0 ? match : first;
    }

    private static PixelRect? LocalKeyScreen()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop
            || !Dispatcher.UIThread.CheckAccess()) return null;
        try
        {
            foreach (var window in desktop.Windows)
                if (window.IsVisible && window.IsActive)
                    return window.Screens.ScreenFromWindow(window)?.Bounds;
        }
        catch (Exception ex) { Serilog.Log.Debug("[Placement] Key screen unavailable ({Type})", ex.GetType().Name); }
        return null;
    }

    internal static PixelPoint? Center(PixelRect bounds, PixelRect work, double width, double height, double scale)
    {
        if (!Usable(bounds) || !Usable(work) || !double.IsFinite(scale) || scale <= 0) return null;
        var w = Math.Round(width * scale);
        var h = Math.Round(height * scale);
        if (!(w >= 1 && w <= int.MaxValue && h >= 1 && h <= int.MaxValue)) return null;

        // A work area from a previous arrangement can extend past the screen.
        // Accept a clipped area only if it preserves as much of the window as
        // the original work area could show. Otherwise keep CenterScreen.
        int left = Math.Max(bounds.X, work.X), top = Math.Max(bounds.Y, work.Y);
        int right = Math.Min(bounds.Right, work.Right), bottom = Math.Min(bounds.Bottom, work.Bottom);
        if (right <= left || bottom <= top) return null;
        if (right - left < Math.Min(w, work.Width) || bottom - top < Math.Min(h, work.Height)) return null;
        var visible = new PixelRect(left, top, right - left, bottom - top);

        // Cap only the centring calculation. Keep an oversized splash's
        // top-left visible without changing its requested dimensions.
        return StartupPlacement.CenterIn(visible, Math.Min(width, visible.Width / scale),
            Math.Min(height, visible.Height / scale), scale);
    }

    internal static void Place(Window window)
    {
        var screens = window.Screens.All;
        var bounds = new PixelRect[screens.Count];
        var positions = new PixelPoint?[screens.Count];
        int primary = -1;
        for (int i = 0; i < screens.Count; ++i)
        {
            var screen = screens[i];
            var rect = screen.Bounds;
            positions[i] = Center(rect, screen.WorkingArea, window.Width, window.Height, screen.Scaling);
            if (positions[i] == null) continue;
            bounds[i] = rect;
            if (primary < 0 && screen.IsPrimary) primary = i;
        }
        int at = Pick(bounds, primary);
        if (at < 0 || positions[at] is not { } point) return;
        window.Position = point;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
    }
}
