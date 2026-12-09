using System;
using System.Collections.Generic;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>WPF App.KillAllAudio (App.xaml.cs:1947-2041) on this head: the panic registry's own rows for every
/// sound and surface that method stops, run in registry order. Core's RemoteCommands.StopEffects calls it through
/// <see cref="RemoteCommands.KillAllAudio"/> on each path where WPF StopAllRemoteEffects (RemoteControlService.cs:969)
/// calls KillAllAudio: a controller panic, the session's end when it does not leave the wearer's own run, and a
/// leash cut. Core stops its own services (flash, subliminal, bubbles, bouncing text, video, bubble count, mind
/// wipe, Brain Drain, lock cards, haptics, overlays, autonomy) beside it.</summary>
internal static class RemoteStopPass
{
    /// <summary>KillAllAudio line by line: StopAudioPlaylist "audio-playlist"; GoonToyDirector.Stop "goon-toys";
    /// Audio.StopSound "companion-audio"; LightsDownService.Panic "lights-down"; WinterSeason.RaisePanic "winter" and
    /// "radio"; Subliminal.Stop (the tube's trigger whisper) and AvatarWindow.StopVoiceLineAudio "tube-speech";
    /// PopQuiz.Stop is Core's (this head also closes the quiz window, "quiz", stricter); Mantra.Dispose "mantra";
    /// MantraChant.StopAndDisarm "mantra-chant"; Wallpaper.StopCollage + Deactivate "wallpaper"; Audio.ForceUnduck
    /// "audio-duck". Autonomy.Stop is Core's ResetAutonomy, which re-arms the wearer's own switch (#299).</summary>
    internal static readonly HashSet<string> RemoteStopIds = new()
        { "lights-down", "winter", "goon-toys", "quiz", "mantra-chant", "audio-playlist", "radio", "companion-audio", "mantra", "wallpaper", "tube-speech", "audio-duck" };

    /// <summary>Hands the pass to Core; every relay wiring calls it (App.WireRemoteQuestProgress).</summary>
    internal static void Install() => RemoteCommands.KillAllAudio = Run;

    /// <summary>Now on the UI thread (the remote stop runs there), else posted to it.</summary>
    internal static void Run()
    {
        if (Dispatcher.UIThread.CheckAccess()) StopNow();
        else Dispatcher.UIThread.Post(StopNow);
    }

    internal static void Post() => Dispatcher.UIThread.Post(StopNow);

    private static void StopNow()
    {
        foreach (var surface in PanicSurfaces.All)
        {
            if (!RemoteStopIds.Contains(surface.Id)) continue;
            try { surface.Stop(MainShellWindow.Current); }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Remote stop: {Id} failed", surface.Id); }
        }
    }
}
