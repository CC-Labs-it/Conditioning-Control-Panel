using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>The desktop-wide input idle seconds the Core <see cref="ActivityIdleTracker"/> reads every 10 s
/// (WPF ActivityTracker.GetIdleSeconds). Windows: GetLastInputInfo, the call WPF makes. Linux X11: the
/// XScreenSaver extension's idle time. Native Wayland, where no client can read global input: the
/// compositor's ext-idle-notify-v1 (KDE, wlroots, Hyprland), armed at the tracker's own 180 s so the idle edge
/// lands where WPF's does; version 2's input-idle notification ignores idle inhibitors as GetLastInputInfo
/// does, a version 1 compositor honours them (a held inhibitor, such as a playing video, keeps the player
/// active). GNOME has no ext-idle-notify, so Mutter's org.gnome.Mutter.IdleMonitor GetIdletime is read off the
/// UI thread and the tick takes the last finished read. No reading counts as active, as WPF's failed call does.
/// Only an idle time is read: no key, text or pointer position.</summary>
internal static class ActivityIdleSource
{
    internal static readonly WaylandIdleNotify Notify = new(ActivityIdleTracker.IdleThresholdSeconds * 1000u);
    internal static Func<bool> IsWayland = () => OperatingSystem.IsLinux()
        && (string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")));
    internal static Func<Task<int?>> MutterReader = () => DesktopIdle.ReadWaylandAsync(DesktopIdle.ReadMutterMillisecondsAsync);
    private static int _last, _reading;

    internal static int? Read()
    {
        if (!IsWayland()) return DesktopIdle.FreshReader();
        Notify.Start();
        if (Notify.Live) return Notify.Seconds;
        if (Interlocked.Exchange(ref _reading, 1) == 0)
            Task.Run(MutterReader).ContinueWith(t =>
            {
                Volatile.Write(ref _last, t.IsCompletedSuccessfully ? t.Result ?? 0 : 0);
                Volatile.Write(ref _reading, 0);
            }, TaskScheduler.Default);
        return Volatile.Read(ref _last);
    }

    private static DispatcherTimer? _timer;

    /// <summary>WPF App.xaml.cs:2864 <c>ActivityTracker = new ActivityTracker()</c>: the tracker and its 10 s UI-thread tick.</summary>
    internal static ActivityIdleTracker Start()
    {
        Stop();
        var tracker = ActivityIdleTracker.Current = new ActivityIdleTracker(Read);
        IdleSignal.Source = tracker;   // the IdleStateChanged bark listens here (BarkHead), whichever starts first
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(ActivityIdleTracker.CheckIntervalSeconds) };
        _timer.Tick += (_, _) => tracker.Tick();
        _timer.Start();
        return tracker;
    }

    /// <summary>WPF App.OnExit <c>ActivityTracker?.Dispose()</c>: the tick stops; the last state stays readable.</summary>
    internal static void Stop()
    {
        _timer?.Stop();
        _timer = null;
        IdleSignal.Source = null;   // WPF disposes the tracker: no flip reaches a listener after exit
    }
}
