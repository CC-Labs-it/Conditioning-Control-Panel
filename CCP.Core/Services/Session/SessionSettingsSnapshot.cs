using ConditioningControlPanel.Models;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// The non-pool settings a session overrides, held in memory only: WPF SessionEngine.SaveCurrentSettings
    /// and RestoreSettings (SessionEngine.cs:1053-1114, 1659-1777), same fields, same order. The three
    /// phrase pools are <see cref="PhrasePoolCustody"/>'s. Plus SubliminalDuration: WPF writes it from the
    /// session's frames and never restores it, leaking it into the user's settings - a WPF bug not carried
    /// over (docs/avalonia-decisions.html).
    /// </summary>
    public sealed class SessionSettingsSnapshot
    {
        private readonly AppSettings _saved = new();

        /// <summary>The user's own spiral switch before the session overrode it (WPF SessionEngine.UserSpiralAllowed).</summary>
        public bool SpiralEnabled => _saved.SpiralEnabled;

        /// <param name="own">The wearer's own value for a field a remote controller may hold (field, live value);
        /// null takes every value as it stands. Review finding HB4: without it a session started under a controller's
        /// spiral, pink filter or Melt restored the controller's value as the wearer's own at its end.</param>
        public static SessionSettingsSnapshot Capture(AppSettings current, System.Func<Remote.RemoteHeld, int, int>? own = null)
        {
            var snapshot = new SessionSettingsSnapshot();
            Copy(current, snapshot._saved);
            if (own != null)
                foreach (var f in Remote.RemoteHoldings.All)
                    if (f != Remote.RemoteHeld.StrictLock)   // not a session field
                        Remote.RemoteHoldings.Write(snapshot._saved, f, own(f, Remote.RemoteHoldings.Read(current, f)));
            return snapshot;
        }

        public void RestoreTo(AppSettings current) => Copy(_saved, current);

        /// <summary>The captured values, read by the crash journal (SessionSettingsJournal.Build). Never
        /// write to it.</summary>
        internal AppSettings Saved => _saved;

        private static void Copy(AppSettings from, AppSettings to)
        {
            to.FlashEnabled = from.FlashEnabled;
            to.FlashFrequency = from.FlashFrequency;
            to.FlashOpacity = from.FlashOpacity;
            to.FlashClickable = from.FlashClickable;
            to.CorruptionMode = from.CorruptionMode;
            to.FlashAudioEnabled = from.FlashAudioEnabled;
            to.ImageScale = from.ImageScale;
            to.SimultaneousImages = from.SimultaneousImages;
            to.SubliminalEnabled = from.SubliminalEnabled;
            to.SubliminalFrequency = from.SubliminalFrequency;
            to.SubliminalOpacity = from.SubliminalOpacity;
            to.SubliminalDuration = from.SubliminalDuration;
            to.SubAudioEnabled = from.SubAudioEnabled;
            to.SubAudioVolume = from.SubAudioVolume;
            to.AudioDuckingEnabled = from.AudioDuckingEnabled;
            to.DuckingLevel = from.DuckingLevel;
            to.PinkFilterEnabled = from.PinkFilterEnabled;
            to.PinkFilterOpacity = from.PinkFilterOpacity;
            to.SpiralEnabled = from.SpiralEnabled;
            to.SpiralOpacity = from.SpiralOpacity;
            to.BrainDrainEnabled = from.BrainDrainEnabled;
            to.BrainDrainIntensity = from.BrainDrainIntensity;
            to.BubblesEnabled = from.BubblesEnabled;
            to.BubblesFrequency = from.BubblesFrequency;
            to.BubblesClickable = from.BubblesClickable;
            to.BouncingTextEnabled = from.BouncingTextEnabled;
            to.BouncingTextSpeed = from.BouncingTextSpeed;
            to.BouncingTextSize = from.BouncingTextSize;
            to.BouncingTextOpacity = from.BouncingTextOpacity;
            to.MandatoryVideosEnabled = from.MandatoryVideosEnabled;
            to.VideosPerHour = from.VideosPerHour;
            to.LockCardEnabled = from.LockCardEnabled;
            to.LockCardFrequency = from.LockCardFrequency;
            // Not PopQuizEnabled: sessions never change it, so restoring it only undid a player who
            // switched quizzes off mid-session (WPF f30b54f31, 7.1.5).
            to.PopQuizFrequency = from.PopQuizFrequency;
            to.BubbleCountEnabled = from.BubbleCountEnabled;
            to.BubbleCountFrequency = from.BubbleCountFrequency;
        }
    }
}
