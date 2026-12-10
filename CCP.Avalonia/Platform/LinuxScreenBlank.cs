using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Fyp.Online;
using Serilog;
using Tmds.DBus.Protocol;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>What kind of thing a Linux screen source reports.</summary>
internal enum ScreenSignal
{
    /// <summary>A screensaver service's shield or blanker is up (ActiveChanged).</summary>
    Saver,
    /// <summary>The panel's power state (GNOME Mutter PowerSaveMode, X11 DPMS / the X blanker): it knows whether the screen is lit.</summary>
    Power,
    /// <summary>The desktop has been idle past the screen-blank time (logind IdleHint, a Wayland idle notification, X11 idle).</summary>
    Idle,
}

/// <summary>
/// The Linux twin of WPF's GUID_CONSOLE_DISPLAY_STATE (Services/Fyp/Online/ScrolllerAwayWatcher.cs): it folds the
/// screen sources this desktop offers into one display state for Core's <see cref="ScrolllerAwayRule"/>. The display is
/// OFF while any screensaver or power source says blank; while no power source is live (a desktop that never says
/// whether the panel is lit), an idle desktop past the screen-blank time counts as off too, so a blanked screen is
/// never counted as watched. Pure and thread-safe; tests drive it with fake signals.
/// </summary>
internal sealed class LinuxScreenBlank
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (ScreenSignal Kind, bool On)> _sources = new();
    private readonly Action<int> _apply;
    private int _last = -1;

    public LinuxScreenBlank(Action<int> apply) => _apply = apply;

    /// <summary>One source's current reading: blank (Saver / Power) or idle past the blank time (Idle).</summary>
    public void Report(string source, ScreenSignal kind, bool on)
    {
        lock (_gate) _sources[source] = (kind, on);
        Publish();
    }

    /// <summary>A source that went away (service gone, unknown state): it no longer counts either way.</summary>
    public void Drop(string source)
    {
        lock (_gate) _sources.Remove(source);
        Publish();
    }

    public void Clear()
    {
        lock (_gate) { _sources.Clear(); _last = -1; }
    }

    /// <summary>The folded state, as GUID_CONSOLE_DISPLAY_STATE values (Off or On; Linux has no dimmed reading).</summary>
    public int Display
    {
        get
        {
            lock (_gate)
            {
                bool powerLive = false, blank = false, idle = false;
                foreach (var (kind, on) in _sources.Values)
                {
                    if (kind == ScreenSignal.Power) powerLive = true;
                    if (kind == ScreenSignal.Idle) idle |= on;
                    else blank |= on;
                }
                return blank || (idle && !powerLive) ? ScrolllerAwayRule.DisplayOff : ScrolllerAwayRule.DisplayOn;
            }
        }
    }

    private void Publish()
    {
        int now = Display;
        lock (_gate)
        {
            if (now == _last) return;
            _last = now;
        }
        try { _apply(now); } catch { }
    }
}

/// <summary>
/// The Linux screen sources behind <see cref="LinuxScreenBlank"/>, all optional, each logged and skipped when the
/// desktop does not have it: the screensaver services' ActiveChanged on the session bus (freedesktop, which KDE and
/// most desktops serve, GNOME, Cinnamon, MATE), GNOME Mutter's PowerSaveMode, and on an X11 session the DPMS power
/// level and the X blanker (polled every two seconds: X has no change event for them). The idle fallback is a Wayland
/// idle notification that honours inhibitors (a playing video that holds the screen lit also holds this back) or the
/// X11 idle time, past <see cref="BlankIdleMs"/>; logind's IdleHint reaches it from <see cref="ScrolllerAwayHost"/>.
/// </summary>
internal static class LinuxScreenWatch
{
    /// <summary>The screen-blank idle time where the desktop does not say whether the panel is lit: GNOME's default
    /// blank delay and KDE's on battery, the shortest of the common defaults.</summary>
    internal const uint BlankIdleMs = 300_000;

    internal static readonly (string Name, string Path)[] Savers =
    {
        ("org.freedesktop.ScreenSaver", "/org/freedesktop/ScreenSaver"),
        ("org.gnome.ScreenSaver", "/org/gnome/ScreenSaver"),
        ("org.cinnamon.ScreenSaver", "/org/cinnamon/ScreenSaver"),
        ("org.mate.ScreenSaver", "/org/mate/ScreenSaver"),
    };

    private const string Mutter = "org.gnome.Mutter.DisplayConfig", MutterPath = "/org/gnome/Mutter/DisplayConfig";
    private const string PropsIface = "org.freedesktop.DBus.Properties";

    internal static readonly LinuxScreenBlank State = new(d => ScrolllerAwayHost.Tracker.SetDisplay(d));

    private static DBusConnection? _bus;
    private static Timer? _x11;
    private static WaylandIdleNotify? _idle;
    private static IntPtr _display;
    private static int _polling;

    internal static bool IsX11Session =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))
        && !string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase)
        && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

    internal static bool IsWaylandSession =>
        string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase)
        || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

    /// <summary>Mutter PowerSaveMode: 0 on, 1 standby, 2 suspend, 3 off, -1 unknown. Null = unknown (the source drops).</summary>
    internal static bool? MutterBlank(int mode) => mode switch { 0 => false, >= 1 and <= 3 => true, _ => null };

    /// <summary>X11: blank while DPMS is enabled at a level other than On, or the X blanker is running.</summary>
    internal static bool X11Blank(bool dpmsEnabled, int powerLevel, int saverState) =>
        (dpmsEnabled && powerLevel != DPMSModeOn) || saverState == ScreenSaverOn;

    internal const int DPMSModeOn = 0, ScreenSaverOn = 1;

    public static void Start()
    {
        _ = StartBusAsync();
        if (IsX11Session) StartX11();
        else if (IsWaylandSession) StartWaylandIdle();
    }

    public static void Stop()
    {
        var bus = _bus;
        _bus = null;
        try { bus?.Dispose(); } catch { }
        var x11 = _x11;
        _x11 = null;
        try { x11?.Dispose(); } catch { }
        try { _idle?.Stop(); } catch { }
        _idle = null;
        while (Interlocked.CompareExchange(ref _polling, 1, 0) != 0) Thread.Sleep(5);
        try { if (_display != IntPtr.Zero) XCloseDisplay(_display); } catch { }
        _display = IntPtr.Zero;
        Volatile.Write(ref _polling, 0);
        State.Clear();
    }

    // ---- session bus ---------------------------------------------------------------------

    private static async Task StartBusAsync()
    {
        try
        {
            var address = DBusAddress.Session;
            if (string.IsNullOrEmpty(address)) { Log.Information("ScrolllerAway: no session bus; no screensaver signal"); return; }
            var bus = _bus = new DBusConnection(address);
            await bus.ConnectAsync();
            foreach (var (name, path) in Savers)
            {
                var source = name;
                // No path in the rule: KDE raises it on /ScreenSaver as well as /org/freedesktop/ScreenSaver.
                await bus.AddMatchAsync(
                    new MatchRule { Type = MessageType.Signal, Interface = name, Member = "ActiveChanged" },
                    (Message m, object? _) => m.GetBodyReader().ReadBool(),
                    (Exception? ex, bool active, object? _, object? _) => { if (ex == null) State.Report(source, ScreenSignal.Saver, active); },
                    null, null, false, ObserverFlags.None);
                try
                {
                    var active = await bus.CallMethodAsync(Call(bus, name, path, name, "GetActive", null, null),
                        (Message m, object? _) => m.GetBodyReader().ReadBool(), null).WaitAsync(TimeSpan.FromSeconds(3));
                    State.Report(source, ScreenSignal.Saver, active);
                    Log.Information("ScrolllerAway: screensaver {Name} watched (active={Active})", name, active);
                }
                catch { /* this desktop does not serve it; a later ActiveChanged still counts */ }
            }

            await bus.AddMatchAsync(
                new MatchRule { Type = MessageType.Signal, Interface = PropsIface, Member = "PropertiesChanged", Path = MutterPath, Arg0 = Mutter },
                (Message m, object? _) => PowerSaveModeIn(m),
                (Exception? ex, int? mode, object? _, object? _) => { if (ex == null && mode is int v) ReportMutter(v); },
                null, null, false, ObserverFlags.None);
            try
            {
                var mode = await bus.CallMethodAsync(Call(bus, Mutter, MutterPath, PropsIface, "Get", "ss", (ref MessageWriter w) =>
                    { w.WriteString(Mutter); w.WriteString("PowerSaveMode"); }),
                    (Message m, object? _) => Unwrap(m.GetBodyReader().ReadVariantValue()).GetInt32(), null).WaitAsync(TimeSpan.FromSeconds(3));
                ReportMutter(mode);
                Log.Information("ScrolllerAway: GNOME display power watched (mode={Mode})", mode);
            }
            catch { /* not GNOME */ }
        }
        catch (Exception ex) { Log.Information("ScrolllerAway: session bus unavailable ({E}); no screensaver signal", ex.Message); }
    }

    private static void ReportMutter(int mode)
    {
        if (MutterBlank(mode) is bool blank) State.Report("mutter", ScreenSignal.Power, blank);
        else State.Drop("mutter");
    }

    /// <summary>PowerSaveMode from one PropertiesChanged(s a{sv} as), or null when it did not change.</summary>
    private static int? PowerSaveModeIn(Message m)
    {
        var r = m.GetBodyReader();
        if (r.ReadString() != Mutter) return null;
        var changed = r.ReadDictionaryOfStringToVariantValue();
        return changed.TryGetValue("PowerSaveMode", out var v) && Unwrap(v).Type == VariantValueType.Int32 ? Unwrap(v).GetInt32() : null;
    }

    private static VariantValue Unwrap(VariantValue v) => v.Type == VariantValueType.Variant ? v.GetVariantValue() : v;

    private delegate void Body(ref MessageWriter w);

    private static MessageBuffer Call(DBusConnection bus, string destination, string path, string iface, string member, string? signature, Body? body)
    {
        var w = bus.GetMessageWriter();
        w.WriteMethodCallHeader(destination: destination, path: path, @interface: iface, member: member, signature: signature);
        body?.Invoke(ref w);
        return w.CreateMessage();
    }

    // ---- Wayland idle fallback -------------------------------------------------------------

    private static void StartWaylandIdle()
    {
        try
        {
            var idle = _idle = new WaylandIdleNotify(BlankIdleMs, honourInhibitors: true);
            idle.IdleChanged = on => State.Report("wayland-idle", ScreenSignal.Idle, on);
            idle.Start();
        }
        catch (Exception ex) { Log.Debug("ScrolllerAway: no Wayland idle notification: {E}", ex.Message); }
    }

    // ---- X11 -----------------------------------------------------------------------------

    private static void StartX11() => _x11 = new Timer(_ => PollX11(), null, TimeSpan.Zero, TimeSpan.FromSeconds(2));

    private static void PollX11()
    {
        if (Interlocked.CompareExchange(ref _polling, 1, 0) != 0) return;
        try
        {
            if (_x11 == null) return;   // stopped: a late tick never opens a new connection
            if (_display == IntPtr.Zero) _display = XOpenDisplay(null);
            if (_display == IntPtr.Zero) return;
            bool powerLive = false, dpmsEnabled = false;
            int level = DPMSModeOn, saver = 0;
            ulong idleMs = 0;
            try
            {
                if (DPMSQueryExtension(_display, out _, out _) != 0 && DPMSCapable(_display) != 0
                    && DPMSInfo(_display, out var l, out var enabled) != 0)
                { powerLive = true; level = l; dpmsEnabled = enabled != 0; }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
            bool xssLive = false;
            try
            {
                if (XScreenSaverQueryExtension(_display, out _, out _) != 0)
                {
                    var info = XScreenSaverAllocInfo();
                    if (info != IntPtr.Zero)
                    {
                        try
                        {
                            if (XScreenSaverQueryInfo(_display, XDefaultRootWindow(_display), info) != 0)
                            {
                                var s = Marshal.PtrToStructure<ScreenSaverInfo>(info);
                                (saver, idleMs, xssLive) = (s.State, s.Idle.ToUInt64(), true);
                            }
                        }
                        finally { XFree(info); }
                    }
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }

            if (powerLive) State.Report("x11", ScreenSignal.Power, X11Blank(dpmsEnabled, level, saver));
            else if (xssLive)
            {
                // No DPMS: the X blanker says only whether it runs, so the idle fallback stays in play.
                State.Report("x11", ScreenSignal.Saver, saver == ScreenSaverOn);
                State.Report("x11-idle", ScreenSignal.Idle, idleMs >= BlankIdleMs);
            }
        }
        catch (Exception ex) { Log.Debug("ScrolllerAway: X11 screen read failed: {E}", ex.Message); }
        finally { Volatile.Write(ref _polling, 0); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenSaverInfo
    {
        public UIntPtr Window;
        public int State, Kind;
        public UIntPtr TilOrSince, Idle, EventMask;
    }

    [DllImport("libX11.so.6")] private static extern IntPtr XOpenDisplay(string? name);
    [DllImport("libX11.so.6")] private static extern int XCloseDisplay(IntPtr display);
    [DllImport("libX11.so.6")] private static extern UIntPtr XDefaultRootWindow(IntPtr display);
    [DllImport("libX11.so.6")] private static extern int XFree(IntPtr data);
    [DllImport("libXext.so.6")] private static extern int DPMSQueryExtension(IntPtr display, out int eventBase, out int errorBase);
    [DllImport("libXext.so.6")] private static extern int DPMSCapable(IntPtr display);
    [DllImport("libXext.so.6")] private static extern int DPMSInfo(IntPtr display, out ushort powerLevel, out byte state);
    [DllImport("libXss.so.1")] private static extern int XScreenSaverQueryExtension(IntPtr display, out int eventBase, out int errorBase);
    [DllImport("libXss.so.1")] private static extern IntPtr XScreenSaverAllocInfo();
    [DllImport("libXss.so.1")] private static extern int XScreenSaverQueryInfo(IntPtr display, UIntPtr window, IntPtr info);
}
