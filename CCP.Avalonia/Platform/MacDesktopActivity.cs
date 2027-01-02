using System;
using System.Runtime.InteropServices;
using Avalonia.Threading;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Fyp.Online;

namespace ConditioningControlPanel.Avalonia.Platform;

// Read only elapsed idle time and display power. No input event, screen contents,
// application identity or window title is needed for either measurement.
internal static class MacDesktopActivity
{
    private const string Graphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const int CombinedSession = 0;
    private const uint AnyInput = uint.MaxValue;
    private static DispatcherTimer? _watch;
    private static int? _last;

    private static bool Available => OperatingSystem.IsMacOSVersionAtLeast(15) &&
        RuntimeInformation.ProcessArchitecture == Architecture.Arm64 && !SandboxNet.Active &&
        Environment.GetEnvironmentVariable("CCP_USERDATA_DIR") is null &&
        Environment.GetEnvironmentVariable("CI") is null &&
        Environment.GetEnvironmentVariable("GITHUB_ACTIONS") is null;

    // https://developer.apple.com/documentation/coregraphics/cgeventsource/secondssincelasteventtype(_:eventtype:)
    [DllImport(Graphics)]
    private static extern double CGEventSourceSecondsSinceLastEventType(int source, uint eventType);

    [DllImport(Graphics)]
    private static extern int CGGetOnlineDisplayList(uint maximum, [Out] uint[] ids, out uint count);

    // https://developer.apple.com/documentation/coregraphics/cgdisplayisasleep(_:)
    [DllImport(Graphics)]
    private static extern uint CGDisplayIsAsleep(uint display);

    internal static int? Seconds(double elapsed) =>
        double.IsFinite(elapsed) && elapsed >= 0 && elapsed <= int.MaxValue ? (int)elapsed : null;

    internal static int? IdleSeconds()
    {
        if (!Available) return null;
        try { return Seconds(CGEventSourceSecondsSinceLastEventType(CombinedSession, AnyInput)); }
        catch { return null; }
    }

    // Sleeping displays remain online. A second lit monitor still allows watching.
    // A truncated list or failed read cannot establish either transition.
    internal static int? Power(int status, uint[] ids, uint count, Func<uint, uint> asleep)
    {
        if (status != 0 || count == 0 || count >= ids.Length) return null;
        bool allSleeping = true;
        for (int i = 0; i < count; i++)
        {
            if (ids[i] == 0) return null;
            if (asleep(ids[i]) == 0) allSleeping = false;
        }
        return allSleeping ? ScrolllerAwayRule.DisplayOff : ScrolllerAwayRule.DisplayOn;
    }

    // Start and stop run on the UI thread alongside the existing away tracker.
    internal static void Start()
    {
        if (!Available || _watch != null) return;
        _watch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _watch.Tick += Sample;
        _watch.Start();
        Sample(_watch, EventArgs.Empty);
    }

    private static void Sample(object? sender, EventArgs args)
    {
        if (_watch == null || !ReferenceEquals(_watch, sender) || !Available) return;
        try
        {
            var ids = new uint[64];
            int status = CGGetOnlineDisplayList((uint)ids.Length, ids, out uint count);
            var current = Power(status, ids, count, CGDisplayIsAsleep);
            if (current.HasValue && current != _last)
            {
                ScrolllerAwayHost.Tracker.SetDisplay(current.Value);
                _last = current;
            }
        }
        catch { } // Keep the last confirmed state until the next complete read.
    }

    internal static void Stop()
    {
        if (_watch == null) return;
        _watch.Tick -= Sample;
        _watch.Stop();
        _watch = null;
        _last = null;
    }
}
