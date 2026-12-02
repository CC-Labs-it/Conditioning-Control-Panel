using System;
using System.Reflection;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Overlays;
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
        var settings = CoreSettings.Current;
        var old = (CoreEngine.Video, CoreAudio.PlayStoppableProvider, settings.SubAudioEnabled,
            settings.SubAudioMuted, settings.AudioDuckingEnabled);
        var video = new MandatoryVideoScheduler(null!);
        var videoStarted = typeof(MandatoryVideoScheduler).GetField("VideoStarted", BindingFlags.Instance | BindingFlags.NonPublic)!;
        try
        {
            CoreEngine.Video = video;
            (settings.SubAudioEnabled, settings.SubAudioMuted, settings.AudioDuckingEnabled) = (true, false, false);
            int whispers = 0;
            CoreAudio.PlayStoppableProvider = (_, _, tag, started, _) =>
            {
                if (tag == "whisper") whispers++;
                started?.Invoke(TimeSpan.FromSeconds(1));
                return () => { };
            };

            var w = GameWindow.Launch("dtrh")!;
            w.HandleMessage("{type:'ready'}");
            CoreProgression.TrackVideoWatched(9);
            SubliminalWhisperShow.PlayTriggerAudio("freeze");
            w.HandleMessage("{type:'run-started'}");
            Assert.IsType<Action>(videoStarted.GetValue(video)).Invoke();
            CoreProgression.TrackVideoWatched(3.5);
            SubliminalWhisperShow.PlayTriggerAudio("freeze");
            Assert.Equal(2, whispers);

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
            Assert.Equal(before.VoicelinesHeard, totals.VoicelinesHeard);
            Assert.Equal(before.VoiceoverSec, totals.VoiceoverSec);
            Assert.Equal(before.SubliminalsHeard + 1, totals.SubliminalsHeard);

            w.HandleMessage("{type:'run-started'}");
            w.HandleMessage(end);
            Assert.Equal(before.Runs + 2, totals.Runs);
            Assert.Equal(before.VideoWatchSec + 3.5, totals.VideoWatchSec);
            Assert.Equal(before.VideosShown + 1, totals.VideosShown);
            Assert.Equal(before.SubliminalsHeard + 1, totals.SubliminalsHeard);
            w.Close();
        }
        finally
        {
            SubliminalWhisperShow.StopAll();
            (CoreEngine.Video, CoreAudio.PlayStoppableProvider, settings.SubAudioEnabled,
                settings.SubAudioMuted, settings.AudioDuckingEnabled) = old;
        }
    });
}
