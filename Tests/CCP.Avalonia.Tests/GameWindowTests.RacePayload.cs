using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    [Fact]
    public void Race_audio_payload_ducks_and_panic_stops_it_while_video_is_refused() => RunRace("rt.original.03", (launcher, _, _) =>
    {
        var s = CoreSettings.Current;
        var oldStopped = CoreEngine.StoppedHook;
        var shell = (MainShellWindow)typeof(LauncherWindow).GetField("_panel", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(launcher)!;
        CoreEngine.StoppedHook = shell.OnEngineStopped;
        var settings = (s.SubAudioEnabled, s.SubAudioMuted, s.AudioDuckingEnabled, s.SubliminalPool);
        var old = (EffectPayload.Firer, CoreSubliminal.ShowProvider, CoreAudio.DuckProvider, CoreAudio.UnduckProvider, CoreAudio.PlayStoppableProvider, SubliminalWhisperShow.After);
        var events = new List<string>();
        var timers = new List<Action>();
        (s.SubAudioEnabled, s.SubAudioMuted, s.AudioDuckingEnabled) = (true, false, true);
        s.SubliminalPool = new() { ["reset"] = true };
        EffectPayload.Firer = global::ConditioningControlPanel.Avalonia.App.FireChaosPayload;
        CoreSubliminal.ShowProvider = SubliminalWhisperShow.Phrase;
        CoreAudio.DuckProvider = _ => events.Add("duck");
        CoreAudio.UnduckProvider = _ => events.Add("unduck");
        CoreAudio.PlayStoppableProvider = (_, _, _, _, done) => () => { events.Add("stop"); done?.Invoke(); };
        SubliminalWhisperShow.After = (_, action) => timers.Add(action);
        var w = GameWindow.Launch("raceclassic")!;
        try
        {
            w.HandleMessage("{\"type\":\"ready\"}");
            w.HandleMessage("{\"type\":\"fire-payload\",\"kind\":\"video\"}");
            Assert.Empty(events);
            w.HandleMessage("{\"type\":\"fire-payload\",\"kind\":\"audio\"}");
            Assert.Contains("duck", events);
            PanicSurfaces.StopAll("test", shell);
            foreach (var timer in timers.ToArray()) timer();
            Assert.Contains("stop", events);
            Assert.Contains("unduck", events);
            events.Clear();
            w.HandleMessage("{\"type\":\"fire-payload\",\"kind\":\"audio\"}");
            Assert.Empty(events);
        }
        finally
        {
            w.Close(); SubliminalWhisperShow.StopAll(); CoreEngine.StoppedHook = oldStopped;
            (s.SubAudioEnabled, s.SubAudioMuted, s.AudioDuckingEnabled, s.SubliminalPool) = settings;
            (EffectPayload.Firer, CoreSubliminal.ShowProvider, CoreAudio.DuckProvider, CoreAudio.UnduckProvider, CoreAudio.PlayStoppableProvider, SubliminalWhisperShow.After) = old;
        }
    });
    [Fact]
    public void Race_payload_accepts_only_clamped_audio() => RunRace("rt.original.03", (_, _, _) =>
    {
        var old = EffectPayload.Firer;
        var seen = new List<EffectPayload>();
        EffectPayload.Firer = seen.Add;
        var w = GameWindow.Launch("raceclassic")!;
        try
        {
            w.HandleMessage("{\"type\":\"fire-payload\",\"kind\":\"audio\",\"strength\":150,\"durationMult\":20}");
            w.HandleMessage("{\"type\":\"fire-payload\",\"kind\":\"video\"}");
            w.HandleMessage("{\"type\":\"fire-payload\",\"kind\":\"flash\"}");
            var payload = Assert.Single(seen);
            Assert.Equal(EffectBubblePayloadKind.Audio, payload.Kind);
            Assert.Equal(100, payload.Strength);
            Assert.Equal(10, payload.DurationMult);
        }
        finally { w.Close(); EffectPayload.Firer = old; }
    });

    [Fact]
    public void Race_report_bug_opens_owned_dialog() => RunRace("rt.original.03", (_, _, _) =>
    {
        var w = GameWindow.Launch("raceclassic")!;
        try
        {
            w.HandleMessage("{\"type\":\"report-bug\"}");
            Dispatcher.UIThread.RunJobs();
            var report = Assert.Single(w.OwnedWindows.OfType<BugReportWindow>());
            Assert.True(report.IsVisible);
            report.Close();
        }
        finally { w.Close(); }
    });

}
