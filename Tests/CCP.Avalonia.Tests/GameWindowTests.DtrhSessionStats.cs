using System;
using System.Reflection;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    [Fact]
    public void Dtrh_SessionStats_RecordOnlyActiveRunNativeMetrics() => RunDtrh(lab: true, (_, _, _, _) =>
    {
        var totals = DtrhSessionStatsStore.Record(new JObject(), "Gentle");
        var before = (totals.Runs, totals.VideoWatchSec, totals.VideosShown, totals.VideosSkipped,
            totals.VoicelinesHeard, totals.VoiceoverSec, totals.SubliminalsHeard);
        var (oldVideo, oldFirer) = (CoreEngine.Video, EffectPayload.Firer);
        var video = new MandatoryVideoScheduler(null!);
        var videoStarted = typeof(MandatoryVideoScheduler).GetField("VideoStarted", BindingFlags.Instance | BindingFlags.NonPublic)!;
        try
        {
            CoreEngine.Video = video;
            EffectPayload.Firer = _ => { };
            const string whisper = "{type:'fire-payload',kind:'audio'}";
            var w = GameWindow.Launch("dtrh")!;
            w.HandleMessage("{type:'ready'}");
            CoreProgression.TrackVideoWatched(9);
            w.HandleMessage(whisper);   // in the hub: not counted, as WPF :639
            GameWindow.NoteDtrhVoicelineHeard(TimeSpan.FromSeconds(7));
            w.HandleMessage("{type:'run-started'}");
            Assert.IsType<Action>(videoStarted.GetValue(video)).Invoke();
            CoreProgression.TrackVideoWatched(3.5);
            w.HandleMessage(whisper);
            GameWindow.NoteDtrhVoicelineHeard(TimeSpan.FromSeconds(2.5));

            const string end = """
                {type:'run-ended',abandoned:true,score:100,durationSec:60,sessionStats:{
                    videoWatchSec:99,videosShown:99,videosSkipped:99,voicelinesHeard:99,voiceoverSec:99,subliminalsHeard:99}}
                """;
            w.HandleMessage(end);
            w.HandleMessage(end);
            Assert.Equal(before.Runs + 1, totals.Runs);
            Assert.Equal(before.VideoWatchSec + 3.5, totals.VideoWatchSec);
            Assert.Equal(before.VideosShown + 1, totals.VideosShown);
            Assert.Equal(before.VideosSkipped, totals.VideosSkipped);
            Assert.Equal(before.VoicelinesHeard + 1, totals.VoicelinesHeard);
            Assert.Equal(before.VoiceoverSec + 2.5, totals.VoiceoverSec);
            Assert.Equal(before.SubliminalsHeard + 1, totals.SubliminalsHeard);

            w.HandleMessage("{type:'run-started'}");
            w.HandleMessage(end);
            Assert.Equal(before.Runs + 2, totals.Runs);
            Assert.Equal(before.VideoWatchSec + 3.5, totals.VideoWatchSec);
            Assert.Equal(before.VideosShown + 1, totals.VideosShown);
            Assert.Equal(before.VoicelinesHeard + 1, totals.VoicelinesHeard);
            Assert.Equal(before.SubliminalsHeard + 1, totals.SubliminalsHeard);
            w.Close();
        }
        finally { (CoreEngine.Video, EffectPayload.Firer) = (oldVideo, oldFirer); }
    });
}
