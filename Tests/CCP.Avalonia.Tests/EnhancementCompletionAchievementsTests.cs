using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Avalonia.Platform.Deeper;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Deeper;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>N23 (views-deeper-enhancement-player): WPF GamificationBridge.cs:83,191,658-679
/// completion achievements wired through EnhancementHostService.EnhancementCompleted with clean unsubscribe.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class EnhancementCompletionAchievementsTests
{
    private sealed class FakeTimeSource(double duration) : IPlaybackTimeSource
    {
        private double _current;
        public event Action<double>? PlaybackTimeChanged;
        public bool IsPlaying { get; set; } = true;
        public double GetCurrentTimeSeconds() => _current;
        public double GetDurationSeconds() => duration;
        public PlaybackRect GetVideoRect() => PlaybackRect.Empty;
        public void Seek(double seconds) => _current = seconds;
        public void Pause() => IsPlaying = false;
        public void Play() => IsPlaying = true;
        public void Advance(double seconds)
        {
            _current = seconds;
            PlaybackTimeChanged?.Invoke(seconds);
        }
    }

    private sealed class FakeAudio(double duration) : IDeeperLocalAudio
    {
        public double PositionSeconds { get; set; }
        public double DurationSeconds => duration;
        public double? PlaybackDurationSeconds => duration;
        public int Volume { get; set; }
        public bool Playing;
        public event Action? Ended;
        public event Action? Failed;
        public void Play() => Playing = true;
        public void Pause() => Playing = false;
        public void Dispose() { }
    }

    private sealed class NoopDispatcher : IActionDispatcher
    {
        public Task DispatchAsync(EnhancementAction action, EnhancementDispatchContext context, CancellationToken token = default)
            => Task.CompletedTask;
    }

    private sealed class FakeWebcam : IEnhancementWebcam
    {
        public event Action<double, double>? OnGazeMove;
        public event Action? OnBlink;
        public event Action? OnMouthOpen;
        public event Action? OnFaceLost;
        public event Action? OnFaceFound;
        public void FireBlink() => OnBlink?.Invoke();
    }

    private static (AchievementEngine Engine, string Dir) TempAchievements()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ccp-n23-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var engine = new AchievementEngine(new AchievementStore(Path.Combine(dir, "achievements.json")))
        {
            SuppressPopups = true,
        };
        return (engine, dir);
    }

    [Fact]
    public void HostCompletion_CreditsCounterAndUnlocksAndStopsAfterUnsubscribe() => AvaloniaTestDispatcher.Run(() =>
    {
        var (engine, dir) = TempAchievements();
        var oldAchievements = App.Achievements;
        App.Achievements = engine;
        try
        {
            using var host = new EnhancementHostService();
            using var sub = App.WatchEnhancementCompletions(host);

            var enh = new Enhancement
            {
                MediaType = MediaTypes.Video,
                MediaSource = "*",
                Metadata = new EnhancementMetadata { Name = "Featured Run", Featured = true },
                Rules =
                {
                    new EnhancementRule
                    {
                        Trigger = new BlinkDetectedTrigger(),
                        Action = new PlayAudioAction { Path = "ping.mp3" },
                    },
                },
            };
            var webcam = new FakeWebcam();
            var source = new FakeTimeSource(duration: 20);
            Assert.True(host.LoadFromMemory(enh, "mem"));
            Assert.True(host.Bind(source, dispatcher: new NoopDispatcher(), webcam: webcam));

            source.Advance(1.0);
            webcam.FireBlink();
            source.Advance(19.5); // within 0.75 s of end -> natural completion

            Assert.Equal(1, engine.Progress.EnhancementsPlayed);
            Assert.Contains("going_deeper", engine.Progress.UnlockedAchievements);
            Assert.Contains("directors_cut", engine.Progress.UnlockedAchievements);
            Assert.Contains("wired_in", engine.Progress.UnlockedAchievements);
            Assert.Contains("dont_look_away", engine.Progress.UnlockedAchievements);
            Assert.DoesNotContain("down_the_rabbit_hole", engine.Progress.UnlockedAchievements);
            Assert.DoesNotContain("on_rails", engine.Progress.UnlockedAchievements);

            // Second completion with no new unlock marks progress dirty for autosave.
            var source2 = new FakeTimeSource(duration: 20);
            Assert.True(host.Bind(source2, dispatcher: new NoopDispatcher(), webcam: webcam));
            source2.Advance(19.5);
            Assert.Equal(2, engine.Progress.EnhancementsPlayed);
            Assert.True(engine.IsDirty);

            // Unsubscribe via handle: subsequent completions on the same host must not fire.
            sub.Dispose();
            var source3 = new FakeTimeSource(duration: 20);
            Assert.True(host.Bind(source3, dispatcher: new NoopDispatcher(), webcam: webcam));
            source3.Advance(19.5);

            Assert.Equal(2, engine.Progress.EnhancementsPlayed);
        }
        finally
        {
            App.Achievements = oldAchievements;
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    });

    [Fact]
    public void OnEnhancementCompleted_UnlocksDownTheRabbitHoleAt25AndOnRailsAt5TriggerTypes() => AvaloniaTestDispatcher.Run(() =>
    {
        var (engine, dir) = TempAchievements();
        var oldAchievements = App.Achievements;
        App.Achievements = engine;
        try
        {
            engine.Progress.EnhancementsPlayed = AchievementRules.DownTheRabbitHolePlays - 1;
            App.OnEnhancementCompleted(null, new EnhancementCompletedEventArgs(
                id: "multi", featured: false,
                distinctTriggerTypes: AchievementRules.OnRailsTriggerTypes,
                webcamTriggerUsed: false, gazeHeldFull: false));

            Assert.Equal(AchievementRules.DownTheRabbitHolePlays, engine.Progress.EnhancementsPlayed);
            Assert.Contains("going_deeper", engine.Progress.UnlockedAchievements);
            Assert.Contains("down_the_rabbit_hole", engine.Progress.UnlockedAchievements);
            Assert.Contains("on_rails", engine.Progress.UnlockedAchievements);
            Assert.DoesNotContain("directors_cut", engine.Progress.UnlockedAchievements);
            Assert.DoesNotContain("wired_in", engine.Progress.UnlockedAchievements);
            Assert.DoesNotContain("dont_look_away", engine.Progress.UnlockedAchievements);
        }
        finally
        {
            App.Achievements = oldAchievements;
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    });

    [Fact]
    public Task PlayerWindow_NaturalCompletionCreditsAchievementsAndTeardownUnsubscribes() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var (engine, dir) = TempAchievements();
        var oldAchievements = App.Achievements;
        var oldOpen = DeeperLocalAudio.Open;
        var audio = new FakeAudio(duration: 20);
        var mediaPath = Path.Combine(dir, "clip.mp3");
        File.WriteAllBytes(mediaPath, new byte[16]);
        DeeperLocalAudio.Open = _ => Task.FromResult<IDeeperLocalAudio?>(audio);
        App.Achievements = engine;

        var player = new EnhancementPlayerWindow(null, null) { PlayerDispatcherFactory = () => new NoopDispatcher() };
        var tick = typeof(EnhancementPlayerWindow).GetMethod("UiTimer_Tick",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        var hostField = typeof(EnhancementPlayerWindow).GetField("_deeperHost",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        var subField = typeof(EnhancementPlayerWindow).GetField("_deeperAchievements",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        var closed = false;
        try
        {
            player.Show();
            player.OpenLocalMediaFile(mediaPath);
            for (int i = 0; i < 500 && !audio.Playing; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
            Assert.True(audio.Playing);

            var enh = new Enhancement
            {
                MediaType = MediaTypes.Audio,
                MediaSource = "*",
                Metadata = new EnhancementMetadata { Name = "Player Complete", Featured = true },
            };
            player.LoadEnhancementFromMemory(enh, "test");

            tick.Invoke(player, new object?[] { null, EventArgs.Empty });
            var host = Assert.IsType<EnhancementHostService>(hostField.GetValue(player));
            audio.PositionSeconds = 19.5;
            tick.Invoke(player, new object?[] { null, EventArgs.Empty });

            Assert.Equal(1, engine.Progress.EnhancementsPlayed);
            Assert.Contains("going_deeper", engine.Progress.UnlockedAchievements);
            Assert.Contains("directors_cut", engine.Progress.UnlockedAchievements);

            // Closing the player must dispose the host and unsubscribe EnhancementCompleted.
            player.Close();
            closed = true;
            Assert.Null(hostField.GetValue(player));
            Assert.Null(subField.GetValue(player));

            var postCloseSource = new FakeTimeSource(duration: 20);
            Assert.True(host.LoadFromMemory(enh, "after-close"));
            Assert.True(host.Bind(postCloseSource, dispatcher: new NoopDispatcher()));
            postCloseSource.Advance(19.5);
            Assert.Equal(1, engine.Progress.EnhancementsPlayed);
        }
        finally
        {
            if (!closed) player.Close();
            DeeperLocalAudio.Open = oldOpen;
            App.Achievements = oldAchievements;
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    });

    [Fact]
    public Task OnEnhancementCompleted_MarshalsBackgroundThreadToUiDispatcher() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var (engine, dir) = TempAchievements();
        var oldAchievements = App.Achievements;
        App.Achievements = engine;
        try
        {
            await Task.Run(() => App.OnEnhancementCompleted(null, new EnhancementCompletedEventArgs(
                id: "bg", featured: true, distinctTriggerTypes: 1, webcamTriggerUsed: false, gazeHeldFull: false)));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(1, engine.Progress.EnhancementsPlayed);
            Assert.Contains("going_deeper", engine.Progress.UnlockedAchievements);
            Assert.Contains("directors_cut", engine.Progress.UnlockedAchievements);
        }
        finally
        {
            App.Achievements = oldAchievements;
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    });

    [Fact]
    public Task PlayerWindow_DurationlessPanicSuppressesCreditWhileNormalCloseCredits() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var (engine, dir) = TempAchievements();
        var oldAchievements = App.Achievements;
        var oldOpen = DeeperLocalAudio.Open;
        var mediaPath = Path.Combine(dir, "stream.mp3");
        File.WriteAllBytes(mediaPath, new byte[16]);
        var tick = typeof(EnhancementPlayerWindow).GetMethod("UiTimer_Tick",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        App.Achievements = engine;

        var panicAudio = new FakeAudio(duration: 0);
        var normalAudio = new FakeAudio(duration: 0);
        var panicPlayer = new EnhancementPlayerWindow(null, null) { PlayerDispatcherFactory = () => new NoopDispatcher() };
        var normalPlayer = new EnhancementPlayerWindow(null, null) { PlayerDispatcherFactory = () => new NoopDispatcher() };
        var normalClosed = false;
        try
        {
            // 1. Panic on duration-less media (>= 60 s) must NOT credit achievements.
            DeeperLocalAudio.Open = _ => Task.FromResult<IDeeperLocalAudio?>(panicAudio);
            panicPlayer.Show();
            panicPlayer.OpenLocalMediaFile(mediaPath);
            for (int i = 0; i < 500 && !panicAudio.Playing; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
            Assert.True(panicAudio.Playing);

            panicPlayer.LoadEnhancementFromMemory(new Enhancement
            {
                MediaType = MediaTypes.Audio,
                MediaSource = "*",
                Metadata = new EnhancementMetadata { Name = "Panic Stream", Featured = true },
            }, "panic-test");

            tick.Invoke(panicPlayer, new object?[] { null, EventArgs.Empty });
            panicAudio.PositionSeconds = 65;
            tick.Invoke(panicPlayer, new object?[] { null, EventArgs.Empty });

            EnhancementPlayerWindow.PanicPauseAll();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(0, engine.Progress.EnhancementsPlayed);
            Assert.DoesNotContain("going_deeper", engine.Progress.UnlockedAchievements);
            Assert.DoesNotContain("directors_cut", engine.Progress.UnlockedAchievements);

            // 2. Intentional normal Close on duration-less media (>= 60 s) MUST still credit.
            DeeperLocalAudio.Open = _ => Task.FromResult<IDeeperLocalAudio?>(normalAudio);
            normalPlayer.Show();
            normalPlayer.OpenLocalMediaFile(mediaPath);
            for (int i = 0; i < 500 && !normalAudio.Playing; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
            Assert.True(normalAudio.Playing);

            normalPlayer.LoadEnhancementFromMemory(new Enhancement
            {
                MediaType = MediaTypes.Audio,
                MediaSource = "*",
                Metadata = new EnhancementMetadata { Name = "Normal Stream", Featured = true },
            }, "normal-test");

            tick.Invoke(normalPlayer, new object?[] { null, EventArgs.Empty });
            normalAudio.PositionSeconds = 65;
            tick.Invoke(normalPlayer, new object?[] { null, EventArgs.Empty });

            normalPlayer.Close();
            normalClosed = true;
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(1, engine.Progress.EnhancementsPlayed);
            Assert.Contains("going_deeper", engine.Progress.UnlockedAchievements);
            Assert.Contains("directors_cut", engine.Progress.UnlockedAchievements);
        }
        finally
        {
            panicPlayer.Close();
            if (!normalClosed) normalPlayer.Close();
            DeeperLocalAudio.Open = oldOpen;
            App.Achievements = oldAchievements;
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    });

    [Fact]
    public Task BrowserDiscovery_DurationlessPanicSuppressesCreditWhileNormalStopCredits() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var (engine, dir) = TempAchievements();
        var oldAchievements = App.Achievements;
        App.Achievements = engine;
        Window? host = null;
        try
        {
            var tab = new SettingsTabView { BrowserAutomaticPolling = false };
            var web = tab.FindControl<WebHost>("BrowserWebHost")!;
            host = new Window { Content = tab };
            host.Show();

            async Task BindAndAdvanceAsync(string name)
            {
                web.ScriptInvoker = script => Task.FromResult<string?>(
                    script.Contains("video-description")
                        ? "[\"ccp:https://example.org/stream.json\"]"
                        : "{\"t\":65,\"d\":0,\"paused\":false,\"rx\":0,\"ry\":0,\"rw\":1,\"rh\":1}");
                tab.BrowserDiscoveryDelay = _ => Task.CompletedTask;
                tab.BrowserDiscoveryFetch = (_, _) => Task.FromResult<Enhancement?>(new Enhancement
                {
                    MediaType = MediaTypes.Video,
                    MediaSource = "https://hypnotube.com/video/123",
                    Metadata = new EnhancementMetadata { Name = name, Creator = "test", Featured = true },
                });
                await tab.DiscoverBrowserEnhancementAsync(new Uri("https://hypnotube.com/video/123"));
                Assert.True(tab.BrowserDiscoveryHost.IsRunning);
                Assert.NotNull(tab.BrowserDiscoverySource);
                await tab.BrowserDiscoverySource!.PollAsync();
                Dispatcher.UIThread.RunJobs();
            }

            // 1. Panic path suppresses duration-less completion credit.
            await BindAndAdvanceAsync("Panic Discovery");
            tab.StopBrowserDiscoveryForPanic();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, engine.Progress.EnhancementsPlayed);
            Assert.DoesNotContain("going_deeper", engine.Progress.UnlockedAchievements);

            // 2. Engine-stop / Six-Blink Stop path (suppressCompletion: true) also suppresses credit.
            web.OnNavigationStarted(null, new WebViewNavigationStartingEventArgs { Request = new Uri("https://hypnotube.com/video/123") });
            await BindAndAdvanceAsync("Six-Blink Discovery");
            tab.StopBrowserDiscovery(suppressCompletion: true);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, engine.Progress.EnhancementsPlayed);
            Assert.DoesNotContain("going_deeper", engine.Progress.UnlockedAchievements);

            // 3. Normal stop (navigation away / close) credits duration-less completion (>= 60 s).
            await BindAndAdvanceAsync("Normal Discovery");
            tab.StopBrowserDiscovery();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, engine.Progress.EnhancementsPlayed);
            Assert.Contains("going_deeper", engine.Progress.UnlockedAchievements);
            Assert.Contains("directors_cut", engine.Progress.UnlockedAchievements);
        }
        finally
        {
            host?.Close();
            App.Achievements = oldAchievements;
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    });

    [Fact]
    public Task BrowserDiscovery_WindowCloseTearsDownTimerHostAndSubscription() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var (engine, dir) = TempAchievements();
        var oldAchievements = App.Achievements;
        App.Achievements = engine;
        var timerField = typeof(WebHostVideoTimeSource).GetField("_timer",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        Window? host = null;
        var closed = false;
        try
        {
            var tab = new SettingsTabView { BrowserAutomaticPolling = true };
            var web = tab.FindControl<WebHost>("BrowserWebHost")!;
            web.ScriptInvoker = script => Task.FromResult<string?>(
                script.Contains("video-description") ? "[\"ccp:https://example.org/close.json\"]" : "null");
            tab.BrowserDiscoveryDelay = _ => Task.CompletedTask;
            var enh = new Enhancement
            {
                MediaType = MediaTypes.Video,
                MediaSource = "https://hypnotube.com/video/456",
                Metadata = new EnhancementMetadata { Name = "Close Teardown", Creator = "test", Featured = true },
            };
            tab.BrowserDiscoveryFetch = (_, _) => Task.FromResult<Enhancement?>(enh);

            host = new Window { Content = tab };
            host.Show();
            await tab.DiscoverBrowserEnhancementAsync(new Uri("https://hypnotube.com/video/456"));

            var source = tab.BrowserDiscoverySource;
            var discoveryHost = tab.BrowserDiscoveryHost;
            Assert.NotNull(source);
            Assert.True(discoveryHost.IsRunning);
            var timer = Assert.IsType<DispatcherTimer>(timerField.GetValue(source));
            Assert.True(timer.IsEnabled);

            // Avalonia 12 Window.Close() does not fire DetachedFromVisualTree on child controls;
            // TopLevel.Closed must still stop the 100 ms timer, unload the host, and dispose achievements.
            host.Close();
            closed = true;
            Dispatcher.UIThread.RunJobs();

            Assert.Null(tab.BrowserDiscoverySource);
            Assert.False(timer.IsEnabled);
            Assert.False(discoveryHost.IsRunning);
            Assert.Null(discoveryHost.LoadedEnhancement);

            var postCloseSource = new FakeTimeSource(duration: 20);
            Assert.True(discoveryHost.LoadFromMemory(enh, "after-window-close"));
            Assert.True(discoveryHost.Bind(postCloseSource, dispatcher: new NoopDispatcher()));
            postCloseSource.Advance(19.5);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(0, engine.Progress.EnhancementsPlayed);
            Assert.DoesNotContain("going_deeper", engine.Progress.UnlockedAchievements);
        }
        finally
        {
            if (!closed) host?.Close();
            App.Achievements = oldAchievements;
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    });
}
