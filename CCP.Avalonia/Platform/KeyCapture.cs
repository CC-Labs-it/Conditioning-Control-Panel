using System;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Windows;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// The two capture branches of WPF OnGlobalKeyPressed (MainWindow.xaml.cs:928-964): after Settings ▸ Devices
/// "Panic key" or "Pause key" is clicked, the NEXT key down the global listener sees, in any app, becomes the
/// binding. WPF takes it from its WH_KEYBOARD_LL hook; here the Windows hook (<see cref="Win32PanicKey"/>) and
/// the X11 listener (<see cref="X11PanicKey"/>, XInput2 raw keys: while any X11 client has focus) offer every
/// key down, and the window's own KeyDown offers it too, so the capture still completes where no global listener
/// is up. One press is offered by up to two routes: the first takes it, and the other route's copy of the same
/// key inside <see cref="CopyWindow"/> is recognised and dropped, so it never feeds a second waiting capture.
/// <para>As WPF: Lockdown refuses every offer and the capture keeps waiting (:932-937 return before both
/// branches); the panic capture is served before the pause capture (:929, :949); the binding is written on the
/// UI thread (WPF's BeginInvoke).</para>
/// </summary>
internal static class KeyCapture
{
    internal enum Kind { Panic, Pause }
    internal enum Route { Window, Listener }

    /// <summary>How long another route's copy of a taken press is recognised as that press.</summary>
    internal static readonly TimeSpan CopyWindow = TimeSpan.FromMilliseconds(300);

    private static readonly object Gate = new();
    private static Action<string>? _panic, _pause;
    private static string? _lastName;
    private static Route _lastRoute;
    private static long _lastAt;

    /// <summary>Test seam: milliseconds on a monotonic clock.</summary>
    internal static Func<long> Clock = () => Environment.TickCount64;

    /// <summary>A global listener can hear the next key outside this app's windows. Test seam.</summary>
    internal static Func<bool> GlobalListenerLive = () => Win32PanicKey.IsListening || X11PanicKey.IsListening;

    /// <summary>Is a capture of <paramref name="kind"/> waiting for its key?</summary>
    internal static bool IsArmed(Kind kind) { lock (Gate) return (kind == Kind.Panic ? _panic : _pause) != null; }

    /// <summary>Is any capture waiting (the listener threads ask before they name a key)?</summary>
    internal static bool AnyArmed { get { lock (Gate) return _panic != null || _pause != null; } }

    /// <summary>Waits for the next key; <paramref name="onKey"/> runs once on the UI thread with its name.</summary>
    internal static void Arm(Kind kind, Action<string> onKey)
    {
        lock (Gate)
        {
            if (kind == Kind.Panic) _panic = onKey; else _pause = onKey;
        }
    }

    /// <summary>Stops waiting (the capture was cancelled or its page closed). Only the capture that armed it.</summary>
    internal static void Disarm(Kind kind, Action<string> onKey)
    {
        lock (Gate)
        {
            if (kind == Kind.Panic) { if (ReferenceEquals(_panic, onKey)) _panic = null; }
            else if (ReferenceEquals(_pause, onKey)) _pause = null;
        }
    }

    /// <summary>
    /// One key down named <paramref name="name"/> (the stored form, WPF <c>Key.ToString()</c>). True when a
    /// capture took it or it was the other route's copy of a press a capture just took: the caller treats the
    /// press as the capture's. The window route runs the capture at once (it is on the UI thread already); the
    /// listener route posts it. Under Lockdown nothing is taken and every capture keeps waiting.
    /// </summary>
    internal static bool Offer(string? name, Route route)
    {
        if (string.IsNullOrEmpty(name) || MainShellWindow.LockdownActive) return false;
        Action<string>? take;
        lock (Gate)
        {
            var now = Clock();
            if (route != _lastRoute && SameKey(name, _lastName) && now - _lastAt < (long)CopyWindow.TotalMilliseconds) return true;
            take = _panic ?? _pause;
            if (take == null) return false;
            if (_panic != null) _panic = null; else _pause = null;
            (_lastName, _lastRoute, _lastAt) = (name, route, now);
        }
        if (route == Route.Window && Dispatcher.UIThread.CheckAccess()) take(name);
        else Dispatcher.UIThread.Post(() => take(name));
        return true;
    }

    // The window names a key by Avalonia's Key, the listeners by the canonical Windows name ("Enter" and "Return"
    // are one key): compare by virtual key where both names have one.
    private static bool SameKey(string a, string? b)
    {
        if (b == null) return false;
        var vk = ConditioningControlPanel.Input.VirtualKeys.Of(a);
        return vk != 0 ? vk == ConditioningControlPanel.Input.VirtualKeys.Of(b) : string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Test seam: forget every capture and the last taken press.</summary>
    internal static void ResetForTest()
    {
        lock (Gate) { _panic = _pause = null; _lastName = null; _lastAt = 0; }
    }
}
