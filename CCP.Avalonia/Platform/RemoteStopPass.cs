using System;
using System.Collections.Generic;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Windows;

namespace ConditioningControlPanel.Avalonia.Platform;

// WPF RemoteControlService.cs:964-969 -> App.xaml.cs:1849 (KillAllAudio, which also panics the radio via WinterSeason). Core stops its own effects.
internal static class RemoteStopPass
{
    internal static readonly HashSet<string> RemoteStopIds = new()
        { "winter", "quiz", "mantra-chant", "audio-playlist", "radio", "companion-audio", "mantra", "tube-speech", "promo-card" };   // promo-card: stricter than WPF StopAllRemoteEffects (RemoteControlService.cs:953)

    internal static void Post() => Dispatcher.UIThread.Post(() =>
    {
        foreach (var surface in PanicSurfaces.All)
        {
            if (!RemoteStopIds.Contains(surface.Id)) continue;
            try { surface.Stop(MainShellWindow.Current); }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Remote stop: {Id} failed", surface.Id); }
        }
    });
}
