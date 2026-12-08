using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Avalonia.Platform.Deeper;
using ConditioningControlPanel.Avalonia.Views.Deeper;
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
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        try
        {
            player.Show();
            player.OpenLocalMediaFile(mediaPath);
            for (int i = 0; i < 500 && !audio.Playing; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
            Assert.True(audio.Playing);

            player.LoadEnhancementFromMemory(new Enhancement
            {
                MediaType = MediaTypes.Audio,
                MediaSource = "*",
                Metadata = new EnhancementMetadata { Name = "Player Complete", Featured = true },
            }, "test");

            tick.Invoke(player, new object?[] { null, EventArgs.Empty });
            audio.PositionSeconds = 19.5;
            tick.Invoke(player, new object?[] { null, EventArgs.Empty });

            Assert.Equal(1, engine.Progress.EnhancementsPlayed);
            Assert.Contains("going_deeper", engine.Progress.UnlockedAchievements);
            Assert.Contains("directors_cut", engine.Progress.UnlockedAchievements);
        }
        finally
        {
            player.Close();
            DeeperLocalAudio.Open = oldOpen;
            App.Achievements = oldAchievements;
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    });
}
