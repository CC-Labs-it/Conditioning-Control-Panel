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

    private sealed class Output(WinterSoundsMixer mix, ManualResetEventSlim? block = null) : WinterSounds.IOutput
    {
        public WinterSoundsMixer Mix { get; } = mix;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Failed => false;
        public void Play() => Started.SetResult();
        public void Dispose() { Closed.TrySetResult(); block?.Wait(); }
    }

    [Theory]
    [InlineData("idle")]
    [InlineData("show")]
    [InlineData("panic")]
    [InlineData("mute")]
    [InlineData("exit")]
    public async Task OutputLifetime(string stop)
    {
        using var sc = new Scope(new DateTime(2026, 12, 20));
        sc.Settings.Current.BubblesVolume = 100;
        var clock = new Clock();
        var wait = TimeSpan.FromSeconds(5);
        var opening = new TaskCompletionSource<Output>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool plays = stop is "idle" or "show";
        using var resume = new ManualResetEventSlim(plays);
        var oldEngine = CoreSession.IsEngineRunningProvider;
        if (stop == "show") CoreSession.IsEngineRunningProvider = () => true;
        try
        {
            using var sounds = new WinterSounds(mix =>
            {
                var output = new Output(mix);
                opening.SetResult(output);
                if (!resume.Wait(wait)) throw new TimeoutException();
                return output;
            }, _ => new WinterClip([[1, 1, 1, 1]]), clock);
            WinterSeason.RaiseChanged();
            SeasonCues.RaiseSnowKnocked(1, 1);
            Assert.False(opening.Task.IsCompleted);
            if (plays) SeasonCues.RaiseBaublePopped(1);
            else SeasonCues.RaiseGiftOpened();
            var pending = await opening.Task.WaitAsync(wait);
            if (stop == "show")
            {
                // WPF WinterSounds.cs:262: a show does not mute the cue, it only stops the device being held.
                await pending.Started.Task.WaitAsync(wait);
                sounds.Refresh();
                await pending.Closed.Task.WaitAsync(wait);
                return;
            }
            if (stop == "idle")
            {
                await pending.Started.Task.WaitAsync(wait);
                var samples = new float[8];
                pending.Mix.Read(samples, 0, samples.Length);
                Assert.True(samples[7] > samples[6] && samples[6] > 0);
                sounds.Refresh();
                clock.Now += TimeSpan.FromSeconds(3);
                sounds.Refresh();
                await pending.Closed.Task.WaitAsync(wait);
                return;
            }
            try
            {
                if (stop == "panic") WinterSeason.RaisePanic();
                else if (stop == "mute") WinterAudio.Muted = true;
                else sounds.Dispose();
                if (stop != "panic") SeasonCues.RaiseGiftOpened();
                Assert.False(pending.Mix.IsSounding);
            }
            finally { resume.Set(); }
            await pending.Closed.Task.WaitAsync(wait);
            Assert.False(pending.Started.Task.IsCompleted);
        }
        finally { CoreSession.IsEngineRunningProvider = oldEngine; }
    }

    [Theory]
    [InlineData("panic")]
    [InlineData("mute")]
    public async Task StopReturnsWhileTheOutputCloseHangs(string stop)
    {
        // WPF WaveOutTeardown.Release: a libvlc Stop that hangs must not hold the UI thread or _gate.
        using var sc = new Scope(new DateTime(2026, 12, 20));
        var wait = TimeSpan.FromSeconds(5);
        using var hang = new ManualResetEventSlim();
        var opened = new TaskCompletionSource<Output>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var sounds = new WinterSounds(mix => { var o = new Output(mix, hang); opened.SetResult(o); return o; },
            _ => new WinterClip([[1, 1, 1, 1]]), new Clock());
        try
        {
            SeasonCues.RaiseGiftOpened();
            var output = await opened.Task.WaitAsync(wait);
            await output.Started.Task.WaitAsync(wait);
            Action act = stop == "panic" ? WinterSeason.RaisePanic : () => WinterAudio.Muted = true;
            Assert.True(Task.Run(act).Wait(TimeSpan.FromSeconds(2)), stop + " blocked on the output close");
            await output.Closed.Task.WaitAsync(wait);
        }
        // Before sounds.Dispose, so a stop still blocked inside _gate cannot deadlock the test.
        finally { hang.Set(); }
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
        using var sounds = new WinterSounds(mix => new Output(mix),
            _ => { loads++; throw new InvalidDataException("bad clip"); }, new Clock());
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
