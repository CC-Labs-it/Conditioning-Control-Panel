using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.Haptics;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    private sealed class DtrhReplayHost : IMandatoryVideoHost
    {
        public int FloatingLimit => 1;
        public int FloatingUp => 0;
        public double WatchedSeconds { get; set; }
        public double DurationSeconds { get; set; }
        public Action? PendingMessageThen { get; private set; }
        public List<AttentionVerdict> Verdicts { get; } = new();

        public void Show(string path, bool strict) { }
        public double GetPrimaryDurationSeconds() => DurationSeconds;
        public double CloseAll() { DurationSeconds = 0; return WatchedSeconds; }
        public void ShowMessage(AttentionVerdict verdict, int ms, Action then)
        {
            Verdicts.Add(verdict);
            PendingMessageThen = then;
        }
    }

    private sealed class DtrhManualClock : TimeProvider
    {
        private readonly List<ManualTimer> _timers = new();
        private DateTimeOffset _utc = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _utc;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var t = new ManualTimer(this, callback, state);
            _timers.Add(t);
            t.Change(dueTime, period);
            return t;
        }

        public void Advance(TimeSpan delta)
        {
            _utc += delta;
            foreach (var t in _timers.ToArray())
            {
                if (!t.Disposed && t.Due <= _utc)
                {
                    t.Due = DateTimeOffset.MaxValue;
                    t.Fire();
                }
            }
        }

        private sealed class ManualTimer(DtrhManualClock clock, TimerCallback callback, object? state) : ITimer
        {
            public DateTimeOffset Due = DateTimeOffset.MaxValue;
            public bool Disposed;
            public void Fire() => callback(state);
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (Disposed) return false;
                Due = dueTime == Timeout.InfiniteTimeSpan ? DateTimeOffset.MaxValue : clock._utc + dueTime;
                return true;
            }
            public void Dispose() => Disposed = true;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    [Fact]
    public void Dtrh_SessionStats_TracksVideosSkippedFromWatchRatioAndResetsPerRun() => RunDtrh(lab: true, (_, _, _, _) =>
    {
        var totals = DtrhSessionStatsStore.Record(new JObject(), "Gentle");
        var before = (totals.Runs, totals.VideoWatchSec, totals.VideosSkipped);
        var infoField = typeof(CoreProgression).GetField("VideoWatchInfoCredited", BindingFlags.Static | BindingFlags.NonPublic)!;
        try
        {
            var w = GameWindow.Launch("dtrh")!;
            w.HandleMessage("{type:'ready'}");
            // Outside an active run, neither watched seconds nor skipped count are recorded.
            CoreProgression.TrackVideoWatched(5, 60);

            w.HandleMessage("{type:'run-started'}");
            CoreProgression.TrackVideoWatched(53.9, 60);  // < 90% -> skipped
            CoreProgression.TrackVideoWatched(54.0, 60);  // == 90% -> not skipped
            CoreProgression.TrackVideoWatched(10.0, 0);   // unknown duration -> not skipped

            const string end = "{type:'run-ended',abandoned:true,score:100,durationSec:60,sessionStats:{videosSkipped:99}}";
            w.HandleMessage(end);
            Assert.Equal(before.Runs + 1, totals.Runs);
            Assert.Equal(before.VideoWatchSec + 53.9 + 54.0 + 10.0, totals.VideoWatchSec, 3);
            Assert.Equal(before.VideosSkipped + 1, totals.VideosSkipped);

            // Second run resets per-run skip counter cleanly.
            w.HandleMessage("{type:'run-started'}");
            w.HandleMessage(end);
            Assert.Equal(before.Runs + 2, totals.Runs);
            Assert.Equal(before.VideosSkipped + 1, totals.VideosSkipped);

            w.Close();
            Assert.Null(infoField.GetValue(null));
        }
        finally
        {
            // Ensure no leftover test subscription if RunDtrh tore down early.
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dtrh_AttentionReplayHoldsVideoCoveringAndPageStateUntilMercyOrAbort(bool abortReplay) => RunDtrh(lab: true, (_, _, _, _) =>
    {
        var s = CoreSettings.Current;
        var oldSettings = (s.MandatoryVideosEnabled, s.VideosPerHour, s.StrictLockEnabled, s.FlashEnabled,
            s.AttentionChecksEnabled, s.MandatoryVideoReplayAfterFailedCheck, s.MercySystemEnabled, s.MercyAfterFails);
        var oldVideo = CoreEngine.Video;
        var oldCheck = CoreProgression.TrackAttentionCheckProvider;
        CoreProgression.TrackAttentionCheckProvider = _ => { };
        (s.MandatoryVideosEnabled, s.VideosPerHour, s.StrictLockEnabled, s.FlashEnabled) = (true, 20, false, false);
        (s.AttentionChecksEnabled, s.MandatoryVideoReplayAfterFailedCheck, s.MercySystemEnabled, s.MercyAfterFails) = (true, true, true, 2);

        var clock = new DtrhManualClock();
        var host = new DtrhReplayHost { WatchedSeconds = 12.0, DurationSeconds = 60.0 };
        var clips = new[] { "/v/first.mp4", "/v/second.mp4" };
        var video = new MandatoryVideoScheduler(host, clock, () => clips);
        FieldInfo VideoField(string name) => typeof(MandatoryVideoScheduler).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

        try
        {
            CoreEngine.Video = video;
            var w = GameWindow.Launch("dtrh")!;
            var states = new List<bool>();
            w.Posted += json =>
            {
                var m = JObject.Parse(json);
                if ((string?)m["type"] == "payload-state" && (string?)m["kind"] == "video")
                    states.Add((bool)m["on"]!);
            };

            w.HandleMessage("{type:'ready'}");
            w.HandleMessage("{type:'run-started'}");

            // Clip 1 starts: covering + page state on.
            Assert.True(video.Trigger());
            clock.Advance(MandatoryVideoScheduler.PreRoll);
            Dispatcher.UIThread.RunJobs();
            Assert.True(DtrhHapticDirector.Snapshot.VideoCovering);
            Assert.Equal(new[] { true }, states);

            // Fail attention check: non-mercy replay holds VideoCovering and payload-state on=true across VideoEnded.
            var focusProbe = MoveFocusOffWeb(w, w.Web);
            video.NoteSpawn();
            video.Ended();
            Dispatcher.UIThread.RunJobs();
            Assert.True(video.AttentionReplayPending);
            Assert.True(DtrhHapticDirector.Snapshot.VideoCovering);
            Assert.Equal(new[] { true }, states);

            if (abortReplay)
            {
                // Aborting the pending replay releases covering, page state, and restores web focus.
                video.ForceCleanup();
                Dispatcher.UIThread.RunJobs();
                Assert.False(video.AttentionReplayPending);
                Assert.False(DtrhHapticDirector.Snapshot.VideoCovering);
                Assert.Equal(new[] { true, false }, states);
                Assert.True(w.Web.IsFocused);
            }
            else
            {
                // Verdict card completes and replay clip starts: VideosShown increments for clip 2 without dropping hold.
                host.DurationSeconds = 40.0;
                host.WatchedSeconds = 38.0;
                host.PendingMessageThen!();
                clock.Advance(MandatoryVideoScheduler.PreRoll);
                Dispatcher.UIThread.RunJobs();
                Assert.False(video.AttentionReplayPending);
                Assert.True(DtrhHapticDirector.Snapshot.VideoCovering);
                Assert.Equal(new[] { true, true }, states);

                // Second fail hits mercy: VideoEnded fires without AttentionReplayPending and releases cleanly.
                Assert.True(focusProbe.Focus());
                Assert.False(w.Web.IsFocused);
                video.NoteSpawn();
                video.Ended();
                Dispatcher.UIThread.RunJobs();
                Assert.False(video.AttentionReplayPending);
                Assert.False(DtrhHapticDirector.Snapshot.VideoCovering);
                Assert.Equal(new[] { true, true, false }, states);
                Assert.True(w.Web.IsFocused);
                host.PendingMessageThen!();
            }

            // Telemetry reflects both clips (clip 1 skipped at 12/60 < 0.90; clip 2 not skipped in mercy branch at 38/40 >= 0.90).
            var totals = DtrhSessionStatsStore.Record(new JObject(), "Gentle");
            var beforeShown = totals.VideosShown;
            var beforeSkipped = totals.VideosSkipped;
            w.HandleMessage("{type:'run-ended',abandoned:true,score:50,durationSec:60}");
            Assert.Equal(beforeShown + (abortReplay ? 1 : 2), totals.VideosShown);
            Assert.Equal(beforeSkipped + 1, totals.VideosSkipped);

            w.Close();
            Assert.Null(VideoField("VideoStarted").GetValue(video));
            Assert.Null(VideoField("VideoEnded").GetValue(video));
            Assert.Null(VideoField("VideoSequenceAborted").GetValue(video));
        }
        finally
        {
            video.Stop();
            if (DtrhHapticDirector.Snapshot.Active) DtrhHapticDirector.OnClosed();
            CoreEngine.Video = oldVideo;
            CoreProgression.TrackAttentionCheckProvider = oldCheck;
            (s.MandatoryVideosEnabled, s.VideosPerHour, s.StrictLockEnabled, s.FlashEnabled,
                s.AttentionChecksEnabled, s.MandatoryVideoReplayAfterFailedCheck, s.MercySystemEnabled, s.MercyAfterFails) = oldSettings;
        }
    });
}
