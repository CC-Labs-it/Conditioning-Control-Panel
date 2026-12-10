// PORTED from ConditioningControlPanel/MainWindow/MainWindow.WindowChrome.cs (478 lines).
//
// Title-bar actions, window-manager state glyphs, display-change spawn quiescence and session
// restore before exit are live. OnClosing lives in Tray.cs; attached-avatar minimize custody
// lives in Companion.cs and shares Core WindowMinimizeRecovery with WPF. Bark uses CoreBark.
//
// Win32 -> Avalonia, per the port's mapping table:
//   DragMove()                         -> BeginMoveDrag(PointerPressedEventArgs)
//   WindowState = Minimized/Maximized  -> unchanged; Avalonia has the same enum
//   e.ClickCount == 2                  -> e.ClickCount == 2 on PointerPressedEventArgs
//   PointToScreen + Left/Top fixup     -> kept on Windows (MaximizedDragAnchor): the restored window lands
//                                         centred under the cursor, 15 DIP below its top, as WPF's.
//                                         On Linux the window manager owns the move and places it.
//   OnDpiChanged / OnStateChanged      -> no such overrides on Avalonia's Window. Scaling changes
//                                         arrive as ScalingChanged; WindowState is an
//                                         AvaloniaProperty you observe. See the WorkAreaFit
//                                         partial, which is where the DPI re-fit actually lives.
//
// WorkAreaFit owns scaling/screen fitting. Native modal-move diagnostics remain backend-specific;
// WPF's nav-pointer sync is now a no-op too, so no flyout or state trigger is invented here.

using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        private void HookWindowChromeState()
        {
            ScalingChanged += (_, _) => NotifyChromeScalingChanged();
            // WPF App.xaml.cs:1547-1551 OnDisplaySettingsChanged: topology/resolution changes quiesce spawns too.
            Screens.Changed += (_, _) => Services.UI.DisplayChangeCoordinator.NotifyDisplayChange("display-settings");
            Platform.Win32Overlay.HookMainDisplayMessages(this);
            PropertyChanged += (_, e) =>
            {
                if (e.Property == WindowStateProperty && WindowState != WindowState.Minimized
                    && Named<Button>("BtnMaximize") is { } button)
                    button.Content = WindowState == WindowState.Maximized ? "❐" : "☐";
            };
            Opened += (_, _) => { _openedOnce = true; _lastChromeScaling = RenderScaling; };
            Closed += (_, _) => { _windowClosed = true; _liveSessionRecap?.Close(); };
        }

        private bool _openedOnce;

        /// <summary>WPF StartupPresenter.cs:402-409 SafeWindowReady reads the owner's <c>IsLoaded</c>, which stays
        /// true while the panel sits in the tray: a ladder modal waits for the window to exist, not to be on screen.
        /// Here: opened once and not closed (a hidden owner is handled by <c>ShowDialogSafe</c>).</summary>
        internal bool LadderReady => _openedOnce && !_windowClosed;

        private double _lastChromeScaling = 1;

        private void NotifyChromeScalingChanged()
        {
            Services.UI.DisplayChangeCoordinator.NotifyDisplayChange("dpi-changed");
            // WPF WindowChrome.cs:417-420: a mixed-DPI wedge dies inside this transition, so the hang report says so.
            double next = RenderScaling;
            Platform.HangContext.Note(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "MainWindow DPI transition {0:0.##}x -> {1:0.##}x{2}", _lastChromeScaling, next,
                Services.UI.DisplayChangeCoordinator.InteractiveMoveActive ? " (mid-drag)" : ""));
            _lastChromeScaling = next;
        }

        // WPF WindowChrome.cs:115: restore borrowed session settings before any exit save/Closing observer.
        private void EnsureSessionRestoredForExit()
        {
            if (App.Sessions is not { IsRunning: true } runner) return;
            try
            {
                _suppressSessionSummaryUntil = DateTime.UtcNow.AddSeconds(20);
                runner.Stop(completed: false);
            }
            catch (Exception ex) { Log.Warning(ex, "Failed to restore session settings on exit"); }
        }

        // WPF: WindowChrome ResizeBorderThickness="5" + ResizeMode=CanResizeWithGrip gave the
        // undecorated window OS resize edges. SystemDecorations="None" on X11 gives none, so the
        // edges are hit-tested here and handed to the window manager via BeginResizeDrag.
        internal const double ResizeBorder = 5;
        private const double ResizeCorner = 12;   // the lost grip, folded into a wider corner

        /// <summary>The edge under <paramref name="p"/> in a window of size <paramref name="s"/>, or null.</summary>
        internal static WindowEdge? EdgeAt(Point p, Size s)
        {
            bool l = p.X < ResizeBorder, r = p.X >= s.Width - ResizeBorder;
            bool t = p.Y < ResizeBorder, b = p.Y >= s.Height - ResizeBorder;
            bool lc = p.X < ResizeCorner, rc = p.X >= s.Width - ResizeCorner;
            bool tc = p.Y < ResizeCorner, bc = p.Y >= s.Height - ResizeCorner;
            if ((t && lc) || (l && tc)) return WindowEdge.NorthWest;
            if ((t && rc) || (r && tc)) return WindowEdge.NorthEast;
            if ((b && lc) || (l && bc)) return WindowEdge.SouthWest;
            if ((b && rc) || (r && bc)) return WindowEdge.SouthEast;
            if (l) return WindowEdge.West;
            if (r) return WindowEdge.East;
            if (t) return WindowEdge.North;
            if (b) return WindowEdge.South;
            return null;
        }

        internal static StandardCursorType CursorFor(WindowEdge e) => e switch
        {
            WindowEdge.West => StandardCursorType.LeftSide,
            WindowEdge.East => StandardCursorType.RightSide,
            WindowEdge.North => StandardCursorType.TopSide,
            WindowEdge.South => StandardCursorType.BottomSide,
            WindowEdge.NorthWest => StandardCursorType.TopLeftCorner,
            WindowEdge.NorthEast => StandardCursorType.TopRightCorner,
            WindowEdge.SouthWest => StandardCursorType.BottomLeftCorner,
            _ => StandardCursorType.BottomRightCorner,
        };

        /// <summary>The last edge handed to BeginResizeDrag. Test seam.</summary>
        internal WindowEdge? LastResizeEdge { get; private set; }

        private WindowEdge? _cursorEdge;

        private WindowEdge? ResizeEdgeFor(PointerEventArgs e)
            => WindowState == WindowState.Normal && CanResize ? EdgeAt(e.GetPosition(this), Bounds.Size) : null;

        // The shell's stretch is WPF's (MainWindow.xaml:146): the Viewbox fills the window at every shape.

        private void HookResizeEdges()
        {
            // Tunnel, so the edge wins over whatever card sits under the 5px band.
            AddHandler(PointerMovedEvent, (_, e) =>
            {
                var edge = ResizeEdgeFor(e);
                if (edge == _cursorEdge) return;
                _cursorEdge = edge;
                Cursor = edge is { } x ? new Cursor(CursorFor(x)) : null;
            }, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
            AddHandler(PointerPressedEvent, (_, e) =>
            {
                if (ResizeEdgeFor(e) is not { } edge || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
                LastResizeEdge = edge;
                e.Handled = true;
                BeginResizeDrag(edge, e);
            }, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
        }

        private void TitleBar_MouseLeftButtonDown(object? sender, PointerPressedEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                BtnMaximize_Click(sender, new RoutedEventArgs());
                return;
            }

            // WPF WindowChrome.cs:45-52: a drag from a maximised window restores it and re-anchors it under
            // the cursor (Left = x - Width/2, Top = y - 15) before DragMove. Windows does the same here; on
            // Linux BeginMoveDrag hands the move to the window manager, which un-maximises and places it.
            if (WindowState == WindowState.Maximized && OperatingSystem.IsWindows())
            {
                var cursor = this.PointToScreen(e.GetPosition(this));
                WindowState = WindowState.Normal;
                Position = MaximizedDragAnchor(cursor, ClientSize.Width, RenderScaling);
            }
            BeginMoveDrag(e);
        }

        /// <summary>Where WPF puts a window restored by a title-bar drag: centred on the cursor, its top 15 DIP above
        /// it. WPF mixes the cursor's device pixels with DIP (`Left = point.X - Width / 2`), which is only right at
        /// 100 % scaling; this uses device pixels throughout so it lands the same at every scale.</summary>
        internal static PixelPoint MaximizedDragAnchor(PixelPoint cursor, double restoredWidth, double scaling) =>
            new(cursor.X - (int)Math.Round(restoredWidth * scaling / 2), cursor.Y - (int)Math.Round(15 * scaling));

        private void BtnMinimize_Click(object? sender, RoutedEventArgs e)
        {
            CoreBark.NotifyUiAction("minimize");
            // WPF WindowChrome.cs:62: minimizing during a lockdown stays ALLOWED, it just gets noticed
            // (no-op outside lockdown). The tube hides via OnShellStateForTube.
            try { Services.LockdownService.Current?.NotifyEscapeAttempt(Services.Possession.EscapeKinds.Minimize); } catch { }
            WindowState = WindowState.Minimized;
        }

        private void BtnMaximize_Click(object? sender, RoutedEventArgs e)
        {
            // The tube's detach-on-maximize / re-attach-on-restore is OnShellStateForTube
            // (MainShellWindow.Companion.cs), which also sees WM-driven state changes.
            // The glyph is set through Named<T>, not through the generated BtnMaximize field.
            // MainShellWindow loads with AvaloniaXamlLoader.Load, which never assigns those fields,
            // so `BtnMaximize.Content = …` threw a NullReferenceException on the first click of the
            // maximize button - a crash, and one neither --render-view nor --nav-check can see,
            // because neither clicks the chrome. See the header of MainShellWindow.TabNavigation.cs.
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        /// <summary>WPF MainWindow.Launcher.cs BtnBackToLauncher_Click: tuck the panel away, launcher up.</summary>
        private void BtnBackToLauncher_Click(object? sender, RoutedEventArgs e) => LauncherWindow.BackToLauncher(this);

        private void BtnClose_Click(object? sender, RoutedEventArgs e)
        {
            CoreBark.NotifyUiAction("close");
            // Close() goes to the tray via OnClosing (MainShellWindow.Tray.cs) when a tray host exists.
            Close();
        }
    }
}
