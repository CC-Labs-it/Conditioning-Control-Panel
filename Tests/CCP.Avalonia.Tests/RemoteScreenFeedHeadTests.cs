using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Remote;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Headless Avalonia proof for the three RemoteScreenFeed gaps in shell-remote-control:
/// lock card snapshot (cleared on close/panic), bubble count N/answer, and local video duration.</summary>
public sealed class RemoteScreenFeedHeadTests
{
    private static void EnsureApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private sealed class StillTime : TimeProvider, ITimer
    {
        public override ITimer CreateTimer(TimerCallback cb, object? state, TimeSpan due, TimeSpan period) => this;
        public bool Change(TimeSpan due, TimeSpan period) => true;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakePlayback : IMandatoryPlayback
    {
        public long Time { get; set; }
        public long Length { get; set; }
        public bool IsPlaying => !Paused && !Stopped;
        public bool IsSeekable => true;
        public bool HasVideo => true;
        public bool Paused, Stopped;
        public void SetPause(bool paused) => Paused = paused;
        public void Stop() => Stopped = true;
        public void Dispose() { }
    }

    [Fact]
    public Task LockCard_snapshot_tracks_typing_typos_repeats_and_clears_on_close_and_panic() =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            EnsureApp();
            var s = CoreSettings.Current;
            var oldResetOnTypo = s.LockCardResetOnTypo;
            var savedFill = RemoteScreenFeed.HeadFill;
            MainShellWindow? shell = null;
            try
            {
                s.LockCardResetOnTypo = false;
                // Construct without Show() to install HeadFill without starting MainShellWindow's render/animation loops.
                shell = new MainShellWindow();
                RemoteScreenFeed.Open();

                Assert.Null(LockCardWindow.RemoteSnapshot);
                Assert.Null(RemoteScreenFeed.Read().LockText);

                LockCardWindow.ShowOnAllMonitors("obey", repeats: 2, strictMode: false, isTest: true);
                Dispatcher.UIThread.RunJobs(DispatcherPriority.Send);
                var card = LockCardWindow.Primary!;
                var box = card.FindControl<TextBox>("TxtInput")!;
                box.Focus();

                var initial = RemoteScreenFeed.Read();
                Assert.Equal(("obey", 0, 0, 0), (initial.LockText, initial.LockPos, initial.LockTypos, initial.LockDone));

                card.KeyTextInput("o"); card.KeyTextInput("b"); card.KeyTextInput("x");   // typo
                Dispatcher.UIThread.RunJobs(DispatcherPriority.Send);

                var mid = RemoteScreenFeed.Read();
                Assert.Equal(("obey", 3, 1, 0), (mid.LockText, mid.LockPos, mid.LockTypos, mid.LockDone));
                var midJson = RemoteScreenState.Build(mid)["lock"]!;
                Assert.Equal(("obey", 3, 1, 0), (midJson["text"]!.Value<string>(), midJson["pos"]!.Value<int>(), midJson["typos"]!.Value<int>(), midJson["done"]!.Value<int>()));

                // Clear the box and finish repeat 1 of 2.
                box.Text = "";
                Dispatcher.UIThread.RunJobs(DispatcherPriority.Send);
                foreach (var c in "obey") { card.KeyTextInput(c.ToString()); Dispatcher.UIThread.RunJobs(DispatcherPriority.Send); }
                var afterFirst = RemoteScreenFeed.Read();
                Assert.Equal(("obey", 0, 1, 1), (afterFirst.LockText, afterFirst.LockPos, afterFirst.LockTypos, afterFirst.LockDone));

                // Finish repeat 2 of 2: WPF keeps the card in the preview through the completion hold.
                foreach (var c in "obey") { card.KeyTextInput(c.ToString()); Dispatcher.UIThread.RunJobs(DispatcherPriority.Send); }
                Assert.True(card.IsCompleted);
                var done = RemoteScreenFeed.Read();
                Assert.Equal(("obey", 0, 1, 2), (done.LockText, done.LockPos, done.LockTypos, done.LockDone));

                // Closing the completed card clears it; then prove panic (ForceCloseAll) clears snapshot.
                LockCardWindow.ForceCloseAll();
                Assert.Null(LockCardWindow.RemoteSnapshot);
                Assert.Equal(JTokenType.Null, RemoteScreenState.Build(RemoteScreenFeed.Read())["lock"]!.Type);
                LockCardWindow.ShowOnAllMonitors("good girl", repeats: 1, strictMode: true, isTest: true);
                Dispatcher.UIThread.RunJobs(DispatcherPriority.Send);
                Assert.Equal("good girl", RemoteScreenFeed.Read().LockText);
                LockCardWindow.ForceCloseAll();
                Assert.Null(LockCardWindow.RemoteSnapshot);
                Assert.Null(RemoteScreenFeed.Read().LockText);

                // Prove normal window close clears snapshot too.
                LockCardWindow.ShowOnAllMonitors("focus", repeats: 1, strictMode: false, isTest: true);
                Dispatcher.UIThread.RunJobs(DispatcherPriority.Send);
                Assert.Equal("focus", RemoteScreenFeed.Read().LockText);
                LockCardWindow.Primary!.Close();
                Dispatcher.UIThread.RunJobs(DispatcherPriority.Send);
                Assert.Null(LockCardWindow.RemoteSnapshot);
                Assert.Null(RemoteScreenFeed.Read().LockText);
            }
            finally
            {
                LockCardWindow.ForceCloseAll(); RemoteScreenFeed.Close(); shell?.Close();
                RemoteScreenFeed.HeadFill = savedFill; s.LockCardResetOnTypo = oldResetOnTypo;
            }
            return Task.CompletedTask;
        });

    [Fact]
    public Task BubbleCountResultWindow_captures_count_n_and_answer_into_screen_feed() =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            EnsureApp();
            var s = CoreSettings.Current;
            var saved = (s.BubbleCountStrictLock, s.DualMonitorEnabled, CoreEngine.BubbleCount, RemoteScreenFeed.Now);
            var now = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
            var scheduler = new BubbleCountScheduler(new ResultForwardingHost(), new StillTime(), () => new[] { "/v/clip.mp4" });
            try
            {
                s.BubbleCountStrictLock = false;
                s.DualMonitorEnabled = false;
                CoreEngine.BubbleCount = scheduler;
                RemoteScreenFeed.Now = () => now;
                RemoteScreenFeed.Open();

                scheduler.Trigger(forceTest: true);
                Assert.True(scheduler.IsBusy);
                bool? deferredOutcome = null;
                BubbleCountResultWindow.ShowOnAllMonitors(correctAnswer: 14, strictMode: true, onComplete: ok => deferredOutcome = ok);
                Dispatcher.UIThread.RunJobs(DispatcherPriority.Send);
                var win = BubbleCountResultWindow.OpenWindows[0];
                var box = win.FindControl<TextBox>("TxtAnswer")!;
                var submit = win.FindControl<Button>("BtnSubmit")!;

                // 3 wrong strict attempts fail the round; answers survive CompleteAll for async CompleteAfterStop.
                foreach (var guess in new[] { "9", "10", "11" })
                {
                    box.Text = guess;
                    submit.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    Dispatcher.UIThread.RunJobs(DispatcherPriority.Send);
                }

                Assert.Equal(false, deferredOutcome);
                Assert.Equal(((int?)14, (int?)11), (BubbleCountHost.Instance.LastCorrectAnswer, BubbleCountHost.Instance.LastAnswer));
                scheduler.OnComplete(deferredOutcome!.Value);
                var inputs = RemoteScreenFeed.Read();
                Assert.Equal((false, (int?)14, (int?)11), (inputs.CountRight, inputs.CountN, inputs.CountAnswer));
                var countJson = RemoteScreenState.Build(inputs)["count"]!;
                Assert.Equal((14, 11, false), (countJson["n"]!.Value<int>(), countJson["answer"]!.Value<int>(), countJson["right"]!.Value<bool>()));

                // New round clears prior answers (as BubbleCountWindow.ShowOnAllMonitors does), so early Esc leaks nothing.
                BubbleCountResultWindow.ClearLastAnswers();
                scheduler.Trigger(forceTest: true);
                scheduler.OnComplete(false);
                var round2 = RemoteScreenFeed.Read();
                Assert.Equal((false, (int?)null, (int?)null), (round2.CountRight, round2.CountN, round2.CountAnswer));

                // Expiry clears the screen feed count fields.
                now = now.AddSeconds(21);
                var expired = RemoteScreenFeed.Read();
                Assert.Equal(((bool?)null, (int?)null, (int?)null), (expired.CountRight, expired.CountN, expired.CountAnswer));
            }
            finally
            {
                BubbleCountResultWindow.ForceCloseAll(); scheduler.ForceCleanup(); scheduler.Dispose(); RemoteScreenFeed.Close();
                (s.BubbleCountStrictLock, s.DualMonitorEnabled, CoreEngine.BubbleCount, RemoteScreenFeed.Now) = saved;
            }
            return Task.CompletedTask;
        });

    private sealed class ResultForwardingHost : IBubbleCountHost
    {
        public double LastVideoDurationSeconds => 60;
        public int? LastCorrectAnswer => BubbleCountHost.Instance.LastCorrectAnswer;
        public int? LastAnswer => BubbleCountHost.Instance.LastAnswer;
        public void Show(string path, int difficulty, bool strict, Action<bool> onComplete) { }
        public void ShowMessage(string text, int ms, Action then) => then();
        public void CloseAll() => BubbleCountResultWindow.ForceCloseAll();
    }

    [Fact]
    public Task MandatoryVideoOverlay_exposes_primary_duration_into_screen_feed() =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            EnsureApp();
            var s = CoreSettings.Current;
            var saved = (s.MandatoryVideoFloating, s.AudioDuckingEnabled, s.GentleVisuals, s.StrictLockEnabled,
                s.AttentionChecksEnabled, s.VideoMaxDurationSeconds, CoreEngine.Video);
            var playback = new FakePlayback { Length = 75_000 };
            var overlay = new MandatoryVideoOverlay(() => playback);
            overlay.Scheduler = new MandatoryVideoScheduler(overlay, new StillTime(), () => new[] { "/v/clip.mp4" });
            try
            {
                (s.MandatoryVideoFloating, s.AudioDuckingEnabled, s.GentleVisuals, s.StrictLockEnabled,
                    s.AttentionChecksEnabled, s.VideoMaxDurationSeconds) = (false, false, false, false, false, 0);
                CoreEngine.Video = overlay.Scheduler;
                RemoteScreenFeed.Open();

                Assert.Equal(0, overlay.GetPrimaryDurationSeconds());
                Assert.True(overlay.Scheduler.Trigger(userInitiated: true));
                overlay.Show("/v/clip.mp4", strict: false);

                // Works from both UI thread and a background poll thread.
                Assert.Equal(75.0, overlay.GetPrimaryDurationSeconds());
                var bgDur = await Task.Run(() => overlay.GetPrimaryDurationSeconds());
                Assert.Equal(75.0, bgDur);

                var inputs = RemoteScreenFeed.Read();
                Assert.Equal("local", inputs.VideoKind);
                Assert.Equal(75_000, inputs.VideoDurationMs);
                var videoJson = RemoteScreenState.Build(inputs)["video"]!;
                Assert.Equal("local", videoJson["kind"]!.Value<string>());
                Assert.Equal(75_000, videoJson["dur_ms"]!.Value<long>());

                // After teardown/panic, duration resets to 0 and video leaves the preview.
                overlay.Scheduler.ForceCleanup();
                Assert.Equal(0, overlay.GetPrimaryDurationSeconds());
                var ended = RemoteScreenFeed.Read();
                Assert.Null(ended.VideoKind);
                Assert.Null(ended.VideoDurationMs);
            }
            finally
            {
                overlay.Scheduler.ForceCleanup();
                overlay.CloseAll();
                overlay.Scheduler.Dispose();
                RemoteScreenFeed.Close();
                (s.MandatoryVideoFloating, s.AudioDuckingEnabled, s.GentleVisuals, s.StrictLockEnabled,
                    s.AttentionChecksEnabled, s.VideoMaxDurationSeconds, CoreEngine.Video) = saved;
            }
        });
}
