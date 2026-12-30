using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Speech;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.UI;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>
    /// Lock Card window — the user must type (or speak) a phrase a number of times before the
    /// cover comes off the screen.
    ///
    /// PORTED from ConditioningControlPanel/Windows/LockCardWindow.xaml.cs. What survives is
    /// everything that only touches this view: the phrase/repeat state machine, the #734 anti-cheat
    /// gate, the progress bar, the encouragement line, the pulse/shake feedback and the voice
    /// panel's visuals. What does NOT survive, and why:
    ///
    ///  - <b>Window placement is portable.</b> <c>SetWindowPos(HWND_TOPMOST)</c> is the XAML's
    ///    <c>Topmost="True"</c>; foreground uses a Windows helper and portable activation;
    ///    <c>WS_EX_TOOLWINDOW</c> is <c>ShowInTaskbar="False"</c>;
    ///    <c>SetLayeredWindowAttributes</c> + <c>AllowsTransparency</c> is
    ///    <c>TransparencyLevelHint="Transparent"</c> + <c>SystemDecorations="None"</c>.
    ///    <c>DisableProcessWindowsGhosting</c>, <c>WindowInteropHelper</c>/<c>HwndSource</c> and the
    ///    <c>WM_DPICHANGED</c> swallow-hook are dropped outright — see the losses listed on
    ///    <see cref="ShowOnAllMonitors"/>.
    ///  - <b>The multi-monitor cover set is real</b> — <c>DualMonitorEnabled</c> from
    ///    <c>CoreSettings</c>, screens from <c>ScreenList.Enumerate</c>, the primary owning the
    ///    keyboard and the rest mirroring it. The <b>pool and the dead-man's switch are not</b>:
    ///    both are hwnds and a background thread force-dropping a layered window at the Win32
    ///    level, so a wedged UI thread here leaves the cover up. See <see cref="ShowOnAllMonitors"/>.
    ///  - <b>Settings are wired</b>: the five per-user card colours and the panic-key name come
    ///    from <c>CoreSettings.Current</c>, with the mod pack's accent from <c>CoreMods</c>, so a
    ///    recoloured card draws correctly here.
    ///  - <b>Voice solve is wired</b> through the Core SpeechEngine the head seeds
    ///    (PulseMicSource.Speech). <b>Services still in the WPF head</b>:
    ///    App.Progression / App.Achievements / App.LockCard (XP, achievements, completion notify)
    ///    and App.PanicHook (no global keyboard hook exists on this head at all).
    ///
    /// Placeholder session state is applied in the constructor so the headless render shows a live
    /// card rather than an empty one.
    /// </summary>
    public partial class LockCardWindow : Window
    {
        // Sample card for the headless render; live cards are scheduled by CoreLockCard.
        private const int SampleRepeats = 3;

        /// <summary>
        /// The visible set. Drives <see cref="IsAnyOpen"/> (which BubbleCountResultWindow's mercy
        /// flow polls every 500 ms), the mirror sync and every "all windows" fan-out below.
        /// Populated by <see cref="ShowOnAllMonitors"/> only - NOT by the constructor, or a
        /// --render-all pass would leave phantom cards in it and IsAnyOpen would lie.
        /// </summary>
        private static readonly List<LockCardWindow> _allWindows = new();
        private static readonly object _remoteSnapshotLock = new();
        private static (string Text, int Pos, int Typos, int Done)? _remoteSnapshot;

        /// <summary>Remote Control v2 preview: the card being typed right now (phrase, characters
        /// typed, typos, repeats done), or null when no card is up. Thread-safe.</summary>
        internal static (string Text, int Pos, int Typos, int Done)? RemoteSnapshot
        {
            get { lock (_remoteSnapshotLock) return _remoteSnapshot; }
        }

        private static void ClearRemoteSnapshot()
        {
            lock (_remoteSnapshotLock) _remoteSnapshot = null;
        }

        private void PublishRemoteSnapshot(int pos)
        {
            if (!_isPrimary || _isCompleted || !_allWindows.Contains(this)) return;
            lock (_remoteSnapshotLock) _remoteSnapshot = (_phrase ?? "", Math.Max(0, pos), _totalErrors, _completedRepeats);
        }

        /// <summary>Exactly one card owns the keyboard; every other monitor is a read-only mirror
        /// that echoes what the primary types.</summary>
        private bool _isPrimary = true;

        /// <summary>A test card awards no XP and notifies no service - WPF's own gate.</summary>
        private bool _isTest;
        private bool _covered;   // CoverScreen ran; the Opened fallback must not re-place the card
        /// <summary>Taken down by a newer card's show (WPF DismissToPool): the slot and the remote
        /// snapshot belong to the successor, so this card's close releases neither.</summary>
        private bool _replaced;

        // Per-session config (mutable: the WPF original pooled windows and reconfigured on reuse).
        private string _phrase = "";
        private int _requiredRepeats;
        private bool _strictMode;
        private bool _voiceMode;
        private bool _voiceListening;
        private System.Threading.CancellationTokenSource? _voiceCts;
        private int _completedRepeats;
        private bool _isCompleted;
        private DispatcherTimer? _closeTimer;
        private bool _fadingOut;

        // ── Anti-cheat: the phrase must actually be TYPED (#734) ───────────────
        // Blocking the clipboard keys alone was never enough, and undo was the bigger hole:
        // RegisterSuccessfulRepeat clears the box, so Ctrl+Z put the whole phrase straight back and
        // re-fired the match. Belt and braces: the input is hardened (no paste, no undo, no
        // clipboard gestures) AND a repeat is only accepted once the user has produced at least as
        // many characters as the phrase is long.
        private int _keystrokes;          // characters genuinely entered since the last accepted repeat
        private int _lastInputLength;     // previous TxtInput.Text length, for the growth fail-safe
        private bool _sawTextInput;       // the text-input handler already credited this change

        // Achievement tracking: CompleteCard hands these to App.Achievements, App.Quests and the Chaster
        // typo tab, as WPF LockCardWindow.xaml.cs:917-924 does.
        private DateTime _startTime;
        private int _totalErrors;
        private int _totalCharsTyped;

        // WPF named nine SolidColorBrushes and a ScaleTransform directly. Avalonia only name-scopes
        // StyledElements, so each is reached through the control that owns it.
        private readonly TextBlock _txtTitle, _txtPhrase, _txtVoiceHeard,
                                   _txtProgress, _txtStrict, _txtHint, _txtEscHint;
        private readonly IconLabel _txtVoiceState;
        private readonly TextBox _txtInput;
        private readonly Border _cardBorder, _inputBorder, _voiceLevelFill,
                                _progressBar, _progressBarContainer;
        private readonly StackPanel _voicePanel, _completionPanel;
        private readonly Grid _mainGrid;

        /// <summary>Linux X11 turns CanResize=false into min==max WM_NORMAL_HINTS that fight
        /// full-monitor cover placement; the card is undecorated so no resize grips exist.</summary>
        internal static bool PlatformCoverCanResize(bool linux) => linux;

        public LockCardWindow()
        {
            AvaloniaXamlLoader.Load(this);
            CanResize = PlatformCoverCanResize(OperatingSystem.IsLinux());

            _mainGrid = this.FindControl<Grid>("MainGrid")!;
            _cardBorder = this.FindControl<Border>("CardBorder")!;
            _txtTitle = this.FindControl<TextBlock>("TxtTitle")!;
            _txtPhrase = this.FindControl<TextBlock>("TxtPhrase")!;
            _inputBorder = this.FindControl<Border>("InputBorder")!;
            _txtInput = this.FindControl<TextBox>("TxtInput")!;
            _voicePanel = this.FindControl<StackPanel>("VoicePanel")!;
            _txtVoiceState = this.FindControl<IconLabel>("TxtVoiceState")!;
            _voiceLevelFill = this.FindControl<Border>("VoiceLevelFill")!;
            _txtVoiceHeard = this.FindControl<TextBlock>("TxtVoiceHeard")!;
            _txtProgress = this.FindControl<TextBlock>("TxtProgress")!;
            _progressBarContainer = this.FindControl<Border>("ProgressBarContainer")!;
            _progressBar = this.FindControl<Border>("ProgressBar")!;
            _txtStrict = this.FindControl<TextBlock>("TxtStrict")!;
            _txtHint = this.FindControl<TextBlock>("TxtHint")!;
            _completionPanel = this.FindControl<StackPanel>("CompletionPanel")!;
            _txtEscHint = this.FindControl<TextBlock>("TxtEscHint")!;

            // WPF :167-185: losing focus snaps it back so keystrokes cannot leak into another app.
            // Windows borrows input when needed; other window managers receive Activate().
            Deactivated += (_, _) =>
            {
                if (_isCompleted) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (_isCompleted || _fadingOut || !IsVisible) return;
                    if (OperatingSystem.IsLinux()) RaiseAboveVideos();
                    if (!_isPrimary) return;
                    Platform.ForegroundGrab.Take(Platform.ForegroundGrab.Handle(this));
                    Activate();
                    FocusInput();
                }, DispatcherPriority.Input);
            };

            // ── Input hardening (#734) ─────────────────────────────────────────
            // Kills every paste route at the source — Ctrl+V, Shift+Insert, the context menu and
            // drag-drop. Programmatic Text sets do NOT raise it, so a mirror sync is unaffected.
            _txtInput.AddHandler(TextBox.PastingFromClipboardEvent, (_, e) =>
            {
                e.Handled = true;
                RejectCheat("paste");
            });

            // No undo stack ⇒ Ctrl+Z can't resurrect the phrase RegisterSuccessfulRepeat cleared.
            _txtInput.IsUndoEnabled = false;

            // WPF's PreviewKeyDown / PreviewTextInput are Avalonia's tunnelling KeyDown / TextInput.
            // Both MUST tunnel: the bubbling versions run after TextBox's own handling, which is
            // exactly the bug #734 fixed on the WPF side.
            _txtInput.AddHandler(KeyDownEvent, TxtInput_PreviewKeyDown, RoutingStrategies.Tunnel);
            // The key up that ends a held blocked gesture (WPF e.IsRepeat; see TxtInput_PreviewKeyDown).
            AddHandler(KeyUpEvent, (_, e) => { if (e.Key == _heldRejectKey) _heldRejectKey = null; },
                RoutingStrategies.Tunnel, handledEventsToo: true);
            Deactivated += (_, _) => _heldRejectKey = null;
            _txtInput.AddHandler(TextInputEvent, (_, e) =>
            {
                _keystrokes += Math.Max(1, e.Text?.Length ?? 1);
                _sawTextInput = true;
            }, RoutingStrategies.Tunnel);

            // Judged at the moment of change, as WPF: TextBox.TextChanged is deferred on Avalonia, so
            // fast typing could land "phrase"+"G" in one judgement (lost repeat + an error).
            _txtInput.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) TxtInput_TextChanged(); };
            KeyDown += (_, e) => Window_KeyDown(e);
            Loaded += (_, _) => OnShown();
            // Fallback only: ShowOnAllMonitors places every card before Show. Covering here again
            // re-placed the primary onto the monitor it spawned on first, and KWin then clamped
            // its move to the real one (the bottom 302 px of a 1.0x screen stayed usable).
            Opened += (_, _) => { if (!_covered) CoverScreen(Screens.ScreenFromWindow(this) ?? Screens.Primary); };

            Configure(Loc.Get("label_good_girls_obey"), SampleRepeats, strictMode: false, voiceMode: false);
        }

        /// <summary>
        /// Bind a TextBlock to a localization key rather than assigning <c>.Text</c>. Avalonia keeps
        /// the XAML's {loc:Str} binding alive under a local value, so a plain assignment is undone
        /// on the next language change (see CLAUDE.md). Same binding the markup extension builds.
        /// </summary>
        private static void SetLocalized(TextBlock target, string key) =>
            target[!TextBlock.TextProperty] = new Binding($"[{key}]")
            {
                Source = LocalizationManager.Instance,
                Mode = BindingMode.OneWay,
            };

        /// <summary>Plain text that a language change must not overwrite: drops any {loc:Str}
        /// binding first (WPF's assignment replaces its binding; Avalonia's keeps it alive).</summary>
        private static void SetPlain(TextBlock target, string text)
        {
            // A new binding replaces the {loc:Str} one; ClearValue alone leaves it attached.
            target[!TextBlock.TextProperty] = new Binding { Source = text, Mode = BindingMode.OneTime };
        }

        /// <summary>
        /// Apply per-session configuration: phrase, repeat count, strict/voice mode, and reset every
        /// transient piece of card state. The WPF original also positioned the window on a specific
        /// <c>System.Windows.Forms.Screen</c> in device pixels via <c>SetWindowPos</c>; here the
        /// window is placed and sized by <c>CoverScreen</c> before it is shown.
        /// </summary>
        private void Configure(string phrase, int repeats, bool strictMode, bool voiceMode)
        {
            _closeTimer?.Stop();
            _closeTimer = null;
            _voiceMode = false;      // WPF :326: tear any prior voice loop down before reconfiguring
            StopVoiceSolve();
            _completedRepeats = 0;
            _isCompleted = false;
            ResetKeystrokeGate();

            _phrase = phrase;
            _requiredRepeats = Math.Max(1, repeats);
            _strictMode = strictMode;
            // WPF :338-342: voice degrades to typing if the offline engine isn't usable, so the
            // user can never be trapped behind a mic that won't cooperate.
            _voiceMode = voiceMode && CoreSpeech.IsAvailable && CoreSettings.Current.MicConsentGiven;
            if (voiceMode && !_voiceMode)
                Log.Information("LockCardWindow: voice mode requested but unavailable — falling back to typing");

            SetPlain(_txtPhrase, phrase);   // the session phrase, never the XAML's loc key

            // Clear any pulse/shake transform and reset input + panels to the fresh (unsolved) look.
            _cardBorder.RenderTransform = null;
            _txtInput.IsEnabled = true;
            _txtInput.Clear();
            // Row B47: the box takes 200 characters (XAML) and a mod's pool phrase may hold 500, so a long phrase could
            // never be typed in full. The box grows with the phrase (three per character: an ellipsis typed as dots).
            _txtInput.MaxLength = Math.Max(200, (phrase?.Length ?? 0) * 3);
            _completionPanel.IsVisible = false;
            _txtHint.IsVisible = true;
            _txtHint.Foreground = new SolidColorBrush(Color.FromRgb(0x66, 0x66, 0x66));
            _txtVoiceHeard.Text = "I heard: …";

            // Swap the input affordance for the voice panel when solving by voice.
            if (_voiceMode)
            {
                _inputBorder.IsVisible = false;
                _voicePanel.IsVisible = true;
                SetPlain(_txtTitle, "SAY IT TO UNLOCK");
                SetVoiceStateColor(VoicePink);
                SetVoiceLevel(0);
            }
            else
            {
                _inputBorder.IsVisible = true;
                _voicePanel.IsVisible = false;
                SetLocalized(_txtTitle, "label_type_to_unlock_2");
            }

            UpdateProgress();

            if (_strictMode) SetLocalized(_txtStrict, "label_strict");
            else SetPlain(_txtStrict, "");
            RefreshEscHint();

            // Exactly one card owns the keyboard and every other monitor mirrors it, as in WPF.
            ApplyInputAffordance();
            ApplyColors();
        }

        /// <summary>
        /// Input affordance for this card. Exactly one card (the primary) owns the keyboard; every
        /// other monitor is a read-only mirror that echoes what the primary types.
        /// </summary>
        private void ApplyInputAffordance()
        {
            if (!_isPrimary)
            {
                _txtInput.IsReadOnly = true;
                _txtInput.Focusable = false;
                SetLocalized(_txtHint, "label_input_synced_from_primary_monitor");
                if (_voiceMode) SetVoiceState(IconKind.Mic, "Speak on the main monitor");
                return;
            }

            _txtInput.IsReadOnly = false;
            _txtInput.Focusable = true;
            if (_voiceMode)
            {
                SetVoiceState(IconKind.Mic, "Listening…");
                SetPlain(_txtHint, "Say the phrase out loud, clearly.");
            }
            else SetLocalized(_txtHint, "label_type_the_phrase_exactly_as_shown_above");
        }

        /// <summary>
        /// Give this card the caret. In voice mode there is no visible textbox, so the Window itself
        /// takes focus (keeps Esc and the key handler live); in typing mode the input does.
        /// </summary>
        private void FocusInput()
        {
            if (_voiceMode) Focus(); else _txtInput.Focus();
        }

        /// <summary>
        /// Runs on every show. Topmost comes from XAML; Windows foreground uses the native helper.
        /// Other platforms use Activate().
        /// </summary>
        private void OnShown()
        {
            _startTime = DateTime.Now;
            _totalErrors = 0;
            _totalCharsTyped = 0;
            PublishRemoteSnapshot(Math.Max(0, (_txtInput.Text?.Length ?? 0) - _consumed));

            // A mirror must never take the foreground: it would pull focus off the one card the
            // user can actually type into.
            if (_isPrimary)
            {
                Platform.ForegroundGrab.Take(Platform.ForegroundGrab.Handle(this));
                Activate();
                FocusInput();
            }
            if (_covered) RaiseAboveVideos();

            Log.Information("Lock Card shown - PhraseChars: {Chars}, Repeats: {Repeats}, Strict: {Strict}, Voice: {Voice}, Foreground: {Foreground}",
                (_phrase ?? "").Length, _requiredRepeats, _strictMode, _voiceMode, Platform.ForegroundGrab.Owns(Platform.ForegroundGrab.Handle(this)));

            // Begin the spoken-solve listen loop on the primary monitor (WPF :620).
            if (_isPrimary && _voiceMode) StartVoiceSolve();
        }

        /// <summary>
        /// A strict card refuses to close until it is solved. This is where WPF's Alt+F4 defence
        /// actually lived: the <c>KeyDown</c> branch only covered the in-process key, while the WM's
        /// own close gesture (titlebar, Alt+F4, a task switcher) arrives as a close request. On X11
        /// that is <c>WM_DELETE_WINDOW</c>, which Avalonia surfaces here as a cancellable
        /// <c>Closing</c> — the same hook, so strict mode keeps its teeth off Windows.
        ///
        /// Deregistration from the visible set happens in <see cref="OnClosed"/> rather than here,
        /// since a cancelled close must not leave the set; that is also where the card leaves the
        /// dead-man's switch and the last one releases the LockCard queue slot (#462). WPF's
        /// un-poisoning of the hwnd and the pool removal have no twin here: there is no pool.
        /// </summary>
        protected override void OnClosing(WindowClosingEventArgs e)
        {
            // In strict mode, only allow closing if completed.
            if (_strictMode && !_isCompleted)
            {
                e.Cancel = true;
                ShakeCard();
                return;
            }

            _closeTimer?.Stop();
            _fadingOut = false;
            _voiceMode = false;
            StopVoiceSolve();   // the mic closes with the card, not 10 s later
            base.OnClosing(e);
        }

        protected override void OnClosed(EventArgs e)
        {
            // --render-all closes the window externally and a live tick would outlive the view in
            // that shared process.
            _closeTimer?.Stop();
            _closeTimer = null;
            _allWindows.Remove(this);
            Platform.LockCardDeadManSwitch.Cards.Unregister(this);   // the last card out stands the switch down
            if (_replaced)
            {
                base.OnClosed(e);
                return;
            }
            if (_allWindows.Count == 0 || _isPrimary) ClearRemoteSnapshot();
            base.OnClosed(e);
            if (_allWindows.Count == 0)
            {
                AllClosed?.Invoke();
                // WPF OnClosing's last-window release (InteractionQueueService.Complete): the next waiting item starts.
                Queue.Complete(InteractionQueueCoordinator.InteractionType.LockCard);
            }
        }

        // ── Anti-cheat ─────────────────────────────────────────────────────────

        /// <summary>
        /// Swallow the clipboard / undo gestures before the TextBox's own handling can act on them.
        /// This MUST be the TUNNELLING handler: on the bubbling one, TextBox has already run
        /// Paste/Undo and marked the event handled — that was the #734 bug.
        /// </summary>
        private void TxtInput_PreviewKeyDown(object? sender, KeyEventArgs e)
        {
            if (!IsBlockedInputGesture(e.Key, e.KeyModifiers)) return;

            // Auto-repeat: still swallowed, but WITHOUT the feedback (WPF :260 `e.IsRepeat`). Holding
            // Ctrl+Z fires ~30 of these a second and each RejectCheat starts an animation on every
            // fullscreen card. The first press already shook every card. Avalonia's KeyEventArgs has
            // no IsRepeat, so a repeat is what the OS repeat is: a down of the key already held, with
            // no key up between. Separate quick presses each shake, as in WPF.
            var repeat = _heldRejectKey == e.Key;
            _heldRejectKey = e.Key;

            e.Handled = true;
            if (!repeat) RejectCheat($"key {e.KeyModifiers}+{e.Key}");
        }

        /// <summary>The blocked gesture key held down right now (cleared on its key up).</summary>
        private Key? _heldRejectKey;

        /// <summary>
        /// Every keyboard gesture that could put text into the box without typing it, or take text
        /// out of it: clipboard (Ctrl+C/V/X, Ctrl+Insert, Shift+Insert, Shift+Delete), select-all,
        /// and undo/redo. Pure so it can be unit-tested. Escape is deliberately NOT here: it is an
        /// exit, not a way to cheat text into the box — whether it closes the card is decided once,
        /// in <see cref="Window_KeyDown"/> via <see cref="EscClosesCard"/>.
        /// </summary>
        internal static bool IsBlockedInputGesture(Key key, KeyModifiers mods)
        {
            // HasFlag rather than ==, so Ctrl+Shift+V (paste as plain text) is caught too.
            //
            // ...but NOT with Alt down: AltGr arrives as Ctrl+Alt, so on Polish, Croatian and
            // US-International layouts AltGr+{C,V,X,A,Z,Y} are how you type ć/ź/ą/ż and friends.
            // Blocking those made any phrase containing them literally unsolvable.
            if (mods.HasFlag(KeyModifiers.Control) && !mods.HasFlag(KeyModifiers.Alt) &&
                (key == Key.C || key == Key.V || key == Key.X || key == Key.A ||
                 key == Key.Z || key == Key.Y || key == Key.Insert))
                return true;

            // Legacy clipboard gestures: Shift+Insert = paste, Shift+Delete = cut.
            if (mods.HasFlag(KeyModifiers.Shift) && (key == Key.Insert || key == Key.Delete))
                return true;

            return false;
        }

        /// <summary>
        /// The semantic half of the anti-cheat: a repeat only counts once the user has produced at
        /// least as many characters as the phrase is long. Any route that fills the box in one shot
        /// (paste, undo, a drop) leaves the credit far short of this, so the match is refused.
        /// </summary>
        internal static bool HasTypedEnough(int keystrokes, int phraseLength) => keystrokes >= phraseLength;

        /// <summary>
        /// Keystroke credit for a text change the tunnelling TextInput handler did NOT account for:
        /// the full growth of the box, not a single character.
        ///
        /// The old "+1 only if it grew by exactly one" rule silently bricked every bulk-but-
        /// legitimate input route — a CJK IME commits the whole composed phrase in one change with
        /// no TextInput at all, as do voice typing and the emoji picker. The gate then saw 0
        /// keystrokes for a full-phrase match, wiped the box, and the card became unsolvable.
        ///
        /// This costs no cheat resistance: pasting is cancelled before it reaches the box, undo is
        /// off, and every blocked gesture is handled before the TextBox acts.
        /// </summary>
        internal static int CreditFailSafeGrowth(bool sawTextInput, int previousLength, int currentLength)
            => (!sawTextInput && currentLength > previousLength) ? currentLength - previousLength : 0;

        /// <summary>
        /// Visible "no" for a blocked shortcut or a rejected bulk insert. Deliberately wordless (a
        /// shake of every card, mirrors included, WPF :325-332) so there is no new user-facing string
        /// to localize.
        /// </summary>
        private void RejectCheat(string reason)
        {
            Log.Debug("LockCardWindow: blocked cheat attempt ({Reason})", reason);
            foreach (var window in Fanout())
            {
                try { window.ShakeCard(); } catch { }
            }
        }

        /// <summary>Zero the typing credit. Called wherever the input is cleared.</summary>
        private void ResetKeystrokeGate()
        {
            _keystrokes = 0;
            _lastInputLength = _txtInput?.Text?.Length ?? 0;
            _sawTextInput = false;
        }

        // ── Typing ─────────────────────────────────────────────────────────────

        private void TxtInput_TextChanged()
        {
            // A mirror's Text is set programmatically by SyncInputToAllWindows, so it is never
            // credited as typing and never judged as a match.
            if (_isCompleted || !_isPrimary) return;

            var full = _txtInput.Text ?? "";
            // Letters before _consumed belong to a repeat already scored, waiting for ClearTyped.
            var input = full.Substring(Math.Min(_consumed, full.Length));

            // Fail-safe keystroke accounting: the tunnelling TextInput handler is the counter of
            // record, but if an input method delivers text without raising it, credit the growth.
            _keystrokes += CreditFailSafeGrowth(_sawTextInput, _lastInputLength, full.Length);
            _sawTextInput = false;
            _lastInputLength = full.Length;

            _totalCharsTyped++;

            // Both sides through Core's LockCardText (WPF :740-760, ccp-bugs#1169): "..." against a
            // typographic ellipsis, straight vs curly quotes, NBSPs are neither errors nor blockers.
            if (input.Length > 0 && !LockCardText.IsPrefixOf(input, _phrase))
            {
                _totalErrors++;
                ConditioningControlPanel.Services.Remote.RemoteScreenFeed.Note("typo");   // WPF TypoMade (:774)

                // "Reset on typo" (WPF :763-775, ccp-bugs #1163, off by default): a mistake wipes
                // the line the way a finished repeat does, so the user starts this repeat over.
                if (CoreSettings.Current.LockCardResetOnTypo)
                {
                    ClearTyped(full.Length);
                    ResetKeystrokeGate();
                    SyncInputToAllWindows("");
                    PublishRemoteSnapshot(0);
                    return;
                }
            }

            SyncInputToAllWindows(full);
            PublishRemoteSnapshot(input.Length);

            if (LockCardText.Matches(input, _phrase))
            {
                // The gate lives at THIS call site only. The spoken-solve path calls
                // RegisterSuccessfulRepeat directly and must never be gated on typing. The bar is
                // the shorter length, as WPF: an IME's single "…" for three dots is not a cheat.
                if (HasTypedEnough(_keystrokes, Math.Min(_phrase.Length, input.Length)))
                {
                    RegisterSuccessfulRepeat(full.Length);
                }
                else
                {
                    // A full-phrase match that nobody typed: some insertion route got past the
                    // hardening above. Refuse it and make the user type it for real.
                    Log.Information(
                        "Lock Card: rejected an untyped match ({Keys} keystroke(s) for a {Len}-char phrase) (#734)",
                        _keystrokes, _phrase.Length);
                    ClearTyped(full.Length);
                    ResetKeystrokeGate();
                    PublishRemoteSnapshot(0);
                    RejectCheat("untyped match");
                }
            }
        }

        private int _consumed;

        /// <summary>Drop the first <paramref name="upTo"/> characters of the box, keeping whatever
        /// was typed after them (the next repeat's first letter in a fast burst). Deferred at Send
        /// priority, ahead of the next input: a write from inside the Text change notification is
        /// pushed back by the template's presenter binding, re-scoring the same repeat.</summary>
        private void ClearTyped(int upTo)
        {
            _consumed = upTo;
            Dispatcher.UIThread.Post(() =>
            {
                if (_consumed == 0) return;
                var t = _txtInput.Text ?? "";
                var rest = t.Length > _consumed ? t.Substring(_consumed) : "";
                _consumed = 0;
                _lastInputLength = rest.Length;   // what survives was already credited
                _txtInput.Text = rest;
                _txtInput.CaretIndex = rest.Length;
                if (_isCompleted) foreach (var w in Fanout()) w._txtInput.Text = rest;   // the handler skips completed cards
            }, DispatcherPriority.Send);
        }

        /// <summary>Shared completion step for one correct repeat. UI thread only.</summary>
        private void RegisterSuccessfulRepeat(int consumedTo = -1)
        {
            if (_isCompleted) return;

            _completedRepeats++;

            // Clear input for next repeat (no-op/harmless in voice mode).
            ClearTyped(consumedTo < 0 ? (_txtInput.Text ?? "").Length : consumedTo);
            // The next repeat has to be earned from scratch — the clear Ctrl+Z used to undo.
            ResetKeystrokeGate();

            var encouragement = _completedRepeats < _requiredRepeats ? GetEncouragement() : null;
            foreach (var window in Fanout())
            {
                window._completedRepeats = _completedRepeats;
                window.UpdateProgress();
                window.PulseCard();
                if (encouragement == null) continue;
                SetPlain(window._txtHint, encouragement);
                window._txtHint.Foreground = new SolidColorBrush(Color.FromRgb(100, 200, 100));
            }

            if (_completedRepeats >= _requiredRepeats) CompleteCard();
            else PublishRemoteSnapshot(0);
        }

        private void CompleteCard()
        {
            var completionTime = (DateTime.Now - _startTime).TotalSeconds;

            // The XP award, WPF's body verbatim including the !_isTest gate and the strict 1.5x
            // multiplier. CoreProgression keeps its string-based provider contract, so the shared
            // CCP.Core/Services/XPSource.cs member LockCard crosses as its name.
            if (!_isTest)
            {
                var xpAmount = (50 * _requiredRepeats) + 200;
                if (_strictMode) xpAmount = (int)(xpAmount * 1.5);
                CoreProgression.AddXP(xpAmount, "LockCard");
                // WPF LockCardWindow.xaml.cs:910 -> AchievementService.TrackLockCardCompletion:508: the
                // count + unlocks (Core), the quest credit, then Circe's tab (typos cost, the card pays back).
                App.Achievements?.TrackLockCardCompletion(completionTime, _totalErrors, _requiredRepeats);
                App.Quests?.TrackLockCardCompleted();
                try { Platform.ChasterHead.Service?.Note("typo", _totalErrors); Platform.ChasterHead.Service?.Note("lockcard"); }
                catch (Exception ex) { Log.Debug("chaster lock card hook: {E}", ex.Message); }
                try { ReactionCompleted?.Invoke(_phrase, _totalErrors, _requiredRepeats); } catch (Exception ex) { Log.Debug("lock card reaction handler: {E}", ex.Message); }
                try { Completed?.Invoke(); } catch (Exception ex) { Log.Debug("lock card completed handler: {E}", ex.Message); }
                ConditioningControlPanel.Services.Remote.RemoteScreenFeed.Note("done");   // WPF LockCardCompleted
                // WPF LockCardService.NotifyCompleted (:55-70): EMI's lockCardSolved, fired from the one place a
                // completed card is announced. {n} = tries; a clean card carries no number.
                try { EmiDeskFire("lockCardSolved", _totalErrors > 0 ? (object?)new { n = _totalErrors + 1 } : null); }
                catch (Exception ex) { Log.Debug("lock card EMI moment: {E}", ex.Message); }
            }

            Log.Information("Lock Card completed - {Repeats} repeats in {Time:F1}s with {Errors} errors{Test}",
                _requiredRepeats, completionTime, _totalErrors, _isTest ? " (TEST)" : "");

            PublishRemoteSnapshot(0);   // WPF RemoteSnapshot stays up through the completion hold, until the windows close
            foreach (var window in Fanout())
            {
                window._isCompleted = true;
                window._txtInput.IsEnabled = false;
                window._txtHint.IsVisible = false;
                window._completionPanel.IsVisible = true;
            }

            // Auto-close after delay
            _closeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            _closeTimer.Tick += (_, _) =>
            {
                _closeTimer?.Stop();
                if (GentleVisuals.On) FadeOutThenDismiss();
                else CloseAllWindows();
            };
            _closeTimer.Start();
        }

        /// <summary>
        /// The windows this one speaks for: the whole visible set (a snapshot - a fan-out can close
        /// windows), or just itself when this card was never registered, which is the design
        /// constructor's standalone window. Every "all windows" operation goes through this, so a
        /// standalone card still progresses instead of silently doing nothing.
        /// </summary>
        private List<LockCardWindow> Fanout() =>
            _allWindows.Contains(this) ? _allWindows.ToList() : new List<LockCardWindow> { this };

        /// <summary>Echo the primary's box onto every mirror. A programmatic Text set raises
        /// TextChanged but not TextInput, and the mirror's own handler returns immediately on
        /// <c>!_isPrimary</c>, so nothing here is credited as typing.</summary>
        private void SyncInputToAllWindows(string input)
        {
            foreach (var window in Fanout())
                if (window != this && !window._isCompleted)
                    window._txtInput.Text = input;
        }

        private void UpdateProgress()
        {
            _txtProgress.Text = Loc.GetF("lockcard_progress", _completedRepeats, _requiredRepeats);

            // Update progress bar width based on actual container width
            var progressPercent = _requiredRepeats > 0 ? (double)_completedRepeats / _requiredRepeats : 0;
            var maxWidth = _progressBarContainer.Bounds.Width > 0 ? _progressBarContainer.Bounds.Width : 200;
            _progressBar.Width = maxWidth * progressPercent;
        }

        private string GetEncouragement()
        {
            var remaining = _requiredRepeats - _completedRepeats;
            var messages = new[]
            {
                Loc.GetF("lockcard_encourage_1", remaining),
                Loc.GetF("lockcard_encourage_2", remaining),
                Loc.GetF("lockcard_encourage_3", remaining),
                Loc.GetF("lockcard_encourage_4", remaining),
                Loc.GetF("lockcard_encourage_5", remaining)
            };

            return messages[_completedRepeats % messages.Length];
        }

        // ── Escape ─────────────────────────────────────────────────────────────

        /// <summary>
        /// #875: is there a panic escape from this card RIGHT NOW? On WPF the panic key rides a
        /// <c>WH_KEYBOARD_LL</c> hook that can be absent while the setting says yes, so the answer
        /// was <c>PanicKeyEnabled &amp;&amp; PanicHook.IsInstalled</c>.
        /// Here the hook half is the X11 panic listener (Platform/X11PanicKey); when it is down (no X
        /// display, native Wayland only) this falls OPEN, exactly as WPF does when the hook is gone.
        /// </summary>
        private static bool PanicEscapeIsLive => CoreSettings.Current.PanicKeyEnabled && PanicHookIsInstalled;

        /// <summary>Also false while the listener's key resolved to no keycode: a strict card must not
        /// lose Esc to a panic key that can never fire.</summary>
        private static bool PanicHookIsInstalled => PanicLiveForTest ?? Platform.PanicListeners.Live;   // X11 listener or the Windows hook

        /// <summary>Test seam: a headless run has no global listener; null = ask the real ones.</summary>
        internal static bool? PanicLiveForTest;

        /// <summary>Shakes started on this card (tests count the "no").</summary>
        internal int ShakeCount { get; private set; }

        /// <summary>The bottom hint as painted now (tests read it).</summary>
        internal string EscHintShown => _txtEscHint?.Text ?? "";

        /// <summary>
        /// #875: does Esc close THIS card? Non-strict cards: yes. Strict cards: only while a panic
        /// escape is actually live, because otherwise Esc is the sole remaining exit and strict mode
        /// must never become an inescapable trap. Every failure mode here falls open, not shut.
        /// </summary>
        private bool EscClosesCard => !_strictMode || !PanicEscapeIsLive;

        /// <summary>
        /// #875: paint the bottom hint from the exit this card honours RIGHT NOW, rather than
        /// promising a key that will do nothing.
        /// </summary>
        private void RefreshEscHint()
        {
            if (_txtEscHint == null) return;
            // #1547 (WPF 7.2.2): a strict card with a live panic key names it; when it IS Escape, say
            // Escape still ends the card (panic always does), not "only the panic key (Escape)".
            var panicKey = CoreSettings.Current.PanicKey;
            // #1582 (WPF 7.2.3): a strict card with panic switched off closes on Escape by design; say why.
            var strictPanicOff = _strictMode && !CoreSettings.Current.PanicKeyEnabled;
            var hintKey = LockCardStrictCopy.HintKey(EscClosesCard, panicKey, strictPanicOff);
            if (hintKey == LockCardStrictCopy.HintOnlyPanicKey) SetPlain(_txtEscHint, Loc.GetF(hintKey, panicKey ?? "?"));
            else SetLocalized(_txtEscHint, hintKey);
        }

        private void Window_KeyDown(KeyEventArgs e)
        {
            // Esc closes the card unless strict mode is on AND a panic escape is genuinely live to
            // cover it. Strict means "type it out, or panic out" — never "no exit".
            if (e.Key == Key.Escape && !_isCompleted)
            {
                if (EscClosesCard)
                {
                    Log.Information("Lock Card closed via ESC (strict={Strict})", _strictMode);
                    CloseAllWindows();
                }
                else
                {
                    // Refused. The gate is live, so repaint the hint on every card now that the user
                    // has told us they are looking for the exit (WPF :711-714).
                    foreach (var window in Fanout())
                    {
                        try { window.RefreshEscHint(); } catch { }
                    }
                }
            }

            // The WPF original also swallowed Alt+F4 here via e.SystemKey. Avalonia has no
            // SystemKey and the WM eats Alt+F4 before it is ever a key event, so the block moved to
            // where the close actually arrives: OnClosing, which cancels an unsolved strict card
            // for the WM gesture AND for Alt+F4. Same defence, one hook instead of two.

            // Backstop only: covers keys pressed while the input doesn't have focus (voice mode).
            // The real block is TxtInput_PreviewKeyDown. Do NOT move the Esc branch above into a
            // tunnelling handler — it is the deliberate exit and has to stay where nothing upstream
            // can swallow it.
            if (IsBlockedInputGesture(e.Key, e.KeyModifiers))
            {
                e.Handled = true;
            }
        }

        // ── Colours ────────────────────────────────────────────────────────────

        /// <summary>
        /// Repaint the cover, the card, the phrase, the input and the glow from the five per-user
        /// settings (LockCardBackgroundColor / TextColor / InputBackgroundColor / InputTextColor /
        /// AccentColor), falling back to the mod pack's accent exactly as WPF does.
        ///
        /// <para>WPF named nine SolidColorBrushes in its XAML and mutated <c>.Color</c> on each;
        /// Avalonia cannot name a brush (AVLN2000), so each is reached through the control that
        /// owns it and replaced wholesale. Same surfaces, same order, same fallbacks — a setting
        /// left empty lands on the literal the WPF code used, which is also what the .axaml
        /// paints, so an unconfigured card looks exactly as it did before this ran.</para>
        /// </summary>
        private void ApplyColors()
        {
            try
            {
                var settings = CoreSettings.Current;
                var modAccent = ParseColor(CoreMods.AccentColorHex, Color.FromRgb(0xFF, 0x69, 0xB4));

                var bgColor = ParseColor(settings.LockCardBackgroundColor, Color.FromRgb(26, 26, 46));
                _cardBorder.Background = new SolidColorBrush(bgColor);

                // The cover is a semi-transparent version of the card background.
                _mainGrid.Background = new SolidColorBrush(Color.FromArgb(230, bgColor.R, bgColor.G, bgColor.B));

                var textColor = ParseColor(settings.LockCardTextColor, modAccent);
                _txtPhrase.Foreground = new SolidColorBrush(textColor);
                _txtTitle.Foreground = new SolidColorBrush(textColor);

                _inputBorder.Background = new SolidColorBrush(
                    ParseColor(settings.LockCardInputBackgroundColor, Color.FromRgb(37, 37, 66)));
                _txtInput.Foreground = new SolidColorBrush(
                    ParseColor(settings.LockCardInputTextColor, Colors.White));

                var accentColor = ParseColor(settings.LockCardAccentColor, modAccent);
                _inputBorder.BorderBrush = new SolidColorBrush(accentColor);
                _progressBar.Background = new SolidColorBrush(accentColor);

                // The card glow. WPF mutated the DropShadowEffect's Color in place; so does this —
                // Color is a settable styled property on Avalonia's effect too.
                if (_cardBorder.Effect is DropShadowEffect glow) glow.Color = accentColor;
            }
            catch (Exception ex)
            {
                Log.Warning("Failed to apply lock card colors: {Error}", ex.Message);
            }
        }

        internal static Color ParseColor(string hex, Color fallback)
        {
            try
            {
                if (string.IsNullOrEmpty(hex)) return fallback;
                if (!hex.StartsWith("#")) hex = "#" + hex;
                return Color.Parse(hex);
            }
            catch
            {
                return fallback;
            }
        }

        // ── Feedback animations ────────────────────────────────────────────────

        /// <summary>
        /// WPF began a DoubleAnimation with AutoReverse on a ScaleTransform. Avalonia has no
        /// AutoReverse on a code-run Animation, so the return leg is an explicit keyframe.
        /// </summary>
        private void PulseCard()
        {
            var transform = new ScaleTransform(1, 1);
            _cardBorder.RenderTransformOrigin = RelativePoint.Center;
            _cardBorder.RenderTransform = transform;

            var anim = new Animation
            {
                Duration = TimeSpan.FromMilliseconds(300),
                Children =
                {
                    Frame(0.0, ScaleTransform.ScaleXProperty, 1.0, ScaleTransform.ScaleYProperty, 1.0),
                    Frame(0.5, ScaleTransform.ScaleXProperty, 1.05, ScaleTransform.ScaleYProperty, 1.05),
                    Frame(1.0, ScaleTransform.ScaleXProperty, 1.0, ScaleTransform.ScaleYProperty, 1.0),
                },
            };
            _ = anim.RunAsync(_cardBorder);   // TransformAnimator wants the Visual, not the transform
        }

        /// <summary>
        /// WPF: -10 → 10 over 50ms, AutoReverse, RepeatBehavior(3). Same shape here as three
        /// iterations of a 100ms -10 → 10 → -10 cycle, with the transform cleared afterwards.
        /// </summary>
        private void ShakeCard()
        {
            ShakeCount++;
            var transform = new TranslateTransform();
            _cardBorder.RenderTransform = transform;

            var anim = new Animation
            {
                Duration = TimeSpan.FromMilliseconds(100),
                IterationCount = new IterationCount(3),
                Easing = new LinearEasing(),
                Children =
                {
                    Frame(0.0, TranslateTransform.XProperty, -10.0),
                    Frame(0.5, TranslateTransform.XProperty, 10.0),
                    Frame(1.0, TranslateTransform.XProperty, -10.0),
                },
            };
            _ = anim.RunAsync(_cardBorder).ContinueWith(_ =>
                Dispatcher.UIThread.Post(() =>
                {
                    // A pulse that started meanwhile owns the transform now; leave it running.
                    if (_cardBorder.RenderTransform == transform) _cardBorder.RenderTransform = null;
                }));
        }

        private static KeyFrame Frame(double cue, AvaloniaProperty p, object v) => new()
        {
            Cue = new Cue(cue),
            Setters = { new Setter(p, v) },
        };

        private static KeyFrame Frame(double cue, AvaloniaProperty p1, object v1, AvaloniaProperty p2, object v2) => new()
        {
            Cue = new Cue(cue),
            Setters = { new Setter(p1, v1), new Setter(p2, v2) },
        };

        // ── Voice solve (speak the phrase) ─────────────────────────────────────
        //
        // WPF :956-1089, on the Core SpeechEngine, with WPF's mic hand-off: an armed wake/PTT loop
        // (MainShellWindow.VoiceCommands.cs) is stood down for the card's life and re-armed after.

        private static SpeechEngine? Speech => Platform.PulseMicSource.Speech;
        private bool _evictedVoiceInput;

        private void StartVoiceSolve()
        {
            if (_voiceListening || !_voiceMode) return;
            _voiceListening = true;
            if (MainShellWindow.Current is { UserDrivenVoiceArmed: true } shell)
            {
                shell.StopVoiceInput();
                _evictedVoiceInput = true;
                Serilog.Log.Information("LockCardWindow: claimed mic from the wake/PTT loop for voice solve");
            }
            _voiceCts = new System.Threading.CancellationTokenSource();
            if (Speech is { } sp)
            {
                sp.LevelChanged += OnVoiceLevel;
                sp.PartialTranscript += OnVoicePartial;
            }
            _ = RunVoiceSolveLoopAsync(_voiceCts.Token);
        }

        private void StopVoiceSolve()
        {
            if (!_voiceListening) return;
            _voiceListening = false;
            if (Speech is { } sp)
            {
                sp.LevelChanged -= OnVoiceLevel;
                sp.PartialTranscript -= OnVoicePartial;
            }
            // Cut any in-flight recognize so the mic closes on close / panic / privacy pill.
            try { _voiceCts?.Cancel(); } catch { }
            try { if (Speech?.IsListening == true) Speech.StopListening(); } catch { }
            try { _voiceCts?.Dispose(); } catch { }
            _voiceCts = null;
            if (_evictedVoiceInput)
            {
                _evictedVoiceInput = false;
                MainShellWindow.Current?.RefreshVoiceInputModes();
            }
        }

        // ccp-bugs #1852: the highest level the engine raised during the current listen (capture thread writes).
        private readonly object _listenPeakLock = new();
        private double _listenPeak;

        private double TakeListenPeak()
        {
            lock (_listenPeakLock) { var peak = _listenPeak; _listenPeak = 0; return peak; }
        }

        private async Task RunVoiceSolveLoopAsync(System.Threading.CancellationToken ct)
        {
            int consecutiveUnavailable = 0;
            var silentMic = new SilentMicCounter();
            var misses = new PhraseMissCounter();   // per card: a new card starts at zero
            try
            {
                // WPF :1060-1064: a wake/PTT loop just stood down still holds its capture for a beat (StopWakeLoop
                // only cancels it), so give it up to 24 x 25 ms to release the mic before the first listen. This head's
                // wake loop listens on the speech engine or the wake spotter, so both are waited on
                // (MainShellWindow.VoiceCommands.cs:289 waits the same pair).
                if (_evictedVoiceInput)
                    await WaitForMicReleaseAsync(
                        () => Speech?.IsListening == true || Platform.PulseMicSource.Wake?.IsListening == true,
                        d => Task.Delay(d, ct), ct);

                while (!_isCompleted && _voiceMode && !ct.IsCancellationRequested)
                {
                    if (Speech?.IsAvailable != true)
                    {
                        // Engine/mic vanished mid-session — degrade to typing so we never trap.
                        if (++consecutiveUnavailable > 6) { FallBackToTextMidSession(); break; }
                        await Task.Delay(500, ct);
                        continue;
                    }

                    PhraseResult res;
                    TakeListenPeak();   // levels from before this listen do not count toward it
                    try
                    {
                        res = await Speech.RecognizePhraseAsync(
                            _phrase, new RecognizeOptions { Timeout = TimeSpan.FromSeconds(10) }, ct);
                    }
                    catch (OperationCanceledException) { break; }
                    catch { res = PhraseResult.NotAvailable; }

                    if (_isCompleted || !_voiceMode || ct.IsCancellationRequested) break;

                    if (res.Unavailable)
                    {
                        // Mic held by another session: never trap the user on a card unsolvable by voice.
                        if (++consecutiveUnavailable > 6) { FallBackToTextMidSession(); break; }
                        await Task.Delay(350, ct);
                        continue;
                    }
                    consecutiveUnavailable = 0;
                    SetVoiceLevel(0);
                    var louder = !res.Matched && !res.LoudEnough && res.Score >= 0.45;
                    if (silentMic.Note(res.TimedOut, res.Transcript, res.Matched, louder, TakeListenPeak()))
                    {
                        // A dead microphone (digital silence, three listens in a row): never trap the user.
                        FallBackToTextMidSession("the microphone delivered only silence");
                        break;
                    }
                    if (misses.Note(res.TimedOut, res.Transcript, res.Matched, louder))
                    {
                        // The speech model missed the phrase too often in a row: typing, the same notice. The card is
                        // still solved only by the phrase, now typed.
                        FallBackToTextMidSession($"the speech model missed the phrase {PhraseMissCounter.MissesToFallBack} times in a row");
                        break;
                    }

                    if (res.Matched)
                    {
                        SetVoiceState(IconKind.Checkmark, "Yes~", VoiceGreen);
                        RegisterSuccessfulRepeat();
                        if (_isCompleted) break;
                        await Task.Delay(700, ct);
                        SetVoiceState(IconKind.Mic, "Listening…", VoicePink);
                    }
                    else if (!res.LoudEnough && res.Score >= 0.45)
                    {
                        SetVoiceHeard(res.Transcript);
                        SetVoiceState(IconKind.Speaker2, "Louder…", VoiceAmber);
                        await Task.Delay(800, ct);
                        SetVoiceState(IconKind.Mic, "Listening…", VoicePink);
                    }
                    else if (res.TimedOut && string.IsNullOrWhiteSpace(res.Transcript))
                    {
                        // Pure silence — keep listening without nagging.
                    }
                    else
                    {
                        SetVoiceHeard(res.Transcript);
                        SetVoiceState(IconKind.Dismiss, "Again, slower…", VoiceAmber);
                        await Task.Delay(800, ct);
                        SetVoiceState(IconKind.Mic, "Listening…", VoicePink);
                    }
                }
            }
            catch (OperationCanceledException) { /* cancelled on close / panic / privacy pill */ }
            catch (Exception ex) { Log.Warning("LockCardWindow: voice solve loop failed: {Error}", ex.Message); }
            finally { StopVoiceSolve(); }
        }

        internal const int MicReleaseSteps = 24, MicReleaseStepMs = 25;

        /// <summary>WPF :1062-1063: wait while the evicted capture still holds the mic, 25 ms a step, 24 steps at most.
        /// Returns the steps waited.</summary>
        internal static async Task<int> WaitForMicReleaseAsync(Func<bool> micHeld, Func<int, Task> delay,
            System.Threading.CancellationToken ct)
        {
            int i = 0;
            for (; i < MicReleaseSteps && micHeld() && !ct.IsCancellationRequested; i++)
                await delay(MicReleaseStepMs);
            return i;
        }

        // The engine raises these on the capture thread.
        private void OnVoiceLevel(object? sender, double level)
        {
            lock (_listenPeakLock) if (level > _listenPeak) _listenPeak = level;
            Dispatcher.UIThread.Post(() => SetVoiceLevel(level));
        }

        private void OnVoicePartial(object? sender, string text) =>
            Dispatcher.UIThread.Post(() => SetVoiceHeard(text));

        private static readonly Color VoicePink = Color.FromRgb(0xFF, 0x69, 0xB4);
        private static readonly Color VoiceGreen = Color.FromRgb(0x00, 0xE6, 0x76);
        private static readonly Color VoiceAmber = Color.FromRgb(0xF0, 0xB4, 0x29);

        private void SetVoiceLevel(double level)
        {
            if (_voiceLevelFill.RenderTransform is ScaleTransform st)
                st.ScaleX = Math.Min(1.0, Math.Max(0.0, level / 0.2)); // RMS ~0..0.2 -> full bar
        }

        private void SetVoiceHeard(string text) =>
            _txtVoiceHeard.Text = string.IsNullOrWhiteSpace(text) ? "I heard: …" : $"I heard: {text}";

        /// <summary>The state line: a Fluent icon (WPF's leading emoji) and its text; colour unchanged when null.</summary>
        private void SetVoiceState(IconKind kind, string text, Color? color = null)
        {
            _txtVoiceState.Kind = kind;
            _txtVoiceState.Text = text;
            if (color is { } c) SetVoiceStateColor(c);
        }

        private void SetVoiceStateColor(Color color)
        {
            if (_txtVoiceState.GetValue(TextElement.ForegroundProperty) is SolidColorBrush b) b.Color = color;
            else _txtVoiceState.SetValue(TextElement.ForegroundProperty, new SolidColorBrush(color));
        }

        /// <summary>Drop back to typed solve if speech dies mid-card, so the user is never stuck.</summary>
        private void FallBackToTextMidSession(string why = "speech unavailable mid-card")
        {
            _voiceMode = false;
            StopVoiceSolve();
            _voicePanel.IsVisible = false;
            _inputBorder.IsVisible = true;
            SetLocalized(_txtTitle, "label_type_to_unlock_2");
            // Mirrors keep "synced from primary" and must not grab focus (WPF #618).
            ApplyInputAffordance();
            if (_isPrimary) FocusInput();
            Log.Information("LockCardWindow: fell back to typed solve ({Why})", why);
        }

        // ── Lifecycle / the multi-window surface the services call ─────────────

        /// <summary>
        /// The card's own deliberate exits (Esc, the completion timer). <c>_isCompleted</c> is set
        /// first for the same reason WPF's <c>DismissToPool</c> sets it: <see cref="OnClosing"/>
        /// cancels an unsolved strict close, and an Esc that <see cref="EscClosesCard"/> allowed
        /// must not then be refused by that guard.
        /// </summary>
        private void CloseAllWindows()
        {
            var windows = Fanout();
            _allWindows.Clear();
            ClearRemoteSnapshot();
            foreach (var window in windows)
            {
                // Set FIRST on every window: OnClosing cancels an unsolved strict close, so a
                // strict mirror would otherwise refuse and leave an orphaned fullscreen cover.
                window._isCompleted = true;
                try { window.Close(); } catch { }
            }
        }

        private void FadeOutThenDismiss()
        {
            var windows = Fanout();
            var duration = TimeSpan.FromSeconds(GentleVisuals.FadeSeconds);
            foreach (var window in windows)
            {
                window._fadingOut = true;
                window.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = duration } };
                window.Opacity = 0;
            }
            DispatcherTimer.RunOnce(() =>
            {
                // A closed or replaced card must never dismiss its successor.
                foreach (var window in windows)
                    if (window._fadingOut && window.IsVisible)
                    {
                        window._isCompleted = true;
                        try { window.Close(); } catch { }
                    }
            }, duration);
        }

        private void ShowWithGentle()
        {
            if (GentleVisuals.On) Opacity = 0;
            // WPF LockCardWindow.xaml.cs:1750-1751: a wedge inside the fullscreen Show names this card in the hang report.
            using (Platform.VideoDiag.UiScope("LockCardWindow.Show(fullscreen layered)"))
            using (Platform.HangContext.Scope("lockCard.show"))
                Show();
            if (!GentleVisuals.On) return;
            var duration = TimeSpan.FromMilliseconds(GentleVisuals.RiseMs(GentleVisuals.FadeMs(0)));
            Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = duration } };
            Opacity = 1;
        }

        /// <summary>
        /// Put a lock card up: one cover on the primary, plus one per further monitor when
        /// <c>DualMonitorEnabled</c> is on, with the primary owning the keyboard and the rest
        /// mirroring it. This does NOT need a service — the WPF version's blocker was Win32, not
        /// LockCardService, and the caller that matters is already on this head:
        /// BubbleCountResultWindow's mercy card shows one here and polls <see cref="IsAnyOpen"/>.
        ///
        /// <para>What the WPF original did that is deliberately NOT reproduced:</para>
        ///  - the keep-alive pool of realized layered windows and its #494 render-thread deadlock
        ///    workaround, both WPF-specific;
        ///  - the <c>WM_DPICHANGED</c> swallow-hook, Windows-only and simply dropped.
        ///
        /// <para>The deferred show across a display change IS reproduced (WPF :1663-1677): while
        /// <see cref="DisplayChangeCoordinator.SpawnsSuppressed"/> holds (Screens.Changed, a DPI change,
        /// WM_DPICHANGED), the show waits 900 ms and retries, at most 6 times, so the card always appears.</para>
        ///
        /// <para>The dead-man's switch IS reproduced (<see cref="Platform.LockCardDeadManSwitch"/>):
        /// every card registers in <see cref="Build"/>, a background thread drops every cover off the
        /// UI thread after 10 s without an answer and ends the process at 40 s, and ghosting is
        /// switched off once before the first card, as WPF does.</para>
        ///
        /// <para>Placement: each card is un-maximized and given its screen's pixel rect before it
        /// is shown, so the WM maps it there. A move after mapping is the WM's call (KWin clamped
        /// it, leaving the bottom of a screen usable); WPF could insist with <c>SetWindowPos</c>.</para>
        /// </summary>
        public static void ShowOnAllMonitors(string phrase, int repeats, bool strictMode, bool isTest = false, bool voiceMode = false)
        {
            // WPF :1663-1677: a display topology / DPI change is mid-flight. Defer briefly rather than drop (a
            // lock card is a required interaction), with the retries bounded so the card always appears.
            if (DisplayChangeCoordinator.SpawnsSuppressed && _deferAttempts < DeferMaxAttempts)
            {
                _deferAttempts++;
                _deferTimer?.Dispose();
                IDisposable? timer = null;
                timer = DispatcherTimer.RunOnce(() =>
                {
                    if (!ReferenceEquals(_deferTimer, timer)) return;   // cancelled by a stop or a newer defer
                    _deferTimer = null;
                    ShowOnAllMonitors(phrase, repeats, strictMode, isTest, voiceMode);
                }, TimeSpan.FromMilliseconds(DeferIntervalMs));
                _deferTimer = timer;
                Log.Debug("LockCardWindow: display change in progress - deferring card (attempt {N})", _deferAttempts);
                return;
            }
            CancelDeferredShow();

            // A card is already up (a stray overlap: the interaction queue normally keeps cards apart).
            // WPF :1683-1694 takes every visible card down (DismissToPool) and shows the new one in the
            // same queue slot, a card still fading out included. Stricter here: an unsolved strict card
            // is never swapped for a card that is not strict, so a stray show can never hand out an
            // easier exit; that new card is dropped instead.
            if (_allWindows.Count > 0)
            {
                if (!strictMode && _allWindows.Any(w => w._strictMode && !w._isCompleted && !w._fadingOut))
                {
                    Log.Warning("LockCard: a strict card is on screen; a non-strict card never replaces it. Dropped.");
                    return;
                }
                ReplaceAll();
            }

            // #763 (WPF LockCardService.cs:157): a visible pop quiz blocks the card. It waits in the
            // shared interaction queue and shows once the quiz has closed.
            if (PopQuizWindow.IsAnyOpen())
            {
                Log.Warning("LockCard: a pop quiz is on screen. Deferring this card to the interaction queue.");
                Queue.Defer(InteractionQueueCoordinator.InteractionType.LockCard,
                    () => ShowOnAllMonitors(phrase, repeats, strictMode, isTest, voiceMode));
                return;
            }

            // WPF :1707-1710: a hung fullscreen topmost cover must never be replaced by a DWM ghost the
            // dead-man's switch cannot reach.
            Platform.LockCardDeadManSwitch.DisableGhostingOnce();

            try
            {
                // Every card gets its screen's geometry BEFORE Show, so it maps there. Moving a
                // mapped window across monitors is the WM's call, and KWin clamped it.
                // Avalonia has no screen list without a TopLevel, so the set is drawn off the
                // primary once it is constructed (Screens exist before Show).
                var primary = Build(phrase, repeats, strictMode, voiceMode, isTest, isPrimary: true);
                var all = Features.ScreenList.Enumerate(primary);
                var primaryScreen = all.FirstOrDefault(s => s.IsPrimary) ?? all.FirstOrDefault();
                primary.CoverScreen(primaryScreen);   // the keyboard card sits on the primary (WPF :1705-1717)
                primary.ShowWithGentle();

                // Lock cards always cover every monitor, as WPF does (:1705-1717).
                foreach (var screen in all.Where(s => s != primaryScreen))
                {
                    var mirror = Build(phrase, repeats, strictMode, voiceMode, isTest, isPrimary: false);
                    mirror.CoverScreen(screen);
                    mirror.ShowWithGentle();
                }

                // Last, so the card that can be typed into owns the foreground.
                primary.TakeKeyboard();
                // A refused activation leaves the card on top but never active, so Deactivated never reclaims it.
                Platform.KeyboardReclaim.Start(primary, () => !primary._isCompleted && !primary._fadingOut,
                    primary.FocusInput, "Lock Card");
                Log.Information("Lock Card shown on {Count} window(s) - {Repeats} repeat(s), strict={Strict}, test={Test}",
                    _allWindows.Count, repeats, strictMode, isTest);
            }
            catch (Exception ex)
            {
                Log.Warning("LockCardWindow.ShowOnAllMonitors failed: {Error}", ex.Message);
                ForceCloseAll();
            }
        }

        private void TakeKeyboard()
        {
            Platform.ForegroundGrab.Take(Platform.ForegroundGrab.Handle(this));
            Activate();
            FocusInput();
            Platform.ForegroundGrab.RecheckSoon(this, () => _isPrimary && !_isCompleted && !_fadingOut && IsVisible,
                FocusInput, "LockCardWindow");
        }

        /// <summary>
        /// One configured, registered, not-yet-shown card. Registration happens HERE rather than in
        /// the constructor so the design constructor (and --render-all) never join the visible set,
        /// and before <c>Show()</c> so <see cref="IsAnyOpen"/> is already true for a caller that
        /// polls it the moment <see cref="ShowOnAllMonitors"/> returns.
        /// </summary>
        private static LockCardWindow Build(string phrase, int repeats, bool strictMode, bool voiceMode, bool isTest, bool isPrimary)
        {
            var window = new LockCardWindow { _isPrimary = isPrimary, _isTest = isTest };
            window.Configure(phrase, repeats, strictMode, voiceMode);
            _allWindows.Add(window);
            // Armed before Show, on every card (primary and each mirror): the native window exists from the
            // constructor, so the Show that could wedge is already covered (WPF BeginWatchdogShow, #984).
            Platform.LockCardDeadManSwitch.Cards.Register(window, window.TryGetPlatformHandle());
            if (isPrimary) window.PublishRemoteSnapshot(0);
            return window;
        }

        /// <summary>Whether a lock card is on screen. BubbleCountResultWindow's mercy flow polls
        /// this every 500 ms to learn when the card has been solved. A show deferred on a display change
        /// counts too (WPF :155), so a poller never concludes the card closed before it opened.</summary>
        public static bool IsAnyOpen() => _allWindows.Count > 0 || _deferTimer != null;

        // WPF :64-66: holds a show while a display change settles; ~5.4 s ceiling, a required card always appears.
        private static IDisposable? _deferTimer;
        private static int _deferAttempts;
        internal const int DeferMaxAttempts = 6;
        internal const int DeferIntervalMs = 900;
        internal static bool HasDeferredShow => _deferTimer != null;

        /// <summary>WPF DismissAll / EmergencyRecoveryCleanup (:1259-1261, :1509-1511): a pending deferred show
        /// is cancelled, so a card can never pop up after "stop everything". True when one was pending.</summary>
        private static bool CancelDeferredShow()
        {
            var pending = _deferTimer;
            _deferTimer = null;
            _deferAttempts = 0;
            pending?.Dispose();
            return pending != null;
        }
        /// <summary>Every open card, mirrors included: the z-order reconciler raises them back over a forced pass.</summary>
        internal static IReadOnlyList<LockCardWindow> OpenCards => _allWindows;

        /// <summary>WPF sizes each card to its screen's full bounds (:380-396). Maximized alone is
        /// not enough: KWin will not maximize a CanResize=False window, which left the live card a
        /// 300x200 box clipping the card. So cover the screen explicitly when the WM did not.</summary>
        private void CoverScreen(global::Avalonia.Platform.Screen? screen)
        {
            if (screen is null) return;
            _covered = true;
            CanResize = PlatformCoverCanResize(OperatingSystem.IsLinux());
            WindowState = WindowState.Normal;
            var b = screen.Bounds;
            var scale = screen.Scaling > 0 ? screen.Scaling : 1.0;
            if (Position != b.Position || Math.Abs(ClientSize.Width * RenderScaling - b.Width) > 1
                || Math.Abs(ClientSize.Height * RenderScaling - b.Height) > 1)
            {
                Position = b.Position;
                Width = b.Width / scale;
                Height = b.Height / scale;
            }
            // XWayland can map at DesktopScaling 1 even when Screen.Scaling is fractional.
            // Reconcile on map and on DPI changes so the centre of the card stays on this display.
            if (OperatingSystem.IsLinux()) Platform.X11Overlay.TrackPhysicalBounds(this, b);
            // Preview bug 55: a card built on the primary and placed on a monitor with another scale kept the size
            // worked out at the old scale, so it covered only part of that monitor. Once the platform has settled
            // the monitor rect is stamped back at the new scale and the content size is read again.
            _coverPx = b;
            _coverScale = scale;
            if (_coverHooked) return;
            _coverHooked = true;
            if (OperatingSystem.IsWindows())
            {
                Opened += (_, _) => SettleCover();
                ScalingChanged += (_, _) => SettleCover();
            }
            else if (OperatingSystem.IsLinux())
            {
                Opened += (_, _) => SettleLinuxCover();
                ScalingChanged += (_, _) => SettleLinuxCover();
            }
        }

        internal static Action<Window>? RaiseCardWindowForTests { get; set; }

        private static void RaiseCardWindow(Window w)
        {
            if (RaiseCardWindowForTests is { } testRaise) { testRaise(w); return; }
            if (Platform.X11Overlay.BackendOf(w.TryGetPlatformHandle()) != Platform.OverlayBackend.X11) return;
            Platform.X11Overlay.Raise(w);
        }

        internal void RaiseAboveVideos()
        {
            foreach (var card in Fanout())
                if (card.IsVisible) RaiseCardWindow(card);
            if (Views.Controls.Leash.LeashHoldRing.Current is { IsVisible: true, Topmost: true } ring)
                RaiseCardWindow(ring);
            if (EmergencyExitWindow.Current is { IsVisible: true, Topmost: true } exit)
                RaiseCardWindow(exit);
        }

        private void SettleLinuxCover()
        {
            if (Platform.X11Overlay.BackendOf(TryGetPlatformHandle()) != Platform.OverlayBackend.X11) return;
            var run = ++_coverRun;
            var tries = 0;
            DispatcherTimer.Run(() =>
            {
                if (run != _coverRun || !IsVisible || _isCompleted) return false;
                if (TrySettleLinuxCoverStep()) return false;
                return ++tries < 10;
            }, TimeSpan.FromMilliseconds(80));
        }

        internal bool TrySettleLinuxCoverStep()
        {
            if (_coverPx.Width <= 0 || !IsVisible || _isCompleted) return true;
            if (DisplayChangeCoordinator.RenderQuiesced) return false;
            var liveScale = DesktopScaling > 0 ? DesktopScaling : _coverScale;
            bool rootMoved = Platform.X11Overlay.BackendOf(TryGetPlatformHandle()) == Platform.OverlayBackend.X11
                && Platform.X11Overlay.TryGetRootOrigin(this, out var rootOrigin)
                && rootOrigin != _coverPx.Position;
            bool mismatched = WindowState != WindowState.Normal
                || Position != _coverPx.Position
                || CoverIsStale(ClientSize, liveScale, _coverPx.Size)
                || rootMoved;
            if (mismatched)
            {
                WindowState = WindowState.Normal;
                Position = _coverPx.Position;
                Width = _coverPx.Width / liveScale;
                Height = _coverPx.Height / liveScale;
                Platform.X11Overlay.MoveResize(this, _coverPx);
                InvalidateMeasure();
                InvalidateArrange();
                RaiseAboveVideos();
                return false;
            }
            RaiseAboveVideos();
            return true;
        }

        /// <summary>The scale switch lands in steps (the desktop scale first, the render scale a moment later), so the
        /// fit is repeated for two seconds after a show or a scale change instead of trusting one reading.</summary>
        private void SettleCover()
        {
            var run = ++_coverRun;
            var tries = 0;
            DispatcherTimer.Run(() =>
            {
                if (run != _coverRun || !IsVisible || _isCompleted) return false;
                FitCover();
                return ++tries < 20;
            }, TimeSpan.FromMilliseconds(100));
        }

        /// <summary>Puts a shown card back on its monitor rect at that monitor's scale, and once the window has taken
        /// that scale makes the content fill it.</summary>
        private void FitCover()
        {
            if (_coverPx.Width <= 0 || !IsVisible || _isCompleted || DisplayChangeCoordinator.SpawnsSuppressed) return;
            Position = _coverPx.Position;
            Width = _coverPx.Width / _coverScale;
            Height = _coverPx.Height / _coverScale;
            if (Math.Abs(RenderScaling - _coverScale) < 0.01 && CoverIsStale(ClientSize, _coverScale, _coverPx.Size))
                Platform.Win32Overlay.RefreshClientSize(this);
        }

        /// <summary>True when the content size the window holds does not cover its monitor at the given scale.</summary>
        internal static bool CoverIsStale(Size client, double scale, PixelSize monitor) =>
            client.Width * scale < monitor.Width - 1.5 || client.Height * scale < monitor.Height - 1.5;

        private PixelRect _coverPx;
        private bool _coverHooked;
        private double _coverScale = 1.0;
        private int _coverRun;

        /// <summary>A real (not test) card was completed (WPF TotalLockCardsCompleted; the leash task counts these).</summary>
        internal static event Action? Completed;
        internal static event Action<string, int, int>? ReactionCompleted;
        /// <summary>The desk's Fire (a seam: tests record the moment).</summary>
        internal static Action<string, object?> EmiDeskFire = (moment, ctx) => EmiDesk.EmiDeskService.Instance.Fire(moment, ctx);

        /// <summary>The CoreLockCard surface (seeded in App): draw the next phrase and resolve its repeat
        /// count through the three modes exactly as WPF LockCardService.ShowLockCard does.</summary>
        internal static void ShowNext(bool isTest) => ShowNext(isTest, null);

        /// <summary>The CoreLockCard.ShowHandler hop from any thread. A ForceCloseAll between the post and
        /// the show (panic, remote teardown, engine stop) drops the card, as WPF's synchronous show would.</summary>
        internal static void PostNext(bool isTest)
        {
            var gen = CloseGeneration;
            void Request() { if (gen == CloseGeneration) RequestCard(() => ShowNext(isTest)); }
            if (Dispatcher.UIThread.CheckAccess()) Request(); else Dispatcher.UIThread.Post(Request);
        }

        // ── The shared interaction queue (CCP.Core InteractionQueueCoordinator.Shared) ─────────────
        // WPF Services/UI/InteractionQueueService.cs: lock card, pop quiz, mandatory video, web video and
        // Bubble Count wait in ONE first-in-first-out slot. The members below are this head's seat on it.

        private static InteractionQueueCoordinator Queue => InteractionQueueCoordinator.Shared;

        /// <summary>Seeds the shared queue's probe and hooks once (App start; the static constructor too, for tests).</summary>
        internal static void SeedInteractionQueue()
        {
            var q = Queue;
            q.Scheduler = action => Dispatcher.UIThread.Post(action);   // never inline (WPF :215-241 BeginInvoke)
            q.Holds = Holds;
            q.ResetHook = () =>
            {
                CoreEngine.Video?.LibraryBuffer?.CancelPending();
                CoreEngine.BubbleCount?.LibraryBuffer?.CancelPending();
                EndWebVideo();
            };
            // WPF :465-470: a lock card or pop quiz still up after 30 minutes is force-closed.
            q.ForceCleanup = type =>
            {
                if (type == InteractionQueueCoordinator.InteractionType.LockCard) ForceCloseAll();
                else if (type == InteractionQueueCoordinator.InteractionType.PopQuiz) PopQuizWindow.ForceCloseAll();
            };
        }

        /// <summary>What holds the screen, per type (WPF's slot): the card, the quiz, the clip or its verdict screen,
        /// the game, the web-video claim. Plain reads, as the head's busy gate always was: a caller off the UI thread
        /// (a browser takeover's slot check) must never block on it.</summary>
        private static bool Holds(InteractionQueueCoordinator.InteractionType type) => type switch
        {
            InteractionQueueCoordinator.InteractionType.LockCard => IsAnyOpen(),
            InteractionQueueCoordinator.InteractionType.PopQuiz => PopQuizWindow.IsAnyOpen(),
            InteractionQueueCoordinator.InteractionType.Video =>
                CoreEngine.Video?.IsPlaying == true || CoreEngine.Video?.LibraryBuffer?.HasPending == true
                || Overlays.MandatoryVideoOverlay.Instance.Messages.Count != 0,
            InteractionQueueCoordinator.InteractionType.BubbleCount => CoreEngine.BubbleCount?.IsBusy == true,
            InteractionQueueCoordinator.InteractionType.WebVideo => WebVideoClaimed,
            _ => false,
        };

        /// <summary>WPF LockCardService.ShowLockCard (:147-209): a card or quiz on screen defers this card to the queue
        /// once, and the dequeued replay that still finds one open is dropped (#676, #763); any other interaction
        /// holding or waiting for the screen queues it. Otherwise it shows now. True when shown or queued.</summary>
        internal static bool RequestCard(Action show, bool isDeferredReplay = false)
        {
            var open = IsAnyOpen() || PopQuizWindow.IsAnyOpen();
            switch (LockCardScheduler.ResolveBlockedCardAction(open, isDeferredReplay, hasInteractionQueue: true))
            {
                case LockCardScheduler.BlockedCardAction.DropAfterReDefer:
                    Log.Warning("LockCard: deferred card still blocked on replay ({Blocker} is open). Dropping after one re-defer.",
                        IsAnyOpen() ? "a lock card" : "a pop quiz");
                    return false;
                case LockCardScheduler.BlockedCardAction.Defer:
                    Log.Warning("LockCard: {Blocker} is already open. Deferring this lock card to the interaction queue.",
                        IsAnyOpen() ? "a lock card" : "a pop quiz");
                    if (!Queue.Defer(InteractionQueueCoordinator.InteractionType.LockCard, () => RequestCard(show, isDeferredReplay: true)))
                        Queue.RunAdmitted(() => RequestCard(show, isDeferredReplay: true));
                    return true;
            }
            if (Queue.Defer(InteractionQueueCoordinator.InteractionType.LockCard, () => RequestCard(show, isDeferredReplay: true)))
                return true;
            show();
            if (IsAnyOpen()) Queue.Began(InteractionQueueCoordinator.InteractionType.LockCard);
            return IsAnyOpen();
        }

        private static bool _webSession, _webClaim, _webPlaying, _webNavigating, _webTakeover;
        private static long _webDeadline;
        /// <summary>Bumped each time a new web-video claim starts, so a late cleanup can end only the claim it saw.</summary>
        internal static int WebVideoClaimGeneration { get; private set; }
        // WPF BrowserMediaService.cs:158-180, 225-260: the WebVideo slot is independent of protection.
        internal static bool WebVideoClaimed => _webClaim && Environment.TickCount64 < _webDeadline
            && (!_webPlaying || Tabs.SettingsTabView.BrowserMediaRecent);
        // WPF BrowserMediaService.cs:161-162 TryStart(WebVideo, queue: false): the claim is taken only when nothing else
        // holds the screen, a refused one is discarded, never queued.
        internal static void BeginWebVideoTakeover()
        {
            var available = WebVideoClaimed || !OtherInteractionActive;
            _webSession = _webNavigating = _webTakeover = true; _webPlaying = false; _webClaim = available; WebVideoClaimGeneration++;
            _webDeadline = Environment.TickCount64 + 60_000;
        }
        internal static void NoteWebVideo(bool playing)
        {
            if (!playing) { if (_webPlaying) EndWebVideo(); return; }
            if (!_webSession || Environment.TickCount64 >= _webDeadline)
            { _webSession = true; _webTakeover = false; _webClaim = !OtherInteractionActive; WebVideoClaimGeneration++; }
            _webPlaying = true; _webNavigating = false; _webDeadline = Environment.TickCount64 + 20_000;
        }
        internal static void NavigateWebVideo() { if (!_webNavigating) EndWebVideo(); }
        internal static void CompleteWebVideoNavigation(bool success) { _webNavigating = false; if (!success) EndWebVideo(); }
        internal static void CancelWebVideoTakeover() { if (_webTakeover && !_webPlaying) EndWebVideo(); }
        /// <summary>Ends the claim only if no new one started since <paramref name="generation"/> was read.</summary>
        internal static void EndWebVideo(int generation) { if (generation == WebVideoClaimGeneration) EndWebVideo(); }
        /// <summary>WPF BrowserMediaService.cs:370 CompleteIfCurrent(WebVideo): the claim goes and a waiting item starts.</summary>
        internal static void EndWebVideo()
        {
            var had = _webClaim;
            _webSession = _webClaim = _webPlaying = _webNavigating = _webTakeover = false; _webDeadline = 0;
            if (had) Queue.Complete(InteractionQueueCoordinator.InteractionType.WebVideo);
        }

        private static bool OtherInteractionActive => Queue.CurrentInteraction != null;

        /// <summary>WPF InteractionQueue.CurrentInteraction (InteractionType names): what holds the screen, else null.</summary>
        internal static string? CurrentInteraction => Queue.CurrentInteraction?.ToString();

        /// <summary>WPF InteractionQueue.ForceReset: drop every queued request and free the slot (the web video claim).</summary>
        internal static void ForceResetQueue() => Queue.ForceReset();

        /// <summary>Run a request that the slot already admitted (WPF TryStart when not busy): it is never queued.</summary>
        internal static T RunUnqueued<T>(Func<T> run) => Queue.RunUnqueued(run);

        /// <summary>True inside <see cref="RunUnqueued"/>: WPF's ForceReset cleared the slot, so a bubble round does not hold the clip.</summary>
        internal static bool ForcedRun => Queue.ForcedRun;

        /// <summary>WPF InteractionQueue.IsBusy: something holds the screen or waits for it.</summary>
        internal static bool InteractionBusy => Queue.IsBusy;
        internal static bool HasPendingInteraction => Queue.QueuedCount != 0;
        internal static string? FirstPendingInteractionName => Queue.FirstQueued?.ToString();
        internal static string? ActiveInteractionName => CurrentInteraction
            ?? (ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared.HoldsScreen ? "WebVideo" : null);

        /// <summary>The Test Video reset (WPF VideoFeatureControl.xaml.cs:535,552 ForceReset): the queue goes, and so do a
        /// pop quiz and a non-strict card, unless Lockdown holds them.</summary>
        internal static void ForceResetInteractionQueue()
        {
            var lockdown = ConditioningControlPanel.Services.LockdownService.Current?.IsActive == true;
            var strict = _allWindows.Any(w => w._strictMode);
            Queue.ForceReset(keepWatch: lockdown || strict);
            if (lockdown) return;
            PopQuizWindow.ForceCloseAll();
            if (!strict) ForceCloseAll();
        }
        internal static bool DeferQuiz(Action run) => Dispatcher.UIThread.Invoke(() =>
            Queue.Defer(InteractionQueueCoordinator.InteractionType.PopQuiz, run));
        internal static void DropQuiz() => Queue.Remove(InteractionQueueCoordinator.InteractionType.PopQuiz);

        /// <summary>WPF VideoService.TriggerVideo :2302-2304: an open floating run takes the trigger as one more window
        /// before the queue is asked, so a floating join is never queued.</summary>
        internal static bool DeferVideo(Action run) => Dispatcher.UIThread.Invoke(() =>
            CoreEngine.Video?.IsRequestingFloatingJoin != true
            && Queue.Defer(InteractionQueueCoordinator.InteractionType.Video, run));
        internal static bool DeferBubble(Action run) => Dispatcher.UIThread.Invoke(() =>
            Queue.Defer(InteractionQueueCoordinator.InteractionType.BubbleCount, run));

        /// <summary>Starts the oldest waiting request if the screen is free (the queue's poll; tests call it directly).</summary>
        internal static void RetryPendingCard() => Queue.Pump();

        /// <param name="strict">Null: the player's own setting. The leash passes false (never a strict card).</param>
        internal static void ShowNext(bool isTest, bool? strict)
        {
            var phrase = LockCardScheduler.Instance.PickPhrase(LockCardScheduler.EnabledPhrases());
            if (phrase is null) return;   // no enabled phrases: nothing to lock behind
            var s = CoreSettings.Current;
            var repeats = LockCardScheduler.ResolveRepeats(-1, phrase,
                s.LockCardRandomRepeats, s.LockCardRepeatsMin, s.LockCardRepeats,
                s.LockCardTargetLengthEnabled, s.LockCardTargetLength,
                s.LockCardTargetLengthVariance, Random.Shared.NextDouble());
            ShowOnAllMonitors(phrase, repeats, strict ?? s.LockCardStrict, isTest, s.LockCardVoiceMode);
        }

        /// <summary>The card that owns the keyboard, and what it has counted. Tests read these.</summary>
        internal int RequiredRepeats => _requiredRepeats;
        internal static LockCardWindow? Primary => _allWindows.FirstOrDefault(w => w._isPrimary);

        /// <summary>This card is strict (Esc does not close it). Read by tests.</summary>
        internal bool IsStrict => _strictMode;
        internal int TotalErrors => _totalErrors;
        internal int CompletedRepeats => _completedRepeats;
        internal bool IsCompleted => _isCompleted;
        internal string PhraseShown => _txtPhrase.Text ?? "";

        /// <summary>The last card left the screen.</summary>
        public static event Action? AllClosed;

        static LockCardWindow() => SeedInteractionQueue();

        /// <summary>Moves on every ForceCloseAll: a card posted before it is dropped (WPF shows synchronously).</summary>
        internal static int CloseGeneration => System.Threading.Volatile.Read(ref _closeGeneration);
        private static int _closeGeneration;

        /// <summary>Drop every card, solved or not - the panic exit. Strict mode does not survive
        /// this: <c>_isCompleted</c> is set first on each window so OnClosing cannot refuse.</summary>
        public static void ForceCloseAll()
        {
            // Invalidate posted shows before waiting for the UI thread.
            System.Threading.Interlocked.Increment(ref _closeGeneration);
            try
            {
                Dispatcher.UIThread.Invoke(() =>
                {
                    // WPF DismissAll (:1256-1285) leaves the queue alone: every stop path resets it first
                    // (InteractionQueue.ForceReset), and a plain dismiss lets the next waiting item start.
                    // WPF :1259-1261: a show deferred on a display change is cancelled first.
                    var deferred = CancelDeferredShow();
                    var windows = _allWindows.ToList();
                    _allWindows.Clear();
                    ClearRemoteSnapshot();
                    foreach (var window in windows)
                    {
                        window._isCompleted = true;
                        try { window.Close(); } catch { }
                        Platform.LockCardDeadManSwitch.Cards.Unregister(window);   // a never-shown card too
                    }
                    // A cancelled deferred show held the slot too (IsAnyOpen); WPF's count guard left it held.
                    if (windows.Count > 0 || deferred) Queue.Complete(InteractionQueueCoordinator.InteractionType.LockCard);
                }, DispatcherPriority.Send, System.Threading.CancellationToken.None, TimeSpan.FromSeconds(5));
            }
            catch (TimeoutException)
            {
                Log.Warning("Lock card dismissal timed out waiting for the UI thread");
            }
            catch (OperationCanceledException)
            {
                // The dispatcher may cancel pending work during shutdown.
            }
        }

        /// <summary>WPF ShowOnAllMonitors' defensive dismiss (:1683-1694): every card on screen goes so a
        /// newer one can show. Unlike <see cref="ForceCloseAll"/> the queue slot is kept (the successor
        /// reuses it) and nothing announces the set closed.</summary>
        private static void ReplaceAll()
        {
            var windows = _allWindows.ToList();
            _allWindows.Clear();
            ClearRemoteSnapshot();
            foreach (var window in windows)
            {
                window._replaced = true;
                window._isCompleted = true;   // lets a strict card's OnClosing through
                window._fadingOut = false;    // a running fade must not close anything later
                try { window.Close(); } catch { }
                Platform.LockCardDeadManSwitch.Cards.Unregister(window);
            }
        }

        /// <summary>WPF EmergencyRecoveryCleanup (:1499-1558): the UI thread is back after the dead-man's
        /// switch dropped the covers. Those cards are cloaked or unmapped and cannot be shown again, so
        /// every one is closed (strict included) and the interaction slot is released. Runs on the UI
        /// thread, posted at Send priority by the switch.</summary>
        internal static void EmergencyRecoveryCleanup()
        {
            CancelDeferredShow();   // WPF :1509-1511
            var windows = _allWindows.ToList();
            _allWindows.Clear();
            ClearRemoteSnapshot();
            Log.Warning("[WATCHDOG] LockCardWindow: UI thread recovered after emergency drop - closing {N} dropped card(s)",
                windows.Count);
            foreach (var w in windows)
            {
                try
                {
                    w._isCompleted = true;   // let OnClosing through even in strict mode
                    w._voiceMode = false;
                    w.StopVoiceSolve();
                    w._closeTimer?.Stop();
                    w._closeTimer = null;
                    w.Close();
                }
                catch { }
                Platform.LockCardDeadManSwitch.Cards.Unregister(w);
            }
            if (windows.Count > 0) Queue.Complete(InteractionQueueCoordinator.InteractionType.LockCard);
        }

        /// <summary>
        /// The mic privacy pill: drop every voice-mode card to typed solve so the microphone closes
        /// but the lock still has to be solved. Never force-closes: that would escape the lock.
        /// </summary>
        public static void DisableVoiceForAll()
        {
            foreach (var window in _allWindows.ToList())
                Dispatcher.UIThread.Post(() => { if (window._voiceMode) window.FallBackToTextMidSession(); });
        }

        internal bool VoiceMode => _voiceMode;
        internal string VoiceState => _txtVoiceState.Text ?? "";
        internal IconKind? VoiceStateKind => _txtVoiceState.Kind;
    }
}
