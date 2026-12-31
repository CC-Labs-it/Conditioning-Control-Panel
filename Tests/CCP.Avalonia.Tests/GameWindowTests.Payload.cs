using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    private const string Whisper = "{type:'fire-payload',kind:'audio'}";

    private static void RunPayloadGame(string game, Action<GameWindow> body)
    {
        void Body()
        {
            var w = GameWindow.Launch(game)!;
            Assert.NotNull(w);
            try { w.HandleMessage("{type:'ready'}"); w.HandleMessage("{type:'run-started'}"); body(w); }
            finally { w.Close(); }
        }
        if (game == "dtrh") RunDtrh(lab: true, (_, _, _, _) => Body());
        else RunRace("rt.original.03", (_, _, _) => Body());
    }

    // WPF DtrhHostService.cs:624-646, CaucusHostService.cs:395-424.
    [Theory]
    [InlineData("dtrh")]
    [InlineData("raceclassic")]
    public void Payload_OnlyClampedAudioFires(string game) => RunPayloadGame(game, w =>
    {
        var old = EffectPayload.Firer;
        var seen = new List<EffectPayload>();
        EffectPayload.Firer = seen.Add;
        try
        {
            w.HandleMessage("{type:'fire-payload',kind:'video'}");
            w.HandleMessage("{type:'fire-payload',kind:'flash'}");
            w.HandleMessage("{type:'fire-payload'}");
            w.HandleMessage("{type:'fire-payload',kind:'audio',strength:'loud'}");
            Assert.Empty(seen);
            w.HandleMessage("{type:'fire-payload',kind:'audio',strength:150,durationMult:20}");
            w.HandleMessage("{type:'fire-payload',kind:'audio',strength:-2,durationMult:0}");
            w.HandleMessage(Whisper);
            Assert.All(seen, p => Assert.Equal(EffectBubblePayloadKind.Audio, p.Kind));
            Assert.Equal(new[] { (100, 10.0), (0, 0.1), (60, 1.0) }, seen.Select(p => (p.Strength, p.DurationMult)));
        }
        finally { EffectPayload.Firer = old; }
    });

    // Stricter than WPF: a page that settles after panic starts nothing new.
    [Theory]
    [InlineData("dtrh")]
    [InlineData("raceclassic")]
    public void Payload_PanicSettleFiresNothing(string game) => RunPayloadGame(game, w =>
    {
        var old = EffectPayload.Firer;
        var seen = new List<EffectPayload>();
        EffectPayload.Firer = seen.Add;
        try
        {
            w.HandleMessage(Whisper);
            Assert.Single(seen);
            GameWindow.CloseAllForPanic();
            Assert.True(w.IsVisible);   // still settling
            w.HandleMessage(Whisper);
            Assert.Single(seen);
            w.Close();
            w.HandleMessage(Whisper);
            Assert.Single(seen);
        }
        finally { EffectPayload.Firer = old; }
    });

    // The real runner and whisper: panic, close and engine stop each cut the clip and drop its waiting card.
    [Theory]
    [InlineData("dtrh", "panic-rung")]
    [InlineData("dtrh", "panic-all")]
    [InlineData("dtrh", "close")]
    [InlineData("dtrh", "engine")]
    [InlineData("raceclassic", "panic-all")]
    [InlineData("raceclassic", "close")]
    [InlineData("raceclassic", "engine")]
    public void Payload_WhisperInFlightIsCut(string game, string how) => RunPayloadGame(game, w =>
    {
        var s = CoreSettings.Current;
        var settings = (s.SubAudioEnabled, s.SubAudioMuted, s.AudioDuckingEnabled, s.SubliminalPool);
        var old = (EffectPayload.Firer, CoreSubliminal.ShowProvider, CoreSubliminal.RunStateChanged, CoreAudio.DuckProvider,
            CoreAudio.UnduckProvider, CoreAudio.PlayStoppableProvider, SubliminalWhisperShow.After, SubliminalWhisperShow.Draw);
        var events = new List<string>();
        var timers = new List<Action>();
        try
        {
            (s.SubAudioEnabled, s.SubAudioMuted, s.AudioDuckingEnabled) = (true, false, true);
            s.SubliminalPool = new() { ["reset"] = true };
            EffectPayload.Firer = global::ConditioningControlPanel.Avalonia.App.FireChaosPayload;
            CoreSubliminal.ShowProvider = SubliminalWhisperShow.Phrase;
            CoreSubliminal.RunStateChanged = SubliminalWhisperShow.RunStateChanged;
            CoreAudio.DuckProvider = _ => events.Add("duck");
            CoreAudio.UnduckProvider = _ => events.Add("unduck");
            CoreAudio.PlayStoppableProvider = (_, _, _, _, done) => { events.Add("play"); return () => { events.Add("stop"); done?.Invoke(); }; };
            SubliminalWhisperShow.After = (_, action) => timers.Add(action);
            SubliminalWhisperShow.Draw = _ => events.Add("card");

            w.HandleMessage(Whisper);
            Assert.Equal(new[] { "duck", "play" }, events);
            switch (how)
            {
                case "panic-rung": Assert.True(GameWindow.HandleDtrhPanic()); break;
                case "panic-all": GameWindow.CloseAllForPanic(); break;
                case "close": w.Close(); break;
                case "engine": CoreSubliminal.Stop(); break;
            }
            Assert.Equal("stop", events.Last());
            for (int i = 0; i < timers.Count; i++) timers[i]();
            Assert.Equal(new[] { "duck", "play", "stop", "unduck" }, events);
        }
        finally
        {
            SubliminalWhisperShow.StopAll();
            (s.SubAudioEnabled, s.SubAudioMuted, s.AudioDuckingEnabled, s.SubliminalPool) = settings;
            (EffectPayload.Firer, CoreSubliminal.ShowProvider, CoreSubliminal.RunStateChanged, CoreAudio.DuckProvider,
                CoreAudio.UnduckProvider, CoreAudio.PlayStoppableProvider, SubliminalWhisperShow.After, SubliminalWhisperShow.Draw) = old;
        }
    });

    [Fact]
    public void Dtrh_PanicSettleStartsNoFreezeButReleasesOne() => RunPayloadGame("dtrh", w =>
    {
        var old = GameWindow.DtrhFreezeMedia;
        var media = new List<bool>();
        GameWindow.DtrhFreezeMedia = media.Add;
        try
        {
            w.HandleMessage("{type:'freeze-state',on:true}");
            GameWindow.CloseAllForPanic();
            w.HandleMessage("{type:'freeze-state',on:false}");
            w.HandleMessage("{type:'freeze-state',on:true}");
            Assert.Equal(new[] { true, false }, media);
        }
        finally { GameWindow.DtrhFreezeMedia = old; }
    });

    // WPF DtrhHostService.cs:889,1166-1171: the page sends its saved mute once, so only teardown releases it.
    [Fact]
    public void Dtrh_PageMuteSilencesNativeVideoUntilClose() => RunPayloadGame("dtrh", w =>
    {
        var overlay = MandatoryVideoOverlay.Instance;
        var s = CoreSettings.Current;
        var volumes = (s.MasterVolume, s.VideoVolume);
        (s.MasterVolume, s.VideoVolume) = (80, 80);
        try
        {
            Assert.True(overlay.EffectivePlayerVolume > 0);
            w.HandleMessage("{type:'mute-state',on:true}");
            Assert.Equal(0, overlay.EffectivePlayerVolume);
            w.HandleMessage("{type:'mute-state',on:false}");
            Assert.True(overlay.EffectivePlayerVolume > 0);
            w.HandleMessage("{type:'mute-state',on:true}");
            w.HandleMessage("{type:'run-ended',abandoned:true}");
            Assert.Equal(0, overlay.PlayerVolume);
            w.Close();
            Assert.False(overlay.ExternalMuted);
            w.HandleMessage("{type:'mute-state',on:true}");   // a late frame cannot silence later videos
            Assert.True(overlay.PlayerVolume > 0);
        }
        finally { overlay.SetExternalMute(false); (s.MasterVolume, s.VideoVolume) = volumes; overlay.UpdateVolume(); }
    });

    [Fact]
    public void Dtrh_PanicSettleReleasesMuteWithoutRemuting() => RunPayloadGame("dtrh", w =>
    {
        var overlay = MandatoryVideoOverlay.Instance;
        try
        {
            w.HandleMessage("{type:'mute-state',on:true}");
            Assert.True(overlay.ExternalMuted);
            GameWindow.CloseAllForPanic();
            w.HandleMessage("{type:'mute-state',on:false}");
            Assert.False(overlay.ExternalMuted);
            w.HandleMessage("{type:'mute-state',on:true}");
            Assert.False(overlay.ExternalMuted);
        }
        finally { overlay.SetExternalMute(false); }
    });

    // WPF DtrhHostService.cs:959-1009.
    [Fact]
    public void Dtrh_NativeVideoHoldsThePageUntilPanic()
    {
        var old = CoreEngine.Video;
        var video = new MandatoryVideoScheduler(null!);
        FieldInfo VideoEvent(string name) => typeof(MandatoryVideoScheduler)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
        void Raise(string name) => ((Action?)VideoEvent(name).GetValue(video))!.Invoke();
        try
        {
            RunDtrh(lab: true, (_, _, _, _) =>
            {
                CoreEngine.Video = video;
                var w = GameWindow.Launch("dtrh")!;
                var states = new List<bool>();
                w.Posted += json =>
                {
                    var m = JObject.Parse(json);
                    if ((string?)m["type"] == "payload-state" && (string?)m["kind"] == "video") states.Add((bool)m["on"]!);
                };
                try
                {
                    w.HandleMessage("{type:'ready'}");
                    Raise("VideoStarted");
                    MoveFocusOffWeb(w, w.Web);
                    Raise("VideoEnded");
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(new[] { true, false }, states);
                    Assert.True(w.Web.IsFocused);
                    Raise("VideoStarted");   // queued before the panic, dropped by it
                    GameWindow.CloseAllForPanic();
                    Raise("VideoEnded");
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(new[] { true, false }, states);
                }
                finally { w.Close(); }
                Assert.Null(VideoEvent("VideoStarted").GetValue(video));
                Assert.Null(VideoEvent("VideoEnded").GetValue(video));
            });
        }
        finally { CoreEngine.Video = old; }
    }

    // WPF CaucusHostService.cs:217,556-593: a covering mandatory video pauses the race page, its end resumes it
    // and hands the keyboard back; the window close unhooks both events.
    [Fact]
    public void Race_MandatoryVideoPausesThePageAndGivesFocusBack()
    {
        var old = CoreEngine.Video;
        var video = new MandatoryVideoScheduler(null!);
        FieldInfo VideoEvent(string name) => typeof(MandatoryVideoScheduler)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
        void Raise(string name) => ((Action?)VideoEvent(name).GetValue(video))!.Invoke();
        try
        {
            RunRace("rt.original.03", (_, _, _) =>
            {
                CoreEngine.Video = video;
                var w = GameWindow.Launch("raceclassic")!;
                var states = new List<bool>();
                w.Posted += json =>
                {
                    var m = JObject.Parse(json);
                    if ((string?)m["type"] == "pause") states.Add((bool)m["on"]!);
                };
                try
                {
                    w.HandleMessage("{type:'ready'}");
                    Dispatcher.UIThread.RunJobs();
                    Raise("VideoStarted");
                    Dispatcher.UIThread.RunJobs();
                    MoveFocusOffWeb(w, w.Web);
                    Raise("VideoEnded");
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(new[] { true, false }, states);
                    Assert.True(w.Web.IsFocused);
                }
                finally { w.Close(); }
                Dispatcher.UIThread.RunJobs();
                Assert.Null(VideoEvent("VideoStarted").GetValue(video));
                Assert.Null(VideoEvent("VideoEnded").GetValue(video));
            });
        }
        finally { CoreEngine.Video = old; }
    }

    // WPF DtrhHostService.cs, CaucusHostService.cs:347,529; a settling page opens no dialog.
    [Theory]
    [InlineData("dtrh")]
    [InlineData("raceclassic")]
    public void Payload_ReportBugOpensOwnedDialogButNotAfterPanic(string game) => RunPayloadGame(game, w =>
    {
        w.HandleMessage("{type:'report-bug'}");
        Dispatcher.UIThread.RunJobs();
        Assert.Single(w.OwnedWindows.OfType<BugReportWindow>()).Close();
        GameWindow.CloseAllForPanic();
        w.HandleMessage("{type:'report-bug'}");
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(w.OwnedWindows.OfType<BugReportWindow>());
    });
}
