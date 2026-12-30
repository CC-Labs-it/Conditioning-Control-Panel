using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Services;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// The Windows half of <see cref="X11Overlay"/>, reached only through its entry points when the
/// window's platform handle is an "HWND" - callers never see this class. Same bits the WPF head
/// sets on every desktop overlay (ConditioningControlPanel/Services/Notifications/OverlayService.cs:1415,
/// Services/Flash/FlashService.cs:4614 ApplyClickability, :4838 ForceTopmost):
/// WS_EX_LAYERED|WS_EX_TOOLWINDOW always, WS_EX_TRANSPARENT|WS_EX_NOACTIVATE normally toggled together with
/// click-through (as Chaos/ChaosOverlayWindow.xaml.cs:1073-1076 does, so an interactive mode can
/// take focus), HWND_TOPMOST via SetWindowPos.
///
/// <para><b>Why a style callback and not just SetWindowLong.</b> Avalonia 12.1.2's Win32
/// <c>WindowImpl.UpdateWindowProperties</c> rebuilds GWL_EXSTYLE from scratch (EDGE | NOREDIRECTIONBITMAP
/// | APPWINDOW) whenever ShowInTaskbar, decorations, resizability or window state change, which would
/// silently drop our bits. <see cref="Win32Properties.AddWindowStylesCallback"/> is its sanctioned hook
/// into that rebuild, so the bits survive it.</para>
///
/// <para><b>Opacity is the layered alpha</b> (SetLayeredWindowAttributes/LWA_ALPHA), the twin of
/// X11's _NET_WM_WINDOW_OPACITY: DWM applies it, the app never re-renders. Avalonia never sets
/// WS_EX_LAYERED itself (it uses DirectComposition + NOREDIRECTIONBITMAP), so nothing competes for it.
/// A freshly layered window stays invisible until its attributes are set once, hence the 255 below.</para>
/// </summary>
internal static class Win32Overlay
{
    private const int GwlExStyle = -20;
    internal const uint WsExTopmost = 0x8, WsExTransparent = 0x20, WsExToolWindow = 0x80,
        WsExLayered = 0x80000, WsExNoActivate = 0x08000000;
    internal const uint OverlayBits = WsExLayered | WsExToolWindow;
    private const uint ClickThroughBits = WsExTransparent | WsExNoActivate;
    private const uint LwaAlpha = 2;
    private const uint SwpNoSize = 0x1, SwpNoMove = 0x2, SwpNoActivate = 0x10;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] internal static extern uint GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern uint SetWindowLong(IntPtr hwnd, int index, uint value);
    [DllImport("user32.dll")] private static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint colorKey, out byte alpha, out uint flags);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint colorKey, byte alpha, uint flags);
    [DllImport("user32.dll", EntryPoint = "SetWindowPos")] private static extern bool SetWindowPosNative(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    // Preview bug 54. Every window here that stays off the taskbar shares one hidden owner, so a z-order call on one of
    // them made Windows restack the whole group behind it, the lock cards included: a raised effect window was followed
    // by the cards. SWP_NOOWNERZORDER moves the one window and leaves the group where it is.
    private static bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags) =>
        SetWindowPosNative(hwnd, after, x, y, cx, cy, OneWindowOnly(flags));

    /// <summary>Preview bug 55. A window that changes monitor scale without changing its pixel size gets no WM_SIZE,
    /// so Avalonia keeps the client size it worked out at the old scale and lays the content out into part of the
    /// window. One pixel off and back sends two real size messages, which makes it read the size again. Windows only;
    /// false when there is nothing to do.</summary>
    internal static bool RefreshClientSize(TopLevel window)
    {
        if (!OperatingSystem.IsWindows() || window.TryGetPlatformHandle() is not { HandleDescriptor: "HWND", Handle: var hwnd }) return false;
        if (!GetWindowRect(hwnd, out var r)) return false;
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (w <= 1 || h <= 1) return false;
        const uint keep = SwpNoMove | SwpNoZOrder | SwpNoActivate;
        return SetWindowPosNative(hwnd, IntPtr.Zero, 0, 0, w - 1, h, keep) && SetWindowPosNative(hwnd, IntPtr.Zero, 0, 0, w, h, keep);
    }

    // A fullscreen HWND can keep the first monitor's DIP size when Windows sends WM_DPICHANGED
    // during Show. Read the actual rectangle before repairing it, without changing focus or stacking.
    internal static void FitVideoScreen(TopLevel window, global::Avalonia.PixelRect target, double scale)
    {
        if (!OperatingSystem.IsWindows() || window.TryGetPlatformHandle() is not { HandleDescriptor: "HWND", Handle: var hwnd }
            || !GetWindowRect(hwnd, out var r)) return;
        var current = new global::Avalonia.PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        if (ResizeVideoScreen(hwnd, current, target)) return;
        if (Math.Abs(window.RenderScaling - scale) < 0.01
            && (Math.Abs(window.ClientSize.Width * scale - target.Width) > 1.5
                || Math.Abs(window.ClientSize.Height * scale - target.Height) > 1.5))
            RefreshClientSize(window);
    }

    internal static bool ResizeVideoScreen(IntPtr hwnd, global::Avalonia.PixelRect current, global::Avalonia.PixelRect target) =>
        target.Width > 0 && target.Height > 0 && current != target &&
        PositionWindow(hwnd, IntPtr.Zero, target.X, target.Y, target.Width, target.Height, SwpNoZOrder | SwpNoActivate);

    /// <summary>The flags of a z-order call with SWP_NOOWNERZORDER added; a call that changes no z-order is left alone.</summary>
    internal static uint OneWindowOnly(uint flags) => (flags & SwpNoZOrder) != 0 ? flags : flags | SwpNoOwnerZOrder;

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr hwnd, int command);
    // WPF Compositor/OverlayCaptureAffinity.cs:48-59; unavailable exclusion fails closed.
    internal static uint CaptureAffinity(bool allowCapture) => allowCapture ? 0u : ExcludeFromCapture;
    internal static bool SetCaptureAffinity(TopLevel window, uint affinity)
    {
        if (!OperatingSystem.IsWindows() || window.TryGetPlatformHandle() is not { HandleDescriptor: "HWND" } h || h.Handle == IntPtr.Zero) return affinity == 0;
        try { return SetWindowDisplayAffinity(h.Handle, affinity) || affinity == 0; }
        catch (Exception ex) { Serilog.Log.Debug(ex, "Brain Drain capture affinity failed"); return affinity == 0; }
    }


    // DWM can cloak our window without waiting for its owner to process a window message.
    // The async requests finish the normal hide and unpin if the dispatcher recovers.
    internal static int ReleaseWedgedWindow(IntPtr hwnd)
    {
        int cloak = 1;
        int result = DwmSetWindowAttribute(hwnd, 13 /* DWMWA_CLOAK */, ref cloak, sizeof(int));
        if (result < 0) Serilog.Log.Warning("Video wedge: DWM cloak failed: {HResult}", result);
        SetWindowPos(hwnd, new IntPtr(-2), 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | 0x4000);
        ShowWindowAsync(hwnd, 0);
        return result;
    }

    // Native call seam: tests verify HWND_NOTOPMOST and the no-activation flags on Linux too.
    internal static Func<IntPtr, IntPtr, int, int, int, int, uint, bool> PositionWindow = SetWindowPos;

    // WPF ChaosWindowZ.cs:47-53: unpinned windows leave the topmost band.
    internal static bool SetStacking(IntPtr hwnd, bool topmost) =>
        PositionWindow(hwnd, new IntPtr(topmost ? -1 : -2), 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);

    [DllImport("user32.dll")] internal static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetTopWindow(IntPtr hwnd);

    internal static bool SlotAboveVideo(IntPtr card, IReadOnlyList<(IntPtr, IntPtr)> videos)
    {
        if (videos.Count == 0) return true;
        var band = new List<IntPtr>();
        var seen = new HashSet<IntPtr>();
        for (var h = GetTopWindow(IntPtr.Zero); h != IntPtr.Zero && seen.Count < 1024 && seen.Add(h); h = GetWindow(h, 2 /* GW_HWNDNEXT */))
            if ((GetWindowLong(h, GwlExStyle) & WsExTopmost) != 0) band.Add(h);
        var slot = SubliminalOverVideo.ResolveSlot(band, videos, card, MonitorFromWindow(card, 2));
        return slot.Kind == SubliminalOverVideo.SlotKind.Keep || SetWindowPos(card,
            slot.Kind == SubliminalOverVideo.SlotKind.Below ? slot.InsertAfter : new IntPtr(-1),
            0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
    }

    // Win32 inserts BELOW hWndInsertAfter; a topmost anchor keeps the window in the topmost band.
    internal static bool StackBelow(IntPtr hwnd, IntPtr anchor) =>
        PositionWindow(hwnd, anchor, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);

    /// <summary>Lights Down (floating) on Windows, WPF <c>LightsDownOverlay.KeepBelow</c> (Services/Super/LightsDownOverlay.cs:180-199):
    /// walk the z-order from the top and, when the dim sits over any of <paramref name="above"/>, put it directly
    /// under the lowest of them. SetWindowPos is synchronous, so a move that succeeded is already Below; Unknown
    /// when the dim or one of the windows is not in the order (the Core guard refuses after two seconds of that).</summary>
    internal static ConditioningControlPanel.SuperCore.LightsDownStack StackUnder(IntPtr me, IReadOnlyList<IntPtr> above)
    {
        var topDown = new List<IntPtr>();
        var seen = new HashSet<IntPtr>();
        for (var h = GetTopWindow(IntPtr.Zero); h != IntPtr.Zero && seen.Count < 4096 && seen.Add(h); h = GetWindow(h, 2 /* GW_HWNDNEXT */))
            topDown.Add(h);
        return StackUnder(me, above, topDown, StackBelow);
    }

    internal static ConditioningControlPanel.SuperCore.LightsDownStack StackUnder(IntPtr me, IReadOnlyList<IntPtr> above,
        IReadOnlyList<IntPtr> topDown, Func<IntPtr, IntPtr, bool> insertBelow)
    {
        // LightsDownStackGuard.Order reads a bottom-to-top list, as X11's _NET_CLIENT_LIST_STACKING is.
        int n = topDown.Count;
        int BottomUp(IntPtr h) { int i = h == IntPtr.Zero ? -1 : IndexOf(topDown, h); return i < 0 ? -1 : n - 1 - i; }
        var at = new List<int>(above.Count);
        foreach (var a in above) at.Add(BottomUp(a));
        var order = ConditioningControlPanel.SuperCore.LightsDownStackGuard.Order(BottomUp(me), at, out var lowest);
        if (order != ConditioningControlPanel.SuperCore.LightsDownStack.Wrong) return order;
        return insertBelow(me, topDown[n - 1 - lowest])
            ? ConditioningControlPanel.SuperCore.LightsDownStack.Below
            : ConditioningControlPanel.SuperCore.LightsDownStack.Wrong;
    }

    /// <summary>Windows: <paramref name="window"/> stands under <paramref name="above"/>, but another program's window covers
    /// it there or its topmost bit is gone. Seats it directly under the lowest of them; our own windows between stay.</summary>
    internal static void Unbury(TopLevel window, IReadOnlyList<TopLevel> above)
    {
        if (!OperatingSystem.IsWindows() || window.TryGetPlatformHandle() is not { HandleDescriptor: "HWND", Handle: var me } || me == IntPtr.Zero
            || !GetWindowRect(me, out var mine)) return;
        var over = new List<IntPtr>(above.Count);
        foreach (var a in above) if (a.TryGetPlatformHandle() is { HandleDescriptor: "HWND", Handle: var h } && h != IntPtr.Zero) over.Add(h);
        var topDown = new List<IntPtr>();
        var seen = new HashSet<IntPtr>();
        for (var h = GetTopWindow(IntPtr.Zero); h != IntPtr.Zero && seen.Count < 4096 && seen.Add(h); h = GetWindow(h, 2 /* GW_HWNDNEXT */))
            topDown.Add(h);
        Unbury(me, over, topDown, !IsTopmost(me), h => IsWindowVisible(h) && GetWindowThreadProcessId(h, out var pid) != 0 && pid != Environment.ProcessId
            && GetWindowRect(h, out var r) && r.Left < mine.Right && r.Right > mine.Left && r.Top < mine.Bottom && r.Bottom > mine.Top
            && !(DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out var cloaked, sizeof(int)) == 0 && cloaked != 0), StackBelow);
    }

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    internal static bool Unbury(IntPtr me, IReadOnlyList<IntPtr> above, IReadOnlyList<IntPtr> topDown, bool lostTopmost,
        Func<IntPtr, bool> foreignOver, Func<IntPtr, IntPtr, bool> insertBelow)
    {
        int lowest = -1, at = IndexOf(topDown, me);
        foreach (var a in above) lowest = Math.Max(lowest, IndexOf(topDown, a));
        if (lowest < 0 || at <= lowest) return false;
        var buried = lostTopmost;
        for (int i = lowest + 1; i < at && !buried; i++) buried = foreignOver(topDown[i]);
        return buried && insertBelow(me, topDown[lowest]);
    }

    /// <summary>Seat a group of windows, in the order they already have, directly under the lowest of <paramref name="above"/>.</summary>
    internal static bool StackGroupUnder(IReadOnlyList<IntPtr> group, IReadOnlyList<IntPtr> above)
    {
        var topDown = new List<IntPtr>();
        var seen = new HashSet<IntPtr>();
        for (var h = GetTopWindow(IntPtr.Zero); h != IntPtr.Zero && seen.Count < 4096 && seen.Add(h); h = GetWindow(h, 2 /* GW_HWNDNEXT */))
            topDown.Add(h);
        return StackGroupUnder(group, above, topDown, StackBelow);
    }

    /// <summary>The order itself, shared with X11 and tests. A window already in its place is not touched, so a repeated
    /// pass moves nothing. False when none of <paramref name="above"/> is in the order: the caller raises instead.</summary>
    internal static bool StackGroupUnder(IReadOnlyList<IntPtr> group, IReadOnlyList<IntPtr> above,
        IReadOnlyList<IntPtr> topDown, Func<IntPtr, IntPtr, bool> insertBelow)
    {
        int lowest = -1;
        foreach (var a in above) lowest = Math.Max(lowest, IndexOf(topDown, a));
        if (lowest < 0) return false;
        var previous = topDown[lowest];
        int at = lowest;
        var ok = true;
        for (int i = 0; i < topDown.Count; i++)
        {
            var h = topDown[i];
            if (IndexOf(group, h) < 0) continue;
            if (i == at + 1) at = i;   // already right under the one before it
            else { ok &= insertBelow(h, previous); at = int.MaxValue - 1; }   // moved: every later one follows it
            previous = h;
        }
        return ok;
    }

    private static int IndexOf(IReadOnlyList<IntPtr> list, IntPtr h)
    {
        for (int i = 0; i < list.Count; i++) if (list[i] == h) return i;
        return -1;
    }

    /// <summary>The Windows half of <see cref="X11Overlay.RestackAbove"/>: z-order only, no activation, no
    /// geometry, no owner moves. Styles, click-through and focus are untouched.</summary>
    internal static bool Sink(IntPtr hwnd, Func<IntPtr, IntPtr, int, int, int, int, uint, bool>? position = null)
        => (position ?? SetWindowPos)(hwnd, new IntPtr(1), 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);

    // WPF ChaosTunnelService.EnforceBelowTunnel: move only a main window above the tunnel.
    internal static bool RestackBelow(IntPtr hwnd, IntPtr sibling) =>
        OperatingSystem.IsWindows() && IsWindow(hwnd) && IsWindow(sibling) && RestackBelow(hwnd, sibling,
            h => GetWindow(h, 3), (h, after, flags) => SetWindowPos(h, after, 0, 0, 0, 0, flags));

    internal static bool RestackBelow(IntPtr hwnd, IntPtr sibling, Func<IntPtr, IntPtr> previous, Func<IntPtr, IntPtr, uint, bool> position)
    {
        var h = sibling;
        for (int i = 0; i < 512 && (h = previous(h)) != IntPtr.Zero; i++)
            if (h == hwnd) return position(hwnd, sibling, SwpNoMove | SwpNoSize | SwpNoActivate | 0x200);
        return true;
    }

    internal static bool IsTopmost(IntPtr hwnd) => (GetWindowLong(hwnd, GwlExStyle) & WsExTopmost) != 0;

    /// <summary>Whether <paramref name="hwnd"/> sits anywhere above <paramref name="other"/> on the desktop.</summary>
    internal static bool IsAbove(IntPtr hwnd, IntPtr other)
    {
        var h = other;
        for (int i = 0; i < 2048 && (h = GetWindow(h, 3 /* GW_HWNDPREV */)) != IntPtr.Zero; i++)
            if (h == hwnd) return true;
        return false;
    }

    internal static bool RestackAbove(IntPtr hwnd, IntPtr sibling)
    {
        if (!OperatingSystem.IsWindows() || !IsWindow(hwnd) || !IsWindow(sibling)) return false;
        return RestackAbove(hwnd, sibling, h => GetWindow(h, 3 /* GW_HWNDPREV */),
            h => (GetWindowLong(h, GwlExStyle) & WsExTopmost) != 0,
            (h, after, flags) => SetWindowPos(h, after, 0, 0, 0, 0, flags));
    }

    // WPF AvatarTubeWindow.Windowing.cs:283-284 keeps the attached tube directly above main;
    // Win32 inserts BELOW hWndInsertAfter, so inserting after sibling would reverse RestackAbove.
    // Use the sibling's predecessor, without moving the sibling or its owner. Keep the sibling's topmost band at its boundary.
    internal static bool RestackAbove(IntPtr hwnd, IntPtr sibling, Func<IntPtr, IntPtr> previous,
        Func<IntPtr, bool> topmost, Func<IntPtr, IntPtr, uint, bool> position)
    {
        if (hwnd == IntPtr.Zero || sibling == IntPtr.Zero || hwnd == sibling) return false;
        var above = previous(sibling);
        var band = topmost(sibling);
        if (above == hwnd && topmost(hwnd) == band) return true;
        // WPF attached tubes must also shed stray TOPMOST (AvatarTubeWindow.Windowing.cs:277-284).
        if (above == IntPtr.Zero || topmost(above) != band)
            // NOTOPMOST is a no-op for an already non-topmost window. TOP raises it in that band.
            above = new IntPtr(band ? -1 : topmost(hwnd) ? -2 : 0);
        return position(hwnd, above, SwpNoMove | SwpNoSize | SwpNoActivate | 0x200 /* SWP_NOOWNERZORDER */);
    }

    // WPF excludes the layered show windows from the desktop blit. Avalonia's
    // CS_OWNDC host cannot use layering for that purpose; use display affinity.
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    [DllImport("user32.dll")] internal static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);
    [DllImport("dwmapi.dll")] private static extern int DwmIsCompositionEnabled([MarshalAs(UnmanagedType.Bool)] out bool enabled);
    internal const uint ExcludeFromCapture = 0x11;
    private static readonly ConditionalWeakTable<TopLevel, CaptureLayerLease> CaptureLeases = new();
    private static (bool Ok, uint Value) ReadAffinity(IntPtr hwnd) =>
        GetWindowDisplayAffinity(hwnd, out var value) ? (true, value) : (false, 0);
    internal static IDisposable? CaptureLayer(TopLevel window)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) ||
            DwmIsCompositionEnabled(out var composed) != 0 || !composed) return null;
        var handle = window.TryGetPlatformHandle();
        return handle?.HandleDescriptor == "HWND" && handle.Handle != IntPtr.Zero
            ? CaptureLayer(window, handle.Handle, ReadAffinity, SetWindowDisplayAffinity) : null;
    }
    internal static IDisposable? CaptureLayer(TopLevel window, IntPtr hwnd,
        Func<IntPtr, (bool Ok, uint Value)> read, Func<IntPtr, uint, bool> set)
    {
        if (CaptureLeases.TryGetValue(window, out _)) return null;
        // This app owns these three windows and has no other affinity writer. Readback
        // is unavailable for non-layered hosts; restore WDA_NONE when it is unknown.
        var before = read(hwnd);
        if (!set(hwnd, ExcludeFromCapture)) return null;
        var actual = read(hwnd);
        if (actual.Ok && actual.Value != ExcludeFromCapture)
        {
            set(hwnd, before.Ok ? before.Value : 0);
            return null;
        }
        var lease = new CaptureLayerLease(window, hwnd, before.Ok ? before.Value : 0, read, set);
        CaptureLeases.Add(window, lease);
        return lease;
    }
    internal static bool CaptureExcluded(TopLevel window, IntPtr hwnd) =>
        CaptureLeases.TryGetValue(window, out var lease) && lease.Excluded(hwnd);
    private sealed class CaptureLayerLease(TopLevel window, IntPtr hwnd, uint before,
        Func<IntPtr, (bool Ok, uint Value)> read, Func<IntPtr, uint, bool> set) : IDisposable
    {
        private bool _disposed;
        internal bool Excluded(IntPtr current)
        {
            if (_disposed || current != hwnd) return false;
            var value = read(hwnd);
            return !value.Ok || value.Value == ExcludeFromCapture;
        }
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true; CaptureLeases.Remove(window);
            var current = read(hwnd);
            if (window.TryGetPlatformHandle()?.Handle == hwnd && (!current.Ok || current.Value == ExcludeFromCapture))
                set(hwnd, before);
        }
    }

    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    internal static IReadOnlyList<BrainDrainKeepClear.BandEntry> VisibleOwnBand(IReadOnlyList<Window> windows)
    {
        var own = windows.Select(w => w.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero).ToHashSet();
        var band = new List<BrainDrainKeepClear.BandEntry>();
        int steps = 0;
        for (var h = GetTopWindow(IntPtr.Zero); h != IntPtr.Zero && steps++ < 1024; h = GetWindow(h, 2))
        {
            if ((GetWindowLong(h, GwlExStyle) & WsExTopmost) == 0) break;
            if (IsWindowVisible(h)) band.Add(new(h, own.Contains(h), false));
        }
        return band;
    }
    // Per window: whether it should currently be click-through, read by the style callback.
    private static readonly ConditionalWeakTable<TopLevel, StrongBox<bool>> Wanted = new();

    // Passive toasts (achievement / item unlock): WS_EX_NOACTIVATE even while they take clicks, as
    // WPF Helpers.PassiveToastWindow - click-to-dismiss must not hand them the foreground.
    private static readonly ConditionalWeakTable<TopLevel, object> Passive = new();
    // Subliminal opt-in: keep TRANSPARENT but clear NOACTIVATE, including on Avalonia rebuilds.
    private static readonly ConditionalWeakTable<TopLevel, object> FocusAllowed = new();
    private static bool AllowsFocus(TopLevel window) => FocusAllowed.TryGetValue(window, out _);
    internal static bool IsPassive(TopLevel window) => Passive.TryGetValue(window, out _);

    internal static uint Style(uint exStyle, bool clickThrough, bool passive = false, bool allowFocus = false)
        => (exStyle | OverlayBits) & ~ClickThroughBits
            | (clickThrough ? WsExTransparent : 0)
            | ((clickThrough && !allowFocus || passive) ? WsExNoActivate : 0);

    internal static bool SetClickThrough(TopLevel window, IntPtr hwnd, bool clickThrough)
    {
        if (!OperatingSystem.IsWindows()) return false;
        Track(window).Value = clickThrough;
        return Apply(hwnd, clickThrough, IsPassive(window), AllowsFocus(window));
    }

    /// <summary>Tool/no-activate/layered + the requested stacking band: the Windows form of an override-redirect overlay.</summary>
    internal static bool SetOverrideRedirect(TopLevel window, IntPtr hwnd, bool passive = false, bool topmost = true)
    {
        if (!OperatingSystem.IsWindows()) return false;
        if (passive) Passive.AddOrUpdate(window, Passive);
        return Apply(hwnd, Track(window).Value, IsPassive(window), AllowsFocus(window))
            && SetStacking(hwnd, topmost);
    }

    // WPF ChaosUnlockCardOverlay.cs:388-396: take clicks without activating or changing z-order.
    internal static bool SetPassive(TopLevel window, IntPtr hwnd)
    {
        Passive.AddOrUpdate(window, Passive);
        if (!OperatingSystem.IsWindows()) return false;
        return Apply(hwnd, Track(window).Value, true, AllowsFocus(window));
    }

    // Raise only: keep existing extended styles, including NOACTIVATE on interactive chrome.
    internal static bool Raise(IntPtr hwnd, Func<IntPtr, IntPtr, int, int, int, int, uint, bool>? setPosition = null)
        => (setPosition ?? SetWindowPos)(hwnd, new IntPtr(-1), 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);

    // WPF OverlayService.cs:3540-3541: check whether a live Win32 window lost WS_EX_TOPMOST.
    internal static bool LostTopmost(TopLevel window)
    {
        if (!OperatingSystem.IsWindows()) return false;
        return window.TryGetPlatformHandle() is { HandleDescriptor: "HWND", Handle: var hwnd }
            && LostTopmost(hwnd, IsWindow, IsWindowVisible, h => GetWindowLong(h, GwlExStyle));
    }

    internal static bool LostTopmost(IntPtr hwnd, Func<IntPtr, bool> isWindow,
        Func<IntPtr, bool> isVisible, Func<IntPtr, uint> readExStyle) =>
        hwnd != IntPtr.Zero && isWindow(hwnd) && isVisible(hwnd) && (readExStyle(hwnd) & WsExTopmost) == 0;

    /// <summary>WPF ApplyWindowStyles(stealsFocus): activation and mouse pass-through are independent.</summary>
    internal static bool AllowFocus(TopLevel window, IntPtr hwnd)
    {
        if (!OperatingSystem.IsWindows() || IsPassive(window)) return false;
        FocusAllowed.AddOrUpdate(window, FocusAllowed);
        return Apply(hwnd, Track(window).Value, false, true);
    }

    internal static bool SetOpacity(TopLevel window, IntPtr hwnd, double alpha)
    {
        if (!OperatingSystem.IsWindows()) return false;
        return Apply(hwnd, Track(window).Value, IsPassive(window), AllowsFocus(window))
            && SetLayeredWindowAttributes(hwnd, 0, (byte)Math.Round(Math.Clamp(alpha, 0, 1) * 255), LwaAlpha);
    }

    [StructLayout(LayoutKind.Sequential)] private struct PointI { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RectI { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out PointI p);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RectI r);

    /// <summary>WPF MainWindow.Chaster.CursorPx: desktop pointer in physical pixels.</summary>
    internal static global::Avalonia.PixelPoint? CursorPosition() =>
        OperatingSystem.IsWindows() && GetCursorPos(out var p) ? new(p.X, p.Y) : null;

    /// <summary>Is the window-relative px point inside any of the first <paramref name="count"/> rects?</summary>
    internal static bool Hits(global::Avalonia.PixelRect[] rects, int count, int x, int y)
    {
        for (var i = 0; i < count; i++)
        {
            var r = rects[i];   // half-open, like a Win32 RECT (PixelRect.Contains includes the far edge)
            if (x >= r.X && x < r.X + r.Width && y >= r.Y && y < r.Y + r.Height) return true;
        }
        return false;
    }

    /// <summary>The Windows form of an X11 input region. DirectComposition windows have no per-pixel
    /// hit-test and HTTRANSPARENT only passes clicks within the same thread, so a caller that re-sends
    /// its rects every step gets WS_EX_TRANSPARENT toggled by the cursor: input only while the pointer
    /// is over a rect, click-through everywhere else - the same answer WPF's per-pixel layered bubble
    /// windows gave. Only a changed state touches the window style.</summary>
    internal static bool SetInputRects(TopLevel window, IntPtr hwnd, global::Avalonia.PixelRect[] rects, int count,
        Func<int, int, bool>? extraHit = null)
    {
        if (!OperatingSystem.IsWindows() || !GetCursorPos(out var p) || !GetWindowRect(hwnd, out var r)) return false;
        int x = p.X - r.Left, y = p.Y - r.Top;
        var through = !Hits(rects, count, x, y) && extraHit?.Invoke(x, y) != true;
        var box = Track(window);
        if (box.Value == through && (GetWindowLong(hwnd, GwlExStyle) & WsExTransparent) != 0 == through) return true;
        return SetClickThrough(window, hwnd, through);
    }

    private const uint WmNcHitTest = 0x0084, WmWindowPosChanged = 0x0047;
    internal static readonly IntPtr HtTransparent = new(-1);

    /// <summary>The screen point packed in a WM_NCHITTEST lParam: two SIGNED 16-bit halves, so a
    /// monitor left of or above the primary gives negative coordinates (GET_X_LPARAM / GET_Y_LPARAM).</summary>
    internal static (int X, int Y) ScreenPointOf(IntPtr lParam)
    {
        long v = lParam.ToInt64();
        return ((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF));
    }

    /// <summary>The hit-test rule: a window-px point outside every input rect passes through. No rects
    /// yet (not laid out) keeps the window's input, so a click is never lost to a missing shape.</summary>
    internal static bool PassesThrough(global::Avalonia.PixelRect[]? rects, int x, int y)
        => rects is not null && !Hits(rects, rects.Length, x, y);

    /// <summary>True for a WM_WINDOWPOSCHANGED whose move changed the window's place in the z-order.</summary>
    internal static bool ZOrderMoved(uint msg, uint flags) => msg == WmWindowPosChanged && (flags & SwpNoZOrder) == 0;

    /// <summary>Seam: how a hook reaches the window (tests capture it), and where the window's top-left is
    /// on screen (GetWindowRect).</summary>
    internal static Action<TopLevel, Win32Properties.CustomWndProcHookCallback> AddWndProcHook =
        static (window, hook) => Win32Properties.AddWndProcHookCallback(window, hook);
    internal static Func<IntPtr, global::Avalonia.PixelPoint?> WindowOrigin =
        static hwnd => GetWindowRect(hwnd, out var r) ? new global::Avalonia.PixelPoint(r.Left, r.Top) : null;

    /// <summary>The avatar tube's ONE native hook. Avalonia keeps a window's hooks as a single multicast
    /// delegate (Win32Properties.AddWndProcHookCallback is Delegate.Combine): every hook runs on every
    /// message, they share <c>handled</c>, and the LAST hook's return value is the answer. A second hook
    /// that returns zero therefore turns an earlier hook's HTTRANSPARENT into HTNOWHERE, which drops the
    /// click (desk run 2026-12-08 on 3dffdb5fb0). So the tube's two needs share this one hook.
    /// <para>WM_NCHITTEST: the Windows form of the tube's X11 input shape. WPF's layered tube took the
    /// mouse only on painted pixels; a DirectComposition window takes it on its whole rectangle, so the
    /// clear margin of an attached tube sat over the shell's rail and swallowed its clicks. Outside
    /// <paramref name="rects"/> it answers HTTRANSPARENT, which hands the click to the next window of
    /// the same thread underneath: every window of this app, never another program's.</para>
    /// <para>WM_WINDOWPOSCHANGED: <paramref name="zOrderMoved"/> after every z-order move. The tube is
    /// slotted above main with SWP_NOOWNERZORDER, which moves it alone and can leave its owned speech
    /// bubble under it.</para></summary>
    internal static void HookTube(TopLevel window, Func<global::Avalonia.PixelRect[]?> rects, Action zOrderMoved)
    {
        if (!OperatingSystem.IsWindows()) return;
        NoteOwnAnswerHook(window);   // HTTRANSPARENT: the z-order hook must never come after this one
        AddWndProcHook(window, (IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
            TubeMessage(hwnd, msg, lParam, rects, zOrderMoved, ref handled));
    }

    internal static IntPtr TubeMessage(IntPtr hwnd, uint msg, IntPtr lParam, Func<global::Avalonia.PixelRect[]?> rects,
        Action zOrderMoved, ref bool handled)
    {
        try
        {
            if (msg == WmNcHitTest)
            {
                var shape = rects();
                if (shape is null || WindowOrigin(hwnd) is not { } origin) return IntPtr.Zero;
                var (x, y) = ScreenPointOf(lParam);
                if (!PassesThrough(shape, x - origin.X, y - origin.Y)) return IntPtr.Zero;
                handled = true;
                return HtTransparent;
            }
            if (msg == WmWindowPosChanged && lParam != IntPtr.Zero
                && ZOrderMoved(msg, Marshal.PtrToStructure<WindowPos>(lParam).Flags)) zOrderMoved();
        }
        catch { /* never let a hook throw; the window keeps the click */ }
        return IntPtr.Zero;
    }

    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern int CombineRgn(IntPtr destination, IntPtr first, IntPtr second, int mode);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);

    internal static bool SetWindowInputRegion(TopLevel window, IntPtr hwnd, global::Avalonia.PixelRect[]? rects)
    {
        if (!OperatingSystem.IsWindows() || !SetClickThrough(window, hwnd, false)) return false;
        return SetWindowRegion(hwnd, rects);
    }

    /// <summary>The window region alone (window px; null = the whole window), with no style change:
    /// what lies outside it is not part of the window, for painting and for the mouse alike.</summary>
    internal static bool SetWindowRegion(IntPtr hwnd, global::Avalonia.PixelRect[]? rects)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero) return false;
        if (rects is null) return SetWindowRgn(hwnd, IntPtr.Zero, true) != 0;
        var region = CreateRectRgn(0, 0, 0, 0);
        if (region == IntPtr.Zero) return false;
        try
        {
            foreach (var r in rects)
            {
                var part = CreateRectRgn(r.X, r.Y, r.Right, r.Bottom);
                if (part == IntPtr.Zero) return false;
                try { if (CombineRgn(region, region, part, 2 /* RGN_OR */) == 0) return false; }
                finally { DeleteObject(part); }
            }
            if (SetWindowRgn(hwnd, region, true) == 0) return false;
            region = IntPtr.Zero; // user32 owns the region after success.
            return true;
        }
        finally { if (region != IntPtr.Zero) DeleteObject(region); }
    }

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll")] internal static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    private const int GwlHwndParent = -8;
    private const uint GwHwndPrev = 3;
    private const uint WmWindowPosChanging = 0x0046;
    private const uint SwpNoZOrder = 0x4, SwpShowWindow = 0x40, SwpNoOwnerZOrder = 0x200;

    /// <summary>Native ownership, as WPF sets it on the speech bubble (Speech.cs:1093
    /// SetWindowLongPtr GWL_HWNDPARENT): an owned window always sits above its owner, goes behind
    /// other apps with it and is hidden with it when the owner minimises. Zero clears it.</summary>
    internal static bool SetOwner(IntPtr hwnd, IntPtr owner)
    {
        if (!OperatingSystem.IsWindows()) return false;
        SetWindowLongPtr(hwnd, GwlHwndParent, owner);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WindowPos
    {
        public IntPtr Hwnd, InsertAfter;
        public int X, Y, Cx, Cy;
        public uint Flags;
    }

    // WPF ChaosTunnelService.cs:476-502: intercept ordinary raises before they paint.
    internal static void RewriteTunnelRaise(uint msg, IntPtr data, IntPtr tunnel)
    {
        if (msg != WmWindowPosChanging || data == IntPtr.Zero || tunnel == IntPtr.Zero) return;
        var pos = Marshal.PtrToStructure<WindowPos>(data);
        if ((pos.Flags & SwpNoZOrder) != 0 || pos.InsertAfter != IntPtr.Zero) return;
        pos.InsertAfter = tunnel;
        Marshal.StructureToPtr(pos, data, false);
    }

    internal static Action HookTunnelRaises(TopLevel main, TopLevel tunnel)
    {
        if (!OperatingSystem.IsWindows()) return () => { };
        IntPtr Hook(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            var handle = tunnel.TryGetPlatformHandle();
            if (handle?.HandleDescriptor == "HWND" && IsWindow(handle.Handle))
                RewriteTunnelRaise(msg, lParam, handle.Handle);
            return IntPtr.Zero;
        }
        Win32Properties.AddWndProcHookCallback(main, Hook);
        return () => Win32Properties.RemoveWndProcHookCallback(main, Hook);
    }

    private const uint WmDpiChanged = 0x02E0, WmEnterSizeMove = 0x0231, WmExitSizeMove = 0x0232;

    /// <summary>WPF MainWindow.xaml.cs:4197-4237: bracket the main window's native move/size loop and
    /// arm spawn quiescence before the DPI rebuild runs.</summary>
    internal static void RouteMainDisplayMessage(uint msg)
    {
        if (msg == WmEnterSizeMove) ConditioningControlPanel.Services.UI.DisplayChangeCoordinator.BeginInteractiveMove();
        else if (msg == WmExitSizeMove) ConditioningControlPanel.Services.UI.DisplayChangeCoordinator.EndInteractiveMove();
        else if (msg == WmDpiChanged) ConditioningControlPanel.Services.UI.DisplayChangeCoordinator.NotifyDisplayChange("wm-dpichanged");
    }

    internal static void HookMainDisplayMessages(TopLevel main)
    {
        if (!OperatingSystem.IsWindows()) return;
        Win32Properties.AddWndProcHookCallback(main, (IntPtr _, uint msg, IntPtr _, IntPtr _, ref bool _) =>
        {
            try { RouteMainDisplayMessage(msg); } catch { /* never let a hook throw */ }
            return IntPtr.Zero;
        });
    }

    /// <summary>WPF BubbleWndProc (Speech.cs:1122-1137): a plain show puts the window on top of the
    /// z-order and its whole owner chain with it, so the app jumps over whatever the player is in
    /// (owner, 2026-10-02). Every show of <paramref name="window"/> is slotted directly above its
    /// owner instead, alone and without activation.</summary>
    /// <summary>The show rule of <see cref="KeepShowsAboveOwner"/>. Avalonia shows a window with
    /// SWP_NOZORDER (flags 0x57 measured on the bubble, desk run 2026-12-08), which would bring a hidden
    /// window back at whatever place it was left in while main and the tube moved; so the show drops
    /// NOZORDER and lands directly under <paramref name="above"/> (the window over its owner), alone
    /// and without activation. Already there: no z-order change at all.</summary>
    internal static (uint Flags, IntPtr InsertAfter) ShowAboveOwner(uint flags, IntPtr insertAfter, IntPtr self, IntPtr above)
    {
        if (above == self) return (flags | SwpNoZOrder | SwpNoOwnerZOrder | SwpNoActivate, insertAfter);
        return ((flags & ~SwpNoZOrder) | SwpNoOwnerZOrder | SwpNoActivate, above);   // Zero is HWND_TOP: the owner is the top window
    }

    internal static void KeepShowsAboveOwner(TopLevel window, Func<IntPtr> owner)
    {
        if (!OperatingSystem.IsWindows()) return;
        IntPtr Hook(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WmWindowPosChanging || lParam == IntPtr.Zero) return IntPtr.Zero;
            var ownerHwnd = owner();
            if (ownerHwnd == IntPtr.Zero) return IntPtr.Zero;
            try
            {
                var wp = Marshal.PtrToStructure<WindowPos>(lParam);
                if ((wp.Flags & SwpShowWindow) == 0) return IntPtr.Zero;
                (wp.Flags, wp.InsertAfter) = ShowAboveOwner(wp.Flags, wp.InsertAfter, hwnd, GetWindow(ownerHwnd, GwHwndPrev));
                Marshal.StructureToPtr(wp, lParam, false);
            }
            catch { /* a bubble that pops the app forward beats a bubble that never shows */ }
            return IntPtr.Zero;
        }
        Win32Properties.AddWndProcHookCallback(window, Hook);
    }

    /// <summary>The open lock cards, then the leash hold ring, then Lockdown's emergency exit, as HWNDs, each only while
    /// visible and topmost (<see cref="X11Overlay.KeptOnTop"/>). UI thread. Swapped by tests.</summary>
    internal static Func<IReadOnlyList<IntPtr>> KeptHandles = X11Overlay.KeptOnTopHandles;

    // Windows that carry a hook of their own that answers a message (the tube's HTTRANSPARENT, MA_NOACTIVATE). Avalonia
    // keeps a window's hooks as one multicast delegate whose LAST return value is the answer (see HookTube), so the
    // z-order hook below must never be added after one of those, or its zero would replace their answer.
    private static readonly ConditionalWeakTable<TopLevel, object> AnswersOwnMessages = new();
    internal static void NoteOwnAnswerHook(TopLevel window) => AnswersOwnMessages.AddOrUpdate(window, AnswersOwnMessages);

    /// <summary>Preview bug 51 (continues bug 41, ccp-bugs #1881). The rule for one z-order request of an effect window
    /// while a lock card (or the leash ring, or Lockdown's exit) is open: a request that would put the window over the
    /// lowest of <paramref name="kept"/> is rewritten to land directly under it instead (Win32 inserts below
    /// hWndInsertAfter, and a topmost anchor keeps the window in the topmost band). Covered: HWND_TOPMOST, HWND_TOP from
    /// inside the band, a placement under a window that sits over the card, and a show with SWP_NOZORDER that would
    /// bring a window back above the card. <paramref name="band"/> is the topmost band, top first. A kept surface is
    /// never moved, so the cards, the ring and the exit keep their own order. True when the request was changed.</summary>
    internal static bool UnderKept(ref uint flags, ref IntPtr insertAfter, IntPtr self, IReadOnlyList<IntPtr> band, IReadOnlyList<IntPtr> kept)
    {
        if (kept.Count == 0 || IndexOf(kept, self) >= 0) return false;
        var lowest = -1;
        for (var i = band.Count - 1; i >= 0 && lowest < 0; i--) if (IndexOf(kept, band[i]) >= 0) lowest = i;
        if (lowest < 0) return false;
        var me = IndexOf(band, self);
        bool over;
        if ((flags & SwpNoZOrder) != 0) over = (flags & SwpShowWindow) != 0 && me >= 0 && me < lowest;
        else if (insertAfter == new IntPtr(-1)) over = true;                            // HWND_TOPMOST
        else if (insertAfter == IntPtr.Zero) over = me >= 0;                            // HWND_TOP: the top of the band it is in
        else if (insertAfter == new IntPtr(-2) || insertAfter == new IntPtr(1)) over = false;   // HWND_NOTOPMOST, HWND_BOTTOM
        // Directly under a kept surface is never over the cards. Windows asks for exactly that when it restacks the
        // group after a card was activated, and the band read here is from before that move: the card being lifted
        // still reads as the lowest, so sending the effect under it put the effect over the other card (bug 54).
        else if (IndexOf(kept, insertAfter) >= 0) over = false;
        else { var at = IndexOf(band, insertAfter); over = at >= 0 && at < lowest; }
        if (!over) return false;
        flags &= ~SwpNoZOrder;
        insertAfter = band[lowest];
        return true;
    }

    /// <summary>The WM_WINDOWPOSCHANGING half of <see cref="UnderKept"/>: rewrites the request in place before Windows
    /// applies it, so no composed frame ever shows the effect over the card (round 3 raised the effect to the top and
    /// lifted the card back with a second call, and a frame between the two showed the words through the card as
    /// bright spots). Never throws out of a window procedure.</summary>
    internal static void KeepUnderKept(IntPtr hwnd, uint msg, IntPtr lParam, Func<IReadOnlyList<IntPtr>> band)
    {
        if (msg != WmWindowPosChanging || lParam == IntPtr.Zero) return;
        try
        {
            var wp = Marshal.PtrToStructure<WindowPos>(lParam);
            if ((wp.Flags & (SwpNoZOrder | SwpShowWindow)) == SwpNoZOrder) return;   // a move or resize: no z-order change
            var kept = KeptHandles();
            if (kept.Count == 0) return;
            if (UnderKept(ref wp.Flags, ref wp.InsertAfter, hwnd, band(), kept)) Marshal.StructureToPtr(wp, lParam, false);
        }
        catch { /* an effect that covers the card for a moment beats a window procedure that throws */ }
    }

    /// <summary>The topmost band, top first, hidden windows included (a show brings one back where it was).</summary>
    private static IReadOnlyList<IntPtr> TopmostBand()
    {
        var band = new List<IntPtr>();
        for (var h = GetTopWindow(IntPtr.Zero); h != IntPtr.Zero && band.Count < 1024; h = GetWindow(h, 2 /* GW_HWNDNEXT */))
        {
            if ((GetWindowLong(h, GwlExStyle) & WsExTopmost) == 0) break;
            band.Add(h);
        }
        return band;
    }

    private static IntPtr KeepUnderKeptHook(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        KeepUnderKept(hwnd, msg, lParam, TopmostBand);
        return IntPtr.Zero;
    }

    /// <summary>Every window that becomes a Windows overlay here (click-through, layered, topmost: the shared effect
    /// stage, bouncing text, tints, spirals, flashes, subliminals, chaos layers and the rest) takes the z-order hook on
    /// its first registration, so every raise path, a show and Avalonia's own topmost calls included, keeps an open lock
    /// card on top. Not on a window whose own hook answers messages (<see cref="NoteOwnAnswerHook"/>).</summary>
    private static void HookUnderKept(TopLevel window)
    {
        if (!OperatingSystem.IsWindows() || AnswersOwnMessages.TryGetValue(window, out _)) return;
        try { Win32Properties.AddWndProcHookCallback(window, KeepUnderKeptHook); }
        catch (Exception ex) { Serilog.Log.Debug("Overlay z-order hook not added: {E}", ex.Message); }
    }

    private static StrongBox<bool> Track(TopLevel window) => Wanted.GetValue(window, w =>
    {
        var box = new StrongBox<bool>();
        Win32Properties.AddWindowStylesCallback(w, (style, ex) => (style, Style(ex, box.Value, IsPassive(w), AllowsFocus(w))));
        HookUnderKept(w);
        return box;
    });

    private static bool Apply(IntPtr hwnd, bool clickThrough, bool passive, bool allowFocus)
    {
        SetWindowLong(hwnd, GwlExStyle, Style(GetWindowLong(hwnd, GwlExStyle), clickThrough, passive, allowFocus));
        // Attributes never set = invisible layered window. Checked by attributes, not by the old
        // style bit, because the style callback can make a window layered behind our back.
        return GetLayeredWindowAttributes(hwnd, out _, out _, out _) || SetLayeredWindowAttributes(hwnd, 0, 255, LwaAlpha);
    }
}
