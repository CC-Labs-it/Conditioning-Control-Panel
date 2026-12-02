using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        });
    }

    [Fact]
    public void PanicBlinkAndRemoteStopRouteWinterSurfaceToMixerSilence()
    {
        Assert.Contains("winter", MainShellWindow.BlinkStopIds);
        Assert.Contains("winter", RemoteStopPass.RemoteStopIds);
        var mix = new WinterSoundsMixer { MasterTarget = 1 };
        mix.Play(new WinterClip(new[] { Enumerable.Repeat(0.5f, 44100).ToArray() }), 0.5f, 0);
        Assert.True(mix.IsSounding);

        Action onPanic = mix.Silence;
        WinterSeason.Panic += onPanic;
        try
        {
            PanicSurfaces.All.Single(s => s.Id == "winter").Stop(null);
            Assert.False(mix.IsSounding);
        }
        finally { WinterSeason.Panic -= onPanic; }
    }
}
