using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Remix;
using Xunit;

namespace CCP.Avalonia.Tests;

public class FlashFadeAndUnduckTests : IDisposable
{
    private readonly Action<int, Action> _afterVoice = FlashOverlay.AfterVoice;
    public FlashFadeAndUnduckTests() => FlashOverlay.AfterVoice = (_, _) => { };
    public void Dispose() => FlashOverlay.AfterVoice = _afterVoice;

    [Fact]
    public Task Remix_burst_ducks_for_voice_and_releases_unduck_even_after_stop() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var cache = new FlashLuminanceCacheIsolation();
        var s = CoreSettings.Current;
        var old = (s.FlashAudioEnabled, s.MasterVolume, s.AudioDuckingEnabled, s.DuckingLevel, s.AvatarMuted,
            s.CompanionVoiceLinesMuted, s.FlashClickable, s.FlashStayUntilPopped, s.GlobalTargetMonitor, s.HydraLimit);
        var saved = (CoreAudio.PlayStoppableProvider, CoreAudio.DuckProvider, CoreAudio.UnduckProvider, CoreAudio.DuckGenerationProvider,
            CoreMods.ActiveModIdProvider, CoreMods.ActiveModPackageProvider, FlashOverlay.VoiceLead, FlashOverlay.AfterVoice, FlashOverlay.Present, CoreProgression.AddXPProvider);
        var dir = Directory.CreateTempSubdirectory("ccp-remix-duck-").FullName;
        var cached = Path.Combine(dir, "remix-fixture.gif");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(dir, "resources", "sounds", "flashes_audio")).FullName, "remix-line.mp3"), "voice");
        File.Copy(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Here())!, "..", "..", "Assets/web/dtrh/assets/bubbles/effects/spirals/sp6.gif")), cached);
        var host = new Window();
        try
        {
            int ducks = 0, duckLevel = 0, stops = 0;
            var unducked = new List<long>();
            var timers = new List<(int Ms, Action Run)>();
            CoreMods.ActiveModIdProvider = () => "remix-duck-test";
            CoreMods.ActiveModPackageProvider = () => new ModPackage(new ModManifest(), dir, false);
            CoreAudio.PlayStoppableProvider = (_, _, tag, start, _) => { Assert.Equal("flash-voice", tag); start!(TimeSpan.FromSeconds(3)); return () => stops++; };
            CoreAudio.DuckProvider = level => { ducks++; duckLevel = level; };
            CoreAudio.DuckGenerationProvider = () => 42;
            CoreAudio.UnduckProvider = gen => unducked.Add(gen);
            FlashOverlay.VoiceLead = () => Task.CompletedTask;
            FlashOverlay.AfterVoice = (ms, run) => timers.Add((ms, run));
            FlashOverlay.Present = (_, _, _) => true;
            CoreProgression.AddXPProvider = (_, _) => { };
            (s.FlashAudioEnabled, s.MasterVolume, s.AudioDuckingEnabled, s.DuckingLevel, s.AvatarMuted,
                s.CompanionVoiceLinesMuted, s.FlashClickable, s.FlashStayUntilPopped, s.GlobalTargetMonitor, s.HydraLimit) =
                (true, 100, true, 72, false, false, false, false, ConditioningControlPanel.Services.UI.MonitorTarget.All, 20);
            FlashOverlay._remix = new JackpotRemixDirector(() => new[] { cached }, () => false, () => false, () => true,
                dir, () => true, () => MotionLevel.Full, () => false, (_, _, _) => Task.FromResult<string?>(null), () => ulong.MaxValue, odds: 1);

            Assert.True(await FlashOverlay.TryShowRemix(s, new[] { host.Screens.All[0] }, 2300, true, FlashOverlay.Generation));
            Assert.Equal(1, ducks);
            Assert.Equal(72, duckLevel);
            Assert.Contains(timers, t => t.Ms == 4500);
            Assert.Equal(TimeSpan.FromSeconds(4), Assert.Single(FlashOverlay.Active).Window.Lifetime);

            FlashOverlay.CloseAll(false);
            Assert.Equal(1, stops);
            foreach (var timer in timers.ToArray()) timer.Run();
            Assert.Equal(new[] { 42L }, unducked);
        }
        finally
        {
            FlashOverlay.CloseAll(false); host.Close();
            (CoreAudio.PlayStoppableProvider, CoreAudio.DuckProvider, CoreAudio.UnduckProvider, CoreAudio.DuckGenerationProvider,
                CoreMods.ActiveModIdProvider, CoreMods.ActiveModPackageProvider, FlashOverlay.VoiceLead, FlashOverlay.AfterVoice, FlashOverlay.Present, CoreProgression.AddXPProvider) = saved;
            (s.FlashAudioEnabled, s.MasterVolume, s.AudioDuckingEnabled, s.DuckingLevel, s.AvatarMuted,
                s.CompanionVoiceLinesMuted, s.FlashClickable, s.FlashStayUntilPopped, s.GlobalTargetMonitor, s.HydraLimit) = old;
            Directory.Delete(dir, true);
        }
    });

    private static string Here([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
}
