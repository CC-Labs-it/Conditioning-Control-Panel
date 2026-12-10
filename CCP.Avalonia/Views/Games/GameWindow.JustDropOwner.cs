using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;

namespace ConditioningControlPanel.Avalonia.Views.Games;

internal sealed partial class GameWindow
{
    internal bool JustDropOwnerLinked { get; private set; }
    internal Action? RenderVisibilityResyncForTests;
    private bool _glueAttached;
    private bool _glueSuspended;
    private Action? _glueRefresh;

    // WPF OwnedByMainWindow=true game hosts on origin/main: JustDropHostService:134, FypHostService:105,
    // PrizeCounterHostService:412, GlassroadHostService:118, CaucusHostService:203, BackRoomHostService:372
    // (shared with BreakoutHostService:10), GoonHostService:313, ArcademyHostService:314, DtrhHostService:210, PieceByPieceHostService:211,
    // TcHostService:128.
    internal static bool IsOwnedByMainWindow(string id) => id.ToLowerInvariant() switch
    {
        JustDropId or FypId or PrizeCounterId or GlassroadId
            or "raceclassic" or "backroom" or "breakout" or BreakoutDemoId
            or "goon" or "arcademy" or DtrhId or PbpId or TcId => true,
        _ => false,
    };

    internal void AttachEligibleGameOwner(Window shell)
    {
        if (IsOwnedByMainWindow(Spec.Id))
            AttachJustDropOwner(shell);
    }

    // WPF ChaosWebViewHost.cs:998-1004: sever native ownership while off-screen (FYP ghost) so
    // minimizing main cannot cascade-hide the parked source; re-apply on resume if still open.
    internal void SuspendMainWindowGlue(bool suspend)
    {
        _glueSuspended = suspend;
        if (!_glueAttached) return;
        if (suspend || _closing)
        {
            NativeWindowOwner.Set(this, null);
            JustDropOwnerLinked = false;
        }
        else _glueRefresh?.Invoke();
    }

    internal static Func<Window, Window, bool> RestackGameAboveOwner = X11Overlay.RestackAboveIfBelow;

    internal static bool IsOwnerCascadeHide(uint message, IntPtr wParam, IntPtr lParam) =>
        message == 0x18 && wParam == IntPtr.Zero && lParam == new IntPtr(1);

    internal IntPtr VetoOwnerCascade(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_glueAttached && !_closing && !_glueSuspended && IsOwnerCascadeHide(message, wParam, lParam))
        {
            NativeWindowOwner.Set(this, null);
            JustDropOwnerLinked = false;
            handled = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (!_glueAttached || _closing || _glueSuspended || !IsVisible || WindowState == WindowState.Minimized) return;
                ResyncWebRender();
            }, DispatcherPriority.Background);
        }
        return IntPtr.Zero;
    }

    private void ResyncWebRender()
    {
        // WPF ChaosWebViewHost.cs:1163,1169: never kick a closing, hidden, or minimized window.
        if (_closing || !IsVisible || WindowState == WindowState.Minimized) return;
        if (RenderVisibilityResyncForTests is { } resync) resync();
        else NativeWindowOwner.ResyncRenderVisibility(this, Web.NativeView?.TryGetPlatformHandle());
    }

    /// <summary>The X11 form of WPF's native ownership (ChaosWebViewHost.AttachMainWindowGlue): the window stays above
    /// the panel through the WM restack request and closes with it, keeping its own taskbar entry. Shared by the game
    /// windows and the Graded Intake (IntakeHostWindow.Owner.cs).</summary>
    internal static void AttachX11OwnerRestack(Window game, Window shell, Func<bool> glued, Action detached)
    {
        void QueueRestack() => Dispatcher.UIThread.Post(() =>
        {
            if (glued() && game.IsVisible && game.WindowState != WindowState.Minimized &&
                shell.IsVisible && shell.WindowState != WindowState.Minimized)
                RestackGameAboveOwner(game, shell);
        }, DispatcherPriority.Background);
        void Activated(object? sender, EventArgs e) => QueueRestack();
        void Changed(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == WindowStateProperty || e.Property == IsVisibleProperty) QueueRestack();
        }
        // A raise of an already active panel need not emit Activated. Recheck the WM's
        // stacking order while open, even without focus or state changes.
        var watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        watch.Tick += (_, _) => QueueRestack();
        watch.Start();
        void X11OwnerClosed(object? sender, EventArgs e) => game.Close();
        shell.Activated += Activated;
        shell.PropertyChanged += Changed;
        game.PropertyChanged += Changed;
        shell.Closed += X11OwnerClosed;
        game.Closed += (_, _) =>
        {
            detached();
            watch.Stop();
            shell.Activated -= Activated;
            shell.PropertyChanged -= Changed;
            game.PropertyChanged -= Changed;
            shell.Closed -= X11OwnerClosed;
        };
        QueueRestack();
    }

    // WPF ChaosWebViewHost.AttachMainWindowGlue (:917-968, :1206-1231): ownership is useful only while main is up.
    // Show(owner) would also couple Avalonia's managed visibility and lifetime.
    internal void AttachJustDropOwner(Window shell)
    {
        if (_glueAttached || _closing || ReferenceEquals(shell, this)) return;
        _glueAttached = true;
        // Linux runs X11 on both X11 and Wayland sessions. A transient parent lets the WM
        // minimize and hide its children; use the WM restack request instead so the game keeps
        // its own taskbar entry and remains visible when the panel is minimized.
        var handle = NativeWindowOwner.HandleForTests?.Invoke(this) ?? TryGetPlatformHandle();
        if (X11Overlay.BackendOf(handle) == OverlayBackend.X11)
        {
            AttachX11OwnerRestack(this, shell, () => _glueAttached && !_closing && !_glueSuspended, () => _glueAttached = false);
            return;
        }

        void Refresh()
        {
            if (!_glueAttached || _closing) return;
            if (_glueSuspended)
            {
                NativeWindowOwner.Set(this, null);
                JustDropOwnerLinked = false;
                return;
            }
            bool ownerUp = shell.IsVisible && shell.WindowState != WindowState.Minimized;
            JustDropOwnerLinked = NativeWindowOwner.Set(this, ownerUp ? shell : null) && ownerUp;
            if (ownerUp) return;
            // WPF EnsureNativeVisible (:1115-1135) never restores WindowState. Repair only
            // native cascade hiding once the queue drains; replay ducks before attaching.
            Dispatcher.UIThread.Post(() =>
            {
                if (!_glueAttached || _closing || _glueSuspended || !IsVisible || (shell.IsVisible && shell.WindowState != WindowState.Minimized)) return;
                // WPF ChaosWebViewHost.cs:1126-1132: a healed hide re-drives the WebView render chain.
                if (NativeWindowOwner.RepairVisibility(this))
                    Dispatcher.UIThread.Post(() => { if (_glueAttached && !_closing && !_glueSuspended && IsVisible) ResyncWebRender(); }, DispatcherPriority.Background);
            }, DispatcherPriority.Background);
        }
        void OwnerChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == WindowStateProperty || e.Property == IsVisibleProperty) Refresh();
        }
        void OwnerClosed(object? sender, EventArgs e) => Close();
        // Only Win32 installs this hook; the headless test calls the same callback directly.
        bool hooked = OperatingSystem.IsWindows() &&
            X11Overlay.BackendOf(TryGetPlatformHandle()) == OverlayBackend.Win32;
        if (hooked) Win32Properties.AddWndProcHookCallback(this, VetoOwnerCascade);
        void Detach()
        {
            if (!_glueAttached) return;
            _glueAttached = false;
            _glueRefresh = null;
            if (hooked) Win32Properties.RemoveWndProcHookCallback(this, VetoOwnerCascade);
            shell.PropertyChanged -= OwnerChanged;
            shell.Closed -= OwnerClosed;
            NativeWindowOwner.Set(this, null);
            JustDropOwnerLinked = false;
        }
        _glueRefresh = Refresh;
        shell.PropertyChanged += OwnerChanged;
        shell.Closed += OwnerClosed;
        Closing += (_, _) => Detach();
        Closed += (_, _) => Detach();
        Refresh();
        // WPF ChaosWebViewHost.cs:305-311: BringToFront right after AttachMainWindowGlue.
        if (JustDropOwnerLinked) NativeWindowOwner.Raise(this);
    }
}
