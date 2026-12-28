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
    internal readonly record struct Child(IntPtr Handle, bool WantsTopmost);

    private static readonly ConditionalWeakTable<Window, List<Window>> Children = new();
    private static readonly List<Window> Owners = new();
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

    private static void Follow(Window window)
    {
        try
        {
            if (!Follows(window) || window.Owner is not Window owner) return;
            var list = Children.GetOrCreateValue(owner);
            if (list.Contains(window)) return;
            list.Add(window);
            if (!Owners.Contains(owner)) Owners.Add(owner);
            void Front(object? s, EventArgs e) { if (list.Remove(window)) list.Add(window); Check(owner); }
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

    private static void Check(Window owner)
    {
        try
        {
            if (!owner.IsVisible || owner.WindowState == WindowState.Minimized || !Children.TryGetValue(owner, out var list)) return;
            var parent = Hwnd(owner);
            var children = list.Where(w => w.IsVisible && w.WindowState != WindowState.Minimized)
                .Select(w => new Child(Hwnd(w), w.Topmost)).Where(c => c.Handle != IntPtr.Zero).ToList();
            if (parent == IntPtr.Zero || children.Count == 0) return;
            if (Repair(parent, children, Win32Overlay.IsTopmost, Win32Overlay.IsAbove, Win32Overlay.RestackAbove))
                Log.Information("Owned windows put back above {Owner} (owner topmost: {Topmost})", owner.GetType().Name, Win32Overlay.IsTopmost(parent));
        }
        catch (Exception ex) { Log.Debug(ex, "Owned window check failed"); }
    }

    /// <summary>Puts every child back above <paramref name="owner"/> when at least one is below it or outside its band.
    /// <paramref name="children"/> run from the oldest to the last one opened or activated, which ends up on top.
    /// False when all of them were in place and nothing moved.</summary>
    internal static bool Repair(IntPtr owner, IReadOnlyList<Child> children, Func<IntPtr, bool> topmost,
        Func<IntPtr, IntPtr, bool> above, Func<IntPtr, IntPtr, bool> restackAbove)
    {
        var band = topmost(owner);
        bool InPlace(Child c) => above(c.Handle, owner) && (c.WantsTopmost || topmost(c.Handle) == band);
        if (children.All(InPlace)) return false;
        var under = owner;
        foreach (var c in children)
        {
            // A window that asked for topmost over a normal owner is in its own band already.
            if (c.WantsTopmost && !band && InPlace(c)) continue;
            restackAbove(c.Handle, under);
            under = c.Handle;
        }
        return true;
    }

    private static IntPtr Hwnd(Window w) =>
        w.TryGetPlatformHandle() is { HandleDescriptor: "HWND", Handle: var h } ? h : IntPtr.Zero;
}
