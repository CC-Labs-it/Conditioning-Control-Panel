using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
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
        private readonly Button _btnIntroContinue, _btnErrorClose, _btnVerifyDone;
        private readonly TaskCompletionSource<bool> _introDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _cancelled, _completedOk, _subscribed;

        internal sealed class TargetMonitorState
        {
            public PixelRect Bounds;
            public double ScreenScaling;
            public string DeviceName = "";
            public bool Hooked;
            public bool Reconciling;
        }
        private static readonly ConditionalWeakTable<Window, TargetMonitorState> TargetMonitors = new();

        /// <summary>Native fullscreen monitor setup seam (X11 returns true, Win32 and headless return false).</summary>
        internal static Func<Window, PixelRect, bool> PrepareNativeFullscreen = X11Overlay.PrepareFullscreenMonitorWindow;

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
            _btnIntroContinue = this.FindControl<Button>("BtnIntroContinue")!;
            _btnErrorClose = this.FindControl<Button>("BtnErrorClose")!;
            _btnVerifyDone = this.FindControl<Button>("BtnVerifyDone")!;
            this.FindControl<Grid>("Root")!.Children.Insert(0, Stage);

            // topmost: true so the popup layers above this full-screen calibration window.
            this.FindControl<Button>("BtnCalibrationHelp")!.Click += (_, _) =>
                HelpVideoWindow.Show(HelpContentService.GetContent("WebcamCalibration"), this, topmost: true);
            _btnIntroContinue.Click += (_, _) => _introDone.TrySetResult(true);
            _btnErrorClose.Click += (_, _) => Close(_completedOk);
            this.FindControl<Button>("BtnVerifyRecalibrate")!.Click += (_, _) => { WantsRecalibrate = true; Close(false); };
            _btnVerifyDone.Click += (_, _) => Close(true);
            // Tunnel Escape so focused buttons on Linux/Windows never swallow cancellation.
            AddHandler(KeyDownEvent, Window_KeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
            AddHandler(PointerMovedEvent, (_, e) => Stage.MouseAt(e.GetPosition(this)), RoutingStrategies.Tunnel, handledEventsToo: true);
            Opened += Window_Opened;
            Loaded += Window_Loaded;
            Active.Add(this);
            Closed += Window_Closed;

            IsShowing = true;
        }

        private void Window_KeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            if (!_completedOk) _cancelled = true;
            Close(_completedOk);
        }

        private void Window_Opened(object? sender, EventArgs e)
        {
            // On Linux XWayland/KWin, a borderless window can map with DesktopScaling == 1.0 even when
            // Screen.Scaling > 1.0, or get repositioned/shrunk on map. Reconcile against live scaling,
            // move/resize via X11, and enter FullScreen while leaving tests with explicit Width/Height untouched.
            if (TargetMonitors.TryGetValue(this, out _))
            {
                ReconcileMonitorBounds(this, enterFullScreen: true);
                var expectedW = Width;
                var expectedH = Height;
                Dispatcher.UIThread.Post(() =>
                {
                    if (IsVisible && !_cancelled
                        && (X11Overlay.BackendOf(TryGetPlatformHandle()) == OverlayBackend.X11
                            || (Math.Abs(Width - expectedW) <= 1 && Math.Abs(Height - expectedH) <= 1)))
                        ReconcileMonitorBounds(this, enterFullScreen: true);
                }, DispatcherPriority.Loaded);
            }
            else if (double.IsNaN(Width) || double.IsNaN(Height))
            {
                PlaceOnCalibratedScreen(this, Owner as Window);
                ReconcileMonitorBounds(this, enterFullScreen: true);
            }
            Activate();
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
            FocusForKeyboard(_btnIntroContinue);
            if (!await _introDone.Task || _cancelled) return;
            _introPanel.IsVisible = _shortcutHintBanner.IsVisible = false;
            // Reclaim focus from the now-hidden Continue button so Escape stays live on Linux.
            FocusForKeyboard(this);
            try { await RunSequenceAsync(); }
            catch (Exception ex)
            {
                Log.Warning(ex, "WebcamCalibrationWindow: calibration sequence threw");
                ShowError("Calibration failed unexpectedly. See logs/app.log for details.");
            }
        }

        private void FocusForKeyboard(InputElement target)
        {
            target.Focus();
            Dispatcher.UIThread.Post(() =>
            {
                if (IsVisible && !_cancelled && target.IsEffectivelyVisible) target.Focus();
            }, DispatcherPriority.Input);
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

        internal (double Width, double Height) ResolveCanvasSize() =>
            ResolveCanvasSize(this, Bounds.Size, ClientSize);

        internal static (double Width, double Height) ResolveCanvasSize(Window window, Size bounds, Size clientSize)
        {
            const double minSpan = WebcamCalibrationFit.EdgeMargin * 2 + 1;
            if (bounds.Width >= minSpan && bounds.Height >= minSpan) return (bounds.Width, bounds.Height);
            if (clientSize.Width >= minSpan && clientSize.Height >= minSpan) return (clientSize.Width, clientSize.Height);
            if (TargetMonitors.TryGetValue(window, out var target) && target.Bounds.Width > 0 && target.Bounds.Height > 0)
            {
                double scale = EffectiveWindowScale(window, target.ScreenScaling);
                return (target.Bounds.Width / scale, target.Bounds.Height / scale);
            }
            return (Math.Max(bounds.Width, clientSize.Width), Math.Max(bounds.Height, clientSize.Height));
        }

        /// <summary>The monitor this window covers (WPF Screen.FromHandle), with the window's own size: every bubble
        /// is placed in this space.</summary>
        private MonitorBoundsRecord Here()
        {
            var (w, h) = ResolveCanvasSize();
            double dpiScale = EffectiveWindowScale(this);
            var here = new MonitorBoundsRecord
            {
                Width = (int)Math.Round(w),
                Height = (int)Math.Round(h),
                DpiScale = dpiScale,
            };
            PixelPoint liveOrigin = X11Overlay.TryGetRootOrigin(this, out var rootOrigin) ? rootOrigin : Position;
            TargetMonitors.TryGetValue(this, out var targetState);
            var screens = Features.ScreenList.Enumerate(this);
            if (ResolveMonitorIdentity(screens, Screens.ScreenFromWindow(this), liveOrigin, w, h, dpiScale,
                targetState, CoreSettings.Current.WebcamCalibrationScreen) is { } mon)
            {
                here.DeviceName = mon.DeviceName;
                here.X = mon.X;
                here.Y = mon.Y;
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
            if (TargetMonitors.TryGetValue(this, out _)) ReconcileMonitorBounds(this, enterFullScreen: true);
            var (gridW, gridH) = ResolveCanvasSize();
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
                used.Select(i => new OpenCvSharp.Point2d(Stage.Places[i].X, Stage.Places[i].Y)).ToArray(), gridW, gridH);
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
            FocusForKeyboard(_btnVerifyDone);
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
                final = await dlg.ShowFullscreenDialogSafe<bool?>(owner);
                if (!dlg.WantsRecalibrate) break;
            }
            return final;
        }

        /// <summary>WPF: calibration, Quick Recal and tracker test all use the user's monitor choice.</summary>
        internal static void PlaceOnCalibratedScreen(Window window) => PlaceOnCalibratedScreen(window, null);

        internal static void PlaceOnCalibratedScreen(Window window, Window? owner)
        {
            var screens = Features.ScreenList.Enumerate(window);
            if (screens.Count == 0 && owner != null) screens = Features.ScreenList.Enumerate(owner);
            var screen = Platform.WebcamScreens.Resolve(screens, CoreSettings.Current.WebcamCalibrationScreen)
                ?? (owner != null ? owner.Screens.ScreenFromWindow(owner) : null)
                ?? window.Screens.Primary
                ?? owner?.Screens.Primary
                ?? screens.FirstOrDefault();
            if (screen != null && ApplyMonitorBounds(window, screen.Bounds, screen.Scaling, Platform.WebcamScreens.Name(screen))) return;
            Platform.WebcamScreens.Place(window);
        }

        /// <summary>Span the full target monitor in DIPs before Show so KWin/X11 and Windows both map full-screen.</summary>
        internal static bool ApplyMonitorBounds(Window window, PixelRect bounds, double scaling, string? deviceName = null)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return false;
            double screenScale = scaling > 0 ? scaling : 1.0;
            var state = TargetMonitors.GetOrCreateValue(window);
            state.Bounds = bounds;
            state.ScreenScaling = screenScale;
            state.DeviceName = string.IsNullOrEmpty(deviceName) ? $"{bounds.X},{bounds.Y}" : deviceName;
            if (!state.Hooked)
            {
                state.Hooked = true;
                window.ScalingChanged += (_, _) =>
                {
                    if (window.IsVisible) ReconcileMonitorBounds(window, enterFullScreen: false);
                };
            }
            // Pre-map: size with target screen scaling (Windows mixed-DPI and native X11).
            // Once mapped, ReconcileMonitorBounds switches to the window's actual DesktopScaling
            // (needed on XWayland where DesktopScaling can be 1.0 while Screen.Scaling > 1.0).
            double scale = window.IsVisible ? EffectiveWindowScale(window, screenScale) : screenScale;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.WindowState = WindowState.Normal;
            window.Position = bounds.Position;
            window.Width = bounds.Width / scale;
            window.Height = bounds.Height / scale;
            if (window.IsVisible) X11Overlay.MoveResize(window, bounds);
            return true;
        }

        internal static double EffectiveWindowScale(Window window, double fallbackScale = 1.0)
        {
            if (window.RenderScaling is > 0.25 and < 8.0) return window.RenderScaling;
            if (window.DesktopScaling is > 0.25 and < 8.0) return window.DesktopScaling;
            return fallbackScale is > 0.25 and < 8.0 ? fallbackScale : 1.0;
        }

        internal static void ReconcileMonitorBounds(Window window, bool enterFullScreen)
        {
            if (!TargetMonitors.TryGetValue(window, out var state) || state.Reconciling) return;
            if (state.Bounds.Width <= 0 || state.Bounds.Height <= 0) return;
            state.Reconciling = true;
            try
            {
                double scale = EffectiveWindowScale(window, state.ScreenScaling);
                double dipW = state.Bounds.Width / scale;
                double dipH = state.Bounds.Height / scale;
                bool needsGeometry = window.Position != state.Bounds.Position
                    || Math.Abs(window.Width - dipW) > 1.0
                    || Math.Abs(window.Height - dipH) > 1.0
                    || window.ClientSize.Width < dipW - 2
                    || window.ClientSize.Height < dipH - 2;
                if (needsGeometry)
                {
                    window.Position = state.Bounds.Position;
                    window.Width = dipW;
                    window.Height = dipH;
                }
                else if (!enterFullScreen)
                {
                    return;
                }
                bool nativeReady = PrepareNativeFullscreen(window, state.Bounds);
                if (enterFullScreen && nativeReady && window.WindowState != WindowState.FullScreen)
                    window.WindowState = WindowState.FullScreen;
            }
            finally { state.Reconciling = false; }
        }

        internal static (string DeviceName, int X, int Y)? ResolveMonitorIdentity(
            IReadOnlyList<Screen> screens,
            Screen? windowScreen,
            PixelPoint? liveOrigin,
            double canvasWidthDip,
            double canvasHeightDip,
            double dpiScale,
            TargetMonitorState? target,
            string? savedMonitorName)
        {
            if (liveOrigin is { } origin && screens.Count > 0)
            {
                double scale = dpiScale > 0 ? dpiScale : 1.0;
                var center = new PixelPoint(
                    origin.X + (int)Math.Round(Math.Max(0, canvasWidthDip) * scale / 2.0),
                    origin.Y + (int)Math.Round(Math.Max(0, canvasHeightDip) * scale / 2.0));
                var hit = screens.FirstOrDefault(s => s.Bounds.Contains(center))
                    ?? screens.FirstOrDefault(s => s.Bounds.Position == origin);
                if (hit != null) return (Platform.WebcamScreens.Name(hit), hit.Bounds.X, hit.Bounds.Y);
            }
            if (windowScreen != null)
                return (Platform.WebcamScreens.Name(windowScreen), windowScreen.Bounds.X, windowScreen.Bounds.Y);
            if (target != null && target.Bounds.Width > 0 && target.Bounds.Height > 0)
            {
                var hit = screens.FirstOrDefault(s => s.Bounds == target.Bounds);
                var name = hit != null ? Platform.WebcamScreens.Name(hit) : target.DeviceName;
                return (name, target.Bounds.X, target.Bounds.Y);
            }
            if (Platform.WebcamScreens.Resolve(screens, savedMonitorName) is { } resolved)
                return (Platform.WebcamScreens.Name(resolved), resolved.Bounds.X, resolved.Bounds.Y);
            return null;
        }

        private void ShowError(string detail)
        {
            _introPanel.IsVisible = false;
            _txtErrorDetail.Text = detail;
            _errorPanel.IsVisible = true;
            FocusForKeyboard(_btnErrorClose);
        }
    }
}
