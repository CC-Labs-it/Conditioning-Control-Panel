using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Webcam;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>
    /// Fullscreen 16-point gaze calibration (4×4 grid), PORTED from
    /// ConditioningControlPanel/Windows/WebcamCalibrationWindow.xaml.cs over Platform/WebcamTracker
    /// (OnRawIris / OnHeadPose / OnBlink / OnMouthOpen / StateChanged / SetCalibrationLive / ApplyCalibration). The
    /// fit is Core WebcamCalibrationFit, which the WPF window calls too; the result is saved to the
    /// same profile file in the same format (WebcamCalibrationData.Save).
    ///
    /// Same retries, messages and gesture checks as WPF. Deviations: the dots go by in about 18 s instead of 30, because
    /// each waits for the eyes to come to rest on it instead of allowing the slowest time (measured on a recording: the
    /// fit is as good, also when the eyes come 0.4 s late to every other dot); each accepted
    /// calibration also teaches that dot (WebcamTracker.Remembered); Escape, a tracker stop
    /// (panic, revoke) or the X before the save restores the previously live calibration (WPF leaves the
    /// unsaved candidate live); Close(bool) for DialogResult; Screens.ScreenFromWindow for the monitor.
    /// Verify's and the bubble test's live cursor is the shared gaze cursor overlay, held by the keys WPF uses
    /// (GazeDebugCursor "calibration-verify" / "calibration-bubbletest"), so it also shows off this window on another
    /// monitor. The bubble test's rules are Core BubbleAccuracyTest, shared with WPF.
    /// The ring pulse and the bubble pop are stepped on the window clock: Avalonia's Animation cannot target a Transform.
    /// </summary>
    public partial class WebcamCalibrationWindow : Window
    {
        private const int ReadyMs = 500, SampleMs = 500, SampleCeilingMs = 4000, SampleSliceMs = 100;
        private const int LateMs = 700;   // how much longer a dot may take when the eyes came late to it
        private const int LongReadyMs = 900, MaxAttemptsPerPoint = 2;   // for the first dot (the eyes were on the button) and a second try
        private const int GetReadyMs = 600, DetectedMs = 300, CloseMouthMs = 400;   // the gesture checks: just long enough to be seen, a prompt waits for its gesture anyway
        private const int MinSamplesPerPoint = WebcamCalibrationFit.MinSamplesPerPoint, RingFullSampleTarget = MinSamplesPerPoint;
        private const double LandedS = .1, RestS = .5;   // a last small jump of the eyes while a dot is sampled; how long they rested on a bubble

        /// <summary>Clock for every wait of the flow; tests step a manual one instead of sleeping.</summary>
        internal static TimeProvider Time = TimeProvider.System;
        private static Task Delay(int ms) => Task.Delay(TimeSpan.FromMilliseconds(ms), Time);
        private static WebcamTracker Tracker => WebcamTracker.Instance;

        private readonly Canvas _dotCanvas;
        private readonly Ellipse _dot;
        private readonly Ellipse _dotRingBg;
        private readonly Ellipse _dotRingFg;
        private readonly ScaleTransform _dotRingScale;
        private readonly Border _shortcutHintBanner;
        private readonly StackPanel _statusPanel;
        private readonly TextBlock _txtTitle;
        private readonly TextBlock _txtStatus;
        private readonly TextBlock _txtProgress;
        private readonly Border _introPanel;
        private readonly Grid _validationPanel;
        private readonly IconGlyph _txtValidationCue;
        private readonly TextBlock _txtValidationPrompt;
        private readonly TextBlock _txtValidationDetail;
        private readonly TextBlock _txtValidationAttempt;
        private readonly Grid _bubbleTestPanel;
        private readonly Ellipse _testBubble;
        private readonly Ellipse _testBubbleRingBg;
        private readonly Ellipse _testBubbleRingFg;
        private readonly ScaleTransform _testBubbleScale;
        private readonly TextBlock _txtBubbleTestStatus;
        private readonly Border _errorPanel;
        private readonly TextBlock _txtErrorDetail;
        private readonly Border _verifyPanel;
        private readonly TextBlock _txtVerifyStatus;
        private readonly Button _btnVerifyAccuracy;
        private Action? _gestureUnsubscribe;

        private DispatcherTimer? _ringPulse;
        private int _verifyCountdownSecondsLeft, _verifyToken;
        private bool _completedOk;

        // Per-dot iris samples tagged with the head pose at that frame, and the session's poses.
        private readonly List<List<(double X, double Y, double Yaw, double Pitch, bool HasPose)>> _allSamples = new();
        private readonly List<(double Yaw, double Pitch)> _allPoseSamples = new();
        private readonly List<double> _sampledAt = new();             // when each sample of the current dot came (WebcamTracker.Seconds)
        private (double X, double Y)? _restedOn;                      // where the irises were on the dot before
        private readonly List<(int Dot, RememberedGaze.Taken Look)> _looks = new();   // the same dots for the remembering gaze dot
        private (double Yaw, double Pitch)? _lastPose;
        private bool _collecting, _cancelled, _ringIsFull, _subscribed, _saved;
        internal int ActiveDotIndex { get; private set; } = -1;
        internal (string Label, Point Screen)[] Positions { get; private set; } = Array.Empty<(string, Point)>();
        private readonly TaskCompletionSource<bool> _introDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private WebcamCalibrationData? _before, _candidate;
        private (PixelRect Bounds, double Scaling)? _targetMonitor;

        /// <summary>True while a calibration window is on screen (the 6-blink gesture checks it).</summary>
        public static bool IsShowing { get; private set; }

        /// <summary>The user asked to redo (verify panel, or Yes on the inaccurate-fit prompt);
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

            _dotCanvas = this.FindControl<Canvas>("DotCanvas")!;
            _dot = this.FindControl<Ellipse>("Dot")!;
            _dotRingBg = this.FindControl<Ellipse>("DotRingBg")!;
            _dotRingFg = this.FindControl<Ellipse>("DotRingFg")!;
            _shortcutHintBanner = this.FindControl<Border>("ShortcutHintBanner")!;
            _statusPanel = this.FindControl<StackPanel>("StatusPanel")!;
            _txtTitle = this.FindControl<TextBlock>("TxtTitle")!;
            _txtStatus = this.FindControl<TextBlock>("TxtStatus")!;
            _txtProgress = this.FindControl<TextBlock>("TxtProgress")!;
            _introPanel = this.FindControl<Border>("IntroPanel")!;
            _validationPanel = this.FindControl<Grid>("ValidationPanel")!;
            _txtValidationCue = this.FindControl<IconGlyph>("TxtValidationCue")!;
            _txtValidationPrompt = this.FindControl<TextBlock>("TxtValidationPrompt")!;
            _txtValidationDetail = this.FindControl<TextBlock>("TxtValidationDetail")!;
            _txtValidationAttempt = this.FindControl<TextBlock>("TxtValidationAttempt")!;
            _bubbleTestPanel = this.FindControl<Grid>("BubbleTestPanel")!;
            _testBubble = this.FindControl<Ellipse>("TestBubble")!;
            _testBubbleRingBg = this.FindControl<Ellipse>("TestBubbleRingBg")!;
            _testBubbleRingFg = this.FindControl<Ellipse>("TestBubbleRingFg")!;
            _testBubbleScale = (ScaleTransform)_testBubble.RenderTransform!;
            _txtBubbleTestStatus = this.FindControl<TextBlock>("TxtBubbleTestStatus")!;
            _errorPanel = this.FindControl<Border>("ErrorPanel")!;
            _txtErrorDetail = this.FindControl<TextBlock>("TxtErrorDetail")!;
            _verifyPanel = this.FindControl<Border>("VerifyPanel")!;
            _txtVerifyStatus = this.FindControl<TextBlock>("TxtVerifyStatus")!;
            _btnVerifyAccuracy = this.FindControl<Button>("BtnVerifyAccuracy")!;

            // FindControl is constrained to Control, so the named ScaleTransform is reached through
            // its owner's RenderTransform (authored in this file, so Single() is deterministic).
            _dotRingScale = ((TransformGroup)_dotRingFg.RenderTransform!).Children
                .OfType<ScaleTransform>().Single();

            this.FindControl<Button>("BtnCalibrationHelp")!.Click += (_, _) => BtnCalibrationHelp_Click();
            this.FindControl<Button>("BtnIntroContinue")!.Click += (_, _) => _introDone.TrySetResult(true);
            this.FindControl<Button>("BtnErrorClose")!.Click += (_, _) => Close(_completedOk);
            _btnVerifyAccuracy.Click += (_, _) => BtnVerifyAccuracy_Click();
            this.FindControl<Button>("BtnVerifyBubbleTest")!.Click += (_, _) => BtnVerifyBubbleTest_Click();
            this.FindControl<Button>("BtnVerifyRecalibrate")!.Click += (_, _) => BtnVerifyRecalibrate_Click();
            this.FindControl<Button>("BtnVerifyDone")!.Click += (_, _) => BtnVerifyDone_Click();
            KeyDown += Window_KeyDown;
            Opened += Window_Opened;
            Loaded += Window_Loaded;
            Active.Add(this);
            Closed += (_, _) => Active.Remove(this);
            Closed += Window_Closed;

            IsShowing = true;
        }

        // ─────────────────────────────────────────────────────────────────────
        //  Window lifecycle
        // ─────────────────────────────────────────────────────────────────────

        private void Window_Opened(object? sender, EventArgs e)
        {
            // On Linux XWayland/KWin, a borderless dialog can be repositioned or shrunk on map.
            // Re-assert the target monitor's DIP size and pixel origin once mapped, while leaving
            // tests that set explicit Width/Height untouched.
            if (_targetMonitor is { } target)
            {
                double dipW = target.Bounds.Width / target.Scaling;
                double dipH = target.Bounds.Height / target.Scaling;
                if (Position != target.Bounds.Position || ClientSize.Width < dipW - 2 || ClientSize.Height < dipH - 2)
                    ApplyMonitorBounds(this, target.Bounds, target.Scaling);
                return;
            }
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
            _before = Tracker.Calibration;
            Tracker.OnRawIris += OnRawIris;
            Tracker.OnHeadPose += OnHeadPose;
            // Auto-close if tracking ends mid-flow (panic, consent revoked, camera gone).
            Tracker.StateChanged += OnTrackerStateChanged;
            _subscribed = true;

            // Intro first; the dot grid and the blink hint banner wait for Continue (ESC cancels).
            _dotCanvas.IsVisible = false;
            _statusPanel.IsVisible = false;
            _introPanel.IsVisible = true;
            _shortcutHintBanner.IsVisible = true;

            if (!await _introDone.Task || _cancelled) return;

            _introPanel.IsVisible = false;
            _shortcutHintBanner.IsVisible = false;
            _dotCanvas.IsVisible = true;
            _statusPanel.IsVisible = true;
            try { await RunSequenceAsync(); }
            catch (Exception ex)
            {
                Log.Warning(ex, "WebcamCalibrationWindow: calibration sequence threw");
                ShowError("Calibration failed unexpectedly. See logs/app.log for details.");
            }
        }

        private void Window_Closed(object? sender, EventArgs e)
        {
            IsShowing = false;
            _cancelled = true;
            _gestureUnsubscribe?.Invoke();
            _gestureUnsubscribe = null;
            _collecting = false;
            _introDone.TrySetResult(false);
            StopRingPulse();
            StopVerifyCountdown();
            // WPF Window_Closed (:179-187): Esc closes without the button handlers, so both cursor keys are released here.
            Overlays.GazeDebugCursor.Hide(Overlays.GazeDebugCursor.VerifyKey);
            Overlays.GazeDebugCursor.Hide(Overlays.GazeDebugCursor.BubbleTestKey);
            // At once, not on the bubble loop's next tick: nothing may steer the cursor after a panic.
            if (_bubbleTestRunning) { Tracker.OnGazeMove -= OnBubbleTestGaze; Tracker.ClearGazeAttractor(); }
            if (!_subscribed) return;
            Tracker.OnRawIris -= OnRawIris;
            Tracker.OnHeadPose -= OnHeadPose;
            Tracker.StateChanged -= OnTrackerStateChanged;
            // Nothing partial survives a cancel - but only undo our own candidate: a revoke (or any
            // other change) made while the window was open stands.
            if (!_saved && ReferenceEquals(Tracker.Calibration, _candidate)) Tracker.SetCalibrationLive(_before);
            Tracker.Remembered.Collecting = false;
            Tracker.RememberOn(Tracker.Calibration?.MonitorBounds);
        }

        /// <summary>The monitor this window covers (WPF Screen.FromHandle), with the window's own size: every dot
        /// and bubble place is in this space.</summary>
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
            if (Tracker.IsRunning) return;
            _cancelled = true;
            Close(false);
        }

        private void Window_KeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            _cancelled = true;
            _collecting = false;
            Close(false);
        }

        internal void OnRawIris(double dx, double dy)
        {
            if (!_collecting || ActiveDotIndex < 0 || ActiveDotIndex >= _allSamples.Count) return;
            var pose = _lastPose;
            var list = _allSamples[ActiveDotIndex];
            list.Add((dx, dy, pose?.Yaw ?? 0, pose?.Pitch ?? 0, pose.HasValue));
            _sampledAt.Add(WebcamTracker.Seconds);
            UpdateProgressRing(Math.Min(1.0, list.Count / (double)RingFullSampleTarget));
            if (!_ringIsFull && list.Count >= RingFullSampleTarget) RingFull();
        }

        internal void OnHeadPose(double yaw, double pitch)
        {
            _lastPose = (yaw, pitch);
            if (_collecting) _allPoseSamples.Add((yaw, pitch));
        }

        private void RingFull()
        {
            _ringIsFull = true;
            StartRingPulse();
            WebcamQuickRecalWindow.Play("bubbles/Pop.mp3", 0.35f);   // CalibrationSoundService.RingFull
        }

        private void BtnCalibrationHelp_Click()
        {
            // topmost: true so the popup layers above this full-screen calibration window. The clip
            // cannot play on this head, so the popup takes its fail-soft text branch.
            HelpVideoWindow.Show(Services.HelpContentService.GetContent("WebcamCalibration"), this, topmost: true);
        }

        private async Task RunSequenceAsync()
        {
            var positions = WebcamCalibrationFit.BuildGrid(Bounds.Width, Bounds.Height)
                .Select(p => (p.Label, Screen: new Point(p.Screen.X, p.Screen.Y))).ToArray();
            Positions = positions;
            foreach (var _ in positions) _allSamples.Add(new());
            Tracker.RememberOn(Here());
            Tracker.Remembered.Collecting = true;

            for (int i = 0; i < positions.Length; i++)
            {
                if (_cancelled) return;
                MoveDotTo(positions[i].Screen);
                _txtProgress.Text = $"Point {i + 1} / {positions.Length}  ({positions[i].Label})";

                bool succeeded = false;
                for (int attempt = 1; attempt <= MaxAttemptsPerPoint && !succeeded; attempt++)
                {
                    if (_cancelled) return;
                    StopRingPulse();
                    ResetProgressRing();
                    _allSamples[i].Clear();
                    _sampledAt.Clear();
                    _ringIsFull = false;
                    ActiveDotIndex = i;

                    _txtStatus.Text = attempt == 1
                        ? "Look at the pink dot…"
                        : "Missed that one — let's try again. Look at the pink dot…";
                    await Delay(attempt == 1 && i > 0 ? ReadyMs : LongReadyMs);
                    if (_cancelled) return;

                    _txtStatus.Text = "Hold steady — sampling…";
                    WebcamQuickRecalWindow.Play("lvup.mp3", 0.25f);   // CalibrationSoundService.DotSampleStart
                    double from = WebcamTracker.Seconds;
                    _collecting = true;
                    await Delay(SampleMs);
                    // Slow camera (#909): stretch the window until the count is met, up to the ceiling. Eyes that came
                    // late to this dot get a little longer, until as many samples show them at rest on it.
                    var seen = _allSamples[i];
                    long stretchFrom = Time.GetTimestamp(), enoughFrom = 0;
                    while (!_cancelled)
                    {
                        if (seen.Count < MinSamplesPerPoint)
                        {
                            if (Time.GetElapsedTime(stretchFrom).TotalMilliseconds >= SampleCeilingMs - SampleMs) break;
                        }
                        else
                        {
                            if (enoughFrom == 0) enoughFrom = Time.GetTimestamp();
                            if (seen.Count - WebcamCalibrationFit.RestFrom(seen, _restedOn) >= MinSamplesPerPoint
                                || Time.GetElapsedTime(enoughFrom).TotalMilliseconds >= LateMs) break;
                        }
                        await Delay(SampleSliceMs);
                    }
                    _collecting = false;
                    if (_cancelled) return;

                    if (seen.Count >= MinSamplesPerPoint)
                    {
                        succeeded = true;
                        var dot = positions[i].Screen;
                        int rest = WebcamCalibrationFit.RestFrom(seen, _restedOn);
                        // Eyes that seem to be on the dot before even now: its picture is hardly another one, or they never
                        // came. The newest samples count; when they do not fit the other dots, the fit drops this one.
                        double landed = rest == 0 ? from + LandedS : _sampledAt[rest < seen.Count ? rest : seen.Count - MinSamplesPerPoint];
                        if (seen.Count - rest >= MinSamplesPerPoint) seen.RemoveRange(0, rest);
                        _restedOn = WebcamCalibrationFit.RestOf(seen);
                        if (Tracker.Remembered.Take(landed, WebcamTracker.Seconds, _ => (dot.X, dot.Y)) is { } look) _looks.Add((i, look));
                        UpdateProgressRing(1.0);   // an accepted dot always shows a full ring
                        if (!_ringIsFull) RingFull();
                    }
                }
                ActiveDotIndex = -1;

                if (!succeeded)
                {
                    ShowError(
                        $"Couldn't sample point {i + 1} ({positions[i].Label}) after " +
                        $"{MaxAttemptsPerPoint} tries. " +
                        $"Got {_allSamples[i].Count} samples (need at least {MinSamplesPerPoint}). " +
                        "Make sure you're well-lit, facing the camera, and your face fits in frame.");
                    return;
                }
                StopRingPulse();
            }
            if (_cancelled) return;
            WebcamQuickRecalWindow.Play("chime2.mp3", 0.5f);   // CalibrationSoundService.AllDotsCollected
            await FinalizeCalibrationAsync(positions);
        }

        private async Task FinalizeCalibrationAsync((string Label, Point Screen)[] positions)
        {
            var fit = WebcamCalibrationFit.Fit(_allSamples, _allPoseSamples,
                positions.Select(p => new OpenCvSharp.Point2d(p.Screen.X, p.Screen.Y)).ToArray(), Bounds.Width, Bounds.Height);
            if (fit.Data is not { } data)
            {
                ShowError("Couldn't fit calibration from your samples. The points may have been too similar — try again and make sure to look directly at each dot.");
                return;
            }
            if (fit.TooInaccurate)
            {
                Log.Warning("WebcamCalibration: fit residual too high — rms_x={Rx:F0}, rms_y={Ry:F0} DIPs; prompting redo", fit.RmsX, fit.RmsY);
                // WPF WebcamCalibrationWindow.xaml.cs:389-397: a Yes/No MessageBox.
                bool redo = await Dialogs.MessageDialog.AskYesNoAsync(this, InaccurateTitle, InaccurateText, Dialogs.MessageIcon.Warning);   // :392 YesNo + Warning
                if (_cancelled) return;
                if (redo) { WantsRecalibrate = true; Close(false); return; }
                Log.Information("WebcamCalibration: user kept low-quality calibration despite high residual");
            }

            data.MonitorBounds = Here();   // the monitor calibration ran on, for calibrated-screen placement

            _candidate = data;
            Tracker.SetCalibrationLive(data);   // in memory only until the gesture checks finish
            await RunValidationPhaseAsync();
            if (_cancelled) return;

            if (!Tracker.ApplyCalibration(data))
            {
                _validationPanel.IsVisible = false;
                ShowError("Couldn't save the calibration. See logs/app.log for details.");
                return;
            }
            _saved = true;
            Tracker.Remembered.Calibrated(_looks.Where(l => !fit.Dropped.Contains(l.Dot)).Select(l => l.Look).ToList());
            App.Notifications.Dismiss(LegacyNoticeKey); // WPF WebcamCalibrationWindow.xaml.cs:445-447
            CoreSettings.Current.WebcamCalibrated = true;
            CoreSettings.Current.WebcamCalibrationMode = "SixteenPoint";
            CoreSettings.Save();
            WebcamQuickRecalWindow.Play("result.mp3", 0.6f);   // CalibrationSoundService.CalibrationVerified
            ShowVerifyPanel();
        }

        private async Task RunValidationPhaseAsync()
        {
            _dotCanvas.IsVisible = false;
            _validationPanel.IsVisible = true;
            _txtTitle.Text = "Verifying calibration";
            _txtStatus.Text = "Follow the prompts to confirm the system can read your blinks and mouth.";
            _txtProgress.Text = "";
            _txtValidationCue.IsVisible = false;
            _txtValidationPrompt.Text = "Get ready…";
            _txtValidationDetail.Text = "A couple of quick gesture checks and you're done.";
            _txtValidationAttempt.Text = "";
            await Delay(GetReadyMs);
            if (_cancelled) return;

            await RunGestureCheckAsync(IconKind.Eye, "Blink a couple of times", 2, h => Tracker.OnBlink += h, h => Tracker.OnBlink -= h);
            if (_cancelled) return;
            await RunGestureCheckAsync(IconKind.EmojiSurprise, "Open your mouth wide", 1, h => Tracker.OnMouthOpen += h, h => Tracker.OnMouthOpen -= h);
            if (_cancelled) return;
            _txtValidationDetail.Text = "Good — close, and once more in a moment…";
            await Delay(CloseMouthMs);
            if (_cancelled) return;
            await RunGestureCheckAsync(IconKind.EmojiSurprise, "Open your mouth wide again", 1, h => Tracker.OnMouthOpen += h, h => Tracker.OnMouthOpen -= h);
        }

        /// <summary>WPF RunGestureCheckAsync + WaitFor*Async: up to 5 s for <paramref name="needed"/>
        /// events, then advance either way. A null subscribe (no detector) just times out.</summary>
        private async Task RunGestureCheckAsync(IconKind cue, string prompt, int needed, Action<Action>? add, Action<Action>? remove)
        {
            const int TimeoutMs = 5000;
            _txtValidationCue.Kind = cue;
            _txtValidationCue.IsVisible = true;
            _txtValidationPrompt.Text = prompt;
            _txtValidationDetail.Text = $"Detected: 0 / {needed}";
            _txtValidationAttempt.Text = "";

            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int count = 0;
            void Handler()
            {
                if (_cancelled) return;
                count++;
                _txtValidationDetail.Text = $"Detected: {count} / {needed}";
                if (count >= needed) tcs.TrySetResult(true);
            }
            add?.Invoke(Handler);
            _gestureUnsubscribe = () => remove?.Invoke(Handler);
            bool got;
            try { got = await Task.WhenAny(tcs.Task, Delay(TimeoutMs)) == tcs.Task; }
            finally { remove?.Invoke(Handler); _gestureUnsubscribe = null; }
            if (_cancelled) return;

            if (got)
            {
                WebcamQuickRecalWindow.Play("chime1.mp3", 0.45f);   // CalibrationSoundService.ValidationStepPass
                var prevCue = _txtValidationCue.Kind;
                var prevColor = _txtValidationCue.Foreground;
                _txtValidationCue.Kind = IconKind.Checkmark;
                _txtValidationCue.Foreground = new SolidColorBrush(Color.FromRgb(0x80, 0xE0, 0x80));
                _txtValidationDetail.Text = "Detected.";
                await Delay(DetectedMs);
                _txtValidationCue.Kind = prevCue;
                _txtValidationCue.Foreground = prevColor;
            }
            else
            {
                _txtValidationDetail.Text = "No worries — moving on.";
                await Delay(700);
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        //  Verify panel
        // ─────────────────────────────────────────────────────────────────────

        internal const string LegacyNoticeKey = "recalibrate-multimonitor";

        internal const string InaccurateTitle = "Calibration inaccurate";
        internal const string InaccurateText =
            "This calibration came out very inaccurate — the dots didn't line up, so eye tracking would be unreliable.\n\n" +
            "For a better result: good, even lighting; avoid glare on glasses (or try without them); keep your head still and look right at each dot.\n\n" +
            "Try the calibration again?";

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

        /// <summary>Span the full target monitor in DIPs before Show so KWin/X11 and Windows both map full-screen.</summary>
        internal static bool ApplyMonitorBounds(Window window, PixelRect bounds, double scaling)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return false;
            double scale = scaling > 0 ? scaling : 1.0;
            if (window is WebcamCalibrationWindow cal) cal._targetMonitor = (bounds, scale);
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.WindowState = WindowState.Normal;
            window.Position = bounds.Position;
            window.Width = bounds.Width / scale;
            window.Height = bounds.Height / scale;
            return true;
        }

        /// <summary>WPF BtnVerifyAccuracy_Click (:513-546): the live cursor for 15 s (re-click restarts the countdown), on
        /// the window's clock.</summary>
        private async void BtnVerifyAccuracy_Click()
        {
            int token = ++_verifyToken;
            Overlays.GazeDebugCursor.Show(Overlays.GazeDebugCursor.VerifyKey);
            _verifyCountdownSecondsLeft = 15;
            UpdateVerifyCountdownUi();
            _btnVerifyAccuracy.IsEnabled = false;
            while (true)
            {
                await Delay(1000);
                if (token != _verifyToken) return;
                if (--_verifyCountdownSecondsLeft <= 0) { StopVerifyCountdown(); return; }
                UpdateVerifyCountdownUi();
            }
        }

        private void UpdateVerifyCountdownUi() =>
            _txtVerifyStatus.Text = $"Move your eyes around — the pink dot should track them. {_verifyCountdownSecondsLeft}s left.";

        private void StopVerifyCountdown()
        {
            _verifyToken++;
            Overlays.GazeDebugCursor.Hide(Overlays.GazeDebugCursor.VerifyKey);
            _btnVerifyAccuracy.IsEnabled = true;
            _txtVerifyStatus.Text = "Click Verify to preview accuracy with a live gaze cursor, or close when ready.";
        }

        // ─────────────────────────────────────────────────────────────────────
        //  Bubble accuracy test (optional, launched from the verify panel)
        // ─────────────────────────────────────────────────────────────────────
        //  WPF RunBubbleTestAsync: four bubbles, one at a time; holding the live cursor near one for
        //  ~0.7 s pops it. The dwell samples are ground truth, so the residuals feed a per-axis offset +
        //  scale correction applied (and saved) as the calibration's GazeTrim. Rules: Core BubbleAccuracyTest.

        private bool _bubbleTestRunning;
        private Point? _bubbleGaze;
        private long _bubbleGazeAt;

        private async void BtnVerifyBubbleTest_Click()
        {
            if (_bubbleTestRunning) return;
            _bubbleTestRunning = true;
            StopVerifyCountdown();
            _verifyPanel.IsVisible = false;
            _shortcutHintBanner.IsVisible = false;
            _bubbleTestPanel.IsVisible = true;
            Overlays.GazeDebugCursor.Show(Overlays.GazeDebugCursor.BubbleTestKey);   // WPF :831
            Tracker.OnGazeMove += OnBubbleTestGaze;

            string summary;
            try { summary = await RunBubbleTestAsync(); }
            catch (Exception ex)
            {
                Log.Warning(ex, "WebcamCalibrationWindow: bubble test threw");
                summary = "Bubble test hit an error — see logs/app.log.";
            }
            finally
            {
                Tracker.OnGazeMove -= OnBubbleTestGaze;
                Tracker.ClearGazeAttractor();
                Overlays.GazeDebugCursor.Hide(Overlays.GazeDebugCursor.BubbleTestKey);   // WPF :848
                _bubbleTestPanel.IsVisible = false;
                _bubbleTestRunning = false;
            }

            if (_cancelled) return;
            _verifyPanel.IsVisible = true;
            _shortcutHintBanner.IsVisible = true;
            _txtVerifyStatus.Text = summary;
        }

        /// <summary>A bubble of the test ends, popped or not: the eyes are on it. The remembering gaze dot learns that, and
        /// from a bubble no dot came near it learns that it has gone wrong. True when the points measured on it are that
        /// dot's own: those say nothing about the calibrated way, whose trim they would bend.</summary>
        private static bool RememberBubble(Point center)
        {
            bool its = Tracker.Remembered.Trusted;
            double now = WebcamTracker.Seconds;
            Tracker.RememberLook(now - RestS, now, _ => (center.X, center.Y), asked: true);
            return its;
        }

        internal void OnBubbleTestGaze(Point p)
        {
            _bubbleGaze = p;
            _bubbleGazeAt = Time.GetTimestamp();
        }

        private async Task<string> RunBubbleTestAsync()
        {
            var spots = BubbleAccuracyTest.ProbeSpots(Bounds.Width, Bounds.Height, _testBubbleRingBg.Height / 2.0);
            int popped = 0;
            var errors = new List<double>();
            var samples = new List<((double X, double Y) Target, (double X, double Y) Measured)>();

            for (int i = 0; i < spots.Length; i++)
            {
                if (_cancelled) return "";
                var center = new Point(spots[i].X, spots[i].Y);
                MoveBubbleTo(center);
                UpdateRing(_testBubbleRingFg, 0);
                _testBubble.Opacity = 1.0;
                _testBubbleScale.ScaleX = _testBubbleScale.ScaleY = 1.0;
                _txtBubbleTestStatus.Text = $"Bubble {i + 1} / {spots.Length} — pop it with your eyes.";
                // The attractor is circular: it gets the smaller X radius; the dwell ellipse is ours.
                Tracker.SetGazeAttractor(center.X, center.Y, BubbleAccuracyTest.PopRadiusX);

                var dwell = new BubbleAccuracyTest.Dwell(center.X, center.Y);
                long started = Time.GetTimestamp();
                while (true)
                {
                    await Delay(BubbleAccuracyTest.TickMs);
                    if (_cancelled) return "";
                    double elapsed = Time.GetElapsedTime(started).TotalMilliseconds;
                    if (elapsed > BubbleAccuracyTest.TimeoutMs) break;

                    var gaze = _bubbleGaze;
                    bool fresh = gaze.HasValue && Time.GetElapsedTime(_bubbleGazeAt).TotalMilliseconds < BubbleAccuracyTest.FreshGazeMs;
                    // Residual math records the pre-lock point; the dwell decision uses the locked one.
                    var raw = fresh ? Tracker.LastPreLockGaze ?? gaze!.Value : default;
                    dwell.Tick((long)elapsed, fresh ? (gaze!.Value.X, gaze.Value.Y) : null, (raw.X, raw.Y));
                    UpdateRing(_testBubbleRingFg, dwell.Progress);
                    if (dwell.Popped) break;
                }
                Tracker.ClearGazeAttractor();

                if (dwell.Popped)
                {
                    popped++;
                    var med = dwell.PopSample;
                    errors.Add(Math.Sqrt(Math.Pow(med.X - center.X, 2) + Math.Pow(med.Y - center.Y, 2)));
                    if (!RememberBubble(center)) samples.Add(((center.X, center.Y), med));
                    WebcamQuickRecalWindow.Play("bubbles/Pop.mp3", 0.5f);   // CalibrationSoundService.BubblePop
                    await PlayBubblePopAsync();
                }
                else
                {
                    bool its = RememberBubble(center);
                    if (!its && dwell.NearMissSample() is { } near) samples.Add(((center.X, center.Y), near));
                    _txtBubbleTestStatus.Text = "Moving on…";
                    _testBubble.Opacity = 0.25;
                    await Delay(500);
                    if (_cancelled) return "";
                }
            }
            HideBubble();

            var fit = BubbleAccuracyTest.FitTrim(samples, Bounds.Width, Bounds.Height);
            if (fit is { Apply: true })
            {
                Tracker.ApplyGazeTrim(fit.X0, fit.X1, fit.Y0, fit.Y1, Bounds.Width / 2.0, Bounds.Height / 2.0, persist: true);
                Log.Information("WebcamCalibrationWindow: bubble-test recal x0={X0:F0} x1={X1:F3} y0={Y0:F0} y1={Y1:F3} from {N} bubbles (rms {B:F0}->{A:F0} DIPs)",
                    fit.X0, fit.X1, fit.Y0, fit.Y1, samples.Count, fit.RmsBefore, fit.RmsAfter);
            }
            return BubbleAccuracyTest.Summary(popped, spots.Length, errors, fit);
        }

        /// <summary>WPF PlayBubblePopAnimationAsync: scale 1 -> 1.7 (QuadraticEase out) and fade to 0 over
        /// 180 ms, hold to 320 ms, reset. Stepped on the window clock (no Animation on a Transform).</summary>
        private async Task PlayBubblePopAsync()
        {
            const int PopMs = 180, StepMs = 16;
            for (int t = StepMs; ; t += StepMs)
            {
                await Delay(StepMs);
                double k = Math.Min(1.0, t / (double)PopMs);
                _testBubbleScale.ScaleX = _testBubbleScale.ScaleY = 1.0 + 0.7 * (1 - (1 - k) * (1 - k));
                _testBubble.Opacity = Math.Clamp(1.0 - k, 0.0, 1.0);
                if (k >= 1.0) break;
            }
            await Delay(320 - PopMs);
            _testBubbleScale.ScaleX = _testBubbleScale.ScaleY = 1.0;
            _testBubble.Opacity = 1.0;
        }

        private void BtnVerifyRecalibrate_Click()
        {
            StopVerifyCountdown();
            WantsRecalibrate = true;
            Close(false);
        }

        private void BtnVerifyDone_Click()
        {
            StopVerifyCountdown();
            Close(true);
        }

        private void ShowVerifyPanel()
        {
            _validationPanel.IsVisible = false;
            _dotCanvas.IsVisible = false;
            _statusPanel.IsVisible = false;
            _verifyPanel.IsVisible = true;
            _shortcutHintBanner.IsVisible = true;
            _completedOk = true;
        }

        // ─────────────────────────────────────────────────────────────────────
        //  Bubble + dot placement
        // ─────────────────────────────────────────────────────────────────────

        private void MoveBubbleTo(Point p)
        {
            Canvas.SetLeft(_testBubble, p.X - _testBubble.Width / 2);
            Canvas.SetTop(_testBubble, p.Y - _testBubble.Height / 2);
            Canvas.SetLeft(_testBubbleRingBg, p.X - _testBubbleRingBg.Width / 2);
            Canvas.SetTop(_testBubbleRingBg, p.Y - _testBubbleRingBg.Height / 2);
            Canvas.SetLeft(_testBubbleRingFg, p.X - _testBubbleRingFg.Width / 2);
            Canvas.SetTop(_testBubbleRingFg, p.Y - _testBubbleRingFg.Height / 2);
            _testBubble.IsVisible = true;
            _testBubbleRingBg.IsVisible = true;
            _testBubbleRingFg.IsVisible = true;
        }

        private void HideBubble()
        {
            _testBubble.IsVisible = false;
            _testBubbleRingBg.IsVisible = false;
            _testBubbleRingFg.IsVisible = false;
        }

        private void MoveDotTo(Point screenPoint)
        {
            Canvas.SetLeft(_dot, screenPoint.X - _dot.Width / 2);
            Canvas.SetTop(_dot, screenPoint.Y - _dot.Height / 2);
            Canvas.SetLeft(_dotRingBg, screenPoint.X - _dotRingBg.Width / 2);
            Canvas.SetTop(_dotRingBg, screenPoint.Y - _dotRingBg.Height / 2);
            Canvas.SetLeft(_dotRingFg, screenPoint.X - _dotRingFg.Width / 2);
            Canvas.SetTop(_dotRingFg, screenPoint.Y - _dotRingFg.Height / 2);
        }

        // ─────────────────────────────────────────────────────────────────────
        //  Per-dot progress ring
        // ─────────────────────────────────────────────────────────────────────

        // Update the foreground ring's stroke-dash to display the given fraction of the perimeter
        // as filled (0..1). StrokeDashArray is expressed in *stroke-thickness multiples* on
        // Avalonia exactly as on WPF, so we divide the pixel perimeter by the stroke thickness to
        // get the right unit.
        private void UpdateProgressRing(double progress) => UpdateRing(_dotRingFg, progress);

        private static void UpdateRing(Ellipse ring, double progress)
        {
            progress = Math.Clamp(progress, 0.0, 1.0);
            // The bubble-test ring is an ELLIPSE (taller than wide, matching its target), so the
            // perimeter can't be 2*pi*r. Ramanujan's second approximation is exact when a == b —
            // the circular calibration dot ring keeps its previous numbers to the last decimal —
            // and errs by well under 1e-6 relative at our aspect ratio.
            double a = (ring.Width - ring.StrokeThickness) / 2.0;
            double b = (ring.Height - ring.StrokeThickness) / 2.0;
            double t = (a - b) * (a - b) / Math.Max(1e-9, (a + b) * (a + b));
            double perimeter = Math.PI * (a + b)
                * (1.0 + 3.0 * t / (10.0 + Math.Sqrt(Math.Max(0.0, 4.0 - 3.0 * t))));
            double units = perimeter / ring.StrokeThickness;
            double visible = progress * units;
            double gap = Math.Max(0.001, units - visible);
            ring.StrokeDashArray = new AvaloniaList<double> { visible, gap };
        }

        private void ResetProgressRing()
        {
            _dotRingFg.StrokeDashArray = new AvaloniaList<double> { 0.0, 10000.0 };
            _dotRingScale.ScaleX = 1.0;
            _dotRingScale.ScaleY = 1.0;
            _dotRingFg.Opacity = 1.0;
        }

        // WPF ran a Storyboard on DotRingScale: a 420ms SineEase DoubleAnimation 1.0 -> 1.18 with
        // RepeatBehavior.Forever + AutoReverse. Avalonia's Animation cannot drive a Transform -
        // TransformAnimator casts its target to Visual and throws InvalidCastException (found by
        // rendering, not by reading) - and the TransformOperations alternative would mean rewriting
        // the ring's TransformGroup in XAML. A timer driving the same sinusoid is the smaller and
        // exactly equivalent change: SineEase-in-out over 420ms plus auto-reverse IS one full
        // cosine period of 840ms between 1.0 and 1.18.
        private const double RingPulsePeriodMs = 840.0;
        private const double RingPulseAmplitude = 0.18;

        private void StartRingPulse()
        {
            StopRingPulse();
            long start = Environment.TickCount64;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            timer.Tick += (_, _) =>
            {
                double phase = ((Environment.TickCount64 - start) % (long)RingPulsePeriodMs) / RingPulsePeriodMs;
                double scale = 1.0 + RingPulseAmplitude * (1.0 - Math.Cos(phase * 2.0 * Math.PI)) / 2.0;
                _dotRingScale.ScaleX = scale;
                _dotRingScale.ScaleY = scale;
            };
            timer.Start();
            _ringPulse = timer;
        }

        private void StopRingPulse()
        {
            _ringPulse?.Stop();
            _ringPulse = null;
            _dotRingScale.ScaleX = 1.0;
            _dotRingScale.ScaleY = 1.0;
        }

        private void ShowError(string detail)
        {
            StopRingPulse();
            _dotCanvas.IsVisible = false;
            _introPanel.IsVisible = false;
            _txtErrorDetail.Text = detail;
            _errorPanel.IsVisible = true;
        }
    }
}
