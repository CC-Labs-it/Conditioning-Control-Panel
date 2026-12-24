using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Webcam;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>
    /// Quick Recal: five bubbles to look at (<see cref="BubbleStage"/>), and the gaze dot comes back to where the eyes are.
    /// The dot that remembers (WebcamTracker.Remembered) learns them, and everything it knows moves along when it was off
    /// everywhere. While the calibrated way is the one shown, what it was usually off by becomes the calibration's runtime
    /// offset, as in WPF, which looks at one dot in the middle for that. No full recalibration needed.
    ///
    /// PORTED from ConditioningControlPanel/Windows/WebcamQuickRecalWindow.xaml.cs over Platform/WebcamTracker. Deviations
    /// beside the bubbles: DialogResult becomes Close(x) (ShowDialog&lt;bool?&gt;); the hotkey hint requires both global
    /// chords to be armed.
    /// </summary>
    public partial class WebcamQuickRecalWindow : Window
    {
        private const int LearnMs = 2000;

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

        /// <summary>Set by the shell while its global Quick Recal and camera chords are armed.</summary>
        internal static Func<string?> HotkeyHint = () => null;

        public WebcamQuickRecalWindow()
        {
            AvaloniaXamlLoader.Load(this);

            _txtErrorDetail = this.FindControl<TextBlock>("TxtErrorDetail")!;
            _errorPanel = this.FindControl<Border>("ErrorPanel")!;
            this.FindControl<Grid>("Root")!.Children.Insert(0, Stage);

            // WPF QuickRecalHotkeyHint quotes both webcam chords; hidden while either is not armed here.
            var hint = HotkeyHint();
            var hotkeyHint = this.FindControl<TextBlock>("TxtHotkeyHint")!;
            hotkeyHint.Text = hint ?? "";
            hotkeyHint.IsVisible = hint != null;
            // WPF openers call App.ApplyCalibrationScreenPlacement: the bubbles must sit on the calibrated monitor.
            WebcamCalibrationWindow.PlaceOnCalibratedScreen(this);

            this.FindControl<Button>("BtnErrorClose")!.Click += (_, _) => Close(_completedOk);
            KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(_completedOk); };
        }

        protected override async void OnOpened(EventArgs e)
        {
            base.OnOpened(e);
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

        internal const string NoCalibration = "This screen isn't calibrated yet. Run Calibrate first: Quick Recal only corrects a calibration.";
        internal const string NotInLine = "The bubbles didn't line up with your calibration. Put some light on your face and try again, or run Calibrate.";

        private async Task RunSequenceAsync()
        {
            bool here = false;
            bool seen = await Stage.RunAsync((w, h) =>
            {
                // Else these bubbles would be on another monitor than the calibration, or that one has another size by now.
                here = Tracker.Calibration?.MonitorBounds is { } on && Screens.ScreenFromWindow(this)?.Bounds.Position == new PixelPoint(on.X, on.Y)
                    && Math.Abs(on.Width - w) < 2 && Math.Abs(on.Height - h) < 2;
                return Tracker.Remembers && !here ? Array.Empty<(double, double)>() : CalibrationBubbles.Few(w, h);
            });
            if (Over) return;
            if (!seen)
            {
                ShowError(WebcamCalibrationWindow.EyesNotSeen);
                return;
            }

            bool its = Tracker.Remembers, fits = true;             // which dot there is to put right
            if (its && !here || Stage.Places.Length == 0)
            {
                ShowError(NoCalibration);
                return;
            }
            if (here)
            {
                var learned = Tracker.Remembered.PutRight(Stage.Looks.Select(l => l.Look).ToList());
                await Task.WhenAny(learned, Task.Delay(TimeSpan.FromMilliseconds(LearnMs), WebcamCalibrationWindow.Time));
                if (Over) return;
                fits = !learned.IsCompleted || await learned;      // a no comes at once; what takes long is the learning
            }
            // While the dot comes from the remembered eyes, the calibrated way keeps the offset it had.
            if (!its)
            {
                var offset = GazeEngine.OffsetFor(Tracker.Calibration, Stage.Samples.Select((s, i) => (WebcamCalibrationFit.RestOf(s), (Stage.Places[i].X, Stage.Places[i].Y))).ToList());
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
        }
    }
}
