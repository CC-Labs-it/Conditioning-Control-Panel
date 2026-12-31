using System;
using ConditioningControlPanel.Models;

namespace ConditioningControlPanel.Avalonia.Views.Tabs
{
    /// <summary>
    /// The Takeover voice hint (the line under "Surprise me with mantras") has TWO writers on WPF
    /// 7.4.5, and the hint a player sees is whichever wrote last:
    /// <list type="bullet">
    /// <item><b>RefreshAutonomyVoiceHint</b> (MainWindow.Autonomy.cs:502-534): text AND colour. It runs from
    /// LoadSettings (startup, a preset load, a session's start and end, a cloud or backup restore), from
    /// the "Surprise me with mantras" switch and after mic consent is revoked.</item>
    /// <item><b>UpdateVoiceModeHints</b> (MainWindow.Autonomy.cs:751-768): TEXT ONLY, so the colour stays
    /// whatever the refresh last painted. It runs after a wake word or push-to-talk switch in Settings >
    /// Devices really changes (both ways; a refused or reverted switch returns before it). With speech
    /// available it says <c>takeover_voice_hint_offline_mic</c>, otherwise why speech is unavailable.</item>
    /// </list>
    /// Opening the Takeover tab writes nothing on WPF (its IsVisibleChanged only reloads Mantra Chant and
    /// the wallpaper credit). This head re-reads its toggles on every show, so a show repaints the hint
    /// from the SAME writer that wrote last, which gives the WPF hint in every settled state.
    /// The state is process-wide because WPF's is: one MainWindow, one Takeover tab.
    /// </summary>
    internal static class TakeoverVoiceHint
    {
        internal enum Writer { Refresh, VoiceModes }

        /// <summary>Who wrote the hint last. Startup is a refresh (WPF LoadSettings).</summary>
        internal static Writer LastWriter { get; private set; } = Writer.Refresh;

        /// <summary>Raised when a writer outside the tab fires; the tab repaints from it.</summary>
        internal static event Action<Writer>? Written;

        /// <summary>WPF UpdateVoiceModeHints' caller: a wake word or push-to-talk switch was saved.</summary>
        internal static void NoteVoiceModesChanged() => Write(Writer.VoiceModes);

        /// <summary>WPF LoadSettings -> RefreshAutonomyVoiceHint: a preset load, a session start or end.</summary>
        internal static void NoteSettingsReloaded() => Write(Writer.Refresh);

        /// <summary>The tab's own refresh ran (it paints itself, so no event).</summary>
        internal static void NoteRefreshed() => LastWriter = Writer.Refresh;

        private static void Write(Writer writer)
        {
            LastWriter = writer;
            Written?.Invoke(writer);
        }

        /// <summary>Tests: back to the startup state.</summary>
        internal static void ResetForTests() => LastWriter = Writer.Refresh;

        /// <summary>WPF's three "speech cannot run" keys, mic first (a missing mic makes the model moot).</summary>
        internal static string UnavailableKey(bool hasCaptureDevice, CoreSpeechModelStatus model) =>
            !hasCaptureDevice ? "takeover_voice_hint_no_mic"
            : model == CoreSpeechModelStatus.LoadFailed ? "takeover_voice_hint_model_failed"
            : "takeover_voice_hint_model_missing";

        /// <summary>RefreshAutonomyVoiceHint's choice: the key and whether it paints amber (else grey).</summary>
        internal static (string Key, bool Amber) Refresh(AppSettings s, bool available, bool hasCaptureDevice, CoreSpeechModelStatus model)
        {
            bool on = s.AutonomyCanTriggerVoiceCommand && s.MicConsentGiven;
            if (on && !available) return (UnavailableKey(hasCaptureDevice, model), true);
            if (on && (s.SpeechWakeWordEnabled || s.SpeechPushToTalkEnabled)) return ("takeover_voice_hint_paused_mic", true);
            return (on ? "takeover_voice_hint_on" : "takeover_voice_hint_off", false);
        }

        /// <summary>UpdateVoiceModeHints' choice: text only, the colour is left alone.</summary>
        internal static string VoiceModes(bool available, bool hasCaptureDevice, CoreSpeechModelStatus model) =>
            available ? "takeover_voice_hint_offline_mic" : UnavailableKey(hasCaptureDevice, model);
    }
}
