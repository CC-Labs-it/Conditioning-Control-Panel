using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using ConditioningControlPanel.Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Controls.AppSettings
{
    /// <summary>
    /// Settings door · DEVICES, ported from the WPF head with its settings logic restored against
    /// <see cref="CoreSettings"/>.
    ///
    /// <para>The WPF file is two kinds of handler: hops into a MainWindow partial, and the mic
    /// block ported wholesale from the retired WebcamFeatureControl popup. Every hop whose
    /// MainWindow body is a pure settings write happens here directly (the two precision sliders,
    /// headphones mode, the blink-recal shortcut, drift correction, gaze restriction, the panic
    /// override master and the panic-key disable). Every hop that needs a device, a global keyboard
    /// hook or a Win32 window is named in a <c>ponytail:</c> note where it sits.</para>
    ///
    /// <para><b>_loading starts true on purpose.</b> A Slider raises ValueChanged during
    /// InitializeComponent - <c>Minimum="0.3"</c> coerces the default 0 up to 0.3 - before settings
    /// are read. Without the guard, opening the app would silently write 0.3 over the user's wake
    /// threshold. Same trap the popup had, and Avalonia raises the event exactly as WPF did.</para>
    /// </summary>
    public partial class DevicesSettingsSection : UserControl, IAppSettingsSection
    {
        private bool _loading = true;
        private bool _micPopulating;   // Items.Clear()/SelectedItem raise SelectionChanged

        public DevicesSettingsSection()
        {
            // InitializeComponent, not AvaloniaXamlLoader.Load: only the generated one assigns the
            // x:Name fields, and the seed below reads them.
            InitializeComponent();

            // The Wayland panic-key note is only true on a Wayland session (same test as
            // MainShellWindow.PanicKey); WPF has no such row, so Windows and X11 never show it.
            TxtPanicWaylandHint.IsVisible = OperatingSystem.IsLinux()
                && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

            SliderWakePrecision.ValueChanged += SliderWakePrecision_ValueChanged;
            SliderCmdPrecision.ValueChanged += SliderCmdPrecision_ValueChanged;
            ChkHeadphones.IsCheckedChanged += ChkHeadphones_Changed;
            WireVoiceModes();
            ChkBlinkRecalWebcamBar.IsCheckedChanged += ChkBlinkRecalShortcut_Changed;
            ChkWebcamDriftCorrection.IsCheckedChanged += ChkWebcamDriftCorrection_Changed;
            ChkRestrictGazeToCalScreen.IsCheckedChanged += ChkRestrictGazeToCalScreen_Changed;
            ChkPanicOverridesAll.IsCheckedChanged += ChkPanicOverridesAll_Changed;
            ChkNoPanic.IsCheckedChanged += ChkNoPanic_Changed;
            TxtSpeechWakeWords.LostFocus += TxtSpeechWakeWords_LostFocus;
            CmbMicDevice.SelectionChanged += CmbMicDevice_SelectionChanged;
            BtnMicRefresh.Click += BtnMicRefresh_Click;
            ChkWebcamDebugCursor.IsCheckedChanged += ChkWebcamDebugCursor_Changed;
            BtnChatShortcutDevices.Click += BtnChatShortcut_Click;
            BtnCameraShortcutDevices.Click += BtnCameraShortcut_Click;
            BtnPanicKey.Click += BtnPanicKey_Click;
            BtnPauseKey.Click += BtnPauseKey_Click;
            BtnWebcamRevokeConsent.Click += BtnWebcamRevokeConsent_Click;
            BtnWebcamReviewPrivacy.Click += BtnWebcamReviewPrivacy_Click;
            BtnWebcamDebugStart.Click += BtnWebcamDebugStart_Click;
            BtnWebcamDebugQuickRecal.Click += BtnWebcamDebugQuickRecal_Click;
            BtnWebcamDebugCalibrate.Click += BtnWebcamDebugCalibrate_Click;
            BtnWebcamDebugTrackerTest.Click += BtnWebcamDebugTrackerTest_Click;
            CmbWebcamDevice.SelectionChanged += CmbWebcamDevice_SelectionChanged;
            BtnWebcamDeviceRefresh.Click += BtnWebcamDeviceRefresh_Click;
            CmbWebcamMonitor.SelectionChanged += CmbWebcamMonitor_SelectionChanged;

            SyncFromSettings();
            RefreshWebcamAvailability();
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            LocalizationManager.Instance.LanguageChanged += OnLanguageChanged;
            Platform.WebcamTracker.Instance.StateChanged += RefreshWebcamStatus;
            SubscribeWebcamDiagnostics(true);
            RefreshWebcamStatus();
            if (CoreSettings.Service is { } svc) svc.CurrentReplaced += OnCurrentReplaced;
            OnSectionShown();
            _loading = true;
            ChkWebcamDebugCursor.IsChecked = Overlays.GazeDebugCursor.Active != null
                && Overlays.GazeDebugCursor.IsShowing(Overlays.GazeDebugCursor.DebugToggleKey);
            _loading = false;
            if (Overlays.GazeDebugCursor.Active is { } cursor) cursor.Closed += CursorClosed;
            _lockdown = LockdownService.Current;
            if (_lockdown != null) { _lockdown.LockdownActivated += OnLockdownChanged; _lockdown.LockdownDeactivated += OnLockdownChanged; }
            ApplyLockdownHold();
            Attached.Add(this);
        }

        /// <summary>Sections on screen now; only the UI thread touches the set.</summary>
        private static readonly System.Collections.Generic.HashSet<DevicesSettingsSection> Attached = new();

        /// <summary>
        /// WPF MainWindow.SyncNoPanicState (MainWindow.xaml.cs:2391-2409), seeded as <c>LockdownService.PanicKeyUiSync</c>
        /// (App.xaml.cs:3652): Lockdown on and off, its crash recovery, a remote "enable panic" and a leash cut flip
        /// <c>PanicKeyEnabled</c> behind the box, which then repaints at once instead of on the next visit. The global
        /// hook half of WPF's method has nothing to do here: this head's panic hook reads the setting on every key.
        /// </summary>
        internal static void SyncNoPanicState()
        {
            if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(SyncNoPanicState); return; }
            foreach (var section in System.Linq.Enumerable.ToArray(Attached)) section.PaintNoPanic();
        }

        private void PaintNoPanic()
        {
            var was = _loading;
            _loading = true;
            try { ChkNoPanic.IsChecked = !CoreSettings.Current.PanicKeyEnabled; }
            finally { _loading = was; }
        }

        /// <summary>WPF RefreshDeviceSettingsLists: tabs stay attached when hidden, so attachment alone
        /// cannot pick up a camera or headset plugged in while another tab was open.</summary>
        public void OnSectionShown()
        {
            SyncFromSettings();
            _ = PopulateMicDevicesAsync(force: false);
            _ = PopulateWebcamDevices();
            PopulateWebcamMonitors();
            RefreshQuickRecalHint();
        }

        private void RefreshQuickRecalHint()
        {
            var text = Loc.Get("tooltip_devices_quick_recal");
            var hint = Loc.GetF("webcam_quick_recal_hotkey_hint", "Ctrl+Alt+G", MainShellWindow.CameraShortcutChord);
            ToolTip.SetTip(BtnWebcamDebugQuickRecal, text + "\n\n" + hint);
        }

        private void OnLanguageChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
        {
            RefreshQuickRecalHint();
            foreach (var item in CmbMicDevice.Items) if (item is ComboBoxItem { Tag: int idx } cb && idx < 0) cb.Content = Loc.Get("set2_mic_system_default");
        });

        private LockdownService? _lockdown;
        private void OnLockdownChanged() => Dispatcher.UIThread.Post(ApplyLockdownHold);

        // Row C8: held only when the Lockdown really switched the panic key off (not after a failed recovery write).
        private static bool NoPanicHeld => Windows.MainShellWindow.LockdownActive && LockdownService.Current?.DisabledPanicKey == true;

        /// <summary>WPF MainWindow.Lab.cs:659-663 (activate) / 741-745 (deactivate).</summary>
        internal void ApplyLockdownHold() => Windows.MainShellWindow.HoldUnderLockdown(ChkNoPanic, NoPanicHeld);

        private Action? _cancelPanicCapture, _cancelPauseCapture, _cancelPttCapture;

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            System.Threading.Interlocked.Increment(ref _micScanGeneration);
            _cancelPanicCapture?.Invoke();
            _cancelPauseCapture?.Invoke();
            _cancelPttCapture?.Invoke();
            LocalizationManager.Instance.LanguageChanged -= OnLanguageChanged;
            Platform.WebcamTracker.Instance.StateChanged -= RefreshWebcamStatus;
            SubscribeWebcamDiagnostics(false);
            if (Overlays.GazeDebugCursor.Active is { } cursor) cursor.Closed -= CursorClosed;
            if (_lockdown != null) { _lockdown.LockdownActivated -= OnLockdownChanged; _lockdown.LockdownDeactivated -= OnLockdownChanged; _lockdown = null; }
            if (CoreSettings.Service is { } svc) svc.CurrentReplaced -= OnCurrentReplaced;
            Attached.Remove(this);
            base.OnDetachedFromVisualTree(e);
        }

        // A cloud restore or a factory reset swaps the instance; repaint from it, on the UI thread.
        private void OnCurrentReplaced() => Dispatcher.UIThread.Post(() => { SyncFromSettings(); _ = PopulateWebcamDevices(); PopulateWebcamMonitors(); });

        // =====================================================================================
        //  seed
        // =====================================================================================

        internal void SyncFromSettings()
        {
            // WPF MainWindow.SessionIO.cs:1381 RefreshCameraShortcutLabel: the row reports the saved combo.
            TxtCameraShortcutLabelDevices.Text = MainShellWindow.CameraShortcutChord;
            _loading = true;
            try
            {
                var s = CoreSettings.Current;

                // The sliders' labels are set explicitly rather than left to ValueChanged, which
                // _loading blocks.
                SliderWakePrecision.Value = s.SpeechWakeMatchThreshold;
                SliderCmdPrecision.Value = s.SpeechMatchThreshold;
                TxtWakeVal.Text = s.SpeechWakeMatchThreshold.ToString("0.00");
                TxtCmdVal.Text = s.SpeechMatchThreshold.ToString("0.00");
                ChkHeadphones.IsChecked = s.SpeechHeadphonesMode;

                // Voice modes: seeded here because this head has no MainWindow.LoadSettings sweep.
                // Both read the consent as well as the enable - an enable without mic consent is not
                // a mic that is open (MainWindow.Settings.cs:194/196).
                ChkSpeechWakeWord.IsChecked = s.SpeechWakeWordEnabled && s.MicConsentGiven;
                ChkSpeechPushToTalk.IsChecked = s.SpeechPushToTalkEnabled && s.MicConsentGiven;
                TxtSpeechWakeWords.Text = string.IsNullOrWhiteSpace(s.SpeechWakeWords) ? "hey bambi" : s.SpeechWakeWords;
                TxtPttKey.Text = string.IsNullOrWhiteSpace(s.SpeechPushToTalkKey) ? "F8" : s.SpeechPushToTalkKey;

                // Webcam rows that are pure settings (MainWindow.LabTab.cs:412/414 and the
                // blink-recal seed at :296).
                ChkBlinkRecalWebcamBar.IsChecked = s.BlinkRecalibrateShortcutEnabled;
                ChkWebcamDriftCorrection.IsChecked = s.WebcamAutoDriftCorrection;
                RefreshDriftAvailability();
                ChkRestrictGazeToCalScreen.IsChecked = s.RestrictGazeContentToCalibratedScreen;

                // Safety (MainWindow.Settings.cs:77/78). ChkNoPanic is the INVERSE of the enable.
                ChkNoPanic.IsChecked = !s.PanicKeyEnabled;
                ChkPanicOverridesAll.IsChecked = s.PanicOverridesAll;
                SetButtonLabel(BtnPanicKey, IconKind.Key, s.PanicKey);
                PaintPauseKey();

                RefreshChatShortcutLabel();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Settings/Devices: section load failed");
            }
            finally { _loading = false; }
        }

        /// <summary>Buttons here carry a TextBlock child so Avalonia does not eat the underscore in
        /// a snake_case string; replacing that child keeps the opt-out.</summary>
        private static void SetButtonLabel(Button button, string text) =>
            button.Content = new TextBlock { Text = text };

        // WPF's key glyph prefix is a Fluent icon here (fluent-icons 2026-10-10).
        private static void SetButtonLabel(Button button, IconKind icon, string text) =>
            button.Content = new IconLabel { Kind = icon, Text = text };

        // =====================================================================================
        //  microphone - ported wholesale from the retired WebcamFeatureControl popup
        // =====================================================================================

        private void SliderWakePrecision_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
        {
            if (_loading) return;
            var s = CoreSettings.Current;
            s.SpeechWakeMatchThreshold = e.NewValue;        // clamped in the setter
            TxtWakeVal.Text = s.SpeechWakeMatchThreshold.ToString("0.00");
            CoreSettings.Save();
        }

        private void SliderCmdPrecision_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
        {
            if (_loading) return;
            var s = CoreSettings.Current;
            s.SpeechMatchThreshold = e.NewValue;            // clamped in the setter
            TxtCmdVal.Text = s.SpeechMatchThreshold.ToString("0.00");
            CoreSettings.Save();
        }

        private void ChkHeadphones_Changed(object? sender, RoutedEventArgs e)
        {
            if (_loading) return;
            CoreSettings.Current.SpeechHeadphonesMode = ChkHeadphones.IsChecked == true;
            CoreSettings.Save();
            // WPF DevicesSettingsSection.xaml.cs:285-292 only refreshes presentation.
            try { Shell?.RefreshSheListeningDeviceChips(); }
            catch (Exception ex) { Log.Warning(ex, "Settings/Devices: device chips refresh failed"); }
        }

        private int _micScanGeneration;

        /// <summary>The latest in-flight microphone enumeration (tests await it).</summary>
        internal Task MicRefreshTask { get; private set; } = Task.CompletedTask;

        /// <summary>
        /// The WPF PopulateMicDevices, run off the UI thread against <see cref="CoreSpeech"/> so a slow
        /// or wedged pactl never freezes Settings. An empty enumeration keeps the XAML placeholder.
        /// </summary>
        private Task PopulateMicDevicesAsync(bool force)
        {
            if (!force && !MicRefreshTask.IsCompleted) return MicRefreshTask;
            var provider = CoreSpeech.EnumerateInputDevicesProvider;
            if (provider == null) return MicRefreshTask = Task.CompletedTask;
            var gen = System.Threading.Interlocked.Increment(ref _micScanGeneration);
            var task = RunMicScanAsync(gen, provider, force);
            MicRefreshTask = task;
            return task;
        }

        private async Task RunMicScanAsync(int gen, Func<System.Collections.Generic.IReadOnlyList<SpeechInputDevice>> enumerate, bool force)
        {
            System.Collections.Generic.IReadOnlyList<SpeechInputDevice> devices;
            try
            {
                devices = await Task.Run(() =>
                {
                    if (force) CoreSpeech.InvalidateInputDeviceCache();
                    return enumerate();
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Devices: microphone enumeration failed");
                return;
            }
            try
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (gen != System.Threading.Volatile.Read(ref _micScanGeneration)) return;
                    ApplyMicDevices(devices);
                });
            }
            catch (OperationCanceledException) { }
        }

        private void ApplyMicDevices(System.Collections.Generic.IReadOnlyList<SpeechInputDevice> devices)
        {
            if (devices == null || devices.Count == 0) return;   // no speech head attached; keep the placeholder

            var s = CoreSettings.Current;
            var resolved = Services.Speech.SpeechEngine.ResolveInputDevice(devices, s.SpeechInputDeviceIndex, s.SpeechInputDeviceName);
            _micPopulating = true;   // Clear() raises SelectionChanged here as it does on WPF
            try
            {
                CmbMicDevice.Items.Clear();
                ComboBoxItem? toSelect = null;
                foreach (var dev in devices)
                {
                    var item = new ComboBoxItem { Content = dev.Index < 0 ? Loc.Get("set2_mic_system_default") : dev.Name, Tag = dev.Index };
                    CmbMicDevice.Items.Add(item);
                    if (resolved is { } match && dev == match) toSelect = item;
                }
                // Fall back to the first entry (the OS default) if the saved device is gone.
                CmbMicDevice.SelectedItem = toSelect ?? (CmbMicDevice.Items.Count > 0 ? CmbMicDevice.Items[0] : null);
            }
            finally { _micPopulating = false; }
        }

        private void CmbMicDevice_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_micPopulating || _loading) return;
            if (CmbMicDevice.SelectedItem is not ComboBoxItem item || item.Tag is not int idx) return;

            var s = CoreSettings.Current;
            var name = idx < 0 ? "" : (item.Content?.ToString() ?? "");
            if (s.SpeechInputDeviceIndex == idx && s.SpeechInputDeviceName == name) return;
            s.SpeechInputDeviceIndex = idx;
            s.SpeechInputDeviceName = name; // matched by name on reopen - robust to ordinal reshuffle (#441b)
            CoreSettings.Save();
            ApplyVoiceLive(reopen: true);
        }

        private void BtnMicRefresh_Click(object? sender, RoutedEventArgs e) => _ = PopulateMicDevicesAsync(force: true);

        // =====================================================================================
        //  webcam
        // =====================================================================================

        /// <summary>
        /// The engine bar, gated on <see cref="CoreWebcam.IsAvailable"/> (seeded true on this head by
        /// Platform/WebcamTracker). Privacy info, Start tracking and Revoke are live.
        ///
        /// Quick Recal and Tracker Test are live over the tracker's gaze feed.
        /// The camera picker is live over <see cref="Platform.V4l2Cameras"/>.
        /// <para>The status pill follows the real tracker's state transitions.</para>
        /// </summary>
        private void RefreshWebcamAvailability()
        {
            bool has = CoreWebcam.IsAvailable;
            BtnWebcamReviewPrivacy.IsEnabled = has;
            BtnWebcamDebugStart.IsEnabled = has;
            BtnWebcamRevokeConsent.IsEnabled = has;
            BtnWebcamDebugQuickRecal.IsEnabled = has;
            BtnWebcamDebugTrackerTest.IsEnabled = has;
            BtnWebcamDebugCalibrate.IsEnabled = has;
            CmbWebcamDevice.IsEnabled = has;
            BtnWebcamDeviceRefresh.IsEnabled = has;
            CmbWebcamMonitor.IsEnabled = has;
            ChkWebcamDebugCursor.IsEnabled = has;
            if (!has)
                AppendWebcamDebugLog("No webcam tracking engine on this build — camera controls are unavailable.");
            RefreshWebcamStartLabel();
            RefreshWebcamStatus();
        }

        private void RefreshDriftAvailability()
        {
            ChkWebcamDriftCorrection.IsEnabled = Platform.GazeDriftMouseHook.Available();
            TxtDriftUnavailable.IsVisible = !ChkWebcamDriftCorrection.IsEnabled;
            if (!ChkWebcamDriftCorrection.IsEnabled) ToolTip.SetTip(DriftChip, null);
        }

        // WPF MainWindow.LabTab.cs:1298-1312.
        private void ChkWebcamDebugCursor_Changed(object? sender, RoutedEventArgs e)
        {
            if (_loading) return;
            if (ChkWebcamDebugCursor.IsChecked == true)
            {
                Overlays.GazeDebugCursor.ShowCursor();
                if (Overlays.GazeDebugCursor.Active is { } cursor)
                    cursor.Closed += CursorClosed;
                else
                {
                    _loading = true;
                    ChkWebcamDebugCursor.IsChecked = false;
                    _loading = false;
                    AppendWebcamDebugLog(Loc.Get("set2_cursor_unavailable"));
                    return;
                }
                AppendWebcamDebugLog(Loc.Get("set2_cursor_enabled"));
            }
            else
            {
                // WPF MainWindow.LabTab.cs:1316 Hide("debug-toggle"): a calibration verify holding the cursor keeps it.
                if (Overlays.GazeDebugCursor.Active is { } shown) shown.Closed -= CursorClosed;
                Overlays.GazeDebugCursor.Hide(Overlays.GazeDebugCursor.DebugToggleKey);
                AppendWebcamDebugLog(Loc.Get("set2_cursor_hidden"));
            }
        }

        private void CursorClosed(object? sender, EventArgs e)
        {
            if (sender is Window cursor) cursor.Closed -= CursorClosed;
            ChkWebcamDebugCursor.IsChecked = false;
        }

        internal void RefreshWebcamStatus()
        {
            RefreshDriftAvailability();
            var state = Platform.WebcamTracker.Instance.State;
            Helpers.WebcamStatusPresentation.Paint(this, "LabTrackerDot", "TxtWebcamDebugStatus", state);
            var key = WebcamStatus.IsLive(state) ? "SuccessGreenBrush" : "PanelAccentBrush";
            if (this.TryFindResource(key, out var value) && value is global::Avalonia.Media.IBrush brush)
                LabTrackerPill.BorderBrush = brush;
            RefreshWebcamStartLabel();
        }

        // WPF LabTab diagnostics: subscriptions belong to this visible section, never the singleton.
        private bool _diagnosticsSubscribed, _gazeSet, _monitorPopulating;
        private int _blinks, _mouths, _tongues;
        private string _face = "—";
        private GazeSide _gaze;

        private void SubscribeWebcamDiagnostics(bool subscribe)
        {
            if (_diagnosticsSubscribed == subscribe) return;
            _diagnosticsSubscribed = subscribe;
            var t = Platform.WebcamTracker.Instance;
            if (subscribe) { t.OnFaceFound += DebugFaceFound; t.OnFaceLost += DebugFaceLost; t.OnBlink += DebugBlink; t.OnMouthOpen += DebugMouth; t.OnTongueOut += DebugTongue; t.OnGazeSide += DebugGaze; t.OnTrackingStateChanged += DebugState; }
            else { t.OnFaceFound -= DebugFaceFound; t.OnFaceLost -= DebugFaceLost; t.OnBlink -= DebugBlink; t.OnMouthOpen -= DebugMouth; t.OnTongueOut -= DebugTongue; t.OnGazeSide -= DebugGaze; t.OnTrackingStateChanged -= DebugState; }
        }
        /// <summary>WPF _onDebugStateChanged (MainWindow.LabTab.cs:669-678): a line for every tracking-state event the
        /// tracker raises, and the Start label back on Stopped, Error, CameraInUse and CameraDenied.</summary>
        internal void DebugState(WebcamTrackingState state)
        {
            AppendWebcamDebugLog($"State → {state}");
            if (state is WebcamTrackingState.Stopped or WebcamTrackingState.Error
                or WebcamTrackingState.CameraInUse or WebcamTrackingState.CameraDenied)
                BtnWebcamDebugStart.Content = "Start tracking";
        }
        private void DebugFaceFound() { _face = "yes"; PaintDebugCounters(); AppendWebcamDebugLog("Face FOUND"); }
        private void DebugFaceLost() { _face = "lost"; PaintDebugCounters(); AppendWebcamDebugLog("Face LOST"); }
        private void DebugMouth() => AppendWebcamDebugLog(Loc.GetF("webcam_debug_mouth_fmt", ++_mouths));
        private void DebugTongue() => AppendWebcamDebugLog(Loc.GetF("webcam_debug_tongue_fmt", ++_tongues));
        private void DebugBlink() { _blinks++; PaintDebugCounters(); AppendWebcamDebugLog($"Blink #{_blinks}"); }
        // WPF MainWindow.LabTab.cs:518-523, 691-695.
        internal void ResetDebugCounters()
        {
            _blinks = _mouths = _tongues = 0; _face = "—"; _gazeSet = false;
            PaintDebugCounters();
        }
        private void DebugGaze(GazeSide side)
        {
            if (_gazeSet && _gaze == side) return;
            _gaze = side; _gazeSet = true;
            PaintDebugCounters();
            AppendWebcamDebugLog($"Gaze → {side}");
        }
        private void PaintDebugCounters() => TxtWebcamDebugCounters.Text = $"Face: {_face} | Blinks: {_blinks} | Gaze: {(_gazeSet ? _gaze.ToString() : "—")}";

        private void PopulateWebcamMonitors()
        {
            _monitorPopulating = true;
            try
            {
                CmbWebcamMonitor.Items.Clear();
                CmbWebcamMonitor.Items.Add(new ComboBoxItem { Content = Loc.Get("webcam_monitor_primary"), Tag = "Primary" });
                int n = 1, selected = 0;
                foreach (var screen in Features.ScreenList.Enumerate(this))
                {
                    var tag = Platform.WebcamScreens.Name(screen);
                    CmbWebcamMonitor.Items.Add(new ComboBoxItem { Content = Loc.GetF("webcam_monitor_item_fmt", n++, tag, screen.Bounds.Width, screen.Bounds.Height), Tag = tag });
                    if (Platform.WebcamScreens.Matches(screen, CoreSettings.Current.WebcamCalibrationScreen)) selected = CmbWebcamMonitor.Items.Count - 1;
                }
                CmbWebcamMonitor.SelectedIndex = selected;
            }
            finally { _monitorPopulating = false; }
        }
        private void CmbWebcamMonitor_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_monitorPopulating || CmbWebcamMonitor.SelectedItem is not ComboBoxItem { Tag: string name } item) return;
            if (string.Equals(name, CoreSettings.Current.WebcamCalibrationScreen, StringComparison.OrdinalIgnoreCase)) return;
            CoreSettings.Current.WebcamCalibrationScreen = name;
            CoreSettings.Save();
            AppendWebcamDebugLog($"Calibration monitor set to {item.Content}.");
        }

        private bool _webcamDevicePopulating;   // Items.Clear()/SelectedItem raise SelectionChanged

        private readonly WebcamScanCoordinator<(int Index, string Name)> _webcamScan = new();
        internal Func<System.Collections.Generic.IReadOnlyList<(int Index, string Name)>> EnumerateWebcamDevices = Platform.V4l2Cameras.Enumerate;

        // WPF MainWindow.LabTab.cs:1375: join a scan already running and fill once on the UI thread.
        private Task<System.Collections.Generic.IReadOnlyList<(int Index, string Name)>> PopulateWebcamDevices()
        {
            var scan = _webcamScan.Run(EnumerateWebcamDevices, out bool started);
            if (started) _ = FillWebcamDevices(scan);
            return scan;
        }

        private async Task FillWebcamDevices(Task<System.Collections.Generic.IReadOnlyList<(int Index, string Name)>> scan)
        {
            var devices = await scan;
            _webcamDevicePopulating = true;
            try
            {
                CmbWebcamDevice.Items.Clear();
                if (devices.Count == 0)
                {
                    CmbWebcamDevice.Items.Add(new ComboBoxItem { Content = "(no cameras detected)", Tag = -1, IsEnabled = false });
                    CmbWebcamDevice.SelectedIndex = 0;
                    return;
                }
                int saved = CoreSettings.Current.WebcamDeviceIndex, target = 0;
                for (int i = 0; i < devices.Count; i++)
                {
                    CmbWebcamDevice.Items.Add(new ComboBoxItem { Content = $"[{devices[i].Index}] {devices[i].Name}", Tag = devices[i].Index });
                    if (devices[i].Index == saved) target = i;
                }
                CmbWebcamDevice.SelectedIndex = target;
            }
            catch (Exception ex) { Log.Warning(ex, "Devices: filling the camera picker failed"); }
            finally { _webcamDevicePopulating = false; }
        }

        /// <summary>WPF CmbWebcamDevice_SelectionChanged (MainWindow.LabTab.cs:1410), log line verbatim.</summary>
        private void CmbWebcamDevice_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_webcamDevicePopulating) return;
            if (CmbWebcamDevice.SelectedItem is not ComboBoxItem item || item.Tag is not int idx || idx < 0) return;
            var s = CoreSettings.Current;
            if (s.WebcamDeviceIndex == idx) return;
            s.WebcamDeviceIndex = idx;
            s.WebcamDeviceName = item.Content?.ToString() ?? "";
            CoreSettings.Save();
            AppendWebcamDebugLog($"Camera set to {item.Content}. {(Platform.WebcamTracker.Instance.IsRunning ? "Stop and Start tracking to apply." : "Will be used on next Start.")}");
        }

        /// <summary>WPF BtnWebcamDeviceRefresh_Click (MainWindow.LabTab.cs:1427): counts real devices, not items (#291).</summary>
        private async void BtnWebcamDeviceRefresh_Click(object? sender, RoutedEventArgs e)
        {
            int found = (await PopulateWebcamDevices()).Count;
            AppendWebcamDebugLog(found == 0 ? "Re-scanned cameras: none detected." : $"Re-scanned cameras: {found} found.");
        }

        private void RefreshWebcamStartLabel()
            => BtnWebcamDebugStart.Content = IsWebcamRunning() ? "Stop tracking" : "Start tracking";

        /// <summary>WPF BtnWebcamReviewPrivacy_Click: the consent dialog as review; Cancel changes nothing.</summary>
        private async void BtnWebcamReviewPrivacy_Click(object? sender, RoutedEventArgs e)
        {
            try
            {
                if (TopLevel.GetTopLevel(this) is not Window owner) return;
                await new WebcamConsentDialog().ShowDialogSafe(owner);
                AppendWebcamDebugLog("Privacy info reviewed.");
            }
            catch (Exception ex) { Log.Warning(ex, "Webcam review privacy dialog failed"); }
        }

        // Keep the click's task observable so tests can wait for the actual start to finish.
        internal Task? WebcamDebugStartTask { get; private set; }
        internal Func<Task<bool>> StartWebcamDebug { get; set; } = () => Platform.WebcamTracker.Instance.StartAsync();

        /// <summary>WPF BtnWebcamDebugStart_Click (MainWindow.LabTab.cs:495): stop if running; else
        /// consent when stale, then start off the UI thread and log the outcome.</summary>
        /// <summary>WPF StartWebcamOffUiThreadAsync (MainWindow.LabTab.cs:550-567): every Settings start logs that it is
        /// starting, and a start that throws logs "Start() threw: ..." and counts as a false start, so the caller's
        /// State line follows (:539, :779, :1156, :1213).</summary>
        private async Task<bool> StartWebcamLoggedAsync(Func<Task<bool>> start)
        {
            AppendWebcamDebugLog("Starting webcam (camera open + model load can take a few seconds)…");
            try { return await start(); }
            catch (Exception ex)
            {
                Log.Warning(ex, "Settings: webcam Start() threw");
                AppendWebcamDebugLog($"Start() threw: {ex.Message}");
                return false;
            }
        }

        private void BtnWebcamDebugStart_Click(object? sender, RoutedEventArgs e) =>
            WebcamDebugStartTask = StartWebcamDebugAsync();

        private async Task StartWebcamDebugAsync()
        {
            try
            {
                var tracker = Platform.WebcamTracker.Instance;
                if (tracker.IsRunning)
                {
                    AppendWebcamDebugLog("Stop requested.");
                    await tracker.StopAsync();
                    Platform.WebcamTracker.HoldCameraOff(true);
                    RefreshWebcamStartLabel();
                    return;
                }
                if (!Services.Webcam.WebcamConsent.IsCurrent(CoreSettings.Current))
                {
                    if (TopLevel.GetTopLevel(this) is not Window owner) return;
                    AppendWebcamDebugLog("Consent not given — opening consent dialog…");
                    await new WebcamConsentDialog().ShowDialogSafe(owner);
                    if (!Services.Webcam.WebcamConsent.IsCurrent(CoreSettings.Current)) { AppendWebcamDebugLog("Consent declined or dialog cancelled."); return; }
                    AppendWebcamDebugLog("Consent granted.");
                }
                ResetDebugCounters();
                // WPF StartWebcamOffUiThreadAsync (MainWindow.LabTab.cs:550-567): the log line, then the status line
                // reads Starting at once; the button stays clickable as WPF's does; a Start() that throws is logged.
                Helpers.WebcamStatusPresentation.Paint(this, "LabTrackerDot", "TxtWebcamDebugStatus", WebcamTrackingState.Starting);
                bool started;
                try { started = await StartWebcamLoggedAsync(StartWebcamDebug); }
                finally { RefreshWebcamStartLabel(); }
                if (started) Platform.WebcamTracker.HoldCameraOff(false);
                // WPF :535, :539: the failure line names the tracker state, never the error text.
                AppendWebcamDebugLog(started ? "Start() returned true — capture thread launching." : $"Start() returned false. State={tracker.State}. See logs/app.log.");
            }
            catch (Exception ex) { Log.Warning(ex, "Webcam debug start failed"); }
        }

        /// <summary>WPF BtnWebcamDebugTrackerTest_Click (MainWindow.LabTab.cs:1094).</summary>
        private async void BtnWebcamDebugTrackerTest_Click(object? sender, RoutedEventArgs e)
        {
            try
            {
                await RunGazeWindowAsync(new WebcamGazeTrackerWindow(), "No calibration yet. Run Calibrate first.",
                    "Opening tracker test window…", _ => "Tracker test closed.");
            }
            catch (Exception ex) { Log.Warning(ex, "Webcam tracker test failed"); }
        }

        internal Func<bool> IsWebcamRunning { get; set; } = () => Platform.WebcamTracker.Instance.IsRunning;
        internal Func<Task> StopWebcamDebug { get; set; } = () => Platform.WebcamTracker.Instance.StopAsync();
        internal Func<Window, Task<bool?>> ShowCalibration { get; set; } = WebcamCalibrationWindow.ShowDialogWithRecalibrate;
        internal Task? WebcamCalibrateTask { get; private set; }

        /// <summary>WPF MainWindow.LabTab.cs:766: stop an auto-started camera if calibration fails.</summary>
        private void BtnWebcamDebugCalibrate_Click(object? sender, RoutedEventArgs e) =>
            WebcamCalibrateTask = CalibrateAsync();

        private async Task CalibrateAsync()
        {
            try
            {
                if (TopLevel.GetTopLevel(this) is not Window owner) return;
                var tracker = Platform.WebcamTracker.Instance;
                if (!Services.Webcam.WebcamConsent.IsCurrent(CoreSettings.Current))
                {
                    AppendWebcamDebugLog("Consent not given — opening consent dialog…");
                    await new WebcamConsentDialog().ShowDialogSafe(owner);
                    if (!Services.Webcam.WebcamConsent.IsCurrent(CoreSettings.Current)) { AppendWebcamDebugLog("Consent declined."); return; }
                }
                var startedHere = false;
                if (!IsWebcamRunning())
                {
                    if (!await StartWebcamLoggedAsync(StartWebcamDebug)) { AppendWebcamDebugLog($"Couldn't start tracking. State={tracker.State}."); return; }
                    startedHere = true;
                    RefreshWebcamStartLabel();
                }
                bool? result = null;
                try
                {
                    AppendWebcamDebugLog("Opening calibration window…");
                    result = await ShowCalibration(owner);
                    AppendWebcamDebugLog(result == true ? "Calibration applied. Gaze classification should now be much more accurate." : "Calibration cancelled or failed.");
                }
                finally
                {
                    if (startedHere && result != true)
                    {
                        await StopWebcamDebug();
                        RefreshWebcamStartLabel();
                    }
                }
            }
            catch (Exception ex) { Log.Warning(ex, "Webcam calibrate failed"); }
        }

        /// <summary>WPF BtnWebcamDebugQuickRecal_Click (MainWindow.LabTab.cs:1153).</summary>
        private async void BtnWebcamDebugQuickRecal_Click(object? sender, RoutedEventArgs e)
        {
            try
            {
                await RunGazeWindowAsync(new WebcamQuickRecalWindow(),
                    "No calibration yet. Run Calibrate first: Quick Recal only corrects a calibration.",
                    "Opening quick-recal window…", ok =>
                    {
                        // The dot that remembers has no offset to tell of.
                        var off = Platform.WebcamTracker.Instance.Remembers ? null : Platform.WebcamTracker.Instance.Calibration?.RuntimeOffset;
                        return ok != true ? "Quick recal cancelled." : off == null ? "Quick recal applied." : $"Quick recal applied (offset {off.Dx:F0}, {off.Dy:F0} px).";
                    });
            }
            catch (Exception ex) { Log.Warning(ex, "Webcam quick recal failed"); }
        }

        /// <summary>The shared WPF shape of both handlers: consent when stale, start tracking if it is
        /// off (and stop it again afterwards only then), refuse without a calibration, run the dialog.</summary>
        private async System.Threading.Tasks.Task RunGazeWindowAsync(Window dialog, string noCalibration, string opening, Func<bool?, string> closed)
        {
            if (TopLevel.GetTopLevel(this) is not Window owner) return;
            var tracker = Platform.WebcamTracker.Instance;
            if (!Services.Webcam.WebcamConsent.IsCurrent(CoreSettings.Current))
            {
                AppendWebcamDebugLog("Consent not given — opening consent dialog…");
                await new WebcamConsentDialog().ShowDialogSafe(owner);
                if (!Services.Webcam.WebcamConsent.IsCurrent(CoreSettings.Current)) { AppendWebcamDebugLog("Consent declined."); return; }
            }
            bool startedHere = false;
            if (!tracker.IsRunning)
            {
                if (!await StartWebcamLoggedAsync(() => tracker.StartAsync())) { AppendWebcamDebugLog($"Couldn't start tracking. State={tracker.State}."); return; }
                startedHere = true;
                RefreshWebcamStartLabel();
            }
            if (tracker.Calibration == null)
            {
                AppendWebcamDebugLog(noCalibration);
                if (startedHere) { await tracker.StopAsync(); RefreshWebcamStartLabel(); }
                return;
            }
            AppendWebcamDebugLog(opening);
            WebcamCalibrationWindow.PlaceOnCalibratedScreen(dialog, owner);
            var result = await dialog.ShowFullscreenDialogSafe<bool?>(owner);
            AppendWebcamDebugLog(closed(result));
            if (startedHere) { await tracker.StopAsync(); RefreshWebcamStartLabel(); }
        }

        /// <summary>
        /// MainWindow.LabTab.cs:1159, with the WPF <c>MessageBox.Show(..., OKCancel, Warning,
        /// MessageBoxResult.Cancel)</c> as <see cref="MessageDialog.ConfirmAsync"/> with
        /// <c>defaultToCancel</c> — same wording, same safe default.
        ///
        /// <para><b>Awaited, and the revoke happens strictly after the answer.</b> Avalonia's
        /// ShowDialog is async; revoking first and asking second would make the confirmation
        /// decorative on the one control in this section that deletes user data.</para>
        ///
        /// <para>Gated on <see cref="CoreWebcam.IsAvailable"/> a second time even though the button
        /// is disabled without it: <see cref="CoreWebcam.RevokeConsent"/> is a no-op unseeded, so
        /// running the rest would print "consent revoked" over a consent record still on disk.
        /// Clearing <c>WebcamConsentGiven</c> here instead is exactly the half-measure the old note
        /// refused — it would keep three of the dialog's four promises and claim all four.</para>
        ///
        /// <para>WPF also refreshes three blink-trainer rows; here the Blink Trainer page re-reads
        /// consent whenever it is shown.</para>
        /// </summary>
        private async void BtnWebcamRevokeConsent_Click(object? sender, RoutedEventArgs e)
        {
            try
            {
                if (!CoreWebcam.IsAvailable) return;
                if (TopLevel.GetTopLevel(this) is not Window owner || !owner.IsVisible) return;

                bool ok = await MessageDialog.ConfirmAsync(owner, Loc.Get("blink_trainer_consent_revoke_confirm_title"),
                    "Revoke webcam consent?\n\n" +
                    "This will:\n" +
                    "  • Stop webcam tracking immediately\n" +
                    "  • Delete your calibration data and what CCP remembers of your eyes\n" +
                    "  • Disable Focus Gaze and any webcam triggers\n" +
                    "  • Clear your consent record\n\n" +
                    "You'll be re-prompted to consent and recalibrate the next time you enable a webcam feature.",
                    defaultToCancel: true, icon: MessageIcon.Warning);
                if (!ok) return;

                CoreWebcam.RevokeConsent();
                Overlays.GazeDebugCursor.CloseActive();
                ChkWebcamDebugCursor.IsChecked = false;
                RefreshWebcamStartLabel();
                AppendWebcamDebugLog("Consent revoked. Calibration deleted; webcam features disabled.");
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Webcam revoke consent failed");
            }
        }

        private void ChkBlinkRecalShortcut_Changed(object? sender, RoutedEventArgs e)
        {
            if (_loading) return;
            CoreSettings.Current.BlinkRecalibrateShortcutEnabled = ChkBlinkRecalWebcamBar.IsChecked == true;
            CoreSettings.Save();
        }

        private void ChkWebcamDriftCorrection_Changed(object? sender, RoutedEventArgs e)
        {
            if (_loading) return;
            bool v = ChkWebcamDriftCorrection.IsChecked == true;
            CoreSettings.Current.WebcamAutoDriftCorrection = v;
            RefreshDriftAvailability();
            // WPF's handler has no Save because MainWindow's settings sweep picks the flag up
            // later; this head has no sweep, so the write would sit in memory. Same call the
            // Performance section makes for the same reason.
            CoreSettings.Save();
            AppendWebcamDebugLog(!ChkWebcamDriftCorrection.IsEnabled ? LocalizationManager.Instance.Get("webcam_drift_unavailable") : v
                ? "Auto drift correction enabled — clicks near your gaze will fine-tune calibration."
                : "Auto drift correction disabled.");
        }

        private void ChkRestrictGazeToCalScreen_Changed(object? sender, RoutedEventArgs e)
        {
            if (_loading) return;
            CoreSettings.Current.RestrictGazeContentToCalibratedScreen = ChkRestrictGazeToCalScreen.IsChecked == true;
            CoreSettings.Save();   // no sweep on this head - see ChkWebcamDriftCorrection_Changed
        }

        /// <summary>MainWindow.LabTab.cs:1399, moved to the control that owns the TextBlock.</summary>
        private void AppendWebcamDebugLog(string line)
        {
            var stamp = DateTime.Now.ToString("HH:mm:ss");
            var existing = TxtWebcamDebugLog.Text ?? "";
            if (existing == "(events will appear here)") existing = "";
            var lines = (existing + (existing.Length > 0 ? "\n" : "") + $"[{stamp}] {line}").Split('\n');
            if (lines.Length > 12) lines = lines[(lines.Length - 12)..];
            TxtWebcamDebugLog.Text = string.Join("\n", lines);
        }

        // =====================================================================================
        //  voice modes
        // =====================================================================================

        private void TxtSpeechWakeWords_LostFocus(object? sender, RoutedEventArgs e)
        {
            if (_loading) return;
            var text = TxtSpeechWakeWords.Text?.Trim();
            CoreSettings.Current.SpeechWakeWords = string.IsNullOrWhiteSpace(text) ? "hey bambi" : text;
            if (string.IsNullOrWhiteSpace(text)) TxtSpeechWakeWords.Text = "hey bambi";
            CoreSettings.Save();
            ApplyVoiceLive(reopen: true);
        }

        // =====================================================================================
        //  safety
        // =====================================================================================

        /// <summary>
        /// v6.8.5 master: ON (default) = one panic press stops every surface at once; OFF = the
        /// pre-6.8.5 hand-off ladder. No confirmation dialog either way - both settings are safe,
        /// they only differ in how many presses an emergency stop costs.
        /// </summary>
        private void ChkPanicOverridesAll_Changed(object? sender, RoutedEventArgs e)
        {
            if (_loading) return;
            var s = CoreSettings.Current;
            s.PanicOverridesAll = ChkPanicOverridesAll.IsChecked ?? true;
            CoreSettings.Save();
            Log.Information("Panic override mode: {State}", s.PanicOverridesAll ? "stop everything" : "legacy ladder");
        }

        /// <summary>
        /// Disabling the panic key is gated behind the double warning, exactly as on WPF. Async
        /// because Avalonia's ShowDialog has no blocking form; the revert on a decline is posted so
        /// it runs after the dialog's event stack unwinds.
        /// </summary>
        private async void ChkNoPanic_Changed(object? sender, RoutedEventArgs e)
        {
            if (_loading) return;

            var isNoPanic = ChkNoPanic.IsChecked ?? false;

            // Greyed under Lockdown (ApplyLockdownHold); belt and braces if a click still lands.
            if (!isNoPanic && NoPanicHeld)
            {
                Dispatcher.UIThread.Post(() => { _loading = true; ChkNoPanic.IsChecked = true; _loading = false; });
                return;
            }

            if (isNoPanic)
            {
                // No window to parent the warning to: the gate cannot be shown, so the answer is
                // no. Revert rather than return - a checked box over PanicKeyEnabled=true would
                // tell the user the escape hatch is off when it is still armed.
                var owner = TopLevel.GetTopLevel(this) as Window;
                if (owner == null) { RevertNoPanic(); return; }

                var confirmed = await WarningDialog.ShowDoubleWarningAsync(owner,
                    "Disable Panic Key",
                    "• You will have NO emergency escape option\n" +
                    "• The ONLY way to exit will be the Exit button\n" +
                    "• Combined with Strict Lock, this is VERY restrictive\n" +
                    "• Make sure you know what you're doing!");

                if (!confirmed) { RevertNoPanic(); return; }

                CoreSettings.Current.PanicKeyEnabled = false;
                CoreSettings.Save();
                Log.Information("Panic key disabled");
            }
            else
            {
                CoreSettings.Current.PanicKeyEnabled = true;
                CoreSettings.Save();
                Log.Information("Panic key enabled");
            }
            // WPF also stops/starts its keyboard hook here; the X11 listener reads PanicKeyEnabled on
            // every press; MainShellWindow.PanicKey.cs observes the flag to release/rebind the Wayland portal.
        }

        /// <summary>Posted, not assigned inline: the revert has to run after the dialog's event
        /// stack unwinds or the toggle animation sticks in the ON position, exactly as on WPF.</summary>
        private void RevertNoPanic() => Dispatcher.UIThread.Post(() =>
        {
            _loading = true;
            ChkNoPanic.IsChecked = false;
            _loading = false;
        });

        private bool _capturingPanicKey;

        /// <summary>
        /// WPF BtnPanicKey_Click (MainWindow.UiUpdates.cs:2256-2265) + the capture branch of
        /// OnGlobalKeyPressed (MainWindow.xaml.cs:929-945): no dialog, the button reads "Press any
        /// key..." and the NEXT key, any key, in any app, becomes the panic key (<see cref="StartKeyCapture"/>).
        /// Save immediately. Capture stays set a beat after the key so the listener's own
        /// panic route for that same press (queued on the UI thread in either order) is not also a panic.
        /// </summary>
        private void BtnPanicKey_Click(object? sender, RoutedEventArgs e)
        {
            // WPF's click only sets _isCapturingPanicKey, so a second click is a no-op; here it
            // would arm a second capture that rebinds the key again on the NEXT press.
            if (_capturingPanicKey || TopLevel.GetTopLevel(this) is not { } top) return;
            _capturingPanicKey = true;
            MainShellWindow.CapturingPanicKey = true;
            SetButtonLabel(BtnPanicKey, "Press any key...");
            _cancelPanicCapture = StartKeyCapture(Platform.KeyCapture.Kind.Panic, top, name =>
            {
                _cancelPanicCapture = null;
                _capturingPanicKey = false;
                CoreSettings.Current.PanicKey = name;
                SetButtonLabel(BtnPanicKey, IconKind.Key, CoreSettings.Current.PanicKey);
                Log.Information("Panic key changed to: {Key}", name);
                DispatcherTimer.RunOnce(() => { if (!_capturingPanicKey) MainShellWindow.CapturingPanicKey = false; }, Platform.KeyCapture.CopyWindow);
                if (top is MainShellWindow shell) shell.RefreshQuickRecalHotkeyAfterRebind();
                CoreSettings.Save();
            }, () =>
            {
                _cancelPanicCapture = null;
                _capturingPanicKey = false;
                MainShellWindow.CapturingPanicKey = false;
                SetButtonLabel(BtnPanicKey, IconKind.Key, CoreSettings.Current.PanicKey);
            });
        }

        /// <summary>
        /// One Settings key capture (WPF _isCapturingPanicKey / _isCapturingPauseKey and OnGlobalKeyPressed's
        /// capture branches, MainWindow.xaml.cs:928-964). The next key down is taken through <see cref="Platform.KeyCapture"/>
        /// from the global listener (the Windows hook in any app; on X11 while any X11 client has focus) or from this
        /// window, whichever reports it first; <paramref name="bind"/> runs once on the UI thread with its name.
        /// Lockdown refuses every key and the capture keeps waiting, as WPF. With a global listener, losing the window
        /// does not cancel (WPF's hook still takes the next key); with none, it does, so an abandoned in-window capture
        /// cannot hold the panic key back. The page closing always cancels: the section leaves the visual tree, its tab
        /// or the window hides. The window's copy of the press just taken is marked handled for one beat, so it does not
        /// also click the focused button. Returns the cancel.
        /// </summary>
        private Action StartKeyCapture(Platform.KeyCapture.Kind kind, TopLevel top, Action<string> bind, Action cancelled)
        {
            var finished = false;
            IDisposable? watch = null;
            Action<string>? taken = null;   // assigned below: End and OnCancel refer to each other through it
            taken = name => { if (End(keepCopy: true)) bind(name); };
            void OnKey(object? s, KeyEventArgs k)
            {
                var name = k.Key.ToString();
                if (OperatingSystem.IsWindows() && ConditioningControlPanel.Input.VirtualKeys.Of(name) == 0) return;
                if (Platform.KeyCapture.Offer(name, Platform.KeyCapture.Route.Window)) k.Handled = true;
            }
            void OnCancel(object? s, EventArgs a)
            {
                if (!End(keepCopy: false)) return;
                Platform.KeyCapture.Disarm(kind, taken!);
                cancelled();
            }
            void OnVisibility() { if (!IsEffectivelyVisible) OnCancel(null, EventArgs.Empty); }
            bool End(bool keepCopy)
            {
                if (finished) return false;
                finished = true;
                watch?.Dispose();
                if (top is Window w) w.Deactivated -= OnCancel;
                // After a take, the window's copy of that press stays the capture's for one beat.
                if (keepCopy) DispatcherTimer.RunOnce(() => top.RemoveHandler(KeyDownEvent, OnKey), Platform.KeyCapture.CopyWindow);
                else top.RemoveHandler(KeyDownEvent, OnKey);
                return true;
            }
            Platform.KeyCapture.Arm(kind, taken);
            top.AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
            if (!Platform.KeyCapture.GlobalListenerLive() && top is Window window) window.Deactivated += OnCancel;
            watch = EffectiveVisibility.Watch(this, OnVisibility);
            return () => OnCancel(null, EventArgs.Empty);
        }

        /// <summary>True while the Pause key button waits for its key (WPF _isCapturingPauseKey); the
        /// pause press path (Win32Input.OnPauseKeyDown) stays quiet meanwhile, as WPF's early return.</summary>
        internal static bool CapturingPauseKey { get; set; }
        private bool _capturingPauseKey;

        private void PaintPauseKey()
        {
            if (string.IsNullOrEmpty(CoreSettings.Current.PauseKey)) SetButtonLabel(BtnPauseKey, Loc.Get("btn_pause_key_unbound"));
            else SetButtonLabel(BtnPauseKey, IconKind.Pause, CoreSettings.Current.PauseKey);
        }

        /// <summary>
        /// WPF BtnPauseKey_Click (MainWindow.UiUpdates.cs:2429) + the capture branch of
        /// OnGlobalKeyPressed (MainWindow.xaml.cs:949-964): "Press any key...", the next key, in any app,
        /// becomes the Pause key and Escape CLEARS it, saved at once as WPF (<see cref="StartKeyCapture"/>).
        /// As WPF, the panic handler refuses while capturing (MainShellWindow.HandlePanicKeyPress), so the
        /// unbinding Escape never panics.
        /// </summary>
        private void BtnPauseKey_Click(object? sender, RoutedEventArgs e)
        {
            // A second click while waiting would arm a second capture (same guard as the panic key).
            if (_capturingPauseKey || TopLevel.GetTopLevel(this) is not { } top) return;
            _capturingPauseKey = true;
            CapturingPauseKey = true;
            SetButtonLabel(BtnPauseKey, "Press any key...");
            _cancelPauseCapture = StartKeyCapture(Platform.KeyCapture.Kind.Pause, top, name =>
            {
                _cancelPauseCapture = null;
                _capturingPauseKey = false;
                CoreSettings.Current.PauseKey = ConditioningControlPanel.Input.VirtualKeys.Of(name) == ConditioningControlPanel.Input.VirtualKeys.Escape ? "" : name;
                CoreSettings.Save();
                PaintPauseKey();
                Log.Information("Pause key changed to: {Key}",
                    string.IsNullOrEmpty(CoreSettings.Current.PauseKey) ? "(unbound)" : CoreSettings.Current.PauseKey);
                // The hook's copy of this same press must not pause a video: clear a beat later.
                DispatcherTimer.RunOnce(() => { if (!_capturingPauseKey) CapturingPauseKey = false; }, Platform.KeyCapture.CopyWindow);
                if (top is MainShellWindow shell) shell.RefreshQuickRecalHotkeyAfterRebind();
            }, () =>
            {
                _cancelPauseCapture = null;
                _capturingPauseKey = false;
                CapturingPauseKey = false;
                PaintPauseKey();
            });
        }

        // =====================================================================================
        //  the chat shortcut (MainWindow.SessionIO.cs BtnChatShortcut_Click / RefreshChatShortcutLabel)
        // =====================================================================================

        /// <summary>
        /// Paints the row's pill with the combo actually stored. The label is a bare literal in the
        /// XAML, not a <c>{loc:Str}</c>, so assigning .Text here is safe - and it has to be code
        /// rather than a binding because the value is composed from two settings strings.
        /// </summary>
        private void RefreshChatShortcutLabel() =>
            TxtChatShortcutLabelDevices.Text = AvatarTubeWindow.FormatChatShortcut();

        /// <summary>WPF MainWindow.SessionIO.cs:1213 BtnChatShortcut_Click, shared with the Companion pill.</summary>
        private async void BtnChatShortcut_Click(object? sender, RoutedEventArgs e)
        {
            if (TopLevel.GetTopLevel(this) is MainShellWindow shell) await shell.RebindChatShortcutAsync();
        }

        /// <summary>WPF MainWindow.SessionIO.cs:1403 BtnCameraShortcut_Click, shared with the Companion pill.</summary>
        private async void BtnCameraShortcut_Click(object? sender, RoutedEventArgs e)
        {
            if (TopLevel.GetTopLevel(this) is MainShellWindow shell) await shell.RebindCameraShortcutAsync();
        }
    }
}
