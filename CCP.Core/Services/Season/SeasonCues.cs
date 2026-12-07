using System;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>
    /// The small event hub between what the winter pieces DO and what they SOUND like (brief handoff-1201/WINTER-BRIEF.md).
    /// Visual lanes raise, the sounds lane listens. Amounts are 0..1, x positions are 0..1 across the window
    /// (used for stereo pan). Raised on the UI thread; listeners must not block.
    /// </summary>
    public static class SeasonCues
    {
        public static event Action<double, double>? SnowKnocked;
        public static void RaiseSnowKnocked(double amount01, double xNorm) => SnowKnocked?.Invoke(Clamp(amount01), Clamp(xNorm));

        public static event Action<double>? Gust;
        public static void RaiseGust(double strength01) => Gust?.Invoke(Clamp(strength01));

        public static event Action<double>? BaublePopped;
        public static void RaiseBaublePopped(double xNorm) => BaublePopped?.Invoke(Clamp(xNorm));

        public static event Action? TrackChanged;
        public static void RaiseTrackChanged() => TrackChanged?.Invoke();

        public static event Action? GiftOpened;
        public static void RaiseGiftOpened() => GiftOpened?.Invoke();

        private static double Clamp(double v) => double.IsNaN(v) ? 0 : Math.Clamp(v, 0, 1);
    }
}
