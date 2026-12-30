using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.Styling;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube
{
    /// <summary>
    /// One conversational line in the tube's chat-history view.
    ///
    /// PORTED from AvatarTubeWindow.ChatMessage (AvatarTubeWindow.Speech.cs), where it is a nested
    /// public class. Top-level here so the compiled-binding <c>x:DataType</c> in the DataTemplate
    /// can name it without the nested-type syntax; it deletes and re-points at the Core type the
    /// moment the speech pipeline moves.
    /// </summary>
    public sealed class ChatMessage
    {
        public string Text { get; set; } = string.Empty;
        public bool IsUser { get; set; }
        public DateTime Timestamp { get; set; } = DateTime.Now;
        public string TimeLabel => Timestamp.ToString("HH:mm");
    }

    /// <summary>
    /// The companion's tube: a frameless, click-through-adjacent overlay that rides beside the main
    /// window and holds the avatar, her speech bubble, the chat input, the chat log, the Takeover
    /// countdown, THE FUSE's candle and the Possession note card.
    ///
    /// PORTED from ConditioningControlPanel/AvatarTube/AvatarTubeWindow.xaml.cs. What crossed, and
    /// what did not:
    ///
    /// <para><b>Win32.</b> The WPF file P/Invokes user32 in three places and every one of them maps
    /// or drops:</para>
    /// <list type="bullet">
    ///   <item><c>SetWindowLong(GWL_EXSTYLE, WS_EX_TOOLWINDOW)</c> (hide from Alt+Tab) ->
    ///         <c>ShowInTaskbar="False"</c> in the XAML, plus <c>ShowActivated="False"</c> for the
    ///         WS_EX_NOACTIVATE half. Declarative, so nothing to call.</item>
    ///   <item><c>SetWindowLongPtr(GWL_HWNDPARENT)</c> - native ownership, which is what glued the
    ///         tube directly above main in z-order - -> <see cref="X11Overlay.SetTransientFor"/>
    ///         (WM_TRANSIENT_FOR) while attached, plus <see cref="X11Overlay.RestackAbove"/> on open
    ///         and when main activates (ApplyStacking). SetTransientFor is X11 only; RestackAbove also
    ///         has a Win32 half (the sibling's predecessor, no activation).</item>
    ///   <item><c>SetWindowPos(SWP_FRAMECHANGED)</c>, <c>HwndSource.AddHook(WndProc)</c>,
    ///         <c>WindowInteropHelper</c>, <c>DisableProcessWindowsGhosting</c> - all dropped. They
    ///         exist to flush a LAYERED window's cached frame and to intercept WM_ messages; X11 has
    ///         neither the cache nor the message pump, so there is nothing to work around.</item>
    /// </list>
    ///
    /// <para><b>Ownership is persistent.</b> Win32 ownership is re-applied by the window manager
    /// every time main is raised. <c>_NET_RESTACK_WINDOW</c> alone is a single request, so the tube
    /// fell behind main after the user raised main again; WM_TRANSIENT_FOR is the persistent X11
    /// form, and the restack on main's activation covers window managers that ignore it.</para>
    ///
    /// <para><b>ponytail: no own-thread mode.</b> WPF ran this window on its own STA thread behind
    /// <c>AppSettings.AvatarOwnThread</c>, which is why every public method starts with a
    /// <c>Dispatcher.CheckAccess()</c> self-marshal. Avalonia has one UI thread per process, so
    /// <see cref="RunOnAvatar"/> marshals to <c>Dispatcher.UIThread</c> and the setting has no
    /// meaning here. The guards are kept so callers from a worker thread still behave.</para>
    ///
    /// <para><b>Members from the partials that DID cross</b>, because other ported files ask for
    /// them by name and each is self-contained: the chat-shortcut trio
    /// (<see cref="FormatChatShortcut"/>, <see cref="SerializeModifiers"/>,
    /// <see cref="ApplyChatShortcutTo"/>, from ChatInput.cs - the setting they read is in Core and
    /// Avalonia's <c>KeyBindings</c> replaces WPF's <c>InputBindings</c>);
    /// <see cref="RefreshTubeLayout"/> with its margin maths (from Avatar.cs + Speech.cs, which
    /// TubeFitDialog hot-refreshes the live tube with); the art chain (<see cref="SetTubeStyle"/>,
    /// <see cref="LoadAvatarPoses"/>, <see cref="ApplyAvatarTransform"/>,
    /// <see cref="UpdateTitleDisplay"/>, from Avatar.cs + Windowing.cs); and
    /// <see cref="GigglePriority"/> (Speech.cs), which <b>does</b> speak now that
    /// <c>CoreAudio.PlayOneShot</c> exists - see its own remarks for the four things it drops.</para>
    ///
    /// <para>Windowing, speech queue, chat/brain, awareness and look selection live in the adjacent
    /// partials. Remaining WPF parity work is tracked in docs/avalonia-parity.html.</para>
    ///
    /// <para><b>The tube does not track a face.</b> Nothing here reads a camera. The webcam face
    /// tracker that drives the avatar's gaze on the WPF head is a device, so it stays in a head;
    /// this window renders art and speaks, and that is all it claims.</para>
    /// </summary>
    public partial class AvatarTubeWindow : Window
    {
        private readonly Window? _parentWindow;
        private readonly Random _random = new();

        // Chat history: only the conversational pair (user prompts + AI replies), not random
        // preset/trigger chatter. Capped at MaxChatHistorySize entries.
        private const int MaxChatHistorySize = 100;
        public ObservableCollection<ChatMessage> ChatHistory { get; } = new();

        // Bubble-state flags. In WPF these are written across Speech.cs / ChatInput.cs; here they
        // only back IsSpeaking / HasBubbleUp, which EMI Desk and the bark system ask about.
        private bool _isGiggling;
        private bool _isListeningBubble;
        private bool _isShowingChatHistory;
        private bool _isShowingAiBubble;
        private bool _isPlayingUninterruptibleClip;
        private const string NoteClipCaption = "\u2661";

        // Pose cycling (static avatars only). Four PNGs per set; a set with fewer than two that
        // actually loaded never starts the timer, which is the WPF rule verbatim.
        private readonly DispatcherTimer _poseTimer;
        private DispatcherTimer? _idleTimer;
        private int _currentPoseIndex;
        private int _currentAvatarSet;
        private Bitmap?[] _avatarPoses = new Bitmap?[4];

        // The bubble's auto-hide. One timer, replaced per bubble; the hover hold re-arms it at 1s.
        private DispatcherTimer? _speechTimer;

        /// <summary>When the last GENUINE AI reply went up. The bark system's chat-suppression
        /// window reads this (WPF: IsCompanionBusy); bark output passes aiGenerated:false and so
        /// deliberately does not move it.</summary>
        private DateTime _lastAiBubbleUtc = DateTime.MinValue;

        // Moderation cooldown (P1.4).
        private DateTime? _cooldownEndsAt;
        private DispatcherTimer? _cooldownTickTimer;

        private readonly Border _speechBubble;
        private readonly ScrollViewer _speechScroller;
        private readonly Grid _chatHistoryView;
        private readonly ScrollViewer _chatHistoryScroller;
        private readonly Border _aiBadge;
        private readonly TextBlock _txtChatHistoryEmpty;
        private readonly ItemsControl _chatHistoryList;
        private readonly Border _inputPanel;
        private readonly TextBox _txtUserInput;
        private readonly Button _btnSendChat;
        private readonly Grid _possessionGlitchLayer;
        private readonly Border _possessionNoteCard;
        private readonly TextBlock _txtPossessionNote;
        private readonly TextBlock _txtSpeech;
        private readonly Border _policyBadge;
        private readonly Image _imgTubeFrame;
        private readonly Image _imgTubeFront;
        private readonly Image _imgAvatar;
        private readonly Border _avatarBorder;
        private readonly TextBlock _txtAvatarTitle;
        private readonly TextBlock _txtAvatarLevel;

        /// <summary>Render-proof constructor: no parent window, and the states a reviewer cannot
        /// otherwise see (chat log, input panel, candle, Takeover bar) turned on with
        /// sample data. <c>internal</c> so no production caller can ship the sample.</summary>
        internal AvatarTubeWindow() : this(null)
        {
            ChatHistory.Add(new ChatMessage { Text = "hi bambi, are you there?", IsUser = true });
            ChatHistory.Add(new ChatMessage { Text = "always, sweetie. i've been waiting for you to say something.", IsUser = false });
            ChatHistory.Add(new ChatMessage { Text = "what should we do tonight?", IsUser = true });

            _inputPanel.IsVisible = true;
            _txtUserInput.Text = "type something…";
            this.FindControl<Grid>("FuseCandleHost")!.IsVisible = true;
            this.FindControl<Border>("TakeoverCountdownBar")!.IsVisible = true;
            // Runs the layout maths in the render (OnOpened never fires headless), so the frame
            // proves ApplyTubeLayoutOffsets + ApplySpeechBubblePlacement execute and land on the
            // XAML defaults rather than only that they compile.
            RefreshTubeLayout();
            // A real spoken line, so the speech path runs in the render too. The bubble itself is its
            // own window that only exists once the tube opens (AvatarTubeWindow.SpeechWindow.cs, as
            // WPF's), so this frame shows the glass, the avatar and the caption without it.
            GigglePriority("always, sweetie. i've been waiting for you to say something.",
                           playSound: false, aiGenerated: true);
        }

        public AvatarTubeWindow(Window? parentWindow)
        {
            AvaloniaXamlLoader.Load(this);
            InitializeDescentFuseCandle();

            _parentWindow = parentWindow;
            // Don't set Owner - in WPF it caused black window artifacts during minimize, and the
            // z-order pairing is done natively instead (see OnOpened).

            _speechBubble = this.FindControl<Border>("SpeechBubble")!;
            _speechScroller = this.FindControl<ScrollViewer>("SpeechScroller")!;
            _chatHistoryView = this.FindControl<Grid>("ChatHistoryView")!;
            _chatHistoryScroller = this.FindControl<ScrollViewer>("ChatHistoryScroller")!;
            _aiBadge = this.FindControl<Border>("AiBadge")!;
            _txtChatHistoryEmpty = this.FindControl<TextBlock>("TxtChatHistoryEmpty")!;
            _chatHistoryList = this.FindControl<ItemsControl>("ChatHistoryList")!;
            _inputPanel = this.FindControl<Border>("InputPanel")!;
            _txtUserInput = this.FindControl<TextBox>("TxtUserInput")!;
            _btnSendChat = this.FindControl<Button>("BtnSendChat")!;
            _possessionGlitchLayer = this.FindControl<Grid>("PossessionGlitchLayer")!;
            _possessionNoteCard = this.FindControl<Border>("PossessionNoteCard")!;
            _txtPossessionNote = this.FindControl<TextBlock>("TxtPossessionNote")!;
            _txtSpeech = this.FindControl<TextBlock>("TxtSpeech")!;
            _policyBadge = this.FindControl<Border>("PolicyBadge")!;
            _imgTubeFrame = this.FindControl<Image>("ImgTubeFrame")!;
            _imgTubeFront = this.FindControl<Image>("ImgTubeFront")!;
            _imgAvatar = this.FindControl<Image>("ImgAvatar")!;
            _avatarBorder = this.FindControl<Border>("AvatarBorder")!;
            _txtAvatarTitle = this.FindControl<TextBlock>("TxtAvatarTitle")!;
            _txtAvatarLevel = this.FindControl<TextBlock>("TxtAvatarLevel")!;

            // The bubble is its own window (AvatarTubeWindow.SpeechWindow.cs); lift it out of this
            // window's tree before anything lays it out here.
            InitSpeechWindow();

            // Bind chat history list to the rolling collection of conversational messages.
            _chatHistoryList.ItemsSource = ChatHistory;

            // WPF previews Escape on the tube before a focused control can handle it.
            AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);

            // Handlers the WPF XAML wired inline; the ones that reach the companion live at the end of this file.
            _speechBubble.PointerEntered += (_, _) => _isMouseOverSpeechBubble = true;
            _speechBubble.PointerExited += (_, _) => _isMouseOverSpeechBubble = false;
            this.FindControl<Button>("BtnCloseChatHistory")!.Click += (_, _) => HideChatHistory();
            // The quick menu's own way into the log - WPF's MenuItemShowChatHistory_Click. Looked up
            // without the null-forgiving `!` because this is the first CHILD of the ContextMenu the
            // ctor reaches, and a name-scope miss inside a menu would throw here and drop the whole
            // window out of --render-all rather than lose one menu item.
            var showLog = this.FindControl<MenuItem>("MenuItemShowChatHistory");
            if (showLog != null) showLog.Click += (_, _) => ShowChatHistory();
            else Log.Warning("AvatarTubeWindow: MenuItemShowChatHistory not found; chat log unreachable from the menu");
            _btnSendChat.Click += (_, _) => _ = SendChatAsync();
            // WPF TxtUserInput_KeyDown (ChatInput.cs:728-739): Enter sends, Escape closes the box. The box is
            // not an EscapeClaim surface (WPF marks none here), so the global panic listener still has the
            // same press: closing the box never swallows a panic.
            _txtUserInput.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { _ = SendChatAsync(); e.Handled = true; }
                else if (e.Key == Key.Escape) { _inputPanel.IsVisible = false; e.Handled = true; }
            };
            _txtUserInput.AddHandler(PointerPressedEvent, (_, _) =>
            {
                if (!_isAttached && X11Overlay.BackendOf(TryGetPlatformHandle()) == OverlayBackend.X11)
                    X11Overlay.ActivateClickThrough(this);
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
            // WPF WireModerationCounter (AvatarTubeWindow.xaml.cs:374), cooldown half.
            if (CoreModerationLog.Counter is { } counter)
            {
                counter.CooldownStarted += end => Dispatcher.UIThread.Post(() => OnCooldownStarted(end));
                counter.CooldownEnded += () => Dispatcher.UIThread.Post(OnCooldownEnded);
            }
            WireContentPolicyWarning();   // the warning half (AvatarTubeWindow.ContentGates.cs)

            _avatarBorder.PointerPressed += OnAvatarPointerPressed;
            InitTurn();
            this.FindControl<Border>("BtnPrevAvatar")!.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) StepAvatarSet(-1);
            };
            this.FindControl<Border>("BtnNextAvatar")!.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) StepAvatarSet(+1);
            };
            if (this.FindControl<Border>("BtnAvatarGeneration") is { } genPill)
                genPill.PointerPressed += OnGenerationPillPointerPressed;
            if (this.FindControl<Border>("BtnDressingRoom") is { } hanger)
                hanger.PointerPressed += OnDressingRoomPointerPressed;
            this.FindControl<ContextMenu>("AvatarContextMenu")!.Opened += (_, _) => { UpdateQuickMenuState(); PopulatePersonalityMenu(); };

            // Pose switching for static avatars. ApplyAvatarSet below starts it only when more than
            // one pose actually loaded - a set that ships one PNG has nothing to rotate between.
            _poseTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _poseTimer.Tick += (_, _) => AdvancePose();
            Opened += (_, _) => RestartIdleTimer();

            // The art. WPF did all of this in its constructor off App.Settings / App.Mods; every
            // read it needs is in Core now (CoreSettings for the chosen set, CoreModArt for a mod's
            // replacement PNG, CoreMods for the persona name), so the tube draws its glass, its
            // avatar and its caption instead of rendering as an empty frame.
            InitTube3d();
            SetTubeStyle(!_isAttached);
            InitWindowing();
            WireQuickMenu();   // the right-click menu's handlers (AvatarTubeWindow.QuickMenu.cs)
            LoadPortrait();
            _maxUnlockedSet = AvatarSetForLevel(CoreSettings.Current.PlayerLevel);
            _currentAvatarSet = ResolveStartAvatarSet();
            ApplyAvatarSet();
            WatchRainSettings();
            WatchLookReveal();   // her look changed in the dressing room: the reveal (AvatarTubeWindow.LookReveal.cs)
            WatchLegacyGifVisibility();
            UpdateNavigationArrows();
            CoreMods.ModChanged += OnTubeModChanged;
            // The caption is Loc-driven and set from code (a persona name has no static key), so it
            // has to be re-run rather than bound - see the porting note about {loc:Str} and .Text.
            LocalizationManager.Instance.LanguageChanged += OnTubeLanguageChanged;

            // V1 emotes, portraits and non-awareness service reactions remain in the WPF reference.
            // V2 idle playback is in AvatarTubeWindow.RainPlayback.cs.

            // The WPF ctor also started four timers here (xaml.cs:343-362). The idle loop, the trigger loop,
            // the 2 s greeting (Greeting.cs) and the random-bubble loop (RandomBubble.cs) start on open and
            // stop in OnClosed, so --render-all, which never opens a window, runs none of them.

            // WPF did this from Loaded on this window; same here. See ApplyChatShortcutTo for why
            // the binding on THIS window is the lesser half.
            Loaded += (_, _) => ApplyChatShortcutTo(this);

            Log.Information("AvatarTubeWindow initialized with avatar set {Set}", _currentAvatarSet);
        }

        private bool _isMouseOverSpeechBubble;

        protected override void OnOpened(EventArgs e)
        {
            base.OnOpened(e);

            // WPF OnLoaded: CalculateScaleFactor, then UpdatePosition (attached) or
            // RestoreSavedPlacement (detached). Topmost follows the mode (ApplyModeChrome).
            OnWindowingOpened();
            RestoreSavedPlacement();
            // Fallback when ScalingChanged never comes (or never agrees): restore once anyway.
            DispatcherTimer.RunOnce(() => { if (IsVisible) RestoreSavedPlacement(force: true); }, TimeSpan.FromSeconds(1));
            ToggleDetachedSink = ToggleDetached;

            // The z-order pairing the WPF head got from native (GWL_HWNDPARENT) ownership is set by
            // ApplyStacking (AvatarTubeWindow.InputShape.cs) from the Opened event and on every
            // attach/detach. X11-only; a no-op on Windows and the headless render.

            // The live tube owns the static chat command for as long as it is open. WPF routed the
            // RoutedUICommand up the tree to whichever window handled it; there is no routed-command
            // tree here, so the command holds one sink and the open tube is it.
            OpenChatSink = OpenChatInput;

            // WPF's OnLoaded ran this as part of the layout pass; it is idempotent and it is what
            // puts the avatar, title, input panel, Takeover bar and speech bubble on the mod's
            // chamber rather than on the stock one.
            RefreshTubeLayout();

            AttachVideoReaction();
            if (_parentWindow is Windows.MainShellWindow shell) shell.EngineStopped += OnClickBounceEngineStopped;
            AttachCompanionLevels();
            AttachServiceReactions(App.Achievements, global::ConditioningControlPanel.Avalonia.Views.Overlays.MandatoryVideoOverlay.Instance.Scheduler, CoreEngine.BubbleCount); // WPF xaml.cs:270-274,302-306
            AttachAwareness();   // WPF xaml.cs:317-322 (Reactions.cs)
            AttachTriggerSettings(); // WPF Speech.cs:1630-1675

            InitTakeoverCountdownBar();
            StartFloatingAnimation(); // WPF xaml.cs:614 and Windowing.cs:1481
            StartFullscreenDetection(); // WPF xaml.cs:629
            ScheduleGreeting();         // WPF xaml.cs:343-353
            if (_randomBubbleTimer == null) StartRandomBubbleTimer(); // WPF xaml.cs:362
        }

        protected override void OnClosed(EventArgs e)
        {
            // Never leave the static command pointing at a closed window. Delegate == compares
            // target and method, which is what makes "is the sink still MINE?" answerable at all;
            // ReferenceEquals would be false every time because the conversion allocates.
            if (OpenChatSink == (Action)OpenChatInput) OpenChatSink = null;
            CancelPoseFade();
            StopAvatarGlow();
            StopClickBounce();
            if (_parentWindow is Windows.MainShellWindow shell) shell.EngineStopped -= OnClickBounceEngineStopped;
            _avatarSetsClosed = true;
            System.Threading.Interlocked.Increment(ref _speechStopGeneration);
            System.Threading.Interlocked.Increment(ref _noteClipGeneration);
            _isPlayingUninterruptibleClip = false;
            LockReactionGeneration++;
            if (_rainSettings != null) _rainSettings.PropertyChanged -= RainSettingsChanged;
            StopGenerationPillFade();
            StopRainPlayback();
            ReleaseLegacyGif();
            _imgAvatar.Source = null;
            ClearPortraitImage();
            CoreMods.ModChanged -= OnTubeModChanged;
            ReleaseLookReveal();
            ReleaseTube3d();
            CancelAvatarSwitch();
            StopFloatingAnimation(); // WPF Windowing.cs:1507
            ReleaseWindowing();
            ReleaseSpeechWindow();   // WPF Speech.cs:1099: the bubble's window closes with the tube
            DetachCompanionLevels();
            DetachServiceReactions();
            DetachAwareness();
            DetachVideoReaction();
            UnwireContentPolicyWarning();

            // Every timer this window starts is stopped here. --render-all constructs ~180 windows
            // in one process, and a tick against a torn-down visual tree is exactly the flaky
            // failure the constructor's note refuses to risk.
            LocalizationManager.Instance.LanguageChanged -= OnTubeLanguageChanged;
            _poseTimer.Stop();
            _idleTimer?.Stop();
            _speechTimer?.Stop();
            _greetingTimer?.Stop();
            StopFullscreenDetection();
            StopRandomBubbles();
            DetachTriggerSettings();
            ClearSpeechQueue();
            _cooldownTickTimer?.Stop();
            _possessionGlitchTimer?.Stop();
            _bounceTimer?.Stop();
            UnhookAskCards();
            // WPF OnClosed (Windowing.cs:1516-1517): a closed tube never keeps talking.
            try { _stopSpoken(); } catch (Exception ex) { Log.Debug(ex, "AvatarTube: stop voice on close"); }
            _stopSpoken = static () => { };
            try { _stopNoteClip(); } catch (Exception ex) { Log.Debug(ex, "AvatarTube: stop note clip on close"); }
            _stopNoteClip = static () => { };
            base.OnClosed(e);
        }

        // =========================================================================================
        //  Locating the live tube. WPF's App.AvatarWindow twin: the WPF head keeps a field on its
        //  Application subclass, which is exactly the static service locator Core is not allowed to
        //  have, so this head asks the window list instead.
        // =========================================================================================

        /// <summary>
        /// The tube that is currently OPEN, or null. Avalonia's desktop lifetime populates
        /// <c>Windows</c> on <c>Show()</c> and drops the entry on close, so this cannot go stale the
        /// way a hand-maintained static field can - there is no lifecycle bookkeeping to get wrong,
        /// and a constructed-but-never-shown tube (the <c>--render-view</c> path) is correctly not
        /// "live". Null on a headless render and before the shell builds one, which every caller
        /// treats as "there is nothing to refresh".
        /// </summary>
        public static AvatarTubeWindow? Live => TestLive ??
            (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)
                ?.Windows.OfType<AvatarTubeWindow>().FirstOrDefault();

        // =========================================================================================
        //  Thread marshalling. WPF's own-thread mode (AppSettings.AvatarOwnThread) has no Avalonia
        //  twin - one UI thread per process - so these all target Dispatcher.UIThread.
        // =========================================================================================

        internal bool IsClosedForSpeech => _avatarSetsClosed;

        internal void RunOnAvatar(Action action, DispatcherPriority priority = default)
        {
            if (Dispatcher.UIThread.CheckAccess()) action();
            else Dispatcher.UIThread.Post(action, priority);
        }

        public void ShowSafe() => RunOnAvatar(() =>
        {
            try { Show(); } catch (Exception ex) { Log.Debug("AvatarTube ShowSafe failed: {Error}", ex.Message); }
        });

        /// <summary>Seam: the process owning the foreground window (0 = none or unknown). Windows reads user32;
        /// X11 reads _NET_WM_PID of the active window; a native Wayland session cannot say and answers 0.</summary>
        internal static Func<TopLevel, uint> ForegroundProcessId = static tube => Platform.X11Overlay.BackendOf(tube.TryGetPlatformHandle()) switch
        {
            Platform.OverlayBackend.Win32 => Platform.Win32Windows.ForegroundProcessId(),
            Platform.OverlayBackend.X11 => Platform.X11ActiveWindow.ReadForegroundPid(),
            _ => 0u,   // headless, Wayland-native: unknown, so the show goes ahead
        };

        /// <summary>WPF ShowTube (Windowing.cs:1442-1488), the shell's "show her" path: while a game host owns
        /// the screen an attached tube is pushed back to main's level instead; a deliberate show clears the
        /// fullscreen-hidden flag; and an attached tube only comes up while this app holds the foreground,
        /// so it never stands alone over another program. A detached tube always shows.</summary>
        public void ShowTube() => RunOnAvatar(() =>
        {
            try
            {
                if (SuppressSelfRaiseForGameHost) { SinkToMainZOrder(); return; }
                _hiddenForFullscreen = false;
                if (_isAttached && _parentWindow != null)
                {
                    var foreground = ForegroundProcessId(this);
                    if (foreground != 0 && foreground != (uint)Environment.ProcessId) return;
                }
                Show();
                if (_parentWindow is { IsVisible: true } p && p.WindowState != WindowState.Minimized) UpdatePosition();
            }
            catch (Exception ex) { Log.Warning("Error showing tube: {Error}", ex.Message); }
        });

        public void CloseSafe() => RunOnAvatar(() =>
        {
            try { Close(); } catch (Exception ex) { Log.Debug("AvatarTube CloseSafe failed: {Error}", ex.Message); }
        });

        // =========================================================================================
        //  Chat history view
        // =========================================================================================

        /// <summary>Swap the bubble into chat-log mode. Ported from ChatInput.cs's ShowChatHistory
        /// (the only part of that partial the XAML's own controls need).</summary>
        public void ShowChatHistory()
        {
            // The log TAKES OVER the bubble, so the running line's auto-hide has to be cancelled
            // first: that Tick sets IsVisible = false unconditionally and would close the log under
            // the user a few seconds after they opened it. WPF's EnterChatHistoryMode kills the
            // same two timers for the same reason.
            _speechTimer?.Stop();
            CancelTriggerAnimation();   // the log owns the bubble: no typing tick may write into it
            _cancelSpeechDelay();   // WPF ChatInput.cs:475 _speechDelayTimer.Stop (the queue stays)
            _cancelSpeechDelay = NoSpeechDelay;
            // WPF ChatInput.cs:476-477: the log ends the thinking dots and the wait for the reply.
            StopThinkingAnimation();
            _isWaitingForAi = false;
            _isGiggling = false;

            _isShowingChatHistory = true;

            // Show empty-state hint when there are no captured messages yet.
            _txtChatHistoryEmpty.IsVisible = ChatHistory.Count == 0;

            // Swap bubble content: hide single-message view, show chat history.
            _speechScroller.IsVisible = false;
            _chatHistoryView.IsVisible = true;
            // Hide the per-message AI badge when showing the chat history list (mixed AI + user lines).
            _aiBadge.IsVisible = false;

            // Enlarge the bubble for the chat-history layout (WPF ChatInput.cs:495) and re-place it:
            // the placement measures at MaxWidth, so widening without it lands the panel clipped.
            _speechBubble.MaxWidth = SpeechBubbleHistoryWidth;
            ApplySpeechBubblePlacement();
            _speechBubble.IsVisible = true;

            // Auto-scroll to most recent message.
            Dispatcher.UIThread.Post(() => _chatHistoryScroller.ScrollToEnd(), DispatcherPriority.Background);
        }

        /// <summary>Back to single-message mode, and take the bubble down with it.</summary>
        public void HideChatHistory()
        {
            _isShowingChatHistory = false;
            _chatHistoryView.IsVisible = false;
            _speechScroller.IsVisible = true;
            _speechBubble.MaxWidth = SpeechBubbleMaxWidth; // Restore default bubble width (WPF ChatInput.cs:511).
            _speechBubble.IsVisible = false;
        }

        private void AddToChatHistory(string text, bool isUser)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            ChatHistory.Add(new ChatMessage { Text = text, IsUser = isUser });
            while (ChatHistory.Count > MaxChatHistorySize) ChatHistory.RemoveAt(0);
        }

        private void OnWindowKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && _isShowingChatHistory)
            {
                HideChatHistory();
                e.Handled = true;
            }
        }

        // =========================================================================================
        //  Moderation cooldown (P1.4). Fully portable: it only enables/disables two controls and
        //  paints a countdown into the input box.
        // =========================================================================================

        private void OnCooldownStarted(DateTime endsAt)
        {
            _cooldownEndsAt = endsAt;
            try
            {
                _txtUserInput.IsEnabled = false;
                _txtUserInput.Opacity = 0.5;
                _txtUserInput.Text = string.Empty;
                _btnSendChat.IsEnabled = false;
                _btnSendChat.Opacity = 0.5;

                _cooldownTickTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _cooldownTickTimer.Tick -= CooldownTick;
                _cooldownTickTimer.Tick += CooldownTick;
                _cooldownTickTimer.Start();
                CooldownTick(null, EventArgs.Empty); // initial paint
                Log.Information("AvatarTubeWindow: chat cooldown engaged until {End}", endsAt);
            }
            catch (Exception ex) { Log.Warning(ex, "AvatarTubeWindow: OnCooldownStarted failed"); }
        }

        private void CooldownTick(object? sender, EventArgs e)
        {
            if (!_cooldownEndsAt.HasValue) { _cooldownTickTimer?.Stop(); return; }
            var remaining = _cooldownEndsAt.Value - DateTime.UtcNow;
            if (remaining.TotalSeconds <= 0)
            {
                // WPF probes the counter so it raises CooldownEnded; ending it here too is idempotent.
                if (CoreModerationLog.Counter?.GetState().CooldownActive == true) return;
                OnCooldownEnded();
                return;
            }
            try
            {
                _txtUserInput.Text = Loc.GetF("chat_cooldown_active", (int)Math.Ceiling(remaining.TotalSeconds));
            }
            catch { /* best-effort painter */ }
        }

        private void OnCooldownEnded()
        {
            _cooldownEndsAt = null;
            _cooldownTickTimer?.Stop();
            try
            {
                _txtUserInput.IsEnabled = true;
                _txtUserInput.Opacity = 1.0;
                _txtUserInput.Text = string.Empty;
                _btnSendChat.IsEnabled = true;
                _btnSendChat.Opacity = 1.0;
                Log.Information("AvatarTubeWindow: chat cooldown ended");
            }
            catch (Exception ex) { Log.Warning(ex, "AvatarTubeWindow: OnCooldownEnded failed"); }
        }

        // =========================================================================================
        //  Pose animation
        // =========================================================================================

        public void StartPoseAnimation() => RunOnAvatar(() => { if (!IsPortraitMode && !_useAnimatedAvatar && _rainClip == null) _poseTimer.Start(); });
        public void StopPoseAnimation() => RunOnAvatar(() => _poseTimer.Stop());
        public void SetPoseInterval(TimeSpan interval) => _poseTimer.Interval = interval;

        public void SetPose(int poseNumber) => RunOnAvatar(() =>
        {
            if (poseNumber < 1 || poseNumber > 4) return;
            _currentPoseIndex = poseNumber - 1;
            ShowCurrentPose();
        });

        /// <summary>
        /// Next pose that actually loaded. WPF walked the four slots blindly and let a null Source
        /// blank the avatar for a beat; skipping the holes keeps a set that ships two PNGs cycling
        /// between those two instead of flickering to empty every other tick.
        /// <para>WPF's PoseTimer_Tick (Avatar.cs:1472-1491) only cycles to the next pose, and never in portrait mode;
        /// it picks no talking pose.</para>
        /// </summary>
        private CancellationTokenSource? _poseFade;

        private void CancelPoseFade()
        {
            _poseFade?.Cancel();
            _poseFade?.Dispose();
            _poseFade = null;
        }

        internal void AdvancePose()
        {
            for (int i = 1; i <= _avatarPoses.Length; i++)
            {
                int next = (_currentPoseIndex + i) % _avatarPoses.Length;
                if (_avatarPoses[next] == null) continue;
                _currentPoseIndex = next;
                _ = FadeToCurrentPose();
                return;
            }
        }

        private async Task FadeToCurrentPose()
        {
            CancelPoseFade();
            var run = _poseFade = new CancellationTokenSource();
            var fade = new Animation
            {
                Duration = TimeSpan.FromMilliseconds(150),
                Children =
                {
                    new KeyFrame { Cue = new Cue(0), Setters = { new Setter(OpacityProperty, 1d) } },
                    new KeyFrame { Cue = new Cue(1), Setters = { new Setter(OpacityProperty, 0.3d) } }
                }
            };
            try { await fade.RunAsync(_imgAvatar, run.Token); }
            catch (OperationCanceledException) { return; }
            if (run.IsCancellationRequested) return;
            ShowCurrentPose();
            _imgAvatar.Opacity = 1;
            _poseFade = null;
            run.Dispose();
        }

        private void ShowCurrentPose()
        {
            var pose = _avatarPoses[Math.Clamp(_currentPoseIndex, 0, _avatarPoses.Length - 1)];
            if (pose != null) _imgAvatar.Source = pose;
        }

        /// <summary>Gets the current avatar set number</summary>
        public int CurrentAvatarSet => _currentAvatarSet;

        /// <summary>The picker card's look label for a set: the companion's name or the legacy title,
        /// mod-aware and NOT upper-cased (WPF AvatarTubeWindow.Avatar.cs:940-941). The tube's own
        /// caption (UpdateTitleDisplay) upper-cases the companion branch of this.</summary>
        internal static string AvatarSetTitle(int setNumber)
        {
            if (NeutralTubeTitle() is { } neutral) return neutral;   // WPF Avatar.cs:953
            if (CoreMods.ActiveModPackage?.Manifest.CustomAvatarSets?.FirstOrDefault(c => c.SetNumber == setNumber) is { } custom
                && !string.IsNullOrWhiteSpace(custom.Label)) // WPF Avatar.cs:938 falls through
                return CoreMods.MakeModAware(custom.Label);
            if (CompanionForAvatarSet(setNumber) is { } companionId)
                return CoreMods.MakeModAware(CompanionDefinition.GetById(companionId)
                    .GetDisplayName(CoreSettings.Current.SlutModeEnabled));
            return CoreMods.MakeModAware(Loc.Get(AvatarTitleKeys[Math.Clamp(setNumber - 1, 0, AvatarTitleKeys.Length - 1)]));
        }

        /// <summary>
        /// True while ANY speech bubble (AI or ordinary "Preset" bark/chatter) is currently being
        /// displayed. Unlike <see cref="HasBubbleUp"/> this also covers non-AI bubbles, so the bark
        /// system can avoid stacking ordinary barks behind one that's already on screen.
        /// <para>Written by <see cref="GigglePriority"/> and cleared by the auto-hide, so it is a
        /// live answer now rather than a permanent false.</para>
        /// </summary>
        public bool IsSpeaking => _isGiggling;

        /// <summary>
        /// True while ANYTHING is in the tube's bubble slot: a spoken line, the listening dots, the
        /// chat history view or an uninterruptible recorded clip. Broader than
        /// <see cref="IsSpeaking"/> on purpose - EMI Desk asks this (via
        /// <c>EmiDeskService.TubeBubbleLive</c>) to decide whether the tube is visually busy, and
        /// the listening indicator counts as busy even though it is not speech.
        /// </summary>
        internal bool HasBubbleUp =>
            _isGiggling || _isListeningBubble || _isShowingChatHistory
            || _isShowingAiBubble || _isPlayingUninterruptibleClip;

        // =========================================================================================
        //  POSSESSION - the two things the haunted-UI layer is allowed to do to the tube.
        //  Read Services/Possession/POSSESSION.md ("Companion wave") first.
        //
        //  Both are deliberately dumb: they draw into their OWN overlay elements and never touch
        //  ImgAvatar / ImgAvatarB / the animated pair, the pose timer, the emote crossfade or the
        //  portrait float loop. The haunt must never be able to leave the companion looking wrong
        //  after a lockdown ends, and the only way to guarantee that is to never write to the real
        //  pipeline in the first place.
        // =========================================================================================

        /// <summary>Possession ember (#FF8A5C). Ember means Possession, only - crimson is the theme.</summary>
        private static readonly IBrush PossessionEmberBrush =
            new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x5C));

        private DispatcherTimer? _possessionGlitchTimer;

        /// <summary>
        /// R4 "glitchportrait": for <paramref name="ms"/> milliseconds the portrait tears into three
        /// horizontal bands that slip a few pixels sideways, ember-tinted, then snaps back.
        ///
        /// <para>The copies live in PossessionGlitchLayer, a sibling of the avatar images inside
        /// AvatarBounceHost, so each one inherits the SAME layout slot as the real portrait and lines
        /// up with it without any measuring. The bands are clipped before they are translated
        /// (Clip is applied in local space, ahead of RenderTransform), which is what makes them read
        /// as a tear rather than three ghosts.</para>
        ///
        /// <para>No-op when no portrait is loaded, when the tube has not laid out yet, or when the
        /// window is on its way down. Safe to call again while one is still running.</para>
        /// </summary>
        public void GlitchPortrait(int ms) => RunOnAvatar(() =>
        {
            try
            {
                var layer = _possessionGlitchLayer;
                if (layer == null) return;

                var src = CurrentPortraitImage();
                var source = src?.Source;
                if (src == null || source == null) return;

                double w = src.Bounds.Width, h = src.Bounds.Height;
                if (w < 8 || h < 8) return;

                ClearGlitchPortrait();

                const int slices = 3;
                double band = h / slices;
                for (int i = 0; i < slices; i++)
                {
                    // Alternating, so the tear reads as a horizontal SLIP and not as a lean.
                    double dx = (i % 2 == 0) ? 6 : -6;
                    double dy = (i % 2 == 0) ? -1 : 1;

                    var cell = new Grid
                    {
                        Width = w,
                        Height = h,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        IsHitTestVisible = false,
                        Clip = new RectangleGeometry(new Rect(0, i * band, w, band)),
                        RenderTransform = new TranslateTransform(dx, dy)
                    };
                    cell.Children.Add(new Image
                    {
                        Source = source,
                        Stretch = src.Stretch,
                        Width = w,
                        Height = h,
                        IsHitTestVisible = false
                    });
                    cell.Children.Add(new Rectangle
                    {
                        Fill = PossessionEmberBrush,
                        Opacity = 0.20,
                        Width = w,
                        Height = h,
                        IsHitTestVisible = false
                    });
                    layer.Children.Add(cell);
                }

                layer.IsVisible = true;
                UpdateGenerationPill();

                _possessionGlitchTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(Math.Clamp(ms, 60, 1000))
                };
                _possessionGlitchTimer.Tick += (_, _) => ClearGlitchPortrait();
                _possessionGlitchTimer.Start();
            }
            catch (Exception ex)
            {
                Log.Debug("AvatarTube GlitchPortrait failed: {Error}", ex.Message);
                ClearGlitchPortrait();
            }
        });

        /// <summary>Take the glitch down. Safe any number of times, from any thread.</summary>
        public void ClearGlitchPortrait() => RunOnAvatar(() =>
        {
            try
            {
                if (_possessionGlitchTimer != null)
                {
                    _possessionGlitchTimer.Stop();
                    _possessionGlitchTimer = null;
                }
                var layer = _possessionGlitchLayer;
                if (layer == null) return;
                layer.Children.Clear();
                layer.IsVisible = false;
                UpdateGenerationPill();
            }
            catch (Exception ex) { Log.Debug("AvatarTube ClearGlitchPortrait failed: {Error}", ex.Message); }
        });

        /// <summary>
        /// Whichever avatar Image is actually on screen right now, topmost first: the two animated
        /// layers (Circe webp / GIF sets), then the emotive-portrait crossfade layer, then the plain
        /// pose image. Opacity is checked as well as visibility because the crossfade layers stay
        /// visible at Opacity 0 between emotes.
        /// </summary>
        private Image? CurrentPortraitImage()
        {
            foreach (var name in new[] { "ImgAvatarAnimatedB", "ImgAvatarAnimated", "ImgAvatarB", "ImgAvatar" })
            {
                try
                {
                    var img = this.FindControl<Image>(name);
                    if (img == null) continue;
                    if (!img.IsVisible) continue;
                    if (img.Opacity < 0.5) continue;
                    if (img.Source == null) continue;
                    return img;
                }
                catch { }
            }
            return null;
        }

        /// <summary>
        /// R4 "leave": the warden puts a note where she was standing. Idempotent - calling it twice
        /// just rewrites the card - and a no-op when the card never made it into the tree.
        /// </summary>
        public void ShowPossessionNote(string text) => RunOnAvatar(() =>
        {
            try
            {
                var card = _possessionNoteCard;
                if (card == null || string.IsNullOrWhiteSpace(text)) return;

                _txtPossessionNote.Text = text;
                // A small random lean, so it reads as something that was PUT there.
                if (card.RenderTransform is RotateTransform rot) rot.Angle = _random.Next(2) == 0 ? -3 : 3;

                // WPF (AvatarTubeWindow.xaml.cs:849-855): from clear, 260 ms on a cubic ease-out.
                _possessionNoteGen++;
                card.Transitions = null;
                card.Opacity = 0;
                card.IsVisible = true;
                card.Transitions = NoteFade(PossessionNoteInMs, new CubicEaseOut());
                card.Opacity = 1;
            }
            catch (Exception ex) { Log.Debug("AvatarTube ShowPossessionNote failed: {Error}", ex.Message); }
        });

        /// <summary>WPF's possession note fades (AvatarTubeWindow.xaml.cs:851, :868).</summary>
        internal const int PossessionNoteInMs = 260, PossessionNoteOutMs = 200;
        private int _possessionNoteGen;

        private static Transitions NoteFade(int ms, Easing ease) => new()
        {
            new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(ms), Easing = ease },
        };

        /// <summary>Take the note down. Safe when there never was one, and safe to call twice.
        /// <paramref name="immediate"/>: the panic restore (Warden.Stop) takes it down at once, stricter than WPF's
        /// fade, so panic never leaves anything of the possession on screen.</summary>
        public void HidePossessionNote(bool immediate = false) => RunOnAvatar(() =>
        {
            try
            {
                var card = _possessionNoteCard;
                if (card == null || !card.IsVisible) return;
                int gen = ++_possessionNoteGen;
                void Collapse()
                {
                    if (gen != _possessionNoteGen) return;
                    card.Transitions = null;
                    card.Opacity = 0;
                    card.IsVisible = false;
                }
                if (immediate) { Collapse(); return; }
                // WPF (AvatarTubeWindow.xaml.cs:868-883): from where it is to clear over 200 ms on a cubic ease-in,
                // then collapsed. A show inside the fade wins (the generation moved on).
                card.Transitions = NoteFade(PossessionNoteOutMs, new CubicEaseIn());
                card.Opacity = 0;
                DispatcherTimer.RunOnce(Collapse, TimeSpan.FromMilliseconds(PossessionNoteOutMs));
            }
            catch (Exception ex) { Log.Debug("AvatarTube HidePossessionNote failed: {Error}", ex.Message); }
        });

        // =========================================================================================
        //  Tube layout. PORTED from AvatarTubeWindow.Avatar.cs (RefreshTubeLayout /
        //  ApplyTubeLayoutOffsets), Speech.cs (ApplySpeechBubblePlacement) and the constants in
        //  Windowing.cs. TubeFitDialog calls RefreshTubeLayout to hot-refresh the live tube.
        // =========================================================================================

        /// <summary>Design reference width the XAML is drawn at.</summary>
        private const double DesignWidth = 780;

        /// <summary>Transparent right margin of the tube frame, MEASURED off tube.png's alpha
        /// bounds - see the derivation in AvatarTubeWindow.Windowing.cs. Everything right of it is
        /// alpha-0, i.e. click-through, which is why the tube's RECT may overlap main's rail.</summary>
        private const double TubeArtRightPadding = 353;

        /// <summary>Canvas px of OPAQUE art allowed over main's left edge. 0 = flush against the
        /// door rail; 60 is the ceiling. The seam is a HIT-TEST budget, not just a look.</summary>
        private const double SeamOverlapOverMain = 0;

        /// <summary>Attached = riding beside main. Seeded from the state the user left the tube
        /// in, which is what makes a detached user's layout and glass come back detached.
        /// Flipped by <see cref="ToggleDetached"/> (AvatarTubeWindow.Windowing.cs).</summary>
        private bool _isAttached = !CoreSettings.Current.AvatarTubeDetached;

        /// <summary>
        /// Re-applies the tube layout after the user edits it (Mod Manager -> Tube Fit). Public so
        /// the dialog can hot-refresh the live tube without a mod reload. Self-marshalling: the
        /// dialog's OK handler may not be on the UI thread.
        /// </summary>
        public void RefreshTubeLayout() => RunOnAvatar(() =>
        {
            try { ApplyTubeLayoutOffsets(); }
            catch (Exception ex) { Log.Warning("RefreshTubeLayout failed: {Error}", ex.Message); }
        });

        /// <summary>
        /// Applies the active mod's tube layout offsets to the avatar, title, input panel, Takeover
        /// bar and speech bubble. A mod's tube art may put the glass cylinder somewhere else, so the
        /// offset shifts every element horizontally to line up with the chamber the author drew.
        /// <para>The margins are the WPF ones verbatim, and with the offsets at 0 they are exactly
        /// the XAML defaults - so an unseeded head lays out identically to today.</para>
        /// </summary>
        private void ApplyTubeLayoutOffsets()
        {
            // Deviation: WPF used LayoutTransform, which Avalonia has no per-control equivalent for
            // (its twin is a LayoutTransformControl wrapper). RenderTransform about the feet is the
            // same visual for a bottom-aligned avatar; only the parent's measured size differs, and
            // AvatarBorder's size is margin-driven anyway.
            var scale = _portraitLayoutScale = EffAvatarScale();
            foreach (var name in new[] { "ImgAvatar", "ImgAvatarB", "ImgAvatarAnimated", "ImgAvatarAnimatedB", "ImgAvatarTurn" })
            {
                var img = this.FindControl<Image>(name);
                if (img == null) continue;
                img.RenderTransformOrigin = new RelativePoint(0.5, 1.0, RelativeUnit.Relative);
                // Rain clips carry a per-clip scale in the pack map; the still avatar keeps 1.
                var clipScale = (name == "ImgAvatar" || name == "ImgAvatarB") ? 1 : (double?)_rainMap?["clipScale"]?[img.Tag as string ?? ""] ?? 1;
                var effectiveScale = scale * clipScale;
                var transform = Math.Abs(effectiveScale - 1.0) > 0.001 ? new ScaleTransform(effectiveScale, effectiveScale) : null;
                // WPF Avatar.cs:765-771 sets LayoutTransform; xaml:512-517 bobs RenderTransform.
                // .NET 10 WPF FrameworkElement.SetLayoutOffset appends layout first, render second
                // (FrameworkElement.cs:5224,5256), so the bob displacement stays unscaled.
                var pivot = name == "ImgAvatar" ? 0 : 2;
                img.RenderTransform = name == "ImgAvatar" || name == "ImgAvatarB"
                    ? new TransformGroup { Children = { new TransformGroup { Children = { transform ?? new ScaleTransform(1, 1), _portraitPivot[pivot], _portraitBreath, _portraitWobble, _portraitPivot[pivot + 1] } }, _avatarFloat } }
                    : transform;
            }

            // When the mod only overrides the ATTACHED tube image, force the attached layout in the
            // detached state too - otherwise the avatar lands outside the chamber the mod author
            // drew (bug report #172).
            // The 3D tube's chamber never moves between states either (AvatarTubeWindow.Tube3d.cs).
            var useAttachedLayout = _isAttached || ModOverridesAttachedTubeOnly() || _t3On;

            var avatarBorder = this.FindControl<Border>("AvatarBorder");
            var titleBox = this.FindControl<Border>("TitleBox");
            var takeoverBar = this.FindControl<Border>("TakeoverCountdownBar");

            if (useAttachedLayout)
            {
                var dx = EffAvatarOffsetX();
                var dy = EffAvatarOffsetY();
                if (avatarBorder != null) avatarBorder.Margin = new Thickness(5, 100, 126 - dx, 210 + dy);
                if (titleBox != null) titleBox.Margin = new Thickness(0, 0, 121 - dx, 180);
                _inputPanel.Margin = new Thickness(0, 0, 126 - dx, 520);
                if (takeoverBar != null) takeoverBar.Margin = new Thickness(0, 0, 116 - dx, 246);
            }
            else
            {
                var dx = EffAvatarDetachedOffsetX();
                var dy = EffAvatarDetachedOffsetY();
                // Detached nudge: 20px higher and net 5px left (the element is centred, so the
                // offset is (L-R)/2).
                if (avatarBorder != null) avatarBorder.Margin = new Thickness(5, 100, 436 - dx, 228 + dy);
                if (titleBox != null) titleBox.Margin = new Thickness(0, 0, 416 - dx, 193);
                _inputPanel.Margin = new Thickness(0, 0, 426 - dx, 520);
                // Keep the Takeover bar glued to the pod; it is not in the XAML's attached-only
                // default, so without this it floats at the attached spot whenever the tube
                // detaches (#464).
                if (takeoverBar != null) takeoverBar.Margin = new Thickness(0, 0, 416 - dx, 264);
            }

            // She moved with the mod's offsets: the bubble window follows her (AvatarTubeWindow.SpeechWindow.cs).
            ApplySpeechBubblePlacement();
        }

        /// <summary>
        /// The layout in force for the active mod: the user's Tube Fit override wins, else the mod
        /// manifest's own <c>tubeLayout</c>, else null (all defaults). ModService.EffectiveTubeLayout
        /// verbatim - both halves are in Core, which is what TubeFitDialog already reads, so the
        /// dialog's preview and the live tube can no longer disagree about the same mod.
        /// </summary>
        private ModTubeLayout? EffectiveTubeLayout()
        {
            var id = CoreMods.ActiveModId;
            // A mod's saved Classic fit belongs to its own drawing, whose chamber can be far off centre.
            if (_t3On && HasModChoice(id)) return null;
            if (CoreSettings.Current.TubeLayoutOverridesByMod?.TryGetValue(id, out var user) == true && user != null)
                return user;
            return CoreMods.InstalledMods.TryGetValue(id, out var pkg) ? pkg?.Manifest?.TubeLayout : null;
        }

        // The clamps are ModService.GetAvatar*'s, verbatim: a mod manifest is author-written JSON,
        // so an out-of-range number must be pinned here rather than thrown off the canvas.
        //
        // WPF composes emote layout deltas over the mod's layout.
        private double EffAvatarScale() => Math.Clamp(EffectiveTubeLayout()?.AvatarScale ?? 1.0, 0.1, 3.0) * RainLayout("scale", 1);
        private double EffAvatarOffsetX() => Math.Clamp(EffectiveTubeLayout()?.AvatarOffsetX ?? 0, -1000, 1000) + RainLayout("offsetX");
        private double EffAvatarOffsetY() => Math.Clamp(EffectiveTubeLayout()?.AvatarOffsetY ?? 0, -500, 500) - RainLayout("offsetY");
        private double EffAvatarDetachedOffsetX() => Math.Clamp(EffectiveTubeLayout()?.AvatarDetachedOffsetX ?? 0, -1000, 1000) + RainLayout("detachedX");
        private double EffAvatarDetachedOffsetY() => Math.Clamp(EffectiveTubeLayout()?.AvatarDetachedOffsetY ?? 0, -500, 500) - RainLayout("detachedY");

        /// <summary>
        /// True when the mod replaces tube.png but not tube2.png - then the detached state uses the
        /// mod's attached pane AND the attached margins, or the avatar lands outside the chamber the
        /// author drew (bug report #172). <see cref="CoreModArt"/> answers both halves, so this is
        /// the WPF predicate rather than the old hard-coded false; with no mod layer up both are
        /// false and the detached layout stays detached, exactly as before.
        /// </summary>
        private static bool ModOverridesAttachedTubeOnly()
            => CoreModArt.HasOverride("tube.png") && !CoreModArt.HasOverride("tube2.png");

        /// <summary>WPF MidnightGlassWanted (Windowing.cs:2040): a mod tube wins, then the player's
        /// switch, then the Prize Counter's sale. Never throws.</summary>
        internal static bool MidnightGlassWanted()
        {
            try
            {
                if (CoreModArt.HasOverride("tube.png") || CoreModArt.HasOverride("tube2.png")) return false;
                if (CoreSettings.Current.TubeMidnightGlass != true) return false;
                // WPF Windowing.cs:2053 WalletOwnsSku: an open Arcademy's live wallet before the saved file.
                return global::ConditioningControlPanel.Avalonia.Views.Games.GameWindow.ArcademyWalletOwnsSku(
                    global::ConditioningControlPanel.Services.Arcademy.ArcademyEconomy.SkuTubeMidnight);
            }
            catch { return false; }
        }

        /// <summary>
        /// TUBE GLASS: NEON (WPF 7.4.7 Windowing.cs:2063 NeonGlassWanted) - the original tube art, free for everyone.
        /// Only the player's pick governs it; a mod that draws its own tube still wins, like midnight. It is an art
        /// pick for the drawn (Classic) tube only: unlike Midnight it never sends her 3D tube away, so while the 3D
        /// tube is up the pick waits and shows the next time the drawn tube does.
        /// </summary>
        internal static bool NeonGlassWanted()
        {
            try
            {
                if (CoreModArt.HasOverride("tube.png") || CoreModArt.HasOverride("tube2.png")) return false;
                return CoreSettings.Current.TubeNeonGlass == true;
            }
            catch { return false; }
        }

        /// <summary>
        /// WPF TubeGlassSuffix: which glass to try first, as the file-name suffix (<c>_midnight</c>, <c>_neon</c>) or
        /// null for the standard pane. Midnight is checked first because it is the bought one; the Companion tab keeps
        /// the two exclusive, so this order only matters for a hand-edited settings file.
        /// </summary>
        internal static string? TubeGlassSuffix(bool midnightWanted, bool neonWanted) =>
            midnightWanted ? "_midnight" : neonWanted ? "_neon" : null;

        // =========================================================================================
        //  Tube glass and avatar art. PORTED from AvatarTubeWindow.Windowing.cs (SetTubeStyle) and
        //  Avatar.cs (LoadAvatarPoses / ApplyAvatarTransform / UpdateTitleDisplay).
        // =========================================================================================

        /// <summary>The front half of a mod's own tube, over the companion: <c>tube_front.png</c> for tube.png and
        /// <c>tube2_front.png</c> for tube2.png. Only for a tube the mod itself ships, so its bars never land on
        /// our glass; anything else hides the layer.</summary>
        private void ApplyTubeFront(string tubeName)
        {
            var frontName = tubeName.Replace(".png", "_front.png", StringComparison.Ordinal);
            var front = CoreModArt.HasOverride(tubeName) && CoreModArt.HasOverride(frontName)
                ? ModArt.TryLoad(frontName, 780, downscaleOnly: true) : null;
            _imgTubeFront.Source = front;
            _imgTubeFront.IsVisible = front != null;
        }

        /// <summary>
        /// Points ImgTubeFrame at tube.png or tube2.png - the mod's replacement if it ships one,
        /// else this head's own shipped copy. A mod that overrides only the attached pane owns both
        /// states (see <see cref="ModOverridesAttachedTubeOnly"/>). When the midnight glass is bought
        /// and switched on (or the free neon glass is picked, WPF 7.4.7), their <c>*_midnight.png</c> /
        /// <c>*_neon.png</c> siblings instead; a miss falls back to standard.
        /// </summary>
        public void SetTubeStyle(bool useAlternative) => RunOnAvatar(() =>
        {
            try
            {
                if (ApplyTube3d(useAlternative)) return;   // her 3D tube instead of the drawing (AvatarTubeWindow.Tube3d.cs)
                if (useAlternative && ModOverridesAttachedTubeOnly()) useAlternative = false;
                var name = useAlternative ? "tube2.png" : "tube.png";
                global::Avalonia.Media.Imaging.Bitmap? art = null;
                var glass = TubeGlassSuffix(MidnightGlassWanted(), NeonGlassWanted());
                if (glass != null)
                {
                    var glassName = (useAlternative ? "tube2" : "tube") + glass + ".png";
                    art = ModArt.TryLoad(glassName, 780, downscaleOnly: true);
                    if (art != null) name = glassName;
                }
                art ??= ModArt.TryLoad(name, 780, downscaleOnly: true);
                if (art != null) _imgTubeFrame.Source = art;
                ApplyTubeFront(name);
                Log.Information("Tube style changed to: {Style}", name);
                ApplyTubeMotes(useAlternative, name.Contains("_midnight"));
            }
            catch (Exception ex) { Log.Warning(ex, "Failed to change tube style"); }
        });

        // ---- the motes in the glass. PORTED from WPF AvatarTubeWindow.Windowing.cs (polish wave 13) ----

        /// <summary>The chamber's inside on the 2048 px tube art, attached (tube.png) and detached (tube2.png).</summary>
        internal static readonly Rect TubeChamberArt = new(717, 1057, 1047 - 717, 1764 - 1057);
        internal static readonly Rect Tube2ChamberArt = new(320, 1025, 657 - 320, 1734 - 1025);

        /// <summary>A chamber box in the 780x1080 design canvas: the art is a square drawn Uniform
        /// (780 px) and centred, so it sits 150 px down.</summary>
        internal static Rect TubeMotesBox(bool detached)
        {
            const double s = 780.0 / 2048.0, top = (1080 - 780) / 2.0;
            var r = detached ? Tube2ChamberArt : TubeChamberArt;
            return new Rect(r.X * s, top + r.Y * s, r.Width * s, r.Height * s);
        }

        /// <summary>The motes' colour: the house pink, or the midnight glass's indigo.</summary>
        internal static Color TubeMotesTint(bool midnight) =>
            midnight ? Color.FromRgb(0x9A, 0x8C, 0xFF) : Color.FromRgb(0xFF, 0x86, 0xCC);

        private bool _tubeMotesStarted;

        /// <summary>Motes rising inside the glass, over OUR tube art only: a mod that paints its own
        /// tube has its own chamber. Embers at a light intensity, RunWhileInactive because the tube is
        /// almost never the active window.</summary>
        private void ApplyTubeMotes(bool detached, bool midnight)
        {
            try
            {
                var motes = this.FindControl<AmbientFxCanvas>("TubeMotes");
                if (motes == null) return;
                if (CoreModArt.HasOverride("tube.png") || CoreModArt.HasOverride("tube2.png"))
                {
                    motes.Stop();
                    motes.IsVisible = false;
                    _tubeMotesStarted = false;
                    return;
                }
                var box = TubeMotesBox(detached);
                motes.Margin = new Thickness(box.X, box.Y, 0, 0);
                motes.Width = box.Width;
                motes.Height = box.Height;
                motes.IsVisible = true;
                var tint = TubeMotesTint(midnight);
                if (_tubeMotesStarted) { motes.Retint(tint); return; }
                motes.StartLayers(new AmbientFxConfig
                {
                    Layers = AmbientFxLayers.Embers,
                    Intensity = 0.85,
                    Tint = tint,
                    RunWhileInactive = true,
                });
                _tubeMotesStarted = true;
            }
            catch (Exception ex) { Log.Debug("ApplyTubeMotes: {E}", ex.Message); }
        }

        /// <summary>Repaint the glass in place, without touching attach state - WPF's
        /// RefreshTubeGlass, which the Companion workshop cell calls after a settings flip.</summary>
        public void RefreshTubeGlass() => SetTubeStyle(!_isAttached);

        /// <summary>Loads this set's four poses, shows the first that exists, sizes the border for
        /// the set and captions the title box, then starts the idle rotation only when there is
        /// more than one pose to rotate between.</summary>
        private void ApplyAvatarSet()
        {
            CancelPoseFade();
            _imgAvatar.Opacity = 1;
            _poseTimer.Stop();
            StopLegacyGif();
            if (_portrait != null && !UsesMod3d() && PaintPortrait())
            {
                SyncTube3d();
                UpdateGenerationPill();
                return;
            }
            ClearPortraitImage();
            _avatarPoses = LoadAvatarPoses(_currentAvatarSet);
            _currentPoseIndex = 0;
            for (int i = 0; i < _avatarPoses.Length; i++)
                if (_avatarPoses[i] != null) { _currentPoseIndex = i; break; }
            ShowCurrentPose();

            UpdateTitleDisplay();

            int loaded = 0;
            foreach (var pose in _avatarPoses) if (pose != null) loaded++;
            if (loaded > 1) _poseTimer.Start();
            _ = RefreshRainPlayback();
        }

        /// <summary>
        /// The four pose PNGs for a set - set 1 is <c>avatar_pose{n}.png</c>, the rest
        /// <c>avatar{set}_pose{n}.png</c> - falling back per slot to set 1's same pose, which is the
        /// chain WPF's LoadAvatarPoses walks. A slot nothing resolves stays null and is skipped by
        /// the rotation rather than blanking the avatar.
        /// </summary>
        private static Bitmap?[] LoadAvatarPoses(int setNumber)
        {
            var poses = new Bitmap?[4];
            string prefix = setNumber == 1 ? "avatar_pose" : $"avatar{setNumber}_pose";
            for (int i = 0; i < poses.Length; i++)
            {
                poses[i] = ModArt.TryLoad($"{prefix}{i + 1}.png");
                if (poses[i] == null && setNumber > 1) poses[i] = ModArt.TryLoad($"avatar_pose{i + 1}.png");
            }
            return poses;
        }

        /// <summary>
        /// Per-set framing: sets 2+ read 12% bigger and 10px right, and Locked's set 1 ("The Lure")
        /// is drawn smaller than its siblings so it gets 6%. WPF used LayoutTransform; the note on
        /// <see cref="ApplyTubeLayoutOffsets"/> covers why RenderTransform is the twin here.
        /// </summary>
        private void ApplyAvatarTransform(int setNumber)
        {
            _avatarBorder.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
            if (_t3On && HasModChoice(CoreMods.ActiveModId))
                _avatarBorder.RenderTransform = null;
            else if (setNumber > 1)
            {
                _avatarBorder.RenderTransform = new TransformGroup
                {
                    Children = { new ScaleTransform(1.12, 1.12), new TranslateTransform(10, 0) }
                };
            }
            else if (CoreMods.ActiveModId == BuiltInMods.LockedId)
                _avatarBorder.RenderTransform = new ScaleTransform(1.06, 1.06);
            else
                _avatarBorder.RenderTransform = null;
        }

        /// <summary>
        /// Captions the title box: the persona's own name and level for the sets that have one,
        /// else the legacy avatar title for that set. Both go through
        /// <c>CoreMods.MakeModAware</c>, which is what lets a .ccpmod rename the companion in her
        /// own tube the way it renames her everywhere else.
        /// <para>Set from code rather than bound because a persona name has no static loc key, so
        /// this re-runs on LanguageChanged - see <see cref="OnTubeLanguageChanged"/>.</para>
        /// <para>WPF's third branch, the emotive-portrait manifest's SKIN title, is the first line here
        /// (UpdatePortraitTitle in AvatarTubeWindow.Portrait.cs, with the portrait crossfade).</para>
        /// </summary>
        private void UpdateTitleDisplay()
        {
            // WPF Avatar.cs:544-551: CCP Default wears the house animated avatar under its own neutral
            // companion name, upper-cased, never a legacy level title, and shows no level.
            if (NeutralTubeTitle() is { } neutral)
            {
                _txtAvatarTitle.Text = neutral.ToUpperInvariant();
                _txtAvatarLevel.IsVisible = false;
                return;
            }
            if (_portrait != null && (IsPortraitMode || UsesMod3d())) { UpdatePortraitTitle(); return; }
            var companionId = CompanionForAvatarSet(_currentAvatarSet);
            if (companionId.HasValue)
            {
                _txtAvatarTitle.Text = AvatarSetTitle(_currentAvatarSet).ToUpperInvariant();

                CoreSettings.Current.CompanionProgressData.TryGetValue((int)companionId.Value, out var progress);
                _txtAvatarLevel.IsVisible = true;
                _txtAvatarLevel.Text = progress?.IsMaxLevel == true
                    ? Loc.Get("avatar_level_max")
                    : Loc.GetF("avatar_level_format", progress?.Level ?? 1);
                return;
            }

            _txtAvatarTitle.Text = AvatarSetTitle(_currentAvatarSet);
            // Sets 1-2 are generic sprites: showing a level there reads as a PERSONA level and is
            // the confusion WPF hides it for.
            _txtAvatarLevel.IsVisible = false;
        }

        internal void RefreshTitleDisplay() => RunOnAvatar(UpdateTitleDisplay);

        private void OnTubeLanguageChanged(object? sender, EventArgs e) => RunOnAvatar(() => { UpdateTitleDisplay(); UpdateGenerationPill(); });

        /// <summary>Avatar-set titles, in set order. Loc keys, from AvatarTubeWindow.Avatar.cs.</summary>
        private static readonly string[] AvatarTitleKeys =
        {
            "avatar_title_basic_bimbo",           // Set 1
            "avatar_title_dumb_airhead",          // Set 2
            "avatar_title_synthetic_blowdoll",    // Set 3
            "avatar_title_perfect_fuckpuppet",    // Set 4
            "avatar_title_brainwashed_slavedoll", // Set 5
            "avatar_title_platinum_puppet",       // Set 6
            "avatar_title_bambi_cow",             // Set 7
        };

        /// <summary>WPF SwitchToCompanionAvatar (AvatarTubeWindow.Avatar.cs:819) + the static branch of
        /// SwitchToAvatarSet (:395): a roster switch puts the companion's set on the tube and saves it,
        /// globally and per mod. The companion itself is already switched by the caller, so the
        /// set->companion coupling is not re-fired. All sets are unlocked (WPF IsAvatarSetUnlocked).
        /// Single-emote mods retain their pinned look (WPF :832).</summary>
        public void SwitchToCompanionAvatar(CompanionId companionId) => RunOnAvatar(() =>
        {
            // WPF GetAvatarSetForCompanion (:525) is the inverse of CompanionForAvatarSet; derive it
            // so the mapping lives once. No set -> set 1 (BambiSprite's default).
            int set = 1;
            for (int n = 3; n <= 7; n++)
                if (CompanionForAvatarSet(n) == companionId) { set = n; break; }
            if (_avatarSetsClosed || SingleEmoteSet() != null) return;
            // A look-picker fade still pending would re-couple its own companion over this one.
            CancelAvatarSwitch();
            _currentAvatarSet = set;
            var s = CoreSettings.Current;
            s.SelectedAvatarSet = set;
            ConditioningControlPanel.Services.Companion.ModAvatarLooks.Store(s.ModAvatarSet, CoreMods.ActiveModId, set);
            CoreSettings.Save();
            _poseTimer.Stop();
            _rosterAvatarSwitchPending = true;
            FadeAvatarSwitch(() =>
            {
                ApplyAvatarSet();
                UpdateNavigationArrows();
            });
        });

        /// <summary>The persona an avatar set belongs to; null for sets 1-2, which are generic
        /// sprites with no companion behind them. From AvatarTubeWindow.Avatar.cs.</summary>
        private static CompanionId? CompanionForAvatarSet(int setNumber) => setNumber switch
        {
            3 => CompanionId.OGBambiSprite,
            4 => CompanionId.CultBunny,
            5 => CompanionId.BrainParasite,
            6 => CompanionId.BambiTrainer,
            7 => CompanionId.BimboCow,
            _ => null,
        };

        // =========================================================================================
        //  Speech. PORTED from AvatarTubeWindow.Speech.cs - the PRIORITY path only.
        // =========================================================================================

        /// <summary>
        /// Say a line now, cutting off whatever was on screen. The companion's interrupt path: an
        /// AI reply, a scripted ceremony line, a high-priority bark. Keeps the full WPF signature so
        /// every existing call site compiles unchanged.
        ///
        /// <para><b>What it does.</b> Cancels the running bubble, appends the line to the chat log,
        /// shows or hides the AI badge from <paramref name="aiGenerated"/> (the CCBill addendum's
        /// visible-labelling rule - a canned phrase must never wear it), plays the voice, renders
        /// the bubble and hides it again after the user's own Bubble Duration, held open while the
        /// pointer is over it. An uninterruptible recorded clip refuses it outright, as on WPF.</para>
        ///
        /// <para><b>What it drops, and why each is safe to drop rather than fake.</b></para>
        /// <list type="bullet">
        ///   <item>The voice lead-in timer, except a preset portrait line, whose expression leads by 0.6 s.</item>
        ///   <item>Her <c>AvatarMuted</c> IS honoured below, as WPF
        ///         ShowGiggle (Speech.cs:461): the line still reaches the chat log, no bubble, no voice.</item>
        /// </list>
        ///
        /// <para>A new line cuts the previous clip (WPF StopSpokenAudio), so <c>_stopSpoken</c> always
        /// holds the one clip in the air and <see cref="PanicSilence"/> silences it.</para>
        /// </summary>
        public void GigglePriority(string text, bool playSound = true, bool aiGenerated = true,
                                   string? phraseAudioPath = null, bool barkVoice = false,
                                   string? mood = null, Action? onSpoken = null, bool unprompted = false,
                                   [System.Runtime.CompilerServices.CallerFilePath] string callerFile = "",
                                   [System.Runtime.CompilerServices.CallerMemberName] string callerMember = "")
        {
            // onSpoken: fires once her voiced clip has finished (at once when nothing plays) - the
            // spoken mantra holds the mic shut on it so the recognizer never hears her (SpokenMantra).
            if (_avatarSetsClosed || _isPlayingUninterruptibleClip) { onSpoken?.Invoke(); return; }
            var stopGen = System.Threading.Volatile.Read(ref _speechStopGeneration);
            var who = ConditioningControlPanel.Services.Audio.RecentSounds.DuckCaller(callerFile, callerMember);
            RunOnAvatar(() =>
            {
                if (_isPlayingUninterruptibleClip || _avatarSetsClosed || stopGen != System.Threading.Volatile.Read(ref _speechStopGeneration))
                {
                    onSpoken?.Invoke();
                    return;
                }
                Log.Debug("Priority speech, queue cleared ({Chars} chars, from {Caller}, unprompted={Unprompted})", (text ?? "").Length, who, unprompted);
                ClearSpeechQueue();   // WPF Speech.cs:345-350: the priority line drops the queue
                _isGiggling = false;
                ShowSpeech(text, playSound, aiGenerated, phraseAudioPath, barkVoice, preset: false, onSpoken, unprompted, soundCaller: who, mood: mood);
            });
        }

        /// <summary>WPF AvatarTubeWindow.Reactions.cs:440-463: display a flash clip's filename
        /// without replaying its audio, only when no bubble is already showing.</summary>
        internal void ShowFlashVoice(string text)
        {
            if (IsMuted || string.IsNullOrWhiteSpace(text) || _isGiggling) return;
            RunOnAvatar(() =>
            {
                if (IsMuted || _isGiggling) return;
                ClearSpeechQueue();
                ShowSpeech(text, playSound: false, aiGenerated: false, null, false, preset: true);
            });
        }

        private int _presetGiggleCounter;

        /// <summary>WPF RestartIdleTimer (Speech.cs): the idle cadence restarts after every line.</summary>
        public void RestartIdleTimer() => RunOnAvatar(() =>
        {
            _idleTimer?.Stop();
            _idleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(CoreSettings.Current.IdleGiggleIntervalSeconds) };
            _idleTimer.Tick += (_, _) => IdleTick();
            _idleTimer.Start();
        });

        /// <summary>WPF ResetIdleTimer (Speech.cs:1672): a line restarts the cadence and counts as activity
        /// for autonomy.</summary>
        private void ResetIdleTimer()
        {
            RestartIdleTimer();
            QuickShell?.Autonomy.ReportUserActivity();
        }

        internal void IdleTick()
        {
            if (_idleTimer != null) _idleTimer.Interval = TimeSpan.FromSeconds(CoreSettings.Current.IdleGiggleIntervalSeconds);
            ClearStaleSpeechLatch();   // WPF Speech.cs:1612-1614: the one beat still running once she is wedged
            if (!IsSpeechReady()) return;
            if (!ConditioningControlPanel.Services.Safety.PanicAftermath.TriggersSilenced() && TrySpeakOwnVoiceLine()) return;
            // WPF Speech.cs:1660-1661: with no bark engine the preset phrases are the fallback (the same
            // mod-aware pool the double-click and no-AI replies use, so CCP Default never borrows Bambi lines).
            if (Platform.BarkHead.Engine is { } engine) engine.DispatchIdle();
            else Giggle(RandomBambiPhrase(), unprompted: true);
        }

        private string? _lastOwnVoiceLine;

        /// <summary>WPF Speech.cs:1880: speak an own clip as an unprompted voiced line.</summary>
        internal bool TrySpeakOwnVoiceLine()
        {
            var phrases = CoreSettings.Current.CustomCompanionPhrases;
            var clips = ConditioningControlPanel.Services.Companion.IdleVoiceLines.OwnClips(phrases, CompanionPhrase.DefaultAudioFolder, File.Exists);
            if (!ConditioningControlPanel.Services.Companion.IdleVoiceLines.TakesTurn(clips.Count,
                    _random.Next(ConditioningControlPanel.Services.Companion.IdleVoiceLines.OneIn))) return false;
            var path = ConditioningControlPanel.Services.Companion.IdleVoiceLines.Pick(clips, _lastOwnVoiceLine, _random);
            if (path == null) return false;
            var file = System.IO.Path.GetFileName(path);
            var text = phrases.FirstOrDefault(p => p?.Category == ConditioningControlPanel.Services.CompanionPhraseIds.VoiceLineCategory
                && string.Equals(p.AudioFileName, file, StringComparison.OrdinalIgnoreCase))?.Text;
            text = ConditioningControlPanel.Services.Companion.IdleVoiceLines.ResolvePlaceholder(text,
                App.WindowAwareness.CurrentServiceName, App.WindowAwareness.CurrentDetectedName);
            if (string.IsNullOrWhiteSpace(text)) text = System.IO.Path.GetFileNameWithoutExtension(path);
            _lastOwnVoiceLine = path;
            Giggle(text, unprompted: true, phraseAudioPath: path, barkVoice: true);
            return true;
        }

        /// <summary>WPF ClearStaleSpeechLatch (Speech.cs:3070): drop a latch nothing can lower any more.
        /// A pending spoken-line lead-in holds the latch, as WPF's _speechLeadInTimer does.</summary>
        private bool _speechLeadInPending;
        private void ClearStaleSpeechLatch()
        {
            if (!ConditioningControlPanel.Services.Companion.SpeechLatchRule.IsLatchStale(
                    isGiggling: _isGiggling,
                    bubbleVisible: _speechBubble.IsVisible,
                    waitingForAi: _isWaitingForAi,
                    queueEmpty: _speechQueue.Count == 0,
                    leadInPending: _speechLeadInPending,
                    delayPending: _cancelSpeechDelay != NoSpeechDelay))
                return;
            _isGiggling = false;
            _isMouseOverSpeechBubble = false;
            _lastSpeechEndTime = SpeechNow;
            Log.Warning("[Speech] stale speech latch cleared - the companion was wedged silent");
        }

        /// <summary>WPF Giggle (Speech.cs:240): a PRESET line. Dropped while an AI request is in
        /// flight or an AI bubble is up, never logged to chat history, sound on every fifth. Queued
        /// behind a line still up, or until the previous line's gap has passed (Speech.cs:273-294).</summary>
        public void Giggle(string text, bool unprompted = false, string? phraseAudioPath = null, bool barkVoice = false, string? mood = null)
            => GiggleCore(text, unprompted, phraseAudioPath, barkVoice, mood, videoAnnouncement: false);

        private void GiggleCore(string text, bool unprompted, string? phraseAudioPath, bool barkVoice, string? mood, bool videoAnnouncement, bool gameReaction = false)
        {
            if (_avatarSetsClosed || _isPlayingUninterruptibleClip || _isWaitingForAi || _isShowingAiBubble) return;
            var stopGen = System.Threading.Volatile.Read(ref _speechStopGeneration);
            RunOnAvatar(() =>
            {
                if (_isPlayingUninterruptibleClip || _avatarSetsClosed || stopGen != System.Threading.Volatile.Read(ref _speechStopGeneration) || _isWaitingForAi || _isShowingAiBubble) return;   // re-checked on the UI thread, as WPF
                var source = videoAnnouncement ? SpeechSource.VideoAnnouncement : gameReaction ? SpeechSource.GameReaction : SpeechSource.Preset;
                if (_isGiggling) { _speechQueue.Enqueue((text, unprompted, source, phraseAudioPath == null ? null : System.IO.Path.GetFileNameWithoutExtension(phraseAudioPath), mood)); return; }
                if (!IsSpeechReady())
                {
                    _speechQueue.Enqueue((text, unprompted, source, phraseAudioPath == null ? null : System.IO.Path.GetFileNameWithoutExtension(phraseAudioPath), mood));
                    _isGiggling = true;
                    ProcessNextSpeech();
                    return;
                }
                ShowSpeech(text, NextPresetGiggleSound(), aiGenerated: false, phraseAudioPath, barkVoice, preset: true, unprompted: unprompted, mood: mood, videoAnnouncement: videoAnnouncement, gameReaction: gameReaction);
            });
        }

        /// <summary>WPF: "1 in 5 for presets".</summary>
        internal bool NextPresetGiggleSound() => ++_presetGiggleCounter % 5 == 0;

        /// <summary>
        /// WPF AvatarTubeWindow.Speech.cs:2487-2524: play a recorded note clip uninterruptibly
        /// (no giggle sound, no dom voice) with a silent priority caption. Returns false if the
        /// clip file is missing or the tube is closed.
        /// </summary>
        public bool PlayNoteClip(string clipPath)
        {
            try
            {
                if (_avatarSetsClosed || string.IsNullOrWhiteSpace(clipPath) || !File.Exists(clipPath))
                {
                    Log.Information("PlayNoteClip: no clip at {Path} - skipping gracefully", clipPath);
                    return false;
                }

                var masterVolume = CoreSettings.Current.MasterVolume / 100f;
                var volume = masterVolume <= 0f ? 0f
                    : ConditioningControlPanel.Services.CompanionVoiceGain.Current(
                        ConditioningControlPanel.Services.CompanionVoiceGain.NoteTrim);
                var generation = System.Threading.Interlocked.Increment(ref _noteClipGeneration);
                var started = true;

                RunOnAvatar(() =>
                {
                    if (_avatarSetsClosed || generation != System.Threading.Volatile.Read(ref _noteClipGeneration))
                        return;
                    try
                    {
                        _isPlayingUninterruptibleClip = true;
                        ClearSpeechQueue();
                        ShowSpeech(NoteClipCaption, playSound: false, aiGenerated: false,
                            phraseAudioPath: null, barkVoice: false, preset: false, bypassClipLock: true);
                        try { _stopNoteClip(); } catch { }
                        _stopNoteClip = static () => { };
                        var finished = false;
                        var stop = CoreAudio.PlayStoppable(clipPath, volume, "note-clip", onFinished: () =>
                        {
                            finished = true;
                            RunOnAvatar(() =>
                            {
                                if (generation == System.Threading.Volatile.Read(ref _noteClipGeneration))
                                    _isPlayingUninterruptibleClip = false;
                            });
                        });
                        if (!finished && !_avatarSetsClosed && generation == System.Threading.Volatile.Read(ref _noteClipGeneration))
                            _stopNoteClip = stop;
                        else if (!finished)
                            try { stop(); } catch { }
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "PlayNoteClip failed");
                        if (generation == System.Threading.Volatile.Read(ref _noteClipGeneration))
                            _isPlayingUninterruptibleClip = false;
                        started = false;
                    }
                });
                return started;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "PlayNoteClip failed");
                _isPlayingUninterruptibleClip = false;
                return false;
            }
        }

        private void ShowSpeech(string text, bool playSound, bool aiGenerated, string? phraseAudioPath,
                                bool barkVoice, bool preset, Action? onSpoken = null, bool unprompted = false, bool trigger = false, string? soundCaller = null, string? mood = null, string? emotionLineId = null, bool videoAnnouncement = false, bool gameReaction = false, bool bypassClipLock = false)
        {
            // WPF ShowTriggerBubbleImmediate (Speech.cs:2166-2215) never checks the clip lock, so a trigger shows over it.
            if (_isPlayingUninterruptibleClip && !bypassClipLock && !trigger) { onSpoken?.Invoke(); return; }
            _gameReactionShowing = gameReaction;
            if (gameReaction) _gameReactionLength = text.Length;
            _videoAnnouncementShowing = videoAnnouncement;
            if (videoAnnouncement) _videoAnnouncementLength = text.Length;
            ResetIdleTimer();
                if (!trigger) CancelTriggerAnimation(); // a newer line owns the bubble
                var spokenHandled = false;
                var clipDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Action spoken = () => { clipDone.TrySetResult(); onSpoken?.Invoke(); };
                try
                {
                    // Only a GENUINE AI reply anchors the bark system's chat-suppression window;
                    // bark output passes aiGenerated:false and must not suppress the next bark.
                    if (aiGenerated) _lastAiBubbleUtc = DateTime.UtcNow;

                    StopThinkingAnimation();   // the reply pre-empts the thinking bubble (WPF Speech.cs:335)
                    _speechTimer?.Stop();
                    if (!preset && !bypassClipLock) AddToChatHistory(text, isUser: false);   // WPF Giggle and ShowGiggle log nothing
                    if (aiGenerated) App.Brain?.NoteTubeLine(text);

                    var source = trigger ? SpeechSource.Trigger : preset ? SpeechSource.Preset : SpeechSource.AI;
                    // #4071, WPF Speech.cs:442: EMI Desk hears every line, muted or hidden, before the gate below.
                    Windows.EmiDesk.EmiDeskService.Instance.NoteAvatarSpeaking(this);
                    // WPF Speech.cs:481: a hidden avatar skips the bubble and audio of every line.
                    if (!IsAvatarVisibleOnScreen || Windows.EmiDesk.EmiDeskService.Instance.AvatarMuted)
                    {
                        _isGiggling = false;   // WPF Speech.cs:452-460: skipped, but it still spaces the next
                        NoteSpeechEnded(source, text.Length);
                        return;
                    }
                    // Publish this line BEFORE cutting the last: the cut fires the old clip's onSpoken on the
                    // thread pool, and a voice waiter woken by it must already see this line in the air.
                    bool heldIdle = !MayVoice(unprompted);
                    // WPF ShowGiggle PlayEmotionForLine (Speech.cs:501-505): emote set first, else the portrait.
                    if (!trigger) PlayEmotionForLine(emotionLineId ?? (phraseAudioPath == null ? null : System.IO.Path.GetFileNameWithoutExtension(phraseAudioPath)), phraseAudioPath, text, mood, heldIdle);
                    SpokenAudioDone = clipDone.Task;
                    _stopSpoken();   // WPF ShowGiggle StopSpokenAudio (Speech.cs:474): every new line cuts the last
                    _stopSpoken = static () => { };

                    // WPF Speech.cs:114,646-661: a non-AI line waits EmoteAudioLeadInSeconds(0.6): the flat 0.6 s
                    // so a pose leads, 0 for a talking emote line (voice first), the clip's hold + 250 ms for a
                    // giggle or a held line in emote mode. A zero lead-in speaks at once.
                    double leadIn = preset && !trigger ? EmoteAudioLeadInSeconds(0.6) : 0;
                    if (leadIn > 0)
                    {
                        _isGiggling = true;
                        spokenHandled = true;
                        _clipPlaying = Task.CompletedTask;   // WPF _isSpeakingAudio stays false until the clip plays
                        var generation = _triggerAnimationGeneration;
                        _speechLeadInPending = true;   // WPF _speechLeadInTimer != null (ClearStaleSpeechLatch)
                        Action stop = static () => { };
                        _cancelTriggerAnimation = () => { _speechLeadInPending = false; stop(); spoken(); };   // superseded or panicked: never speaks
                        stop = SpeechDelayScheduler(TimeSpan.FromSeconds(leadIn), () =>
                        {
                            if (generation != _triggerAnimationGeneration) return;
                            _speechLeadInPending = false;
                            _cancelTriggerAnimation = static () => { };
                            var handled = false;
                            try { handled = Speak(); }
                            catch (Exception ex) { Log.Warning(ex, "AvatarTube preset lead-in failed"); }
                            finally { if (!handled) spoken(); }
                        });
                        return;
                    }
                    spokenHandled = Speak();

                bool Speak()
                {
                    var handled = false;
                    // The chat log owns the bubble while it is up - take it back before rendering.
                    // WPF ShowTriggerBubbleImmediate (Speech.cs:2163-2203) never touches the log, so a
                    // trigger leaves an open history view, and its width, in place.
                    if (_isShowingChatHistory && !trigger)
                    {
                        _isShowingChatHistory = false;
                        _chatHistoryView.IsVisible = false;
                        _speechScroller.IsVisible = true;
                    }

                    _aiBadge.IsVisible = aiGenerated;
                    _policyBadge.IsVisible = false;   // mutually exclusive with the AI badge
                    _isListeningBubble = false;

                    // Mute silences her VOICE and keeps the text (#445) - a muted companion that
                    // also stopped showing bubbles read as completely broken.
                    if (!IsMuted && !heldIdle)
                    {
                        // WPF Speech.cs:546-552: a non-AI bubble without its own sound takes the fallback cue.
                        if (SpeechAudioPlayer is { } player) player(playSound, phraseAudioPath, barkVoice, spoken);
                        else PlaySpeechAudio(playSound, phraseAudioPath, barkVoice, spoken, fallbackCue: preset && !trigger, soundCaller: soundCaller);
                        handled = true;
                        _clipPlaying = clipDone.Task;   // a silent or cue-only line has already completed it
                    }

                    SyncAskButtonsFor(text);
                    // WPF Speech.cs:515,559: only non-AI sources type slowly; priority lines are SpeechSource.AI
                    // (Speech.cs:373) even when canned. Triggers type after their lead-in.
                    if (!trigger) TypeBubble(text, static () => true, slow: preset);
                    else RenderSpeechLinks(_txtSpeech, text);
                    // WPF AdjustBubbleSize (Speech.cs:869-899): real DIPs now, 14 only for long replies (the
                    // length without markdown link syntax), and the new line starts scrolled to the top.
                    _txtSpeech.FontSize = SpeechFontSize(MarkdownLink.Replace(text, "$1"));
                    _speechScroller.Offset = default;
                    if (!_isShowingChatHistory) _speechBubble.MaxWidth = SpeechBubbleMaxWidth;
                    ApplySpeechBubblePlacement();
                    _speechBubble.IsVisible = true;
                    _isGiggling = true;
                    _isShowingAiBubble = !preset;
                    _currentSpeechSource = source;
                    _currentSpeechLength = text.Length;

                    StartBubbleHideTimer(text, trigger ? TriggerDisplaySeconds(text) : preset ? PresetDisplaySeconds(text) : PriorityDisplaySeconds(text));
                    Log.Debug("Companion says ({Chars} chars, ai={Ai})", text.Length, aiGenerated);   // never the text
                    return handled;
                }
                }
                catch (Exception ex) { Log.Warning(ex, "AvatarTube GigglePriority failed"); }
                finally { if (!spokenHandled) spoken(); }
        }

        private DispatcherTimer? _listeningDotsTimer;

        /// <summary>WPF AdjustBubbleSize (Speech.cs:869-893): 15 DIP, 14 past 250 characters.</summary>
        internal static double SpeechFontSize(string text) => text.Length > 250 ? 14 : 15;

        /// <summary>
        /// WPF ShowListeningBubble (Speech.cs:702): "she's listening" - the line plus dots animating
        /// "" -> "." -> ".." -> "..." every 400 ms, taking over any bubble, no voice. Muted: flagged
        /// only, so Hide stays balanced. The next GigglePriority (the confirmation) replaces it.
        /// </summary>
        public void ShowListeningBubble(string text)
        {
            RunOnAvatar(() =>
            {
                if (_isPlayingUninterruptibleClip) return;
                StopThinkingAnimation();   // WPF Speech.cs:736-738: the mic prompt replaces the thinking dots and the wait
                ClearSpeechQueue();   // WPF Speech.cs:719-721: nothing queued talks over the open mic
                _speechTimer?.Stop();
                _isGiggling = false;
                _isShowingAiBubble = false;
                _isListeningBubble = true;
                if (IsMuted || !IsAvatarVisibleOnScreen) return;   // WPF Speech.cs:747
                if (_isShowingChatHistory)
                {
                    _isShowingChatHistory = false;
                    _chatHistoryView.IsVisible = false;
                    _speechScroller.IsVisible = true;
                }
                _aiBadge.IsVisible = false;
                _policyBadge.IsVisible = false;
                var baseText = text ?? "";
                ClearSpeechText();
                _txtSpeech.Text = baseText;
                // WPF Speech.cs:782 AdjustBubbleSize(baseText + "..."): the font for its length, scrolled to the top.
                _txtSpeech.FontSize = SpeechFontSize(baseText + "...");
                _speechScroller.Offset = default;
                _speechBubble.MaxWidth = SpeechBubbleMaxWidth;
                ApplySpeechBubblePlacement();
                _speechBubble.IsVisible = true;

                _listeningDotsTimer?.Stop();
                int step = 0;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                timer.Tick += (_, _) =>
                {
                    if (!_isListeningBubble) { timer.Stop(); return; }
                    step = (step + 1) % 4;
                    _txtSpeech.Text = baseText + new string('.', step);
                };
                _listeningDotsTimer = timer;
                timer.Start();
                ResetIdleTimer();   // WPF AvatarTubeWindow.Speech.cs:789: keep idle off the mic prompt.
            });
        }

        /// <summary>WPF HideListeningBubble: stop the dots; collapse the bubble only if the
        /// listening bubble is still the one on screen (a confirmation already took over otherwise).</summary>
        public void HideListeningBubble()
        {
            RunOnAvatar(() =>
            {
                _listeningDotsTimer?.Stop();
                _listeningDotsTimer = null;
                if (!_isListeningBubble) return;
                _isListeningBubble = false;
                // WPF Speech.cs:825-827: CollapseSpeechBubble, then the gap starts and the next queued line follows.
                _speechBubble.IsVisible = false;
                _isMouseOverSpeechBubble = false;
                _lastSpeechEndTime = SpeechNow;
                ProcessNextSpeech();
            });
        }

        /// <summary>
        /// True while the companion is mid-chat: an AI bubble is on screen, or a genuine AI reply
        /// landed within <paramref name="windowMs"/>. The bark system asks this to avoid talking
        /// over a conversation. As WPF, an AI request IN FLIGHT (<c>_isWaitingForAi</c>) counts too.
        /// </summary>
        public bool IsCompanionBusy(int windowMs)
        {
            if (_isShowingAiBubble || _isWaitingForAi) return true;
            return windowMs > 0 && (DateTime.UtcNow - _lastAiBubbleUtc).TotalMilliseconds < windowMs;
        }

        private bool _windowMuted;
        /// <summary>Saved voice mute plus the shell's temporary attached-minimize mute.</summary>
        public bool IsMuted => _windowMuted || (_muteOverride ?? CoreSettings.Current.AvatarMuted);

        private bool? _muteOverride;
        // Headless tests have no desktop lifetime. Restored by process-state isolation.
        internal static AvatarTubeWindow? TestLive;

        /// <summary>WPF AvatarTubeWindow.ChatInput.cs:1537: in-memory mute, never persisted.
        /// The shell's temporary mute remains independent.</summary>
        public void SetMuteAvatar(bool muted) => RunOnAvatar(() =>
        {
            _muteOverride = muted == CoreSettings.Current.AvatarMuted ? null : muted;
            UpdateQuickMenuState();
        });

        internal void SetWindowMute(bool muted)
        {
            _windowMuted = muted;
            UpdateQuickMenuState();
        }

        /// <summary>
        /// Auto-hide, at the user's Bubble Duration (1-10s). A long line gets an ESL-friendly
        /// reading floor of ~12 chars/sec capped at 30s, so a 200-char reply is not gone in two
        /// seconds (bug #193). Hovering the bubble holds it open, re-checked every second, for at
        /// most two minutes (WPF SpeechLatchRule.HoldForHover, Speech.cs:579).
        /// </summary>
        private void StartBubbleHideTimer(string text, double? fixedSeconds = null)
        {
            double seconds = Math.Clamp(CoreSettings.Current.BubbleDurationSeconds, 1.0, 10.0);
            seconds = fixedSeconds ?? Math.Max(seconds, Math.Min(30.0, text.Length / 12.0));

            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
            DateTime? hoverHoldSince = null;
            timer.Tick += (_, _) =>
            {
                hoverHoldSince ??= DateTime.UtcNow;
                if (ConditioningControlPanel.Services.Companion.SpeechLatchRule.HoldForHover(
                        _isMouseOverSpeechBubble, DateTime.UtcNow - hoverHoldSince.Value))
                { timer.Interval = TimeSpan.FromSeconds(1); return; }
                if (_speechTimer == timer) EndSpeechBubble(); else timer.Stop();
            };
            _speechTimer = timer;
            timer.Start();
        }

        /// <summary>
        /// The voice for one bubble, with WPF's volume curves verbatim: a bark voiceline at
        /// master^1.5 * 0.85, a phrase clip at * 0.56, both scaled by CompanionVoiceGain; the canned giggle at * 0.7. MasterVolume 0
        /// means "attempt no audio at all" (the mute egg), so it returns before touching a file.
        /// <para>"Mute Voice Lines" (#846) silences only the spoken VO and drops back to a sound
        /// cue, so she still reads as present - the single choke point every voiced line funnels
        /// through on WPF. The cue is the giggle; WPF's PlayFallbackBubbleSound picks between the
        /// giggles and the "um" set, and that coin flip lives in Reactions.cs.</para>
        /// </summary>
        /// <summary>WPF IsSpeakingAudio as a task: completes when her LATEST voiced clip ends (cut or
        /// finished). The voice host waits on it so a bark that cut her confirmation still holds the mic.</summary>
        internal Task SpokenAudioDone { get; private set; } = Task.CompletedTask;

        /// <summary>WPF TubeBubbleLive || TubeSpeakingAudio (EmiDeskService.cs:95-116): a bubble up or a voiced
        /// clip still playing holds EMI. A closed tube holds nothing.</summary>
        internal bool VoiceHoldLive => !_avatarSetsClosed && (HasBubbleUp || !SpokenAudioDone.IsCompleted);

        // Tests capture delivery here, before file lookup or native audio.
        internal Action<bool, string?, bool, Action?>? SpeechAudioPlayer;

        // WPF CompanionIdleVoice.ShouldVoiceNow. CoreSession mirrors CoreEngine/App.Sessions at runtime
        // (App.axaml.cs, SessionRunner); either seam is read so headless tests can drive both.
        // A prompted line never reads the live state (WPF ShouldVoiceNow short-circuits the same way).
        internal static bool MayVoice(bool unprompted) => !unprompted ||
            ConditioningControlPanel.Services.Companion.CompanionVoicePolicy.ShouldVoice(
                unprompted, CoreEngine.IsRunning || CoreSession.IsEngineRunning, CoreSession.IsSessionRunning,
                App.Sessions?.IsPaused == true || CoreSession.IsSessionPaused, CoreSettings.Current.CompanionSpeaksIdleWhenEngineOff,
                ConditioningControlPanel.Services.Safety.PanicAftermath.TriggersSilenced());

        private void PlaySpeechAudio(bool playSound, string? phraseAudioPath, bool barkVoice, Action? onSpoken = null, bool fallbackCue = false, string? soundCaller = null)
        {
            var handedOff = false;
            try
            {
                var master = CoreSettings.Current.MasterVolume / 100f;
                if (master <= 0f) return;
                var curved = (float)Math.Pow(master, 1.5);

                if (!string.IsNullOrEmpty(phraseAudioPath))
                {
                    if (barkVoice && CoreSettings.Current.CompanionVoiceLinesMuted)
                    {
                        PlayGiggleSound(curved, soundCaller);
                        return;
                    }
                    if (!File.Exists(phraseAudioPath)) return;
                    var gain = ConditioningControlPanel.Services.CompanionVoiceGain.Current(barkVoice ? ConditioningControlPanel.Services.CompanionVoiceGain.BarkTrim : ConditioningControlPanel.Services.CompanionVoiceGain.EventTrim);
                    if (gain <= 0f) return;
                    handedOff = true;
                    _stopSpoken();   // WPF PlaySpokenAudio (Speech.cs:1896): cut the previous line, no overlap
                    int counted = 0;
                    _stopSpoken = CoreAudio.PlayStoppable(phraseAudioPath!, gain,
                        barkVoice ? "bark-voice" : "phrase-audio", onStarted: barkVoice ? CountBark : null, onFinished: onSpoken);
                    void CountBark(TimeSpan duration)
                    {
                        if (Interlocked.Exchange(ref counted, 1) == 0) GameWindow.NoteDtrhVoicelineHeard(duration);
                    }
                    return;
                }

                if (playSound) PlayGiggleSound(curved, soundCaller);
                else if (fallbackCue) PlayFallbackBubbleSound(curved);
            }
            catch (Exception ex) { Log.Debug("AvatarTube speech audio failed: {Error}", ex.Message); }
            finally { if (!handedOff) onSpoken?.Invoke(); }
        }

        /// <summary>
        /// One of giggle5-8. ModAudioPolicy.SuppressesGiggleSfx keeps it silent on Bambi Sleep (real voiceline
        /// barks) and on the gender-neutral CCP Default (the giggle is feminine-coded), as WPF.
        ///
        /// <para>A MOD's override wins, else the shipped Resources/sounds copy. File.Exists means a
        /// miss is silence rather
        /// than a bogus path handed to the audio service, which is WPF's own behaviour for
        /// giggle6 (it ships as .wav, and the shipped-file lookup only ever asks for .mp3).</para>
        /// </summary>
        // WPF AvatarTubeWindow.Reactions.cs:322-347: regular bubbles use giggle1-4 at half volume.
        private void PlayFallbackBubbleSound(float curvedVolume)
        {
            if (ConditioningControlPanel.Services.ModAudioPolicy.SuppressesGiggleSfx(CoreMods.ActiveModId)) return;
            var name = $"giggle{1 + _random.Next(4)}.MP3";
            var path = CoreModArt.AudioOverridePath(name)
                       ?? System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Resources", "sounds", name);
            if (!File.Exists(path)) return;
            NoteCannedGiggle();
            CoreAudio.PlayOneShot(path, curvedVolume * 0.5f, "bubble-fallback");
        }

        private void PlayGiggleSound(float curvedVolume, string? soundCaller = null)
        {
            // WPF PlayGiggleSound (Speech.cs:2451-2457) asks the shared policy: silent on CCP Default and every Bambi mod.
            if (ConditioningControlPanel.Services.ModAudioPolicy.SuppressesGiggleSfx(CoreMods.ActiveModId)) return;

            var name = $"giggle{5 + _random.Next(4)}.mp3";
            var path = CoreModArt.OverridePath($"sounds/{name}")
                       ?? System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Resources", "sounds", name);
            if (!File.Exists(path)) return;
            NoteCannedGiggle();
            _stopSpoken();   // as above: one clip at a time, so panic's single stop reaches it
            _stopSpoken = CoreAudio.PlayStoppable(path, curvedVolume * 0.7f, string.IsNullOrEmpty(soundCaller) ? "giggle" : "giggle (" + soundCaller + ")");
        }

        // =========================================================================================
        //  Chat shortcut. PORTED from AvatarTubeWindow.ChatInput.cs. DevicesSettingsSection and the
        //  companion hero card read the label; the capture dialog writes the setting back through
        //  SerializeModifiers.
        // =========================================================================================

        /// <summary>
        /// Where <see cref="OpenChatCommand"/> lands. WPF used a <c>RoutedUICommand</c> and let the
        /// routed-command tree find whichever window handled it; Avalonia has no routed commands, so
        /// the open tube claims this in <c>OnOpened</c> and releases it in <c>OnClosed</c>. Volatile
        /// and null-tolerant for the same reason every seam here is: with no tube open the shortcut
        /// must do nothing, not throw into a keypress handler.
        /// </summary>
        private static volatile Action? OpenChatSink;

        /// <summary>The command the chat-shortcut KeyBinding is bound to on every window that
        /// carries it. Always executable - the sink decides whether there is anything to open.</summary>
        public static readonly ICommand OpenChatCommand = new OpenChatCommandImpl();

        private sealed class OpenChatCommandImpl : ICommand
        {
            // Never raised: enablement does not change, so Avalonia's one-shot CanExecute read is
            // the whole story here (see the porting note about CanExecuteChanged).
            public event EventHandler? CanExecuteChanged { add { } remove { } }
            public bool CanExecute(object? parameter) => true;
            public void Execute(object? parameter)
            {
                try { OpenChatSink?.Invoke(); } catch { /* a hotkey must never take the app down */ }
            }
        }

        /// <summary>Opens the chat input panel and puts the caret in it.</summary>
        internal Action<Window> FocusChatWindow = Platform.Win32Windows.FocusChatWindow;

        public void OpenChatInput() => RunOnAvatar(() =>
        {
            _inputPanel.IsVisible = true;
            // WPF waits until input has drained and the panel has been laid out.
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    // WPF ChatInput.cs:685: keep an attached tube at the shell level while a host is open.
                    if (!SuppressSelfRaiseForGameHost)
                    {
                        FocusChatWindow(this);
                        if (!_isAttached && X11Overlay.BackendOf(TryGetPlatformHandle()) == OverlayBackend.X11)
                            X11Overlay.ActivateClickThrough(this);
                    }
                    _txtUserInput.Focus();
                    _txtUserInput.SelectAll();
                }
                catch (Exception ex) { Log.Debug(ex, "AvatarTube: focus chat input failed"); }
            }, DispatcherPriority.ContextIdle);
        });

        /// <summary>
        /// Rebuilds the chat-shortcut KeyBinding on a window from the user's setting. Removes any
        /// prior binding for <see cref="OpenChatCommand"/> first, so repeated calls do not stack
        /// duplicates. Falls back to Ctrl+T on an empty or unparseable setting.
        /// <para>The binding on the TUBE is the lesser half: the tube is
        /// <c>ShowActivated="False"</c> and rarely holds focus, so the binding that actually fires
        /// is the one the shell puts on itself - WPF calls this for MainWindow too.</para>
        /// <para>Deviation: WPF caught <c>NotSupportedException</c> from <c>KeyGesture</c>, which
        /// rejects a bare letter. Avalonia's <c>KeyGesture</c> accepts any pair, so there is nothing
        /// to catch; the capture dialog already refuses a modifier-less letter at the source.</para>
        /// </summary>
        public static void ApplyChatShortcutTo(Window? window)
        {
            if (window == null) return;

            var (key, mods) = CurrentChatShortcut();

            for (int i = window.KeyBindings.Count - 1; i >= 0; i--)
                if (ReferenceEquals(window.KeyBindings[i].Command, OpenChatCommand))
                    window.KeyBindings.RemoveAt(i);

            window.KeyBindings.Add(new KeyBinding
            {
                Gesture = new KeyGesture(key, mods),
                Command = OpenChatCommand,
            });
        }

        /// <summary>"Ctrl+T" / "Alt+Shift+B" — for the hero card button and the Devices row.</summary>
        public static string FormatChatShortcut()
        {
            var (key, mods) = CurrentChatShortcut();

            var parts = new List<string>();
            if ((mods & KeyModifiers.Control) != 0) parts.Add("Ctrl");
            if ((mods & KeyModifiers.Alt) != 0) parts.Add("Alt");
            if ((mods & KeyModifiers.Shift) != 0) parts.Add("Shift");
            if ((mods & KeyModifiers.Meta) != 0) parts.Add("Win");
            parts.Add(key.ToString());
            return string.Join("+", parts);
        }

        /// <summary>
        /// The stored shortcut, defaulted. One reader for both the label and the binding so they can
        /// never disagree about what an unparseable setting means.
        /// </summary>
        internal static (Key Key, KeyModifiers Mods) CurrentChatShortcut()
        {
            var s = CoreSettings.Current.CompanionPrompt;
            var keyName = string.IsNullOrWhiteSpace(s?.ChatShortcutKey) ? "T" : s!.ChatShortcutKey;
            var modsName = s?.ChatShortcutModifiers ?? "Control";

            if (!Enum.TryParse<Key>(keyName, ignoreCase: true, out var key)) key = Key.T;
            if (!TryParseModifiers(modsName, out var mods)) mods = KeyModifiers.Control;
            return (key, mods);
        }

        /// <summary>
        /// Parses the stored "Control,Shift" form. Hand-mapped rather than
        /// <c>Enum.TryParse&lt;KeyModifiers&gt;</c>: Avalonia calls the Windows key <c>Meta</c>, so a
        /// settings file written on the WPF head - which stores "Windows" - would fail to parse and
        /// silently drop the whole combo back to Ctrl+T.
        /// </summary>
        private static bool TryParseModifiers(string s, out KeyModifiers result)
        {
            result = KeyModifiers.None;
            if (string.IsNullOrWhiteSpace(s)) return true;
            foreach (var part in s.Split(new[] { ',', '+', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                switch (part.Trim().ToLowerInvariant())
                {
                    case "control": case "ctrl": result |= KeyModifiers.Control; break;
                    case "alt": result |= KeyModifiers.Alt; break;
                    case "shift": result |= KeyModifiers.Shift; break;
                    case "windows": case "win": case "meta": result |= KeyModifiers.Meta; break;
                    case "none": break;
                    default: return false;
                }
            }
            return true;
        }

        /// <summary>
        /// The stored form, written back by the capture dialog. Still serializes <c>"Windows"</c>
        /// rather than Avalonia's <c>"Meta"</c>, so one settings file keeps working on both heads.
        /// </summary>
        public static string SerializeModifiers(KeyModifiers m)
        {
            if (m == KeyModifiers.None) return "";
            var parts = new List<string>();
            if ((m & KeyModifiers.Control) != 0) parts.Add("Control");
            if ((m & KeyModifiers.Alt) != 0) parts.Add("Alt");
            if ((m & KeyModifiers.Shift) != 0) parts.Add("Shift");
            if ((m & KeyModifiers.Meta) != 0) parts.Add("Windows");
            return string.Join(",", parts);
        }

        // =========================================================================================
        //  Handlers the WPF XAML wired inline whose WPF bodies live in other partials (AvatarClick,
        //  ChatInput.cs:747 SendChatMessageAsync, Speech.cs:368), ported here.
        // =========================================================================================

        /// <summary>Left click bounces her and fires a reaction bark; right click opens the menu.</summary>
        private void OnAvatarPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            var point = e.GetCurrentPoint(this);
            if (point.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
            // With her turn clip the press may be a turn: the click then fires on the release (AvatarTubeWindow.Turn.cs).
            if (TurnPress(e.GetPosition(this), e.Pointer)) return;

            FireAvatarClick(e.GetPosition(this));
        }

        /// <summary>
        /// WPF SendChatMessageAsync (AvatarTubeWindow.ChatInput.cs:747), the stateless path: cooldown gate,
        /// then App.Ai's GetBambiReplyExAsync, which runs ModerationGuard on the input before anything
        /// leaves and on the reply before it is shown. A refused input never enters the chat log (P2/H5).
        /// <para>As WPF (ChatInput.cs:772), a send routes through the Core CompanionBrain (conversation
        /// history, memory) while UseCompanionBrain is on, its default, and takes the stateless call when
        /// it is off or the brain failed to build, with WPF's thinking bubble, double bounce and the asks
        /// offer after a brain reply. The "user talked" signal (App.NotifyUserMessageSent) feeds the memory chat
        /// counter and credits the companion-chat achievements (WPF GamificationBridge.cs:361-380); the tube's
        /// own phrase picks go through the enabled-phrases filter (AwarenessReactionPhrases.Enabled).</para>
        /// </summary>
        internal async System.Threading.Tasks.Task SendChatAsync()
        {
            var input = _txtUserInput.Text?.Trim();
            if (string.IsNullOrEmpty(input)) return;
            if (CoreModerationLog.Counter?.GetState().CooldownActive == true)
            {
                Log.Information("AvatarTubeWindow: chat send swallowed (cooldown active)");
                return;
            }
            _txtUserInput.Text = string.Empty;
            // WPF b248a7b91: Send closes the box. Click her or use the chat key for the next line.
            _inputPanel.IsVisible = false;
            SeasonFeatureTracking.Track(CoreSettings.Current, ConditioningControlPanel.Models.SeasonFeatureKeys.Companion, ev => App.FeatureDayLog?.Note(ev), DateTime.UtcNow);

            var ai = App.Ai;
            var brain = App.Brain;   // decided once, up front, as WPF (ChatInput.cs:772)
            // WPF ChatInput.cs:771-779: both halves cached, so the emit and the branch cannot disagree.
            var aiChatLive = CoreSettings.Current.AiChatEnabled && ai is { IsAvailable: true };
            var routesThroughBrain = aiChatLive && ConditioningControlPanel.Services.Companion.Brain.CompanionBrain.ShouldRoute(brain);
            // WPF ChatInput.cs:788: the brain raises the "user talked" signal itself; emit only for the other paths.
            if (!routesThroughBrain) App.NotifyUserMessageSent();
            if (aiChatLive)
            {
                try
                {
                    StartThinkingAnimation();
#pragma warning disable CS0618 // WPF's kill-switch-off path
                    var result = routesThroughBrain
                        ? await brain!.ChatAsync(input)
                        : await ai!.GetBambiReplyExAsync(input);
#pragma warning restore CS0618
                    PlayDoubleBounce();
                    if (result.Refusal != null) { ShowModerationRefusalBubble(result.Refusal.Source); return; }
                    AddToChatHistory(input, isUser: true);
                    GigglePriority(result.Text, aiGenerated: result.IsAiGenerated);
                    if (routesThroughBrain) ConditioningControlPanel.Services.Companion.Asks.CompanionAskService.Instance.OfferForRequest(input);
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Failed to get AI reply");
                    AddToChatHistory(input, isUser: true);
                    GigglePriority(RandomBambiPhrase(), aiGenerated: false);
                }
                return;
            }
            // No AI configured / not signed in: a preset phrase, no badge, nothing sent. WPF ChatInput.cs:858-859
            // takes the PRESET path: queued, kept out of the chat log, giggle sound one line in five.
            AddToChatHistory(input, isUser: true);
            Giggle(RandomBambiPhrase());
        }

        /// <summary>WPF ShowModerationRefusalBubble (Speech.cs:368): the localized refusal with the POLICY badge.</summary>
        internal void ShowModerationRefusalBubble(ConditioningControlPanel.Services.Moderation.ModerationSource source)
        {
            var text = Loc.Get(source == ConditioningControlPanel.Services.Moderation.ModerationSource.Input
                ? "moderation_input_refusal" : "moderation_output_refusal");
            GigglePriority(text, playSound: false, aiGenerated: false);   // also lands it in the chat log, as WPF
            RunOnAvatar(() => { _aiBadge.IsVisible = false; _policyBadge.IsVisible = true; });
        }

        /// <summary>WPF GetRandomBambiPhrase (Speech.cs:2255): the enabled phrases, else the raw mod pools.</summary>
        internal static string RandomBambiPhrase()
        {
            var enabled = ConditioningControlPanel.Services.Awareness.AwarenessReactionPhrases.Enabled("Generic")
                .Concat(ConditioningControlPanel.Services.Awareness.AwarenessReactionPhrases.Enabled("RandomFloating")).ToArray();
            if (enabled.Length > 0) return enabled[Random.Shared.Next(enabled.Length)];
            var all = (CoreMods.GetPhrases("Generic") ?? Array.Empty<string>())
                .Concat(CoreMods.GetPhrases("RandomFloating") ?? Array.Empty<string>()).ToArray();
            return all.Length == 0 ? "*giggles*" : all[Random.Shared.Next(all.Length)];
        }

    }
}
