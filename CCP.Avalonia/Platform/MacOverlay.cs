using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;

namespace ConditioningControlPanel.Avalonia.Platform;

internal static class MacOverlay
{
    // #6886 exercised CanJoinAllSpaces, Stationary, IgnoresCycle and FullScreenAuxiliary.
    // Show and Topmost can replace this mask, especially on an owned window.
    internal const int Spaces = (1 << 0) | (1 << 4) | (1 << 6) | (1 << 8);
    private static readonly ConditionalWeakTable<Window, State> Windows = new();
    [DllImport("/usr/lib/libSystem.B.dylib")] private static extern int pthread_main_np();

    internal static bool Available => OperatingSystem.IsMacOSVersionAtLeast(15) &&
        RuntimeInformation.ProcessArchitecture == Architecture.Arm64 && pthread_main_np() != 0 &&
        Dispatcher.UIThread.CheckAccess() && MacOverlayNative.Loaded;

    internal static bool Supports(IPlatformHandle? handle) => handle != null && handle.Handle != 0 &&
        (string.Equals(handle.HandleDescriptor, "NSWindow", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(handle.HandleDescriptor, "NSView", StringComparison.OrdinalIgnoreCase));

    private static nint Resolve(TopLevel window) =>
        Available && window is Window { PlatformImpl: not null } ? MacOverlayNative.Resolve(window) : 0;

    // AppKit only offers a whole-window input switch. Keep a private copy because
    // callers reuse the stage union buffer between updates.
    internal sealed class Input
    {
        private PixelRect[] _rects = Array.Empty<PixelRect>();
        private int _count;
        private Func<int, int, bool>? _hit;
        internal bool Poll => _count != 0 || _hit != null;
        internal bool? Ignore { get; private set; }

        internal void Set(bool ignore)
        {
            _count = 0;
            _hit = null;
            Ignore = ignore;
        }

        internal void Region(PixelRect[] rects, int count, Func<int, int, bool>? hit)
        {
            Set(true);
            if ((uint)count > (uint)rects.Length) throw new ArgumentOutOfRangeException(nameof(count));
            if (_rects.Length < count) _rects = new PixelRect[count];
            Array.Copy(rects, _rects, count);
            _count = count;
            _hit = hit;
        }

        internal bool Through(PixelPoint? point)
        {
            if (!Poll) return Ignore ?? true;
            if (point is not { } p) return true;
            for (var i = 0; i < _count; i++)
            {
                var r = _rects[i];
                if (p.X >= r.X && p.Y >= r.Y && p.X < (long)r.X + r.Width && p.Y < (long)r.Y + r.Height)
                    return false;
            }
            return _hit?.Invoke(p.X, p.Y) != true;
        }
    }

    private sealed class State
    {
        private readonly Window _window;
        private DispatcherTimer? _timer;
        private bool _queued;
        internal readonly Input Mouse = new();
        internal bool? Pinned;
        internal double? Alpha;

        internal State(Window window)
        {
            _window = window;
            window.Opened += Opened;
            window.PropertyChanged += Changed;
            window.Closed += Closed;
        }

        private void Closed(object? sender, EventArgs e)
        {
            _timer?.Stop();
            _window.Opened -= Opened;
            _window.PropertyChanged -= Changed;
            _window.Closed -= Closed;
            Windows.Remove(_window);
        }

        private void Opened(object? sender, EventArgs e)
        {
            Restore();
            Schedule();
        }

        private void Changed(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Window.TopmostProperty)
            {
                if (Pinned.HasValue) Pinned = _window.Topmost;
                Schedule();
            }
            if (e.Property == Window.IsVisibleProperty)
            {
                if (_window.IsVisible) Schedule();
                else _timer?.Stop();
            }
        }

        private void Schedule()
        {
            if (_queued) return;
            _queued = true;
            Dispatcher.UIThread.Post(() =>
            {
                _queued = false;
                if (_window.IsVisible && Windows.TryGetValue(_window, out var current) && current == this)
                    Restore();
            }, DispatcherPriority.Loaded);
        }

        private void Restore()
        {
            var w = Resolve(_window);
            if (w == 0) return;
            bool ok = UpdateMouse(w);
            w = Resolve(_window);
            if (w == 0) return;
            if (Pinned is bool pinned) ok &= MacOverlayNative.Configure(w, pinned);
            if (Alpha is double alpha) MacOverlayNative.Opacity(w, alpha);
            if (!ok) Serilog.Log.Warning("Mac overlay window refused native settings");
        }

        internal bool UpdateMouse(nint w)
        {
            if (!Mouse.Poll || !_window.IsVisible)
            {
                _timer?.Stop();
                return Mouse.Ignore is not bool ignore || MacOverlayNative.Ignore(w, ignore);
            }
            if (_timer == null)
            {
                _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
                _timer.Tick += (_, _) =>
                {
                    var current = Resolve(_window);
                    if (current == 0 || !_window.IsVisible) _timer.Stop();
                    else Poll(current);
                };
            }
            if (!_timer.IsEnabled) _timer.Start();
            return Poll(w);
        }

        private bool Poll(nint w)
        {
            try
            {
                var point = MacPointer.Read(w, _window.ClientSize, _window.RenderScaling);
                bool through = Mouse.Through(point);
                // A custom hit test can close the window. Reacquire before messaging it.
                var current = Resolve(_window);
                return current != 0 && MacOverlayNative.Ignore(current, through);
            }
            catch (Exception ex)
            {
                // A failed hit test must not leave the whole stage eating mouse input.
                Mouse.Set(true);
                _timer?.Stop();
                var current = Resolve(_window);
                if (current != 0) MacOverlayNative.Ignore(current, true);
                Serilog.Log.Warning("Mac overlay hit test failed ({Type})", ex.GetType().Name);
                return false;
            }
        }
    }

    private static State Track(TopLevel window) => Windows.GetValue((Window)window, static w => new State(w));

    internal static bool SetClickThrough(TopLevel window, bool through)
    {
        var w = Resolve(window);
        if (w == 0) return false;
        var state = Track(window);
        state.Mouse.Set(through);
        return state.UpdateMouse(w);
    }

    internal static bool SetInputRects(TopLevel window, PixelRect[] rects, int count, Func<int, int, bool>? hit = null)
    {
        var w = Resolve(window);
        if (w == 0) return false;
        var state = Track(window);
        if ((uint)count > (uint)rects.Length)
        {
            SetClickThrough(window, true);
            return false;
        }
        state.Mouse.Region(rects, count, hit);
        return state.UpdateMouse(w);
    }

    internal static void SetPassive(TopLevel window)
    {
        if (Resolve(window) == 0) return;
        var overlay = (Window)window;
        overlay.ShowActivated = false;
        overlay.Focusable = false;
    }

    internal static bool Passive(TopLevel window)
    {
        var w = Resolve(window);
        return w != 0 && MacOverlayNative.Passive(w);
    }

    internal static bool Configure(TopLevel window, bool passive, bool pinned)
    {
        var w = Resolve(window);
        if (w == 0) return false;
        if (passive) SetPassive(window);
        Track(window).Pinned = pinned;
        return MacOverlayNative.Configure(w, pinned);
    }

    internal static bool SetOpacity(TopLevel window, double alpha)
    {
        var w = Resolve(window);
        if (w == 0 || !double.IsFinite(alpha)) return false;
        Track(window).Alpha = alpha;
        MacOverlayNative.Opacity(w, alpha);
        return true;
    }

    internal static bool Stack(TopLevel window, bool raise)
    {
        var w = Resolve(window);
        if (w == 0 || (raise && !window.IsVisible)) return false;
        if (Windows.TryGetValue((Window)window, out var state) && state.Pinned.HasValue)
        {
            state.Pinned = raise;
            if (!MacOverlayNative.Configure(w, raise)) return false;
        }
        else if (!MacOverlayNative.Stack(w, raise)) return false;
        if (raise) MacOverlayNative.Raise(w);
        return true;
    }

    internal static bool Restack(TopLevel window, TopLevel sibling, bool above)
    {
        var w = Resolve(window);
        var other = Resolve(sibling);
        return w != 0 && other != 0 && window.IsVisible && sibling.IsVisible &&
            MacOverlayNative.Restack(w, other, above);
    }
}
