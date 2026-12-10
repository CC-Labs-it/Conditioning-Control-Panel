using System;
using System.Runtime.InteropServices;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>WPF GlobalMouseHook's non-consuming left-down path. Installed on the UI thread.
/// <see cref="StartSwallowing"/> is the one consuming case: Super Scrawl's slam (WPF
/// BouncingTextService.OnScrawlDown returns true to eat the press), Windows only.</summary>
internal sealed class GazeDriftMouseHook : IDisposable
{
    private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("kernel32.dll", CharSet = CharSet.Auto)] private static extern IntPtr GetModuleHandle(string? name);
    private readonly Action<int, int>? _click;
    private readonly Func<int, int, bool>? _swallow;
    private readonly HookProc _proc;
    private IntPtr _hook;

    private GazeDriftMouseHook(Action<int, int>? click, Func<int, int, bool>? swallow) { _click = click; _swallow = swallow; _proc = Callback; }
    private static bool _failed;
    internal static bool Available() => !_failed && (OperatingSystem.IsWindows() || X11GazeDriftMouseHook.Available());
    internal static IDisposable? Start(Action<int, int> click)
    {
        if (!OperatingSystem.IsWindows())
        {
            var listener = X11GazeDriftMouseHook.Start(click);
            _failed = listener == null;
            return listener;
        }
        var hook = new GazeDriftMouseHook(click, null);
        hook._hook = SetWindowsHookEx(14, hook._proc, GetModuleHandle(null), 0);
        _failed = hook._hook == IntPtr.Zero;
        return _failed ? null : hook;
    }

    /// <summary>Windows: a low-level hook whose left press is eaten when <paramref name="down"/> (desktop px)
    /// says so, as WPF's GlobalMouseHook.LeftDown returning true. Installed on the UI thread, so the
    /// predicate runs there inside the hook: it must decide quickly and post any work. Elsewhere null:
    /// XInput2 can only watch, so Linux takes the press through an input region instead.</summary>
    internal static IDisposable? StartSwallowing(Func<int, int, bool> down)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var hook = new GazeDriftMouseHook(null, down);
        hook._hook = SetWindowsHookEx(14, hook._proc, GetModuleHandle(null), 0);
        return hook._hook == IntPtr.Zero ? null : hook;
    }

    private IntPtr Callback(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0 && message == (IntPtr)0x0201)
        {
            try
            {
                int x = Marshal.ReadInt32(data), y = Marshal.ReadInt32(data, 4);
                if (_swallow != null) { if (_swallow(x, y)) return (IntPtr)1; }
                else _click?.Invoke(x, y);
            }
            catch { }
        }
        return CallNextHookEx(_hook, code, message, data);
    }
    public void Dispose()
    {
        if (_hook == IntPtr.Zero) return;
        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    private struct PointInt { public int X, Y; }
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(PointInt p);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);

    /// <summary>WPF BouncingTextService.ProbeClickTarget: who would get a click at this desktop px, one of our
    /// windows, and is it click-through (WS_EX_TRANSPARENT)? Unsure means ours and not click-through, so the
    /// click goes through.</summary>
    internal static (bool Ours, bool ClickThrough) ProbeClickTarget(int x, int y)
    {
        if (!OperatingSystem.IsWindows()) return (true, false);
        try
        {
            var root = GetAncestor(WindowFromPoint(new PointInt { X = x, Y = y }), 2 /* GA_ROOT */);
            if (root == IntPtr.Zero) return (false, false);
            GetWindowThreadProcessId(root, out uint pid);
            return (pid == (uint)Environment.ProcessId, (GetWindowLong(root, -20 /* GWL_EXSTYLE */) & 0x20 /* WS_EX_TRANSPARENT */) != 0);
        }
        catch { return (true, false); }
    }
}
