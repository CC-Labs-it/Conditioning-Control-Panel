using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Input;
using System.Windows.Threading;

namespace ConditioningControlPanel.Services;

/// <summary>
/// Global keyboard hook to capture key presses system-wide (even when minimized)
///
/// <para>Own-thread mode (<c>new GlobalKeyboardHook(ownThread: true)</c>, the panic hook): a
/// WH_KEYBOARD_LL hook is called on the message loop of the thread that installed it. Installed on
/// the UI thread, a UI stall longer than LowLevelHooksTimeout makes Windows drop the hook silently
/// and nothing reinstalls it, so one freeze could leave the panic key dead for the rest of the
/// session (ccp-bugs #1823, the #616/#617 family). In own-thread mode the hook lives on its own
/// background thread with its own message loop, the same shape as <see cref="GlobalMouseHook"/>'s
/// own-thread mode. The callback there only decides swallow or pass from state it can read without
/// the dispatcher (the Lockdown system-key rule, <see cref="ShouldSuppressSystemKey"/>) and posts
/// every key event, in order, to the dispatcher of the thread that called <see cref="Start"/> at
/// Send priority, so every subscriber still runs on the UI thread exactly as before.</para>
/// </summary>
public class GlobalKeyboardHook : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYUP = 0x0105;

    // Written on the hook thread in own-thread mode and read from any thread (IsInstalled), so
    // every access goes through Volatile / Interlocked.
    private IntPtr _hookId = IntPtr.Zero;
    private readonly LowLevelKeyboardProc _proc;
    private bool _isDisposed;

    private readonly bool _ownThread;
    private readonly object _sync = new();
    private HookRun? _run;
    // The dispatcher own-thread events are posted to: the one of the thread that called Start.
    private volatile Dispatcher? _owner;

    /// <summary>One run of the own-thread hook. Stop flags it; the thread reads the flag after it
    /// publishes its id, so a Stop that races the thread's start is never lost.</summary>
    private sealed class HookRun
    {
        public uint ThreadId;
        public bool StopRequested;
        public int InstallError;
        public readonly ManualResetEventSlim Ready = new(false);
        public readonly ManualResetEventSlim Exited = new(false);
    }

    public event Action<Key>? KeyPressed;
    public event Action<Key, int>? KeyPressedWithVkCode;

    /// <summary>A key came up. Only the leash's hold-to-cut listens (a held key is one press).</summary>
    public event Action<Key>? KeyReleased;

    /// <summary>True while the WH_KEYBOARD_LL hook is actually installed. Lockdown
    /// checks this after arming suppression — SetWindowsHookEx can fail (hook quota,
    /// security software) and suppression on a hook that isn't there blocks nothing.</summary>
    public bool IsInstalled => Volatile.Read(ref _hookId) != IntPtr.Zero;

    // Read by the hook callback, which runs on the hook thread in own-thread mode.
    private volatile bool _suppressSystemKeys;

    /// <summary>
    /// When true, suppresses system keys (Win, Alt+Tab, Alt+F4, Escape) for lockdown mode.
    /// Setting this true also installs the hook if it isn't running: the hook is only
    /// started at launch when the panic key or keyword triggers need it, so lockdown on a
    /// machine with both disabled would otherwise flip this flag on a hook that never
    /// existed and no key would actually be blocked. While true, Stop() is refused so a
    /// feature toggle can't uninstall the hook out from under an active lockdown.
    /// </summary>
    public bool SuppressSystemKeys
    {
        get => _suppressSystemKeys;
        set
        {
            _suppressSystemKeys = value;
            if (value) Start();
        }
    }

    public GlobalKeyboardHook() : this(ownThread: false) { }

    /// <param name="ownThread">True: install the hook on a dedicated background thread and post
    /// every key event to the starting thread's dispatcher (see the class remarks). False: install
    /// on the calling thread and raise the events inside the callback, as before.</param>
    public GlobalKeyboardHook(bool ownThread)
    {
        _proc = HookCallback;
        _ownThread = ownThread;
    }

    /// <summary>The native id of the own-thread hook thread, 0 when none runs (tests).</summary>
    internal uint HookThreadId { get { lock (_sync) return _run?.ThreadId ?? 0; } }

    /// <summary>
    /// Pure: does Lockdown swallow this key-down? Windows keys; the Alt app-switch/close combos ONLY
    /// (WM_SYSKEYDOWN = Alt held): Alt+Tab, Alt+F4, Alt+Esc; and Ctrl+Esc (Start menu), which also
    /// covers Ctrl+Shift+Esc (Task Manager). Not every WM_SYSKEYDOWN or Alt press (#338: that killed
    /// legitimate Alt shortcuts in every program) and never bare Esc (#680: that ate every plain
    /// Escape system-wide and starved CCP's own handlers of it).
    /// NOTE: Ctrl+Alt+Del is kernel-level and cannot be hooked — intentional safety valve.
    /// </summary>
    internal static bool ShouldSuppressSystemKey(int vkCode, bool sysKeyDown, bool ctrlDown)
    {
        // Windows keys (LWin=0x5B, RWin=0x5C)
        if (vkCode == 0x5B || vkCode == 0x5C) return true;
        // Alt+Tab (0x09), Alt+F4 (0x73), Alt+Esc (0x1B)
        if (sysKeyDown && (vkCode == 0x09 || vkCode == 0x73 || vkCode == 0x1B)) return true;
        // Ctrl+Esc (opens Start menu) and Ctrl+Shift+Esc (direct Task Manager shortcut)
        if (vkCode == 0x1B && ctrlDown) return true;
        return false;
    }

    public void Start()
    {
        if (_ownThread) { StartOwnThread(); return; }
        if (IsInstalled) return;
        var hook = SetHook(_proc);
        Volatile.Write(ref _hookId, hook);
        if (hook == IntPtr.Zero)
        {
            ReportInstallFailed(Marshal.GetLastWin32Error());
        }
        else
        {
            App.Logger?.Debug("Global keyboard hook started");
            // #616/#617/#621/#622/#623 context: this is a WH_KEYBOARD_LL hook, which Windows
            // delivers to the message loop of the INSTALLING thread — the WPF UI thread. Two
            // consequences the reports depend on: (1) while the UI thread is wedged the panic key
            // is physically undeliverable, and (2) Windows silently un-registers a low-level hook
            // whose callback exceeds LowLevelHooksTimeout (default 300ms), and nothing here ever
            // reinstalls it — so a single long stall can kill the panic key for the rest of the
            // session even after the app recovers. The panic hook uses own-thread mode for that
            // reason. Recorded so a report's trace shows exactly when the hook existed.
            VideoDiag.Log("PANIC", "global keyboard hook installed (WH_KEYBOARD_LL, delivered on the UI thread)");
        }
    }

    private static void ReportInstallFailed(int win32)
    {
        App.Logger?.Error("Global keyboard hook failed to install (win32 error {Code})", win32);
        VideoDiag.Log("PANIC", $"global keyboard hook FAILED to install (win32 {win32}) - the panic key cannot work");
    }

    public void Stop()
    {
        if (_suppressSystemKeys)
        {
            App.Logger?.Debug("Global keyboard hook Stop() ignored - system key suppression (lockdown) active");
            return;
        }
        if (_ownThread) { StopOwnThread(); return; }
        var hook = Interlocked.Exchange(ref _hookId, IntPtr.Zero);
        if (hook == IntPtr.Zero) return;
        UnhookWindowsHookEx(hook);
        App.Logger?.Debug("Global keyboard hook stopped");
        VideoDiag.Log("PANIC", "global keyboard hook uninstalled");
    }

    // ---- Own-thread mode ----

    private void StartOwnThread()
    {
        HookRun run;
        lock (_sync)
        {
            if (_run != null) return;
            // Events go where they always went: the thread that installs the hook.
            _owner = Dispatcher.FromThread(Thread.CurrentThread) ?? System.Windows.Application.Current?.Dispatcher;
            run = new HookRun();
            _run = run;
            // Highest: the callback is a few reads and a post, and it must answer inside
            // LowLevelHooksTimeout even when the PC is busy.
            var thread = new Thread(() => HookThreadMain(run))
            {
                IsBackground = true,
                Name = "CCP keyboard hook",
                Priority = ThreadPriority.Highest,
            };
            thread.Start();
        }
        // Start used to return with the hook in place (Lockdown and the lock cards read
        // IsInstalled right after), so wait for the thread to report.
        run.Ready.Wait(2000);
        if (!IsInstalled)
        {
            ReportInstallFailed(run.InstallError);
            return;
        }
        App.Logger?.Debug("Global keyboard hook started on its own thread");
        VideoDiag.Log("PANIC", "global keyboard hook installed (WH_KEYBOARD_LL, on its own thread; keys posted to the UI thread)");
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
        if (tid != 0) PostThreadMessage(tid, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        // Never waits on the UI thread: the hook thread only unhooks and ends. Bounded anyway, and
        // IsInstalled reads false once this returns, as it did before.
        run.Exited.Wait(1000);
        App.Logger?.Debug("Global keyboard hook stopped");
        VideoDiag.Log("PANIC", "global keyboard hook uninstalled");
    }

    private void HookThreadMain(HookRun run)
    {
        IntPtr hook = IntPtr.Zero;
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

            hook = SetHook(_proc);
            if (hook == IntPtr.Zero)
            {
                run.InstallError = Marshal.GetLastWin32Error();
                return;
            }
            Volatile.Write(ref _hookId, hook);
            run.Ready.Set();

            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        catch (Exception ex)
        {
            App.Logger?.Warning("Keyboard hook thread: {E}", ex.Message);
        }
        finally
        {
            if (hook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(hook);
                Interlocked.CompareExchange(ref _hookId, IntPtr.Zero, hook);
            }
            // A run whose install failed clears itself, so a later Start tries again (as the
            // calling-thread mode always did).
            lock (_sync) { if (_run == run) _run = null; }
            run.Ready.Set();
            run.Exited.Set();
        }
    }

    /// <summary>Tests: where own-thread events are posted.</summary>
    internal void SetOwnerForTests(Dispatcher dispatcher) => _owner = dispatcher;

    /// <summary>
    /// HOOK THREAD (own-thread mode): hands one key event to the owner's dispatcher and returns at
    /// once. Send priority keeps the old order: the old callback ran on the UI thread's pump ahead
    /// of every queued item, and a posted message is still taken ahead of the key's own input
    /// message, so the handlers see the press before any window does. Posts are FIFO at one
    /// priority, so down, repeats and up arrive in the order they happened.
    /// </summary>
    internal void Post(int vkCode, bool down)
    {
        if (down ? KeyPressed == null && KeyPressedWithVkCode == null : KeyReleased == null) return;
        var owner = _owner;
        if (owner == null || owner.HasShutdownStarted) return;
        try { owner.BeginInvoke(DispatcherPriority.Send, new Action(() => Raise(vkCode, down))); }
        catch { /* a dispatcher shutting down: nothing left to tell */ }
    }

    /// <summary>Raises the events for one key event on the calling thread.</summary>
    private void Raise(int vkCode, bool down)
    {
        var key = KeyInterop.KeyFromVirtualKey(vkCode);
        if (!down)
        {
            try { KeyReleased?.Invoke(key); } catch { }
            return;
        }
        try
        {
            KeyPressed?.Invoke(key);
            KeyPressedWithVkCode?.Invoke(key, vkCode);
        }
        catch (Exception ex)
        {
            App.Logger?.Error("Error in keyboard hook callback: {Error}", ex.Message);
        }
    }

    private static void NotifySuppressedSystemKey()
    {
        // Possession tripwire. NotifyEscapeAttempt is a throttled dictionary bump plus a
        // BeginInvoke onto the UI thread, and it no-ops entirely when lockdown is not running.
        try { App.Lockdown?.NotifyEscapeAttempt(Services.Possession.EscapeKinds.SystemKey); }
        catch { /* never let the haunt break key suppression */ }
    }

    private IntPtr SetHook(LowLevelKeyboardProc proc)
    {
        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule!;
        return SetWindowsHookEx(WH_KEYBOARD_LL, proc,
            GetModuleHandle(curModule.ModuleName), 0);
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && (wParam == (IntPtr)WM_KEYUP || wParam == (IntPtr)WM_SYSKEYUP))
        {
            if (_ownThread) Post(Marshal.ReadInt32(lParam), down: false);
            else Raise(Marshal.ReadInt32(lParam), down: false);
        }
        if (nCode >= 0 && (wParam == (IntPtr)WM_KEYDOWN || wParam == (IntPtr)WM_SYSKEYDOWN))
        {
            int vkCode = Marshal.ReadInt32(lParam);

            // Lockdown mode: suppress system/escape keys. GetAsyncKeyState is the global key
            // state, safe from any thread; it is only asked for Escape, as before.
            if (_suppressSystemKeys
                && ShouldSuppressSystemKey(vkCode,
                    sysKeyDown: wParam == (IntPtr)WM_SYSKEYDOWN,
                    ctrlDown: vkCode == 0x1B && GetAsyncKeyState(0x11) < 0))
            {
                // A suppressed key never reaches CCP's own handlers either (it never did).
                if (_ownThread)
                {
                    // The tripwire's counters live on the UI thread: post it there, never run it here.
                    var owner = _owner;
                    if (owner != null && !owner.HasShutdownStarted)
                    {
                        try { owner.BeginInvoke(DispatcherPriority.Send, new Action(NotifySuppressedSystemKey)); }
                        catch { }
                    }
                }
                else
                {
                    NotifySuppressedSystemKey();
                }
                return (IntPtr)1;
            }

            if (_ownThread) Post(vkCode, down: true);
            else Raise(vkCode, down: true);
        }
        return CallNextHookEx(Volatile.Read(ref _hookId), nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _suppressSystemKeys = false; // allow Stop() during shutdown even mid-lockdown
        Stop();
    }

    #region Win32 API

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn,
        IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string lpModuleName);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private const uint WM_QUIT = 0x0012;
    private const uint PM_NOREMOVE = 0x0000;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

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

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    #endregion
}
