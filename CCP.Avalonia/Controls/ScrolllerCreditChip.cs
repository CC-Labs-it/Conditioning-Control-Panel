using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services.Safety;

namespace ConditioningControlPanel.Avalonia.Controls;

// WPF Controls/ScrolllerCreditMark.cs:79: one independent click-through credit for all holders, in the primary
// screen's work area bottom-right corner (12 px in, 10 px up), sized to its text; it fades out (~200 ms, Gentle
// visuals lengthen it) once nobody holds it.
internal static class ScrolllerCreditChip
{
    private static readonly HashSet<object> Holders = new(ReferenceEqualityComparer.Instance);
    private static Window? _window;
    private static ScrolllerCreditBadge? _badge;
    private static int _fadeGeneration;
    internal static int HolderCount => Holders.Count;

    /// <summary>Test seam: the chip window while it is up (fading out included).</summary>
    internal static Window? CurrentWindow => _window;

    /// <summary>WPF Place (ScrolllerCreditMark.cs:166-174): <paramref name="workArea"/>'s bottom-right corner, 12 px
    /// from the right and 10 px from the bottom, at the content's own size (90x20 before it has one).</summary>
    internal static PixelRect Place(PixelRect workArea, Size content, double scaling)
    {
        var dip = content.Width > 0 && content.Height > 0 ? content : new Size(90, 20);
        int w = (int)Math.Ceiling(dip.Width * scaling), h = (int)Math.Ceiling(dip.Height * scaling);
        return new PixelRect(workArea.Right - w - (int)Math.Round(12 * scaling),
            workArea.Bottom - h - (int)Math.Round(10 * scaling), w, h);
    }

    /// <param name="stage">The holder's screen; used only when the primary screen cannot be read (X11 without a
    /// RandR primary), as WPF always uses the primary work area (SystemParameters.WorkArea).</param>
    internal static bool Hold(object owner, PixelRect stage)
    {
        if (Holders.Contains(owner)) return true;
        if (_window != null)
        {
            // Re-held while fading out: fade back in and keep the window.
            if (_badge is { Shown: false } fading) { _fadeGeneration++; fading.SetShown(true); }
        }
        else
        {
            var badge = new ScrolllerCreditBadge();
            var w = new Window
            {
                SystemDecorations = WindowDecorations.None,
                TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent },
                Background = Brushes.Transparent,
                ShowInTaskbar = false, ShowActivated = false, Focusable = false,
                IsHitTestVisible = false, CanResize = false, Topmost = true,
                Content = badge
            };
            var primary = w.Screens.Primary;
            var scaling = primary?.Scaling is > 0 and var s ? s : 1.0;
            badge.IsVisible = true;   // still at opacity 0; measured so the window fits its text
            badge.Measure(Size.Infinity);
            var bounds = Place(primary?.WorkingArea ?? stage, badge.DesiredSize, scaling);
            w.Position = bounds.Position;
            w.Width = bounds.Width / scaling;
            w.Height = bounds.Height / scaling;
            try
            {
                var safe = X11Overlay.SetClickThrough(w, true) & X11Overlay.SetOverrideRedirect(w, bounds);
                if (!safe && !ChaosFlashOverlay.SkipPlatformChecksForTests) { w.Close(); return false; }
                w.Show();
                X11Overlay.SetOverrideRedirect(w, bounds);
                X11Overlay.Raise(w);
                badge.SetShown(true);
                _window = w;
                _badge = badge;
            }
            catch (Exception ex) { Serilog.Log.Debug("Scrolller credit: {Error}", ex.Message); w.Close(); return false; }
        }
        Holders.Add(owner);
        return true;
    }

    /// <summary>Panic (PanicSurfaces "scrolller-credit"): every holder is dropped and the window closes now, with no
    /// fade. A surface that releases later finds nothing to release.</summary>
    internal static void CloseForPanic()
    {
        Holders.Clear();
        _fadeGeneration++;
        var w = _window;
        _window = null;
        _badge = null;
        try { w?.Close(); }
        catch (Exception ex) { Serilog.Log.Debug("Scrolller credit close: {Error}", ex.Message); }
    }

    internal static void Release(object owner)
    {
        if (!Holders.Remove(owner) || Holders.Count != 0) return;
        if (_window is not { } w) return;
        // WPF Release: the badge fades out (SetShown(false)); the window goes once the fade has run.
        _badge?.SetShown(false);
        var generation = ++_fadeGeneration;
        DispatcherTimer.RunOnce(() =>
        {
            if (generation != _fadeGeneration || Holders.Count != 0 || !ReferenceEquals(_window, w)) return;
            _window = null;
            _badge = null;
            w.Close();
        }, TimeSpan.FromMilliseconds(GentleVisuals.FadeMs(ScrolllerCreditBadge.FadeMs)));
    }
}
