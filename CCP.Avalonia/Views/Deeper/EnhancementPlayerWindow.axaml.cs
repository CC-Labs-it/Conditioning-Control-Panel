using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using ShapePath = Avalonia.Controls.Shapes.Path;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services.Deeper;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Deeper
{
    /// <summary>
    /// One row in the player's event log.
    ///
    /// PORTED from the nested <c>EnhancementPlayerWindow.EventLogEntry</c> in
    /// ConditioningControlPanel/Views/Deeper/EnhancementPlayerWindow.Mission3.cs, lifted to the
    /// namespace so <c>x:DataType</c> on the row DataTemplate names it without nested-type syntax.
    /// <c>Visibility OpenInEditorVisibility</c> becomes <c>bool HasRuleId</c>, bound to IsVisible.
    /// </summary>
    public sealed class EventLogEntry
    {
        public enum EventLogCategory { Action, Engine, Error }

        public DateTime Timestamp { get; init; } = DateTime.Now;
        public EventLogCategory Category { get; init; }
        public string Description { get; init; } = "";
        public string? RuleId { get; init; }
        public string? RuleLabel { get; init; }

        public string TimestampDisplay => Timestamp.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

        public IconKind IconGlyph => Category switch
        {
            EventLogCategory.Action => IconKind.Flash,
            EventLogCategory.Engine => IconKind.Settings,
            EventLogCategory.Error => IconKind.Warning,
            _ => IconKind.Circle,
        };

        public IBrush IconBrush => Category switch
        {
            EventLogCategory.Action => Res("DeeperAccentBrush"),
            EventLogCategory.Engine => Res("TextMutedBrush"),
            EventLogCategory.Error => Res("DangerBrush"),
            _ => Brushes.Gray,
        };

        // Action rows render flat; Engine + Error get a faint tinted background so they don't
        // compete with effect-firing rows.
        public IBrush RowBgBrush => Category switch
        {
            EventLogCategory.Engine => Res("DeeperLaneHeaderBrush"),
            EventLogCategory.Error => Res("DeeperLaneHeaderBrush"),
            _ => Brushes.Transparent,
        };

        public IBrush RuleLabelBrush => Res("DeeperAccentSoftBrush");

        // "Open in editor" only makes sense when we know which rule fired. Hidden in v1 since the
        // engine stream doesn't carry the rule id back — see the WPF mission report.
        public bool HasRuleId => !string.IsNullOrEmpty(RuleId);

        private static IBrush Res(string key) =>
            Application.Current is { } app
            && app.TryFindResource(key, out var v) && v is IBrush b
                ? b
                : Brushes.Gray;
    }

    /// <summary>
    /// PORTED from ConditioningControlPanel/Views/Deeper/EnhancementPlayerWindow.xaml.cs AND its
    /// Mission 3 partial (EnhancementPlayerWindow.Mission3.cs) — the WPF class is one type split
    /// across two files; here it is one file, since the view is one view.
    ///
    /// End-user runtime UI for Deeper enhancements: pick media, optionally pick (or auto-discover)
    /// a matching .ccpenh.json, press play.
    ///
    /// <para><b>What is real here.</b> Everything that is view state and drawing: the status pill
    /// state machine, the file context strip, the mini-timeline (region bands, TimeReached rule
    /// pins, playhead, drag-to-seek), the "Now: [region]" overlay, the waveform renderer, the
    /// structured event log with its four filter pills, counts, clear and collapse, and the
    /// transport read-out. Those run off <see cref="_loadedEnhancement"/>, <see cref="_currentSec"/>
    /// and <see cref="_durationSec"/> rather than off the services.</para>
    ///
    /// <para><b>How each WPF dependency is met on this head.</b></para>
    /// <list type="bullet">
    ///   <item><b>Services.</b> Eye tracking runs on this head's WebcamTracker (EnhancementPlayerWindow.Webcam.cs).
    ///         Local audio transport uses DeeperLocalAudio; editor jumps are wired below.
    ///         The library tier and embedded promotion use the shell's one EnhancementLibrary. EnhancementHostService and DeeperFetcher no longer block anything: the host's
    ///         load path is EnhancementSerializer + EnhancementValidator, both public in Core, and
    ///         App.DeeperFetcher IS Core's <c>EnhancementFetcher</c>. Both are wired below. The
    ///         player drives the Core rule engine from its playback clock (EnhancementPlayerWindow.Speak.cs
    ///         TickDeeper binds every action, as WPF EnhancementHostService.cs:190 does): speak cues go to
    ///         SpeakActionDispatcher and every other effect to BrowserEnhancementDispatcher; the webcam
    ///         adapter is seeded in .Webcam.cs.</item>
    ///   <item><b>WebView2.</b> The WPF pane hosted a <c>wv2:WebView2</c> driven through
    ///         <c>CoreWebView2</c>. <see cref="Controls.WebHost"/> covers more of that than the
    ///         first pass assumed: NavigationStarted carries a settable Cancel (so the allowlist
    ///         and the one-shot file:// pin are real) and InvokeScript is ExecuteScriptAsync. ZoomFactor
    ///         is <c>WebHost.SetBrowserZoom</c>; WPF's document-created script is
    ///         <c>BrowserFullscreenScript</c>, run on each loaded page behind its own bound-once guard
    ///         (.Fullscreen.cs); ContainsFullScreenElementChanged is the engine's own signal through the
    ///         platform handle (Platform/WebFullscreenSignal), and exit uses page messages.</item>
    ///   <item>Dark title bars are tinted globally by Win32Window on Windows. Fullscreen uses Avalonia windows.</item>
    /// </list>
    /// </summary>
    public partial class EnhancementPlayerWindow : Window
    {
        // ---- view state that stands in for the services -------------------------------------
        // The WPF window read _player / _host / _videoSource every tick. Those are head services;
        // holding the same three facts as fields lets every drawing path below port unchanged.
        private Enhancement? _loadedEnhancement;
        private string? _loadedFilePath;
        private double _currentSec;
        private double _durationSec;
        private bool _isPlaying;
        private bool _isVideoMode;
        private IDeeperLocalAudio? _localAudio;
        private Action? _audioEnded, _audioFailed;
        private int _videoLoad;
        // Largest video's page rect as viewport fractions (WPF BrowserVideoTimeSource.cs:36,109), for gaze rules.
        private double[] _videoRect = { 0, 0, 1, 1 };
        private static readonly List<EnhancementPlayerWindow> OpenPlayers = new();
        internal static bool IsAnyEnhancementRunning => OpenPlayers.Any(p => p._deeperHost?.IsRunning == true);
        private string? _audioPath;
        private int _audioLoad;
        private bool _audioDurationRemembered;
        internal Action<string?, double> RememberAudioDuration = MediaDurationCache.Remember;
        internal Action<string?, double> RememberVideoDuration = MediaDurationCache.Remember;
        private string? _videoDurationKey;
        private bool _videoDurationRemembered;
        // Tests only: a decode that settles at once keeps the open synchronous.
        internal Func<string, Task<AudioWaveformResult>> LoadWaveformPeaks = AudioWaveformCache.LoadAsync;
        private int _waveformGeneration;
        private AudioWaveformResult? _waveformData;
        private double? _waveformDuration;
        private double? _parsedDuration;
        private (long Size, DateTime Modified)? _waveformFile;
        private bool _closing;


        private readonly Platform.OverlayQuestMinutes _deeperMinutes = new(minutes => App.Achievements?.TrackDeeperMinutes(minutes));
        private DispatcherTimer? _uiTimer;
        private float[]? _peaks;

        // Video clock read-back. See PollVideoTimeAsync. _videoNavigated is the gate on every
        // script call: an engine that exists is not a page that was loaded, and the rejected-
        // MediaSource paths leave the pane up with nothing in it — polling that at 10 Hz is a
        // debug line ten times a second and a Play button that would flip on an empty view.
        private bool _pollInFlight;
        private bool _pollDisabled;
        private bool _videoNavigated;

        // One per window so EnhancementFetcher's per-session cache is worth having; disposed in
        // Window_Closing because it owns an HttpClient and its guarded handler.
        private EnhancementFetcher? _fetcher;
        // WPF App.EnhancementLibrary: the player reads and promotes through the shell's ONE library, so its
        // LibraryChanged reaches the Deeper tab. A player opened while the shell is hidden has no owner and
        // MainShellWindow.Current is null, so the opener hands a weak link (restack b208, from #4054).
        internal WeakReference<MainShellWindow>? LibraryShell { get; init; }
        private EnhancementLibrary? _ownLibrary;   // only when no shell exists (a standalone player)
        private DispatcherTimer? _hintTimer;
        private EnhancementLibrary Library
        {
            get
            {
                MainShellWindow? shell = null;
                LibraryShell?.TryGetTarget(out shell);
                shell ??= Owner as MainShellWindow ?? MainShellWindow.Current;
                return shell?.BrowserEnhancementLibrary ?? (_ownLibrary ??= new EnhancementLibrary());
            }
        }

        // Tracks WHICH branch supplied the current enhancement. Drives the source badge.
        private enum DiscoverySource { Manual, Library, Sidecar, Embedded, Url, PromotedFromEmbedded }
        private DiscoverySource _lastDiscoverySource = DiscoverySource.Manual;
        private string? _lastMediaPathForCreateNew;

        // -- Mission 3 event-log state -------------------------------------------------------
        private readonly ObservableCollection<EventLogEntry> _logEntries = new();
        private string _activeFilter = "all"; // all | action | engine | error
        private const int MaxLogEntries = 30;
        private bool _eventLogCollapsed;
        private double _eventLogExpandedHeight = 140;

        // -- Mini-timeline state -------------------------------------------------------------
        private Enhancement? _miniEnhancement;
        private double _miniTotalSeconds;
        private bool _miniScrubbing;

        // -- controls ------------------------------------------------------------------------
        private readonly Border _statusPill, _mediaTypeIconBg, _sourcePill, _audioPane, _videoPane,
                                _nowRegionPanel, _miniHoverLabel;
        private readonly IconGlyph _mediaTypeIcon, _txtPlayPauseGlyph, _txtCollapseGlyph;
        private readonly TextBlock _statusPillText, _txtEnhName, _txtEnhPath,
                                   _txtEnhMetadata, _txtEnhSource, _txtAudioPath, _txtVideoStatus,
                                   _txtNowRegion, _txtMiniTimelineReadout, _txtMiniHoverTime, _txtCurrent, _txtTotal,
                                   _txtStatus, _txtHint,
                                   _txtFilterCountAll, _txtFilterCountActions, _txtFilterCountEngine,
                                   _txtFilterCountErrors;
        private readonly Button _btnOpenInEditor, _btnChange, _btnCreateNewEnhancement,
                                _btnUnloadEnhancement, _btnPictureInPicture;
        private readonly Grid _audioFileRow;
        private readonly StackPanel _browserZoomCluster, _volumePanel, _miniTimelinePanel;
        private readonly Canvas _waveformCanvas, _miniTimelineCanvas;
        private readonly ShapePath _waveformPath;
        private readonly Line _playheadLine;
        private readonly Rectangle _nowRegionSwatch;
        private readonly Popup _changePopup;
        private readonly Slider _sliderVolume;
        private readonly ScrollViewer _eventScroll;
        private readonly Controls.WebHost _videoBrowser;
        private readonly ItemsControl _lstEvents;
        private readonly ToggleButton _pillAll, _pillActions, _pillEngine, _pillErrors;

        /// <summary>
        /// Render constructor. RenderProof needs a parameterless one, and the empty player draws
        /// almost nothing — no bands, no rows, no overlay — so the sample is a VIDEO enhancement:
        /// that is the mode which puts WebHost's fallback panel on screen, which is this wave's
        /// proof. Internal, so no production caller can ship the sample.
        /// </summary>
        internal EnhancementPlayerWindow() : this(SampleEnhancement(), "render-sample")
        {
            SeedSampleEventLog();
            _currentSec = 42;      // inside the second sample region, so the Now overlay draws
            _durationSec = 180;
            _isPlaying = true;
            UpdateStatusPill();
            UiTimer_Tick(null, EventArgs.Empty);
        }

        /// <summary>WPF EnhancementHostService.LoadedFilePath: the .ccpenh.json this player last
        /// loaded from disk, so the hub's ▶ on the same row only brings it forward.</summary>
        public string? LoadedFilePath { get; private set; }

        internal static event Action<string?>? PlaybackFinished;
        private bool _videoFinished, _videoHadDuration;
        private double _videoMaxSec;
        internal void NotifyPlaybackFinished() => PlaybackFinished?.Invoke(LoadedFilePath);

        /// <summary>EnhancementEngine.Stop fallback (Core EnhancementEngine.cs:481-490): a web video that
        /// never reported a duration counts as finished on stop once 60 s were played. Then resets for the next load.</summary>
        private void EndVideoWatch()
        {
            if (!_videoFinished && !_videoHadDuration && _videoMaxSec >= 60) NotifyPlaybackFinished();
            _videoFinished = _videoHadDuration = false; _videoMaxSec = 0;
        }

        /// <summary>
        /// The WPF window took (EnhancementAudioPlayer, EnhancementHostService) and a second ctor
        /// added (Enhancement, sourceTag) for the editor's Preview button. Both services live in the
        /// WPF head, so only the second pair survives; pass (null, null) for the empty player.
        /// </summary>
        public EnhancementPlayerWindow(Enhancement? enhancement, string? sourceTag)
        {
            AvaloniaXamlLoader.Load(this);
            InitializeWindowBounds();

            // Windows title bars are tinted globally by Win32Window (WPF App.xaml.cs:2075); Linux keeps native decoration.
            // RestoreOwnerOnClose:
            Opened += (_, _) => OpenPlayers.Add(this);
            Closed += (_, _) => { OpenPlayers.Remove(this); OwnerRestore.OnClosed(this); _escHoldBeat?.Stop(); };
            // WPF EnhancementPlayerWindow.xaml.cs:111-114: friends see "in Deeper" while the player is on
            // screen. Loaded/Closed rather than the constructor, so a window that never shows never publishes.
            Loaded += (_, _) => { try { Platform.FriendsHead.Service?.EnterActivity(ConditioningControlPanel.Services.Friends.PresenceActivity.Deeper); } catch (Exception ex) { Log.Debug(ex, "[Friends] enter Deeper"); } };
            Closed += (_, _) => { try { Platform.FriendsHead.Service?.LeaveActivity(ConditioningControlPanel.Services.Friends.PresenceActivity.Deeper); } catch (Exception ex) { Log.Debug(ex, "[Friends] leave Deeper"); } };

            _statusPill = this.FindControl<Border>("StatusPill")!;
            _statusPillText = this.FindControl<TextBlock>("StatusPillText")!;
            _mediaTypeIconBg = this.FindControl<Border>("MediaTypeIconBg")!;
            _mediaTypeIcon = this.FindControl<IconGlyph>("MediaTypeIcon")!;
            _sourcePill = this.FindControl<Border>("SourcePill")!;
            _audioPane = this.FindControl<Border>("AudioPane")!;
            _videoPane = this.FindControl<Border>("VideoPane")!;
            _nowRegionPanel = this.FindControl<Border>("NowRegionPanel")!;
            _txtEnhName = this.FindControl<TextBlock>("TxtEnhName")!;
            _txtEnhPath = this.FindControl<TextBlock>("TxtEnhPath")!;
            _txtEnhMetadata = this.FindControl<TextBlock>("TxtEnhMetadata")!;
            _txtEnhSource = this.FindControl<TextBlock>("TxtEnhSource")!;
            _txtAudioPath = this.FindControl<TextBlock>("TxtAudioPath")!;
            _txtVideoStatus = this.FindControl<TextBlock>("TxtVideoStatus")!;
            _txtNowRegion = this.FindControl<TextBlock>("TxtNowRegion")!;
            _txtMiniTimelineReadout = this.FindControl<TextBlock>("TxtMiniTimelineReadout")!;
            _txtCurrent = this.FindControl<TextBlock>("TxtCurrent")!;
            _txtTotal = this.FindControl<TextBlock>("TxtTotal")!;
            _txtStatus = this.FindControl<TextBlock>("TxtStatus")!;
            _txtHint = this.FindControl<TextBlock>("TxtHint")!;
            _txtPlayPauseGlyph = this.FindControl<IconGlyph>("TxtPlayPauseGlyph")!;
            _txtCollapseGlyph = this.FindControl<IconGlyph>("TxtCollapseGlyph")!;
            _txtFilterCountAll = this.FindControl<TextBlock>("TxtFilterCountAll")!;
            _txtFilterCountActions = this.FindControl<TextBlock>("TxtFilterCountActions")!;
            _txtFilterCountEngine = this.FindControl<TextBlock>("TxtFilterCountEngine")!;
            _txtFilterCountErrors = this.FindControl<TextBlock>("TxtFilterCountErrors")!;
            _btnOpenInEditor = this.FindControl<Button>("BtnOpenInEditor")!;
            _btnChange = this.FindControl<Button>("BtnChange")!;
            _btnCreateNewEnhancement = this.FindControl<Button>("BtnCreateNewEnhancement")!;
            _btnUnloadEnhancement = this.FindControl<Button>("BtnUnloadEnhancement")!;
            _btnPictureInPicture = this.FindControl<Button>("BtnPictureInPicture")!;
            _audioFileRow = this.FindControl<Grid>("AudioFileRow")!;
            _browserZoomCluster = this.FindControl<StackPanel>("BrowserZoomCluster")!;
            _volumePanel = this.FindControl<StackPanel>("VolumePanel")!;
            _miniTimelinePanel = this.FindControl<StackPanel>("MiniTimelinePanel")!;
            _waveformCanvas = this.FindControl<Canvas>("WaveformCanvas")!;
            _miniTimelineCanvas = this.FindControl<Canvas>("MiniTimelineCanvas")!;
            _miniHoverLabel = this.FindControl<Border>("MiniHoverLabel")!;
            _txtMiniHoverTime = this.FindControl<TextBlock>("TxtMiniHoverTime")!;
            _waveformPath = this.FindControl<ShapePath>("WaveformPath")!;
            _playheadLine = this.FindControl<Line>("PlayheadLine")!;
            _nowRegionSwatch = this.FindControl<Rectangle>("NowRegionSwatch")!;
            _changePopup = this.FindControl<Popup>("ChangePopup")!;
            _sliderVolume = this.FindControl<Slider>("SliderVolume")!;
            _eventScroll = this.FindControl<ScrollViewer>("EventScroll")!;
            _videoBrowser = this.FindControl<Controls.WebHost>("VideoBrowser")!;
            _videoBrowser.TrustTopFrameOnly = true;
            _videoBrowser.TrustedKeyPrefix = VideoKeyPrefix;
            _videoBrowser.AllFramesDocumentStartScript = BrowserFullscreenScript.Replace("__CCP_KEY_PREFIX__", VideoKeyPrefix);
            _videoBrowser.SuppressNewWindows = true; // WPF EnhancementPlayerWindow.xaml.cs OnVideoNewWindowRequested: every player popup swallowed
            _lstEvents = this.FindControl<ItemsControl>("LstEvents")!;
            _pillAll = this.FindControl<ToggleButton>("PillFilterAll")!;
            _pillActions = this.FindControl<ToggleButton>("PillFilterActions")!;
            _pillEngine = this.FindControl<ToggleButton>("PillFilterEngine")!;
            _pillErrors = this.FindControl<ToggleButton>("PillFilterErrors")!;

            // Static strings the code also writes: seeded here rather than bound in XAML, because
            // Avalonia keeps a {loc:Str} binding alive under a local value and would undo the write
            // on the next language change. Keys are the WPF originals.
            _statusPillText.Text = Loc.Get("deeper_player_pill_empty");
            _txtEnhName.Text = Loc.Get("deeper_player_no_enh");
            _txtAudioPath.Text = Loc.Get("deeper_player_no_media");
            _txtVideoStatus.Text = Loc.Get("deeper_player_video_loading");
            _txtStatus.Text = Loc.Get("deeper_player_status_idle");

            _changePopup.PlacementTarget = _btnChange;

            this.FindControl<Button>("BtnPlayPause")!.Click += (_, _) => BtnPlayPause_Click();
            this.FindControl<Button>("BtnStop")!.Click += (_, _) => BtnStop_Click();
            this.FindControl<Button>("BtnZoomIn")!.Click += (_, _) => AdjustVideoZoom(+0.10);
            this.FindControl<Button>("BtnZoomOut")!.Click += (_, _) => AdjustVideoZoom(-0.10);
            this.FindControl<Button>("BtnPickAudio")!.Click += (_, _) => BtnPickAudio_Click();
            this.FindControl<Button>("BtnPickEnhancement")!.Click += (_, _) => BtnPickEnhancement_Click();
            this.FindControl<Button>("BtnLoadUrl")!.Click += (_, _) => BtnLoadUrl_Click();
            this.FindControl<Button>("BtnClearEvents")!.Click += (_, _) => BtnClearEvents_Click();
            this.FindControl<Button>("BtnCollapseEventLog")!.Click += (_, _) => BtnCollapseEventLog_Click();
            _btnOpenInEditor.Click += (_, _) => JumpToEditorForCurrentEnhancement(ruleId: null);
            _btnChange.Click += (_, _) => BtnChange_Click();
            _btnCreateNewEnhancement.Click += (_, _) => BtnCreateNewEnhancement_Click();
            _btnUnloadEnhancement.Click += (_, _) => Unload();
            AddHandler(KeyDownEvent, OnVideoHostKeyDown, global::Avalonia.Interactivity.RoutingStrategies.Tunnel); Deactivated += (_, _) => _pressed.Clear();
            AddHandler(KeyUpEvent, OnPlayerKeyUp, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
            _videoBrowser.NavigationCompleted += OnVideoNavigationCompleted;
            _videoBrowser.NavigationFinished += OnVideoNavigationFinished;
            _videoBrowser.NavigationErrorNamed += OnVideoNavigationErrorNamed;
            _videoBrowser.WebMessage += OnVideoWebMessage;
            _videoBrowser.NativeFullscreenEntered += EnterVideoFullscreen;
            _btnPictureInPicture.Click += (_, _) => BtnPictureInPicture_Click();
            _sliderVolume.Value = CoreSettings.Current.DeeperPlayerVolume;
            _sliderVolume.PropertyChanged += SliderVolume_PropertyChanged;

            foreach (var pill in new[] { _pillAll, _pillActions, _pillEngine, _pillErrors })
                pill.Click += (s, _) => EventFilterPill_Click(s as ToggleButton);

            // Both canvases: WPF only hooked the mini one because WPF re-ran the waveform render on
            // its own layout pass. Here the first pass has zero bounds, so a canvas that is never
            // told it resized draws nothing at all.
            _miniTimelineCanvas.SizeChanged += (_, _) => RebuildMiniTimeline();
            _waveformCanvas.SizeChanged += (_, _) => { RenderWaveform(); UpdatePlayhead(Fraction()); };

            _miniTimelineCanvas.PointerPressed += MiniTimelineCanvas_PointerPressed;
            _miniTimelineCanvas.PointerMoved += MiniTimelineCanvas_PointerMoved;
            _miniTimelineCanvas.PointerExited += (_, _) => _miniHoverLabel.IsVisible = false;
            _miniTimelineCanvas.PointerReleased += MiniTimelineCanvas_PointerReleased;
            _miniTimelineCanvas.PointerCaptureLost += (_, _) => _miniScrubbing = false;
            _waveformCanvas.PointerPressed += WaveformCanvas_PointerPressed;

            AddHandler(DragDrop.DragOverEvent, Window_DragOver);
            AddHandler(DragDrop.DropEvent, Window_Drop);

            RefreshEventList();
            UpdateFilterCounts();
            UpdateStatusPill();

            _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _uiTimer.Tick += UiTimer_Tick;
            _uiTimer.Start();
            Closing += (_, _) => Window_Closing();

            if (enhancement != null)
                UpdateHostUi(enhancement, sourceTag);
        }

        // ====================================================================================
        // Public entry points (WPF: LoadEnhancementFile / OpenLocalMediaFile)
        // ====================================================================================

        /// <summary>
        /// Launch the player on a .ccpenh.json file (the hub library row's ▶).
        ///
        /// This is EnhancementHostService.LoadFromFile minus the engine: read, validate, reject on
        /// the first Error-severity issue, then show it. Warnings do not block a load in the
        /// original either — they name rules that will never fire, which is the whole picture here.
        /// The WPF deferred-load queue (QueueDeferredLoad / OnDeferredLoadReady) existed because
        /// LoadLocalVideoAsync touched a WebView2 before the XAML was live; nothing here does.
        ///
        /// The caller owns <see cref="_lastDiscoverySource"/>: this used to force it to Library,
        /// which mislabelled every hand-picked and dropped file as "from library".
        /// </summary>
        public void LoadEnhancementFile(string ccpenhJsonPath)
        {
            if (string.IsNullOrWhiteSpace(ccpenhJsonPath)) return;
            EndVideoWatch();
            LoadedFilePath = null;
            if (!File.Exists(ccpenhJsonPath)) { ReportLoadFailure($"File not found: {ccpenhJsonPath}"); return; }
            try
            {
                if (LoadEnhancementInMemory(EnhancementSerializer.LoadFromFile(ccpenhJsonPath), ccpenhJsonPath))
                    LoadedFilePath = ccpenhJsonPath;
            }
            catch (Exception ex)
            {
                // EnhancementLoadException carries the human-readable parse reason; anything else
                // is IO. Both end up in front of the user the same way the WPF LoadFailed did.
                ReportLoadFailure(ex.Message);
            }
        }

        /// <summary>
        /// EnhancementHostService.LoadFromMemory minus the engine. Validates even though the file
        /// path already did, because the URL path and the embedded-media path both land here with
        /// content that came off the network or out of someone else's file.
        /// </summary>
        private bool LoadEnhancementInMemory(Enhancement? enh, string? sourceTag)
        {
            if (enh == null) return false;
            EndVideoWatch();
            LoadedFilePath = null;   // LoadEnhancementFile sets it again after a successful load
            try
            {
                var firstError = EnhancementValidator.Validate(enh)
                    .Find(i => i.Severity == ValidationSeverity.Error);
                if (firstError != null)
                {
                    ReportLoadFailure($"Validation failed: {firstError.Message}");
                    return false;
                }
            }
            catch (Exception ex)
            {
                ReportLoadFailure(ex.Message);
                return false;
            }

            UpdateHostUi(enh, sourceTag);
            Log.Information("EnhancementPlayer(Avalonia): loaded {Name} ({Tag})",
                enh.Metadata?.Name ?? "(untitled)", sourceTag);
            return true;
        }

        /// <summary>WPF's OnHostLoadFailed: status line plus a durable row in the event log, so a
        /// failure does not vanish the moment the user picks another file.</summary>
        private void ReportLoadFailure(string reason)
        {
            _txtStatus.Text = Loc.GetF("deeper_player_status_enh_failed_fmt", reason);
            IngestErrorLine(reason);
        }

        /// <summary>WPF LoadEnhancementFromMemory: catalogue downloads into the shared player.</summary>
        public void LoadEnhancementFromMemory(Enhancement enhancement, string sourceTag)
            => LoadEnhancementInMemory(enhancement, sourceTag);

        /// <summary>External launcher entry (file association, drag-drop dispatch).</summary>
        public void OpenLocalMediaFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            EndVideoWatch();
            LoadedFilePath = null;
            if (DeeperPreview.IsLocalVideoFile(path)) LoadLocalVideo(path);
            else LoadAudio(path);
            TryAutoLoadEnhancement(path);
        }

        // ====================================================================================
        // Drag & drop
        // ====================================================================================

        private void Window_DragOver(object? sender, DragEventArgs e)
        {
            try
            {
                e.DragEffects = DragDropEffects.None;
                if (e.DataTransfer.TryGetFiles() is { } files
                    && files.Select(f => f.TryGetLocalPath()).Any(p => p != null && IsDroppablePlayerPath(p)))
                {
                    e.DragEffects = DragDropEffects.Copy;
                }
            }
            catch { }
            e.Handled = true;
        }

        private void Window_Drop(object? sender, DragEventArgs e)
        {
            try
            {
                var files = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).Where(p => p != null).ToList();
                if (files == null || files.Count == 0) return;
                e.Handled = true;

                // Enhancement (.ccpenh.json) wins over raw media so a drop containing both opens
                // the project; the load then pulls the media in via MediaSource.
                var enhPath = files.FirstOrDefault(f => IsEnhancementJsonPath(f!));
                if (!string.IsNullOrEmpty(enhPath))
                {
                    _lastDiscoverySource = DiscoverySource.Manual;
                    LoadEnhancementFile(enhPath!);
                    return;
                }
                var mediaPath = files.FirstOrDefault(f => IsLocalMediaFile(f!));
                if (!string.IsNullOrEmpty(mediaPath)) OpenLocalMediaFile(mediaPath!);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "EnhancementPlayer: drop handler failed");
            }
        }

        private static bool IsDroppablePlayerPath(string path)
            => IsLocalMediaFile(path) || IsEnhancementJsonPath(path);

        private static bool IsLocalMediaFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            return ext is ".mp3" or ".wav" or ".m4a" or ".aac" or ".flac" or ".ogg"
                       or ".mp4" or ".webm" or ".mkv" or ".mov" or ".avi" or ".m4v";
        }

        private static bool IsEnhancementJsonPath(string path)
            => !string.IsNullOrWhiteSpace(path)
               && path.EndsWith(".ccpenh.json", StringComparison.OrdinalIgnoreCase);

        // ====================================================================================
        // File pickers
        // ====================================================================================

        private async void BtnPickAudio_Click()
        {
            // Method name is historical — the picker takes audio and video; dispatch on extension.
            try
            {
                var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = Loc.Get("deeper_player_pick_media"),
                    AllowMultiple = false,
                    FileTypeFilter = new List<FilePickerFileType>
                    {
                        new("Media (audio + video)")
                        {
                            Patterns = new[] { "*.mp3", "*.wav", "*.m4a", "*.aac", "*.flac", "*.ogg",
                                               "*.mp4", "*.webm", "*.mkv", "*.mov", "*.avi", "*.m4v" },
                        },
                        new("Audio") { Patterns = new[] { "*.mp3", "*.wav", "*.m4a", "*.aac", "*.flac", "*.ogg" } },
                        new("Video") { Patterns = new[] { "*.mp4", "*.webm", "*.mkv", "*.mov", "*.avi", "*.m4v" } },
                        FilePickerFileTypes.All,
                    },
                });
                if (files.Count == 0) return;
                var path = files[0].TryGetLocalPath() ?? files[0].Path.ToString();
                if (DeeperPreview.IsLocalVideoFile(path)) LoadLocalVideo(path);
                else LoadAudio(path);
                TryAutoLoadEnhancement(path);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "EnhancementPlayer: media picker failed");
            }
        }

        private async void BtnPickEnhancement_Click()
        {
            try
            {
                var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = Loc.Get("deeper_player_pick_enh"),
                    AllowMultiple = false,
                    FileTypeFilter = new List<FilePickerFileType>
                    {
                        new("Deeper Enhancement") { Patterns = new[] { "*.ccpenh.json" } },
                        FilePickerFileTypes.All,
                    },
                });
                if (files.Count == 0) return;
                _lastDiscoverySource = DiscoverySource.Manual;
                LoadEnhancementFile(files[0].TryGetLocalPath() ?? files[0].Path.ToString());
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "EnhancementPlayer: enhancement picker failed");
            }
        }

        private void Unload()
        {
            // EnhancementHostService.Unload was UnbindEngine + clear + raise Loaded(null). There is
            // no engine to unbind here, so the whole of it is UpdateHostUi(null, null).
            // Refusing every navigation is the right resting state for a host with nothing loaded:
            // whatever page is still up cannot follow a link or a redirect out of it.
            _videoBrowser.AllowNavigation = _ => false;
            _videoNavigated = false;
            UpdateHostUi(null, null);
        }

        /// <summary>
        /// Fetch a .ccpenh.json by URL. The note here used to say this needed three things to move
        /// to Core; none of that is true any more. UrlPromptDialog is ported (Views/Dialogs), and
        /// App.DeeperFetcher was always an <see cref="EnhancementFetcher"/>, which is in Core and
        /// public — SSRF guard, 256 KB cap, manual per-hop redirect revalidation and all.
        /// One fetcher for the window's life, so its per-session cache actually caches.
        /// </summary>
        private async void BtnLoadUrl_Click()
        {
            try
            {
                var dlg = new Dialogs.UrlPromptDialog();
                await dlg.ShowDialogSafe(this);
                if (string.IsNullOrEmpty(dlg.Result)) return;

                _txtStatus.Text = Loc.Get("deeper_player_status_fetching_url");
                _fetcher ??= new EnhancementFetcher();
                var enh = await _fetcher.FetchAsync(dlg.Result);
                if (enh == null)
                {
                    _txtStatus.Text = Loc.Get("deeper_player_status_url_failed");
                    return;
                }
                _lastDiscoverySource = DiscoverySource.Url;
                if (LoadEnhancementInMemory(enh, dlg.Result))
                    _txtStatus.Text = Loc.Get("deeper_player_status_url_loaded");
            }
            catch (Exception ex)
            {
                Log.Debug("EnhancementPlayer: URL load error: {Error}", ex.Message);
                _txtStatus.Text = Loc.Get("deeper_player_status_url_failed");
            }
        }

        /// <summary>WPF EnhancementPlayerWindow.xaml.cs:472-551: embedded wins over sidecar and library;
        /// an embedded enhancement with no library match is promoted into the library (6 s hint), else it
        /// loads in memory for this session. App.StartDeeperLibrary sets EnhancementResolver.LibraryMatchProvider;
        /// the player still asks its own library tier last, so a standalone player (no app library) finds it too.</summary>
        private void TryAutoLoadEnhancement(string mediaPath)
        {
            _lastMediaPathForCreateNew = mediaPath;
            _btnCreateNewEnhancement.IsVisible = false;
            ClearHint();
            try
            {
                var resolved = EnhancementResolver.ResolveForLocalMedia(mediaPath);
                var mediaType = DeeperPreview.IsLocalVideoFile(mediaPath) ? MediaTypes.Video : MediaTypes.Audio;
                switch (resolved.Source)
                {
                    case EnhancementDiscoverySource.Embedded:
                        var embedded = resolved.Enhancement!;
                        var library = Library;
                        if (library.FindMatch(mediaPath, mediaType) == null)
                        {
                            var saved = library.PromoteToLibrary(embedded, mediaPath);
                            if (!string.IsNullOrEmpty(saved))
                            {
                                _lastDiscoverySource = DiscoverySource.PromotedFromEmbedded;
                                LoadEnhancementFile(saved);
                                ShowHint(Loc.GetF("deeper_player_promoted_to_library_fmt", System.IO.Path.GetFileName(saved)), 6);
                                return;
                            }
                            // A failed promotion (read-only library, bad name) still loads it for this session.
                        }
                        _lastDiscoverySource = DiscoverySource.Embedded;
                        LoadEnhancementInMemory(embedded, "embedded:" + System.IO.Path.GetFileName(mediaPath));
                        return;

                    case EnhancementDiscoverySource.Sidecar:
                        _lastDiscoverySource = DiscoverySource.Sidecar;
                        LoadEnhancementFile(resolved.FilePath!);
                        return;

                    case EnhancementDiscoverySource.Library:
                        _lastDiscoverySource = DiscoverySource.Library;
                        LoadEnhancementFile(resolved.FilePath!);
                        return;
                }

                var match = Library.FindMatch(mediaPath, mediaType);
                if (match != null)
                {
                    _lastDiscoverySource = DiscoverySource.Library;
                    LoadEnhancementFile(match.FilePath);
                    return;
                }

                // Nothing found: offer to author against this media. The hint has its own element, so the
                // audio load's later "Playing." in TxtStatus cannot wipe it (WPF :540-544).
                _btnCreateNewEnhancement.IsVisible = true;
                ShowHint(Loc.Get("deeper_player_no_enh_for_media"), null);
            }
            catch (Exception ex)
            {
                // WPF swallowed IO errors here too: the button stays hidden and no status is set.
                Log.Debug("EnhancementPlayer: auto-load enhancement failed: {Error}", ex.Message);
            }
        }

        // WPF EnhancementPlayerWindow.xaml.cs:554-592: a hint beside TxtStatus, independent of transport status.
        private void ShowHint(string text, double? seconds)
        {
            ClearHint();
            _txtHint.Text = text;
            _txtHint.IsVisible = true;
            if (seconds is > 0)
            {
                _hintTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds.Value) };
                _hintTimer.Tick += (_, _) => ClearHint();
                _hintTimer.Start();
            }
        }

        private void ClearHint()
        {
            _hintTimer?.Stop();
            _hintTimer = null;
            _txtHint.Text = "";
            _txtHint.IsVisible = false;
        }

        private void BtnCreateNewEnhancement_Click()
        {
            if (string.IsNullOrEmpty(_lastMediaPathForCreateNew)) return;
            // WPF EnhancementPlayerWindow.xaml.cs:595. EnhancementLibrary.CreateBlank is a bare
            // `new Enhancement { MediaType, MediaSource, Metadata = new() }`, inlined.
            try
            {
                var mediaType = DeeperPreview.IsLocalVideoFile(_lastMediaPathForCreateNew)
                    ? MediaTypes.Video : MediaTypes.Audio;
                var blank = new Enhancement { MediaType = mediaType, MediaSource = _lastMediaPathForCreateNew };
                new DeeperEditorWindow(blank, null).Show(this);
            }
            catch (Exception ex) { Log.Warning(ex, "EnhancementPlayer: open editor for new enhancement failed"); }
        }

        // ====================================================================================
        // Media loading
        // ====================================================================================

        // WPF EnhancementPlayerWindow.xaml.cs:616-662, 836-859, 2621: replace, play and cancel on close.
        private async void LoadAudio(string path, bool reuseWaveform = false)
        {
            if (_closing) return;
            StopAudio();
            var info = new System.IO.FileInfo(path);
            var file = info.Exists ? (info.Length, info.LastWriteTimeUtc) : ((long, DateTime)?)null;
            if (!reuseWaveform || file == null || file != _waveformFile) InvalidateWaveform();
            _waveformFile = file;
            var load = _audioLoad;
            _audioPath = path;
            _audioDurationRemembered = false;
            _txtAudioPath.Text = path;
            _txtStatus.Text = Loc.Get("deeper_player_status_loading_audio");
            ShowMediaPaneFor(MediaTypes.Audio);
            _currentSec = _durationSec = 0;
            try
            {
                TearDownVideo(); // WPF player:1325, cancels a video that has not finished loading.
                var audio = await DeeperLocalAudio.Open(path);
                if (_closing || load != _audioLoad) { audio?.Dispose(); return; }
                if (audio == null) { _txtStatus.Text = Loc.Get("deeper_player_status_audio_failed"); return; }
                _localAudio = audio;
                _audioEnded = () => Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(_localAudio, audio)) AudioPlayedToEnd();
                });
                _audioFailed = () => Dispatcher.UIThread.Post(() => { if (ReferenceEquals(_localAudio, audio)) AudioFailed(); });
                audio.Ended += _audioEnded; audio.Failed += _audioFailed;
                audio.Volume = (int)_sliderVolume.Value;
                _parsedDuration = audio.DurationSeconds;
                var total = reuseWaveform && _waveformDuration is { } known ? known : _parsedDuration.Value;
                if (_waveformData == null && _waveformLoad?.IsCompleted == true) _waveformLoad = null;
                _waveformLoad ??= LoadWaveformAsync(path, _waveformGeneration);
                await _waveformLoad;
                if (_closing || load != _audioLoad) return;
                audio.Play();
                // WPF player.xaml.cs:648-652: a failed start keeps the previous total, so the tick must not paint the parse.
                _durationSec = _waveformDuration ?? total;
                _isPlaying = true;
                _txtTotal.Text = FormatTime(_durationSec);
                _txtPlayPauseGlyph.Kind = IconKind.Pause;
                _txtStatus.Text = Loc.Get("deeper_player_status_playing");
                UpdateStatusPill();
            }
            catch (Exception ex)
            {
                if (_closing || load != _audioLoad) return;
                AudioFailed();
                Log.Warning(ex, "Deeper player audio load failed");
            }
        }

        internal Task? _waveformLoad;

        // WPF EnhancementPlayerWindow.xaml.cs:665: decode off the UI thread and draw the peaks.
        private async Task LoadWaveformAsync(string path, int generation)
        {
            try
            {
                var data = await LoadWaveformPeaks(path);
                if (_closing || generation != _waveformGeneration) return;
                _waveformData = data;
                UpdateAudioWaveform();
            }
            catch (Exception ex) { Log.Debug(ex, "EnhancementPlayer: waveform decode failed"); }
        }

        private void UpdateAudioWaveform()
        {
            if (_localAudio?.PlaybackDurationSeconds is { } live && double.IsFinite(live) && live > 0)
            {
                _waveformDuration = _durationSec = live;
                _txtTotal.Text = FormatTime(live);
            }
            if (_waveformData is not { } data) return;
            // Use an agreeing parse for the timeline until a live player length is available.
            if (_waveformDuration == null && _parsedDuration is { } parsed && Matches(data.DurationSeconds, parsed))
            {
                _waveformDuration = _durationSec = parsed;
                _txtTotal.Text = FormatTime(parsed);
            }
            // WPF EnhancementPlayerWindow.xaml.cs:671 draws every successful decode.
            var peaks = data.Peaks;
            if (ReferenceEquals(_peaks, peaks)) return;
            _peaks = peaks;
            RenderWaveform();
        }

        private static bool Matches(double decoded, double duration) =>
            double.IsFinite(duration) && double.IsFinite(decoded) && duration > 0 && decoded > 0
            && Math.Abs(decoded - duration) <= 0.05;

        // WPF MainWindow.xaml.cs:2067 and player:2527: panic pauses every player, including pending opens.
        internal static void PanicPauseAll()
        {
            foreach (var p in OpenPlayers.ToArray())
            {
                if (p._videoNavigated) _ = p._videoBrowser.SetEngineMutedAsync(true);
                p.StopPlayNow();
                p.StopDeeper(suppressCompletion: true);
                ++p._audioLoad; ++p._videoLoad; p._localAudio?.Pause(); p._isPlaying = false;
                p._txtPlayPauseGlyph.Kind = IconKind.Play;
                // port/7.2's reach (review 2026-11-06): every video/audio, same-origin iframes and page fullscreen,
                // not just the page player; the playhead is kept.
                if (p._videoNavigated) _ = p._videoBrowser.InvokeScriptAsync(Controls.WebHostMedia.PanicPauseScript);
                p._txtStatus.Text = Loc.Get("deeper_player_status_stopped");
                p.UpdateStatusPill();
            }
        }
        private void TearDownVideo()
        {
            EndVideoWatch();
            ++_videoLoad; _videoNavigated = false;
            _videoBrowser.AllowNavigation = u => u.Scheme == "about";
            _videoBrowser.Navigate(new Uri("about:blank"));
        }
        private void AudioFailed() { StopAudio(suppressCompletion: true); _txtStatus.Text = Loc.Get("deeper_player_status_audio_failed"); UpdateStatusPill(); }

        // WPF EnhancementPlayerWindow.xaml.cs:1223-1228 (HandlePlayerEnded): unbind the engine, show the play glyph
        // and "ended". The clip stays loaded and the reader stays at its end, so the read-out and the playhead keep
        // the end time (WPF's tick reads AudioFileReader.CurrentTime) until a seek, a Play or a Stop moves them.
        private bool _audioHeldAtEnd;
        // WPF :2979-2980 (IsSessionActive): after the end the WaveOut is stopped, not paused, so the clip no longer
        // counts as a session until it plays again, whatever a seek does to the held read-out in the meantime.
        internal bool _audioEndedIdle;
        private void AudioPlayedToEnd()
        {
            StopDeeper();
            _isPlaying = false;
            _audioHeldAtEnd = true;
            _audioEndedIdle = true;
            if (_durationSec > 0) _currentSec = _durationSec;
            _txtPlayPauseGlyph.Kind = IconKind.Play;
            _txtCurrent.Text = FormatTime(_currentSec);
            UpdatePlayhead(Fraction());
            _txtStatus.Text = Loc.Get("deeper_player_status_ended");
            UpdateStatusPill();
            NotifyPlaybackFinished();
        }

        private void StopAudio(bool suppressCompletion = false)
        {
            StopDeeper(suppressCompletion);
            ++_audioLoad; // Invalidate an asynchronous open before it can start sound.
            UpdateAudioWaveform(); // Keep a verified duration before disposing the transport.
            var audio = _localAudio;
            _localAudio = null;
            _isPlaying = false;
            _audioHeldAtEnd = false;
            _audioEndedIdle = false;
            _txtPlayPauseGlyph.Kind = IconKind.Play;
            if (audio == null) return;
            audio.Ended -= _audioEnded; audio.Failed -= _audioFailed;
            _audioEnded = _audioFailed = null;
            try { audio.Pause(); } catch (Exception ex) { Log.Debug(ex, "Deeper audio pause on cleanup"); }
            audio.Dispose();
        }

        private void InvalidateWaveform()
        {
            ++_waveformGeneration;
            _waveformLoad = null;
            _waveformData = null;
            _waveformDuration = _parsedDuration = null;
            _waveformFile = null;
            _peaks = null;
            _waveformPath.Data = null;
        }

        /// <summary>
        /// The WPF path navigated the WebView2 to a file:// URL and let Edge's media viewer wrap it
        /// in a &lt;video&gt; element. Same shape here, with the same one-shot allowlist: the media
        /// path can come from a shared .ccpenh.json, so it is checked for BEING a video before the
        /// engine is pointed at it, and the navigation gate then pins the engine to that one file
        /// for the rest of the load. Without both, a MediaSource of "/etc/passwd" renders.
        /// </summary>
        private void LoadLocalVideo(string path)
        {
            StopAudio(); InvalidateWaveform(); EndVideoWatch(); ++_videoLoad; _pollDisabled = false;
            _currentSec = _durationSec = 0; // WPF BindVideoSource (xaml.cs:1430): a fresh BrowserVideoTimeSource starts at 0 (BrowserVideoTimeSource.cs:33).
            _videoRect = new[] { 0.0, 0.0, 1.0, 1.0 };
            _videoDurationKey = path; _videoDurationRemembered = false;
            try
            {
                ShowMediaPaneFor(MediaTypes.Video);
                _txtVideoStatus.Text = Loc.Get("deeper_player_video_loading");
                _txtVideoStatus.IsVisible = true;
                // Cleared up front so a load that is rejected below cannot inherit the previous
                // load's "a page is up" and leave Play driving whatever is still on screen.
                _videoNavigated = false;

                // Extension AND rooted-path check before anything reaches the engine. File.Exists
                // upstream only proves a file is there, not that it is media.
                if (!DeeperPreview.IsLocalVideoFile(path) || !System.IO.Path.IsPathRooted(path))
                {
                    Log.Warning("EnhancementPlayer: rejected non-video local MediaSource");
                    _txtVideoStatus.Text = Loc.Get("deeper_player_video_no_video");
                    _txtStatus.Text = Loc.Get("deeper_player_status_host_not_allowed");
                    return;
                }

                // WPF's `if (!await EnsureVideoBrowserReadyAsync())` branch: no engine, no
                // navigation, and say so rather than sitting on "Loading video..." forever
                // underneath WebHost's own "web view unavailable" panel.
                if (!_videoBrowser.HasEngine)
                {
                    _txtVideoStatus.Text = Loc.Get("deeper_player_video_no_video");
                    return;
                }

                // Full path, because the engine round-trips the URL through file:// encoding and
                // hands LocalPath back in a form that only matches after normalisation.
                var full = System.IO.Path.GetFullPath(path);
                _videoBrowser.AllowNavigation = u => u.IsFile && DeeperPreview.PathsEqual(u.LocalPath, full);
                TickDeeper(bindVideo: true); // WPF binds the enhancement before navigation.
                _ = _videoBrowser.SetEngineMutedAsync(false);
                _videoBrowser.Source = new Uri(full);
                _videoNavigated = true;
            }
            catch (Exception ex)
            {
                StopDeeper(suppressCompletion: true);
                Log.Warning(ex, "EnhancementPlayer: local video load failed");
                _txtVideoStatus.Text = Loc.Get("deeper_player_video_no_video");
            }
        }

        // WPF EnhancementPlayerWindow.xaml.cs:1825-1835. WebHost exposes an outcome but no native error code.
        private void OnVideoNavigationFinished(Uri uri, bool success)
        {
            if (_closing || !_isVideoMode || !_videoNavigated || _videoBrowser.AllowNavigation?.Invoke(uri) != true) return;
            if (success)
            {
                // WPF OnVideoNavCompleted (player.xaml.cs:1849-1851): the page is up, so "Loading video" goes, the
                // transport reads as playing, and the tick puts the glyph back on the page's real state.
                _navFailLoad = -1;
                _txtVideoStatus.IsVisible = false;
                _txtPlayPauseGlyph.Kind = IconKind.Pause;
                _txtStatus.Text = Loc.Get("deeper_player_status_playing");
                return;
            }
            var load = ++_videoLoad; // Ignore in-flight play and poll results from the failed page; the source stays bound as in WPF.
            _isPlaying = false;
            // WPF :1838 fills the format with the engine's WebErrorStatus. The engine names it just after this event
            // (Platform/WebNavigationErrorSignal); the URL's host or scheme stands in only where no name ever comes.
            _navFailLoad = load;
            _navFailFallback = uri.IsFile ? uri.Scheme : uri.Host;
            ShowNavFailure(_videoBrowser.LastNavigationError ?? _navFailFallback);
            _txtVideoStatus.IsVisible = true;
            _txtPlayPauseGlyph.Kind = IconKind.Play;
            UpdateStatusPill();
            // Logged once the engine has had its turn to name the failure (Windows names it in the same callback).
            Dispatcher.UIThread.Post(() =>
            {
                if (_closing || load != _videoLoad || _navFailLoad != load) return;
                IngestErrorLine(_txtVideoStatus.Text ?? "");
            });
        }

        private int _navFailLoad = -1;
        private string _navFailFallback = "";

        private void ShowNavFailure(string detail) =>
            _txtVideoStatus.Text = _txtStatus.Text = Loc.GetF("deeper_player_video_nav_failed_fmt", detail);

        private void OnVideoNavigationErrorNamed(string name)
        {
            if (_closing || _navFailLoad != _videoLoad || !_isVideoMode) return;
            if (_txtVideoStatus.Text != Loc.GetF("deeper_player_video_nav_failed_fmt", _navFailFallback)) return;
            ShowNavFailure(name);
        }

        private void LoadVideoUrl(string url)
        {
            StopAudio(); InvalidateWaveform(); EndVideoWatch(); ++_videoLoad; _pollDisabled = false;
            _currentSec = _durationSec = 0; // WPF BindVideoSource (xaml.cs:1430): a fresh BrowserVideoTimeSource starts at 0 (BrowserVideoTimeSource.cs:33).
            _videoRect = new[] { 0.0, 0.0, 1.0, 1.0 };
            _videoDurationKey = url; _videoDurationRemembered = false;
            try
            {
                _txtVideoStatus.Text = Loc.Get("deeper_player_video_loading");
                _txtVideoStatus.IsVisible = true;
                // Cleared up front so a load that is rejected below cannot inherit the previous
                // load's "a page is up" and leave Play driving whatever is still on screen.
                _videoNavigated = false;

                // WPF pre-flight (EnhancementPlayerWindow.xaml.cs:1391): https on an allowlisted
                // host, so a hostile MediaSource in a shared .ccpenh.json never reaches the engine.
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
                    || !DeeperPreview.IsAllowedPreviewHost(uri))
                {
                    Log.Warning("EnhancementPlayer: rejected video MediaSource {Host}", uri?.Host);
                    _txtVideoStatus.Text = Loc.Get("deeper_player_video_no_video");
                    _txtStatus.Text = Loc.Get("deeper_player_status_host_not_allowed");
                    return;
                }

                if (!_videoBrowser.HasEngine)
                {
                    _txtVideoStatus.Text = Loc.Get("deeper_player_video_no_video");
                    return;
                }

                // WPF's NavigationStarting (xaml.cs:1796): every later hop passes the same fence.
                _videoBrowser.AllowNavigation = DeeperPreview.IsAllowedPreviewHost;
                TickDeeper(bindVideo: true); // WPF binds the enhancement before navigation.
                _ = _videoBrowser.SetEngineMutedAsync(false);
                _videoBrowser.Source = uri;
                _videoNavigated = true;
            }
            catch (Exception ex)
            {
                StopDeeper(suppressCompletion: true);
                Log.Warning(ex, "EnhancementPlayer: video load failed");
                _txtVideoStatus.Text = Loc.Get("deeper_player_video_no_video");
            }
        }

        private static bool IsRemoteVideoUrl(string? source)
            => !string.IsNullOrWhiteSpace(source)
               && (source.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                   || source.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

        // ====================================================================================
        // Transport
        // ====================================================================================

        /// <summary>WPF EnhancementPlayerWindow.xaml.cs:686-742: pause, resume and replay after Stop.</summary>
        private async void BtnPlayPause_Click()
        {
            if (!_isVideoMode && _audioPath != null)
            {
                if (_localAudio == null) { LoadAudio(_audioPath, reuseWaveform: true); return; }
                if (_waveformLoad is { IsCompleted: false }) { StopAudio(); LoadAudio(_audioPath, reuseWaveform: true); return; }
                // WPF :723: after the end a Play replays the clip from its start.
                if (!_isPlaying && _audioHeldAtEnd) { _audioHeldAtEnd = false; _currentSec = 0; }
                try { if (_isPlaying) _localAudio.Pause(); else { _audioEndedIdle = false; _localAudio.Play(); } }
                catch (Exception ex) { AudioFailed(); Log.Warning(ex, "Deeper audio start failed"); return; }
                _isPlaying = !_isPlaying;
                _txtPlayPauseGlyph.Kind = _isPlaying ? IconKind.Pause : IconKind.Play;
                _txtStatus.Text = Loc.Get(_isPlaying ? "deeper_player_status_playing" : "deeper_player_status_stopped");
                UpdateStatusPill();
                return;
            }
            if (_loadedEnhancement == null && _durationSec <= 0)
            {
                _txtStatus.Text = Loc.Get("deeper_player_status_pick_first");
                return;
            }

            if (!_isVideoMode || !_videoNavigated)
            {
                IngestErrorLine("video playback unavailable");
                return;
            }

            // Awaited, and the state flips only on the script's "ok". A page with no <video> yet —
            // still loading, an error page, a navigation the gate refused — returns "" and the
            // press reads as having done nothing, which is what happened. Flipping first and
            // letting the poll correct it would show ⏸ / LIVE / "Playing" in the meantime, and on
            // a page that never grows a video element it would never be corrected at all.
            var want = !_isPlaying;
            if (want) TickDeeper(bindVideo: true); // WPF rebinds after Stop before Play.
            var load = _videoLoad;
            if (want) _ = _videoBrowser.SetEngineMutedAsync(false);
            var result = await _videoBrowser.InvokeScriptAsync(
                DeeperPreview.Invoke(want ? "l.play();" : "l.pause();"));
            if (_closing || load != _videoLoad || !_isVideoMode || !_videoNavigated
                || DeeperPreview.Unquote(result) != "ok")
                return;
            _isPlaying = want;
            _txtPlayPauseGlyph.Kind = _isPlaying ? IconKind.Pause : IconKind.Play;
            _txtStatus.Text = Loc.Get(_isPlaying ? "deeper_player_status_playing" : "deeper_player_status_stopped");
            UpdateStatusPill();
        }

        private void BtnStop_Click()
        {
            ++_videoLoad; // Discard a pending Play/Pause result and time readback.
            EndVideoWatch();
            StopAudio();
            if (_isVideoMode && _videoNavigated)
                _ = _videoBrowser.InvokeScriptAsync(DeeperPreview.Invoke("l.pause(); l.currentTime=0;"));
            _isPlaying = false;
            _currentSec = 0;
            _txtPlayPauseGlyph.Kind = IconKind.Play;
            _txtCurrent.Text = "0:00";
            UpdatePlayhead(0);
            _txtStatus.Text = Loc.Get("deeper_player_status_stopped");
            UpdateStatusPill();
        }

        private void AdjustVideoZoom(double delta)
        {
            _videoBrowser.SetBrowserZoom(Math.Clamp((_videoBrowser.BrowserZoom ?? 1.0) + delta, 0.25, 5.0));
        }

        /// <summary>
        /// Toggles the page's own picture-in-picture, the same way the WPF handler's injected JS
        /// did. Whether it works is the engine's call, not ours: WebKitGTK may not implement the
        /// W3C API, and Chromium rejects requestPictureInPicture without user activation — a
        /// host-invoked script may not count as one. So the script reports what happened and the
        /// answer goes in the event log, rather than the button appearing to have worked.
        /// </summary>
        private async void BtnPictureInPicture_Click()
        {
            if (!_videoBrowser.HasEngine) return;
            var result = DeeperPreview.Unquote(await _videoBrowser.InvokeScriptAsync(
                DeeperPreview.LargestVideo(
                    "try{ if(document.pictureInPictureElement){document.exitPictureInPicture();return 'exit';}"
                    + "if(!document.pictureInPictureEnabled)return 'picture-in-picture not supported by this engine';"
                    + "l.requestPictureInPicture().catch(function(){});return 'enter';}"
                    + "catch(e){return e.name+': '+e.message;}")));
            // The shared finder answers "" for a page with no video where this site's own copy
            // answered 'no video on page'. Mapped back here rather than parameterising the finder
            // for one caller: the event-log line is what makes a press on a videoless page visible.
            if (result.Length == 0) result = "no video on page";
            // ponytail: requestPictureInPicture is a promise, so an ASYNC rejection (Chromium's
            // "requires user activation") is swallowed by that .catch and reads as 'enter' here.
            // Reporting it needs WebMessageReceived, which NativeWebView has — a bridge worth
            // building once something else needs one, not for this button alone.
            if (result is not ("enter" or "exit" or "")) IngestErrorLine("picture-in-picture: " + result);
        }

        private void SliderVolume_PropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property != RangeBase.ValueProperty) return;
            // WPF EnhancementPlayerWindow.xaml.cs:1017-1029: a hand-moved slider ends a mute, the
            // value reaches the page's video too, and a muted 0 is never persisted.
            if (!_muteChanging) _volumeBeforeMute = null;
            if (_localAudio != null) _localAudio.Volume = (int)_sliderVolume.Value;
            if (_isVideoMode && _videoNavigated && !_pollDisabled)
                _ = _videoBrowser.InvokeScriptAsync(DeeperPreview.Invoke(VideoVolumeScript()));
            var volume = (int)_sliderVolume.Value;
            if (_volumeBeforeMute == null && CoreSettings.Current.DeeperPlayerVolume != volume)
            {
                CoreSettings.Current.DeeperPlayerVolume = volume;
                CoreSettings.Save();
            }
        }

        // WPF xaml.cs:1025,1431,1841 set the slider's volume on the video source at bind time and on
        // every NavigationCompleted. There is no navigation event here, so the poll carries it: the
        // stamp lives on the element, which a new page or a late-mounted player starts without.
        private string VideoVolumeScript()
        {
            var v = (_sliderVolume.Value / 100.0).ToString("0.###", CultureInfo.InvariantCulture);
            return "l.volume=" + v + ";l._ccpVol=" + v + ";";
        }

        // ====================================================================================
        // UI tick
        // ====================================================================================

        private void UiTimer_Tick(object? sender, EventArgs e)
        {
            TickPlayerInput();
            _deeperMinutes.Follow(_deeperHost?.IsActivelyPlaying == true);
            if (_miniScrubbing) return;

            if (_isVideoMode)
            {
                _ = PollVideoTimeAsync();
                // WPF UiTimer_Tick (player.xaml.cs:1081): in video mode the glyph follows the page's last-read
                // playing state on every tick, so the pause glyph a finished load shows lasts one tick on a paused page.
                if (_videoNavigated) _txtPlayPauseGlyph.Kind = _isPlaying ? IconKind.Pause : IconKind.Play;
            }
            else if (_localAudio != null && !_audioHeldAtEnd)
            {
                _currentSec = _localAudio.PositionSeconds;
                _durationSec = _localAudio.DurationSeconds;
                if (!_audioDurationRemembered && _durationSec > 0 && double.IsFinite(_durationSec))
                {
                    _audioDurationRemembered = true;
                    RememberAudioDuration(_audioPath, _durationSec);
                }
                UpdateAudioWaveform();
            }

            if (!_isVideoMode) TickDeeper();
            _txtCurrent.Text = FormatTime(_currentSec);
            if (_durationSec > 0) _txtTotal.Text = FormatTime(_durationSec);
            if (!_isVideoMode) UpdatePlayhead(Fraction());

            UpdateMiniPlayheadX();
            UpdateMiniTimelineReadout();
            RefreshNowRegionOverlay();
            UpdateStatusPill();
        }

        private double Fraction() => _durationSec > 0 ? _currentSec / _durationSec : 0;

        /// <summary>
        /// BrowserVideoTimeSource's core, minus the engine binding: read currentTime/duration/paused
        /// off the page each tick so the read-out, playhead, region overlay and mini-timeline
        /// describe the video rather than a field nothing writes.
        ///
        /// Re-entrancy matters — the tick is 100 ms and a script round-trip through the adapter is
        /// not guaranteed to be faster — so a poll in flight skips the next tick rather than
        /// queueing. A poll that throws stops polling for good: 10 failures a second into the log
        /// helps nobody, and the read-out simply stops moving.
        /// </summary>
        private async Task PollVideoTimeAsync()
        {
            if (_pollInFlight || _pollDisabled || !_videoNavigated) return;
            _pollInFlight = true;
            var load = _videoLoad;
            try
            {
                var v = (_sliderVolume.Value / 100.0).ToString("0.###", CultureInfo.InvariantCulture);
                var raw = await _videoBrowser.InvokeScriptAsync(DeeperPreview.LargestVideo(
                    "if(l._ccpVol!==" + v + "){" + VideoVolumeScript() + "}"
                    + "var r=l.getBoundingClientRect(),w=window.innerWidth||1,h=window.innerHeight||1;"
                    + "return l.currentTime+'|'+(l.duration||0)+'|'+(l.paused?0:1)+'|'+r.left/w+'|'+r.top/h+'|'+r.width/w+'|'+r.height/h;", playerScroll: true));

                if (load != _videoLoad || _pollDisabled || !_videoNavigated) return;
                var parts = DeeperPreview.Unquote(raw).Split('|');
                if (parts.Length != 3 && parts.Length != 7) return;
                if (parts.Length == 7)
                {
                    var rect = new double[4];
                    var ok = true;
                    for (var i = 0; i < 4 && ok; i++)
                        ok = double.TryParse(parts[3 + i], NumberStyles.Float, CultureInfo.InvariantCulture, out rect[i]) && double.IsFinite(rect[i]);
                    if (ok) _videoRect = rect;
                }
                // "Loading video" is hidden by the finished navigation alone (OnVideoNavigationFinished), as in WPF.
                var validCurrent = double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var cur) && double.IsFinite(cur);
                if (validCurrent)
                    _currentSec = cur;
                var validDuration = double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var dur)
                    && dur > 0 && double.IsFinite(dur);
                if (validDuration)
                {
                    _durationSec = dur;
                    if (!_videoDurationRemembered && _videoDurationKey != null)
                    {
                        _videoDurationRemembered = true;
                        RememberVideoDuration(_videoDurationKey, dur);
                    }
                }

                // The page can start or stop playing without us — an autoplay, an ad, the user
                // clicking the video's own controls. Follow it, or the pill lies the other way.
                var playing = parts[2] == "1";
                if (playing != _isPlaying)
                {
                    // Preview bugs 12 and 27: a start from the page (its own controls, an autoplay) is a start too,
                    // so a reactive enhancement with the camera off gets the same one banner offer as the Play button.
                    if (playing) OfferWebcamBeforePlay();
                    _isPlaying = playing;
                    _txtPlayPauseGlyph.Kind = playing ? IconKind.Pause : IconKind.Play;
                }
                // EnhancementEngine.cs:675-688: furthest position, and finished near the end whether
                // or not the page paused (a looping or auto-advancing player never does). Once per load.
                _videoHadDuration |= validDuration;
                if (validCurrent && cur > _videoMaxSec) _videoMaxSec = cur;
                if (!_videoFinished && validCurrent && validDuration && cur >= dur - 0.75)
                {
                    _videoFinished = true;
                    NotifyPlaybackFinished();
                }
                TickDeeper();
            }
            catch (Exception ex)
            {
                if (load != _videoLoad) return;
                _pollDisabled = true;
                Log.Debug("EnhancementPlayer: video time poll disabled after {Error}", ex.Message);
            }
            finally { _pollInFlight = false; }
        }


        private void UpdateMiniTimelineReadout()
        {
            try
            {
                var totalSec = _durationSec > 0 ? _durationSec : _miniTotalSeconds;
                _txtMiniTimelineReadout.Text = $"{FormatTime(_currentSec)} / {FormatTime(totalSec)}";
            }
            catch { }
        }

        // ====================================================================================
        // Waveform render + scrub
        // ====================================================================================

        private void RenderWaveform()
        {
            if (_peaks == null || _peaks.Length == 0)
            {
                _waveformPath.Data = null;
                return;
            }

            var w = _waveformCanvas.Bounds.Width;
            var h = _waveformCanvas.Bounds.Height;
            if (w <= 0 || h <= 0) return;

            var midY = h / 2.0;
            var amp = (h - 4) / 2.0;
            var geom = new StreamGeometry();
            using (var ctx = geom.Open())
            {
                int samples = Math.Min(_peaks.Length, Math.Max(64, (int)w));
                for (int i = 0; i < samples; i++)
                {
                    var x = (double)i / (samples - 1) * w;
                    var idx = (int)Math.Round((double)i / (samples - 1) * (_peaks.Length - 1));
                    var v = Math.Clamp(_peaks[idx], 0f, 1f);
                    ctx.BeginFigure(new Point(x, midY - v * amp), isFilled: false);
                    ctx.LineTo(new Point(x, midY + v * amp));
                    ctx.EndFigure(false);
                }
            }
            _waveformPath.Data = geom;
        }

        private void UpdatePlayhead(double frac)
        {
            var w = _waveformCanvas.Bounds.Width;
            var h = _waveformCanvas.Bounds.Height;
            if (w <= 0 || h <= 0) return;
            var x = Math.Clamp(frac, 0, 1) * w;
            _playheadLine.StartPoint = new Point(x, 0);
            _playheadLine.EndPoint = new Point(x, h);
        }

        private void WaveformCanvas_PointerPressed(object? sender, PointerPressedEventArgs e)
        {
            var w = _waveformCanvas.Bounds.Width;
            if (w <= 0 || _durationSec <= 0) return;
            var frac = Math.Clamp(e.GetPosition(_waveformCanvas).X / w, 0, 1);
            // WPF EnhancementPlayerWindow.xaml.cs:1180.
            _audioHeldAtEnd = false;
            if (_localAudio != null) _localAudio.PositionSeconds = frac * _durationSec;
            _currentSec = frac * _durationSec;
            TickDeeper();
            UpdatePlayhead(frac);
        }

        // ====================================================================================
        // Host UI (WPF: UpdateHostUi + RefreshFileContextStrip)
        // ====================================================================================

        private void UpdateHostUi(Enhancement? enh, string? path)
        {
            StopDeeper();
            _loadedEnhancement = enh;
            _loadedFilePath = path;
            var name = string.IsNullOrEmpty(enh?.Metadata?.Name) ? "(untitled)" : enh.Metadata.Name;
            Title = enh == null ? Loc.Get("deeper_player_title")
                : string.Format(Loc.Get("deeper_player_window_title_fmt"), name);

            if (enh == null)
            {
                _txtEnhPath.Text = Loc.Get("deeper_player_no_enh");
                _txtEnhMetadata.Text = "";
                _btnUnloadEnhancement.IsVisible = false;
                _txtEnhSource.IsVisible = false;
                _sourcePill.IsVisible = false;
                ShowMediaPaneFor(MediaTypes.Audio); // default back to audio UI
                RefreshFileContextStrip(null, null);
                OnEnhancementLoadedForMini(null);
                UpdateStatusPill();
                return;
            }

            ClearHint(); // WPF xaml.cs:1262: a new enhancement clears the hint; unload does not.
            _txtEnhPath.Text = path ?? "";
            _btnUnloadEnhancement.IsVisible = true;
            _btnCreateNewEnhancement.IsVisible = false;

            // Discovery-source badge
            var key = _lastDiscoverySource switch
            {
                DiscoverySource.Library => "deeper_player_enh_source_library",
                DiscoverySource.Sidecar => "deeper_player_enh_source_sidecar",
                DiscoverySource.Embedded => "deeper_player_enh_source_embedded",
                DiscoverySource.PromotedFromEmbedded => "deeper_player_enh_source_library",
                DiscoverySource.Url => "deeper_player_enh_source_url",
                _ => "deeper_player_enh_source_manual",
            };
            _txtEnhSource.Text = Loc.Get(key);
            _txtEnhSource.IsVisible = true;

            ShowMediaPaneFor(enh.MediaType);
            if (enh.MediaType == MediaTypes.Video && IsRemoteVideoUrl(enh.MediaSource))
            {
                LoadVideoUrl(enh.MediaSource);
            }
            else if (enh.MediaType == MediaTypes.Video
                     && !string.IsNullOrEmpty(enh.MediaSource)
                     && File.Exists(enh.MediaSource))
            {
                LoadLocalVideo(enh.MediaSource);
            }
            else if (!string.Equals(enh.MediaType, MediaTypes.Video, StringComparison.OrdinalIgnoreCase))
            {
                // WPF EnhancementPlayerWindow.xaml.cs:1303-1307: an audio enhancement over a still-loaded
                // video (editor Preview, a catalogue pick) tears the video down first.
                TearDownVideo();
            }

            RefreshFileContextStrip(enh, path);
            OnEnhancementLoadedForMini(enh);
            UpdateStatusPill();
        }

        private void RefreshFileContextStrip(Enhancement? enh, string? path)
        {
            if (enh == null)
            {
                _txtEnhName.Text = Loc.Get("deeper_player_no_enh");
                _txtEnhMetadata.Inlines = new InlineCollection();
                _txtEnhPath.IsVisible = false;
                _mediaTypeIcon.Kind = IconKind.MusicNote2;
                _mediaTypeIconBg.Background = Res("DeeperHubAudioBadgeBgBrush");
                _sourcePill.IsVisible = false;
                _btnOpenInEditor.IsVisible = false;
                return;
            }

            _txtEnhName.Text = string.IsNullOrEmpty(enh.Metadata?.Name) ? "(untitled)" : enh.Metadata!.Name;

            var isVideo = string.Equals(enh.MediaType, MediaTypes.Video, StringComparison.OrdinalIgnoreCase);
            _mediaTypeIcon.Kind = isVideo ? IconKind.Video : IconKind.MusicNote2;
            _mediaTypeIconBg.Background = Res(isVideo ? "DeeperHubVideoBadgeBgBrush" : "DeeperHubAudioBadgeBgBrush");

            // Inline meta line: creator · sourceGlyph source · counts.
            var creator = enh.Metadata?.Creator;
            var (srcGlyph, srcText) = DescribeMediaSource(enh);
            int regions = enh.Regions?.Count ?? 0;
            int rules = enh.Rules?.Count ?? 0;
            int haptics = 0;
            if (enh.HapticTracks != null)
                foreach (var t in enh.HapticTracks) haptics += t?.Events?.Count ?? 0;

            // creator · [source icon] source · counts; the icon rides inline (Fluent icons L6).
            var meta = new InlineCollection();
            if (!string.IsNullOrWhiteSpace(creator)) meta.Add(new Run(creator + "  ·  "));
            if (!string.IsNullOrWhiteSpace(srcText))
            {
                meta.Add(new InlineUIContainer(new IconGlyph { Kind = srcGlyph, Size = _txtEnhMetadata.FontSize })
                    { BaselineAlignment = BaselineAlignment.Center });
                meta.Add(new Run(" " + srcText + "  ·  "));
            }
            meta.Add(new Run(Loc.GetF("deeper_player_meta_counts_fmt", regions, rules, haptics)));
            _txtEnhMetadata.Inlines = meta;

            // TxtEnhPath stays hidden — the popover surfaces the raw path; the name's tooltip
            // carries it as a discoverable detail.
            _txtEnhPath.Text = path ?? "";
            _txtEnhPath.IsVisible = false;
            ToolTip.SetTip(_txtEnhName, path ?? "");

            _sourcePill.IsVisible = true;
            _btnOpenInEditor.IsVisible = true;
        }

        private static (IconKind Glyph, string Text) DescribeMediaSource(Enhancement enh)
        {
            var src = enh.MediaSource;
            if (string.IsNullOrWhiteSpace(src)) return (IconKind.Warning, Loc.Get("deeper_player_source_missing"));
            if (src.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || src.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                try { return (IconKind.Globe, new Uri(src).Host); } catch { return (IconKind.Globe, src); }
            }
            if (File.Exists(src)) return (IconKind.Checkmark, System.IO.Path.GetFileName(src));
            return (IconKind.Warning, System.IO.Path.GetFileName(src));
        }

        private void ShowMediaPaneFor(string? mediaType)
        {
            var isVideo = string.Equals(mediaType, MediaTypes.Video, StringComparison.OrdinalIgnoreCase);
            _isVideoMode = isVideo;
            _audioFileRow.IsVisible = !isVideo;
            _audioPane.IsVisible = !isVideo;
            if (!isVideo) ExitVideoFullscreen();
            _videoPane.IsVisible = isVideo;
            _browserZoomCluster.IsVisible = isVideo;
            // WPF xaml.cs:1361-1364: volume stays up in video mode, the slider drives the page's video.
            _volumePanel.IsVisible = true;
            _btnPictureInPicture.IsVisible = isVideo;
        }

        // ====================================================================================
        // Event log (Mission 3)
        // ====================================================================================

        private void IngestActionLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            AppendLogEntry(new EventLogEntry
            {
                Category = EventLogEntry.EventLogCategory.Action,
                Description = line,
            });
        }

        private void IngestDiagnosticLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            // Best-effort: lines that loudly say "error" / "fail" land in the Error bucket even when
            // they came via the Diagnostic event.
            var lower = line.ToLowerInvariant();
            var cat = (lower.Contains("error") || lower.Contains("fail") || lower.Contains("rejected"))
                ? EventLogEntry.EventLogCategory.Error
                : EventLogEntry.EventLogCategory.Engine;
            AppendLogEntry(new EventLogEntry { Category = cat, Description = line });
        }

        private void IngestErrorLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            AppendLogEntry(new EventLogEntry { Category = EventLogEntry.EventLogCategory.Error, Description = line });
        }

        private void AppendLogEntry(EventLogEntry entry)
        {
            _logEntries.Insert(0, entry);
            while (_logEntries.Count > MaxLogEntries)
                _logEntries.RemoveAt(_logEntries.Count - 1);
            RefreshEventList();
            UpdateFilterCounts();
        }

        /// <summary>
        /// WPF filtered through a CollectionViewSource with a Filter predicate. Avalonia has no
        /// ICollectionView, and the list is capped at 30 rows.
        /// ponytail: re-projects the whole list on every append; swap for an incremental view if it
        /// ever holds more than a screenful.
        /// </summary>
        private void RefreshEventList()
        {
            _lstEvents.ItemsSource = _logEntries.Where(LogEntryFilter).ToList();
        }

        private bool LogEntryFilter(EventLogEntry e) => _activeFilter switch
        {
            "action" => e.Category == EventLogEntry.EventLogCategory.Action,
            "engine" => e.Category == EventLogEntry.EventLogCategory.Engine,
            "error" => e.Category == EventLogEntry.EventLogCategory.Error,
            _ => true,
        };

        private void UpdateFilterCounts()
        {
            try
            {
                int action = 0, engine = 0, error = 0;
                foreach (var e in _logEntries)
                {
                    switch (e.Category)
                    {
                        case EventLogEntry.EventLogCategory.Action: action++; break;
                        case EventLogEntry.EventLogCategory.Engine: engine++; break;
                        case EventLogEntry.EventLogCategory.Error: error++; break;
                    }
                }
                _txtFilterCountAll.Text = _logEntries.Count.ToString(CultureInfo.InvariantCulture);
                _txtFilterCountActions.Text = action.ToString(CultureInfo.InvariantCulture);
                _txtFilterCountEngine.Text = engine.ToString(CultureInfo.InvariantCulture);
                _txtFilterCountErrors.Text = error.ToString(CultureInfo.InvariantCulture);
            }
            catch { }
        }

        private void EventFilterPill_Click(ToggleButton? clicked)
        {
            if (clicked == null) return;
            // Force single-select: ignore unchecks (re-check the clicked pill if the user tried to
            // deselect the active filter), and uncheck the other three.
            if (clicked.IsChecked != true) { clicked.IsChecked = true; return; }
            _activeFilter = (clicked.Tag as string ?? "all").ToLowerInvariant();
            foreach (var pill in new[] { _pillAll, _pillActions, _pillEngine, _pillErrors })
            {
                if (ReferenceEquals(pill, clicked)) continue;
                pill.IsChecked = false;
            }
            RefreshEventList();
        }

        private void BtnClearEvents_Click()
        {
            _logEntries.Clear();
            RefreshEventList();
            UpdateFilterCounts();
        }

        private void BtnCollapseEventLog_Click()
        {
            _eventLogCollapsed = !_eventLogCollapsed;
            if (_eventLogCollapsed)
            {
                _eventLogExpandedHeight = _eventScroll.MaxHeight > 0 ? _eventScroll.MaxHeight : 140;
                _eventScroll.MaxHeight = 0;
                _eventScroll.IsVisible = false;
                _txtCollapseGlyph.Kind = IconKind.ChevronUp;
            }
            else
            {
                _eventScroll.MaxHeight = _eventLogExpandedHeight;
                _eventScroll.IsVisible = true;
                _txtCollapseGlyph.Kind = IconKind.ChevronDown;
            }
        }

        // ====================================================================================
        // Header: Open in editor + status pill + Change popover
        // ====================================================================================

        private void JumpToEditorForCurrentEnhancement(string? ruleId)
        {
            // WPF EnhancementPlayerWindow.Mission3.cs:291. ruleId is unused there too.
            if (_loadedEnhancement == null) return;
            var path = _loadedFilePath;

            // In-memory only (editor preview / embedded tag): focus the owning editor if any.
            if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path))
            {
                if (Owner is DeeperEditorWindow owner) owner.Activate();
                return;
            }

            // Dedupe: one editor per file.
            foreach (var ed in DeeperEditorWindow.OpenEditors)
            {
                if (!string.Equals(ed.LoadedFilePath, path, StringComparison.OrdinalIgnoreCase)) continue;
                if (ed.WindowState == WindowState.Minimized) ed.WindowState = WindowState.Normal;
                ed.Activate();
                return;
            }

            // WPF MainWindow.DeeperTab.cs:628: shell ownership refreshes the hub on close.
            if ((Owner as Windows.MainShellWindow ?? Windows.MainShellWindow.Current) is { IsVisible: true } mainShell)
            {
                mainShell.OpenDeeperEditorFromPlayer(path);
                return;
            }

            // MainWindow.OpenDeeperFile: re-read the file (never share this player's live object
            // with the editor), record it as recent, open the editor.
            try
            {
                var fresh = EnhancementSerializer.LoadFromFile(path!);
                DeeperEditorWindow.TouchRecent(path!);
                // WPF Owner=MainWindow (OpenDeeperEditor); the shell owns it when it is up.
                var editor = new DeeperEditorWindow(fresh, path);
                if (Windows.MainShellWindow.Current is { IsVisible: true } shell) editor.Show(shell);
                else editor.Show();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Player: open-in-editor route failed");
                _ = Dialogs.MessageDialog.ShowAsync(this, "Deeper", ex.Message, Dialogs.MessageIcon.Warning);
            }
        }

        private void BtnChange_Click() => _changePopup.IsOpen = !global::ConditioningControlPanel.Avalonia.Controls.FadePopup.IsUp(_changePopup);   // a press during the fade-out reopens, as on WPF

        /// <summary>Status pill state machine: Empty / Loaded / Live.</summary>
        private void UpdateStatusPill()
        {
            try
            {
                var enh = _loadedEnhancement;
                if (enh == null)
                {
                    _statusPillText.Text = Loc.Get("deeper_player_pill_empty");
                    _statusPillText.Foreground = Res("TextMutedBrush");
                    _statusPill.Background = Res("DeeperAccentTransparent20Brush");
                    _statusPill.BorderBrush = Res("DeeperAccentTransparent40Brush");
                    return;
                }

                if (_isPlaying)
                {
                    _statusPillText.Text = Loc.Get("deeper_player_pill_live");
                    var accent = Res("DeeperAccentBrush");
                    _statusPillText.Foreground = Brushes.White;
                    _statusPill.Background = accent;
                    _statusPill.BorderBrush = accent;
                }
                else
                {
                    _statusPillText.Text = Loc.Get("deeper_player_pill_loaded");
                    var soft = Res("DeeperAccentSoftBrush");
                    _statusPillText.Foreground = soft;
                    _statusPill.Background = Res("DeeperAccentTransparent20Brush");
                    _statusPill.BorderBrush = soft;
                }
            }
            catch { }
        }

        // ====================================================================================
        // Mini-timeline read-out (regions + rule pins + playhead)
        // ====================================================================================

        private void OnEnhancementLoadedForMini(Enhancement? enh)
        {
            _miniEnhancement = enh;
            if (enh == null)
            {
                _miniTimelinePanel.IsVisible = false;
                return;
            }
            _miniTimelinePanel.IsVisible = true;
            RebuildMiniTimeline();
        }

        private void RebuildMiniTimeline()
        {
            try
            {
                _miniTimelineCanvas.Children.Clear();
                var enh = _miniEnhancement;
                if (enh == null) return;
                var w = _miniTimelineCanvas.Bounds.Width;
                var h = _miniTimelineCanvas.Bounds.Height;
                if (w <= 0 || h <= 0) return;

                // Prefer the media duration so the canvas spans the whole clip; fall back to the
                // enhancement's own content extent (floored at 60s).
                var total = GetEffectiveTimelineTotal(enh);
                if (total <= 0) return;
                _miniTotalSeconds = total;

                // Region bands — full height, colour from metadata.
                if (enh.Regions != null)
                {
                    foreach (var r in enh.Regions)
                    {
                        if (r == null) continue;
                        double rs = Math.Max(0, r.Start);
                        double re = Math.Max(rs, r.End);
                        if (re <= 0) continue;
                        var x1 = (rs / total) * w;
                        var x2 = (re / total) * w;
                        var bw = Math.Max(2, x2 - x1);
                        var brush = ParseHexBrush(r.Color, fallbackResourceKey: "DeeperAccentBrush");
                        var fill = brush is ISolidColorBrush sb
                            ? new SolidColorBrush(Color.FromArgb(110, sb.Color.R, sb.Color.G, sb.Color.B))
                            : Res("DeeperAccentTransparent40Brush");
                        var rect = new Rectangle
                        {
                            Width = bw,
                            Height = Math.Max(0, h - 2),
                            Fill = fill,
                            Stroke = brush,
                            StrokeThickness = 1,
                            RadiusX = 2,
                            RadiusY = 2,
                        };
                        ToolTip.SetTip(rect, string.IsNullOrEmpty(r.Label) ? r.Id : r.Label);
                        Canvas.SetLeft(rect, x1);
                        Canvas.SetTop(rect, 1);
                        _miniTimelineCanvas.Children.Add(rect);

                        // Label printed on the band when there's room.
                        if (bw >= 40 && !string.IsNullOrEmpty(r.Label))
                        {
                            var tb = new TextBlock
                            {
                                Text = r.Label,
                                Foreground = Brushes.White,
                                FontSize = 9,
                                FontWeight = FontWeight.SemiBold,
                                IsHitTestVisible = false,
                            };
                            Canvas.SetLeft(tb, x1 + 4);
                            Canvas.SetTop(tb, (h - 12) / 2.0);
                            _miniTimelineCanvas.Children.Add(tb);
                        }
                    }
                }

                // Rule pins — TimeReached only. Other rule types are represented by their
                // constraint region's band.
                if (enh.Rules != null)
                {
                    foreach (var rule in enh.Rules)
                    {
                        if (rule?.Trigger is not TimeReachedTrigger tr) continue;
                        var t = Math.Max(0, tr.Time);
                        if (t > total) continue;
                        var x = (t / total) * w;
                        var line = new Line
                        {
                            StartPoint = new Point(x, 1),
                            EndPoint = new Point(x, h - 1),
                            Stroke = Brushes.Orange,
                            StrokeThickness = 1.5,
                            StrokeDashArray = new AvaloniaList<double> { 2, 2 },
                            IsHitTestVisible = false,
                        };
                        _miniTimelineCanvas.Children.Add(line);
                        // Small flag at top — 5x4 triangle.
                        var flag = new Polygon
                        {
                            Points = new List<Point>
                            {
                                new(x - 3, 1),
                                new(x + 3, 1),
                                new(x, 5),
                            },
                            Fill = Brushes.Orange,
                            IsHitTestVisible = false,
                        };
                        _miniTimelineCanvas.Children.Add(flag);
                    }
                }

                // Playhead — solid accent line.
                var ph = new Line
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(0, h),
                    Stroke = Res("DeeperAccentBrush"),
                    StrokeThickness = 2,
                    IsHitTestVisible = false,
                    Tag = "playhead",
                };
                _miniTimelineCanvas.Children.Add(ph);

                UpdateMiniPlayheadX();
            }
            catch (Exception ex)
            {
                Log.Debug("Player: mini-timeline build failed: {Error}", ex.Message);
            }
        }

        private void UpdateMiniPlayheadX()
        {
            if (_miniEnhancement == null) return;
            var w = _miniTimelineCanvas.Bounds.Width;
            if (w <= 0) return;

            // Recompute the effective total each tick — a video's duration isn't known until its
            // metadata loads. Whenever the canonical total drifts more than ~1% from what the canvas
            // was last drawn against, force a rebuild so band positions catch up.
            var effective = GetEffectiveTimelineTotal(_miniEnhancement);
            if (effective <= 0) return;
            if (_miniTotalSeconds <= 0
                || Math.Abs(effective - _miniTotalSeconds) / Math.Max(effective, _miniTotalSeconds) > 0.01)
            {
                _miniTotalSeconds = effective;
                RebuildMiniTimeline();
                return; // rebuild placed a fresh playhead at x=0; next tick will move it
            }

            var x = Math.Clamp(_currentSec / _miniTotalSeconds, 0, 1) * w;
            foreach (var child in _miniTimelineCanvas.Children)
            {
                if (child is Line l && (l.Tag as string) == "playhead")
                {
                    l.StartPoint = new Point(x, l.StartPoint.Y);
                    l.EndPoint = new Point(x, l.EndPoint.Y);
                    break;
                }
            }
        }

        /// <summary>
        /// Canonical timeline-length resolver: the longer of the loaded media's duration and the
        /// enhancement's own content extent (which is itself floored at 60s), so a project with
        /// content past the media's end still surfaces its trailing rules and a project that ends
        /// early still spans the whole clip.
        /// </summary>
        private double GetEffectiveTimelineTotal(Enhancement enh)
            => Math.Max(_durationSec, ComputeMiniTotalSeconds(enh));

        private void MiniTimelineCanvas_PointerPressed(object? sender, PointerPressedEventArgs e)
        {
            try
            {
                if (_miniEnhancement == null) return;
                var w = _miniTimelineCanvas.Bounds.Width;
                if (w <= 0 || _miniTotalSeconds <= 0) return;
                // WPF Mission3.cs:707: audio needs its length first (a video seeks through the page and no-ops if not ready).
                if (_isVideoMode ? !_videoNavigated : _localAudio == null || _durationSec <= 0) return;

                e.Pointer.Capture(_miniTimelineCanvas);
                _miniScrubbing = true;
                SeekToMiniPosition(e.GetPosition(_miniTimelineCanvas).X);
                e.Handled = true;
            }
            catch { }
        }

        private void MiniTimelineCanvas_PointerMoved(object? sender, PointerEventArgs e)
        {
            try
            {
                var x = e.GetPosition(_miniTimelineCanvas).X;
                UpdateMiniHoverLabel(x);
                if (_miniScrubbing) SeekToMiniPosition(x);
            }
            catch { }
        }

        // WPF EnhancementPlayerWindow.Mission3.cs:734: m:ss under the pointer, kept in the strip.
        private void UpdateMiniHoverLabel(double xInCanvas)
        {
            var w = _miniTimelineCanvas.Bounds.Width;
            if (w <= 0 || _miniTotalSeconds <= 0 || _miniEnhancement == null)
            {
                _miniHoverLabel.IsVisible = false;
                return;
            }
            _txtMiniHoverTime.Text = FormatTime(Math.Clamp(xInCanvas / w, 0, 1) * _miniTotalSeconds);
            _miniHoverLabel.IsVisible = true;
            var labelW = _miniHoverLabel.Bounds.Width > 0 ? _miniHoverLabel.Bounds.Width : 36;
            var left = Math.Clamp(xInCanvas - labelW / 2, 0, Math.Max(0, w - labelW));
            _miniHoverLabel.Margin = new Thickness(left, 2, 0, 0);
        }

        private void MiniTimelineCanvas_PointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (!_miniScrubbing) return;
            try
            {
                _miniScrubbing = false;
                e.Pointer.Capture(null);
                // Final seek to the release point — covers the case where the last move fired
                // before the click landed.
                SeekToMiniPosition(e.GetPosition(_miniTimelineCanvas).X);
            }
            catch { }
        }

        private void SeekToMiniPosition(double xInCanvas)
        {
            var w = _miniTimelineCanvas.Bounds.Width;
            if (w <= 0 || _miniTotalSeconds <= 0) return;
            var frac = Math.Clamp(xInCanvas / w, 0, 1);
            _currentSec = frac * _miniTotalSeconds;
            // WPF EnhancementPlayerWindow.Mission3.cs:777-789 clamps audio to its duration.
            if (_localAudio != null)
            {
                _audioHeldAtEnd = false;
                _currentSec = Math.Clamp(_currentSec, 0, _durationSec);
                _localAudio.PositionSeconds = _currentSec;
                TickDeeper();
            }
            UpdateMiniPlayheadX();
            if (_isVideoMode && _videoNavigated)
            {
                _ = _videoBrowser.InvokeScriptAsync(DeeperPreview.Invoke(
                    "l.currentTime=" + _currentSec.ToString("0.###", CultureInfo.InvariantCulture) + ";"));
            }
        }

        private static double ComputeMiniTotalSeconds(Enhancement enh)
        {
            // Total = max(any region.End, any rule TimeReached time, any haptic event end). Falls
            // back to 60s if nothing has a time (a genuinely empty new enhancement).
            double max = 0;
            if (enh.Regions != null)
                foreach (var r in enh.Regions)
                    if (r != null) max = Math.Max(max, r.End);
            if (enh.Rules != null)
                foreach (var rule in enh.Rules)
                    if (rule?.Trigger is TimeReachedTrigger tr) max = Math.Max(max, tr.Time);
            if (enh.HapticTracks != null)
                foreach (var t in enh.HapticTracks)
                    if (t?.Events != null)
                        foreach (var ev in t.Events)
                            if (ev != null) max = Math.Max(max, ev.Start + ev.Duration);
            return max > 0 ? max : 60.0;
        }

        // ====================================================================================
        // "Now: [region]" overlay
        // ====================================================================================

        private void RefreshNowRegionOverlay()
        {
            try
            {
                var enh = _miniEnhancement;
                if (enh?.Regions == null || enh.Regions.Count == 0)
                {
                    _nowRegionPanel.IsVisible = false;
                    return;
                }
                Region? hit = null;
                foreach (var r in enh.Regions)
                {
                    if (r == null) continue;
                    if (_currentSec >= r.Start && _currentSec <= r.End) { hit = r; break; }
                }
                if (hit == null)
                {
                    _nowRegionPanel.IsVisible = false;
                    return;
                }
                _txtNowRegion.Text = string.IsNullOrEmpty(hit.Label) ? hit.Id : hit.Label;
                _nowRegionSwatch.Fill = ParseHexBrush(hit.Color, fallbackResourceKey: "DeeperAccentBrush");
                _nowRegionPanel.IsVisible = true;
            }
            catch { }
        }

        // ====================================================================================
        // Cleanup
        // ====================================================================================

        private void Window_Closing()
        {
            StopPlayNow();
            _deeperMinutes.Follow(false);
            _videoClosing = true; CancelEscHold();
            ExitVideoFullscreen();
            _videoBrowser.NavigationCompleted -= OnVideoNavigationCompleted;
            _videoBrowser.NavigationFinished -= OnVideoNavigationFinished;
            _videoBrowser.WebMessage -= OnVideoWebMessage;
            _closing = true; ++_videoLoad;
            EndVideoWatch();
            StopAudio();
            InvalidateWaveform();
            // Stop the tick timer first so no UI work is queued onto a dying window — and because
            // --render-all opens and closes every view in one process, a timer left running would
            // accumulate one live 100ms tick per view.
            try { _uiTimer?.Stop(); } catch { }
            try { if (_uiTimer != null) _uiTimer.Tick -= UiTimer_Tick; } catch { }
            _uiTimer = null;
            // The poll rides the tick, so stopping the timer stops it; the flag makes a poll that
            // is already in flight a no-op rather than a write into a closing window.
            _pollDisabled = true;
            try { _fetcher?.Dispose(); } catch { }
            _fetcher = null;
            ClearHint();
            _ownLibrary?.Dispose();   // the shell's library is the shell's to dispose
            _ownLibrary = null;
            // The rest of WPF's teardown lives in the partials: the webcam unsubscribe and the stop of a webcam
            // this session started are in EnhancementPlayerWindow.Webcam.cs OnClosed, and the time source and
            // rule host are unbound in EnhancementPlayerWindow.Speak.cs. The web view is disposed with the visual tree.
        }

        // ====================================================================================
        // Helpers
        // ====================================================================================

        private static IBrush ParseHexBrush(string? hex, string fallbackResourceKey)
        {
            if (!string.IsNullOrWhiteSpace(hex) && Color.TryParse(hex, out var c))
                return new SolidColorBrush(c);
            return Res(fallbackResourceKey);
        }

        private static IBrush Res(string key) =>
            Application.Current is { } app && app.TryFindResource(key, out var v) && v is IBrush b
                ? b
                : Brushes.Gray;

        // WPF EnhancementPlayerWindow.FormatTime is the same one-liner over the Core rule.
        private static string FormatTime(double seconds) => MediaDurationCache.Format(seconds);

        // ====================================================================================
        // Render sample. Placeholder data, never reachable from a production caller.
        // ====================================================================================

        private static Enhancement SampleEnhancement() => new()
        {
            MediaType = MediaTypes.Video,
            MediaSource = "https://hypnotube.com/video/sample-117314.html",
            Metadata = new EnhancementMetadata { Name = "Sample Enhancement", Creator = "CC Labs" },
            Regions =
            {
                new Region { Id = "r1", Label = "Induction", Start = 0, End = 35, Color = "#7B5CFF" },
                new Region { Id = "r2", Label = "Deepener", Start = 35, End = 95, Color = "#FF69B4" },
                new Region { Id = "r3", Label = "Emergence", Start = 95, End = 180, Color = "#4FD1C5" },
            },
            Rules =
            {
                new EnhancementRule { Trigger = new TimeReachedTrigger { Time = 60 } },
                new EnhancementRule { Trigger = new TimeReachedTrigger { Time = 120 } },
            },
        };

        private void SeedSampleEventLog()
        {
            IngestActionLine("spiral overlay -> on (intensity 0.6)");
            IngestDiagnosticLine("engine bound to video time source");
            IngestDiagnosticLine("webcam rule skipped: tracking not running");
            IngestErrorLine("haptic device not connected");
            IngestActionLine("flash burst -> 3 frames");
        }
    }
}
