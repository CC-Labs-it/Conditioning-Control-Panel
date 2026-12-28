using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Threading;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// A window opened by another window stays above it on Windows (ccp-bugs #2039). Windows keeps an owned window above its
/// owner inside one band only: once the owner alone sits in the topmost band (an "always on top" tool, or a z-order call
/// for that one window), the dialogs it opens land under it. A modal dialog under a panel that waits for its answer
/// locks the player out. So while an owned window is open it follows its owner's band and is put back directly above
/// it when it is found below, alone and without activation. It never goes to the very top, so a lock card stays on top.
/// The place is read on open, on every activation and four times a second while such a window is open: a window
/// message hook would have to come after the hooks that answer messages of their own (see NoteOwnAnswerHook).
/// </summary>
internal static class OwnedStaysAbove
{
    internal readonly record struct Child(IntPtr Handle, bool WantsTopmost, bool Lifted = false);

    private static readonly ConditionalWeakTable<Window, List<Window>> Children = new();
    private static readonly List<Window> Owners = new();
    // Owned through NativeWindowOwner only (games, Graded Intake): Avalonia knows no owner for these.
    private static readonly ConditionalWeakTable<Window, Window> NativeOwners = new();
    // Windows this class took into the topmost band. Only those are taken down again: a window the player pinned stays pinned.
    private static readonly ConditionalWeakTable<Window, object> Lifted = new();
    private static DispatcherTimer? _timer;
    private static bool _registered;

    internal static void Register()
    {
        if (!OperatingSystem.IsWindows() || _registered) return;
        _registered = true;
        Window.WindowOpenedEvent.AddClassHandler<Window>((w, _) => Dispatcher.UIThread.Post(() => Follow(w), DispatcherPriority.Send));
    }

    /// <summary>Passive surfaces (ShowActivated off) manage their own place.</summary>
    internal static bool Follows(Window window) => window is { IsVisible: true, ShowActivated: true, Owner: Window };

    /// <summary>The owner a window got or lost natively (<see cref="NativeWindowOwner.Set"/>). <paramref name="pinned"/>:
    /// it was topmost before it was slotted above that owner, which takes it along into a pinned owner's band.</summary>
    internal static void NoteNativeOwner(Window window, Window? owner, bool pinned)
    {
        NativeOwners.Remove(window);
        if (owner == null)
        {
            // Without its owner (a minimized panel) nothing would take a lifted window down from over every other program.
            if (Lifted.Remove(window) && !window.Topmost && Hwnd(window) is var h && h != IntPtr.Zero) Win32Overlay.SetStacking(h, false);
            return;
        }
        if (!_registered) return;
        if (!pinned && !window.Topmost && Win32Overlay.IsTopmost(Hwnd(window))) Lifted.AddOrUpdate(window, window);
        NativeOwners.Add(window, owner);
        Follow(window, owner);
    }

    internal static void CheckNow(Window window) { if (OwnerOf(window) is { } owner) Check(owner); }

    internal static Window? OwnerOf(Window window) =>
        window.Owner as Window ?? (NativeOwners.TryGetValue(window, out var owner) ? owner : null);

    private static void Follow(Window window)
    {
        if (Follows(window) && window.Owner is Window owner) Follow(window, owner);
    }

    private static void Follow(Window window, Window owner)
    {
        try
        {
            var list = Children.GetOrCreateValue(owner);
            if (list.Contains(window)) return;
            list.Add(window);
            if (!Owners.Contains(owner)) Owners.Add(owner);
            void Front(object? s, EventArgs e) { if (list.Remove(window)) list.Add(window); Check(owner, activated: true); }
            void Gone(object? s, EventArgs e)
            {
                window.Activated -= Front;
                window.Closed -= Gone;
                list.Remove(window);
                if (list.Count == 0) Owners.Remove(owner);
                if (Owners.Count == 0) _timer?.Stop();
            }
            window.Activated += Front;
            window.Closed += Gone;
            if (_timer == null)
            {
                _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                _timer.Tick += (_, _) => { foreach (var o in Owners.ToArray()) Check(o); };
            }
            _timer.Start();
            Check(owner);
        }
        catch (Exception ex) { Log.Debug(ex, "Owned window could not follow its owner"); }
    }

    private static void Check(Window owner, bool activated = false)
    {
        try
        {
            if (!owner.IsVisible || owner.WindowState == WindowState.Minimized || !Children.TryGetValue(owner, out var list)) return;
            var parent = Hwnd(owner);
            var windows = list.Where(w => w.IsVisible && w.WindowState != WindowState.Minimized && OwnerOf(w) == owner && Hwnd(w) != IntPtr.Zero).ToList();
            if (parent == IntPtr.Zero || windows.Count == 0) return;
            var children = windows.Select(w => new Child(Hwnd(w), w.Topmost, Lifted.TryGetValue(w, out _))).ToList();
            var pinned = windows.Where(w => !w.Topmost && Win32Overlay.IsTopmost(Hwnd(w))).ToHashSet();
            var band = Win32Overlay.IsTopmost(parent);
            // The attached avatar tube sits right above the panel; a dialog belongs above both.
            var tube = Views.AvatarTube.AvatarTubeWindow.Live?.AttachedHandleOrZero ?? IntPtr.Zero;
            var floor = tube != IntPtr.Zero && Win32Overlay.IsTopmost(tube) == band && Win32Overlay.IsAbove(tube, parent) ? tube : parent;
            var moved = Repair(parent, children, Win32Overlay.IsTopmost, Win32Overlay.IsAbove, Win32Overlay.RestackAbove, floor);
            if (moved)
            {
                foreach (var w in windows)
                    if (!Win32Overlay.IsTopmost(Hwnd(w))) Lifted.Remove(w);
                    else if (!w.Topmost && !pinned.Contains(w)) Lifted.AddOrUpdate(w, w);
                Log.Information("Owned windows put back above {Owner} (owner topmost: {Topmost})", owner.GetType().Name, band);
            }
            // Windows raises an activated window to the top of its band: open lock cards and the leash ring go back over it.
            if (band && (moved || activated)) X11Overlay.LiftKeptOnTop();
        }
        catch (Exception ex) { Log.Debug(ex, "Owned window check failed"); }
    }

    /// <summary>Puts every child back above <paramref name="owner"/> when at least one is below it or outside its band.
    /// <paramref name="children"/> run from the oldest to the last one opened or activated, which ends up on top.
    /// False when all of them were in place and nothing moved.</summary>
    internal static bool Repair(IntPtr owner, IReadOnlyList<Child> children, Func<IntPtr, bool> topmost,
        Func<IntPtr, IntPtr, bool> above, Func<IntPtr, IntPtr, bool> restackAbove, IntPtr floor = default)
    {
        var band = topmost(owner);
        // A window that asked for topmost, or that the player pinned with a tool, keeps its own place above the owner.
        bool Own(Child c) => c.WantsTopmost || (!band && !c.Lifted && topmost(c.Handle));
        bool InPlace(Child c) => above(c.Handle, owner) && (Own(c) || topmost(c.Handle) == band);
        if (children.All(InPlace)) return false;
        var under = floor == default ? owner : floor;
        foreach (var c in children)
        {
            if (Own(c) && InPlace(c)) continue;
            restackAbove(c.Handle, under);
            under = c.Handle;
        }
        return true;
    }

    private static IntPtr Hwnd(Window w) =>
        w.TryGetPlatformHandle() is { HandleDescriptor: "HWND", Handle: var h } ? h : IntPtr.Zero;
}
