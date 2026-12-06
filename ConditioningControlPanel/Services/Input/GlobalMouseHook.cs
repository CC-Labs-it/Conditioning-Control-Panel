using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

namespace ConditioningControlPanel.Services;

/// <summary>
/// Global low-level mouse hook for the chaos Ripple verb (right-click anywhere on the live
/// desktop). The decision callback runs SYNCHRONOUSLY on the hook thread and returns whether
/// to swallow the click — so it must be cheap and touch only thread-safe snapshots (never
/// WPF dependency properties). Swallowed clicks never reach the app under the cursor;
/// unswallowed ones pass through untouched, keeping normal desktop right-clicks alive mid-run.
///
/// <para>ccp-bugs #1808: a WH_MOUSE_LL hook is called on the message loop of the thread that
/// installed it. Installed from the UI thread, every mouse event on the whole PC waits on the
/// UI thread: during a UI stall each one is held for the hook timeout (about 330 ms measured), so
/// the player "can't click anything" until the stall ends. Built with <c>ownThread: true</c>, the
/// hook lives on its own background thread with its own message loop, so a UI stall never holds
/// a click. A cheap watchdog on that thread (one cursor read a second) reinstalls the hook as a
/// safety net if it ever goes quiet while the pointer moves. Own-thread callbacks run OFF the UI
/// thread: only owners whose callbacks read thread-safe snapshots may opt in.</para>
/// </summary>
public sealed class GlobalMouseHook : IDisposable
{
    private const int WH_MOUSE_LL = 14;
    private const int WM_RBUTTONDOWN = 0x0204;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_MOUSEMOVE = 0x0200;

    private IntPtr _hookId = IntPtr.Zero;
    private readonly LowLevelMouseProc _proc;
    private readonly object _sync = new();
    private bool _isDisposed;
    // When a DOWN is swallowed, its matching UP must be swallowed too. An orphaned UP still
    // reaches the window under the cursor, and WPF surfaces wired to bare MouseLeftButtonUp
    // (the dashboard FeatureCards, preset/skill cards) treat it as a click - so popping a
    // hosted bubble over the dashboard also "clicked" the card beneath it. Right-clicks have
    // the same shape via context menus, which open on right-UP. Written on the hook's message
    // loop; volatile because Dispose reads them to decide whether to defer the unhook.
    private readonly UpSwallowGate _swallow = new();

    // Deferred dispose: Dispose() was called while a swallowed DOWN's matching UP was still in
    // flight (a real click's UP trails its DOWN by 60-100ms, and owners release the hook the
    // same instant the last swallowed pop lands). Unhooking immediately would discard the
    // pending swallow and the orphaned UP would ghost-click whatever sits under the cursor -
    // the exact bug the swallow flags above exist to prevent. So the hook stays installed just
    // long enough to swallow that UP, with a failsafe in case it never arrives (button released
    // outside the desktop, session teardown mid-press).
    private volatile bool _unhookPending;
    private System.Threading.Timer? _unhookFailsafe;
    private const int UnhookFailsafeMs = 750;   // comfortably > any real click's DOWN->UP gap

    /// <summary>Right button pressed at this PHYSICAL-px screen point. Return true to swallow.</summary>
    public Func<Point, bool>? RightDown;

    /// <summary>Left button pressed at this PHYSICAL-px screen point. Return true to swallow.
    /// Used by the shared-host bubble field to pop a bubble (and swallow the click so it doesn't
    /// also land on whatever sits behind the click-through host); a miss returns false and passes
    /// the click through untouched. Same hook-thread contract as <see cref="RightDown"/>.</summary>
    public Func<Point, bool>? LeftDown;

    /// <summary>
    /// Left button RELEASED at this PHYSICAL-px screen point. Notification only: whether the UP is
    /// swallowed is already decided by whether its DOWN was (see the swallow flags above), so this
    /// callback returns nothing and must not try to change that. Used by the draggable flash
    /// (Flashes v2 wave 2) to finish a drag.
    /// </summary>
    public Action<Point>? LeftUp;

    /// <summary>Right button RELEASED. Notification only, like <see cref="LeftUp"/>. Used by a
    /// held red bubble (Natasha's favourite) to learn a swallowed right press was let go.</summary>
    public Action<Point>? RightUp;

    /// <summary>
    /// Pointer moved to this PHYSICAL-px screen point. Mouse moves are the highest-volume message
    /// on the hook by far, so this is the ONE callback owners are expected to attach and detach
    /// around the gesture that needs it rather than leaving wired: while it is null the hook
    /// returns before it even marshals the message, so an idle drag costs nothing.
    /// </summary>
    public Action<Point>? MouseMove;

    /// <summary>Own-thread mode only: runs ON the hook thread before the hook is installed, so a
    /// native window made here lives on the hook thread's message loop (the red bubble press
    /// catcher, which the callback moves under the pointer).</summary>
    public Action? HookThreadStarted;

    /// <summary>Own-thread mode only: runs ON the hook thread after the hook is removed, just
    /// before the thread ends.</summary>
    public Action? HookThreadExiting;

    private readonly bool _ownThread;
    private HookRun? _run;
    private long _lastEventTick;
    private long _lastReinstallTick = long.MinValue / 2;
    private POINT _watchCursor;

    /// <summary>The watchdog looks this often (own-thread mode).</summary>
    internal const int WatchdogMs = 1000;
    /// <summary>The hook heard nothing for this long while the pointer moved: treat it as gone.</summary>
    internal const int QuietMs = 2000;
    /// <summary>At most one reinstall this often (a program moving the cursor with SetCursorPos
    /// never reaches a low-level hook, so it would otherwise read as a dead hook every second).</summary>
    internal const int ReinstallGapMs = 10000;

    /// <summary>One run of the own-thread hook. Stop flags it; the thread reads the flag after it
    /// publishes its id, so a Stop that races the thread's start is never lost.</summary>
    private sealed class HookRun
    {
        public uint ThreadId;
        public bool StopRequested;
        public readonly ManualResetEventSlim Ready = new(false);
    }

    public GlobalMouseHook() : this(ownThread: false) { }

    /// <param name="ownThread">True: install the hook on a dedicated background thread (see the
    /// class remarks, ccp-bugs #1808). False: install on the calling thread, as before.</param>
    public GlobalMouseHook(bool ownThread)
    {
        _proc = HookCallback;
        _ownThread = ownThread;
    }

    /// <summary>True while a hook handle is held (tests, logs).</summary>
    public bool IsInstalled => _hookId != IntPtr.Zero;

    /// <summary>The native id of the own-thread hook thread, 0 when none runs (tests).</summary>
    internal uint HookThreadId { get { lock (_sync) return _run?.ThreadId ?? 0; } }

    /// <summary>Pure: should the watchdog put the hook back? Only when the pointer moved since its
    /// last look, the hook heard nothing for <see cref="QuietMs"/>, and the last reinstall was at
    /// least <see cref="ReinstallGapMs"/> ago.</summary>
    internal static bool ShouldReinstall(bool pointerMoved, long msSinceLastEvent, long msSinceLastReinstall)
        => pointerMoved && msSinceLastEvent >= QuietMs && msSinceLastReinstall >= ReinstallGapMs;

    public void Start()
    {
        if (_ownThread) { StartOwnThread(); return; }
        lock (_sync)
        {
            if (_isDisposed || _unhookPending || _hookId != IntPtr.Zero) return;
            using var curProcess = Process.GetCurrentProcess();
            using var curModule = curProcess.MainModule!;
            _hookId = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(curModule.ModuleName), 0);
        }
        App.Logger?.Debug("Global mouse hook started");
    }

    public void Stop()
    {
        if (_ownThread) { StopOwnThread(); return; }
        IntPtr hook;
        lock (_sync)
        {
            hook = _hookId;
            _hookId = IntPtr.Zero;
        }
        if (hook == IntPtr.Zero) return;
        UnhookWindowsHookEx(hook);
        App.Logger?.Debug("Global mouse hook stopped");
    }

    // ---- Own-thread mode (ccp-bugs #1808) ----

    private void StartOwnThread()
    {
        HookRun run;
        lock (_sync)
        {
            if (_isDisposed || _unhookPending || _run != null) return;
            run = new HookRun();
            _run = run;
            var thread = new Thread(() => HookThreadMain(run)) { IsBackground = true, Name = "CCP mouse hook" };
            thread.Start();
        }
        // Start used to return with the hook in place; keep that for callers that look right away.
        run.Ready.Wait(1000);
    }

    private void StopOwnThread()
    {
        HookRun? run;
        uint tid;
        lock (_sync)
        {
            run = _run;
            _run = null;
            if (run == null) return;
            run.StopRequested = true;
            tid = run.ThreadId;
        }
        // Non-blocking: safe from the hook callback itself and from a stalled UI thread.
        if (tid != 0) PostThreadMessage(tid, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
    }

    private void HookThreadMain(HookRun run)
    {
        IntPtr hook = IntPtr.Zero;
        IntPtr timer = IntPtr.Zero;
        try
        {
            // Make this thread's message queue before its id is published, so a WM_QUIT posted
            // by Stop always has somewhere to land.
            PeekMessage(out _, IntPtr.Zero, 0, 0, PM_NOREMOVE);
            lock (_sync)
            {
                run.ThreadId = GetCurrentThreadId();
                if (run.StopRequested) return;
            }

            try { HookThreadStarted?.Invoke(); }
            catch (Exception ex) { App.Logger?.Debug("Mouse hook thread start: {E}", ex.Message); }

            hook = InstallOnThisThread();
            Volatile.Write(ref _lastEventTick, Environment.TickCount64);
            GetCursorPos(out _watchCursor);
            timer = SetTimer(IntPtr.Zero, IntPtr.Zero, (uint)WatchdogMs, IntPtr.Zero);
            App.Logger?.Debug("Global mouse hook started on its own thread (installed={Ok})", hook != IntPtr.Zero);
            run.Ready.Set();

            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == WM_TIMER && msg.hwnd == IntPtr.Zero && msg.wParam == timer)
                {
                    hook = Watchdog(hook);
                    continue;
                }
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        catch (Exception ex)
        {
            App.Logger?.Warning("Mouse hook thread: {E}", ex.Message);
        }
        finally
        {
            run.Ready.Set();
            if (timer != IntPtr.Zero) KillTimer(IntPtr.Zero, timer);
            if (hook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(hook);
                Interlocked.CompareExchange(ref _hookId, IntPtr.Zero, hook);
                App.Logger?.Debug("Global mouse hook stopped (own thread)");
            }
            try { HookThreadExiting?.Invoke(); }
            catch (Exception ex) { App.Logger?.Debug("Mouse hook thread exit: {E}", ex.Message); }
        }
    }

    private IntPtr InstallOnThisThread()
    {
        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule!;
        var hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(curModule.ModuleName), 0);
        if (hook == IntPtr.Zero)
            App.Logger?.Warning("Global mouse hook failed to install (win32 {Code})", Marshal.GetLastWin32Error());
        else
            _hookId = hook;
        return hook;
    }

    /// <summary>HOOK THREAD, once a second, a safety net: if the pointer moved and the hook heard
    /// nothing, reinstall it. One cursor read per look; nothing else runs unless it fires.</summary>
    private IntPtr Watchdog(IntPtr hook)
    {
        if (!GetCursorPos(out var cur)) return hook;
        bool moved = cur.X != _watchCursor.X || cur.Y != _watchCursor.Y;
        _watchCursor = cur;
        long now = Environment.TickCount64;
        if (!ShouldReinstall(moved, now - Volatile.Read(ref _lastEventTick), now - _lastReinstallTick)) return hook;

        _lastReinstallTick = now;
        if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);   // false when Windows already took it
        Interlocked.CompareExchange(ref _hookId, IntPtr.Zero, hook);
        var fresh = InstallOnThisThread();
        Volatile.Write(ref _lastEventTick, now);
        App.Logger?.Information("Mouse hook went quiet while the pointer moved; reinstalled (ok={Ok})", fresh != IntPtr.Zero);
        return fresh;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        Volatile.Write(ref _lastEventTick, Environment.TickCount64);
        if (nCode >= 0)
        {
            if (wParam == (IntPtr)WM_RBUTTONDOWN || wParam == (IntPtr)WM_LBUTTONDOWN)
            {
                bool isRight = wParam == (IntPtr)WM_RBUTTONDOWN;
                bool swallow = false;
                try
                {
                    var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    var pt = new Point(info.pt.X, info.pt.Y);
                    var cb = isRight ? RightDown : LeftDown;
                    swallow = cb?.Invoke(pt) == true;
                }
                catch (Exception ex)
                {
                    App.Logger?.Debug("Mouse hook callback: {E}", ex.Message);
                }
                // Every DOWN re-decides its button's flag. A flag still set here is stale: its UP
                // never came through this hook (another hook ate it, or Windows skipped this one
                // on a callback timeout), and a button cannot go down twice without coming up.
                // Left set, it swallowed the NEXT click's UP, so every hook after this one never
                // heard that click let go: a quick click on a red bubble read as a hold.
                _swallow.Down(isRight, swallow);
                if (swallow) return (IntPtr)1;
            }
            else if (wParam == (IntPtr)WM_LBUTTONUP)
            {
                Notify(LeftUp, lParam);
                if (_swallow.Up(right: false))
                {
                    CompleteDeferredDisposeIfDrained();
                    return (IntPtr)1;
                }
            }
            else if (wParam == (IntPtr)WM_MOUSEMOVE)
            {
                // Never swallowed: a drag moves the picture, it does not steal the pointer.
                Notify(MouseMove, lParam);
            }
            else if (wParam == (IntPtr)WM_RBUTTONUP)
            {
                Notify(RightUp, lParam);
                if (_swallow.Up(right: true))
                {
                    CompleteDeferredDisposeIfDrained();
                    return (IntPtr)1;
                }
            }
        }
        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_isDisposed || _unhookPending) return;

            // A swallowed DOWN's matching UP may still be in flight - keep the hook installed
            // just long enough to swallow it (see the deferred-dispose field comment above).
            // No NEW swallows can start meanwhile: the decision callbacks are cleared here.
            if (_hookId != IntPtr.Zero && _swallow.Pending)
            {
                _unhookPending = true;
                RightDown = null;
                LeftDown = null;
                LeftUp = null;
                RightUp = null;
                MouseMove = null;
                _unhookFailsafe = new System.Threading.Timer(
                    static s => ((GlobalMouseHook)s!).CompleteDeferredDispose(),
                    this, UnhookFailsafeMs, System.Threading.Timeout.Infinite);
                return;
            }

            _isDisposed = true;
        }
        Stop();
    }

    /// <summary>Marshal the point and hand it to a notification-only callback, if one is attached.</summary>
    private static void Notify(Action<Point>? cb, IntPtr lParam)
    {
        if (cb == null) return;   // the whole cost when nothing is listening
        try
        {
            var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            cb(new Point(info.pt.X, info.pt.Y));
        }
        catch (Exception ex)
        {
            App.Logger?.Debug("Mouse hook notify: {E}", ex.Message);
        }
    }

    /// <summary>Hook message loop: finish a deferred dispose once no swallow remains pending.</summary>
    private void CompleteDeferredDisposeIfDrained()
    {
        if (_unhookPending && !_swallow.Pending)
            CompleteDeferredDispose();
    }

    /// <summary>
    /// Second half of a deferred <see cref="Dispose"/>: mark disposed, kill the failsafe and
    /// unhook. Reached from the hook callback (UP swallowed) or the failsafe timer (threadpool,
    /// UP never arrived) - whichever fires first wins; <see cref="Stop"/>'s exchange guarantees
    /// a single unhook either way. The unhook itself is posted to the dispatcher that installed
    /// the hook, which also keeps it out of the hook procedure's own stack frame.
    /// </summary>
    private void CompleteDeferredDispose()
    {
        lock (_sync)
        {
            if (_isDisposed) return;
            _isDisposed = true;
            _unhookPending = false;
            _unhookFailsafe?.Dispose();
            _unhookFailsafe = null;
        }

        // Own thread: Stop only posts a quit to the hook thread, safe from anywhere and never
        // waiting on a UI thread that may be the very thing stalled.
        if (_ownThread) { Stop(); return; }

        var disp = Application.Current?.Dispatcher;
        if (disp != null && !disp.HasShutdownStarted)
        {
            try { disp.BeginInvoke((Action)Stop); return; }
            catch { /* dispatcher torn down between checks - fall through */ }
        }
        Stop();
    }

    #region Win32 API

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn,
        IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string lpModuleName);

    private const uint WM_QUIT = 0x0012;
    private const uint WM_TIMER = 0x0113;
    private const uint PM_NOREMOVE = 0x0000;

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
        public uint lPrivate;
    }

    [DllImport("user32.dll")]
    private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref MSG lpMsg);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr SetTimer(IntPtr hWnd, IntPtr nIDEvent, uint uElapse, IntPtr lpTimerFunc);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool KillTimer(IntPtr hWnd, IntPtr uIDEvent);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    #endregion
}

/// <summary>Which UP a <see cref="GlobalMouseHook"/> still owes a swallow, one flag per button.
/// Plain so the rule has a test. Written on the hook's message loop; volatile because Dispose
/// reads <see cref="Pending"/> from another thread.</summary>
internal sealed class UpSwallowGate
{
    private volatile bool _left;
    private volatile bool _right;

    /// <summary>A DOWN came through. Its flag becomes exactly whether this DOWN was swallowed,
    /// whatever an earlier DOWN left: a flag still set here is stale, since a button cannot go
    /// down twice without coming up.</summary>
    public void Down(bool right, bool swallowed)
    {
        if (right) _right = swallowed;
        else _left = swallowed;
    }

    /// <summary>An UP came through. True when it must be swallowed; the flag is spent either way.</summary>
    public bool Up(bool right)
    {
        bool owed = right ? _right : _left;
        if (right) _right = false;
        else _left = false;
        return owed;
    }

    /// <summary>A swallowed DOWN is still waiting for its UP.</summary>
    public bool Pending => _left || _right;
}
