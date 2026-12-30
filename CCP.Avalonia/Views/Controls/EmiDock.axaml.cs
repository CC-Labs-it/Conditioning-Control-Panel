using System;
using System.Threading;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Controls
{
    /// <summary>
    /// THE DOCK CHIP: a 40 px pink ring at the bottom of the nav rail with EMI's live face in it.
    /// Click summons her, click again sends her away.
    ///
    /// PORTED from ConditioningControlPanel/Controls/EmiDock.xaml.cs. Deviations:
    ///  - <c>App.EmiDesk</c> is the head's <c>EmiDeskService.Instance</c> (Toggle, OutChanged,
    ///    AvatarMuted). The mini face mirrors the widget's <c>FaceChanged</c> feed while she is out
    ///    (WPF binds EmiFace.Face/Small/Flat), using the adapted ink-box renderer.
    ///  - No KnockRequested subscription: WPF still subscribes, but nothing raises it any more -
    ///    its only caller, MainWindow.QueueEmiKnock, lost its last call site when the first-show
    ///    replaced the knock (commit 1df40c54e). <see cref="StartKnock"/> stays public for a future
    ///    caller and is what WPF's handler would run.
    ///  - The four WPF keyframe timelines become one Avalonia <see cref="Animation"/> on the ring
    ///    (stroke colour, thickness) plus one on a sibling glow Border (opacity and BoxShadow blur
    ///    0..16, WPF's DropShadowEffect Opacity/BlurRadius). Both run three times and stop.
    ///  - The frozen-brush guard is gone: Avalonia brushes do not freeze.
    /// </summary>
    public partial class EmiDock : UserControl
    {
        private readonly Button _btnChip;
        private readonly Ellipse _ring;
        private readonly TextBlock _txtMuted;
        private readonly Windows.EmiDesk.EmiFace _miniFace;
        private readonly Border _glow;

        /// <summary>The widget whose face the mini face is mirroring, or null while it rests.</summary>
        private Windows.EmiDesk.EmiDeskWindow? _faceSource;

        /// <summary>True only while the six seconds of pulses are running.</summary>
        private bool _knocking;
        private CancellationTokenSource? _knock;

        /// <summary>Test seam: the running knock's timelines (null at rest). Avalonia 12 keeps
        /// IClock/ClockBase internal, so tests read the timelines instead of stepping time (P08).</summary>
        internal Animation? KnockRing { get; private set; }
        internal Animation? KnockGlow { get; private set; }
        internal bool IsKnocking => _knocking;

        public EmiDock()
        {
            AvaloniaXamlLoader.Load(this);
            _btnChip = this.FindControl<Button>("BtnChip")!;
            _ring = this.FindControl<Ellipse>("Ring")!;
            _txtMuted = this.FindControl<TextBlock>("TxtMuted")!;
            _miniFace = this.FindControl<Windows.EmiDesk.EmiFace>("MiniFace")!;
            _glow = this.FindControl<Border>("RingGlow")!;

            _btnChip.Click += OnChipClick;
            // WPF EmiDock.xaml.cs:57-107: follow the service while loaded, let go when unloaded.
            var svc = Windows.EmiDesk.EmiDeskService.Instance;
            Loaded += (_, _) => { svc.OutChanged += OnOutChanged; Refresh(svc.IsOut, svc.AvatarMuted); };
            Unloaded += (_, _) => { svc.OutChanged -= OnOutChanged; MirrorFace(null); StopKnock(); };
        }

        private void OnOutChanged(object? sender, bool isOut) =>
            global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                Refresh(isOut, Windows.EmiDesk.EmiDeskService.Instance.AvatarMuted));

        /// <summary>Show or hide the muted pill. The pill states a FACT about right now, so the
        /// host asks the same gate the tube asks: it is never shown just because the setting is on.
        /// The pulses SURVIVE her arrival (WPF :141-147): the knock summons her itself, so stopping
        /// here would kill them in the frame they start. A click still cuts them short.</summary>
        public void Refresh(bool isOut, bool avatarMuted = false)
        {
            // WPF :150-163: point the mini face at the live widget, or let it rest.
            MirrorFace(isOut ? Windows.EmiDesk.EmiDeskService.Instance.Window : null);
            _txtMuted.IsVisible = avatarMuted;
        }

        /// <summary>Follow <paramref name="desk"/>'s face (null: rest). Pushed, never polled, and
        /// let go when she leaves or the rail drops the chip, so a torn-down widget is not kept alive.</summary>
        private void MirrorFace(Windows.EmiDesk.EmiDeskWindow? desk)
        {
            if (!ReferenceEquals(_faceSource, desk))
            {
                if (_faceSource != null) _faceSource.FaceChanged -= OnFaceChanged;
                _faceSource = desk;
                if (desk != null) desk.FaceChanged += OnFaceChanged;
            }
            Mirror();
        }

        private void OnFaceChanged(object? sender, string face) => Mirror();

        /// <summary>WPF EmiDock.xaml.cs:150-162 binds Face, Small and Flat; resting is <c>Draw(RestFace)</c>, which clears both flags.</summary>
        private void Mirror()
        {
            var desk = _faceSource;
            _miniFace.Small = desk?.FaceSmall ?? false;
            _miniFace.Flat = desk?.FaceFlat ?? false;
            _miniFace.Face = desk?.Face ?? ConditioningControlPanel.Services.EmiDesk.EmiChains.RestFace;
        }

        private void OnChipClick(object? sender, RoutedEventArgs e)
        {
            e.Handled = true;
            StopKnock();
            var svc = Windows.EmiDesk.EmiDeskService.Instance;
            if (!svc.IsOut && svc.Window?.IsVisible != true && !CoreSettings.Current.EmiDeskEnabled)
            {
                NotifyDisabled();
                return;
            }
            svc.Toggle();
        }

        private void NotifyDisabled()
        {
            try
            {
                App.Notifications?.Show(
                    ConditioningControlPanel.Localization.Loc.Get("emi_desk_disabled_toast"),
                    Helpers.NotificationType.Info,
                    TimeSpan.FromSeconds(5),
                    ConditioningControlPanel.Localization.Loc.Get("emi_desk_disabled_action"),
                    OpenEmiDeskSettings);
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "[EmiDesk] disabled toast failed");
            }
        }

        private void OpenEmiDeskSettings()
        {
            try
            {
                var shell = TopLevel.GetTopLevel(this) as Windows.MainShellWindow ?? Windows.MainShellWindow.Current;
                if (shell == null) return;
                if (!shell.IsVisible) shell.ShowFromTray();
                else if (shell.WindowState == WindowState.Minimized)
                {
                    shell.WindowState = WindowState.Normal;
                    shell.Activate();
                }
                shell.OpenAppSettingsSection("emidesk");
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "[EmiDesk] open EMI Desk settings failed");
            }
        }

        // ============================================================================================
        //  THE KNOCK
        // ============================================================================================

        /// <summary>One pulse: a fast swell and a slow fall. Three of these is the whole knock.</summary>
        private const int PulseMs = 2000;

        /// <summary>Pulses. Three reads as deliberate; more reads as a notification badge.</summary>
        private const int PulseCount = 3;

        /// <summary>Her pink at rest.</summary>
        private static readonly Color RestPink = Color.FromRgb(0xFF, 0x69, 0xB4);

        /// <summary>...and the brighter pink each swell reaches.</summary>
        private static readonly Color HotPink = Color.FromRgb(0xFF, 0xC4, 0xE8);

        /// <summary>The ring's resting stroke, restored by hand when the pulses are taken off.</summary>
        private const double RestThickness = 2.0;

        /// <summary>
        /// Three pink pulses over about six seconds, and then quiet forever. The ring, never the
        /// face. Nothing starts unless the chip is really loaded into a window.
        /// </summary>
        public void StartKnock()
        {
            try
            {
                if (_knocking) return;
                if (!IsLoaded) return;

                _knocking = true;
                _knock = new CancellationTokenSource();
                var span = TimeSpan.FromMilliseconds(PulseMs);
                var repeat = new IterationCount(PulseCount);

                // The swell is fast and the fall is slow: a pulse that decays reads as a knock, a
                // pulse that is symmetrical reads as a warning light.
                var ring = new Animation { Duration = span, IterationCount = repeat };
                ring.Children.Add(Frame(0.00, new Setter(Shape.StrokeProperty, new SolidColorBrush(RestPink)), new Setter(Shape.StrokeThicknessProperty, RestThickness)));
                ring.Children.Add(Frame(0.18, new Setter(Shape.StrokeProperty, new SolidColorBrush(HotPink)), new Setter(Shape.StrokeThicknessProperty, 3.2)));
                ring.Children.Add(Frame(0.55, new Setter(Shape.StrokeProperty, new SolidColorBrush(RestPink)), new Setter(Shape.StrokeThicknessProperty, RestThickness)));
                ring.Children.Add(Frame(1.00, new Setter(Shape.StrokeProperty, new SolidColorBrush(RestPink)), new Setter(Shape.StrokeThicknessProperty, RestThickness)));

                var glowAnim = new Animation { Duration = span, IterationCount = repeat };
                glowAnim.Children.Add(Frame(0.00, new Setter(OpacityProperty, 0.0), new Setter(Border.BoxShadowProperty, Glow(0))));
                glowAnim.Children.Add(Frame(0.18, new Setter(OpacityProperty, 0.95), new Setter(Border.BoxShadowProperty, Glow(16))));
                glowAnim.Children.Add(Frame(0.55, new Setter(OpacityProperty, 0.0), new Setter(Border.BoxShadowProperty, Glow(0))));
                glowAnim.Children.Add(Frame(1.00, new Setter(OpacityProperty, 0.0), new Setter(Border.BoxShadowProperty, Glow(0))));

                // ONE of the two carries the tidy-up: its task completes once the whole repeat
                // count is spent, and StopKnock is idempotent, so a click landing mid-pulse and
                // the natural end both arrive at the same place.
                var token = _knock.Token;
                KnockRing = ring;
                KnockGlow = glowAnim;
                _ = glowAnim.RunAsync(_glow, token);
                ring.RunAsync(_ring, token).ContinueWith(_ => global::Avalonia.Threading.Dispatcher.UIThread.Post(StopKnock));

                Log.Information("[EmiDesk] the dock chip is knocking");
            }
            catch (Exception ex)
            {
                _knocking = false;
                Log.Warning(ex, "[EmiDesk] dock chip knock failed to start");
            }
        }

        /// <summary>WPF EmiDock.xaml.cs:292-296 DropShadowEffect (depth 0, #FF69B4) at <paramref name="blur"/>.</summary>
        internal static BoxShadows Glow(double blur) =>
            new(new BoxShadow { Blur = blur, Color = RestPink });

        private static KeyFrame Frame(double cue, params Setter[] setters)
        {
            var f = new KeyFrame { Cue = new Cue(cue) };
            foreach (var s in setters) f.Setters.Add(s);
            return f;
        }

        /// <summary>Put the ring back exactly as it was, and never knock again. Idempotent.</summary>
        private void StopKnock()
        {
            try
            {
                if (!_knocking) return;
                _knocking = false;

                _knock?.Cancel();
                _knock?.Dispose();
                _knock = null;
                KnockRing = KnockGlow = null;

                _ring.Stroke = new SolidColorBrush(RestPink);
                _ring.StrokeThickness = RestThickness;
                _glow.Opacity = 0;
                _glow.BoxShadow = Glow(0);
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "[EmiDesk] dock chip knock stop failed");
            }
        }
    }
}
