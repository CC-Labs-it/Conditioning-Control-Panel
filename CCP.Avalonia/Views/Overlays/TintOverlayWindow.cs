using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    /// <summary>
    /// One screen's worth of flat colour, drawn over everything and transparent to the mouse.
    /// The Avalonia twin of the window <c>OverlayService.CreatePinkFilterForScreen</c> builds in
    /// the WPF head (ConditioningControlPanel/Services/Notifications/OverlayService.cs:1363).
    ///
    /// <para><b>Code-only, no .axaml, on purpose.</b> The whole window is a <c>Border</c> whose
    /// brush colour is the only thing that ever changes, so a XAML file would buy one more chance
    /// to hit the <c>x:Name</c>-is-null trap and nothing else.</para>
    ///
    /// <para><b>The property mapping</b>, each one replacing a Win32 style the original ORs in
    /// inside <c>SourceInitialized</c>:</para>
    /// <list type="bullet">
    ///   <item><c>WindowStyle=None</c> + <c>AllowsTransparency</c> -> <c>WindowDecorations.None</c>
    ///         plus <c>TransparencyLevelHint = Transparent</c>. The hint is a REQUEST: X11 with no
    ///         compositor answers <c>None</c>, and the host refuses to show the window in that
    ///         case rather than painting a solid screen-sized block.</item>
    ///   <item><c>WS_EX_TOOLWINDOW</c> -> <c>ShowInTaskbar = false</c>.</item>
    ///   <item><c>WS_EX_NOACTIVATE</c> -> <c>ShowActivated = false</c>.</item>
    ///   <item><c>WS_EX_TOPMOST</c> -> <c>Topmost</c>, which Avalonia maps to
    ///         <c>_NET_WM_STATE_ABOVE</c> (see X11Overlay's header for why that is not wrapped).</item>
    ///   <item><c>WS_EX_TRANSPARENT</c> -> <c>X11Overlay.SetClickThrough</c>, called by the host
    ///         before <c>Show()</c>.</item>
    ///   <item><c>SetWindowPos</c> with physical pixels -> <see cref="PlaceOn"/>.
    ///         <c>Window.Position</c> is ALREADY physical, so the DPI correction the WPF original
    ///         needs has nothing to correct here; only Width/Height are DIPs and get divided.</item>
    /// </list>
    ///
    /// <para>Opacity is linear, <c>percent / 100</c> straight into the alpha byte - the WPF path
    /// says "Linear opacity (no exponential curve)" and this keeps it.</para>
    /// </summary>
    internal sealed class TintOverlayWindow : Window
    {
        private readonly SolidColorBrush _fill = new(Colors.Transparent);
        private readonly Border _flat;
        private SteamCanvas? _steam;
        private PixelRect _px;
        /// <summary>The monitor rect this window was placed on, in device pixels (WPF ReassertBoundsFor's expected rect).</summary>
        internal PixelRect TargetPx => _px;
        private double _scale = 1;

        public TintOverlayWindow()
        {
            SystemDecorations = WindowDecorations.None;
            TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            CanResize = false;
            Focusable = false;
            IsHitTestVisible = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Content = _flat = new Border { Background = _fill };
            ScalingChanged += (_, _) => RestoreBoundsAfterScaling(this, _px);

            // The parameterless ctor is also what --render-all constructs, so it paints the tint
            // the user's settings actually describe rather than an invented one. At the default
            // 10% that PNG is a faint wash, which is the honest picture of the feature.
            Width = 640;
            Height = 400;
            var (r, g, b) = PinkFilterOverlay.EffectiveColor();
            SetTint(r, g, b, ConditioningControlPanel.Services.Safety.PinkComfortLimit.Apply(CoreSettings.Current.PinkFilterOpacity / 100.0));
        }

        /// <summary>Repaints in place, the way <c>UpdatePinkFilterOpacity</c> mutates the existing
        /// brush rather than rebuilding the window - which is what keeps a slider drag from
        /// creating and destroying a full-screen window on every tick.</summary>
        public void SetTint(byte r, byte g, byte b, double opacity)
        {
            _fill.Color = Color.FromArgb((byte)(Math.Clamp(opacity, 0, 1) * 255), r, g, b);
            _twoTone?.Repaint();
        }

        private PinkTintTwoTone? _twoTone;

        /// <summary>The Pink Filter's own tint wears the shop's Two-tone (WPF PinkTintLayer.WearsLooks, set only by
        /// OverlayService for the filter). Off for the other users of this window (bubble veil, Pink Rush).</summary>
        internal bool WearsLooks
        {
            get => _twoTone != null;
            init { if (value) _flat.Child = _twoTone = new PinkTintTwoTone(_flat, _fill); }
        }

        /// <summary>Tests: the two-tone layer of a tint that wears looks.</summary>
        internal PinkTintTwoTone? TwoTone => _twoTone;

        /// <summary>Fills exactly one monitor.</summary>
        public void PlaceOn(Screen screen)
        {
            var b = screen.Bounds;
            var scale = screen.Scaling > 0 ? screen.Scaling : 1.0;
            var effectiveScale = IsVisible && Platform.X11Overlay.MoveResize(this, b)
                ? (DesktopScaling > 0 ? DesktopScaling : 1.0)
                : scale;
            Position = new PixelPoint(b.X, b.Y);
            Width = b.Width / effectiveScale;
            Height = b.Height / effectiveScale;
            _px = b;
            _scale = scale;
        }

        /// <summary>WPF HookBoundsRestore (OverlayService.cs:3005-3040): a per-monitor scale change
        /// re-applies DIP Width/Height computed at the old scale, so once the platform settles the
        /// physical monitor rect is stamped back at the new scale.</summary>
        internal static void RestoreBoundsAfterScaling(Window w, PixelRect px)
        {
            if (px.Width <= 0) return;
            Dispatcher.UIThread.Post(() =>
            {
                // WPF ReassertBoundsFor (:3021-3031): skip during a display change, on a closed window, or when that monitor rect is gone.
                if (!w.IsVisible || ConditioningControlPanel.Services.UI.DisplayChangeCoordinator.SpawnsSuppressed
                    || !ConditioningControlPanel.Avalonia.Views.Features.ScreenList.Enumerate(w).Any(s => s.Bounds == px)) return;
                var scale = w.DesktopScaling > 0 ? w.DesktopScaling : 1.0;
                w.Position = new PixelPoint(px.X, px.Y);
                w.Width = px.Width / scale;
                w.Height = px.Height / scale;
                Platform.X11Overlay.MoveResize(w, px);
            }, DispatcherPriority.Background);
        }

        /// <summary>Super Steam: the fog draws over the flat wash, which stays under it (WPF SteamLayer and
        /// PinkTintLayer are two layers in one slot). The wash steps aside behind its own veil only while Steam really
        /// replaces it (<see cref="PinkFilterOverlay.PushStepAside"/>); during a weekly try or a hold both show.</summary>
        public void SetSteam(bool on)
        {
            if (on == (_steam != null)) return;
            Content = null;   // the wash moves between the window and the stack
            if (on)
            {
                _steam = new SteamCanvas(_px, _scale);
                _stack = new Grid { IsHitTestVisible = false, Children = { _flat, _steam } };
                Content = _stack;
            }
            else
            {
                _steam = null;
                _stack?.Children.Clear();
                _stack = null;
                Content = _flat;
            }
        }

        private Grid? _stack;

        /// <summary>Tests: the fog over the wash while Steam is on, else null.</summary>
        internal SteamCanvas? Steam => _steam;

        /// <summary>Tests: the flat wash (always present, under the fog while Steam is on).</summary>
        internal Border Flat => _flat;

        /// <summary>The fog moved: draw it again.</summary>
        public void InvalidateSteam() => _steam?.InvalidateVisual();
    }
}
