using Avalonia.Animation.Easings;
using ConditioningControlPanel.Avalonia.Theme;

namespace ConditioningControlPanel.Avalonia.Views.Chaos
{
    /// <summary>
    /// The overshoot each Chaos overlay and HUD pop carries in WPF 7.4.5. Avalonia's stock <c>BackEaseOut</c>
    /// is WPF's default Amplitude 1, which overshot every one of these two to three times harder than WPF.
    /// </summary>
    internal static class ChaosPopEase
    {
        /// <summary>Countdown step pop 1.5 to 1 (ChaosOverlayWindow.xaml.cs:179).</summary>
        public const double Countdown = 0.4;
        /// <summary>Draft card reveal 0.7 to 1 (:279).</summary>
        public const double DraftReveal = 0.5;
        /// <summary>Chosen card's button bounce 1.15 to 1 (:527).</summary>
        public const double PickBounce = 0.6;
        /// <summary>Take-home reward chips 0.6 to 1 (:788).</summary>
        public const double RewardChip = 0.6;
        /// <summary>Conversation portrait slide from 260 px (:950).</summary>
        public const double PortraitSlide = 0.35;
        /// <summary>Dialogue box re-settle 0.97 to 1 (:974).</summary>
        public const double LineBox = 0.3;
        /// <summary>HUD streak punch on a gain (ChaosHudWindow.xaml.cs:758); the drop's dip keeps WPF's default 1 (:782).</summary>
        public const double StreakPunch = 0.6;
        /// <summary>HUD score pop 1.16 to 1 (:875).</summary>
        public const double ScorePop = 0.5;
        /// <summary>HUD multiplier punch (:934, punch arm).</summary>
        public const double MeterPunch = 0.6;
        /// <summary>HUD multiplier settle (:934, plain arm).</summary>
        public const double MeterSettle = 0.2;
        /// <summary>The elastic pops: the chosen card's burst (ChaosOverlayWindow.xaml.cs:496) and the HUD hearts'
        /// pulse (ChaosHudWindow.xaml.cs:850), both ElasticEase Oscillations 2, Springiness 5.</summary>
        public const int ElasticOscillations = 2;
        public const double ElasticSpringiness = 5;

        public static Easing Back(double amplitude) => new BackEaseOutAmplitude { Amplitude = amplitude };

        public static Easing Elastic() =>
            new ElasticEaseOutWpf { Oscillations = ElasticOscillations, Springiness = ElasticSpringiness };
    }
}
