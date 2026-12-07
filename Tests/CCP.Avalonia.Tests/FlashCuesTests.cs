using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Services.EmiDesk;
using ConditioningControlPanel.Services.Haptics.Core;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

public class FlashCuesTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task FlashTestsPreserveFullLuminanceCache(int scenario)
    {
        var cache = (Dictionary<string, double>)typeof(FlashOverlay).GetField("LuminanceCache", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        var original = cache.ToArray();
        var oldService = CoreHaptics.Service;
        using var service = new HapticService(new HapticSettings { LuminanceSyncEnabled = true, LuminanceSyncIntensity = 0.6 });
        try
        {
            cache.Clear();
            for (int i = 0; i < 500; i++) cache.Add($"sentinel-{i}", i / 500.0);
            var expected = cache.ToArray();
            CoreHaptics.Service = service;
            switch (scenario)
            {
                case 0: await ShownPicturesDriveLuminanceOnlyWhenEnabled(); break;
                case 1: await BurstSuppressionReachesScheduledFlashes(false); break;
                case 2: await new JackpotRemixFlowTests().OwnedToggleAndCachedRemixReachAnimatedFlashAndCleanUp(); break;
                case 3: await new JackpotRemixFlowTests().RemixLuminanceFollowsSuccessfulSpawns(false, true, false, 2); break;
                case 4:
                    Assert.Throws<InvalidOperationException>((Action)(() =>
                    {
                        using var isolation = new FlashLuminanceCacheIsolation();
                        cache["temporary"] = 1;
                        throw new InvalidOperationException();
                    }));
                    break;
            }
            Assert.Equal(expected.OrderBy(x => x.Key), cache.OrderBy(x => x.Key));
        }
        finally
        {
            CoreHaptics.Service = oldService;
            cache.Clear();
            foreach (var pair in original) cache.Add(pair.Key, pair.Value);
        }
    }

    private static Bitmap Picture(byte value)
    {
        var pixels = new byte[8 * 8 * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        { pixels[i] = pixels[i + 1] = pixels[i + 2] = value; pixels[i + 3] = 255; }
        var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try { return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, pin.AddrOfPinnedObject(), new PixelSize(8, 8), new Vector(96, 96), 32); }
        finally { pin.Free(); }
    }

    [Fact]
    public Task ShownPicturesDriveLuminanceOnlyWhenEnabled() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        using var cache = new FlashLuminanceCacheIsolation();
        var settings = new HapticSettings { LuminanceSyncEnabled = true, LuminanceSyncIntensity = 0.6 };
        using var service = new HapticService(settings);
        var oldService = CoreHaptics.Service;
        var oldSet = FlashOverlay.SetLuminance;
        var oldPresent = FlashOverlay.Present;
        var calls = new List<(double, int)>();
        try
        {
            CoreHaptics.Service = service;
            FlashOverlay.SetLuminance = (value, ms) => calls.Add((value, ms));
            FlashOverlay.Present = (_, _, _) => true;
            var screen = new Window().Screens.All[0];
            bool Show(byte color, string path, int ms) => FlashOverlay.Show(Picture(color), new PixelRect(0, 0, 80, 80), path, screen, 1, TimeSpan.Zero, TimeSpan.FromMilliseconds(ms), false, false, 0);
            var key = Guid.NewGuid().ToString();
            Assert.True(Show(255, key, 50));
            Assert.Equal(0.6, calls[0].Item1, 6);
            Assert.Equal(100, calls[0].Item2);
            Assert.True(Show(0, key, 40000)); // cached per file
            Assert.Equal(0.6, calls[1].Item1, 6);
            Assert.Equal(30000, calls[1].Item2);
            Assert.True(Show(0, key + "black", 1234));
            Assert.Equal(0, calls[2].Item1, 6);
            Assert.Equal(1234, calls[2].Item2);
            settings.LuminanceSyncEnabled = false;
            Assert.True(Show(255, key + "off", 500));
            Assert.Equal(3, calls.Count);
        }
        finally
        {
            FlashOverlay.CloseAll(final: false);
            CoreHaptics.Service = oldService;
            FlashOverlay.SetLuminance = oldSet;
            FlashOverlay.Present = oldPresent;
        }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmptyLibraryScenarioRestoresWarningFlag(bool initial)
    {
        var warning = typeof(FlashOverlay).GetField("_warnedEmpty", BindingFlags.NonPublic | BindingFlags.Static)!;
        var original = warning.GetValue(null);
        try
        {
            warning.SetValue(null, initial);
            await BurstAnnouncesAfterSelectionBeforeDecode("empty");
            Assert.Equal(initial, (bool)warning.GetValue(null)!);
        }
        finally { warning.SetValue(null, original); }
    }

    [Theory]
    [InlineData("corrupt")]
    [InlineData("repair")]
    [InlineData("retry")]
    [InlineData("panic")]
    [InlineData("empty")]
    public Task BurstAnnouncesAfterSelectionBeforeDecode(string scenario) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var cache = new FlashLuminanceCacheIsolation();
        var root = Directory.CreateTempSubdirectory("ccp-flash-pre-decode-").FullName;
        var images = Directory.CreateDirectory(Path.Combine(root, "images")).FullName;
        var path = Path.Combine(images, "picture.png");
        if (scenario is "corrupt" or "repair") File.WriteAllText(path, "not an image");
        if (scenario == "panic") using (var picture = Picture(255)) picture.Save(path);
        if (scenario == "retry")
        {
            var other = Path.Combine(images, "other.png");
            using (var picture = Picture(255)) { picture.Save(path); picture.Save(other); }
            lock (FlashOverlay.DiskBag) FlashOverlay.DiskBag.Reset();
            var dealt = FlashOverlay.NextPath(new[] { path, other });
            Assert.NotNull(dealt);
            File.WriteAllText(dealt == path ? other : path, "not an image");
        }
        var s = CoreSettings.Current;
        var warning = typeof(FlashOverlay).GetField("_warnedEmpty", BindingFlags.NonPublic | BindingFlags.Static)!;
        var warnedEmpty = warning.GetValue(null);
        var saved = (FlashOverlay.OverlaysAvailable, FlashOverlay.After, FlashOverlay.VoiceLead,
            FlashOverlay.Present, CorePaths.EffectiveAssetsProvider, ScreenList.QueryOverride,
            s.FlashAudioEnabled, s.MediaSource, ConditioningControlPanel.Avalonia.Platform.PopupSwitches.RemoteMediaOffer);
        var lead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scheduled = new List<Action>();
        var host = new Window();
        var announcements = 0;
        void Announced() => announcements++;
        FlashOverlay.AboutToDisplay += Announced;
        try
        {
            FlashOverlay.OverlaysAvailable = () => true;
            FlashOverlay.Present = (_, _, _) => true;
            FlashOverlay.After = (action, _) => scheduled.Add(action);
            FlashOverlay.VoiceLead = () => lead.Task;
            CorePaths.EffectiveAssetsProvider = () => root;
            ScreenList.QueryOverride = _ => host.Screens.All.ToArray();
            s.FlashAudioEnabled = false;
            s.MediaSource = "local";
            ConditioningControlPanel.Avalonia.Platform.PopupSwitches.RemoteMediaOffer = false;
            FlashOverlay.TriggerOnce(host, amount: 1);
            for (var i = 0; i < 250 && announcements == 0 && FlashOverlay.IsBusy; i++) await Task.Delay(20);
            if (scenario == "empty")
            {
                Assert.Equal(0, announcements);
                Assert.False(FlashOverlay.IsBusy);
                return;
            }
            Assert.Equal(1, announcements);
            Assert.Empty(scheduled);
            Assert.Empty(FlashOverlay.Active);
            if (scenario == "repair") using (var picture = Picture(255)) picture.Save(path);
            if (scenario == "panic")
                ConditioningControlPanel.Avalonia.Views.Windows.PanicSurfaces.All.Single(x => x.Id == "flash").Stop(null);
            lead.TrySetResult();
            for (var i = 0; i < 250 && scheduled.Count == 0 && FlashOverlay.IsBusy; i++) await Task.Delay(20);
            if (scenario is "repair" or "retry")
            {
                Assert.Single(scheduled);
                scheduled[0]();
                Assert.Single(FlashOverlay.Active);
            }
            else
            {
                Assert.False(FlashOverlay.IsBusy);
                Assert.Empty(scheduled);
                Assert.Empty(FlashOverlay.Active);
            }
        }
        finally
        {
            warning.SetValue(null, warnedEmpty);
            lead.TrySetResult();
            FlashOverlay.CloseAll(final: false);
            FlashOverlay.AboutToDisplay -= Announced;
            if (scenario == "retry") lock (FlashOverlay.DiskBag) FlashOverlay.DiskBag.Reset();
            host.Close();
            (FlashOverlay.OverlaysAvailable, FlashOverlay.After, FlashOverlay.VoiceLead,
                FlashOverlay.Present, CorePaths.EffectiveAssetsProvider, ScreenList.QueryOverride,
                s.FlashAudioEnabled, s.MediaSource, ConditioningControlPanel.Avalonia.Platform.PopupSwitches.RemoteMediaOffer) = saved;
            Directory.Delete(root, recursive: true);
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task BurstSuppressionReachesScheduledFlashes(bool suppress) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var cache = new FlashLuminanceCacheIsolation();
        var root = Directory.CreateTempSubdirectory("ccp-flash-suppression-").FullName;
        var images = Directory.CreateDirectory(Path.Combine(root, "images")).FullName;
        using (var picture = Picture(255)) picture.Save(Path.Combine(images, "white.png"));
        var settings = new HapticSettings { Enabled = true, FlashDisplayEnabled = true,
            LuminanceSyncEnabled = true, LuminanceSyncIntensity = 0.6 };
        settings.EnsureV2Migrated();
        settings.V2.Provider("lovense").Enabled = false;
        settings.V2.Provider("mock").Enabled = true;
        settings.V2.Rule(HapticEventKind.FlashDecay).Enabled = true;
        using var service = new HapticService(settings);
        var luminance = new List<double>();
        var haptics = new List<string>();
        service.HapticTriggered += (_, label) => haptics.Add(label);
        var saved = (CoreHaptics.Service, FlashOverlay.SetLuminance, FlashOverlay.Present,
            FlashOverlay.OverlaysAvailable, FlashOverlay.After, FlashOverlay.VoiceLead,
            CorePaths.EffectiveAssetsProvider, ScreenList.QueryOverride, CoreSettings.Current.FlashAudioEnabled);
        var host = new Window();
        var scheduled = new List<Action>();
        var announcements = 0;
        void Announced() => announcements++;
        FlashOverlay.AboutToDisplay += Announced;
        try
        {
            CoreHaptics.Service = service;
            FlashOverlay.SetLuminance = (value, _) => luminance.Add(value);
            FlashOverlay.Present = (_, _, _) => true;
            FlashOverlay.OverlaysAvailable = () => true;
            FlashOverlay.After = (action, _) => scheduled.Add(action);
            FlashOverlay.VoiceLead = () => Task.CompletedTask;
            CorePaths.EffectiveAssetsProvider = () => root;
            ScreenList.QueryOverride = _ => host.Screens.All.ToArray();
            CoreSettings.Current.FlashAudioEnabled = false;
            FlashOverlay.TriggerOnce(host, amount: 1, durationMs: 1600, suppressHaptic: suppress);
            for (int i = 0; i < 250 && scheduled.Count == 0; i++) await Task.Delay(20);
            Assert.Single(scheduled);
            Assert.Equal(1, announcements);
            scheduled[0]();
            Assert.Single(FlashOverlay.Active);
            Assert.Equal(suppress ? 0 : 1, luminance.Count);
            Assert.Equal(suppress ? 0 : 1, haptics.Count(label => label.StartsWith("Flash", StringComparison.Ordinal)));
        }
        finally
        {
            FlashOverlay.CloseAll(final: false);
            FlashOverlay.AboutToDisplay -= Announced;
            host.Close();
            (CoreHaptics.Service, FlashOverlay.SetLuminance, FlashOverlay.Present,
                FlashOverlay.OverlaysAvailable, FlashOverlay.After, FlashOverlay.VoiceLead,
                CorePaths.EffectiveAssetsProvider, ScreenList.QueryOverride, CoreSettings.Current.FlashAudioEnabled) = saved;
            Directory.Delete(root, recursive: true);
        }
    });

    [Fact]
    public Task FlashScheduleEmitsEmiStartAndStopMomentsWithRunMinutes() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var saved = (CoreFlash.StartProvider, CoreFlash.StopProvider, CoreFlash.IsBusyProvider,
            CoreFlash.ShowProvider, CoreFlash.AmbientShowProvider, CoreFlash.EmiMomentProvider,
            CoreFlash.UtcNow, FlashOverlay.EmiMoment, CoreSettings.Current.FlashEnabled,
            ConditioningControlPanel.Services.Flash.RemoteFlashSource.ClipConsumer);
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var events = new List<(string Name, object? Context)>();
        try
        {
            CoreFlash.Stop();
            CoreSettings.Current.FlashEnabled = false;
            CoreFlash.UtcNow = () => now;
            FlashOverlay.SeedCore(() => null, () => { });
            FlashOverlay.EmiMoment = (name, ctx) => events.Add((name, ctx));

            CoreFlash.Start();
            Assert.Equal("flashesStarted", Assert.Single(events).Name);
            Assert.Null(events[0].Context);

            now = now.AddMinutes(2);
            CoreFlash.Start(); // idempotent: no second start moment, start stamp kept
            Assert.Single(events);

            now = now.AddMinutes(1).AddSeconds(59);
            CoreFlash.Stop();
            Assert.Equal(2, events.Count);
            Assert.Equal("flashesStopped", events[1].Name);
            Assert.Equal(3, EmiLineEngine.ToCtx(events[1].Context)["minutes"]);

            CoreFlash.Stop(); // start stamp cleared
            Assert.Equal(3, events.Count);
            Assert.Equal("flashesStopped", events[2].Name);
            Assert.Equal(0, EmiLineEngine.ToCtx(events[2].Context)["minutes"]);

            events.Clear();
            CoreFlash.Start();
            now = now.AddMinutes(-5); // backward clock jump never yields negative minutes
            CoreFlash.Stop();
            Assert.Equal(2, events.Count);
            Assert.Equal(0, EmiLineEngine.ToCtx(events[1].Context)["minutes"]);

            FlashOverlay.EmiMoment = (_, _) => throw new InvalidOperationException("emi boom");
            CoreFlash.Start();
            Assert.True(CoreFlash.IsRunning);
            CoreFlash.Stop();
            Assert.False(CoreFlash.IsRunning);
        }
        finally
        {
            FlashOverlay.EmiMoment = (_, _) => { };
            CoreFlash.Stop();
            (CoreFlash.StartProvider, CoreFlash.StopProvider, CoreFlash.IsBusyProvider,
                CoreFlash.ShowProvider, CoreFlash.AmbientShowProvider, CoreFlash.EmiMomentProvider,
                CoreFlash.UtcNow, FlashOverlay.EmiMoment, CoreSettings.Current.FlashEnabled,
                ConditioningControlPanel.Services.Flash.RemoteFlashSource.ClipConsumer) = saved;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task FirstFlashEverFiresOnceAtTotalFlashImagesOne() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var achProp = typeof(AvApp).GetProperty("Achievements", BindingFlags.Static | BindingFlags.NonPublic)!;
        var saved = (achProp.GetValue(null), FlashOverlay.EmiMoment, CoreProgression.AddXPProvider);
        var dir = Directory.CreateTempSubdirectory("ccp-flash-emi-first-").FullName;
        var path = Path.Combine(dir, "achievements.json");
        var events = new List<(string Name, object? Context)>();
        try
        {
            CoreProgression.AddXPProvider = (_, _) => { };
            FlashOverlay.EmiMoment = (name, ctx) => events.Add((name, ctx));
            var s = new AppSettings { HydraLinkedTiming = false };

            // Independent hydra child does not count and does not fire firstFlashEver.
            var fresh = new AchievementEngine(new AchievementStore(path));
            achProp.SetValue(null, fresh);
            FlashOverlay.Paid("a.png", s, hydraGeneration: 1, multiplier: 1);
            Assert.Equal(0, fresh.Progress.TotalFlashImages);
            Assert.Empty(events);

            // First counted flash increments TotalFlashImages to 1 and fires once.
            FlashOverlay.Paid("a.png", s, hydraGeneration: 0, multiplier: 1);
            Assert.Equal(1, fresh.Progress.TotalFlashImages);
            Assert.Equal("firstFlashEver", Assert.Single(events).Name);
            Assert.Null(events[0].Context);

            // Subsequent flashes do not fire firstFlashEver again.
            FlashOverlay.Paid("b.png", s, hydraGeneration: 0, multiplier: 1);
            Assert.Equal(2, fresh.Progress.TotalFlashImages);
            Assert.Single(events);

            // Account loaded from persisted state with TotalFlashImages >= 1 never fires it.
            fresh.Save();
            var reloaded = new AchievementEngine(new AchievementStore(path));
            achProp.SetValue(null, reloaded);
            events.Clear();
            FlashOverlay.Paid("c.png", s, hydraGeneration: 0, multiplier: 1);
            Assert.Equal(3, reloaded.Progress.TotalFlashImages);
            Assert.Empty(events);

            // Linked hydra child counts when HydraLinkedTiming is true.
            var linked = new AchievementEngine(new AchievementStore(Path.Combine(dir, "linked.json")));
            achProp.SetValue(null, linked);
            FlashOverlay.Paid("d.png", new AppSettings { HydraLinkedTiming = true }, hydraGeneration: 1, multiplier: 1);
            Assert.Equal("firstFlashEver", Assert.Single(events).Name);

            // Null Achievements or throwing EMI handler never escapes Paid.
            achProp.SetValue(null, null);
            FlashOverlay.Paid("e.png", s, hydraGeneration: 0, multiplier: 1);
            achProp.SetValue(null, new AchievementEngine(new AchievementStore(Path.Combine(dir, "throw.json"))));
            FlashOverlay.EmiMoment = (_, _) => throw new InvalidOperationException("emi boom");
            FlashOverlay.Paid("f.png", s, hydraGeneration: 0, multiplier: 1);
        }
        finally
        {
            achProp.SetValue(null, saved.Item1);
            FlashOverlay.EmiMoment = saved.EmiMoment;
            CoreProgression.AddXPProvider = saved.AddXPProvider;
            Directory.Delete(dir, recursive: true);
        }
        return Task.CompletedTask;
    });

}

// These tests run serially, and the overlay cache is process-wide.
internal sealed class FlashLuminanceCacheIsolation : IDisposable
{
    private readonly Dictionary<string, double> cache = (Dictionary<string, double>)typeof(FlashOverlay)
        .GetField("LuminanceCache", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
    private readonly KeyValuePair<string, double>[] saved;

    public FlashLuminanceCacheIsolation()
    {
        saved = cache.ToArray();
        cache.Clear();
    }

    public void Dispose()
    {
        cache.Clear();
        foreach (var pair in saved) cache.Add(pair.Key, pair.Value);
    }
}
