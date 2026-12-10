using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Season;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class WinterSoundsTests
{
    private sealed class Scope : IDisposable
    {
        private readonly Func<SettingsService?>? _oldSettings = CoreSettings.ServiceProvider;
        private readonly Func<DateTime> _oldSeasonClock = WinterSeason.Clock;
        private readonly Func<string, float, string, Action<TimeSpan>?, Action?, Action>? _oldStoppable = CoreAudio.PlayStoppableProvider;
        private readonly Action<string, float, string, Action<TimeSpan>?, Action?>? _oldOneShot = CoreAudio.PlayOneShotProvider;
        private readonly Action _oldSave = WinterAudio.SaveAction;
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "ccp-ws-" + Guid.NewGuid().ToString("N"));
        public readonly SettingsService Settings;
        public readonly List<string> Cues = new();

        public Scope(DateTime now)
        {
            Directory.CreateDirectory(_dir);
            Settings = new SettingsService(Path.Combine(_dir, "settings.json"));
            CoreSettings.ServiceProvider = () => Settings;
            WinterAudio.SaveAction = () => { };
            CoreAudio.PlayOneShotProvider = (_, _, tag, _, _) => Cues.Add(tag);
            CoreAudio.PlayStoppableProvider = (_, _, tag, _, done) => { Cues.Add(tag); done?.Invoke(); return () => { }; };
            var s = Settings.Current;
            (s.WinterLook, s.WinterSoundsMuted, s.LauncherSoundEnabled, s.MasterVolume) = (true, false, true, 80);
            WinterSeason.Clock = () => now;
            WinterSeason.SetServer(true, null, null);
        }

        public void Dispose()
        {
            WinterSeason.Clock = _oldSeasonClock;
            WinterSeason.SetServer(true, null, null);
            CoreAudio.PlayOneShotProvider = _oldOneShot;
            CoreAudio.PlayStoppableProvider = _oldStoppable;
            WinterAudio.SaveAction = _oldSave;
            CoreSettings.ServiceProvider = _oldSettings;
            try { Directory.Delete(_dir, true); } catch { }
        }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Player
    {
        public readonly List<(string Path, float Gain, string Tag)> Played = new();
        public int Stops;
        public readonly List<Action?> Finish = new();
        public void Install()
        {
            CoreAudio.PlayStoppableProvider = (path, gain, tag, _, done) =>
            {
                Played.Add((path, gain, tag));
                Finish.Add(done);
                return () => Stops++;
            };
        }
    }

    private static (WinterSounds Sounds, Player Player, string File) Make(Scope sc, Clock? clock = null)
    {
        var file = Path.GetTempFileName();
        var player = new Player();
        player.Install();
        var sounds = new WinterSounds(_ => new WinterClip([[1, 1, 1, 1]]), clock ?? new Clock(), _ => file);
        return (sounds, player, file);
    }

    // WPF 71ca8e97bb WinterSounds.PlayShot: every cue is a one-shot through the app's player with a sample gain.
    [Fact]
    public void CuesPlayThroughTheAppsOneShotPlayer()
    {
        using var sc = new Scope(new DateTime(2026, 12, 20));
        sc.Settings.Current.BubblesVolume = 50;
        var (sounds, player, file) = Make(sc);
        using (sounds)
        {
            SeasonCues.RaiseGiftOpened();
            SeasonCues.RaiseBaublePopped(0.5);
            Assert.Equal(2, player.Played.Count);
            Assert.All(player.Played, p => { Assert.Equal(file, p.Path); Assert.Equal("winter", p.Tag); });
            // Gift: -22 dBFS peak from a -1 dBFS file, times the master 80 %.
            Assert.Equal(0.8f * (float)Math.Pow(10, -21 / 20.0), player.Played[0].Gain, 4);
            // Bauble: (master x bubbles)^1.5, the plain pop's level.
            Assert.Equal((float)Math.Pow(0.8 * 0.5, 1.5), player.Played[1].Gain, 4);
            // Snow knocks stay silent (WPF SnowSounds = false).
            SeasonCues.RaiseSnowKnocked(1, 0.5);
            Assert.Equal(2, player.Played.Count);
        }
        File.Delete(file);
    }

    // WPF OnMutedChanged (:185-192): unmuting answers with one quiet tink at -32 dBFS peak, times the master.
    [Fact]
    public void UnmutingPlaysTheTinkThroughTheOneShotPlayer()
    {
        using var sc = new Scope(new DateTime(2026, 12, 20));
        var (sounds, player, file) = Make(sc);
        try
        {
            using (sounds)
            {
                WinterAudio.Muted = true;
                Assert.Empty(player.Played);
                WinterAudio.Muted = false;
                var tink = Assert.Single(player.Played);
                Assert.Equal(("winter", 0.8f * (float)Math.Pow(10, -31 / 20.0)), (tink.Tag, tink.Gain));
            }
        }
        finally { File.Delete(file); }
    }

    /// <summary>NAUDIO SMALL BUFFER TRAP (AGENTS.md, WPF 71ca8e97bb): the winter cues open no output device of their own
    /// (WPF's was 60 ms over three buffers and replayed its ring); every cue is one clip on the app's one-shot player,
    /// which is LibVLC's per-clip player on this head (CoreAudio.PlayStoppableProvider = LibVlcAudio.PlayOneShot).</summary>
    [Fact]
    public void TheWinterCuesOpenNoDeviceOfTheirOwn()
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "Platform", "WinterSounds.cs"));
        foreach (var device in new[] { "WaveOutEvent", "WasapiOut", "DirectSoundOut", "DesiredLatency", "NumberOfBuffers", "CreateWaveOut", "new MediaPlayer" })
            Assert.DoesNotContain(device, src);
        Assert.Contains("CoreAudio.PlayStoppable(", src);
        var vlc = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "Platform", "LibVlcAudio.cs"));
        Assert.Contains("CoreAudio.PlayStoppableProvider = PlayOneShot;", vlc);
    }

    private static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    [Fact]
    public void GentleVisualsPlaysTheCuesFourDecibelsLower()
    {
        using var sc = new Scope(new DateTime(2026, 12, 20));
        var oldGentle = sc.Settings.Current.GentleVisuals;
        var (sounds, player, file) = Make(sc);
        try
        {
            using (sounds)
            {
                SeasonCues.RaiseGiftOpened();
                sc.Settings.Current.GentleVisuals = true;
                SeasonCues.RaiseGiftOpened();
                Assert.Equal(player.Played[0].Gain * (float)Math.Pow(10, -4 / 20.0), player.Played[1].Gain, 4);
            }
        }
        finally { sc.Settings.Current.GentleVisuals = oldGentle; File.Delete(file); }
    }

    [Theory]
    [InlineData("panic")]
    [InlineData("mute")]
    [InlineData("season")]
    [InlineData("exit")]
    public void StopsLiveCuesAndPlaysNothingWhileClosed(string stop)
    {
        using var sc = new Scope(new DateTime(2026, 12, 20));
        var (sounds, player, file) = Make(sc);
        try
        {
            SeasonCues.RaiseGiftOpened();
            Assert.Single(player.Played);
            if (stop == "panic") WinterSeason.RaisePanic();
            else if (stop == "mute") WinterAudio.Muted = true;
            else if (stop == "season") { sc.Settings.Current.WinterLook = false; WinterSeason.RaiseChanged(); }
            else sounds.Dispose();
            Assert.Equal(1, player.Stops);
            if (stop != "panic")
            {
                SeasonCues.RaiseGiftOpened();
                Assert.Single(player.Played);
            }
            // A cue that already finished is not stopped twice.
            WinterSeason.RaisePanic();
            Assert.Equal(1, player.Stops);
        }
        finally { sounds.Dispose(); File.Delete(file); }
    }

    /// <summary>WPF WinterSounds._panicUntil (:68, Panic :366-377, Reevaluate :240-262, Cue :199, OnMutedChanged :188):
    /// a panic holds the winter shots stopped for one minute; a season change inside the hold stops them again, and
    /// a winter cue or a flip of the winter mute ends the hold. This head's stop is never weaker than WPF's.</summary>
    [Theory]
    [InlineData("expire")]
    [InlineData("cue")]
    [InlineData("mute")]
    public void PanicHoldsTheShotsForAMinuteUntilAWinterTouch(string end)
    {
        using var sc = new Scope(new DateTime(2026, 12, 20));
        var clock = new Clock();
        var (sounds, player, file) = Make(sc, clock);
        try
        {
            using (sounds)
            {
                Assert.False(sounds.PanicHeld);
                SeasonCues.RaiseGiftOpened();
                WinterSeason.RaisePanic();
                Assert.Equal(1, player.Stops);
                Assert.True(sounds.PanicHeld);
                clock.Now += TimeSpan.FromSeconds(59);
                WinterSeason.RaiseChanged();
                Assert.True(sounds.PanicHeld);
                if (end == "expire")
                {
                    clock.Now += TimeSpan.FromSeconds(2);
                    Assert.False(sounds.PanicHeld);
                }
                else if (end == "cue")
                {
                    SeasonCues.RaiseGiftOpened();
                    Assert.False(sounds.PanicHeld);
                    Assert.Equal(2, player.Played.Count);
                    // The new shot is no longer held: a season change that keeps the gates open leaves it ringing.
                    WinterSeason.RaiseChanged();
                    Assert.Equal(1, player.Stops);
                }
                else
                {
                    WinterAudio.Muted = true;
                    Assert.False(sounds.PanicHeld);
                    WinterAudio.Muted = false;
                    Assert.Equal(2, player.Played.Count);   // the tink
                }
            }
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void AFinishedCueIsNotStoppedOnPanic()
    {
        using var sc = new Scope(new DateTime(2026, 12, 20));
        var (sounds, player, file) = Make(sc);
        using (sounds)
        {
            SeasonCues.RaiseGiftOpened();
            player.Finish[0]?.Invoke();
            SeasonCues.RaiseGiftOpened();
            WinterSeason.RaisePanic();
            Assert.Equal(1, player.Stops);
        }
        File.Delete(file);
    }

    [Fact]
    public void ModMp3OverrideDecodes()
    {
        // CoreModArt.ModAudioFile falls back to the mod's .mp3 when it has no .wav (WPF decodes either).
        var oldResolver = CoreModArt.AudioOverridePathProvider;
        var root = Directory.CreateTempSubdirectory("ccp-winter-mod-").FullName;
        try
        {
            var mp3 = Path.Combine(root, "resources", "sounds", "winter", "tink.mp3");
            Directory.CreateDirectory(Path.GetDirectoryName(mp3)!);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Assets", "quiz-drone-boundary.mp3"), mp3);
            CoreModArt.AudioOverridePathProvider = rel => CoreModArt.ModAudioFile(rel, root);
            Assert.NotNull(WinterSounds.LoadClip("tink.wav"));
        }
        finally
        {
            CoreModArt.AudioOverridePathProvider = oldResolver;
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void FailedLoadIsCachedAndNotRetriedPerCue()
    {
        using var sc = new Scope(new DateTime(2026, 12, 20));
        int loads = 0;
        using var sounds = new WinterSounds(_ => { loads++; throw new InvalidDataException("bad clip"); }, new Clock());
        SeasonCues.RaiseGiftOpened();
        SeasonCues.RaiseGiftOpened();
        Assert.Equal(1, loads);
    }

    [Fact]
    public void LauncherSpeakerFlipsWinterMuteSyncsExternallyAndSuppressesWinterClick()
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                Program.BuildAvaloniaApp().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            using var sc = new Scope(new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Local));
            var launcher = new LauncherWindow();
            try
            {
                var btn = launcher.FindControl<Button>("BtnSound")!;
                var slash = launcher.FindControl<global::Avalonia.Controls.Shapes.Path>("SoundSlash")!;
                Assert.False(slash.IsVisible);

                btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(WinterAudio.Muted && !sc.Settings.Current.LauncherSoundEnabled && slash.IsVisible);

                // Unmuting in winter season leaves the answer to WinterSounds tink (WPF LauncherWindow.Sound.cs:49).
                sc.Cues.Clear();
                btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(WinterAudio.Muted || slash.IsVisible);
                Assert.True(sc.Settings.Current.LauncherSoundEnabled);
                Assert.DoesNotContain("launcher-click", sc.Cues);

                // External mute flip (WinterSettingsCard / RadioPill) repaints speaker and syncs LauncherSoundEnabled.
                WinterAudio.Muted = true;
                Dispatcher.UIThread.RunJobs();
                Assert.True(slash.IsVisible && !sc.Settings.Current.LauncherSoundEnabled);
            }
            finally { launcher.Close(); }

            // Closed window unsubscribed from WinterAudio.MutedChanged and must not overwrite LauncherSoundEnabled.
            sc.Settings.Current.LauncherSoundEnabled = false;
            WinterAudio.Muted = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(sc.Settings.Current.LauncherSoundEnabled);
            sc.Settings.Current.LauncherSoundEnabled = true;
            WinterAudio.Muted = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(sc.Settings.Current.LauncherSoundEnabled);
        });
    }
}
