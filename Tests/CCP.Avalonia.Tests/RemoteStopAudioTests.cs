using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF StopAllRemoteEffects calls App.KillAllAudio (RemoteControlService.cs:969) on a controller panic, on
/// the session's end and on a leash cut; StopRemoteTriggeredEffects (a controller leaving) never does. This head runs
/// <see cref="RemoteStopPass"/> from Core's RemoteCommands.StopEffects on those same paths, and the pass holds a row
/// for every sound KillAllAudio stops.</summary>
public sealed class RemoteStopAudioTests
{
    /// <summary>Every statement in WPF KillAllAudio, and where this head stops the same thing on a remote stop:
    /// a panic registry row the pass runs, or Core's own stop inside RemoteCommands.StopEffects.</summary>
    private static readonly (string Wpf, string Here)[] KillAllAudioMap =
    {
        ("StopAudioPlaylist()", "audio-playlist"),
        ("GoonToyDirector.Stop()", "goon-toys"),
        ("Audio?.StopSound()", "companion-audio"),
        ("LightsDownService.Panic()", "lights-down"),
        ("WinterSeason.RaisePanic()", "winter+radio"),
        ("Subliminal?.Stop()", "core:CoreSubliminal.Stop|CoreEngine.Stop + tube-speech"),
        ("Flash?.Stop()", "core:CoreFlash.Stop|CoreEngine.Stop"),
        ("MindWipe?.Stop()", "core:CoreMindWipe.Stop|CoreEngine.Stop"),
        ("BrainDrain?.Stop()", "core:StopBrainDrain|CoreEngine.Stop"),
        ("Video?.Stop()", "core:Video?.Stop|CoreEngine.Stop"),
        ("Bubbles?.Stop()", "core:CoreBubbles.Stop|CoreEngine.Stop"),
        ("BubbleCount?.Stop()", "core:BubbleCount?.Stop|CoreEngine.Stop"),
        ("BouncingText?.Stop()", "core:CoreBouncingText.Stop|CoreEngine.Stop"),
        ("Overlay?.Stop()", "core:StopOverlays"),
        ("LockCard?.Stop(dismissOpenCards: true)", "core:CoreLockCard.CloseAll"),
        ("PopQuiz?.Stop()", "core:CoreEngine.Stop + quiz"),
        ("Mantra?.Dispose()", "mantra"),
        ("MantraChant?.StopAndDisarm()", "mantra-chant"),
        ("Autonomy?.Stop()", "core:ResetAutonomy"),
        ("Wallpaper?.StopCollage()", "wallpaper"),
        ("Wallpaper?.Deactivate()", "wallpaper"),
        ("AvatarWindow?.StopVoiceLineAudio()", "tube-speech"),
        ("Audio?.ForceUnduck()", "audio-duck"),
    };

    [Fact]
    public void EveryKillAllAudioStatementHasItsStopOnTheRemotePath()
    {
        var app = File.ReadAllText(Path.Combine(RepoRoot(), "ConditioningControlPanel/App.xaml.cs")).ReplaceLineEndings("\n");
        var start = app.IndexOf("public static void KillAllAudio()", StringComparison.Ordinal);
        var end = app.IndexOf("Logger?.Debug(\"KillAllAudio: All audio and effects stopped\")", start, StringComparison.Ordinal);
        Assert.True(start > 0 && end > start);
        var body = app[(app.IndexOf('{', start) + 1)..end];
        // Each stop call WPF makes (trace marks, logging and the try lines aside) is named in the map.
        var calls = Regex.Matches(body, @"(?<![\w.])([A-Z]\w*(?:\??\.\w+)*\??\.?\w*\([^;\n]*\));")
            .Select(m => m.Groups[1].Value)
            .Where(c => !c.StartsWith("Services.Diagnostics", StringComparison.Ordinal))
            .ToList();
        var unmapped = calls.Where(c => !KillAllAudioMap.Any(m => c.EndsWith(m.Wpf, StringComparison.Ordinal))).ToList();
        Assert.True(unmapped.Count == 0, "WPF KillAllAudio stops something the remote pass does not: " + string.Join(", ", unmapped));

        var registry = PanicSurfaces.All.Select(s => s.Id).ToHashSet();
        foreach (var (_, here) in KillAllAudioMap)
            foreach (var id in here.Split('+').Select(x => x.Trim()).Where(x => !x.StartsWith("core:", StringComparison.Ordinal)))
            {
                Assert.Contains(id, registry);
                Assert.Contains(id, RemoteStopPass.RemoteStopIds);
            }
    }

    [Fact]
    public void CoreCallsThePassOnEveryPathButAControllerLeaving()
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Core/Services/RemoteControl/RemoteCommands.cs")).ReplaceLineEndings("\n");
        var stop = Regex.Replace(src[src.IndexOf("public static void StopEffects(bool force", StringComparison.Ordinal)..], @"\s+", " ");
        var leaves = stop.IndexOf("if (LeavesLocalRun(force, leashCut))", StringComparison.Ordinal);
        var kill = stop.IndexOf("if (!controllerLeft) try { KillAllAudio?.Invoke(); }", StringComparison.Ordinal);
        Assert.True(leaves >= 0 && kill > leaves, "KillAllAudio must run after the wearer's-own-run return, for panic, session end and leash cut");
    }

    [Theory]
    [InlineData("session-end")]
    [InlineData("leash-cut")]
    [InlineData("controller-left")]
    public void TheRemoteStopSilencesEveryAudioRow(string path) => AvaloniaTestDispatcher.Run(() =>
    {
        var prev = PanicSurfaces.All;
        var prevKill = RemoteCommands.KillAllAudio;
        var stopped = new List<string>();
        PanicSurfaces.All = prev.Select(x => new PanicSurfaces.Surface(x.Id, _ => stopped.Add(x.Id))).ToArray();
        try
        {
            RemoteStopPass.Install();
            // No run of the wearer's own: nothing leaves a local run alone.
            switch (path)
            {
                case "session-end": RemoteCommands.StopEffects(false); break;
                case "leash-cut": RemoteCommands.StopEffects(false, leashCut: true); break;
                default: RemoteCommands.StopEffects(false, controllerLeft: true); break;
            }
            if (path == "controller-left")
                Assert.Empty(stopped);   // WPF StopRemoteTriggeredEffects never calls KillAllAudio
            else
                Assert.Equal(prev.Select(x => x.Id).Where(RemoteStopPass.RemoteStopIds.Contains), stopped);
        }
        finally
        {
            PanicSurfaces.All = prev;
            RemoteCommands.KillAllAudio = prevKill;
            RemoteCommands.ReleaseOverlayStop();
        }
    });

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
