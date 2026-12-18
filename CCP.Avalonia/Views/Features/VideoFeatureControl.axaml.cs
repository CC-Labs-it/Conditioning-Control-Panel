using System;
using System.ComponentModel;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.UI;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Features
{
    /// <summary>
    /// Mandatory Video panel, ported from the WPF head, settings logic restored against
    /// <see cref="CoreSettings"/>. Every toggle and slider round-trips the AppSettings property
    /// the WPF original wrote and saves, including the min/max duration clamp that keeps the
    /// queue from being trapped empty.
    ///
    /// <para>The WPF <c>SettingsHook</c>/<c>ISettingsRebindable</c> pair is inlined: a cloud
    /// restore SWAPS the settings instance, so the PropertyChanged subscription is tracked by
    /// instance and re-pointed on <c>SettingsService.CurrentReplaced</c>.</para>
    ///
    /// <para>The three dialogs are real, against this head's ports: the strict-lock double
    /// confirm (<see cref="WarningDialog.ShowDoubleWarningAsync"/>), the attention-pool editor
    /// (<see cref="TextEditorDialog"/>) and the target-style editor
    /// (<see cref="AttentionTargetEditorDialog"/>). Avalonia's ShowDialog is async and needs an
    /// owner Window, so the two handlers that show one are <c>async void</c> and no-op when the
    /// control has no window (the headless render path).</para>
    /// </summary>
    public partial class VideoFeatureControl : UserControl
    {
        private bool _isLoading = true;
        private bool _monitorPopulating; // guards the monitor combo while it is rebuilt

        public VideoFeatureControl()
        {
            // InitializeComponent, not AvaloniaXamlLoader.Load: only the generated one assigns the
            // x:Name fields, and everything below reads them.
            InitializeComponent();
            SuperBoxMain.Body = global::ConditioningControlPanel.Avalonia.Controls.Super.SuperPageRows.LightsDown();   // the gold box's own rows (WPF SuperRows)
            _heroWash = VideoHeroArt.Background;
            _sideWash = VideoSideArtPlate.Background; // 7.4.5: art parked in the preview card's Tag

            ChkEnable.IsCheckedChanged += ChkEnable_Changed;
            CmbMonitor.DropDownOpened += (_, _) => PopulateMonitors();
            CmbMonitor.SelectionChanged += CmbMonitor_Changed;
            BuildMercyItems();
            ChkMercy.IsCheckedChanged += ChkMercy_Changed;
            CmbMercyAfter.SelectionChanged += CmbMercyAfter_Changed;
            SliderPerHour.ValueChanged += SliderPerHour_Changed;
            ChkStrict.IsCheckedChanged += ChkStrict_Changed;
            CmbAppearance.SelectionChanged += CmbAppearance_Changed;
            SliderFloatingSize.ValueChanged += (_, _) =>
            {
                if (_isLoading) return;
                CoreSettings.Current.MandatoryVideoFloatingSizePercent = (int)Math.Round(SliderFloatingSize.Value);
                TxtFloatingSize.Text = CoreSettings.Current.MandatoryVideoFloatingSizePercent + "%";
                CoreSettings.Save();
            };
            for (int n = 1; n <= ConditioningControlPanel.Services.Video.MandatoryVideoPresentation.MaxWindows; n++)
                CmbFloatingCount.Items.Add(new ComboBoxItem { Content = n.ToString(), Tag = n });
            SliderFloatingSpeed.ValueChanged += (_, _) =>
            {
                if (_isLoading) return;
                CoreSettings.Current.MandatoryVideoFloatingSpeedPercent = (int)Math.Round(SliderFloatingSpeed.Value);
                TxtFloatingSpeed.Text = CoreSettings.Current.MandatoryVideoFloatingSpeedPercent + "%";
                CoreSettings.Save();
            };
            CmbFloatingCount.SelectionChanged += (_, _) =>
            {
                if (_isLoading || CmbFloatingCount.SelectedItem is not ComboBoxItem { Tag: int count }) return;
                CoreSettings.Current.MandatoryVideoFloatingCount = count;
                CoreSettings.Save();
            };
            ChkFloatingTogether.IsCheckedChanged += (_, _) =>
            {
                if (_isLoading) return;
                CoreSettings.Current.MandatoryVideoFloatingTogether = ChkFloatingTogether.IsChecked == true;
                CoreSettings.Save();
            };
            ChkFloatingKeepSound.IsCheckedChanged += (_, _) =>
            {
                if (_isLoading) return;
                CoreSettings.Current.MandatoryVideoFloatingKeepSound = ChkFloatingKeepSound.IsChecked == true;
                CoreSettings.Save();
            };
            // WPF main #6819: read when the next video starts; a video already playing keeps what it did.
            ChkQuietInApp.IsCheckedChanged += (_, _) =>
            {
                if (_isLoading) return;
                var on = ChkQuietInApp.IsChecked == true;
                CoreSettings.Current.MandatoryVideoQuietInAppAudio = on;
                RowQuietMode.IsVisible = on;
                CoreSettings.Save();
            };
            CmbQuietMode.SelectionChanged += (_, _) =>
            {
                if (_isLoading || CmbQuietMode.SelectedItem is not ComboBoxItem { Tag: string mode }) return;
                if (CoreSettings.Current.MandatoryVideoQuietMode == mode) return;
                CoreSettings.Current.MandatoryVideoQuietMode = mode;
                CoreSettings.Save();
            };
            // WPF Lab.cs:640-647 / 726-732: greyed while a Lockdown forces Strict Lock, given back on exit.
            Windows.MainShellWindow.HoldWhileLockdown(ChkStrict, () => ConditioningControlPanel.Services.LockdownStrictHold.HoldsNow);
            SliderVideoMinDur.ValueChanged += SliderVideoMinDur_Changed;
            SliderVideoMaxDur.ValueChanged += SliderVideoMaxDur_Changed;
            ChkVideoLoopShort.IsCheckedChanged += (_, _) =>
            {
                if (_isLoading) return;
                CoreSettings.Current.MandatoryVideoLoopShortClips = ChkVideoLoopShort.IsChecked == true;
                CoreSettings.Save();
            };
            ChkVideoFillShort.IsCheckedChanged += (_, _) =>
            {
                if (_isLoading) return;
                CoreSettings.Current.MandatoryVideoFillShortWithOthers = ChkVideoFillShort.IsChecked == true;
                CoreSettings.Save();
            };
            ChkVideoCutRandomStart.IsCheckedChanged += (_, _) =>
            {
                if (_isLoading) return;
                CoreSettings.Current.VideoCutRandomStart = ChkVideoCutRandomStart.IsChecked ?? true;
                CoreSettings.Save();
            };
            ChkMiniGame.IsCheckedChanged += ChkMiniGame_Changed;
            ChkReplayFailedCheck.IsCheckedChanged += (_, _) =>
            {
                if (_isLoading) return;
                CoreSettings.Current.MandatoryVideoReplayAfterFailedCheck = ChkReplayFailedCheck.IsChecked == true;
                CoreSettings.Save();
            };
            SliderTargets.ValueChanged += SliderTargets_Changed;
            ChkRandomize.IsCheckedChanged += ChkRandomize_Changed;
            SliderDuration.ValueChanged += SliderDuration_Changed;
            SliderTargetSize.ValueChanged += SliderTargetSize_Changed;
            ChkVideoGazeClick.IsCheckedChanged += ChkVideoGazeClick_Changed;
            BtnManageAttention.Click += BtnManageAttention_Click;
            BtnAttentionStyle.Click += BtnAttentionStyle_Click;
            BtnTestVideo.Click += BtnTestVideo_Click;

            LoadFromSettings();
        }

        // ---- settings instance tracking (WPF: SettingsHook + ISettingsRebindable) --------------

        private AppSettings? _hooked;

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (CoreSettings.Service is { } svc) svc.CurrentReplaced += OnCurrentReplaced;
            LocalizationManager.Instance.LanguageChanged += OnLanguageChanged;
            CoreMods.ModChanged += OnModChanged;
            ApplyFeatureArt();
            RebindToCurrentSettings();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (CoreSettings.Service is { } svc) svc.CurrentReplaced -= OnCurrentReplaced;
            LocalizationManager.Instance.LanguageChanged -= OnLanguageChanged;
            CoreMods.ModChanged -= OnModChanged;
            ClearFeatureArt();
            Unhook();
            base.OnDetachedFromVisualTree(e);
        }

        private Bitmap? _heroArt, _sideArt;
        private readonly IBrush? _heroWash, _sideWash; // the authored plates, restored on detach

        private void OnModChanged(object? sender, ModPackage mod) => Dispatcher.UIThread.Post(() =>
        {
            if (_hooked != null) ApplyFeatureArt();
        });

        private void ApplyFeatureArt()
        {
            // WPF Features/VideoFeatureControl.xaml.cs:563-586, .xaml:18/403: decode, paint, mod repaint.
            Paint(VideoHeroArt, ref _heroArt, 480, true);
            Paint(VideoSideArtPlate, ref _sideArt, 800, false);
        }

        private static void Paint(Border plate, ref Bitmap? previous, int width, bool hero)
        {
            var art = Helpers.ModArt.TryLoad("features/mandatory_videos.png", width);
            if (art == null) return; // WPF null resolve keeps the authored plate standing.
            plate.Background = new ImageBrush(art)
            {
                Stretch = Stretch.UniformToFill,
                AlignmentX = hero ? AlignmentX.Right : AlignmentX.Center,
                Opacity = hero ? 0.9 : 1,
            };
            previous?.Dispose();
            previous = art;
        }

        private void ClearFeatureArt()
        {
            VideoHeroArt.Background = _heroWash;
            VideoSideArtPlate.Background = _sideWash;
            _heroArt?.Dispose(); _sideArt?.Dispose();
            _heroArt = _sideArt = null;
        }

        private void OnCurrentReplaced() => Dispatcher.UIThread.Post(RebindToCurrentSettings);

        private void RebindToCurrentSettings()
        {
            Unhook();
            _hooked = CoreSettings.Current;
            _hooked.PropertyChanged += OnSettingsPropertyChanged;
            BuildMercyItems();   // WPF MercyRow.Rebind -> BuildItems: the "after N fails" text follows the language
            LoadFromSettings();
        }

        private void OnLanguageChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(RebindToCurrentSettings);

        private void BuildMercyItems()
        {
            var was = _isLoading;
            _isLoading = true;
            try
            {
                CmbMercyAfter.Items.Clear();
                for (var n = AppSettings.MercyAfterFailsMin; n <= AppSettings.MercyAfterFailsMax; n++)
                    CmbMercyAfter.Items.Add(new ComboBoxItem { Content = Loc.GetF("setting_mercy_after_n", n), Tag = n });
            }
            finally { _isLoading = was; }
        }

        private void Unhook()
        {
            if (_hooked != null) _hooked.PropertyChanged -= OnSettingsPropertyChanged;
            _hooked = null;
        }

        private void LoadFromSettings()
        {
            var s = CoreSettings.Current;
            _isLoading = true;
            try
            {
                ChkEnable.IsChecked = s.MandatoryVideosEnabled;
                SliderPerHour.Value = s.VideosPerHour;
                TxtPerHour.Text = s.VideosPerHour.ToString();
                ChkStrict.IsChecked = s.StrictLockEnabled;
                SliderVideoMinDur.Value = s.VideoMinDurationSeconds;
                TxtVideoMinDur.Text = FormatDuration(s.VideoMinDurationSeconds);
                SliderVideoMaxDur.Value = s.VideoMaxDurationSeconds;
                TxtVideoMaxDur.Text = FormatDuration(s.VideoMaxDurationSeconds);
                ChkVideoLoopShort.IsChecked = s.MandatoryVideoLoopShortClips;
                ChkVideoFillShort.IsChecked = s.MandatoryVideoFillShortWithOthers;
                // WPF 7.4.7 VideoFeatureControl.xaml.cs:69-74 (ccp-bugs #1813): loop and fill work on full-screen
                // videos only, so both rows grey out while Floating is the pick and the note under each stays up.
                // View only, the saved settings are never written. The rows carry it: SessionLock owns the toggles.
                bool minFillEditable = ConditioningControlPanel.Services.Video.MandatoryVideoPresentation.MinFillEditable(s.MandatoryVideoFloating);
                RowVideoLoopShort.IsEnabled = RowVideoFillShort.IsEnabled = minFillEditable;
                RowVideoLoopShort.Opacity = RowVideoFillShort.Opacity = minFillEditable ? 1.0 : 0.5;
                ChkVideoCutRandomStart.IsChecked = s.VideoCutRandomStart;
                ChkVideoCutRandomStart.IsEnabled = s.VideoMaxDurationSeconds > 0;
                ChkReplayFailedCheck.IsChecked = s.MandatoryVideoReplayAfterFailedCheck;
                // WPF VideoFeatureControl.xaml.cs:70-78: floating videos have no mini game, so it reads as off and
                // its rows grey out while Floating is the pick. Only the view changes, never the saved setting.
                ChkMiniGame.IsChecked = ConditioningControlPanel.Services.Video.MandatoryVideoPresentation.MiniGameShownOn(s.AttentionChecksEnabled, s.MandatoryVideoFloating);
                bool miniGameEditable = ConditioningControlPanel.Services.Video.MandatoryVideoPresentation.MiniGameEditable(s.MandatoryVideoFloating);
                // The parents carry the grey-out: SessionLock owns the toggle's own IsEnabled.
                RowMiniGame.IsEnabled = SectionMiniGame.IsEnabled = miniGameEditable;
                RowMiniGame.Opacity = SectionMiniGame.Opacity = miniGameEditable ? 1.0 : 0.5;
                TxtMiniGameFloatNote.IsVisible = !miniGameEditable;
                SliderTargets.Value = s.AttentionDensity;
                TxtTargets.Text = s.AttentionDensity.ToString();
                ChkRandomize.IsChecked = s.RandomizeAttentionTargets;
                SliderDuration.Value = s.AttentionLifespan;
                TxtDuration.Text = s.AttentionLifespan.ToString();
                SliderTargetSize.Value = s.AttentionSize;
                TxtTargetSize.Text = s.AttentionSize.ToString();
                ChkVideoGazeClick.IsChecked = s.VideoGazeClickEnabled;
                PopulateMonitors();
                // Full screen first (the default). Rebuilt on every load so the names follow the language.
                CmbAppearance.Items.Clear();
                CmbAppearance.Items.Add(new ComboBoxItem { Content = Loc.Get("video_appearance_fullscreen"), Tag = false });
                CmbAppearance.Items.Add(new ComboBoxItem { Content = Loc.Get("video_appearance_floating"), Tag = true });
                CmbAppearance.SelectedIndex = s.MandatoryVideoFloating ? 1 : 0;
                TxtAppearanceNote.IsVisible = s.MandatoryVideoFloating;
                FloatingExtraRows.IsVisible = FloatingSizeRow.IsVisible = TxtFloatingNoChecks.IsVisible = s.MandatoryVideoFloating;
                SliderFloatingSpeed.Value = s.MandatoryVideoFloatingSpeedPercent;
                TxtFloatingSpeed.Text = s.MandatoryVideoFloatingSpeedPercent + "%";
                CmbFloatingCount.SelectedIndex = s.MandatoryVideoFloatingCount - 1;
                ChkFloatingTogether.IsChecked = s.MandatoryVideoFloatingTogether;
                ChkFloatingKeepSound.IsChecked = s.MandatoryVideoFloatingKeepSound;
                ChkQuietInApp.IsChecked = s.MandatoryVideoQuietInAppAudio;
                RowQuietMode.IsVisible = s.MandatoryVideoQuietInAppAudio;
                CmbQuietMode.Items.Clear();
                CmbQuietMode.Items.Add(new ComboBoxItem { Content = Loc.Get("video_quiet_mode_pause"), Tag = ConditioningControlPanel.Services.Audio.VideoAudioQuiet.ModePause });
                CmbQuietMode.Items.Add(new ComboBoxItem { Content = Loc.Get("video_quiet_mode_lower"), Tag = ConditioningControlPanel.Services.Audio.VideoAudioQuiet.ModeLower });
                CmbQuietMode.SelectedIndex = ConditioningControlPanel.Services.Audio.VideoAudioQuiet.ModeFor(true, s.MandatoryVideoQuietMode)
                    == ConditioningControlPanel.Services.Audio.VideoQuietMode.Lower ? 1 : 0;
                SliderFloatingSize.Value = s.MandatoryVideoFloatingSizePercent;
                TxtFloatingSize.Text = s.MandatoryVideoFloatingSizePercent + "%";
                ChkMercy.IsChecked = s.MercySystemEnabled;
                CmbMercyAfter.IsVisible = s.MercySystemEnabled;
                foreach (var obj in CmbMercyAfter.Items)
                    if (obj is ComboBoxItem { Tag: int n } it && n == s.MercyAfterFails) { CmbMercyAfter.SelectedItem = it; break; }
                // WPF: never hide a changed setting - open the fold when a row inside is off its default.
                if (s.VideoTargetMonitor != MonitorTarget.FollowGlobal || !s.MercySystemEnabled
                    || s.MercyAfterFails != AppSettings.MercyAfterFailsDefault)
                    FoldMore.IsOpen = true;
            }
            finally { _isLoading = false; }
        }

        private static string FormatDuration(int seconds)
        {
            if (seconds <= 0) return Loc.Get("chaster_switch_off");
            if (seconds < 60) return $"{seconds}s";
            var m = seconds / 60;
            var rem = seconds % 60;
            return rem == 0 ? $"{m}m" : $"{m}m {rem}s";
        }

        private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(AppSettings.MandatoryVideosEnabled) ||
                e.PropertyName == nameof(AppSettings.VideosPerHour) ||
                e.PropertyName == nameof(AppSettings.StrictLockEnabled) ||
                e.PropertyName == nameof(AppSettings.VideoMinDurationSeconds) ||
                e.PropertyName == nameof(AppSettings.VideoMaxDurationSeconds) ||
                e.PropertyName == nameof(AppSettings.VideoCutRandomStart) ||
                e.PropertyName == nameof(AppSettings.MandatoryVideoLoopShortClips) ||
                e.PropertyName == nameof(AppSettings.MandatoryVideoFillShortWithOthers) ||
                e.PropertyName == nameof(AppSettings.AttentionChecksEnabled) ||
                e.PropertyName == nameof(AppSettings.MandatoryVideoReplayAfterFailedCheck) ||
                e.PropertyName == nameof(AppSettings.AttentionDensity) ||
                e.PropertyName == nameof(AppSettings.RandomizeAttentionTargets) ||
                e.PropertyName == nameof(AppSettings.AttentionLifespan) ||
                e.PropertyName == nameof(AppSettings.AttentionSize) ||
                e.PropertyName == nameof(AppSettings.VideoGazeClickEnabled) ||
                e.PropertyName == nameof(AppSettings.MandatoryVideoFloatingSizePercent) ||
                e.PropertyName == nameof(AppSettings.MandatoryVideoFloatingSpeedPercent) ||
                e.PropertyName == nameof(AppSettings.MandatoryVideoFloatingCount) ||
                e.PropertyName == nameof(AppSettings.MandatoryVideoFloatingTogether) ||
                e.PropertyName == nameof(AppSettings.MandatoryVideoFloatingKeepSound) ||
                e.PropertyName == nameof(AppSettings.MandatoryVideoQuietInAppAudio) ||
                e.PropertyName == nameof(AppSettings.MandatoryVideoQuietMode) ||
                e.PropertyName == nameof(AppSettings.MandatoryVideoReplayAfterFailedCheck) ||
                e.PropertyName == nameof(AppSettings.MandatoryVideoFloating) ||
                e.PropertyName == nameof(AppSettings.VideoTargetMonitor) ||
                e.PropertyName == nameof(AppSettings.MercySystemEnabled) ||
                e.PropertyName == nameof(AppSettings.MercyAfterFails))
            {
                Dispatcher.UIThread.Post(LoadFromSettings);
            }
        }

        /// <summary>WPF CmbAppearance_Changed: read at the next video's start; a video already playing stays as it is.</summary>
        private void CmbAppearance_Changed(object? sender, SelectionChangedEventArgs e)
        {
            if (_isLoading || CmbAppearance.SelectedItem is not ComboBoxItem { Tag: bool floating }) return;
            var s = CoreSettings.Current;
            if (s.MandatoryVideoFloating == floating) return;
            s.MandatoryVideoFloating = floating;
            FloatingExtraRows.IsVisible = FloatingSizeRow.IsVisible = TxtFloatingNoChecks.IsVisible = TxtAppearanceNote.IsVisible = floating;
            CoreSettings.Save();
        }

        // -- Display monitor picker (ccp-bugs #1154; WPF VideoFeatureControl.xaml.cs, Pink filter recipe) --

        /// <summary>Rebuild the dropdown and select the saved <see cref="AppSettings.VideoTargetMonitor"/>.
        /// A saved index that no longer exists shows "Default" WITHOUT writing back, so the pick
        /// survives a reconnect.</summary>
        private void PopulateMonitors()
        {
            int saved = CoreSettings.Current.VideoTargetMonitor;
            _monitorPopulating = true;
            try
            {
                CmbMonitor.Items.Clear();
                CmbMonitor.Items.Add(new ComboBoxItem { Content = Loc.Get("monitor_target_default"), Tag = MonitorTarget.FollowGlobal });
                CmbMonitor.Items.Add(new ComboBoxItem { Content = Loc.Get("monitor_target_all"), Tag = MonitorTarget.All });

                var screens = ScreenList.Enumerate(this);
                string monitorLabel = Loc.Get("monitor_label");
                string primaryMarker = Loc.Get("monitor_primary_marker");
                for (int i = 0; i < screens.Count; i++)
                {
                    var b = screens[i].Bounds;
                    string prefix = screens[i].IsPrimary ? primaryMarker + ", " : "";
                    CmbMonitor.Items.Add(new ComboBoxItem { Content = $"{monitorLabel} {i + 1} ({prefix}{b.Width}x{b.Height})", Tag = i });
                }

                ComboBoxItem? match = null;
                foreach (var obj in CmbMonitor.Items)
                    if (obj is ComboBoxItem it && it.Tag is int t && t == saved) { match = it; break; }
                CmbMonitor.SelectedItem = match ?? (CmbMonitor.Items.Count > 0 ? CmbMonitor.Items[0] : null);
            }
            finally { _monitorPopulating = false; }
        }

        // -- Mercy (ccp-bugs #1145; WPF Features/MercyRow.xaml.cs) --

        private void ChkMercy_Changed(object? sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            var s = CoreSettings.Current;
            s.MercySystemEnabled = ChkMercy.IsChecked ?? false;
            CmbMercyAfter.IsVisible = s.MercySystemEnabled;
            CoreSettings.Save();
        }

        private void CmbMercyAfter_Changed(object? sender, SelectionChangedEventArgs e)
        {
            if (_isLoading) return;
            if (CmbMercyAfter.SelectedItem is not ComboBoxItem { Tag: int n }) return;
            CoreSettings.Current.MercyAfterFails = n;
            CoreSettings.Save();
        }

        private void CmbMonitor_Changed(object? sender, SelectionChangedEventArgs e)
        {
            if (_monitorPopulating || _isLoading) return;
            if (CmbMonitor.SelectedItem is not ComboBoxItem item || item.Tag is not int target) return;
            var s = CoreSettings.Current;
            if (s.VideoTargetMonitor == target) return;
            // Read at the next video's start; a video already playing stays where it is.
            s.VideoTargetMonitor = target;
            CoreSettings.Save();
        }

        private void ChkVideoGazeClick_Changed(object? sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            CoreSettings.Current.VideoGazeClickEnabled = ChkVideoGazeClick.IsChecked ?? false;
            CoreSettings.Save();
        }

        private void SliderVideoMinDur_Changed(object? sender, RangeBaseValueChangedEventArgs e)
        {
            if (_isLoading) return;
            var s = CoreSettings.Current;
            var v = (int)e.NewValue;
            TxtVideoMinDur.Text = FormatDuration(v);
            s.VideoMinDurationSeconds = v;
            // Keep max >= min when both are non-zero, so the user can't trap the queue empty.
            if (s.VideoMaxDurationSeconds > 0 && v > 0 && s.VideoMaxDurationSeconds < v)
            {
                s.VideoMaxDurationSeconds = v;
                SliderVideoMaxDur.Value = v;
                TxtVideoMaxDur.Text = FormatDuration(v);
            }
            CoreSettings.Save();
        }

        private void SliderVideoMaxDur_Changed(object? sender, RangeBaseValueChangedEventArgs e)
        {
            if (_isLoading) return;
            var s = CoreSettings.Current;
            var v = (int)e.NewValue;
            TxtVideoMaxDur.Text = FormatDuration(v);
            s.VideoMaxDurationSeconds = v;
            // Keep min <= max when both are non-zero.
            if (s.VideoMinDurationSeconds > 0 && v > 0 && s.VideoMinDurationSeconds > v)
            {
                s.VideoMinDurationSeconds = v;
                SliderVideoMinDur.Value = v;
                TxtVideoMinDur.Text = FormatDuration(v);
            }
            CoreSettings.Save();
        }

        private void ChkEnable_Changed(object? sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            CoreSettings.Current.MandatoryVideosEnabled = ChkEnable.IsChecked ?? false;
            CoreSettings.Save();

            // Live-apply: start/stop the video service if the engine is running.
            CoreEngine.ApplyLive("video", CoreSettings.Current.MandatoryVideosEnabled);
        }

        private void SliderPerHour_Changed(object? sender, RangeBaseValueChangedEventArgs e)
        {
            if (_isLoading) return;
            var v = (int)e.NewValue;
            TxtPerHour.Text = v.ToString();
            CoreSettings.Current.VideosPerHour = v;
            CoreSettings.Save();
        }

        /// <summary>
        /// Strict lock is the one setting on this panel that can trap the user, so enabling it
        /// costs a double confirm. A refusal reverts the box under the loading guard, as on WPF -
        /// the revert is itself a programmatic set and must not re-enter this handler.
        /// </summary>
        private async void ChkStrict_Changed(object? sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            var on = ChkStrict.IsChecked ?? false;
            // WPF: a Lockdown forcing Strict Lock holds this toggle (#1282, LockdownStrictHold): put the tick back.
            if (ConditioningControlPanel.Services.LockdownStrictHold.RefusesNow(on))
            {
                _isLoading = true;
                ChkStrict.IsChecked = CoreSettings.Current.StrictLockEnabled;
                _isLoading = false;
                return;
            }
            if (on && TopLevel.GetTopLevel(this) is Window owner)
            {
                var confirmed = await WarningDialog.ShowDoubleWarningAsync(owner,
                    Loc.Get("setting_strict_lock"),
                    "• You will NOT be able to skip or close videos\n" +
                    "• Videos MUST be watched to completion\n" +
                    "• The only way out is the panic key (if enabled)\n" +
                    "• This can be very intense and restrictive");

                if (!confirmed)
                {
                    _isLoading = true;
                    ChkStrict.IsChecked = false;
                    _isLoading = false;
                    return;
                }
            }

            CoreSettings.Current.StrictLockEnabled = on;
            CoreSettings.Save();
        }

        private void ChkMiniGame_Changed(object? sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            CoreSettings.Current.AttentionChecksEnabled = ChkMiniGame.IsChecked ?? false;
            CoreSettings.Save();
        }

        private void SliderTargets_Changed(object? sender, RangeBaseValueChangedEventArgs e)
        {
            if (_isLoading) return;
            var v = (int)e.NewValue;
            TxtTargets.Text = v.ToString();
            CoreSettings.Current.AttentionDensity = v;
            CoreSettings.Save();
        }

        private void ChkRandomize_Changed(object? sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            CoreSettings.Current.RandomizeAttentionTargets = ChkRandomize.IsChecked ?? false;
            CoreSettings.Save();
        }

        private void SliderDuration_Changed(object? sender, RangeBaseValueChangedEventArgs e)
        {
            if (_isLoading) return;
            var v = (int)e.NewValue;
            TxtDuration.Text = v.ToString();
            CoreSettings.Current.AttentionLifespan = v;
            CoreSettings.Save();
        }

        private void SliderTargetSize_Changed(object? sender, RangeBaseValueChangedEventArgs e)
        {
            if (_isLoading) return;
            var v = (int)e.NewValue;
            TxtTargetSize.Text = v.ToString();
            CoreSettings.Current.AttentionSize = v;
            CoreSettings.Save();
        }

        private async void BtnManageAttention_Click(object? sender, RoutedEventArgs e)
        {
            if (TopLevel.GetTopLevel(this) is not Window owner) return;
            var s = CoreSettings.Current;
            var dialog = new TextEditorDialog("Attention Targets", s.AttentionPool);
            if (await dialog.ShowDialogSafe<bool?>(owner) == true && dialog.ResultData != null)
            {
                s.AttentionPool = dialog.ResultData;
                CoreSettings.Save();
                Log.Information("Attention pool updated: {Count} items", dialog.ResultData.Count);
            }
        }

        private async void BtnAttentionStyle_Click(object? sender, RoutedEventArgs e)
        {
            if (TopLevel.GetTopLevel(this) is not Window owner) return;
            await new AttentionTargetEditorDialog().ShowDialogSafe(owner);
        }

        /// <summary>The last Test click's run, so a test can await it instead of yielding (P57).</summary>
        internal Task TestVideoRun { get; private set; } = Task.CompletedTask;

        private void BtnTestVideo_Click(object? sender, RoutedEventArgs e) => TestVideoRun = ShowTestFailure(TestVideoAsync());

        private static readonly HashSet<MessageDialog> TestErrors = new();

        internal static void CloseTestErrorsForPanic()
        {
            foreach (var dialog in TestErrors.ToArray()) dialog.Close();
        }

        // WPF Features/VideoFeatureControl.xaml.cs:530-533: report Test errors with one OK.
        private async Task ShowTestFailure(Task run)
        {
            try { await run; }
            catch (Exception ex)
            {
                Log.Error(ex, "Error in BtnTestVideo_Click");
                if (TopLevel.GetTopLevel(this) is not Window owner) return;
                var dialog = new MessageDialog(Loc.Get("title_error"), Loc.GetF("msg_error_triggering_video_0", ex.Message), showCancel: false, icon: MessageIcon.Error);
                TestErrors.Add(dialog);
                try { await dialog.ShowDialogSafe(owner); }
                finally { TestErrors.Remove(dialog); }
            }
        }

        private static async Task<bool> ConfirmForTestAsync(Window owner, string title, string message)
        {
            var dialog = new MessageDialog(title, message, showCancel: true, okText: Loc.Get("btn_yes"), cancelText: Loc.Get("btn_no"), icon: MessageIcon.Question);   // WPF :521,:542 YesNo + Question
            TestErrors.Add(dialog);
            try { return await dialog.ShowDialogSafe<bool?>(owner) == true; }
            finally { TestErrors.Remove(dialog); }
        }
        private static void ForceResetVideoAndInteractions(ConditioningControlPanel.Services.MandatoryVideoScheduler video)
        {
            video.ForceCleanup();
            Overlays.MandatoryVideoOverlay.Instance.CloseMessages();
            if (ConditioningControlPanel.Services.LockdownService.Current?.IsActive != true && !CoreSettings.Current.BubbleCountStrictLock)
                CoreEngine.BubbleCount?.ForceCleanup();
            Windows.MainShellWindow.Current?.EndWebVideoTakeover();
            ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared.ForceEnd("autonomy-force-end");
            Windows.LockCardWindow.ForceResetInteractionQueue();
        }
        private async Task TestVideoAsync()
        {
            // WPF VideoFeatureControl.xaml.cs:484-528: floating add/replace, stuck-video reset, then queue conflict reset.
            if (CoreEngine.Video is not { } video) return;
            if (video.IsPlaying && video.TryFloatingTestTrigger()) return;
            if (video.IsPlaying)
            {
                if (TopLevel.GetTopLevel(this) is not Window owner) return;
                if (!await ConfirmForTestAsync(owner, "Video Playing",
                        "A video appears to be playing.\n\nIf you don't see a video, it may be stuck. Click Yes to force reset and try again.")) return;
                Serilog.Log.Warning("User requested force reset of stuck video state");
                ForceResetVideoAndInteractions(video);
            }
            var active = Windows.LockCardWindow.ActiveInteractionName;
            if ((active != null || Windows.LockCardWindow.HasPendingInteraction) && TopLevel.GetTopLevel(this) is Window promptOwner)
            {
                if (!await ConfirmForTestAsync(promptOwner, Loc.Get("title_please_wait"),
                        Loc.GetF("msg_another_interaction_in_progress_0", active ?? Windows.LockCardWindow.FirstPendingInteractionName ?? "Interaction"))) return;
                ForceResetVideoAndInteractions(video);
            }
            // WPF: past the checks the slot is free, so the clip starts now rather than queueing (#6381). A strict card or
            // Lockdown that the reset above deliberately kept still holds the slot: then the clip queues as before.
            if (Windows.LockCardWindow.ActiveInteractionName == null && !Windows.LockCardWindow.HasPendingInteraction)
                Windows.LockCardWindow.RunUnqueued(() => video.Trigger(userInitiated: true));
            else video.Trigger(userInitiated: true);
        }
    }
}
