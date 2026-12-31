using System;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;

namespace ConditioningControlPanel.Avalonia.Views.Controls
{
    /// <summary>WPF Controls/SparkleWallet.xaml.cs: a balance display with an explicit reward cue.
    /// Balance refreshes never imply a reward. WPF's one-shot DoubleAnimations (wave 620 ms, reward
    /// pulse 280 ms, sparkles 520 ms, badge rise 240 ms) and its 1.6 s gain timer run on two BeatLoops
    /// (P82: FrameClock beat, parked while hidden or minimised, no Effects).</summary>
    public partial class SparkleWallet : UserControl
    {
        internal const double WaveSeconds = .62, GainSeconds = 1.6;
#if DEBUG
        internal static Func<bool> PreviewOn { get; set; } = () => global::ConditioningControlPanel.Services.PrizeCounter.ShopPreviewBackend.Enabled;
#endif
        private static readonly (double At, double V)[] WaveKeys =
            { (0, 0), (.10, -17), (.22, 13), (.34, -13), (.47, 8), (.62, 0) }; // SparkleWallet.xaml.cs:175

        private readonly Polygon[] _sparkles = new Polygon[4];
        private readonly BeatLoop _wave, _reward;
        private int _balance;
        private long _rewardShown;
        private double _riseFrom;
        private bool _animate, _particles, _listening;
        public event EventHandler? VisitRequested;

        /// <summary>WPF SparkleWallet.xaml.cs:31: with a listener the pill opens the Prize Counter instead of the invite card.</summary>
        public event EventHandler? CounterRequested;

        public SparkleWallet()
        {
            InitializeComponent();
            MascotFace.Draw("^_^");
            for (var i = 0; i < _sparkles.Length; i++)
            {
                var sparkle = new Polygon
                {
                    Points = { new(0, -4), new(2.4, 0), new(0, 4), new(-2.4, 0) },
                    Fill = i % 2 == 0 ? Brushes.LightGoldenrodYellow : Brushes.HotPink,
                    Opacity = 0, RenderTransform = new TranslateTransform()
                };
                Canvas.SetLeft(sparkle, 50 + i * 18); Canvas.SetTop(sparkle, 13 + i % 2 * 8);
                SparkleLayer.Children.Add(sparkle); _sparkles[i] = sparkle;
            }
            _wave = new BeatLoop(WaveArm, StepWave);
            _reward = new BeatLoop(this, StepReward);
            PropertyChanged += (_, e) =>
            {
                if (e.Property == IsVisibleProperty && !IsVisible) { ClosePopup(); StopWave(); ClearReward(); }
            };
            // WPF StaysOpen=false (SparkleWallet.xaml:73, :94): the click that closes a card outside it still
            // reaches what it was aimed at (OverlayDismissEventPassThrough in the axaml). A press on the
            // card's own opener only closes it, never reopens it (WPF _dismissedBy*Press, xaml.cs:55-86).
            InvitePopup.Closed += (_, _) => { _inviteJustClosed = true; Dispatcher.UIThread.Post(() => _inviteJustClosed = false, DispatcherPriority.Background); };
            HelpPopup.Closed += (_, _) => { _helpJustClosed = true; Dispatcher.UIThread.Post(() => _helpJustClosed = false, DispatcherPriority.Background); };
            // Set per press and cleared after its release (the Click rides the release). Not cleared on leave as WPF
            // does: closing the card makes Avalonia raise PointerExited on the opener between the press and the Click.
            WalletButton.AddHandler(PointerPressedEvent, (_, _) => _dismissedByWalletPress = InvitePopup.IsOpen || _inviteJustClosed,
                RoutingStrategies.Tunnel, handledEventsToo: true);
            WalletButton.AddHandler(PointerReleasedEvent, (_, _) => _dismissedByWalletPress = false, RoutingStrategies.Bubble, handledEventsToo: true);
            HelpButton.AddHandler(PointerPressedEvent, (_, _) => _dismissedByHelpPress = HelpPopup.IsOpen || _helpJustClosed,
                RoutingStrategies.Tunnel, handledEventsToo: true);
            HelpButton.AddHandler(PointerReleasedEvent, (_, _) => _dismissedByHelpPress = false, RoutingStrategies.Bubble, handledEventsToo: true);
            WalletButton.Click += (_, _) =>
            {
                if (_dismissedByWalletPress) { _dismissedByWalletPress = false; return; }
                if (CounterRequested is { } counter) { ClosePopup(); counter(this, EventArgs.Empty); return; }   // WPF :58
                HelpPopup.IsOpen = false; InvitePopup.IsOpen = !InvitePopup.IsOpen;
            };
            WalletButton.PointerEntered += (_, _) => Wave();
            WalletButton.PointerExited += (_, _) => StopWave();
            WalletButton.GotFocus += (_, _) => Wave();
            WalletButton.LostFocus += (_, _) => StopWave();
            InviteCard.CloseButton.Click += (_, _) => { ClosePopup(); WalletButton.Focus(); };
            InviteCard.VisitButton.Click += (_, _) => Visit();
            InvitePopup.Opened += (_, _) => InviteCard.VisitButton.Focus();
            InviteCard.AddHandler(KeyDownEvent, (_, e) => Escape(e, WalletButton), RoutingStrategies.Tunnel);
            HelpButton.Click += (_, _) =>
            {
                if (_dismissedByHelpPress) { _dismissedByHelpPress = false; return; }
                InvitePopup.IsOpen = false; HelpPopup.IsOpen = !HelpPopup.IsOpen;
            };
            HelpCard.HelpLaterButton.Click += (_, _) => { ClosePopup(); HelpButton.Focus(); };
            HelpCard.HelpVisitButton.Click += (_, _) => Visit();
            HelpPopup.Opened += (_, _) => HelpCard.HelpVisitButton.Focus();
            HelpCard.AddHandler(KeyDownEvent, (_, e) => Escape(e, HelpButton), RoutingStrategies.Tunnel);
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (!_listening) { LocalizationManager.Instance.LanguageChanged += OnLanguageChanged; _listening = true; }
            RefreshText();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (_listening) { LocalizationManager.Instance.LanguageChanged -= OnLanguageChanged; _listening = false; }
            ClosePopup(); StopWave(); ClearReward();
            base.OnDetachedFromVisualTree(e);
        }

        private void OnLanguageChanged(object? sender, EventArgs e) => RefreshText();

        // True for the rest of the input event that light-dismissed a card: the popup closes on the top level's
        // press, before the opener sees it.
        private bool _dismissedByWalletPress, _dismissedByHelpPress, _inviteJustClosed, _helpJustClosed;

        private void Visit() { ClosePopup(); VisitRequested?.Invoke(this, EventArgs.Empty); }

        private void Escape(KeyEventArgs e, Button returnTo)
        {
            if (e.Key != Key.Escape) return;
            ClosePopup(); returnTo.Focus(); e.Handled = true;
        }

        private RotateTransform ArmTurn => (RotateTransform)WaveArm.RenderTransform!;
        private ScaleTransform BalancePulse => (ScaleTransform)BalanceRow.RenderTransform!;
        private TranslateTransform GainShift => (TranslateTransform)GainBadge.RenderTransform!;
        internal double ArmAngle => ArmTurn.Angle;
        internal int Balance => _balance;
        internal bool InviteOpen => InvitePopup.IsOpen;
        internal bool HelpOpen => HelpPopup.IsOpen;
        internal bool RewardShowing => GainBadge.IsVisible;
        internal bool RewardParticles => _particles;
        internal bool Waving => _wave.IsRunning;
        internal string GainLabel => GainText.Text ?? "";

        private int? _held;
        private StarKick? _kick;

        /// <summary>The Sparkles flight (WPF SparkleWallet.xaml.cs:122): show <paramref name="value"/> until
        /// <see cref="ReleaseShown"/>, whatever balance updates arrive meanwhile.</summary>
        internal void HoldShown(int value) { _held = Math.Max(0, value); SetBalance(_balance); }

        internal void ReleaseShown() { _held = null; SetBalance(_balance); }

        /// <summary>The star the flight lands on (WPF :141).</summary>
        internal SparkleStar? Star => SparkleStar.FindStar(this);

        /// <summary>A star landed: the balance kicks, bigger on the last (WPF :155).</summary>
        internal void Kick(bool settle)
        {
            if (!AnimateInteractions) return;
            (_kick ??= new StarKick(BalanceRow, BalancePulse)).Kick(settle, 0.06, 0.14);
        }

        /// <summary>Call for every balance update, including login, restore, spending and rewards.</summary>
        public void SetBalance(int balance)
        {
            _balance = Math.Max(0, balance);
            BalanceText.Text = (_held ?? _balance).ToString("N0", CultureInfo.CurrentCulture);
            // The accessible name always reads the balance, never a number mid-flight (WPF :118).
            AutomationProperties.SetName(WalletButton, Loc.GetF("sparkle_wallet_balance", _balance.ToString("N0", CultureInfo.CurrentCulture)));
        }

        /// <summary>Call only after a real local SP award. Never call from balance/property-change handlers.</summary>
        public void ShowReward(int amount)
        {
            if (amount <= 0 || TopLevel.GetTopLevel(this) is null || !IsEffectivelyVisible) return;
            _rewardShown = Math.Min(int.MaxValue, _rewardShown + amount);
            GainText.Text = Loc.GetF("sparkle_wallet_gain", _rewardShown.ToString("N0", CultureInfo.CurrentCulture));
            GainBadge.IsVisible = true;
            // A real award is feedback: its rise and sparks follow the user's own tier, not the CPU path's floor (fix3 pop 1b).
            _animate = AmbientFxCanvas.Env.AllowTransitions && AmbientFxCanvas.Env.FeedbackTier != PerformanceTier.Performance;
            _particles = _animate && AmbientFxCanvas.Env.AllowFeedbackParticles;
            _riseFrom = _animate ? (AmbientFxCanvas.Env.Level == MotionLevel.Reduced ? 3 : 8) : 0;
            _reward.Stop(); // restart: the 1.6 s window and the cue begin again (WPF _gainTimer.Stop/Start)
            _reward.Start();
        }

        /// <summary>Static strings bind with {loc:Str}; this covers the formatted ones.</summary>
        public void RefreshText()
        {
            var hint = Loc.Get("sparkle_help_tooltip");
            var walletTip = hint;
#if DEBUG
            // WPF SparkleWallet.xaml.cs:196-198: mark the pretend preview wallet on hover (DEBUG chrome only).
            if (PreviewOn()) walletTip = "Preview wallet. " + hint;
#endif
            ToolTip.SetTip(WalletButton, walletTip);
            ToolTip.SetTip(HelpButton, hint);
            AutomationProperties.SetName(HelpButton, Loc.Get("sparkle_help_title"));
            WalletLabel.Text = Loc.Get("sparkle_wallet_label");
            SetBalance(_balance);
            if (_rewardShown > 0) GainText.Text = Loc.GetF("sparkle_wallet_gain", _rewardShown.ToString("N0", CultureInfo.CurrentCulture));
        }

        public void ClosePopup() { InvitePopup.IsOpen = false; HelpPopup.IsOpen = false; }

        private static bool AnimateInteractions =>
            AmbientFxCanvas.Env.AllowTransitions && AmbientFxCanvas.Env.CurrentTier != PerformanceTier.Performance;

        private void Wave()
        {
            StopWave();
            if (AnimateInteractions) _wave.Start();
        }

        private void StepWave(double t)
        {
            if (t >= WaveSeconds) { StopWave(); return; }
            var scale = AmbientFxCanvas.Env.Level == MotionLevel.Reduced ? .45 : 1;
            ArmTurn.Angle = BeatLoop.Keys(t, WaveKeys, sine: true) * scale;
        }

        private void StopWave() { _wave.Stop(); ArmTurn.Angle = 0; }

        private void StepReward(double t)
        {
            if (t >= GainSeconds) { ClearReward(); return; }
            if (!_animate) return;
            var rise = Math.Min(1, t / .24); // QuadraticEase EaseOut, SparkleWallet.xaml.cs:120
            GainShift.Y = _riseFrom * (1 - rise) * (1 - rise);
            // Pulse 1 -> peak (95 ms, quad out) -> 1 (280 ms, sine in-out), SparkleWallet.xaml.cs:191-196.
            var peak = AmbientFxCanvas.Env.Level == MotionLevel.Reduced ? 1.025 : 1.09;
            var s = t < .095 ? 1 + (peak - 1) * (1 - Math.Pow(1 - t / .095, 2))
                : BeatLoop.Keys(t, new[] { (.095, peak), (.28, 1.0) }, sine: true);
            BalancePulse.ScaleX = BalancePulse.ScaleY = s;
            for (var i = 0; i < _sparkles.Length; i++)
            {
                var on = _particles && t < .52; // FillBehavior.Stop: back to 0 after 520 ms
                _sparkles[i].Opacity = on ? BeatLoop.Keys(t, new[] { (0, 0.0), (.07 + i * .02, 1.0), (.52, 0.0) }) : 0;
                ((TranslateTransform)_sparkles[i].RenderTransform!).Y = on ? 3 + (-8 - i % 2 * 4 - 3) * (t / .52) : 0;
            }
        }

        private void ClearReward()
        {
            _reward.Stop(); _rewardShown = 0;
            BalancePulse.ScaleX = BalancePulse.ScaleY = 1;
            foreach (var sparkle in _sparkles) { sparkle.Opacity = 0; ((TranslateTransform)sparkle.RenderTransform!).Y = 0; }
            GainShift.Y = 0; GainBadge.IsVisible = false;
        }
    }
}
