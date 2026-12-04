using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Tutorial;
using TutorialStepPosition = ConditioningControlPanel.CoreTutorial.StepPosition;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    // Monitor-wide coach mark. WPF's overlay is one window sized to MainWindow's monitor
    // (TutorialOverlay.xaml:8; TutorialOverlay.xaml.cs:360-424), owned by MainWindow (:52-59), so
    // it dims and blocks everything outside CCP on that monitor. The live card stays in the host's
    // OverlayLayer; this satellite draws the rest of the monitor, minus the host's client area, from
    // a non-topmost, non-activating window owned by the host, so it stays above the host's frame
    // (title bar, borders) and blocks it as WPF's monitor-wide window did. Native Wayland and
    // headless have no XID/HWND, so the satellite is never shown there and the tour stays host-only.
    public partial class TutorialOverlay
    {
        private Window? _monitorDim;
        private Path? _monitorDimPath;
        private Window? _monitorDimAnchor;
        private Window? _monitorDimHost;
        private bool _monitorDimFadedIn;
        private Window? _cardWindow, _cardHost, _cardAnchor;
        private bool _cardFadedIn;
        private (Rect TargetBounds, TutorialStepPosition Position)? _lastCardTarget;

        /// <summary>Test seam: headless windows have no XID/HWND, so tests force the satellite on.</summary>
        internal static bool ForceMonitorDimForTests;

        /// <summary>Last region applied to the satellite, satellite-relative physical px (tests read it).</summary>
        internal PixelRect[]? MonitorDimRegion { get; private set; }
        internal Window? MonitorDimWindow => _monitorDim;
        internal Window? MonitorCardWindow => _cardWindow;

        /// <summary>The host's client area in physical px from its own scaling, so a host on a
        /// different-DPI monitor than the satellite still leaves its real rect clear.</summary>
        internal static PixelRect HostPixelRect(PixelPoint position, Size client, double hostScaling) =>
            new(position, PixelSize.FromSize(client, hostScaling > 0 ? hostScaling : 1));

        /// <summary>Satellite-relative input/draw rects: the monitor minus the host (Core rules).</summary>
        internal static PixelRect[] MonitorDimRects(PixelRect monitor, PixelRect host) =>
            SpotlightInputRegion.Create(monitor.Width, monitor.Height, 1, 1,
                    host.X - monitor.X, host.Y - monitor.Y, host.Width, host.Height)
                .Select(r => new PixelRect(r.X, r.Y, r.Width, r.Height)).ToArray();

        private void UpdateMonitorDim()
        {
            // The monitor comes from the shell while it is shown; a hidden shell (tray, launcher) falls back to the host.
            var anchor = _tutorialMainWindow is { IsVisible: true } shell ? shell : _targetWindow;
            var host = _targetWindow;
            if (anchor == null || host == null) { RemoveMonitorDim(); return; }
            // WPF GetMainWindowMonitorBoundsDip: the monitor MainWindow is on.
            var center = new PixelPoint(anchor.Position.X + (int)(anchor.Bounds.Width * anchor.DesktopScaling / 2),
                anchor.Position.Y + (int)(anchor.Bounds.Height * anchor.DesktopScaling / 2));
            var screens = ScreenList.Enumerate(anchor);
            var screen = screens.FirstOrDefault(s => s.Bounds.Contains(center)) ?? screens.FirstOrDefault(s => s.IsPrimary) ?? screens.FirstOrDefault();
            if (screen == null) { RemoveMonitorDim(); return; }
            var monitor = screen.Bounds;
            var scale = screen.Scaling > 0 ? screen.Scaling : 1;
            // Client area only: the frame stays under the dim (WPF covers it too, :360-396).
            var hostRect = HostPixelRect(host.PointToScreen(default), host.ClientSize, host.DesktopScaling);
            var rects = MonitorDimRects(monitor, hostRect);

            if (_monitorDim == null)
            {
                var w = new Window
                {
                    WindowDecorations = WindowDecorations.None, ShowInTaskbar = false, ShowActivated = false,
                    Topmost = false, CanResize = false, Background = Brushes.Transparent,
                    TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent },
                    WindowStartupLocation = WindowStartupLocation.Manual, Title = "Tutorial",
                };
                // Native Wayland and headless: host-only. X11 without a compositor would paint the
                // host's hole opaque, so it stays host-only too.
                var backend = X11Overlay.BackendOf(w.TryGetPlatformHandle());
                if (!ForceMonitorDimForTests && (backend == OverlayBackend.None
                    || backend == OverlayBackend.X11 && !X11Overlay.IsCompositing))
                {
                    w.Close();
                    return;
                }
                _monitorDimPath = new Path { Fill = new SolidColorBrush(Color.FromArgb(DimAlpha(), 0, 0, 0)) };
                if (!_monitorDimFadedIn)
                {
                    // WPF fades the whole overlay in over 300 ms on Loaded (:99-109), once per tour.
                    _monitorDimFadedIn = true;
                    _monitorDimPath.Opacity = 0;
                    _monitorDimPath.Transitions = OpacityFade(FadeInDuration);
                }
                w.Content = _monitorDimPath;
                w.KeyDown += OnMonitorDimKeyDown;
                X11Overlay.SetPassive(w);   // Windows: WS_EX_NOACTIVATE, never HWND_TOPMOST
                _monitorDim = w;
                _monitorDimAnchor = anchor;
                _monitorDimHost = host;
                anchor.PositionChanged += OnMonitorDimMoved;
                if (!ReferenceEquals(host, anchor)) host.PositionChanged += OnMonitorDimMoved;
            }
            var win = _monitorDim;
            win.Position = monitor.Position;
            win.Width = monitor.Width / scale;
            win.Height = monitor.Height / scale;
            var geometry = new GeometryGroup();
            foreach (var r in rects)
                geometry.Children.Add(new RectangleGeometry(new Rect(r.X / scale, r.Y / scale, r.Width / scale, r.Height / scale)));
            _monitorDimPath!.Data = geometry;
            MonitorDimRegion = rects;
            X11Overlay.SetWindowInputRegion(win, rects);
            if (win.IsVisible) return;
            win.Show(host);   // owned: X11 WM_TRANSIENT_FOR, Win32 owner
            if (_cardWindow is { IsVisible: true } card) X11Overlay.RestackAbove(card, win);
            if (_monitorDimPath.Opacity == 0 && !_fadingOut) _monitorDimPath.Opacity = 1;   // runs the fade-in
        }

        // WPF TutorialOverlay.xaml.cs:888-981: clamp/flip against monitor bounds, Center at bottom - 30 px on dialogs.
        private bool TryPlaceCardOnMonitor(Rect? hostTargetBounds, TutorialStepPosition position)
        {
            if (!_live || !IsOnStage || _tornDown || _targetWindow is not { } host) { RemoveCardWindow(); return false; }
            var backend = X11Overlay.BackendOf(host.TryGetPlatformHandle());
            if (!ForceMonitorDimForTests && backend != OverlayBackend.Win32 && (backend != OverlayBackend.X11 || !X11Overlay.IsCompositing))
            {
                RemoveCardWindow();
                return false;
            }
            var anchor = _tutorialMainWindow is { IsVisible: true } shell ? shell : host;
            var screens = ScreenList.Enumerate(host);
            if (screens.Count == 0 && !ReferenceEquals(anchor, host)) screens = ScreenList.Enumerate(anchor);
            static PixelPoint CenterOf(Window w) => new(
                w.Position.X + (int)(w.Bounds.Width * w.DesktopScaling / 2),
                w.Position.Y + (int)(w.Bounds.Height * w.DesktopScaling / 2));
            var screen = screens.FirstOrDefault(s => s.Bounds.Contains(CenterOf(host)))
                ?? screens.FirstOrDefault(s => s.Bounds.Contains(CenterOf(anchor)))
                ?? screens.FirstOrDefault(s => s.IsPrimary) ?? screens.FirstOrDefault();
            if (screen == null) { RemoveCardWindow(); return false; }

            var monitor = screen.Bounds;
            var scale = screen.Scaling > 0 ? screen.Scaling : 1;
            double monitorW = monitor.Width / scale, monitorH = monitor.Height / scale;
            _lastCardTarget = hostTargetBounds is { } tb ? (tb, position) : null;
            _textPanel.HorizontalAlignment = HorizontalAlignment.Left;
            _textPanel.VerticalAlignment = VerticalAlignment.Top;
            _textPanel.Margin = new Thickness(CardGlow); // room for the BoxShadow halo (WPF DropShadowEffect BlurRadius=20)
            var (panelW, panelH) = MeasureCardSize(monitorH);

            if (_cardWindow == null)
            {
                if (_stage is Panel stagePanel) stagePanel.Children.Remove(_textPanel);
                var w = new Window
                {
                    WindowDecorations = WindowDecorations.None, ShowInTaskbar = false, ShowActivated = false,
                    Topmost = false, CanResize = false, Background = Brushes.Transparent,
                    TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent },
                    WindowStartupLocation = WindowStartupLocation.Manual, Title = "Tutorial", Content = _textPanel,
                };
                if (!_cardFadedIn) { _cardFadedIn = true; _textPanel.Opacity = 0; _textPanel.Transitions = OpacityFade(FadeInDuration); }
                w.KeyDown += OnMonitorDimKeyDown;
                w.Closed += OnCardWindowClosed;
                X11Overlay.SetPassive(w);
                X11Overlay.SetNoFrameShadow(w);
                _cardWindow = w; _cardHost = host;
                _cardAnchor = ReferenceEquals(anchor, host) ? null : anchor;
                host.PositionChanged += OnCardHostMoved;
                if (_cardAnchor != null) _cardAnchor.PositionChanged += OnCardHostMoved;
            }
            ApplyCardMonitorPlacement(_cardWindow, host, monitor, scale, monitorW, monitorH, hostTargetBounds, position, panelW, panelH);
            if (!_cardWindow.IsVisible)
            {
                _cardWindow.Show(host);
                if (_monitorDim is { IsVisible: true } dim) X11Overlay.RestackAbove(_cardWindow, dim);
                if (_textPanel.Opacity == 0 && !_fadingOut) _textPanel.Opacity = 1;
                _cardWindow.UpdateLayout();
                var (actualW, actualH) = MeasureCardSize(monitorH);
                if (Math.Abs(actualW - panelW) > 1 || Math.Abs(actualH - panelH) > 1)
                    ApplyCardMonitorPlacement(_cardWindow, host, monitor, scale, monitorW, monitorH, hostTargetBounds, position, actualW, actualH);
            }
            return true;
        }

        private const double CardGlow = 20;

        // WPF OnClosed skips the tour; on X11 Alt+F4 can close the focused card window from outside.
        private void OnCardWindowClosed(object? sender, EventArgs e)
        {
            if (!ReferenceEquals(sender, _cardWindow)) return;
            RemoveCardWindow();
            Close();
        }

        private (double Width, double Height) MeasureCardSize(double monitorH)
        {
            _textPanel.Measure(new Size(460 + 2 * CardGlow, Math.Max(1, monitorH - 40 + 2 * CardGlow)));
            var d = _textPanel.DesiredSize - new Size(2 * CardGlow, 2 * CardGlow);
            return (d.Width > 0 ? Math.Min(d.Width, 460) : (_textPanel.Bounds.Width > 0 ? _textPanel.Bounds.Width : 460),
                    d.Height > 0 ? d.Height : (_textPanel.Bounds.Height > 0 ? _textPanel.Bounds.Height : 220));
        }

        private void ApplyCardMonitorPlacement(Window win, Window host, PixelRect monitor, double scale,
            double monitorW, double monitorH, Rect? hostTargetBounds, TutorialStepPosition position, double panelW, double panelH)
        {
            double left, top;
            if (hostTargetBounds is { } tb)
            {
                var hostOrigin = host.PointToScreen(default);
                var hostScale = host.DesktopScaling > 0 ? host.DesktopScaling : 1;
                var targetInMonitor = new Rect(
                    (hostOrigin.X - monitor.X + tb.X * hostScale) / scale, (hostOrigin.Y - monitor.Y + tb.Y * hostScale) / scale,
                    tb.Width * hostScale / scale, tb.Height * hostScale / scale);
                (left, top) = ComputeClampedPanelPosition(targetInMonitor, position, panelW, panelH, monitorW, monitorH);
            }
            else
            {
                left = Math.Max(0, (monitorW - panelW) / 2);
                top = _targetWindow is null or MainWindow or MainShellWindow
                    ? Math.Max(0, (monitorH - panelH) / 2)
                    : Math.Max(0, monitorH - panelH - 30);
            }
            win.Width = panelW + 2 * CardGlow; win.Height = panelH + 2 * CardGlow;
            win.Position = new PixelPoint(monitor.X + (int)Math.Round((left - CardGlow) * scale), monitor.Y + (int)Math.Round((top - CardGlow) * scale));
        }

        private void OnCardHostMoved(object? sender, PixelPointEventArgs e)
        {
            if (_cardWindow == null || _tornDown) return;
            if (_lastCardTarget is { } last) TryPlaceCardOnMonitor(last.TargetBounds, last.Position);
            else TryPlaceCardOnMonitor(null, TutorialStepPosition.Center);
        }

        private void FadeOutCardWindow()
        {
            if (_cardWindow == null) return;
            _textPanel.Transitions = OpacityFade(FadeOutDuration);
            _textPanel.Opacity = 0;
        }

        private void RemoveCardWindow()
        {
            var w = _cardWindow;
            if (w == null) return;
            _cardWindow = null; _lastCardTarget = null;
            if (_cardHost != null) _cardHost.PositionChanged -= OnCardHostMoved;
            if (_cardAnchor != null) _cardAnchor.PositionChanged -= OnCardHostMoved;
            _cardHost = null; _cardAnchor = null;
            w.KeyDown -= OnMonitorDimKeyDown;
            w.Closed -= OnCardWindowClosed;
            w.Content = null;
            _textPanel.Transitions = null; _textPanel.Opacity = 1;
            if (_stage is Panel stagePanel && !stagePanel.Children.Contains(_textPanel)) stagePanel.Children.Add(_textPanel);
            try { w.Close(); } catch (Exception ex) { Serilog.Log.Debug("[Tutorial] card window close: {E}", ex.Message); }
        }

        private void OnMonitorDimMoved(object? sender, PixelPointEventArgs e)
        {
            if (_monitorDim != null && !_tornDown) UpdateMonitorDim();
        }

        private void OnMonitorDimKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || _closed) return;
            SkipTutorial();
            e.Handled = true;
        }

        /// <summary>Normal end: fade with the card over 200 ms (WPF :1305); Teardown closes it.</summary>
        private void FadeOutMonitorDim()
        {
            if (_monitorDimPath == null) return;
            _monitorDimPath.Transitions = OpacityFade(FadeOutDuration);
            _monitorDimPath.Opacity = 0;
        }

        private void RemoveMonitorDim()
        {
            var w = _monitorDim;
            if (w == null) return;
            _monitorDim = null;
            _monitorDimPath = null;
            MonitorDimRegion = null;
            if (_monitorDimAnchor != null) _monitorDimAnchor.PositionChanged -= OnMonitorDimMoved;
            if (_monitorDimHost != null) _monitorDimHost.PositionChanged -= OnMonitorDimMoved;
            _monitorDimAnchor = null;
            _monitorDimHost = null;
            w.KeyDown -= OnMonitorDimKeyDown;
            try { w.Close(); } catch (Exception ex) { Serilog.Log.Debug("[Tutorial] monitor dim close: {E}", ex.Message); }
        }
    }
}
