using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform;
using Avalonia.Threading;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// The lock card's dead-man's switch, ported from WPF <c>Windows/LockCardWindow.xaml.cs:103-146</c> and
/// <c>:1332-1558</c> (UpdateWatchdogSnapshot, EnsureWatchdogThread, WatchdogLoop, EmergencyDrop,
/// EmergencyRecoveryCleanup). Every escape a card has (Esc, panic, the completion close) runs on the UI
/// thread, so a UI thread that wedges while a card is up would leave a frozen fullscreen topmost cover and
/// no way out but a reboot. A background thread pings the UI thread once a second while any card is
/// registered: an answer at Input priority is the "answering" WPF counts. After
/// <see cref="WedgeMs"/> without an answer every registered cover is dropped from a sacrificial thread
/// through native calls that need nothing from the hung thread; after <see cref="FailFastMs"/> without an
/// answer, with a card still registered, the process is ended with <c>Environment.FailFast</c>, WPF's exit
/// path, because a dead app frees the screen and a wedged one holds it hostage.
///
/// <para>How a cover is dropped, per backend:</para>
/// <list type="bullet">
///   <item>Windows (HWND): <see cref="Win32Overlay.ReleaseWedgedWindow"/>, the helper the video and Bubble
///         Count wedge watchdogs use: a DWM cloak that takes effect at once (invisible and click-through,
///         the job WPF's alpha-0 <c>SetLayeredWindowAttributes</c> did on its layered cards; Avalonia's
///         cards are not layered, so SLWA would be a no-op here), plus the posted HWND_NOTOPMOST and
///         SW_HIDE that WPF's SWP_ASYNCWINDOWPOS|SWP_HIDEWINDOW also posted. Each window gets its own
///         thread, so one blocked call cannot hold up the next. Ghosting is switched off for the process
///         before the first card (<see cref="DisableGhostingOnce"/>), as WPF does, because a DWM ghost is
///         a separate window the drop cannot reach.</item>
///   <item>Linux X11 (XID), which also covers a Wayland session: Avalonia 12.1.2 has no native Wayland
///         backend, so the cards are XWayland windows there. Each cover is unmapped over a fresh Xlib
///         connection opened, used and closed on the sacrificial thread
///         (<see cref="X11Overlay.UnmapOnOwnConnection"/>), never the shared overlay connection, so a UI
///         thread wedged inside an X call that holds that connection's lock cannot hold up the drop.</item>
///   <item>Any other handle (a future native Wayland surface, headless): it cannot be hidden off the UI
///         thread, so it is still counted (the switch arms and the kill rung stays live) and the 40 s
///         process kill is the guarantee.</item>
/// </list>
///
/// <para>Nothing turns this off: it does not read Strict Lock, Lockdown, a leash or any setting, as in
/// WPF. Unlike WPF's thread, which idles for the rest of the process once started, this one ends when the
/// last card leaves and starts again with the next.</para>
/// </summary>
internal sealed class LockCardDeadManSwitch
{
    /// <summary>WPF WATCHDOG_WEDGE_MS: an unanswered ping this old means the UI thread is wedged.</summary>
    internal const int WedgeMs = 10_000;
    /// <summary>WPF WATCHDOG_FAILFAST_MS: an unanswered ping this old ends the process.</summary>
    internal const int FailFastMs = 40_000;
    /// <summary>WPF's Environment.FailFast message, word for word.</summary>
    internal const string FailFastMessage =
        "LockCardWindow dead-man's switch: UI thread wedged with a fullscreen topmost lock card up";

    internal static readonly LockCardDeadManSwitch Cards = new();

    internal enum Step { Idle, Pinged, Waiting, Dropped, Killed, Exit }

    private readonly object _gate = new();
    private readonly Dictionary<object, (IntPtr Handle, OverlayBackend Backend)> _covers = new();
    private readonly Func<long> _clock;
    private readonly Func<Action, bool> _ping;
    private readonly Action<Action> _postRecovery;
    private readonly Action<(IntPtr Handle, OverlayBackend Backend)[]> _drop;
    private readonly Action<string> _kill;
    private readonly Func<bool> _shuttingDown;
    private readonly Action _recovered;
    private readonly int _intervalMs;
    private Thread? _thread;
    private volatile bool _pongPending;
    private volatile bool _dropped;
    private long _pingSentAt;

    /// <param name="ping">Posts the pong to the UI thread at Input priority; false when the dispatcher refused it.</param>
    /// <param name="postRecovery">Posts the recovery cleanup at Send priority, so it runs the moment the UI thread is back.</param>
    internal LockCardDeadManSwitch(Func<long>? clock = null, Func<Action, bool>? ping = null,
        Action<Action>? postRecovery = null, Action<(IntPtr Handle, OverlayBackend Backend)[]>? drop = null,
        Action<string>? kill = null, Func<bool>? shuttingDown = null, Action? recovered = null, int intervalMs = 1000)
    {
        _clock = clock ?? (() => Environment.TickCount64);
        _ping = ping ?? PingUiThread;
        _postRecovery = postRecovery ?? (a => Dispatcher.UIThread.Post(a, DispatcherPriority.Send));
        _drop = drop ?? DropCovers;
        _kill = kill ?? (message => ProcessKill(message));
        _shuttingDown = shuttingDown ?? ShuttingDown;
        _recovered = recovered ?? Views.Windows.LockCardWindow.EmergencyRecoveryCleanup;
        _intervalMs = intervalMs;
    }

    internal int OpenCount { get { lock (_gate) return _covers.Count; } }
    internal bool ThreadRunning { get { lock (_gate) return _thread != null; } }
    internal bool IsRegistered(object card) { lock (_gate) return _covers.ContainsKey(card); }

    /// <summary>A card joined the visible set (WPF UpdateWatchdogSnapshot + PublishWatchdogHwnd). Called
    /// before its Show, as WPF's in-flight arming is: Avalonia creates the native window in the
    /// constructor, so the handle is already valid and the one Show that could wedge is covered.</summary>
    internal void Register(object card, IPlatformHandle? handle)
    {
        var backend = X11Overlay.BackendOf(handle);
        // The process-wide X error handler goes in before a stale XID can ever reach Xlib (as Bubble Count).
        if (backend == OverlayBackend.X11) _ = X11Overlay.IsAvailable;
        lock (_gate)
        {
            _covers[card] = (backend == OverlayBackend.None ? IntPtr.Zero : handle!.Handle, backend);
            EnsureThread();
        }
    }

    /// <summary>A card left the visible set. The last one out stands the switch down.</summary>
    internal void Unregister(object card)
    {
        lock (_gate) _covers.Remove(card);
    }

    /// <summary>Caller holds <see cref="_gate"/> (WPF EnsureWatchdogThread).</summary>
    private void EnsureThread()
    {
        if (_covers.Count == 0 || _thread != null) return;
        _thread = new Thread(Loop) { IsBackground = true, Name = "LockCardDeadManSwitch" };
        _thread.Start();
    }

    private void Loop()
    {
        while (true)
        {
            Thread.Sleep(_intervalMs);
            lock (_gate)
            {
                if (_covers.Count == 0)
                {
                    // No card up: stand down, so a stale ping from this card can never count against the next.
                    _pongPending = false;
                    _dropped = false;
                    _thread = null;
                    return;
                }
            }
            Step result;
            try { result = Tick(); }
            catch (Exception ex) { try { Log.Warning(ex, "[WATCHDOG] LockCardWindow: dead-man's switch step failed"); } catch { } continue; }
            if (result == Step.Exit)
            {
                lock (_gate) _thread = null;
                return;
            }
        }
    }

    /// <summary>One pass of WPF WatchdogLoop's body. The thread runs it once a second; tests run it on a fake clock.</summary>
    internal Step Tick()
    {
        if (OpenCount == 0)
        {
            _pongPending = false;
            _dropped = false;
            return Step.Idle;
        }
        if (_shuttingDown()) return Step.Exit;   // WPF: dispatcher null or HasShutdownStarted ends the thread

        if (!_pongPending)
        {
            // The previous ping was answered: the UI thread is (or is back) alive.
            _dropped = false;
            _pongPending = true;
            Interlocked.Exchange(ref _pingSentAt, _clock());
            bool posted;
            try { posted = _ping(() => _pongPending = false); }
            catch { posted = false; }
            if (!posted) _pongPending = false;
            return Step.Pinged;
        }

        var stalled = _clock() - Interlocked.Read(ref _pingSentAt);
        if (stalled < WedgeMs) return Step.Waiting;

        if (!_dropped)
        {
            _dropped = true;
            (IntPtr Handle, OverlayBackend Backend)[] covers;
            lock (_gate) covers = _covers.Values.ToArray();
            try
            {
                Log.Warning("[WATCHDOG] LockCardWindow: UI thread unresponsive for {Ms}ms with {N} lock card(s) covering the screen - force-dropping the topmost cover",
                    stalled, covers.Length);
            }
            catch { }
            try { _drop(covers); }
            catch (Exception ex) { try { Log.Warning(ex, "[WATCHDOG] LockCardWindow: emergency drop failed to start"); } catch { } }
            // Runs the moment the dispatcher recovers, before the pong: the dropped covers are torn down.
            try { _postRecovery(OnRecovered); } catch { }
            return Step.Dropped;
        }

        if (stalled >= FailFastMs && OpenCount > 0)
        {
            try
            {
                Log.Fatal("[WATCHDOG] LockCardWindow: UI thread still wedged {Ms}ms after the emergency drop - terminating so the screen is freed",
                    stalled);
            }
            catch { }
            _kill(FailFastMessage);
            return Step.Killed;
        }
        return Step.Waiting;
    }

    /// <summary>WPF EmergencyRecoveryCleanup's first lines: this runs ON the UI thread, so it is provably
    /// alive. The ping is acknowledged and the drop flag cleared before the cards close, so a recovery
    /// landing near 40 s can never kill a healthy app off the stale wedge clock.</summary>
    private void OnRecovered()
    {
        _pongPending = false;
        _dropped = false;
        try { _recovered(); }
        catch (Exception ex) { try { Log.Warning(ex, "[WATCHDOG] LockCardWindow: recovery cleanup failed"); } catch { } }
    }

    private static bool PingUiThread(Action pong)
    {
        Dispatcher.UIThread.Post(pong, DispatcherPriority.Input);
        return true;
    }

    private static volatile bool _shutdownLatched;
    private static int _shutdownHooked;

    /// <summary>WPF's <c>dispatcher.HasShutdownStarted</c>: Avalonia has only the event, so it is latched
    /// (as PanicWatchdog does), plus the app's own exit flag.</summary>
    private static bool ShuttingDown()
    {
        if (Interlocked.Exchange(ref _shutdownHooked, 1) == 0)
        {
            try { Dispatcher.UIThread.ShutdownStarted += (_, _) => _shutdownLatched = true; }
            catch { }
        }
        return _shutdownLatched || App.IsExiting;
    }

    /// <summary>WPF EmergencyDrop: each cover dropped off the UI thread, on threads that may block without
    /// holding up the switch itself (it must stay alive to reach the kill rung).</summary>
    internal static void DropCovers((IntPtr Handle, OverlayBackend Backend)[] covers) =>
        DropCovers(covers, h => Win32Overlay.ReleaseWedgedWindow(h), xids => X11Overlay.UnmapOnOwnConnection(xids), Sacrificial);

    internal static void DropCovers((IntPtr Handle, OverlayBackend Backend)[] covers,
        Action<IntPtr> releaseWin32, Action<IntPtr[]> unmapX11, Func<Action, Task> run)
    {
        var hwnds = covers.Where(c => c.Backend == OverlayBackend.Win32 && c.Handle != IntPtr.Zero).Select(c => c.Handle).ToArray();
        var xids = covers.Where(c => c.Backend == OverlayBackend.X11 && c.Handle != IntPtr.Zero).Select(c => c.Handle).ToArray();
        var unreachable = covers.Length - hwnds.Length - xids.Length;
        BubbleCountWedgeWatchdog.ReleaseEach(hwnds, releaseWin32, run);
        if (xids.Length > 0)
            _ = run(() =>
            {
                try { unmapX11(xids); }
                catch (Exception ex) { try { Log.Debug(ex, "[WATCHDOG] LockCardWindow: X11 unmap failed"); } catch { } }
            });
        try
        {
            Log.Information("[WATCHDOG] LockCardWindow: emergency drop applied to {N} window(s)", hwnds.Length + xids.Length);
            if (unreachable > 0)
                Log.Warning("[WATCHDOG] LockCardWindow: {N} card(s) have no native handle this thread can hide; the {S} s process kill frees them",
                    unreachable, FailFastMs / 1000);
        }
        catch { }
    }

    private static Task Sacrificial(Action work)
    {
        new Thread(() => work()) { IsBackground = true, Name = "LockCardEmergencyDrop" }.Start();
        return Task.CompletedTask;
    }

    /// <summary>The kill rung of the shipped switch. Internal and swapped by the test assembly's module
    /// initializer only, so a test host whose dispatcher thread runs a long synchronous test beside a
    /// leftover card is not ended; nothing a player can reach changes it.</summary>
    internal static Action<string> ProcessKill { get; set; } = Kill;

    private static void Kill(string message)
    {
        ToyLastStop.Run();   // row B29: one bounded last stop for the toys (at most 500 ms), never in the way of the kill
        Thread.Sleep(500);   // as WPF: let the file sink write the Fatal line first
        Environment.FailFast(message);
    }

    [DllImport("user32.dll")] private static extern void DisableProcessWindowsGhosting();
    private static int _ghostingDisabled;

    /// <summary>WPF DisableGhostingOnce (LockCardWindow.xaml.cs:136-146): with ghosting on, one click at a
    /// hung fullscreen card makes DWM put a topmost ghost window in its place that the emergency drop cannot
    /// reach. Per process and irreversible, so it is flipped once before the first card can hang.</summary>
    internal static void DisableGhostingOnce()
    {
        if (!OperatingSystem.IsWindows() || Interlocked.Exchange(ref _ghostingDisabled, 1) == 1) return;
        try { DisableProcessWindowsGhosting(); }
        catch (Exception ex) { Log.Debug("DisableProcessWindowsGhosting failed: {E}", ex.Message); }
    }
}
