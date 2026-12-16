using System;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Remote;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Core RemoteScreenFeed parity for WPF RemoteControlService.Screen.cs:142-148,202-217:
/// bubble count N/answer (with 20 s window and close/reset clear) and local video duration.</summary>
public sealed class RemoteScreenFeedTests
{
    private sealed class StillTime : TimeProvider, ITimer
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan due, TimeSpan period) => this;
        public bool Change(TimeSpan due, TimeSpan period) => true;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class CountHost : IBubbleCountHost
    {
        public double LastVideoDurationSeconds => 60;
        public int? LastCorrectAnswer { get; set; }
        public int? LastAnswer { get; set; }
        public Action<bool>? OnComplete { get; private set; }
        public void Show(string path, int difficulty, bool strict, Action<bool> onComplete) => OnComplete = onComplete;
        public void ShowMessage(string text, int ms, Action then) => then();
        public void CloseAll() { }
    }

    private sealed class VideoHost : IMandatoryVideoHost
    {
        public double DurationSeconds { get; set; }
        public int FloatingLimit => 1;
        public int FloatingUp => 0;
        public void Show(string path, bool strict) { }
        public double CloseAll() => 0;
        public double GetPrimaryDurationSeconds() => DurationSeconds;
        public void ShowMessage(AttentionVerdict verdict, int ms, Action then) => then();
    }

    [Fact]
    public void CountEnded_emits_count_n_and_answer_until_window_expires_and_clears_on_close()
    {
        var savedNow = RemoteScreenFeed.Now;
        var savedBubble = CoreEngine.BubbleCount;
        var savedSettings = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        settings.Current.BubbleCountStrictLock = false;
        var host = new CountHost { LastCorrectAnswer = 14, LastAnswer = 11 };
        using var scheduler = new BubbleCountScheduler(host, new StillTime(), () => new[] { "/v/clip.mp4" });
        try
        {
            CoreSettings.ServiceProvider = () => settings;
            CoreEngine.BubbleCount = scheduler;
            var now = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
            RemoteScreenFeed.Now = () => now;
            RemoteScreenFeed.Open();

            // Start a game so IsBusy is true, then complete through the scheduler.
            scheduler.Trigger(forceTest: true);
            Assert.True(scheduler.IsBusy);
            var busy = RemoteScreenFeed.Read();
            Assert.True(busy.CountActive);
            Assert.Null(busy.CountN);
            Assert.Null(busy.CountAnswer);

            scheduler.OnComplete(false);
            var afterWrong = RemoteScreenFeed.Read();
            Assert.False(afterWrong.CountActive);
            Assert.Equal(false, afterWrong.CountRight);
            Assert.Equal(14, afterWrong.CountN);
            Assert.Equal(11, afterWrong.CountAnswer);
            var screen = RemoteScreenState.Build(afterWrong);
            Assert.Equal(14, screen["count"]!["n"]!.Value<int>());
            Assert.Equal(11, screen["count"]!["answer"]!.Value<int>());
            Assert.False(screen["count"]!["right"]!.Value<bool>());

            // Past CountResultShownSeconds (20 s): cleared from preview.
            now = now.AddSeconds(21);
            var expired = RemoteScreenFeed.Read();
            Assert.Null(expired.CountRight);
            Assert.Null(expired.CountN);
            Assert.Null(expired.CountAnswer);
            Assert.Equal(JTokenType.Null, RemoteScreenState.Build(expired)["count"]!.Type);

            // A fresh right result appears, then Close() clears it and drops notes while closed.
            RemoteScreenFeed.CountEnded(true, countN: 9, countAnswer: 9);
            var right = RemoteScreenFeed.Read();
            Assert.Equal(true, right.CountRight);
            Assert.Equal(9, right.CountN);
            Assert.Equal(9, right.CountAnswer);

            RemoteScreenFeed.Close();
            var closed = RemoteScreenFeed.Read();
            Assert.Null(closed.CountRight);
            Assert.Null(closed.CountN);
            Assert.Null(closed.CountAnswer);

            RemoteScreenFeed.CountEnded(true, countN: 5, countAnswer: 5);
            Assert.Null(RemoteScreenFeed.Read().CountN);
        }
        finally
        {
            RemoteScreenFeed.Close();
            RemoteScreenFeed.Now = savedNow;
            CoreEngine.BubbleCount = savedBubble;
            CoreSettings.ServiceProvider = savedSettings;
        }
    }

    [Fact]
    public void Local_video_duration_populates_dur_ms_only_for_local_positive_duration()
    {
        var savedVideo = CoreEngine.Video;
        var savedFill = RemoteScreenFeed.HeadFill;
        var savedSettings = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        var host = new VideoHost { DurationSeconds = 42.5 };
        using var scheduler = new MandatoryVideoScheduler(host, new StillTime(), () => new[] { "/v/clip.mp4" });
        try
        {
            CoreSettings.ServiceProvider = () => settings;
            CoreEngine.Video = scheduler;
            RemoteScreenFeed.HeadFill = null;
            RemoteScreenFeed.Open();

            Assert.True(scheduler.Trigger(userInitiated: true));
            Assert.True(scheduler.IsPlaying);

            var local = RemoteScreenFeed.Read();
            Assert.Equal("local", local.VideoKind);
            Assert.Equal(42_500, local.VideoDurationMs);
            var screen = RemoteScreenState.Build(local);
            Assert.Equal("local", screen["video"]!["kind"]!.Value<string>());
            Assert.Equal(42_500, screen["video"]!["dur_ms"]!.Value<long>());

            // Non-positive or non-finite durations omit dur_ms.
            host.DurationSeconds = 0;
            Assert.Null(RemoteScreenFeed.Read().VideoDurationMs);
            host.DurationSeconds = double.NaN;
            Assert.Null(RemoteScreenFeed.Read().VideoDurationMs);

            // Web video never reads local video duration even if host retains a positive value.
            host.DurationSeconds = 99;
            scheduler.ForceCleanup();
            Assert.False(scheduler.IsPlaying);
            RemoteScreenFeed.HeadFill = i => { if (i.VideoKind == null) i.VideoKind = "web"; };
            var web = RemoteScreenFeed.Read();
            Assert.Equal("web", web.VideoKind);
            Assert.Null(web.VideoDurationMs);
            Assert.Equal(JTokenType.Null, RemoteScreenState.Build(web)["video"]!["dur_ms"]!.Type);
        }
        finally
        {
            scheduler.ForceCleanup();
            RemoteScreenFeed.Close();
            RemoteScreenFeed.HeadFill = savedFill;
            CoreEngine.Video = savedVideo;
            CoreSettings.ServiceProvider = savedSettings;
        }
    }
}
