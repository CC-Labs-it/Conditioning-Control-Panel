// PORTED from ConditioningControlPanel/MainWindow/MainWindow.xaml.cs (4,073 lines) — the app
// shell's main code-behind, and with its 83 sibling partials the largest view in the app
// (72,317 lines of C# plus 3,474 lines of XAML across ConditioningControlPanel/MainWindow/).
//
// The class is MainShellWindow, NOT MainWindow: this head already has a MainWindow (the
// diagnostics window RenderProof hosts views inside) and an AppShell, and the layer rules forbid
// overwriting either. Whether this becomes the startup window is a later layer's decision.
//
// WHAT THIS FILE DOES: load the XAML, wire the four window-level drag-and-drop events WPF
// declared as Window attributes, and hold the handful of members MainShellWindow.axaml
// dereferences that live in MainWindow.xaml.cs. Everything else in the WPF file reaches App.*,
// a service, a device, WebView2 or Win32 and was ported into the MainShellWindow.<Suffix>.cs
// partials, Platform/* and the tab views, not here; the inventory at the bottom is where each
// started from.
//
// Win32 in this file (10 P/Invokes), mapped rather than copied — user32/dwmapi do not exist on
// a net10.0 head:
//   DwmSetWindowAttribute(DWMWA_WINDOW_CORNER_PREFERENCE, DWMWCP_ROUND)
//        -> dropped. The rounded corner is the compositor's business on Linux; the accent frame
//           the app draws over it (GlassWindowEdge, CornerRadius 8) is in the XAML and unchanged.
//   SetForegroundWindow / BringWindowToTop / ShowWindow(SW_RESTORE)
//        -> Activate(), plus WindowState = Normal. All three collapse into the one call.
//   SetWindowPos(HWND_TOPMOST / HWND_NOTOPMOST, SWP_NOACTIVATE)
//        -> Window.Topmost, which Avalonia maps to _NET_WM_STATE_ABOVE. Ordering between our OWN
//           windows would be X11Overlay.RestackAbove; the shell never needs that — it is the
//           bottom of our own stack, not a member of the overlay band.
//   SetWindowPos(x, y, cx, cy) for the work-area clamp
//        -> Position/Width/Height. See MainShellWindow.WorkAreaFit.cs, which is a real port.
//   GetForegroundWindow / GetWindowThreadProcessId
//        -> dropped. "Is some OTHER process focused" has no portable answer and no Avalonia
//           equivalent; the shell used it to decide whether an ambient FX loop may run.
//           LOST BEHAVIOUR, named here so it is not lost silently.
//
// Also dropped, with nothing to map onto:
//   Window.CommandBindings + AvatarTubeWindow.OpenChatCommand ("OpenAvatarChat_Executed").
//        Avalonia has no RoutedCommand/CommandBinding; the chat window is opened by a service.
//   InputBindings (Ctrl+K palette and friends) — Avalonia uses KeyBindings; they are declared
//        in code by the WPF ctor, which is entirely App.*, so they went with it.
//
// DRAG AND DROP: WPF declared AllowDrop + Drop/DragEnter/DragOver/DragLeave as Window
// attributes. Avalonia routes those as attached events, so the XAML carries
// DragDrop.AllowDrop="True" and the four handlers are added in the constructor below.

using System;
using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Localization;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>
    /// One row of the header's mod switcher. PORTED verbatim from the nested
    /// <c>ModSelectorItem</c> at the bottom of MainWindow.xaml.cs, lifted to the namespace so the
    /// ComboBox's ItemTemplate can name it. <c>Brush</c> is Avalonia's, not WPF's.
    /// </summary>
    public sealed class ModSelectorItem
    {
        public string Id { get; }
        public string Name { get; }
        public IBrush AccentBrush { get; }
        public bool IsAction { get; }

        public ModSelectorItem(string id, string name, IBrush accentBrush, bool isAction = false)
        {
            Id = id;
            Name = name;
            AccentBrush = accentBrush;
            IsAction = isAction;
        }
    }

    public partial class MainShellWindow : Window
    {
        /// <summary>
        /// The header mod switcher's rows, rebuilt from App.Mods by InitializeModSelector
        /// (MainShellWindow.ModSwitch.cs). The sample row stays only on the headless render path,
        /// which has no mod service, so the chip still draws a name and an accent dot there.
        /// </summary>
        public ObservableCollection<ModSelectorItem> AvailableMods { get; } = new()
        {
            new ModSelectorItem("default", "Default", Brushes.HotPink),
        };

        /// <summary>The owner's call (tester thread, 11 December): the word PREVIEW in the title bar while the app runs on
        /// the preview profile (ccp-preview.ini beside the exe, CCP.Core/PreviewProfile). It is part of the title bar text's
        /// own value, so a Lockdown retitle (an override on top) and the text haunts (which put back the exact text they
        /// found, ccp-bugs #1877) both hand it back when they end. A literal like the SANDBOX badge: a build marker.</summary>
        internal static string ShellTitle(string version, bool preview) =>
            $"Conditioning Control Panel v{version}" + (preview ? " PREVIEW" : "");

        /// <summary>Whether this run is the preview profile (tests swap it).</summary>
        internal static Func<bool> PreviewTitle = () => global::ConditioningControlPanel.PreviewProfile.IsActive;

        public MainShellWindow()
        {
            AvaloniaXamlLoader.Load(this);
            Named<Grid>("RootGrid")?.Children.Add(new Platform.GpuSweepPixel { HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top });
            Opened += StartDiscoveryGuide;
            Title = ShellTitle(CoreReleaseContent.AppVersion, PreviewTitle());
            this.FindControl<TextBlock>("TxtTitleBarVersion")!.Text = Title;
            if (Platform.AccountSeed.Sync is { } sync)
            {
                sync.SyncHealthChanged += OnSyncHealthChanged;
                Closed += (_, _) => sync.SyncHealthChanged -= OnSyncHealthChanged;
                OnSyncHealthChanged(sync, sync.ConsecutiveSyncFailures);
            }
            void RefreshSyncTitle(object? sender, EventArgs e)
            {
                if (_syncIssueTitle) OnSyncHealthChanged(sender, 3);
            }
            ConditioningControlPanel.Localization.LocalizationManager.Instance.LanguageChanged += RefreshSyncTitle;
            Closed += (_, _) => ConditioningControlPanel.Localization.LocalizationManager.Instance.LanguageChanged -= RefreshSyncTitle;
            Closed += (_, _) => Platform.FriendsLanding.Stop(); // WPF Services/Friends/FriendsLanding.cs:75-82: ownerless notices must not hold exit.
            Closed += (_, _) => _directoryPillView.Dispose();
            Opened += (_, _) => StartChatHotkey();
            global::ConditioningControlPanel.Avalonia.Controls.ShellTips.Hook();
            InitializeLanguageSelector();
            InitializeQuestStamps(); // WPF header quest roster; releases service events on Closed.

            // WPF put these on the Window element itself; Avalonia routes them as attached events.
            HookResizeEdges();
            HookLauncherPanelFade();
            WirePanelDoorLink();   // declutter wave 2: Core PanelDoorLink's Lockdown check + fallback
            HookWindowChromeState();
            if (OperatingSystem.IsMacOS()) Platform.MacPanelChrome.Install(this);
            if (OperatingSystem.IsLinux())
                Opened += (_, _) => global::ConditioningControlPanel.Avalonia.Controls.Fx.TopLevelFrameSource.For(this).WatchIdlePressure();
            Opened += (_, _) => global::ConditioningControlPanel.Avalonia.Controls.Fx.TopLevelFrameSource.For(this).EaseBehindOtherPrograms();
            // No other window cadence control here (lane h8, WPF 7.4.5 parity): WPF never slows the panel's motion when the
            // mouse rests, and it stops only the loops that ask IsActive themselves (ChromeFx, BannerFx, DeeperFx,
            // AmbientFxCanvas and the rest, each ported with that gate); one-shots, the Home marquee and the other
            // loops keep moving on a visible panel that lost focus. Minimised or hidden still parks every clock
            // (FrameClock Gated, BeatLoop.Parked), as WPF draws nothing then.
            // handledEventsToo: a drop the Sessions tab already imported must still clear the overlay.
            AddHandler(DragDrop.DropEvent, Window_Drop, RoutingStrategies.Bubble, handledEventsToo: true);
            AddHandler(DragDrop.DragEnterEvent, Window_DragEnter);
            AddHandler(DragDrop.DragOverEvent, Window_DragOver);
            AddHandler(DragDrop.DragLeaveEvent, Window_DragLeave);

            // First launch? WPF claims the Welcomed latch from MainWindow's constructor
            // (MainWindow.xaml.cs:555) and opens the wizard once the window is up. Same here -
            // see MainShellWindow.FirstRun.cs, which owns both halves.
            HookFirstRun();
            HookDisplayNameAsk();
            HookProfileLoaded();

            // The rail's setup pass. Here, not in OnAttachedToVisualTree: a Window IS the visual
            // root, so that override never fires on it and the rail never opened.
            InitializeNavRail();
            HookLobbyBadge();
            InitializeProgramsToasts(); // WPF ProgramsTab.cs:1864-1940, Presets.cs:2013,2058
            InitializeChromeFx(); // WPF chrome message cue lifecycle
            InitFavoritesRail(); // MainShellWindow.FavoritesRail.cs (WPF MainWindow.xaml.cs:3501)
            ApplyEnableDeeper(); // MainShellWindow.DeeperTab.cs (WPF LoadSettings: rail door follows EnableDeeper)
            InitializeTabHistoryInput(); // MainShellWindow.TabHistory.cs (WPF MainWindow ctor)
            InitializePaletteShortcut(); // MainShellWindow.SectionChrome.cs (WPF EnsurePaletteShortcut, d858d6108)
            // The mod switcher's rows, the saved mod's palette and the pending first-run choice
            // (MainShellWindow.ModSwitch.cs). No-op on the headless render path (no App.Mods).
            AttachModSwitch();
            HookPanicEnabled();
            HookWallRings();   // MainShellWindow.Presets.cs: wall tile rings follow the flags
            InitializeEventFx(); // WPF EventFx.cs:276, hidden achievement rail burst
            HookCompanionEvents(); // WPF Companion XP/level/drain/switch subscriptions
            HookLevelDisplay(); // MainShellWindow.HeroFx.cs: header level/XP follow ProgressionBank
            HookAutonomy();     // MainShellWindow.Autonomy.cs: Takeover seeds; starts only on the user's switch
            InitializeDescentFuse(); // MainShellWindow.DescentFuse.cs (WPF MainWindow ctor); no-op without App.DescentCountdown
            InitializeProfileEquip();  // MainShellWindow.ProfileEquip.cs (WPF MainWindow.ProfileCosmetics.cs:449)
            InitializeProfileBubble(); // MainShellWindow.ProfileBubble.cs (WPF MainWindow ctor): face + reactions
            InitializeProfileVat();
            InitializeProfileFx();     // MainShellWindow.ProfileFx.cs: search glow + OG border loop gate
            InitializeLapseRows();   // MainShellWindow.LapseRows.cs: every conversion row (WPF MainWindow.Inbox.cs MaybePostConversionRows)
            InitializeInboxBadge(); // MainShellWindow.Inbox.cs (WPF MainWindow.Inbox.cs:27)
            WireNotificationHistory(); // MainShellWindow.NotificationHistory.cs (WPF MainWindow.xaml.cs:3767)
            InitializeIntakePassNudge();
            InitializeServerAnnouncement(); // MainShellWindow.Announcement.cs (WPF MainWindow.Marquee.cs:688)
            InitializeServerBanners(); // MainShellWindow.ServerBanners.cs (WPF MainWindow.Marquee.cs:649-826)
            InitializeJustDropDoor(); // MainShellWindow.JustDrop.cs (WPF MainWindow.xaml.cs:3793)
            RefreshIntakePassTile(); // startup Home has no ShowTab call
            if (Named<Grid>("RootGrid") is { } winterRoot) Overlays.WinterLayer.Attach(this, winterRoot, Overlays.WinterWindowKind.Panel);
            Controls.WinterGiftButton.Mount(this); // WPF WinterGiftButton.InstallMountHook: the present in WinterTopBarSlot, starts the gift service
            Platform.HolidayCardHead.Watch(this); // WPF HolidayCard.Watch: the holiday card, once per winter
            Platform.YearOneCardHead.Watch(this); // WPF MainWindow.xaml.cs:268: Year One card when owed
            InitializeFirstVisitPulses(); // MainShellWindow.TabTransitions.cs (WPF MainWindow.xaml.cs:3795-3830)
            InitializeLockdownGreys(); // MainShellWindow.Lockdown.cs (WPF Lab.cs:612/707)
            InitializeLockdownDoseEngine(); // MainShellWindow.LockdownDose.cs (WPF LockdownDoseKeeper.Install)
            InitializePossessionHost(); // MainShellWindow.Possession.cs (WPF Lab.cs:42 InitializePossessionHost)
            InitializeInviteTicket(); // MainShellWindow.InviteTicket.cs (WPF MainWindow.xaml.cs, main e2d4e35ef)
            InitializeInviteEnding(); // MainShellWindow.Patreon.cs (WPF MainWindow.xaml.cs:3590, main fbe161de2)
            InitializePremiumCelebration(); // MainShellWindow.Patreon.cs (WPF InitializePatreonTab + MainWindow.xaml.cs:3559)
            InitializeSubscribeStarDependents(); // WPF MainWindow.SubscribeStar.cs:28-48
            InitializePremiumSpark();       // MainShellWindow.PremiumSpark.cs (WPF MainWindow.PremiumSpark.cs)
            InitializeSparkleWallet();      // MainShellWindow.SparkleWallet.cs (WPF MainWindow.SparkleWallet.cs)
            InitializeWebcamLoadingSplash(); // MainShellWindow.WebcamSplash.cs (WPF MainWindow.xaml.cs:3631)
            InitializeOfflineModeUI(); // MainShellWindow.OfflineMode.cs (WPF MainWindow.Settings.cs:122)
            InitializeHelpButtons(); // MainShellWindow.HelpButtons.cs (WPF MainWindow.Presets.cs:35 SetupHelpButtons)
            InitializeDashboardFx(); // MainShellWindow.DashboardFx.cs (WPF MainWindow ctor -> InitializeDashboardFx)
            InitializeMotionChrome(); // MainShellWindow.SectionChrome.cs (WPF CmbMotionLevel_SelectionChanged, chrome half)
            InitializeBrowserSurfaceLifecycle(); // WPF MainWindow.xaml.cs:1987, browser disposal
            InitDashboardBrowserFold(); // MainShellWindow.DashboardFold.cs (WPF MainWindow.xaml.cs:3505)
            InitializeRememberButton(); // MainShellWindow.Remember.cs (WPF MainWindow.xaml.cs:3508)
            InitializeMicActivePill(); // MainShellWindow.SheListening.cs (WPF MainWindow.xaml.cs:3594 WireMicActivePill)
            InitializeTakeoverVoiceUi(); // MainShellWindow.TakeoverUi.cs (WPF MainWindow.TakeoverUi.cs:22 InitTakeoverVoiceUi)
            InitializeStatPills(); // MainShellWindow.UiUpdates.cs (WPF MainWindow.xaml.cs:3726 StartStatPillUpdateTimer)
            InitializeWebcamActivePill(); // MainShellWindow.SafetyPills.cs (WPF LabTab.cs:134 WireWebcamActivePill)
            InitializeFocusGaze();        // MainShellWindow.LabTab.cs (WPF MainWindow.xaml.cs:262 HookFocusGazeService)
            InitializeRapidBlinkStop();   // MainShellWindow.BlinkStop.cs (WPF LabTab.cs:168 WireRapidBlinkRecalibrateShortcut)
            InitializeRemoteControlOverlay(); // MainShellWindow.RemoteControl.cs (WPF MainWindow.RemoteControl.cs:784)
            InitializeLeashGate(); // MainShellWindow.LeashGate.cs (WPF MainWindow.Leash.cs InitializeLeash)
            // WPF MainWindow.xaml.cs:335: re-arm before the access-gated start.
            if (CoreSettings.Current.AwarenessStartOnLaunch)
                CoreSettings.Current.KeywordTriggersEnabled = true;
            Platform.KeywordTriggerHead.Sync(); // WPF MainWindow.xaml.cs:341: a saved-on switch arms at boot
            InitializeLeashHold(); // MainShellWindow.LeashHold.cs (WPF MainWindow.Leash.cs hold-to-cut)
            // WPF MainWindow.xaml.cs:3695: the tube is built on load when the companion is enabled.
            Opened += (_, _) => { if (CoreSettings.Current.AvatarEnabled && _avatarTubeWindow == null) InitializeAvatarTube(); };
            Closed += (_, _) => _avatarTubeWindow?.Close();
            // WPF MainWindow.xaml.cs:674: catalogue downloads open in the player.
            App.CatalogueLookup.SetOpener(OpenCatalogueEnhancement);
            Closed += (_, _) =>
            {
                StopEngineRamp();
                Overlays.GazeDebugCursor.CloseActive();
                StopLockdownPulse();
                Overlays.CornerGifOverlay.ReleaseHost(this);   // StartEngine made this shell the corner GIF host
                App.CatalogueLookup.ClearOpener(OpenCatalogueEnhancement);
                if (Platform.X11PanicKey.PushToTalk == OnPushToTalkKey)
                    Platform.X11PanicKey.PushToTalk = null;
            };
            // WPF MainWindow.xaml.cs:3531-3535: one forced share-status poll per launch.
            OnceOpened(() => PollCatalogueStatuses(force: true));
            // WPF MainWindow.xaml.cs:3837 (end of MainWindow_Loaded): MainShellWindow.PendingRegistration.cs.
            OnceOpened(ArmPendingRegistration);
            Opened += (_, _) => WireOnlineMeterPill();   // MainShellWindow.OnlineMeter.cs (WPF WireOnlineMeter)
            // WPF MainWindow.xaml.cs:3852: an offer parked at startup surfaces once a window exists.
            // WPF MainWindow.xaml.cs:3619-3649: offer an update for pre-multi-monitor calibration.
            Opened += (_, _) =>
            {
                try
                {
                    var cal = Platform.WebcamTracker.Instance.Calibration;
                    if (cal?.MonitorBounds != null && string.IsNullOrEmpty(cal.MonitorBounds.DeviceName))
                        App.Notifications.ShowSticky(WebcamCalibrationWindow.LegacyNoticeKey,
                            Loc.Get("toast_legacy_calibration"), Helpers.NotificationType.Warning,
                            Loc.Get("toast_legacy_calibration_action"), async () =>
                            {
                                try { await WebcamCalibrationWindow.ShowDialogWithRecalibrate(this); }
                                catch (Exception ex) { Serilog.Log.Warning(ex, "Recalibrate toast: failed to open calibration window"); }
                            });
                }
                catch (Exception ex) { Serilog.Log.Debug("Recalibrate-suggest check failed: {Error}", ex.Message); }
            };
            ArmFirstRunAssetsPrompt();
            OnceOpened(async () =>
            {
                await CheckFirstRunAssetsPromptAsync();
                if (IsVisible && CoreSettings.Current.HasAcceptedAgeVerification)
                    Platform.RemoteMediaOffer.FlushPending(this);
            });
        }

        /// <summary>Uses an already-loaded catalogue without making the parameterless shell open
        /// the user's profile. The child is resolved by name because this window uses
        /// AvaloniaXamlLoader.Load, which does not populate generated fields.</summary>
        internal MainShellWindow(SessionManager sessions) : this()
        {
            _sessions = sessions;
            NamedIfCreated<Tabs.PresetsTabView>("PresetsTab")?.UseSessionManager(sessions);
        }

        // Window-level drag and drop: MainShellWindow.SessionIO.cs.

        // ---- the two handlers MainShellWindow.axaml takes from this file ---------------------
        // WPF MainWindow.xaml.cs:2910: a switch made in the manager repaints through the one path.
        private async void BtnManageMods_Click(object? sender, RoutedEventArgs e)
        {
            // Refresh share badges shown in the dialog (throttled poll).
            _ = CheckCatalogueSubmissionStatusesAsync(CatalogueKindMods);
            try
            {
                var dialog = new Dialogs.ModManagerDialog();
                await dialog.ShowDialogSafe(this);
                // Install/uninstall of a non-active mod still changes the combo's rows.
                if (dialog.ModWasChanged) ApplyActiveModChange(); else InitializeModSelector();
                if (dialog.WantsCatalogue) OpenCataloguePage(CatalogueKind.Mods);
            }
            catch (Exception ex) { Serilog.Log.Warning(ex, "[ModManager] failed to open"); }
        }

        // MainWindow.Settings.cs's BtnExit_Click: the real exit, not the X-to-tray close.
        internal async void BtnExit_Click(object? sender, RoutedEventArgs e)
        {
            if (LockdownActive)   // WPF MainWindow.Settings.cs:451: say so, then refuse
            {
                _ = Dialogs.MessageDialog.ShowAsync(this, ConditioningControlPanel.Localization.Loc.Get("title_lockdown"),
                    ConditioningControlPanel.Localization.Loc.Get("msg_you_are_in_lockdown_mode_nthere_is_no_escape"), Dialogs.MessageIcon.Error);   // WPF MessageBoxImage.Stop
                return;
            }
            if (CoreEngine.IsRunning && !await Dialogs.MessageDialog.AskYesNoAsync(this,
                ConditioningControlPanel.Localization.Loc.Get("title_confirm_exit"),
                ConditioningControlPanel.Localization.Loc.Get("msg_engine_is_running_stop_and_exit"),
                Dialogs.MessageIcon.Question)) return;   // WPF MainWindow.Settings.cs:459 YesNo + Question
            RequestExit();
        }
    }
}

// Members of ConditioningControlPanel/MainWindow/MainWindow.xaml.cs NOT in this file (181), the
// inventory taken at the first port. It is a map of where each one started, not a list of what is
// missing: most now live elsewhere on this head (for example the panic watchdog in
// Platform/PanicWatchdog.cs, the quick-recal hotkey in Platform/PortalQuickRecalHotkey.cs, the level-up
// sound in MainShellWindow.Companion.cs, the No Panic and offline toggles in the Settings sections,
// startup placement in Platform/StartupPlacement.cs); the Win32 members are mapped in the header above.
//   private static extern void DwmSetWindowAttribute(…)
//   private const int DWMWA_WINDOW_CORNER_PREFERENCE
//   private const int DWMWCP_ROUND
//   private const int DWMWCP_ROUNDSMALL
//   private static extern bool SetForegroundWindow(…)
//   private static extern bool ShowWindow(…)
//   private static extern bool BringWindowToTop(…)
//   private static extern bool SetWindowPos(…)
//   private static extern IntPtr GetForegroundWindow(…)
//   private static extern uint GetWindowThreadProcessId(…)
//   private static readonly IntPtr HWND_TOPMOST
//   private static readonly IntPtr HWND_NOTOPMOST
//   private const uint SWP_NOACTIVATE
//   private const int SW_RESTORE
//   private const int SW_SHOW
//   private bool _isRunning
//   public bool IsEngineRunning
//   private bool _isLoading
//   public ObservableCollection<ModSelectorItem> AvailableMods
//   private BrowserService? _browser
//   private bool _browserInitialized
//   private Window? _browserPopoutWindow
//   private bool _isDualMonitorPlaybackActive
//   private bool _isBrowserFullscreen
//   private bool _browserFullscreenWasPopout
//   private double _browserPreFullscreenZoom
//   private System.Threading.CancellationTokenSource? _catalogueLookupCts
//   private string? _currentCatalogueHtVideoId
//   private WindowStyle _popoutPreFsStyle
//   private ResizeMode _popoutPreFsResize
//   private WindowState _popoutPreFsState
//   private double _popoutPreFsLeft, _popoutPreFsTop, _popoutPreFsWidth, _popoutPreFsHeight
//   private bool _popoutPreFsTopmost
//   private TrayIconService? _trayIcon
//   private GlobalKeyboardHook? _keyboardHook
//   private bool _isCapturingPanicKey
//   internal bool IsCapturingPanicKey
//   private bool _isCapturingPauseKey
//   private int _panicPressCount
//   private string _leaderboardMode
//   private int _lockdownTimerClickCount
//   private DateTime _lockdownTimerLastClick
//   private Brush? _preLockdownWindowBg
//   private Brush? _preLockdownTitleBarBg
//   private bool _isStreakFixMode
//   private bool _streakFixInFlight
//   private DispatcherTimer? _remoteNotificationTimer
//   private DispatcherTimer? _remoteSessionInfoTimer
//   private Storyboard? _seasonTitleStoryboard
//   private Storyboard? _lockdownPulseStoryboard
//   private bool _skillTreeAnimationsActive
//   private static readonly Dictionary<string, string> CommandLabels
//   private static readonly HashSet<string> SuppressedCommands
//   private DateTime _lastPanicTime
//   private string? _lastKnownUnifiedId
//   public Microsoft.Web.WebView2.Wpf.WebView2? GetBrowserWebView(…)
//   private SessionEngine? _sessionEngine
//   private AvatarTubeWindow? _avatarTubeWindow
//   private Services.AudioPlaybackHandle? _levelUpSoundHandle
//   private bool _avatarWasAttachedBeforeMaximize
//   private bool _avatarWasAttachedBeforeBrowserFullscreen
//   private bool _autonomyWasPausedOnMinimize
//   private bool _avatarWasMutedOnMinimize
//   private bool _wasAutonomyRunningBeforeMinimize
//   private bool _wasAvatarUnmutedBeforeMinimize
//   private Dictionary<string, Image> _achievementImages
//   (_pinkRushPopup: PinkRushHost.Popup)
//   private Window? _luckyProcPopup
//   private DispatcherTimer? _rampTimer
//   private DateTime _rampStartTime
//   private Dictionary<string, double> _rampBaseValues
//   private int _easterEggClickCount
//   private DateTime _easterEggFirstClick
//   private bool _easterEggTriggered
//   private DispatcherTimer? _schedulerTimer
//   private bool _schedulerAutoStarted
//   private bool _manuallyStoppedDuringSchedule
//   private DispatcherTimer? _bannerRotationTimer
//   private int _bannerCurrentIndex
//   private List<string> _bannerMessages
//   private System.Windows.Media.Animation.Storyboard? _marqueeStoryboard
//   private DispatcherTimer? _marqueeRefreshTimer
//   private string _currentMarqueeMessage
//   private const bool PacksSectionEnabled
//   private ObservableCollection<ContentPack> _availablePacks
//   private DispatcherTimer? _packPreviewTimer
//   private DispatcherTimer? _statPillUpdateTimer
//   private DispatcherTimer? _conditioningTimeTimer
//   private DateTime _conditioningStartTime
//   private double _conditioningBaselineMinutes
//   private DispatcherTimer? _conditioningTimeSyncTimer
//   private int _conditioningTimeSecondCounter
//   public MainWindow(…)
//   private void OnXPChanged(…)
//   private void OnProfileLoaded(…)
//   private void OnSyncHealthChanged(…)
//   private void OnLevelUp(…)
//   private void PlayLevelUpSound(…)
//   private void StopLevelUpSound(…)
//   private void OnGlobalKeyPressed(…)
//   private static readonly TimeSpan PanicWatchdogTimeout
//   private static int _panicFallbackRunning
//   private void ArmPanicWatchdog(…)
//   private void RunEmergencyPanicTeardown(…)
//   private static void LogPanicFallbackStep(…)
//   private void QueuePanicFallbackRecovery(…)
//   internal const Key QuickRecalHotkeyKey
//   internal const ModifierKeys QuickRecalHotkeyModifiers
//   internal static string QuickRecalHotkeyChord
//   internal static string CameraShortcutChord
//   internal static string QuickRecalHotkeyHint(…)
//   private bool _quickRecalHotkeyBusy
//   private static string FormatChord(…)
//   private void ApplyGlobalQuickRecalHotkey(…)
//   private static bool IsGazeCalibrationSurfaceOpen(…)
//   private async void OpenQuickRecalFromHotkey(…)
//   private void HandlePanicKeyPress(…)
//   private static bool AnyGameSurfaceOwnsTheScreen(…)
//   private void RunPanicStopTail(…)
//   private void PanicStopEverySurface(…)
//   private void StopAdHocEffects(…)
//   private void UpdatePanicKeyButton(…)
//   internal void UpdatePauseKeyButton(…)
//   internal void RequestPickAssetsFolder(…)
//   internal void RequestBeginPanicKeyCapture(…)
//   internal void RequestToggleOfflineMode(…)
//   internal void RequestToggleNoPanic(…)
//   internal bool ApplyNoPanic(…)
//   internal bool ApplyOfflineMode(…)
//   internal void SyncNoPanicState(…)
//   internal void SyncOfflineModeState(…)
//   internal bool RequestToggleWindowsStartup(…)
//   private void LoadTakeoverImage(…)
//   private void RefreshThemeAwareElements(…)
//   private static Color LightenColor(…)
//   private static Color DarkenColor(…)
//   private void RefreshBrowserLoadingText(…)
//   Home feature art / ModTileVariant moved to MainShellWindow.ModTileArt.cs; remaining
//   feature-description and rail-chip art are still owned by their view-specific ports.
//   private static ImageSource? LoadModImageDecoded(…)
//   private static void ApplyArtFraming(…)
//   private static ModArtFraming? ActiveModFraming(…)
//   (the video link pool members - _videoLinkRows, RefreshHypnotubeLinksUI, IsListingUrl,
//    BtnAddVideoLink_Click, MakePoolTextBox, PersistVideoLinks, UpdateNoVideoLinksPlaceholder -
//    are PORTED: Views/Controls/Companion/Runtime/WorkshopLibraryCell + Core Helpers/VideoLinkPool)
//   private string GetModeAwareQuestImagePath(…)
//   private System.Windows.Media.Imaging.BitmapImage? LoadQuestImage(…)
//   private void CenterOnPrimaryScreen(…)
//   private async void MainWindow_Loaded(…)
//   private const int WM_GETMINMAXINFO
//   private const int WM_ENTERSIZEMOVE
//   private const int WM_EXITSIZEMOVE
//   private const int WM_DPICHANGED_MAIN
//   private struct POINT
//   private struct MINMAXINFO
//   private IntPtr WndProc(…)
//   private void QueueEmiKnock(…)
//   public IntPtr Handle
//   public Win32WindowWrapper(…)
//   public string Id
//   public string Name
//   public Brush AccentBrush
//   public ModSelectorItem(…)
