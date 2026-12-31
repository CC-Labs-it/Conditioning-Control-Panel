using System;
using System.IO;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.EmiDesk;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// Ported from ConditioningControlPanel/Services/Progression/QuestSfx.cs:19-56.
/// Soft one-shot click played when a navigable quest card opens its destination,
/// silent under output suppression, mandatory video, Emi hold, zero master volume,
/// or a missing asset. Halves level while a session is running. Never throws.
/// </summary>
internal static class QuestSfx
{
    internal const string OpenCue = "chaos/ui_click.mp3";

    /// <summary>Share of the master volume. Quieter than launcher (0.16) and friends (0.12).</summary>
    internal const float OpenScale = 0.10f;

    /// <summary>The level a card click plays at, or 0 for silence.</summary>
    internal static float Level(int masterVolume, bool sessionRunning)
    {
        if (masterVolume <= 0) return 0f;
        var level = Math.Clamp(masterVolume / 100f, 0f, 1f) * OpenScale;
        return sessionRunning ? level * 0.5f : level;
    }

    /// <summary>A quest card was clicked and is about to open its page.</summary>
    public static void Open()
    {
        try
        {
            if (CoreAudio.IsOutputSuppressed) return;
            if (CoreEngine.Video?.IsPlaying == true) return;
            if (EmiLineEngine.Instance.HoldActive) return;

            var level = Level(CoreSettings.Current?.MasterVolume ?? 0, CoreSession.IsSessionRunning);
            if (level <= 0f) return;

            var path = CoreModArt.AudioOverridePath(OpenCue)
                ?? ContentLocator.Resolve(Path.Combine("Resources", "sounds", OpenCue.Replace('/', Path.DirectorySeparatorChar)));
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            CoreAudio.PlayOneShot(path, level, "quest-open");
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[Quests] open click failed");
        }
    }
}
