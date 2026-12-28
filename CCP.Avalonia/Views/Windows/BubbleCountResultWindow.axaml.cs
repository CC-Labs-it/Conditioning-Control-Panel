using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>
    /// Result window for bubble counting - enter the number, 3 attempts, then mercy card.
    /// Multi-monitor support.
    ///
    /// PORTED from ConditioningControlPanel/Windows/BubbleCountResultWindow.xaml.cs. Deviations:
    ///
    ///  - <b>Win32 is gone.</b> The only P/Invoke here was
    ///    <c>SetWindowLong(GWL_EXSTYLE, WS_EX_TOOLWINDOW)</c> in <c>SourceInitialized</c>, to keep
    ///    the window out of Alt+Tab. That is <c>ShowInTaskbar="False"</c> in the .axaml, so nothing
    ///    is lost and no <c>user32</c> reference reaches this net10.0 head.
    ///  - <b>Screens.</b> <c>System.Windows.Forms.Screen</c> + <c>BubbleCountWindow.GetDpiForScreen</c>
    ///    become <see cref="Screen"/> from <c>Window.Screens</c>. Avalonia's <c>Position</c> and
    ///    <c>Screen.Bounds</c> use physical pixels; Width/Height still use DIPs.
    ///  - <b>Width=400/Height=300 in the ctor are dropped.</b> WPF maximizes on Loaded
    ///    (ConditioningControlPanel/Windows/BubbleCountResultWindow.xaml.cs:85-87). Here the full
    ///    target bounds are set before Show, including on WMs that refuse to maximize fixed windows.
    ///  - <b>The monitor set and the mercy card are real.</b> <c>DualMonitorEnabled</c> is in Core
    ///    and the screens come from <c>ScreenList.Enumerate</c> (the same helper the pink-filter
    ///    control uses); the mercy phrase comes from <c>CoreMods.GetPhrases("BubbleCountMercy")</c>
    ///    and drives <c>LockCardWindow.ShowOnAllMonitors</c> plus the 500 ms
    ///    <c>IsAnyOpen()</c> poll, exactly as WPF.
    ///  - <b>The XP and achievement writes are real</b>, through <see cref="CoreProgression"/>
    ///    (XP banks only with a signed-in account, as on WPF).
    ///    The award is WPF's 250 scaled by the clip's length (BubbleCountScheduler.ScaleXpByDuration). Everything that only touches the view - the 3-attempt loop, the
    ///    too-high/too-low hints, the cross-window input mirroring, the inactivity watchdog - is
    ///    ported verbatim.
    ///  - <c>PreviewTextInput</c> -> a tunnelling <c>TextInputEvent</c> handler; <c>Visibility</c>
    ///    -> <c>IsVisible</c>; <c>SourceInitialized</c>/<c>Loaded</c> -> <c>Opened</c>/<c>Loaded</c>.
    ///  - The feedback and attempt strings stay the hardcoded English of the WPF original: there is
    ///    no loc key with a count placeholder for either, so inventing one would be worse than
    ///    keeping the two heads identical.
    /// </summary>
    public partial class BubbleCountResultWindow : Window
    {
        private readonly int _correctAnswer;
        private readonly bool _strictMode;
        private readonly Action<bool> _onComplete;
        private readonly Screen? _screen;
        private readonly bool _isPrimary;
        private bool _covered;

        private int _attemptsRemaining = 3;
        private bool _isCompleted = false;

        // #633: hard inactivity watchdog (primary only). If an idle user is stranded on the
        // fullscreen/topmost result window (strict mode has no Esc), auto-complete after
        // this timeout. Reset on every keystroke/text change so an active typist is never cut off.
        private DispatcherTimer? _watchdogTimer;
        private DispatcherTimer? _completeDelayTimer;
        private DispatcherTimer? _lockCardPollTimer;
        private static readonly TimeSpan WatchdogTimeout = TimeSpan.FromSeconds(120);

        // Multi-monitor support
        private static List<BubbleCountResultWindow> _allWindows = new();
        internal static IReadOnlyList<BubbleCountResultWindow> OpenWindows => _allWindows;
        internal int CorrectAnswer => _correctAnswer;
        private static string _sharedInput = "";

        private readonly TextBox _txtAnswer;
        private readonly TextBlock _txtAttempts, _txtStrict, _txtEscHint;
        private readonly IconLabel _txtFeedback;
        private readonly IconGlyph _feedbackMirror;
        private readonly Button _btnSubmit;

        /// <summary>Render/design constructor: sample data so --render-view can draw the window.</summary>
        internal BubbleCountResultWindow() : this(42, false, _ => { }) { }

        public BubbleCountResultWindow(int correctAnswer, bool strictMode, Action<bool> onComplete,
            Screen? screen = null, bool isPrimary = true)
        {
            AvaloniaXamlLoader.Load(this);

            _txtAnswer = this.FindControl<TextBox>("TxtAnswer")!;
            _txtAttempts = this.FindControl<TextBlock>("TxtAttempts")!;
            _txtFeedback = this.FindControl<IconLabel>("TxtFeedback")!;
            _feedbackMirror = this.FindControl<IconGlyph>("FeedbackMirror")!;
            _txtStrict = this.FindControl<TextBlock>("TxtStrict")!;
            _txtEscHint = this.FindControl<TextBlock>("TxtEscHint")!;
            _btnSubmit = this.FindControl<Button>("BtnSubmit")!;

            _correctAnswer = correctAnswer;
            _strictMode = strictMode;
            _onComplete = onComplete;
            _screen = screen;
            _isPrimary = isPrimary;

            // Setup UI
            UpdateAttemptsDisplay();

            if (_strictMode)
            {
                _txtStrict.IsVisible = true;
                _txtEscHint.IsVisible = false;
            }
            // Escape does not skip during Lockdown (BubbleCountScheduler.RoundKey), so nothing offers it.
            if (Services.LockdownService.Current?.IsActive == true) _txtEscHint.IsVisible = false;

            // Non-primary windows are read-only
            if (!_isPrimary)
            {
                _txtAnswer.IsReadOnly = true;
                _txtAnswer.Focusable = false;
                _btnSubmit.IsEnabled = false;
            }

            // Register window
            _allWindows.Add(this);

            // Screens exist once the TopLevel is constructed, before Show. Only direct callers
            // or a backend without early topology need this fallback; never re-place a mapped cover.
            Opened += (_, _) =>
            {
                if (!_covered) PositionOnScreen(_screen ?? Screens.ScreenFromWindow(this) ?? Screens.Primary);
            };

            // Focus input on primary
            Loaded += (_, _) =>
            {
                if (_isPrimary)
                {
                    _txtAnswer.Focus();
                    StartWatchdog();
                }
            };

            // Key handlers
            _btnSubmit.Click += (_, _) => BtnSubmit_Click();
            KeyDown += OnKeyDown;
            // P51: the panic key wins over the focused answer box and Submit (panic bound to Enter would
            // otherwise submit the answer first). Tunnel, and only for the panic key.
            AddHandler(KeyDownEvent, (object? _, KeyEventArgs e) =>
            {
                var s = CoreSettings.Current;
                if (!s.PanicKeyEnabled || !Platform.HotkeyNames.Matches(e.Key, s.PanicKey)) return;
                OnKeyDown(this, e);
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
            _txtAnswer.KeyDown += OnInputKeyDown;
            _txtAnswer.TextChanged += OnTextChanged;

            // Only allow numbers. WPF's PreviewTextInput is a tunnelling TextInput here; handling
            // it in the bubble phase would be too late, the character is already in the box.
            _txtAnswer.AddHandler(TextInputEvent, (object? _, TextInputEventArgs e) =>
            {
                e.Handled = string.IsNullOrEmpty(e.Text) || !char.IsDigit(e.Text, 0);
            }, RoutingStrategies.Tunnel);
        }

        /// <summary>
        /// Show result window on all monitors.
        ///
        /// <para>Avalonia has no screen list without a TopLevel, so the primary window is built
        /// first and its <c>Screens</c> is what the set is drawn from - the reverse of WPF's
        /// secondaries-first order, which nothing depends on. If topology is unavailable before
        /// mapping, retry once after Show. A still-empty enumeration is the single-screen path rather than WPF's
        /// <c>onComplete(false)</c>: on this head empty means "no topology reported", not "no
        /// display".</para>
        /// </summary>
        /// <summary>Remote Control v2 preview: the count being asked for and the last answer typed.</summary>
        internal static int? LastCorrectAnswer { get; private set; }
        internal static int? LastAnswer { get; private set; }
        internal static void ClearLastAnswers() => (LastCorrectAnswer, LastAnswer) = (null, null);

        /// <summary>WPF BubbleCountResultWindow.xaml.cs:334: with no mod mercy phrases the card says the vocab's collective
        /// name ("SWEETIES PAY ATTENTION" on vanilla), never a fixed gendered phrase.</summary>
        internal static string MercyFallbackPhrase() =>
            $"{ConditioningControlPanel.Localization.VocabTokens.Collective.ToUpperInvariant()} PAY ATTENTION";

        public static void ShowOnAllMonitors(int correctAnswer, bool strictMode, Action<bool> onComplete)
        {
            LastCorrectAnswer = correctAnswer;
            LastAnswer = null;
            _allWindows.Clear();
            _sharedInput = "";

            var primaryWindow = new BubbleCountResultWindow(correctAnswer, strictMode, onComplete, null, true);
            // WPF selects the typist screen before Show (BubbleCountResultWindow.xaml.cs:121-146).
            // KWin can clamp moves after mapping, so every window must already cover its target.
            var all = Features.ScreenList.Enumerate(primaryWindow);
            var primary = all.FirstOrDefault(s => s.IsPrimary) ?? all.FirstOrDefault();
            primaryWindow.PositionOnScreen(primary);
            primaryWindow.Show();

            if (all.Count == 0)
            {
                // Some backends expose topology only after mapping. WPF mirrors the complete set
                // (ConditioningControlPanel/Windows/BubbleCountResultWindow.xaml.cs:121-145).
                all = Features.ScreenList.Enumerate(primaryWindow);
                primary = all.FirstOrDefault(s => s.IsPrimary) ?? all.FirstOrDefault();
                if (primary is not null)
                {
                    // Unmap before correcting the provisional typist; never move it while mapped.
                    primaryWindow.Hide();
                    primaryWindow.PositionOnScreen(primary);
                    primaryWindow.Show();
                }
            }

            if (CoreSettings.Current.DualMonitorEnabled)
            {
                foreach (var screen in all.Where(s => s != primary))
                {
                    // The primary card can already be answered: a second screen that fails must not take it away.
                    try
                    {
                        var window = new BubbleCountResultWindow(correctAnswer, strictMode, onComplete, screen, false);
                        window.PositionOnScreen(screen);
                        window.Show();
                    }
                    catch (Exception ex) { Serilog.Log.Warning(ex, "Bubble count: no answer card on a second screen"); }
                }
            }

            primaryWindow.TakeKeyboard();
            Platform.KeyboardReclaim.Start(primaryWindow, () => !primaryWindow._isCompleted,
                () => primaryWindow._txtAnswer.Focus(), "Bubble count answer");
        }

        private void TakeKeyboard()
        {
            Platform.ForegroundGrab.Take(Platform.ForegroundGrab.Handle(this));
            Activate();
            _txtAnswer.Focus();
            Platform.ForegroundGrab.RecheckSoon(this, () => _isPrimary && !_isCompleted && IsVisible,
                () => _txtAnswer.Focus(), "BubbleCountResultWindow");
        }

        private void PositionOnScreen(Screen? target)
        {
            if (target is null) return;
            _covered = true;
            // WPF positions before Show (:48-54), then maximizes (:85-87). Explicit full bounds
            // also cover CanResize=False windows on WMs which refuse to maximize them (#3701).
            var bounds = target.Bounds;
            WindowState = WindowState.Normal;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = bounds.Position;
            Width = bounds.Width / target.Scaling;
            Height = bounds.Height / target.Scaling;
        }

        private void OnTextChanged(object? sender, TextChangedEventArgs e)
        {
            if (!_isPrimary) return;

            // Active typist: keep the inactivity watchdog from firing.
            ResetWatchdog();

            _sharedInput = _txtAnswer.Text ?? "";

            // Sync to all windows
            foreach (var window in _allWindows.Where(w => w != this))
            {
                window._txtAnswer.Text = _sharedInput;
            }
        }

        private void OnInputKeyDown(object? sender, KeyEventArgs e)
        {
            // Any keystroke counts as activity (covers keys that don't change the text,
            // e.g. Enter/backspace on an empty field).
            if (_isPrimary) ResetWatchdog();

            if (e.Key == Key.Enter && _isPrimary)
            {
                CheckAnswer();
                e.Handled = true;
            }
        }

        private void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (_isCompleted) return;
            // Use the same Lockdown and panic key rules as the game window.
            var s = CoreSettings.Current;
            switch (Services.BubbleCountScheduler.RoundKey(_strictMode, e.Key.ToString(), e.KeyModifiers.HasFlag(KeyModifiers.Alt),
                s.PanicKeyEnabled, Platform.HotkeyNames.Canonical(s.PanicKey), s.PanicKeyEnabled && BubbleCountWindow.PanicListenerLive(),
                lockdownActive: Services.LockdownService.Current?.IsActive == true))
            {
                case Services.VideoKeyAction.Dismiss:
                    Serilog.Log.Information("Bubble count: answer card dismissed with a key");
                    e.Handled = true;
                    CompleteAll(false);
                    break;
                case Services.VideoKeyAction.ForceStop:
                    e.Handled = true;
                    if (CoreEngine.BubbleCount is { } game) game.ForceCleanup();
                    else { ForceCloseAll(); BubbleCountWindow.ForceCloseAll(); }
                    break;
                case Services.VideoKeyAction.Swallow: e.Handled = true; break;
            }
        }

        private void BtnSubmit_Click()
        {
            if (_isPrimary) CheckAnswer();
        }

        private void CheckAnswer()
        {
            if (_isCompleted) return;

            if (!int.TryParse((_txtAnswer.Text ?? "").Trim(), out int answer))
            {
                ShowFeedbackOnAll("Please enter a number!", Colors.Orange);
                _txtAnswer.Clear();
                _txtAnswer.Focus();
                return;
            }

            LastAnswer = answer;
            if (answer == _correctAnswer)
            {
                // Correct! XP scaled by video duration.
                var xp = Services.BubbleCountScheduler.ScaleXpByDuration(250, BubbleCountWindow.LastVideoDurationSeconds);
                CoreProgression.AddXP(xp, "BubbleCount");
                ShowFeedbackOnAll($"CORRECT! +{xp} XP", Color.FromRgb(50, 205, 50), IconKind.Sparkle, mirror: true);
                DisableInputOnAll();
                StopWatchdog(); // terminal success: no more input expected

                // Track achievement - correct answer
                CoreProgression.TrackBubbleCountResult(true);

                // Delay then complete
                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    CompleteAll(true);
                };
                _completeDelayTimer = timer;
                timer.Start();
            }
            else
            {
                // Wrong answer
                _attemptsRemaining--;
                UpdateAttemptsOnAll();

                // Track achievement - wrong answer (breaks streak)
                CoreProgression.TrackBubbleCountResult(false);

                if (_attemptsRemaining <= 0)
                {
                    if (_strictMode)
                    {
                        // Strict mode: signal failure - service handles retry/mercy
                        CompleteAll(false);
                    }
                    else
                    {
                        // Non-strict: show mercy lock card
                        ShowMercyCard();
                    }
                }
                else
                {
                    // Give hint
                    string hint = answer < _correctAnswer ? "Too low! Try higher." : "Too high! Try lower.";
                    ShowFeedbackOnAll(hint, Color.FromRgb(255, 107, 107), IconKind.DismissCircle);
                    _txtAnswer.Clear();
                    _txtAnswer.Focus();
                }
            }
        }

        // WPF "🎉 CORRECT! … 🎉" / "❌ hint": the glyph is an icon (fluent-icons 2026-10-10), the 🎉 mirrored.
        private void ShowFeedbackOnAll(string message, Color color, IconKind? icon = null, bool mirror = false)
        {
            foreach (var window in _allWindows)
            {
                window._txtFeedback.Kind = icon;
                window._txtFeedback.Text = message;
                if (icon is { } k) window._feedbackMirror.Kind = k;
                window._feedbackMirror.IsVisible = mirror && icon != null;
                window._feedbackMirror[global::Avalonia.Controls.Documents.TextElement.ForegroundProperty] = new SolidColorBrush(color);
                window._txtFeedback[global::Avalonia.Controls.Documents.TextElement.ForegroundProperty] = new SolidColorBrush(color);
                window._txtFeedback.IsVisible = true;
            }
        }

        private void UpdateAttemptsOnAll()
        {
            foreach (var window in _allWindows)
            {
                window._attemptsRemaining = _attemptsRemaining;
                window.UpdateAttemptsDisplay();
            }
        }

        private void DisableInputOnAll()
        {
            foreach (var window in _allWindows)
            {
                window._btnSubmit.IsEnabled = false;
                window._txtAnswer.IsEnabled = false;
            }
        }

        /// <summary>
        /// ponytail: the count has no loc key with a placeholder, so this stays the WPF original's
        /// hardcoded English. It also writes over the {loc:Str label_attempts_remaining_3} binding
        /// the .axaml puts on TxtAttempts, which Avalonia keeps alive under the local value - a
        /// language change mid-game would snap the label back to "3". Add an
        /// `label_attempts_remaining` format key and use Loc.GetF to fix both at once.
        /// </summary>
        private void UpdateAttemptsDisplay()
        {
            _txtAttempts.Text = $"Attempts remaining: {_attemptsRemaining}";

            // Color based on attempts
            if (_attemptsRemaining == 1)
            {
                _txtAttempts.Foreground = new SolidColorBrush(Color.FromRgb(255, 107, 107));
            }
            else if (_attemptsRemaining == 2)
            {
                _txtAttempts.Foreground = new SolidColorBrush(Color.FromRgb(255, 165, 0));
            }
        }

        private void ShowMercyCard()
        {
            _isCompleted = true;
            StopWatchdog();

            // Hide all result windows
            foreach (var window in _allWindows)
            {
                window._isCompleted = true;
                window.StopWatchdog();
                window.Hide();
            }

            // Mod-aware mercy phrases (no answer included!)
            var mercyPhrases = CoreMods.GetPhrases("BubbleCountMercy")
                ?? new[] { MercyFallbackPhrase() };

            var phrase = mercyPhrases[Random.Shared.Next(mercyPhrases.Length)];

            // Show mercy lock card (no answer in phrase!)
            LockCardWindow.ShowOnAllMonitors(
                phrase,
                2, // Type twice
                _strictMode);

            // After lock card closes, complete
            // Note: LockCardWindow handles its own close, we just complete after a delay
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                // Panic/engine stop force-closed everything while we were polling: bail without
                // firing the completion callback — in strict mode OnGameComplete(false) retries
                // the game, resurrecting a fullscreen bubble count seconds after "stop everything".
                // (Normal mercy flow keeps the hidden result windows in _allWindows until
                // CompleteAll, so an empty list can only mean ForceCloseAll ran.)
                if (_allWindows.Count == 0) return;
                // Check if lock card is still open
                if (LockCardWindow.IsAnyOpen())
                {
                    timer.Start(); // Keep checking
                }
                else
                {
                    CompleteAll(false);
                }
            };
            _lockCardPollTimer = timer;
            timer.Start();
        }

        /// <summary>
        /// Force close all result windows (used by panic button)
        /// </summary>
        public static void ForceCloseAll()
        {
            ClearLastAnswers();
            foreach (var window in _allWindows.ToArray())
            {
                window._isCompleted = true;
                try { window.Close(); } catch { }
            }
            _allWindows.Clear();
        }

        private void CompleteAll(bool success)
        {
            StopWatchdog();
            foreach (var window in _allWindows.ToArray())
            {
                window._isCompleted = true;
                window.StopWatchdog();
                try { window.Close(); } catch { }
            }
            _allWindows.Clear();

            _onComplete?.Invoke(success);
        }

        protected override void OnClosed(EventArgs e)
        {
            StopWatchdog();
            StopPendingTimers();
            _allWindows.Remove(this);

            if (!_isCompleted && _isPrimary)
            {
                Serilog.Log.Information("Bubble count: answer card closed from outside");
                _onComplete?.Invoke(false);
            }
            base.OnClosed(e);
        }

        private void StopPendingTimers()
        {
            _completeDelayTimer?.Stop();
            _completeDelayTimer = null;
            _lockCardPollTimer?.Stop();
            _lockCardPollTimer = null;
        }

        #region Inactivity watchdog (#633)

        /// <summary>
        /// Start the primary window's inactivity watchdog. Fires <see cref="WatchdogTimeout"/>
        /// after the last activity, auto-completing so an idle user is never stranded on the
        /// fullscreen/topmost result window (strict mode offers no Esc).
        /// </summary>
        private void StartWatchdog()
        {
            if (!_isPrimary) return;
            _watchdogTimer?.Stop();
            _watchdogTimer = new DispatcherTimer { Interval = WatchdogTimeout };
            _watchdogTimer.Tick += (_, _) =>
            {
                _watchdogTimer?.Stop();
                if (_isCompleted) return;
                Serilog.Log.Warning("BubbleCountResultWindow: Inactivity watchdog fired after {Seconds}s - auto-completing to prevent lockout",
                    WatchdogTimeout.TotalSeconds);
                CompleteAll(false);
            };
            _watchdogTimer.Start();
        }

        /// <summary>Reset the inactivity countdown on user activity (keystroke / text change).</summary>
        private void ResetWatchdog()
        {
            if (_watchdogTimer == null) return;
            _watchdogTimer.Stop();
            _watchdogTimer.Start();
        }

        private void StopWatchdog()
        {
            _watchdogTimer?.Stop();
            _watchdogTimer = null;
        }

        #endregion
    }
}
