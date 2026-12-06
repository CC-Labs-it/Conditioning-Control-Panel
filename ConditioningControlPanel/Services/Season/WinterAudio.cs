using System;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>
    /// THE one mute for the radio and every winter sound (owner, 2026-12-01: "keep the mute button on sight").
    /// The radio pill's mute button and the launcher's speaker button both flip it; the radio and the winter
    /// sounds both obey it. Persisted in AppSettings.WinterSoundsMuted (machine-local, not in presets).
    /// </summary>
    public static class WinterAudio
    {
        public static bool Muted
        {
            get => App.Settings?.Current?.WinterSoundsMuted ?? false;
            set
            {
                var s = App.Settings?.Current;
                if (s == null || s.WinterSoundsMuted == value) return;
                s.WinterSoundsMuted = value;
                App.Settings?.Save();
                MutedChanged?.Invoke();
            }
        }

        public static event Action? MutedChanged;
    }
}
