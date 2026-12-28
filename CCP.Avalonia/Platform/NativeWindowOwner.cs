using System;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>Native ownership without managed visibility coupling (WPF GWL_HWNDPARENT).</summary>
internal static class NativeWindowOwner
{
    // Headless tests record ownership requests; they must never touch the real desktop.
    internal static Func<Window, IPlatformHandle?>? HandleForTests;
    internal static Func<Window, Window?, bool>? SetForTests;
    internal static Func<Window, bool>? NativeVisibleForTests;
    internal static Action<Window>? ShowForTests;
    internal static Action<Window>? RaiseForTests;

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    internal static IPlatformHandle? HandleOf(Window window) =>
        HandleForTests is { } getHandle ? getHandle(window) : window.TryGetPlatformHandle();

    internal static bool Set(Window window, Window? owner)
    {
        var handle = HandleOf(window);
        try
        {
            if (X11Overlay.BackendOf(handle) != OverlayBackend.Win32)
                return false; // X11 ownership needs taskbar and minimize evidence on KWin and GNOME.
            if (SetForTests is { } test) return test(window, owner);
            var parent = owner is null ? IntPtr.Zero : HandleOf(owner)?.Handle ?? IntPtr.Zero;
            var pinned = Win32Overlay.IsTopmost(handle!.Handle); // a topmost owner takes the window along at once
            Marshal.SetLastPInvokeError(0);
            if (IntPtr.Size == 8) SetWindowLongPtr(handle!.Handle, -8, parent); // GWL_HWNDPARENT
            else SetWindowLong(handle!.Handle, -8, parent.ToInt32());
            var error = Marshal.GetLastPInvokeError();
            // Windows answers 1400 when an owner is taken away, although it is gone.
            if (parent == IntPtr.Zero) OwnedStaysAbove.NoteNativeOwner(window, null, pinned);
            if (error != 0) return false;
            // WPF WS_EX_APPWINDOW: ownership must not take away the player's taskbar entry.
            SetWindowLong(handle.Handle, -20, (GetWindowLong(handle.Handle, -20) | 0x40000) & ~0x80);
            SetWindowPos(handle.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x37); // frame changed, no move/size/z/activation
            // WPF EnsureTaskbarButton (ChaosWebViewHost.cs:1013,1831): re-owning a SHOWN window drops its button.
            if (OperatingSystem.IsWindows()) AddTaskbarButton(handle.Handle);
            if (parent != IntPtr.Zero)
            {
                SlotAboveOwner(handle.Handle, parent, window.Topmost, Views.AvatarTube.AvatarTubeWindow.Live);
                OwnedStaysAbove.NoteNativeOwner(window, owner, pinned);
            }
            return true;
        }
        catch (Exception ex)
        {
            Log.Debug("Native owner unavailable: {Kind}", ex.GetType().Name);
            return false;
        }
    }

    // WPF ApplyNativeOwner (ChaosWebViewHost.cs:1028-1054): sink any attached tube to main's
    // Z-order first, then slot above the attached visible tube (or main when none is visible)
    // without moving, resizing, activating, or reordering the owner, and re-assert Topmost.
    internal static void SlotAboveOwner(
        IntPtr hwnd,
        IntPtr parent,
        bool topmost,
        Views.AvatarTube.AvatarTubeWindow? tube,
        Func<IntPtr, bool>? isVisible = null,
        Func<IntPtr, IntPtr, bool>? restackAbove = null,
        Func<IntPtr, IntPtr, uint, bool>? setWindowPos = null)
    {
        if (hwnd == IntPtr.Zero || parent == IntPtr.Zero) return;
        try { tube?.SinkToMainZOrder(); }
        catch (Exception ex) { Log.Debug("Tube sink unavailable: {Kind}", ex.GetType().Name); }
        var pos = setWindowPos ?? ((h, after, flags) => SetWindowPos(h, after, 0, 0, 0, 0, flags));
        var tubeHandle = tube?.AttachedHandleOrZero ?? IntPtr.Zero;
        if (tubeHandle != IntPtr.Zero && tubeHandle != hwnd && (isVisible ?? IsWindowVisible)(tubeHandle))
            (restackAbove ?? Win32Overlay.RestackAbove)(hwnd, tubeHandle);
        else
            pos(hwnd, parent, 0x213);
        if (topmost) pos(hwnd, new IntPtr(-1), 0x213); // HWND_TOPMOST
    }

    // WPF ChaosWebViewHost.BringToFront (:836-838): slotting above the panel lands under any window
    // already there, so pulse topmost (no move/size/activation, no owner reorder) to surface it.
    internal static void Raise(Window window)
    {
        if (RaiseForTests is { } test) { test(window); return; }
        var handle = window.TryGetPlatformHandle();
        if (X11Overlay.BackendOf(handle) != OverlayBackend.Win32) return;
        try
        {
            SetWindowPos(handle!.Handle, new IntPtr(-1), 0, 0, 0, 0, 0x213); // HWND_TOPMOST
            if (!window.Topmost) SetWindowPos(handle.Handle, new IntPtr(-2), 0, 0, 0, 0, 0x213); // HWND_NOTOPMOST
            OwnedStaysAbove.CheckNow(window);
        }
        catch (Exception ex) { Log.Debug("Native raise unavailable: {Kind}", ex.GetType().Name); }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void AddTaskbarButton(IntPtr hwnd)
    {
        try
        {
            var list = (ITaskbarList)new TaskbarListCoClass();
            list.HrInit();
            list.AddTab(hwnd);
        }
        catch (Exception ex) { Log.Debug("Taskbar button unavailable: {Kind}", ex.GetType().Name); }
    }

    [ComImport, Guid("56FDF342-FD6D-11d0-958A-006097C9A090"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList
    {
        void HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
    }

    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
    private class TaskbarListCoClass { }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetControllerVisible(IntPtr controller, int visible);

    // WPF KickRenderVisibility: restore the WebView2 controller after a vetoed hide.
    internal static void ResyncRenderVisibility(Window window, IPlatformHandle? webHandle)
    {
        if (!OperatingSystem.IsWindows() || !window.IsVisible || window.WindowState == WindowState.Minimized ||
            window.TryGetPlatformHandle() is not { } hwnd || !IsWindowVisible(hwnd.Handle) ||
            webHandle is null) return;
        // The composition adapter has a controller but no HWND child to bounce.
        var child = X11Overlay.BackendOf(webHandle) == OverlayBackend.Win32 ? webHandle.Handle : IntPtr.Zero;
        ResyncWebView((webHandle as IWindowsWebView2PlatformHandle)?.CoreWebView2Controller ?? IntPtr.Zero, child, controller =>
        {
            var slot = Marshal.ReadIntPtr(Marshal.ReadIntPtr(controller), 4 * IntPtr.Size);
            Marshal.ThrowExceptionForHR(Marshal.GetDelegateForFunctionPointer<SetControllerVisible>(slot)(controller, 1));
        }, (h, command) => ShowWindow(h, command));
    }

    internal static void ResyncWebView(IntPtr controller, IntPtr child, Action<IntPtr> setVisible, Action<IntPtr, int> show)
    {
        if (controller != IntPtr.Zero)
        {
            try { setVisible(controller); return; }
            catch (Exception ex) { Log.Debug("WebView visibility resync unavailable: {Kind}", ex.GetType().Name); }
        }
        if (child == IntPtr.Zero) return;
        try
        {
            show(child, 0); // SW_HIDE
            show(child, 8); // SW_SHOWNA
        }
        catch (Exception ex) { Log.Debug("WebView visibility bounce unavailable: {Kind}", ex.GetType().Name); }
    }

    internal static bool RepairVisibility(Window window)
    {
        // WPF ChaosWebViewHost.cs:1106-1110: deliberate hide/minimize is not a cascade to heal.
        if (!window.IsVisible || window.WindowState == WindowState.Minimized) return false;
        var handle = window.TryGetPlatformHandle();
        bool win32 = X11Overlay.BackendOf(handle) == OverlayBackend.Win32;
        bool nativeVisible = NativeVisibleForTests?.Invoke(window)
            ?? (win32 && IsWindowVisible(handle!.Handle));
        if (nativeVisible) return false;
        if (ShowForTests is { } show) { show(window); return true; }
        if (SetForTests is not null || !win32) return false;
        ShowWindow(handle!.Handle, 8); // SW_SHOWNA
        return IsWindowVisible(handle.Handle);
    }
}
