using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class OverlayLifetimeLeakTests
{
    private const string TinyGif = "R0lGODlhBAAEAIEAAP8AAAAAAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAh+QQAAwAAACwAAAAABAAEAAAICQABCBxIsCCAgAAh+QQBAwABACwAAAAABAAEAIEA/wAAAAAAAAAAAAAICQABCBxIsCCAgAAh+QQBAwABACwAAAAABAAEAIEAAP8AAAAAAAAAAAAICQABCBxIsCCAgAA7";
    // Each test gets its own settings file; every static hook and overlay it touches is reset in finally.
    private static Task OnUi(Func<Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var dir = Directory.CreateTempSubdirectory("ccp-leak-");
        var provider = CoreSettings.ServiceProvider; var engine = CoreSession.IsEngineRunningProvider;
        var settings = new SettingsService(Path.Combine(dir.FullName, "settings.json"));
        CoreSettings.ServiceProvider = () => settings;
        var (fieldRaise, pinkRaise, bookedPlace, bookedRaise, bookedFrames) = (ChaosFieldFxOverlay.RaiseWindow, PinkFilterOverlay.RaiseWindow, ChasterBookedPop.Place, ChasterBookedPop.Raise, ChasterBookedPop.Frames);
        var (kwScreens, kwConfigure, kwCapture, skiaComposited) = (KeywordHighlightOverlay.Screens, KeywordHighlightOverlay.Configure, KeywordHighlightOverlay.ExcludeFromCapture, ChaosSkiaFxOverlay.Composited);
        try { await body(); }
        finally
        {
            WhirlpoolOverlay.Set(false); PinkFilterOverlay.CloseAll(); SpiralOverlay.CloseAll(); BouncingTextOverlay.Stop();
            ChaosFieldFxOverlay.CloseActive(); ChaosSkiaFxOverlay.CloseActive(); ChaosEffectBannerOverlay.CloseActive();
            TakeoverAnnouncerOverlay.CloseActive(); ChasterBookedPop.CloseAll(); KeywordHighlightOverlay.CloseAll();
            ChaosFieldFxOverlay.SkipPlatformChecksForTests = PinkFilterOverlay.SkipPlatformChecksForTests = SpiralOverlay.SkipPlatformChecksForTests = false;
            BouncingTextOverlay.SkipPlatformChecksForTests = BouncingTextOverlay.ManualFramesForTests = false;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = ChaosEffectBannerOverlay.SkipPlatformChecksForTests = false;
            TakeoverAnnouncerOverlay.UsePlatform = true; ScreenList.QueryOverride = null;
            ChaosSkiaFxOverlay.FramesForTests = null; ChaosSkiaFxOverlay.AvailableMonitorBoundsForTests = null; ChaosSkiaFxOverlay.Composited = skiaComposited;
            (ChaosFieldFxOverlay.RaiseWindow, PinkFilterOverlay.RaiseWindow, ChasterBookedPop.Place, ChasterBookedPop.Raise, ChasterBookedPop.Frames) = (fieldRaise, pinkRaise, bookedPlace, bookedRaise, bookedFrames);
            (KeywordHighlightOverlay.Screens, KeywordHighlightOverlay.Configure, KeywordHighlightOverlay.ExcludeFromCapture) = (kwScreens, kwConfigure, kwCapture);
            CoreSession.IsEngineRunningProvider = engine; CoreSettings.ServiceProvider = provider;
            try { dir.Delete(true); } catch (IOException) { }
        }
    });
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CloseTracked(Func<Window> open, Action<Window>? afterClose = null)
    { var w = open(); var wr = new WeakReference(w); w.Close(); afterClose?.Invoke(w); return wr; }
    [MethodImpl(MethodImplOptions.NoInlining)] private static void CloseTarget(WeakReference wr) => ((Window)wr.Target!).Close();
    [MethodImpl(MethodImplOptions.NoInlining)] private static Task AwaitDecode() => SpiralOverlay.Decoding ?? Task.CompletedTask;
    private static int EventCount(object target, string name) =>
        (target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(target) as Delegate)?.GetInvocationList().Length ?? 0;
    private static Task AssertCollected(WeakReference wr) =>
        LifecycleTestPump.UntilAsync(() => !wr.IsAlive, "Closed window remained rooted.", collect: true, timeout: TimeSpan.FromSeconds(2));

    private static Screen FakeScreen()
    {
        var s = (Screen)Activator.CreateInstance(typeof(PlatformScreen), new object[] { new PlatformHandle(new IntPtr(1), "headless-test") })!;
        var t = typeof(Screen);
        t.GetProperty("Scaling")!.SetValue(s, 1.0); t.GetProperty("IsPrimary")!.SetValue(s, true);
        t.GetProperty("Bounds")!.SetValue(s, new PixelRect(0, 0, 800, 600)); t.GetProperty("WorkingArea")!.SetValue(s, new PixelRect(0, 0, 800, 600));
        return s;
    }

    private static Task WithSpiral(bool withPink, Func<WeakReference, Task> body) => OnUi(async () =>
    {
        var gif = Path.Combine(Path.GetTempPath(), $"ccp-leak-{Guid.NewGuid():N}.gif");
        File.WriteAllBytes(gif, Convert.FromBase64String(TinyGif));
        try
        {
            if (SpiralOverlay.Decoding != null) await AwaitDecode();
            SpiralOverlay.CloseAll(); if (withPink) PinkFilterOverlay.CloseAll();
            var s = CoreSettings.Current;
            s.PinkFilterEnabled = withPink; s.SpiralEnabled = true; s.SpiralPath = gif;
            s.SpiralRandomize = false; s.UnifiedOverlayHost = false; s.GentleVisuals = false;
            CoreSession.IsEngineRunningProvider = () => true;
            PinkFilterOverlay.SkipPlatformChecksForTests = true; SpiralOverlay.SkipPlatformChecksForTests = true;
            PinkFilterOverlay.RaiseWindow = _ => true; ScreenList.QueryOverride = _ => [FakeScreen()];
            [MethodImpl(MethodImplOptions.NoInlining)]
            static WeakReference Open(bool pink) { var h = new Window(); h.Show(); if (pink) PinkFilterOverlay.Refresh(h); SpiralOverlay.Refresh(h); return new WeakReference(h); }
            var hostWr = Open(withPink);
            await AwaitDecode();
            await Dispatcher.UIThread.InvokeAsync(() => { });
            await body(hostWr);
        }
        finally { File.Delete(gif); }
    });

    [Fact] public Task ChaosFieldFxOverlay_DirectClose_StopsClockAndReleases() => OnUi(async () =>
    {
        ChaosFieldFxOverlay.SkipPlatformChecksForTests = true; ChaosFieldFxOverlay.RaiseWindow = _ => { };
        var wr = CloseTracked(() => { ChaosFieldFxOverlay.Ripple(new Point(10, 10), 20, 500); return ChaosFieldFxOverlay.Active!; },
            w => Assert.False(((ChaosFieldFxOverlay)w).Clock.IsEnabled));
        Assert.Null(ChaosFieldFxOverlay.Active); await AssertCollected(wr);
    });

    [Fact] public Task ChasterBookedPop_DirectClose_StopsClockAndReleases() => OnUi(async () =>
    {
        var frames = new FakeFrames();
        ChasterBookedPop.Place = (_, _) => true; ChasterBookedPop.Raise = _ => true; ChasterBookedPop.Frames = frames;
        var wr = CloseTracked(() => ChasterBookedPop.Show(null, new(100, 100),
            new("+1:00", ConditioningControlPanel.Services.Chaster.BookedFlashPlan.AddColour, 0, 1500, true, "attention"),
            ConditioningControlPanel.Services.Chaster.BookedPopLayout.For(ConditioningControlPanel.Models.MotionLevel.Full))!);
        Assert.Empty(ChasterBookedPop.Live); Assert.Equal(0, frames.Count); await AssertCollected(wr);
    });

    [Fact] public Task TakeoverAnnouncerOverlay_DirectClose_ReleasesWindow() => OnUi(async () =>
    {
        TakeoverAnnouncerOverlay.UsePlatform = false;
        var wr = CloseTracked(() => { TakeoverAnnouncerOverlay.Announce("FLASH"); return TakeoverAnnouncerOverlay.Window!; });
        Assert.Null(TakeoverAnnouncerOverlay.Window); await AssertCollected(wr);
    });

    [Fact] public Task SpiralOverlay_WindowClose_StopsTimerAndReleases() => WithSpiral(withPink: false, async _ =>
    {
        Assert.True(SpiralOverlay.IsAnimating);
        var winWr = CloseTracked(() => SpiralOverlay.Shown[0]);
        Assert.Empty(SpiralOverlay.Shown); Assert.False(SpiralOverlay.IsAnimating); await AssertCollected(winWr);
    });

    [Fact] public Task BouncingTextOverlay_HostCloseAndStop_ReleasesHost() => OnUi(async () =>
    {
        BouncingTextOverlay.SkipPlatformChecksForTests = true; BouncingTextOverlay.ManualFramesForTests = true;
        ScreenList.QueryOverride = _ => [FakeScreen()];
        var wr1 = CloseTracked(() => { var h = new Window(); h.Show(); BouncingTextOverlay.Start(h, ["OBEY"]); return h; });
        Assert.False(BouncingTextOverlay.IsRunning); await AssertCollected(wr1);
        await AssertCollected(CloseTracked(() => { var h = new Window(); h.Show(); BouncingTextOverlay.Start(h, ["OBEY"]); BouncingTextOverlay.Stop(); return h; }));
    });

    [Fact] public Task WhirlpoolOverlay_SetFalse_ReleasesRaisedOverWindows() => WithSpiral(withPink: true, async hostWr =>
    {
        WhirlpoolOverlay.Set(true);
        [MethodImpl(MethodImplOptions.NoInlining)]
        static (WeakReference, WeakReference) TearDown() { var r = (new WeakReference(PinkFilterOverlay.Shown[0]), new WeakReference(SpiralOverlay.Shown[0])); CoreSession.IsEngineRunningProvider = () => false; WhirlpoolOverlay.Set(false); PinkFilterOverlay.CloseAll(); SpiralOverlay.CloseAll(); return r; }
        var (tintWr, spiralWr) = TearDown();
        CloseTarget(hostWr); await AssertCollected(tintWr); await AssertCollected(spiralWr);
    });

    [Fact] public Task KeywordHighlightOverlay_DirectClose_RemovesWindowAndUnwatchesSettings() => OnUi(async () =>
    {
        var s = CoreSettings.Current; s.KeywordHighlightEnabled = true; s.KeywordHighlightDurationMs = 1;
        KeywordHighlightOverlay.Screens = () => [new(new PixelRect(0, 0, 800, 600), 1)];
        KeywordHighlightOverlay.Configure = (_, _) => true; KeywordHighlightOverlay.ExcludeFromCapture = _ => null;
        var beforeProp = EventCount(s, nameof(ConditioningControlPanel.Models.AppSettings.PropertyChanged));
        var beforeSvc = CoreSettings.Service is { } svc ? EventCount(svc, nameof(SettingsService.CurrentReplaced)) : 0;
        var wr = CloseTracked(() => { KeywordHighlightOverlay.Show([new ConditioningControlPanel.Avalonia.Platform.ScreenOcrService.Word("sit", new System.Drawing.Rectangle(10, 10, 40, 20), null)]); return (Window)TopLevel.GetTopLevel(KeywordHighlightOverlay.Canvases[0])!; });
        Assert.Equal(0, KeywordHighlightOverlay.WindowCount);
        Assert.Equal(beforeProp, EventCount(s, nameof(ConditioningControlPanel.Models.AppSettings.PropertyChanged)));
        if (CoreSettings.Service is { } svc2) Assert.Equal(beforeSvc, EventCount(svc2, nameof(SettingsService.CurrentReplaced)));
        await AssertCollected(wr);
    });

    [Fact] public Task ChaosHudWindow_Close_UnsubscribesStateAndReleases() => OnUi(async () =>
    {
        var state = new ChaosRunState(new ChaosRunConfig());
        var before = EventCount(state, nameof(ChaosRunState.PropertyChanged));
        var wr = CloseTracked(() => { var w = new ChaosHudWindow(state); w.Show(); return w; });
        state.Combo = 15;
        Assert.Equal(before, EventCount(state, nameof(ChaosRunState.PropertyChanged))); await AssertCollected(wr);
    });

    [Fact] public Task ChaosSkiaFxOverlay_DirectClose_StopsRenderingAndReleases() => OnUi(async () =>
    {
        var frames = new FakeFrames();
        ChaosSkiaFxOverlay.SkipPlatformChecksForTests = true; ChaosSkiaFxOverlay.Composited = () => true;
        ChaosSkiaFxOverlay.FramesForTests = frames; ChaosSkiaFxOverlay.AvailableMonitorBoundsForTests = [new(0, 0, 800, 600)];
        var wr = CloseTracked(() => { ChaosSkiaFxOverlay.Burst(new Point(20, 20), global::Avalonia.Media.Colors.HotPink); return ChaosSkiaFxOverlay.Active!; },
            w => Assert.False(((ChaosSkiaFxOverlay)w).ListeningForScreens));
        Assert.Null(ChaosSkiaFxOverlay.Active); Assert.Equal(0, frames.Count); await AssertCollected(wr);
    });

    [Fact] public Task ChaosEffectBannerOverlay_DirectClose_StopsClockAndReleases() => OnUi(async () =>
    {
        ChaosEffectBannerOverlay.SkipPlatformChecksForTests = true;
        var wr = CloseTracked(() => { ChaosEffectBannerOverlay.Show("freeze", "Freeze", global::Avalonia.Media.Colors.Cyan); return ChaosEffectBannerOverlay.Active!; },
            w => Assert.False(((ChaosEffectBannerOverlay)w).IsAnimating));
        Assert.Null(ChaosEffectBannerOverlay.Active); await AssertCollected(wr);
    });
}
