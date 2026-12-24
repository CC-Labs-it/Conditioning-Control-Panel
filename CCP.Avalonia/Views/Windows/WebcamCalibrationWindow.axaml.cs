using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Webcam;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>
    /// Fullscreen gaze calibration: a page that says what comes, thirteen bubbles to look at (<see cref="BubbleStage"/>),
    /// and a last page on which the gaze dot is live and more bubbles come up to pop with it. Both ways of finding the dot
    /// learn from the same thirteen: the calibrated one through Core WebcamCalibrationFit, which the WPF window calls too,
    /// saved to the same profile file in the same format; and the one that remembers (WebcamTracker.Remembered).
    ///
    /// WPF (ConditioningControlPanel/Windows/WebcamCalibrationWindow.xaml.cs) shows sixteen dots in rows, then asks for
    /// blinks and an open mouth that nothing is learned from, then offers two tests behind buttons. Here nothing goes live
    /// before the calibration makes sense and is saved, so Escape, a tracker stop (panic, revoke) and the X leave
    /// everything as it was.
    /// </summary>
    public partial class WebcamCalibrationWindow : Window
    {
        private const int LearnMs = 3000;   // how long the dot may keep the last page waiting for what it learns

        /// <summary>Clock for every wait of both calibrations; tests step a manual one instead of sleeping.</summary>
        internal static TimeProvider Time = TimeProvider.System;
        private static WebcamTracker Tracker => WebcamTracker.Instance;

        internal BubbleStage Stage { get; } = new();
        private readonly Border _shortcutHintBanner, _introPanel, _errorPanel, _verifyPanel;
        private readonly TextBlock _txtErrorDetail;
        private readonly TaskCompletionSource<bool> _introDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _cancelled, _completedOk, _subscribed;

        /// <summary>True while a calibration window is on screen (the 6-blink gesture checks it).</summary>
        public static bool IsShowing { get; private set; }

        /// <summary>The user asked to redo (last page, or Yes on the inaccurate-fit prompt);
        /// <see cref="ShowDialogWithRecalibrate"/> re-opens while this is true.</summary>
        public bool WantsRecalibrate { get; private set; }

        private static readonly HashSet<WebcamCalibrationWindow> Active = new();
        internal static void CloseAllForPanic()
        {
            foreach (var window in Active.ToArray()) window.Close();
        }

        public WebcamCalibrationWindow()
        {
            AvaloniaXamlLoader.Load(this);
            GazeBackdrop.Colour(this);

            _shortcutHintBanner = this.FindControl<Border>("ShortcutHintBanner")!;
            _introPanel = this.FindControl<Border>("IntroPanel")!;
            _errorPanel = this.FindControl<Border>("ErrorPanel")!;
            _txtErrorDetail = this.FindControl<TextBlock>("TxtErrorDetail")!;
            _verifyPanel = this.FindControl<Border>("VerifyPanel")!;
            this.FindControl<Grid>("Root")!.Children.Insert(0, Stage);

            // topmost: true so the popup layers above this full-screen calibration window.
            this.FindControl<Button>("BtnCalibrationHelp")!.Click += (_, _) =>
                HelpVideoWindow.Show(HelpContentService.GetContent("WebcamCalibration"), this, topmost: true);
            this.FindControl<Button>("BtnIntroContinue")!.Click += (_, _) => _introDone.TrySetResult(true);
            this.FindControl<Button>("BtnErrorClose")!.Click += (_, _) => Close(_completedOk);
            this.FindControl<Button>("BtnVerifyRecalibrate")!.Click += (_, _) => { WantsRecalibrate = true; Close(false); };
            this.FindControl<Button>("BtnVerifyDone")!.Click += (_, _) => Close(true);
            KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(_completedOk); };
            AddHandler(PointerMovedEvent, (_, e) => Stage.MouseAt(e.GetPosition(this)), RoutingStrategies.Tunnel, handledEventsToo: true);
            Opened += Window_Opened;
            Loaded += Window_Loaded;
            Active.Add(this);
            Closed += Window_Closed;

            IsShowing = true;
        }

        private void Window_Opened(object? sender, EventArgs e)
        {
            // Tests that set explicit Width/Height stay untouched.
            if (double.IsNaN(Width) || double.IsNaN(Height))
                PlaceOnCalibratedScreen(this, Owner as Window);
        }

        private async void Window_Loaded(object? sender, RoutedEventArgs e)
        {
            if (!Tracker.IsRunning)
            {
                ShowError("Webcam tracking is not running. Start tracking before calibrating.");
                return;
            }
            // Auto-close if tracking ends mid-flow (panic, consent revoked, camera gone).
            Tracker.StateChanged += OnTrackerStateChanged;
            _subscribed = true;

            // The bubbles wait for Start (ESC cancels).
            _introPanel.IsVisible = _shortcutHintBanner.IsVisible = true;
            if (!await _introDone.Task || _cancelled) return;
            _introPanel.IsVisible = _shortcutHintBanner.IsVisible = false;
            try { await RunSequenceAsync(); }
            catch (Exception ex)
            {
                Log.Warning(ex, "WebcamCalibrationWindow: calibration sequence threw");
                ShowError("Calibration failed unexpectedly. See logs/app.log for details.");
            }
        }

        private void Window_Closed(object? sender, EventArgs e)
        {
            Active.Remove(this);
            IsShowing = false;
            _cancelled = true;
            _introDone.TrySetResult(false);
            Stage.Cancel();
            GazeDebugCursor.Hide(GazeDebugCursor.VerifyKey);
            if (!_subscribed) return;
            Tracker.StateChanged -= OnTrackerStateChanged;
            Tracker.Remembered.Collecting = WebcamQuickRecalWindow.IsShowing;
            Tracker.RememberOn(Tracker.Calibration?.MonitorBounds);
        }

        /// <summary>The monitor this window covers (WPF Screen.FromHandle), with the window's own size: every bubble
        /// is placed in this space.</summary>
        private MonitorBoundsRecord Here()
        {
            var here = new MonitorBoundsRecord { Width = (int)Bounds.Width, Height = (int)Bounds.Height, DpiScale = RenderScaling };
            if (Screens.ScreenFromWindow(this) is { } sc)
            {
                here.DeviceName = Platform.WebcamScreens.Name(sc);
                here.X = sc.Bounds.X;
                here.Y = sc.Bounds.Y;
            }
            return here;
        }

        private void OnTrackerStateChanged()
        {
            if (!Tracker.IsRunning) Close(false);
        }

        /// <summary>Closed, or the webcam went off (panic, consent taken back) and the window is about to.</summary>
        private bool Over => _cancelled || !Tracker.IsRunning;

        private async Task RunSequenceAsync()
        {
            Tracker.RememberOn(Here());
            Tracker.Remembered.Collecting = true;
            bool seen = await Stage.RunAsync(CalibrationBubbles.All);
            if (Over) return;
            if (!seen)
            {
                ShowError(EyesNotSeen);
                return;
            }

            var verdict = await Tracker.Remembered.Judge(Stage.Looks.Select(l => l.Look).ToList());
            if (Over) return;
            var missed = Stage.Looks.Where(l => !verdict.There.Contains(l.Look)).Select(l => l.Place).ToList();
            var used = Enumerable.Range(0, Stage.Places.Length).Except(missed).ToList();   // a bubble the eyes never came to teaches neither way
            var fit = WebcamCalibrationFit.Fit(used.Select(i => Stage.Samples[i]).ToList(), Stage.Poses,
                used.Select(i => new OpenCvSharp.Point2d(Stage.Places[i].X, Stage.Places[i].Y)).ToArray(), Bounds.Width, Bounds.Height);
            Log.Information("[Webcam] calibration: {Looks} of {Places} looks, good {Good}, bubbles missed: {Missed}, calibrated way rms {Rx:F0} x {Ry:F0} DIPs",
                Stage.Looks.Count, Stage.Places.Length, verdict.Good, missed, fit.RmsX, fit.RmsY);
            if (fit.Data is not { } data)
            {
                ShowError("Couldn't fit calibration from your samples. The points may have been too similar. Try again and make sure to look right at each bubble.");
                return;
            }

            // The calibrated way is often far off, also when the eyes were on every bubble, so it is only asked when there is
            // nothing better to ask. Another round for nothing is what makes people give up.
            if (!(verdict.Good ?? !fit.TooInaccurate))
            {
                // WPF WebcamCalibrationWindow.xaml.cs:389-397: a Yes/No MessageBox, and No keeps this one whatever there was.
                // That may have been a better one, or somebody else's, or one for another screen: only who sits here knows.
                var asked = Dialogs.MessageDialog.AskYesNoCancelAsync(this, InaccurateTitle, InaccurateText, Dialogs.MessageIcon.Warning,   // :392 Warning
                    TryAgain, UseThis, Tracker.Calibration != null ? KeepLast : null);
                // "ESC cancels at any time", and this box takes none by itself.
                foreach (var box in OwnedWindows.OfType<Dialogs.MessageDialog>()) box.KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(false); };
                bool? again = await asked;
                if (Over) return;
                WantsRecalibrate = again == true;
                if (again != false) { Close(false); return; }
                Log.Information("WebcamCalibration: user kept low-quality calibration");
            }

            data.MonitorBounds = Here();   // the monitor calibration ran on, for calibrated-screen placement
            if (!Tracker.ApplyCalibration(data))
            {
                ShowError("Couldn't save the calibration. See logs/app.log for details.");
                return;
            }
            var learned = Tracker.Remembered.Calibrated(verdict);
            App.Notifications.Dismiss(LegacyNoticeKey); // WPF WebcamCalibrationWindow.xaml.cs:445-447
            CoreSettings.Current.WebcamCalibrated = true;
            CoreSettings.Current.WebcamCalibrationMode = "SixteenPoint";   // the file's format, whatever was looked at
            CoreSettings.Save();
            _completedOk = true;
            WebcamQuickRecalWindow.Play("result.mp3", 0.6f);   // CalibrationSoundService.CalibrationVerified

            _verifyPanel.IsVisible = _shortcutHintBanner.IsVisible = true;
            await Task.WhenAny(learned, Task.Delay(TimeSpan.FromMilliseconds(LearnMs), Time));
            if (Over) return;
            GazeDebugCursor.Show(GazeDebugCursor.VerifyKey);
            UpdateLayout();
            await Stage.PlayAsync(_verifyPanel.Bounds, _shortcutHintBanner.Bounds);
        }

        internal const string EyesNotSeen = "Your eyes couldn't be seen well enough. Put some light on your face, sit so that the webcam sees all of it, and try again.";

        internal const string LegacyNoticeKey = "recalibrate-multimonitor";

        internal const string InaccurateTitle = "Calibration inaccurate";
        internal const string InaccurateText =
            "This calibration came out very inaccurate: the bubbles didn't line up, so eye tracking would be unreliable.\n\n" +
            "For a better result: good, even lighting; avoid glare on glasses (or try without them); and look right at each bubble until it pops.\n\n" +
            "Try the calibration again?";
        internal const string TryAgain = "Try again", UseThis = "Use this one", KeepLast = "Keep the last one";

        /// <summary>Shows the dialog, re-opening while the user asks to recalibrate; true when a
        /// calibration was accepted. Opens on the calibrated monitor (WPF ApplyCalibrationScreenPlacement).</summary>
        public static async Task<bool?> ShowDialogWithRecalibrate(Window owner)
        {
            bool? final;
            while (true)
            {
                var dlg = new WebcamCalibrationWindow();
                PlaceOnCalibratedScreen(dlg, owner);
                final = await dlg.ShowDialogSafe<bool?>(owner);
                if (!dlg.WantsRecalibrate) break;
            }
            return final;
        }

        /// <summary>WPF: calibration, Quick Recal and tracker test all use the user's monitor choice.</summary>
        internal static void PlaceOnCalibratedScreen(Window window) => PlaceOnCalibratedScreen(window, null);

        internal static void PlaceOnCalibratedScreen(Window window, Window? owner)
        {
            var screens = window.Screens.All;
            if (screens.Count == 0 && owner != null) screens = owner.Screens.All;
            var screen = Platform.WebcamScreens.Resolve(screens, CoreSettings.Current.WebcamCalibrationScreen)
                ?? (owner != null ? owner.Screens.ScreenFromWindow(owner) : null)
                ?? window.Screens.Primary
                ?? owner?.Screens.Primary
                ?? screens.FirstOrDefault();
            if (screen != null && ApplyMonitorBounds(window, screen.Bounds, screen.Scaling)) return;
            Platform.WebcamScreens.Place(window);
        }

        /// <summary>Span the full target monitor in DIPs before Show so KWin/X11 and Windows both map full-screen. On Linux
        /// XWayland/KWin a borderless window can be moved or shrunk all the same when it comes up; then it is put back once.</summary>
        internal static bool ApplyMonitorBounds(Window window, PixelRect bounds, double scaling)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return false;
            double scale = scaling > 0 ? scaling : 1.0;
            void Again(object? sender, EventArgs e)
            {
                window.Opened -= Again;
                if (window.Position != bounds.Position || window.ClientSize.Width < bounds.Width / scale - 2 || window.ClientSize.Height < bounds.Height / scale - 2)
                    ApplyMonitorBounds(window, bounds, scale);
            }
            if (!window.IsVisible) window.Opened += Again;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.WindowState = WindowState.Normal;
            window.Position = bounds.Position;
            window.Width = bounds.Width / scale;
            window.Height = bounds.Height / scale;
            return true;
        }

        private void ShowError(string detail)
        {
            _introPanel.IsVisible = false;
            _txtErrorDetail.Text = detail;
            _errorPanel.IsVisible = true;
        }
    }
}
