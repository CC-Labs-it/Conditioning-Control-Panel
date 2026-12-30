using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Webcam;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>
    /// Quick Recal: one bubble to follow with the eyes (<see cref="BubbleStage"/>), and the gaze dot comes back to where they
    /// are. The dot that remembers (WebcamTracker.Remembered) learns its way, and everything it knows moves along when it was
    /// off everywhere. While the calibrated way is the one shown, five bubbles to look at come up instead: eyes that follow
    /// one put that way more wrong than it was (measured). What it was usually off by becomes the calibration's runtime
    /// offset, as in WPF, which looks at one dot in the middle for that. No full recalibration needed.
    ///
    /// PORTED from ConditioningControlPanel/Windows/WebcamQuickRecalWindow.xaml.cs over Platform/WebcamTracker. Deviations
    /// beside the bubbles: DialogResult becomes Close(x) (ShowDialog&lt;bool?&gt;); the hotkey hint requires both global
    /// chords to be armed.
    /// </summary>
    public partial class WebcamQuickRecalWindow : Window
    {
        private const int LearnMs = 2000, LoadMs = 3000, SettleMs = 400;

        private bool _cancelled, _completedOk;
        private static readonly HashSet<WebcamQuickRecalWindow> Active = new();
        internal static bool IsShowing => Active.Count != 0;

        internal static void CloseAllForPanic()
        {
            foreach (var window in new List<WebcamQuickRecalWindow>(Active)) window.Close(false);
        }
        private static WebcamTracker Tracker => WebcamTracker.Instance;

        internal BubbleStage Stage { get; } = new();
        private readonly TextBlock _txtErrorDetail;
        private readonly Border _errorPanel;
        private readonly StackPanel _heading;
        private readonly Button _btnErrorClose;

        /// <summary>Set by the shell while its global Quick Recal and camera chords are armed.</summary>
        internal static Func<string?> HotkeyHint = () => null;

        public WebcamQuickRecalWindow()
        {
            AvaloniaXamlLoader.Load(this);
            GazeBackdrop.Colour(this);

            _txtErrorDetail = this.FindControl<TextBlock>("TxtErrorDetail")!;
            _errorPanel = this.FindControl<Border>("ErrorPanel")!;
            _heading = this.FindControl<StackPanel>("Heading")!;
            _btnErrorClose = this.FindControl<Button>("BtnErrorClose")!;
            this.FindControl<Grid>("Root")!.Children.Insert(0, Stage);

            // WPF QuickRecalHotkeyHint quotes both webcam chords; hidden while either is not armed here.
            var hint = HotkeyHint();
            var hotkeyHint = this.FindControl<TextBlock>("TxtHotkeyHint")!;
            hotkeyHint.Text = hint ?? "";
            hotkeyHint.IsVisible = hint != null;
            // WPF openers call App.ApplyCalibrationScreenPlacement: the bubbles must sit on the calibrated monitor.
            WebcamCalibrationWindow.PlaceOnCalibratedScreen(this);

            _btnErrorClose.Click += (_, _) => Close(_completedOk);
            AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        }

        private void OnWindowKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            if (!_completedOk) _cancelled = true;
            Close(_completedOk);
        }

        protected override async void OnOpened(EventArgs e)
        {
            base.OnOpened(e);
            WebcamCalibrationWindow.ReconcileMonitorBounds(this, enterFullScreen: true);
            var expectedW = Width;
            var expectedH = Height;
            Dispatcher.UIThread.Post(() =>
            {
                if (IsVisible && !_cancelled
                    && (X11Overlay.BackendOf(TryGetPlatformHandle()) == OverlayBackend.X11
                        || (Math.Abs(Width - expectedW) <= 1 && Math.Abs(Height - expectedH) <= 1)))
                    WebcamCalibrationWindow.ReconcileMonitorBounds(this, enterFullScreen: true);
            }, DispatcherPriority.Loaded);
            Activate();
            Focus();
            Active.Add(this);
            if (!Tracker.IsRunning)
            {
                ShowError("Webcam tracking is not running. Start tracking before quick-recalibrating.");
                return;
            }
            if (Tracker.Calibration == null)
            {
                ShowError(NoCalibration);
                return;
            }
            Tracker.StateChanged += OnTrackerStateChanged;
            Tracker.Remembered.Collecting = true;
            try { await RunSequenceAsync(); }
            catch (Exception ex)
            {
                Log.Warning(ex, "WebcamQuickRecalWindow: quick-recal sequence threw");
                ShowError("Quick recal failed unexpectedly. See logs/app.log for details.");
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            _cancelled = true;
            Active.Remove(this);
            base.OnClosed(e);
            Stage.Cancel();
            Tracker.StateChanged -= OnTrackerStateChanged;
            Tracker.Remembered.Collecting = WebcamCalibrationWindow.IsShowing;   // it may have opened over this one
        }

        private void OnTrackerStateChanged()
        {
            if (!Tracker.IsRunning) Close(false);
        }

        /// <summary>Closed, or the webcam went off (panic, consent taken back) and the window is about to.</summary>
        private bool Over => _cancelled || !Tracker.IsRunning;

        internal const string NoCalibration = "No calibration yet. Run Calibrate first: Quick Recal only corrects a calibration.";
        internal const string OtherScreen = "Your calibration is for another screen, or for another resolution of this one. Run Calibrate here first: Quick Recal only corrects a calibration.";
        internal const string NotInLine = "That didn't line up with your calibration. Put some light on your face and try again, or run Calibrate.";

        /// <summary>How many of the calibration's points one of this window's is: Windows' scale may have changed since, or
        /// differ between two monitors. Null when these bubbles would be elsewhere than the calibration has them: it was
        /// made on another monitor, or at another resolution of this one.</summary>
        private double? ItsPoints()
        {
            if (Tracker.Calibration?.MonitorBounds is not { DeviceName: not null, DpiScale: > 0 } on || Screens.ScreenFromWindow(this) is not { } screen) return 1;   // a very old one does not say
            if (screen.Bounds.Position != new PixelPoint(on.X, on.Y)) return null;
            // On some desktops a window's size and scale do not add up to its screen. The calibration's did not either then.
            if (Math.Abs(on.Width - Bounds.Width) < 2 && Math.Abs(on.Height - Bounds.Height) < 2 && Math.Abs(on.DpiScale - RenderScaling) < .01) return 1;
            bool Like(double its, double now) => Math.Abs(its - now) < now * .1;   // a panel may have taken some of the calibration's window
            return Like(on.Width * on.DpiScale, screen.Bounds.Width) && Like(on.Height * on.DpiScale, screen.Bounds.Height) ? RenderScaling / on.DpiScale : null;
        }

        private async Task RunSequenceAsync()
        {
            if (ItsPoints() == null) await Task.Delay(TimeSpan.FromMilliseconds(SettleMs), WebcamCalibrationWindow.Time);   // some desktops move a window after they have shown it
            if (Over) return;
            double points = 0;
            (double W, double H)? Room(double w, double h)
            {
                // Asked once more: the scale of a window that has just come up can change while its words are read.
                if (ItsPoints() is not { } now) return null;
                Stage.Points = points = now;
                // Where a panel took some of the calibration's window, its points end earlier than this one's.
                var on = Tracker.Calibration?.MonitorBounds;
                double Inside(double mine, int? its) => its > 0 ? Math.Min(mine, its.Value / points) : mine;
                return (Inside(w, on?.Width), Inside(h, on?.Height));
            }
            (double, double)[] Five(double w, double h) => Room(w, h) is var (rw, rh) ? CalibrationBubbles.Few(rw, rh) : Array.Empty<(double, double)>();
            // Whoever opens this right after the webcam came on: what is remembered may still be loading.
            await Task.WhenAny(Tracker.Remembered.Settled(), Task.Delay(TimeSpan.FromMilliseconds(LoadMs), WebcamCalibrationWindow.Time));
            if (Over) return;
            bool its = Tracker.Remembers, seen = false;            // which dot there is to put right
            if (ItsPoints() != null)                               // else nobody has to read about bubbles
            {
                double from = WebcamTracker.Seconds;
                seen = its
                    ? await Stage.FollowAsync((w, h) => { _heading.IsVisible = false; return Room(w, h); })   // the bubble comes by there, and eyes stay on words
                    : await Stage.RunAsync(Five);
                _heading.IsVisible = true;
                if (its && !seen && !Over && points > 0 && Tracker.Remembered.Slow(from)) seen = await Stage.RunAsync(Five);
            }
            if (Over) return;
            if (points == 0)
            {
                ShowError(OtherScreen);
                return;
            }
            if (!seen || its && Stage.Looks.Count < RememberedGaze.FewThere)
            {
                ShowError(WebcamCalibrationWindow.EyesNotSeen);
                return;
            }

            var learned = Tracker.Remembered.PutRight(Stage.Looks.Select(l => l.Look).ToList());
            await Task.WhenAny(learned, Task.Delay(TimeSpan.FromMilliseconds(LearnMs), WebcamCalibrationWindow.Time));
            if (Over) return;
            bool fits = !learned.IsCompleted || await learned;     // a no comes at once; what takes long is the learning
            // While the dot comes from the remembered eyes, the calibrated way keeps the offset it had.
            if (!its)
            {
                var offset = GazeEngine.OffsetFor(Tracker.Calibration, Stage.Samples.Select((s, i) => (WebcamCalibrationFit.RestOf(s), (Stage.Places[i].X * points, Stage.Places[i].Y * points))).ToList());
                if (offset is var (dx, dy))
                {
                    Tracker.SetRuntimeOffset(new RuntimeOffsetData { Dx = dx, Dy = dy, CapturedAt = DateTime.UtcNow }, persist: true);
                    Log.Information("WebcamQuickRecalWindow: offset captured dx={Dx:F1} dy={Dy:F1}", dx, dy);
                }
                fits = offset != null;
            }
            if (!fits)
            {
                ShowError(NotInLine);
                return;
            }

            _completedOk = true;
            Play("chime3.mp3", 0.55f);   // CalibrationSoundService.QuickRecalComplete
            await Stage.SayAsync("Done.");
            if (!_cancelled) Close(true);
        }

        /// <summary>CalibrationSoundService.Play: master volume on the ^1.5 curve, silence when missing.</summary>
        internal static void Play(string file, float multiplier)
        {
            try
            {
                float v = (float)Math.Pow(CoreSettings.Current.MasterVolume / 100f * multiplier, 1.5);
                if (v <= 0.001f) return;
                var path = CuePath(file);
                if (System.IO.File.Exists(path)) CoreAudio.PlayOneShot(path, v, "calibration");
            }
            catch (Exception ex) { Log.Debug("Quick recal sound {File} failed: {Error}", file, ex.Message); }
        }

        /// <summary>WPF CalibrationSoundService.cs:38: ModResourceResolver.ResolveAudioPath, so a mod's cue wins.</summary>
        internal static string CuePath(string file) => SoundPath.Resolve(file);

        /// <summary>The WPF original's error path: no tracking, or no calibration to correct.</summary>
        private void ShowError(string detail)
        {
            _txtErrorDetail.Text = detail;
            _errorPanel.IsVisible = true;
            _btnErrorClose.Focus();
        }
    }
}
