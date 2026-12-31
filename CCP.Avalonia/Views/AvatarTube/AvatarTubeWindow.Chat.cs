using System;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using ConditioningControlPanel.Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel.Services.Companion.Asks;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube
{
    /// <summary>
    /// The chat-send extras the WPF tube runs around an AI reply: the thinking bubble
    /// (Speech.cs StartThinkingAnimation), the double bounce (Speech.cs PlayDoubleBounce) and the ask
    /// card answers under the bubble (AvatarTubeWindow.Asks.cs), all against the Core pieces.
    /// </summary>
    public partial class AvatarTubeWindow
    {
        private bool _isWaitingForAi;   // blocks preset speech and contributes to IsCompanionBusy
        private DispatcherTimer? _thinkingTimer;
        private string _thinkingPhraseBase = string.Empty;
        private int _thinkingTickCount;
        private int _thinkingGeneration;
        private DispatcherTimer? _bounceTimer;
        // Per-window clock/steps: tests advance the same callbacks as the dispatcher timers.
        internal Func<TimeSpan> ChatClock = () => Stopwatch.GetElapsedTime(0);
        internal Action? ThinkingFrame { get; private set; }
        internal Action? BounceFrame { get; private set; }
        private string? _askCardId;
        private string? _askQuestion;
        private Action<AskCard>? _askHook;

        /// <summary>WPF StartThinkingAnimation: phrase + 0-3 dots every 500ms until the reply lands.</summary>
        internal void StartThinkingAnimation()
        {
            CancelTriggerAnimation(); // thinking takes ownership of the bubble too
            StopThinkingAnimation();
            _isWaitingForAi = true;
            _thinkingPhraseBase = ThinkingPhrases.Pick(Random.Shared);
            _thinkingTickCount = 0;
            var generation = ++_thinkingGeneration;

            // The first frame as WPF ShowGiggle(source: AI) draws it: unbadged, silent, no chat-log
            // entry and no auto-dismiss - the reply pre-empts it.
            _speechTimer?.Stop();
            // #4071, WPF Speech.cs:2867: thinking is a ShowGiggle, which tells EMI before the mute gate (:442).
            Windows.EmiDesk.EmiDeskService.Instance.NoteAvatarSpeaking(this);
            if (!Windows.EmiDesk.EmiDeskService.Instance.AvatarMuted)
            {
                if (_isShowingChatHistory)
                {
                    _isShowingChatHistory = false;
                    _chatHistoryView.IsVisible = false;
                    _speechScroller.IsVisible = true;
                }
                SyncAskButtonsFor(_thinkingPhraseBase);
                _aiBadge.IsVisible = false;
                _policyBadge.IsVisible = false;
                // WPF Speech.cs:2876-2883 RenderSpeechBubbleRaw clears the last line's runs, and ShowGiggle's
                // AdjustBubbleSize (:869-899) sets the font and scrolls back to the top.
                ClearSpeechText();
                _txtSpeech.Text = _thinkingPhraseBase;
                _txtSpeech.FontSize = SpeechFontSize(_thinkingPhraseBase);
                _speechScroller.Offset = default;
                ApplySpeechBubblePlacement();
                _speechBubble.IsVisible = true;
                _isGiggling = true;
                // WPF thinking is a ShowGiggle (Speech.cs:2825), so the phrase gets PlayEmotionForLine (:502):
                // talk clips sized to the phrase, then a reaction, on an emote set; poses on a portrait.
                if (IsAvatarVisibleOnScreen && !_isPlayingUninterruptibleClip)
                    PlayEmotionForLine(null, null, _thinkingPhraseBase, null, silent: !MayVoice(false));
            }

            _thinkingTimer = new DispatcherTimer { Interval = ThinkingPhrases.TickInterval };
            ThinkingFrame = () =>
            {
                if (generation != _thinkingGeneration) return;
                if (++_thinkingTickCount > 3)
                {
                    _thinkingPhraseBase = ThinkingPhrases.Pick(Random.Shared);
                    _thinkingTickCount = 0;
                }
                _txtSpeech.Inlines?.Clear();
                _txtSpeech.Text = ThinkingPhrases.Frame(_thinkingPhraseBase, _thinkingTickCount);
            };
            var thinkingFrame = ThinkingFrame;
            _thinkingTimer.Tick += (_, _) => thinkingFrame();
            _thinkingTimer.Start();
        }

        /// <summary>Cancels any in-flight thinking animation. Safe to call repeatedly.</summary>
        internal void StopThinkingAnimation()
        {
            _thinkingGeneration++;
            _thinkingTimer?.Stop();
            _thinkingTimer = null;
            ThinkingFrame = null;
            _isWaitingForAi = false;
        }

        /// <summary>
        /// WPF PlayDoubleBounce: Y 0 → -15 (80ms) → 0 (160) → -8 (220) → 0 (280), linear, then released
        /// so nothing holds the transform. Stepped by hand on AvatarBounceHost (see the axaml note).
        /// </summary>
        internal void PlayDoubleBounce()
        {
            var host = this.FindControl<Grid>("AvatarBounceHost");
            if (host == null) return;
            var translate = new TranslateTransform();
            host.RenderTransform = translate;
            _bounceTimer?.Stop();
            var started = ChatClock();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            BounceFrame = () =>
            {
                var ms = (ChatClock() - started).TotalMilliseconds;
                translate.Y = DoubleBounceY(ms);
                if (ms >= 280) { timer.Stop(); host.RenderTransform = null; BounceFrame = null; }
            };
            var bounceFrame = BounceFrame;
            timer.Tick += (_, _) => bounceFrame();
            _bounceTimer = timer;
            timer.Start();
        }

        internal static double DoubleBounceY(double ms)
        {
            static double Lerp(double a, double b, double t) => a + (b - a) * t;
            return ms switch
            {
                < 0 => 0,
                < 80 => Lerp(0, -15, ms / 80),
                < 160 => Lerp(-15, 0, (ms - 80) / 80),
                < 220 => Lerp(0, -8, (ms - 160) / 60),
                < 280 => Lerp(-8, 0, (ms - 220) / 60),
                _ => 0,
            };
        }

        /// <summary>WPF ShowAskCard (Asks.cs): says the card's question and puts its answers under it. An
        /// unprompted card (the service's 60 s pacing) obeys the idle-voice hold (WPF 7.2.3 0729c3644).</summary>
        internal void ShowAskCard(AskCard card, bool unprompted = false)
        {
            if (_askHook == null)
            {
                _askHook = c => RunOnAvatar(() => { if (c.Id == _askCardId) RenderAskButtons(c); });
                CompanionAskService.Instance.CardChanged += _askHook;
            }
            _askCardId = card.Id;
            _askQuestion = card.Question;
            RenderAskButtons(card);
            GigglePriority(card.Question, playSound: true, aiGenerated: false, unprompted: unprompted);
        }

        /// <summary>OnClosed: the singleton must not keep a closed tube alive (P41).</summary>
        private void UnhookAskCards()
        {
            if (_askHook != null) CompanionAskService.Instance.CardChanged -= _askHook;
            _askHook = null;
        }

        /// <summary>Any other line taking the bubble drops the buttons; the card lives on in the chat log.</summary>
        private void SyncAskButtonsFor(string? text)
        {
            if (_askCardId == null || string.Equals(text, _askQuestion, StringComparison.Ordinal)) return;
            _askCardId = null;
            _askQuestion = null;
            var buttons = this.FindControl<WrapPanel>("AskButtons")!;
            buttons.Children.Clear();
            buttons.IsVisible = false;
        }

        private double _askFontSize = 13;

        /// <summary>In the narrow column beside a wide panel the answers take smaller letters, so their words stay whole.</summary>
        private void SizeAskButtons(double column)
        {
            _askFontSize = column < 130 ? 11 : 13;
            foreach (var chip in this.FindControl<WrapPanel>("AskButtons")!.Children)
                if (chip is Border { Child: IconLabel label }) TextElement.SetFontSize(label, _askFontSize);
        }

        private void RenderAskButtons(AskCard card)
        {
            var buttons = this.FindControl<WrapPanel>("AskButtons")!;
            buttons.Children.Clear();
            bool open = card.IsOpen(DateTime.UtcNow);
            foreach (var choice in card.Choices)
            {
                var (bg, border, fg) = AskTones.Colours(choice.Tone);
                bool chosen = card.ChosenId == choice.Id;
                var label = new IconLabel
                {
                    Text = choice.Label,
                    Kind = chosen ? IconKind.Checkmark : null,
                    Spacing = 4,
                    [TextElement.ForegroundProperty] = Brush.Parse(fg),
                    [TextElement.FontSizeProperty] = _askFontSize,
                    [TextElement.FontWeightProperty] = FontWeight.SemiBold,
                };
                label.Label.TextWrapping = TextWrapping.Wrap;   // beside a wide panel the bubble is narrow; a long answer was cut
                var chip = new Border
                {
                    Name = "AskChoice_" + choice.Id,
                    Background = Brush.Parse(bg),
                    BorderBrush = Brush.Parse(border),
                    BorderThickness = new global::Avalonia.Thickness(1),
                    CornerRadius = new global::Avalonia.CornerRadius(8),
                    Padding = new global::Avalonia.Thickness(9, 6, 9, 6),
                    Margin = new global::Avalonia.Thickness(0, 0, 0, 6),   // the panel spaces them sideways: a narrow bubble needs every pixel
                    Cursor = new Cursor(open ? StandardCursorType.Hand : StandardCursorType.Arrow),
                    Opacity = open || chosen ? 1 : 0.4,
                    VerticalAlignment = VerticalAlignment.Top,
                    Child = label,
                };
                if (card.Kind == AskKind.Watch && choice.Action == AskAction.Watch) ToolTip.SetTip(chip, card.Subject);
                if (open)
                {
                    var (cardId, choiceId) = (card.Id, choice.Id);
                    chip.PointerReleased += (_, e) =>
                    {
                        if (e.InitialPressMouseButton != MouseButton.Left) return;
                        e.Handled = true;
                        CompanionAskService.Instance.Answer(cardId, choiceId);
                    };
                }
                buttons.Children.Add(chip);
            }
            buttons.IsVisible = card.Choices.Count > 0;
        }
    }
}
