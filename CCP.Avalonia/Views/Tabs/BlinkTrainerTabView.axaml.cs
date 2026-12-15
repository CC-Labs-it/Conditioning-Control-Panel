using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Lab.GazeMinigame;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Webcam;
using Serilog;
using VlcMedia = LibVLCSharp.Shared.Media;
using VlcPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace ConditioningControlPanel.Avalonia.Views.Tabs
{
    /// <summary>
    /// BLINK TRAINER tab, ported from the WPF head. On WPF these handlers hop to
    /// <c>MainWindow.BlinkTrainer.cs</c>; here the view owns the parts that need no camera:
    /// the tab-show refresh (<c>MainWindow.TabNavigation.cs RefreshBlinkTrainerTab</c>), the demo
    /// stage loop, the premium gate, the status row (decided by Core <see cref="BlinkTrainerState"/>,
    /// which WPF also calls), the folder library and the session settings editors.
    /// </summary>
    public partial class BlinkTrainerTabView : UserControl
    {
        private static readonly IBrush Amber = new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0xD0, 0x80));
        private static readonly IBrush Green = new ImmutableSolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80));
        private static readonly IBrush Red = new ImmutableSolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));

        private DispatcherTimer? _demoTimer;
        private DispatcherTimer? _tick;
        private bool _liveSubscribed;
        private string? _liveLast;
        private readonly List<Bitmap> _liveBitmaps = new();
        private List<Bitmap>? _demoAssets;
        private int _demoIndex;
        private bool _demoUsingA = true;
        private Action? _statusAction;
        private string? _statusActionKey, _consentKey;
        private string[]? _cardFolders;
        private bool _cardVideos;
        private string? _cardLanguage;
        private IBrush? _cardPink;

        /// <summary>The status row's current state; read by tests and by nothing else yet.</summary>
        internal BlinkTrainerStatusState StatusState { get; private set; }

        public BlinkTrainerTabView()
        {
            InitializeComponent(); // generated: fills the x:Name fields (AvaloniaXamlLoader.Load would not)
            Helpers.ModArt.BindFeaturePlates(this, "features/blink_trainer.png", HeroArt, SideArt);

            // WPF BlinkTrainerTabView.xaml:332: the gated zone is Left-aligned yet fills its slot up
            // to MaxWidth 940; Avalonia's Left sizes to content, so the slot width is written here.
            if (BlinkTrainerGatedZone.Parent is Control zoneSlot)
                zoneSlot.SizeChanged += (_, e) => BlinkTrainerGatedZone.Width = Math.Min(940, e.NewSize.Width);

            // WPF fades with a 200ms QuadraticEase InOut storyboard per swap.
            foreach (var img in new[] { BlinkTrainerStageImageA, BlinkTrainerStageImageB })
                img.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(200), Easing = new QuadraticEaseInOut() } };

            // WPF listens on PreviewMouseLeftButtonDown; Slider handles the bubbling press itself.
            foreach (var s in new[] { SliderBlinkTrainerDurationNew, SliderBlinkTrainerOpacityNew })
                s.AddHandler(PointerPressedEvent, BlinkTrainerSlider_DragStart, RoutingStrategies.Tunnel);

            BlinkTrainerStatusAction.Click += (_, _) => _statusAction?.Invoke();


            // WPF ShowTab: RefreshBlinkTrainerTab on entry, StopBlinkTrainerDemoLoop on exit.
            PropertyChanged += (_, e) =>
            {
                if (e.Property != IsVisibleProperty) return;
                if (IsVisible) Refresh(); else Park();
            };

            EventHandler<Models.PatreonTier> tier = (_, _) => PostEntitlement();
            Services.ProviderSubscription? patreon = null, substar = null;
            // WPF HookBlinkTrainerService: one fan-out for session and tracker state.
            AttachedToVisualTree += (_, _) =>
            {
                patreon = Platform.AccountSeed.Patreon; substar = Platform.AccountSeed.SubscribeStar;
                if (patreon != null) patreon.TierChanged += tier;
                if (substar != null) substar.TierChanged += tier;
                Platform.AccountSeed.GraceClosed += PostEntitlement;
                RepaintEntitlement();
                BlinkTrainerSession.StateChanged += OnSessionStateChanged;
                Platform.WebcamTracker.Instance.StateChanged += OnSessionStateChanged;
                RefreshWebcamStatus();
            };
            DetachedFromVisualTree += (_, _) =>
            {
                if (patreon != null) patreon.TierChanged -= tier;
                if (substar != null) substar.TierChanged -= tier;
                Platform.AccountSeed.GraceClosed -= PostEntitlement;
                BlinkTrainerSession.StateChanged -= OnSessionStateChanged;
                Platform.WebcamTracker.Instance.StateChanged -= OnSessionStateChanged;
                Park();
            };
        }

        private void PostEntitlement() => Dispatcher.UIThread.Post(() => { if (VisualRoot != null) RepaintEntitlement(); });
        internal void RepaintEntitlement()
        {
            RefreshGate();
            RefreshStatusRow();
            ApplyStageMode();
        }

        /// <summary>A hidden or detached page does no work (P01/P07): no demo loop, no live blink
        /// subscription, no stage video decoding, no countdown tick. Showing it again re-runs Refresh.</summary>
        private void Park()
        {
            StopDemoLoop();
            if (_liveSubscribed) { Platform.WebcamTracker.Instance.OnBlink -= OnStagePreviewBlink; _liveSubscribed = false; }
            _liveImageSeq++;   // a still decoding now must not land on a parked page
            StopStageVideo();
            SyncTick();
        }

        internal void RefreshWebcamStatus() => Helpers.WebcamStatusPresentation.Paint(this,
            "WebcamStatusChipBlinkTrainerDot", "TxtWebcamStatusChipBlinkTrainer", Platform.WebcamTracker.Instance.State);

        /// <summary>WPF BlinkTrainerTick runs while a session runs; here only while the page shows too.</summary>
        private void SyncTick()
        {
            if (BlinkTrainerSession.IsRunning && IsVisible && VisualRoot != null)
                _tick ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, (_, _) => Tick());
            else { _tick?.Stop(); _tick = null; }
        }

        internal bool CountdownTicking => _tick != null;

        /// <summary>WPF OnBlinkTrainerServiceStateChanged: countdown timer, status row, stage mode.</summary>
        private void OnSessionStateChanged()
        {
            try
            {
                SyncTick();
                RefreshWebcamStatus();
                RefreshTrackerButton();
                RefreshStatusRow();
                ApplyStageMode();
            }
            catch (Exception ex) { Log.Warning(ex, "BlinkTrainer state refresh failed"); }
        }

        /// <summary>WPF BlinkTrainerTick: the Running text counts down.</summary>
        private void Tick()
        {
            if (!BlinkTrainerSession.IsRunning || StatusState != BlinkTrainerStatusState.Running) return;
            var rem = BlinkTrainerSession.Remaining;
            BlinkTrainerStatusText.Text = Loc.GetF("blink_trainer_status_running", rem.ToString(rem.TotalHours >= 1 ? @"h\:mm\:ss" : @"mm\:ss"));
        }

        internal void Refresh()
        {
            try
            {
                var s = CoreSettings.Current;
                // A programmatic set raises Changed, which writes back the value just read - as on
                // WPF. The markup defaults never land: XAML assigns Value before ValueChanged is hooked
                // (BlinkTrainerTabLiveTests proves a saved 42 survives construction).
                {
                    ToggleBlinkTrainerIncludeVideos.IsChecked = s.BlinkTrainerIncludeVideos;
                    SliderBlinkTrainerDurationNew.Value = s.BlinkTrainerDurationMinutes;
                    TxtBlinkTrainerDurationValue.Text = $"{s.BlinkTrainerDurationMinutes} min";
                    SliderBlinkTrainerOpacityNew.Value = s.BlinkTrainerOpacity;
                    TxtBlinkTrainerOpacityValue.Text = $"{s.BlinkTrainerOpacity}%";
                    ApplyOpacityFill(s.BlinkTrainerOpacity);
                    SetMixModeSelection(s.BlinkTrainerMixImages);
                }

                RebuildFolderCards();
                RefreshTrackerButton();
                RefreshWebcamColumn();
                RefreshGate();
                RefreshStatusRow();
                ApplyStageMode();
                SyncTick();
            }
            catch (Exception ex) { Log.Warning(ex, "RefreshBlinkTrainerTab failed"); }
        }

        // ---- gate + stage ----------------------------------------------------------------

        private void RefreshGate()
        {
            bool premium = CoreEntitlement.HasPremium;
            BlinkTrainerGate.IsVisible = !premium;
            PremiumGateFx.Attach(BlinkTrainerGate);   // WPF MainWindow.BlinkTrainer.cs:289
            BlinkTrainerGatedContent.IsEnabled = premium;
            BlinkTrainerStageActions.IsEnabled = premium;
        }

        /// <summary>WPF DetermineBlinkTrainerStageMode + ApplyBlinkTrainerStageMode: non-premium always
        /// sees the demo; a running session or consent + folders is live, which parks the stage blank
        /// (ResetBlinkTrainerStageForLive) and swaps it on every real blink.</summary>
        private void ApplyStageMode()
        {
            if (!IsVisible) { Park(); return; }   // Refresh re-applies on show
            var s = CoreSettings.Current;
            bool live = CoreEntitlement.HasPremium
                && (BlinkTrainerSession.IsRunning || (WebcamConsent.IsCurrent(s) && s.BlinkTrainerFolders.Count > 0));
            if (!live)
            {
                if (_liveSubscribed) { Platform.WebcamTracker.Instance.OnBlink -= OnStagePreviewBlink; _liveSubscribed = false; }
                _liveImageSeq++;   // WPF :414: a live still decoding now must not land on the demo
                StopStageVideo();
                StartDemoLoop();
                return;
            }
            if (_liveSubscribed) return;   // LivePreview <-> LiveSession is a no-op, as on WPF
            StopDemoLoop();
            SetOpacityNow(BlinkTrainerStageImageA, 0);
            SetOpacityNow(BlinkTrainerStageImageB, 0);
            _demoUsingA = true;
            _liveLast = null;
            Platform.WebcamTracker.Instance.OnBlink += OnStagePreviewBlink;
            _liveSubscribed = true;
        }

        internal bool LivePreview => _liveSubscribed;

        private BlinkTrainerAssetPool? _livePool;
        private string _livePoolToken = "";

        /// <summary>WPF GetOrBuildBlinkTrainerLivePool: rebuilt only when the folders or the videos toggle change.</summary>
        internal BlinkTrainerAssetPool LivePool(Models.AppSettings s)
        {
            var token = string.Join("|", s.BlinkTrainerFolders) + "::" + s.BlinkTrainerIncludeVideos;
            if (_livePool == null || _livePoolToken != token) { _livePool = BlinkTrainerAssetPool.Build(s.BlinkTrainerFolders, s.BlinkTrainerIncludeVideos); _livePoolToken = token; }
            return _livePool;
        }

        /// <summary>Bumped by every live swap, so a decode that lands after a newer blink (or a video
        /// pick, or leaving live) is dropped instead of covering it (WPF MainWindow.BlinkTrainer.cs:529).</summary>
        private int _liveImageSeq;

        /// <summary>The still decode in flight, or null; tests pump the dispatcher until it lands.</summary>
        internal Task? LiveDecode { get; private set; }

        /// <summary>WPF OnBlinkTrainerStagePreviewBlink + ApplyBlinkTrainerLiveImage / ApplyBlinkTrainerLiveVideo:
        /// a hard-cut swap, or a muted looping video over both images. The still decodes OFF the UI
        /// thread (WPF cdda883ac, ccp-bugs #1512: an inline decode held the UI 0.6-1 s per blink).</summary>
        internal void OnStagePreviewBlink()
        {
            try
            {
                var s = CoreSettings.Current;
                var path = LivePool(s).PickRandom(_liveLast);
                if (path == null) return;
                _liveLast = path;
                var seq = ++_liveImageSeq;
                if (BlinkTrainerAssetPool.IsVideo(path)) { ShowStageVideo(path); return; }
                LiveDecode = ApplyLiveImageAsync(path, seq);
            }
            catch (Exception ex) { Log.Warning(ex, "OnBlinkTrainerStagePreviewBlink failed"); }
        }

        private async Task ApplyLiveImageAsync(string path, int seq)
        {
            Bitmap bmp;
            try { bmp = await Task.Run(() => new Bitmap(path)); }
            catch (Exception ex) { Log.Warning(ex, "BlinkTrainer live image load failed for {Path}", path); return; }
            if (seq != _liveImageSeq || !_liveSubscribed) { bmp.Dispose(); return; }
            try
            {
                StopStageVideo();
                var incoming = _demoUsingA ? BlinkTrainerStageImageB : BlinkTrainerStageImageA;
                var outgoing = _demoUsingA ? BlinkTrainerStageImageA : BlinkTrainerStageImageB;
                // Two live frames at most: the one fading out and the new one.
                if (incoming.Source is Bitmap old && _liveBitmaps.Remove(old)) { incoming.Source = null; old.Dispose(); }
                _liveBitmaps.Add(bmp);
                incoming.Source = bmp;
                SetOpacityNow(incoming, 1);
                SetOpacityNow(outgoing, 0);
                _demoUsingA = !_demoUsingA;
            }
            catch (Exception ex) { Log.Warning(ex, "BlinkTrainer live image swap failed"); }
        }

        private VlcPlayer? _stagePlayer;
        private VlcMedia? _stageMedia;
        private Platform.VlcFrameSink? _stageSink;

        /// <summary>The video the stage is playing, or null. Read by tests.</summary>
        internal string? StageVideoPath { get; private set; }

        /// <summary>WPF ApplyBlinkTrainerLiveVideo: both images hidden, the video on top, muted and
        /// looped (WPF MediaEnded -> Position 0 -> Play) until the next blink swaps it.</summary>
        private void ShowStageVideo(string path)
        {
            StopStageVideo();
            SetOpacityNow(BlinkTrainerStageImageA, 0);
            SetOpacityNow(BlinkTrainerStageImageB, 0);
            StageVideoPath = path;
            BlinkTrainerStageVideo.Opacity = 1;
            var vlc = Platform.LibVlcAudio.Shared;
            if (vlc == null) { Log.Warning("BlinkTrainer: LibVLC unavailable - stage cannot play {Path}", path); return; }
            _stagePlayer = new VlcPlayer(vlc) { EnableHardwareDecoding = true, Mute = true };
            _stageSink = new Platform.VlcFrameSink(_stagePlayer, () => _stageMedia,
                bmp => BlinkTrainerStageVideo.Source = bmp, () => BlinkTrainerStageVideo.InvalidateVisual());
            _stageMedia = new VlcMedia(vlc, path, LibVLCSharp.Shared.FromType.FromPath);
            _stageMedia.AddOption(LibVlcSilence.NoAudioOption);
            _stageMedia.AddOption(":input-repeat=65535");
            _stagePlayer.Play(_stageMedia);
        }

        private void StopStageVideo()
        {
            if (StageVideoPath == null && _stagePlayer == null) return;
            StageVideoPath = null;
            BlinkTrainerStageVideo.Opacity = 0;
            BlinkTrainerStageVideo.Source = null;
            if (_stagePlayer != null)
            {
                try { _stagePlayer.Stop(); } catch (Exception ex) { Log.Debug(ex, "stage video stop"); }   // joins the decoder thread
                try { _stagePlayer.Dispose(); } catch (Exception ex) { Log.Debug(ex, "stage video dispose"); }
            }
            _stagePlayer = null;
            try { _stageMedia?.Dispose(); } catch (Exception ex) { Log.Debug(ex, "stage media dispose"); }
            _stageMedia = null;
            _stageSink?.Free();
            _stageSink = null;
        }

        internal bool DemoRunning => _demoTimer != null;

        private void StartDemoLoop()
        {
            if (_demoTimer != null) return;
            if (_demoAssets == null)
            {
                _demoAssets = Enumerable.Range(1, 4)
                    .Select(i => Helpers.ModArt.TryLoad($"BlinkTrainer/Demo/demo_{i:00}.png"))
                    .OfType<Bitmap>().OrderBy(_ => Random.Shared.Next()).ToList();
            }
            if (_demoAssets.Count == 0) { Log.Warning("BlinkTrainer: demo loop skipped — no demo assets loaded"); return; }

            _demoIndex = 0;
            _demoUsingA = true;
            BlinkTrainerStageImageA.Source = _demoAssets[0];
            SetOpacityNow(BlinkTrainerStageImageA, 1);
            BlinkTrainerStageImageB.Source = null;
            SetOpacityNow(BlinkTrainerStageImageB, 0);

            _demoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.0) };
            _demoTimer.Tick += (_, _) => AdvanceDemo();
            _demoTimer.Start();
        }

        private void StopDemoLoop()
        {
            _demoTimer?.Stop();
            _demoTimer = null;
        }

        internal void AdvanceDemo()
        {
            if (_demoAssets is not { Count: > 0 }) return;
            _demoIndex = (_demoIndex + 1) % _demoAssets.Count;
            var incoming = _demoUsingA ? BlinkTrainerStageImageB : BlinkTrainerStageImageA;
            var outgoing = _demoUsingA ? BlinkTrainerStageImageA : BlinkTrainerStageImageB;
            incoming.Source = _demoAssets[_demoIndex];
            incoming.Opacity = 1;
            outgoing.Opacity = 0;
            _demoUsingA = !_demoUsingA;
        }

        /// <summary>A hard set, like WPF's BeginAnimation(null) + assign: no 200ms fade.</summary>
        private static void SetOpacityNow(Image img, double value)
        {
            var t = img.Transitions;
            img.Transitions = null;
            img.Opacity = value;
            img.Transitions = t;
        }

        // ---- status row --------------------------------------------------------------------

        private void RefreshStatusRow()
        {
            var s = CoreSettings.Current;
            bool multiMonitor = TopLevel.GetTopLevel(this) is Window w && w.Screens.ScreenCount > 1;
            // WPF HasUsableCalibration: a calibration that knows its monitor.
            bool calibrationUsable = !string.IsNullOrEmpty(Platform.WebcamTracker.Instance.Calibration?.MonitorBounds?.DeviceName);
            StatusState = BlinkTrainerState.Status(BlinkTrainerSession.IsRunning, BlinkTrainerSession.LastError,
                WebcamConsent.IsCurrent(s), s.BlinkTrainerFolders.Count, multiMonitor, calibrationUsable);

            BlinkTrainerStatusDot.Fill = StatusState switch
            {
                BlinkTrainerStatusState.IdleReady => this.FindResource("PinkBrush") as IBrush ?? Brushes.HotPink,
                BlinkTrainerStatusState.Running => Green,
                BlinkTrainerStatusState.Error => Red,
                _ => Amber,
            };
            // WPF ApplyBlinkTrainerStatusState -> SetBlinkTrainerStatusPulse: the dot breathes only while RUNNING.
            (TopLevel.GetTopLevel(this) as Windows.MainShellWindow)?.SetBlinkTrainerStatusPulse(StatusState == BlinkTrainerStatusState.Running);
            BlinkTrainerStatusText.Foreground = StatusState == BlinkTrainerStatusState.Error ? Red
                : this.FindResource("TextMutedBrush") as IBrush ?? Brushes.Gray;
            if (StatusState is BlinkTrainerStatusState.Running or BlinkTrainerStatusState.Error)
            {
                BlinkTrainerStatusText.ClearValue(TextBlock.TextProperty);   // drop the {loc} binding first
                BlinkTrainerStatusText.Text = BlinkTrainerSession.LastError;   // WPF passes the error through as-is
                Tick();
            }
            else BindLoc(BlinkTrainerStatusText, StatusState switch
            {
                BlinkTrainerStatusState.NeedsConsent => "blink_trainer_status_needs_consent",
                BlinkTrainerStatusState.NeedsFolders => "blink_trainer_status_needs_folders",
                BlinkTrainerStatusState.NeedsCalibration => "blink_trainer_status_needs_calibration",
                _ => "blink_trainer_status_ready",
            });
            switch (StatusState)
            {
                case BlinkTrainerStatusState.NeedsConsent: WireStatusAction("blink_trainer_consent_grant", GrantConsent); break;
                case BlinkTrainerStatusState.NeedsFolders: WireStatusAction("blink_trainer_add_folder", () => BtnBlinkTrainerAddFolderCard_Click(null, new RoutedEventArgs())); break;
                case BlinkTrainerStatusState.NeedsCalibration: WireStatusAction("blink_trainer_calibration_btn", () => BtnBlinkTrainerCalibrate_Click(null, new RoutedEventArgs())); break;
                default: WireStatusAction(null, null); break;
            }
            // WPF SetStartButtonState: off only while consent or folders are missing; Stop while running.
            BtnBlinkTrainerStartSession.IsEnabled = StatusState is not (BlinkTrainerStatusState.NeedsConsent or BlinkTrainerStatusState.NeedsFolders);
            if (BtnBlinkTrainerStartSession.Content is TextBlock label)
                BindLoc(label, BlinkTrainerSession.IsRunning ? "blink_trainer_stop_session" : "blink_trainer_start_session");
        }

        private void WireStatusAction(string? key, Action? action)
        {
            _statusAction = action;
            BlinkTrainerStatusAction.IsVisible = key != null;
            // Keep the bound label while its key is unchanged (the binding follows language changes):
            // replacing Content re-templates the button on every refresh.
            if (key != null && _statusActionKey != key)
            {
                BlinkTrainerStatusAction.Content = BindLoc(new TextBlock(), key);
                _statusActionKey = key;
            }
        }

        private static TextBlock BindLoc(TextBlock tb, string key)
        {
            tb.Bind(TextBlock.TextProperty, new Binding($"[{key}]") { Source = LocalizationManager.Instance, Mode = BindingMode.OneWay });
            return tb;
        }

        private async void GrantConsent()
        {
            if (TopLevel.GetTopLevel(this) is not Window owner) return;
            await new Dialogs.WebcamConsentDialog().ShowDialogSafe(owner);
            Refresh();
        }

        /// <summary>WPF RefreshBlinkTrainerWebcamColumn's consent card and calibration line.</summary>
        private void RefreshWebcamColumn()
        {
            bool consented = WebcamConsent.IsCurrent(CoreSettings.Current);
            BlinkTrainerConsentCard.Background = new SolidColorBrush(consented ? Color.FromArgb(0x1A, 0x4A, 0xDE, 0x80) : Color.FromArgb(0x1A, 0xFF, 0xD0, 0x80));
            BlinkTrainerConsentCard.BorderBrush = consented ? Green : Amber;
            BlinkTrainerConsentStatus.Key = consented ? "blink_trainer_consent_granted" : "blink_trainer_consent_required";
            var consentKey = consented ? "blink_trainer_consent_manage" : "blink_trainer_consent_grant";
            if (_consentKey != consentKey)
            {
                BtnBlinkTrainerManageConsent.Content = BindLoc(new TextBlock { FontSize = 11 }, consentKey);
                _consentKey = consentKey;
            }
            BtnBlinkTrainerRevokeConsent.IsVisible = consented;
            var cal = Platform.WebcamTracker.Instance.Calibration;
            if (cal?.MonitorBounds?.DeviceName is { Length: > 0 } device)
            {
                BlinkTrainerCalibrationStatus.ClearValue(TextBlock.TextProperty);   // drop the {loc} binding first
                BlinkTrainerCalibrationStatus.Text = Loc.GetF("blink_trainer_calibration_calibrated_format", device);
            }
            else BindLoc(BlinkTrainerCalibrationStatus, cal == null ? "blink_trainer_calibration_none" : "blink_trainer_calibration_outdated");
            // WPF fans out to the Deeper card once, after its own card (MainWindow.BlinkTrainer.cs:1339-1341).
            (TopLevel.GetTopLevel(this) as Windows.MainShellWindow)?.Named<DeeperTabView>("DeeperTab")?.RefreshWebcamColumn();
        }

        // ---- folder library ----------------------------------------------------------------

        private void RebuildFolderCards()
        {
            var s = CoreSettings.Current;
            var folders = s.BlinkTrainerFolders.ToArray();
            var pink = this.FindResource("PinkBrush") as IBrush ?? Brushes.HotPink;
            var language = LocalizationManager.Instance.CurrentLanguage;
            if (_cardFolders != null && _cardFolders.SequenceEqual(folders) &&
                _cardVideos == s.BlinkTrainerIncludeVideos && _cardLanguage == language &&
                ReferenceEquals(_cardPink, pink))
            {
                for (int i = 0; i < folders.Length; i++)
                    UpdateFolderCount((TextBlock)((Border)BlinkTrainerFolderCardsHost.Children[i]).Tag!, folders[i], s.BlinkTrainerIncludeVideos);
                return;
            }
            BlinkTrainerFolderCardsHost.Children.Clear();
            _cardFolders = null;
            foreach (var folder in folders)
                BlinkTrainerFolderCardsHost.Children.Add(BuildFolderCard(folder, s.BlinkTrainerIncludeVideos));
            _cardFolders = folders;
            _cardVideos = s.BlinkTrainerIncludeVideos;
            _cardLanguage = language;
            _cardPink = pink;
        }

        private Border BuildFolderCard(string folder, bool includeVideos)
        {
            var pink = this.FindResource("PinkBrush") as IBrush ?? Brushes.HotPink;
            var rest = new SolidColorBrush(Color.FromRgb(0xFF, 0x69, 0xB4), 0.3);
            var muted = this.FindResource("TextMutedBrush") as IBrush ?? Brushes.Gray;

            var info = new StackPanel();
            info.Children.Add(new TextBlock
            {
                Text = BlinkTrainerState.FolderDisplayName(folder), Foreground = Brushes.White,
                FontWeight = FontWeight.Medium, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
                [ToolTip.TipProperty] = folder,
            });
            var count = new TextBlock { FontSize = 11, Margin = new Thickness(0, 2, 0, 0) };
            UpdateFolderCount(count, folder, includeVideos);
            info.Children.Add(count);

            var remove = new Button
            {
                Content = new IconGlyph { Kind = IconKind.Dismiss, Size = 14 }, Background = Brushes.Transparent,
                BorderThickness = new Thickness(0), Foreground = muted, Padding = new Thickness(6, 0),
                Cursor = new Cursor(StandardCursorType.Hand), VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top,
                Tag = folder,
            };
            remove.Click += BtnBlinkTrainerRemoveFolderCard_Click;
            Grid.SetColumn(remove, 1);

            var card = new Border
            {
                CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.FromArgb(0x11, 0, 0, 0)),
                BorderBrush = rest, BorderThickness = new Thickness(1), Padding = new Thickness(10, 8),
                Margin = new Thickness(0, 0, 0, 8), Tag = count,
                Child = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { info, remove } },
            };
            card.PointerEntered += (_, _) => card.BorderBrush = pink;
            card.PointerExited += (_, _) => card.BorderBrush = rest;
            return card;
        }

        private void UpdateFolderCount(TextBlock count, string folder, bool includeVideos)
        {
            var line = BlinkTrainerState.FolderCountLine(AssetPack.FromFolder(folder), includeVideos);
            var muted = this.FindResource("TextMutedBrush") as IBrush ?? Brushes.Gray;
            count.Text = line ?? Loc.Get("blink_trainer_folder_empty_or_invalid");
            count.Foreground = line == null ? (this.FindResource("TextDimBrush") as IBrush ?? muted) : muted;
        }

        private async void BtnBlinkTrainerAddFolderCard_Click(object? sender, RoutedEventArgs e)
        {
            try
            {
                if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } sp) return;
                var picked = await sp.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Pick a folder of images / GIFs for Blink Trainer" });
                AddFolder(picked.FirstOrDefault()?.TryGetLocalPath());
            }
            catch (Exception ex) { Log.Warning(ex, "BtnBlinkTrainerAddFolderCard_Click failed"); }
        }

        internal void AddFolder(string? folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) return;
            var s = CoreSettings.Current;
            if (s.BlinkTrainerFolders.Any(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase))) return;
            s.BlinkTrainerFolders.Add(folder);
            CoreSettings.Save();
            AfterFoldersChanged();
        }

        private void BtnBlinkTrainerRemoveFolderCard_Click(object? sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not string folder) return;
            CoreSettings.Current.BlinkTrainerFolders.RemoveAll(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase));
            CoreSettings.Save();
            AfterFoldersChanged();
        }

        private void AfterFoldersChanged()
        {
            RebuildFolderCards();
            RefreshStatusRow();
            ApplyStageMode();
        }

        // ---- session settings --------------------------------------------------------------

        private void ToggleBlinkTrainerIncludeVideos_Changed(object? sender, RoutedEventArgs e)
        {
            var s = CoreSettings.Current;
            bool v = ToggleBlinkTrainerIncludeVideos.IsChecked == true;
            if (s.BlinkTrainerIncludeVideos == v) return;
            s.BlinkTrainerIncludeVideos = v;
            CoreSettings.Save();
            RebuildFolderCards();
        }

        // WPF writes the value and does not Save here; the next save (or exit) persists it.
        private void SliderBlinkTrainerDurationNew_Changed(object? sender, RangeBaseValueChangedEventArgs e)
        {
            int v = (int)Math.Round(e.NewValue);
            TxtBlinkTrainerDurationValue.Text = $"{v} min";
            CoreSettings.Current.BlinkTrainerDurationMinutes = v;
        }

        private void SliderBlinkTrainerOpacityNew_Changed(object? sender, RangeBaseValueChangedEventArgs e)
        {
            int v = (int)Math.Round(e.NewValue);
            TxtBlinkTrainerOpacityValue.Text = $"{v}%";
            ApplyOpacityFill(v);
            CoreSettings.Current.BlinkTrainerOpacity = v;
        }

        private void SliderBlinkTrainerOpacityNew_Loaded(object? sender, RoutedEventArgs e)
            => ApplyOpacityFill((int)Math.Round(SliderBlinkTrainerOpacityNew.Value));

        /// <summary>WPF H.7: the opacity slider's fill fades with its value, 1-100 -> 0.109-1.0.</summary>
        private void ApplyOpacityFill(int value)
        {
            var track = global::Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(SliderBlinkTrainerOpacityNew).OfType<Track>().FirstOrDefault();
            if (track?.DecreaseButton is { } fill) fill.Opacity = Math.Clamp(value, 1, 100) / 100.0 * 0.9 + 0.1;
        }

        private void BlinkTrainerSlider_DragStart(object? sender, PointerPressedEventArgs e) => ScaleLabel(sender, 1.15, 100, new global::ConditioningControlPanel.Avalonia.Theme.BackEaseOutAmplitude { Amplitude = 0.6 });   // WPF MainWindow.BlinkTrainer.cs:1159
        private void BlinkTrainerSlider_DragEnd(object? sender, PointerReleasedEventArgs e) => ScaleLabel(sender, 1.0, 150, new QuadraticEaseOut());
        private void BlinkTrainerSlider_LostCapture(object? sender, PointerCaptureLostEventArgs e) => ScaleLabel(sender, 1.0, 150, new QuadraticEaseOut());

        private void ScaleLabel(object? slider, double to, int ms, Easing easing)
        {
            var label = slider == SliderBlinkTrainerDurationNew ? TxtBlinkTrainerDurationValue
                : slider == SliderBlinkTrainerOpacityNew ? TxtBlinkTrainerOpacityValue : null;
            if (label?.RenderTransform is not ScaleTransform st) return;
            var d = TimeSpan.FromMilliseconds(ms);
            st.Transitions = new Transitions
            {
                new DoubleTransition { Property = ScaleTransform.ScaleXProperty, Duration = d, Easing = easing },
                new DoubleTransition { Property = ScaleTransform.ScaleYProperty, Duration = d, Easing = easing },
            };
            st.ScaleX = st.ScaleY = to;
        }

        private void BlinkTrainerMixOptionSame_Click(object? sender, PointerReleasedEventArgs e) => SetMixMode(false);
        private void BlinkTrainerMixOptionMix_Click(object? sender, PointerReleasedEventArgs e) => SetMixMode(true);

        private void SetMixMode(bool isMix)
        {
            if (!BlinkTrainerGatedContent.IsEnabled) return; // WPF: a disabled panel gets no mouse input
            var s = CoreSettings.Current;
            if (s.BlinkTrainerMixImages != isMix) { s.BlinkTrainerMixImages = isMix; CoreSettings.Save(); }
            SetMixModeSelection(isMix);
        }

        /// <summary>Selected option: full pink border + a pink 16px glow at 0.6; the other clear.</summary>
        private void SetMixModeSelection(bool isMix)
        {
            var pink = this.FindResource("PinkBrush") as IBrush ?? Brushes.HotPink;
            foreach (var (b, on) in new[] { (BlinkTrainerMixOptionSame, !isMix), (BlinkTrainerMixOptionMix, isMix) })
            {
                b.BorderBrush = on ? pink : Brushes.Transparent;
                b.BoxShadow = on ? BoxShadows.Parse("0 0 16 0 #99FF69B4") : default;
            }
        }

        private void BtnBlinkTrainerGateUnlock_Click(object? sender, RoutedEventArgs e)
            => (TopLevel.GetTopLevel(this) as Windows.MainShellWindow)?.OpenAppSettingsSection("account");

        private void BtnOpenDeviceSettings_Click(object? sender, RoutedEventArgs e)
            => (TopLevel.GetTopLevel(this) as Windows.MainShellWindow)?.OpenDeviceSettings();

        /// <summary>WPF: the same consent dialog both ways (grant, or review when granted).</summary>
        internal void BtnBlinkTrainerManageConsent_Click(object? sender, RoutedEventArgs e) => GrantConsent();

        /// <summary>WPF BtnBlinkTrainerRevokeConsent_Click: confirm (Cancel default), then
        /// WebcamTrackingService.RevokeConsent in full (Platform.WebcamTracker.RevokeConsent: stop,
        /// delete the calibration file, clear consent, turn the webcam features off).</summary>
        internal async void BtnBlinkTrainerRevokeConsent_Click(object? sender, RoutedEventArgs e)
        {
            try
            {
                if (TopLevel.GetTopLevel(this) is not Window owner) return;
                if (!await Dialogs.MessageDialog.ConfirmAsync(owner, Loc.Get("blink_trainer_consent_revoke_confirm_title"),
                        Loc.Get("blink_trainer_consent_revoke_confirm_body"), defaultToCancel: true, icon: Dialogs.MessageIcon.Warning)) return;
                RevokeConsent();
            }
            catch (Exception ex) { Log.Warning(ex, "BtnBlinkTrainerRevokeConsent_Click failed"); }
        }

        internal void RevokeConsent()
        {
            Platform.WebcamTracker.RevokeConsent();   // what CoreWebcam.RevokeConsent is seeded with
            Refresh();
        }

        /// <summary>WPF BtnBlinkTrainerCalibrate_Click (MainWindow.BlinkTrainer.cs:1320): straight to the
        /// window, which says so when tracking is not running.</summary>
        internal async void BtnBlinkTrainerCalibrate_Click(object? sender, RoutedEventArgs e)
        {
            try
            {
                if (TopLevel.GetTopLevel(this) is not Window owner) return;
                await Windows.WebcamCalibrationWindow.ShowDialogWithRecalibrate(owner);
                Refresh();
            }
            catch (Exception ex) { Log.Warning(ex, "BtnBlinkTrainerCalibrate_Click failed"); }
        }

        /// <summary>WPF BtnBlinkTrainerQuickRecal_Click (MainWindow.BlinkTrainer.cs:1334): consent when
        /// stale, refuse without a calibration, start tracking if off (say so if that fails), run the
        /// one-dot recal, stop again only if started here.</summary>
        internal async void BtnBlinkTrainerQuickRecal_Click(object? sender, RoutedEventArgs e)
        {
            try
            {
                if (TopLevel.GetTopLevel(this) is not Window owner) return;
                var tracker = Platform.WebcamTracker.Instance;
                if (!WebcamConsent.IsCurrent(CoreSettings.Current))
                {
                    await new Dialogs.WebcamConsentDialog().ShowDialogSafe(owner);
                    if (!WebcamConsent.IsCurrent(CoreSettings.Current)) { Refresh(); return; }
                }
                if (tracker.Calibration == null)
                {
                    await Dialogs.MessageDialog.ShowAsync(owner, Loc.Get("blink_trainer_quick_recal_needs_full_title"),
                        Loc.Get("blink_trainer_quick_recal_needs_full_body"), Dialogs.MessageIcon.Information);
                    return;
                }
                bool startedHere = false;
                if (!tracker.IsRunning)
                {
                    if (!await tracker.StartAsync())
                    {
                        await Dialogs.MessageDialog.ShowAsync(owner, Loc.Get("blink_trainer_quick_recal_start_failed_title"),
                            Loc.GetF("blink_trainer_quick_recal_start_failed_body", tracker.State), Dialogs.MessageIcon.Warning);   // WPF MainWindow.BlinkTrainer.cs:1418
                        Refresh();
                        return;
                    }
                    startedHere = true;
                }
                var quickRecal = new Windows.WebcamQuickRecalWindow();
                Windows.WebcamCalibrationWindow.PlaceOnCalibratedScreen(quickRecal, owner);
                await quickRecal.ShowFullscreenDialogSafe<bool?>(owner);
                if (startedHere) await tracker.StopAsync();
                Refresh();
            }
            catch (Exception ex) { Log.Warning(ex, "Blink Trainer quick recal failed"); }
        }

        /// <summary>WPF BtnBlinkTrainerStartSession_Click: stop if running; else bring the tracker up
        /// off the UI thread (only with current consent), then start. A refusal lands in the status
        /// row as Error, as on WPF. The start goes through StartEffect so the Wayland panic shortcut is
        /// bound before the overlay appears.</summary>
        internal async void BtnBlinkTrainerStartSession_Click(object? sender, RoutedEventArgs e)
        {
            // WPF f3f7288bf: handler-level gate; stopping a running session is always allowed.
            if (!BlinkTrainerSession.IsRunning && !TierGate.DemandPremium(Loc.Get("tab_blink_trainer"))) return;
            BtnBlinkTrainerStartSession.IsEnabled = false;   // #743: work is in flight
            try
            {
                if (BlinkTrainerSession.IsRunning) { BlinkTrainerSession.Stop(); return; }
                // Read BEFORE any await: a panic or Stop during the tracker start or the portal bind
                // (up to 30 s) cancels this start.
                var gen = BlinkTrainerSession.Generation;
                var tracker = Platform.WebcamTracker.Instance;
                if (!tracker.IsRunning && WebcamConsent.IsCurrent(CoreSettings.Current)) await tracker.StartAsync();
                if (gen != BlinkTrainerSession.Generation) return;
                Windows.MainShellWindow.StartEffect(() => { if (gen == BlinkTrainerSession.Generation) BlinkTrainerSession.Start(this); });
            }
            catch (Exception ex) { Log.Warning(ex, "Blink Trainer Start handler failed"); }
            finally { OnSessionStateChanged(); }
        }

        private bool _trackerStopInFlight;
        private bool _trackerStopPending;
        private bool _trackerConsentOpen;

        /// <summary>WPF ToggleWebcamTrackingAsync (MainWindow.BlinkTrainer.cs:310): stop if running or
        /// starting; else consent dialog when stale, then start off the UI thread. A failed start is told
        /// by the loading splash, as on WPF.</summary>
        internal async void BtnBlinkTrainerStartStopTracker_Click(object? sender, RoutedEventArgs e)
        {
            if (_trackerStopInFlight || _trackerConsentOpen) return;
            try
            {
                var tracker = Platform.WebcamTracker.Instance;
                if (tracker.IsRunning || tracker.IsStarting)
                {
                    _trackerStopInFlight = true;
                    _trackerStopPending = true;
                    RefreshTrackerButton();
                    try
                    {
                        await tracker.StopAsync();
                        Platform.WebcamTracker.HoldCameraOff(true);
                    }
                    finally
                    {
                        _trackerStopInFlight = false;
                        RefreshTrackerButton();
                    }
                    return;
                }
                if (TopLevel.GetTopLevel(this) is not Window owner) return;
                if (!WebcamConsent.IsCurrent(CoreSettings.Current))
                {
                    _trackerConsentOpen = true;
                    try
                    {
                        var dlg = new Dialogs.WebcamConsentDialog();
                        await dlg.ShowDialogSafe(owner);
                        Refresh();
                        if (!WebcamConsent.IsCurrent(CoreSettings.Current)) return;
                    }
                    finally { _trackerConsentOpen = false; }
                }
                // WPF ToggleWebcamTrackingAsync (:350-353): a failure raises no dialog of its own;
                // the loading splash says why (MainShellWindow.WebcamSplash). While starting, flip
                // the button to "Stop tracker" so clicking again cancels the in-flight camera open.
                _trackerStopPending = false;
                var startTask = tracker.StartAsync();
                RefreshTrackerButton();
                bool started = await startTask;
                if (started) Platform.WebcamTracker.HoldCameraOff(false);
                RefreshTrackerButton();
            }
            catch (Exception ex) { Log.Warning(ex, "Blink Trainer tracker toggle failed"); }
        }

        /// <summary>WPF RefreshBlinkTrainerTrackerButton: the literal label WPF authors untranslated.</summary>
        private void RefreshTrackerButton()
        {
            (TopLevel.GetTopLevel(this) as Windows.MainShellWindow)?.Named<DeeperTabView>("DeeperTab")?.RefreshWebcamColumn();
            var tracker = Platform.WebcamTracker.Instance;
            if (!tracker.IsRunning && !tracker.IsStarting) _trackerStopPending = false;
            BtnBlinkTrainerStartStopTracker.IsEnabled = !_trackerStopInFlight && !(_trackerStopPending && tracker.IsStarting);
            if (BtnBlinkTrainerStartStopTracker.Content is TextBlock tb)
                tb.Text = (tracker.IsRunning || tracker.IsStarting) ? "Stop tracker" : "Start tracker";
        }
    }
}
