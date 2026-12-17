using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using ConditioningControlPanel.Avalonia.Platform;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The Chaos braindrain wash (WPF Chaos/ChaosFlashOverlay.cs): one spanning window per surface,
/// the fade on the Core curve through a stepped clock (P08), GIF frames loop, panic takes it down and
/// a late fade step cannot bring it back, a refused platform shows nothing.</summary>
public sealed class ChaosFlashOverlayTests
{
    // WPF EffectPayloadFiring.Overlay (:55-59): the glitch pop's 30 % for the payload's duration; a Chaos one the defaults.
    [Fact]
    public void A_braindrain_payload_with_its_own_opacity_washes_at_it_for_its_duration()
    {
        Assert.Equal((4320, 0.30), ChaosFlashOverlay.WashFor(0.30, 4320));
        Assert.Equal((global::ConditioningControlPanel.ChaosFlashWash.DefaultDurationMs, global::ConditioningControlPanel.ChaosFlashWash.DefaultOpacity),
            ChaosFlashOverlay.WashFor(null, 4320));
        Assert.Equal(0.30, new global::ConditioningControlPanel.Services.Chaos.OverlayPayload("braindrain", 0.30).BraindrainOpacity);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WashHonoursTheSelectedNonPrimaryMonitor(bool dual)
    {
        var settings = new ConditioningControlPanel.Models.AppSettings { GlobalTargetMonitor = 1, DualMonitorEnabled = dual };
        Assert.Equal(new[] { 1 }, ChaosFlashOverlay.WashScreens(settings, 2, 0));
    }

    // 4x4, three frames, 30 ms each, looping (same bytes as SpiralOverlayTests).
    private const string TinyGif =
        "R0lGODlhBAAEAIEAAP8AAAAAAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAh+QQAAwAAACwAAAAABAAEAAAICQABCBxIsCCAgAAh+QQBAwABACwAAAAABAAEAIEA/wAAAAAAAAAAAAAICQABCBxIsCCAgAAh+QQBAwABACwAAAAABAAEAIEAAP8AAAAAAAAAAAAICQABCBxIsCCAgAA7";

    private static readonly PixelRect[] TwoScreens = { new(0, 0, 1920, 1080), new(1920, 0, 1280, 1024) };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PinnedRunRaisesBothFlashLayersAfterBubbles(bool ambient)
    {
        var gif = WriteGif(out var dir);
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            Setup();
            var pin = CoreSettings.Current.ChaosPinOnTop;
            var schedule = ChaosFlashOverlay.Schedule;
            var raised = new List<Window>();
            var spawning = typeof(ChaosRunHost).GetField("_spawning", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            var wasSpawning = (bool)spawning.GetValue(null)!;
            FlashOverlayWindow? flash = null;
            try
            {
                CoreSettings.Current.ChaosPinOnTop = true;
                ChaosFlashOverlay.SkipPlatformChecksForTests = true;
                ChaosFlashOverlay.Schedule = (_, _) => { };
                ChaosRunHost.RaiseChromeWindow = raised.Add;
                ChaosRunHost.RaiseOverlayWindow = raised.Add;
                var bubble = new BubbleOverlayWindow();
                ChaosRunHost.RaiseBubbles = () => raised.Add(bubble);
                spawning.SetValue(null, true);
                await ChaosFlashOverlay.ShowPath(TwoScreens, gif, 4500, 0.30);
                flash = new FlashOverlayWindow();
                flash.Show();
                FlashOverlay.Active.Add((flash, new PixelRect(0, 0, 1, 1)));
                ChaosRunHost.KeepChromeTopmost();
                var bubbleIndex = raised.IndexOf(bubble);
                Assert.True(bubbleIndex >= 0);
                Assert.NotEmpty(ChaosFlashOverlay.Shown);
                if (ambient) Assert.True(raised.IndexOf(flash) > bubbleIndex);
                else Assert.All(ChaosFlashOverlay.Shown, w => Assert.True(raised.IndexOf(w) > bubbleIndex));
                if (raised.Contains(ChaosFlashOverlay.Shown[^1]))
                    Assert.True(raised.IndexOf(flash) > raised.IndexOf(ChaosFlashOverlay.Shown[^1]));
                raised.Clear();
                CoreSettings.Current.ChaosPinOnTop = false;
                ChaosRunHost.KeepChromeTopmost();
                Assert.Empty(raised);
            }
            finally
            {
                if (flash != null) { FlashOverlay.Active.RemoveAll(e => e.Window == flash); flash.Close(); }
                ChaosFlashOverlay.CloseActive();
                ChaosFlashOverlay.SkipPlatformChecksForTests = false;
                ChaosFlashOverlay.Schedule = schedule;
                spawning.SetValue(null, wasSpawning);
                ChaosRunHost.RaiseChromeWindow = w => X11Overlay.RaiseManaged(w);
                ChaosRunHost.RaiseOverlayWindow = w => X11Overlay.Raise(w);
                ChaosRunHost.RaiseBubbles = () => BubbleOverlay.RaiseAll(ChaosRunHost.RaiseOverlayWindow);
                CoreSettings.Current.ChaosPinOnTop = pin;
                Directory.Delete(dir, true);
            }
        });
    }

    [Fact]
    public async Task WashRespectsFreeDesktopAndRepinsOutsideRun()
    {
        var gif = WriteGif(out var dir);
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            Setup();
            var pin = CoreSettings.Current.ChaosPinOnTop;
            var schedule = ChaosFlashOverlay.Schedule;
            var configure = ChaosFlashOverlay.ConfigureWindow;
            var oldRaise = X11Overlay.RaiseRequestedForTests;
            var spawning = typeof(ChaosRunHost).GetField("_spawning", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            var wasSpawning = (bool)spawning.GetValue(null)!;
            var bands = new List<bool>();
            var raises = new List<global::Avalonia.Controls.TopLevel>();
            try
            {
                ChaosFlashOverlay.SkipPlatformChecksForTests = true;
                ChaosFlashOverlay.Schedule = (_, _) => { };
                ChaosFlashOverlay.ConfigureWindow = (_, _, _, topmost) => { bands.Add(topmost); return true; };
                X11Overlay.RaiseRequestedForTests = raises.Add;
                CoreSettings.Current.ChaosPinOnTop = false;
                spawning.SetValue(null, true);
                await ChaosFlashOverlay.ShowPath(TwoScreens, gif, 600, .1);
                Assert.Equal(new[] { false, false }, bands);
                Assert.False(Assert.Single(ChaosFlashOverlay.Shown).Topmost);
                Assert.Empty(raises);
                bands.Clear();
                ChaosFlashOverlay.RaiseActive();
                Assert.Equal(new[] { false }, bands);
                Assert.Empty(raises);
                bands.Clear();
                spawning.SetValue(null, false);
                await ChaosFlashOverlay.ShowPath(TwoScreens, gif, 600, .1);
                Assert.Equal(new[] { true }, bands);
                Assert.True(Assert.Single(ChaosFlashOverlay.Shown).Topmost);
                Assert.Single(raises);
                bands.Clear(); raises.Clear();
                spawning.SetValue(null, true);
                CoreSettings.Current.ChaosPinOnTop = true;
                await ChaosFlashOverlay.ShowPath(TwoScreens, gif, 600, .1);
                Assert.Equal(new[] { true }, bands);
                Assert.True(Assert.Single(ChaosFlashOverlay.Shown).Topmost);
                Assert.Single(raises);
                // A dashboard wash whose pick is still running when an unpinned run starts follows the run (WPF :74).
                ChaosFlashOverlay.CloseActive();
                bands.Clear(); raises.Clear();
                CoreSettings.Current.ChaosPinOnTop = false;
                spawning.SetValue(null, false);
                using var picking = new System.Threading.ManualResetEventSlim();
                var delayed = ChaosFlashOverlay.ShowPick(TwoScreens, () => { picking.Wait(5000); return (gif, false); }, 600, .1);
                spawning.SetValue(null, true);
                picking.Set();
                await delayed;
                Assert.Equal(new[] { false, false }, bands);
                Assert.False(Assert.Single(ChaosFlashOverlay.Shown).Topmost);
                Assert.Empty(raises);
            }
            finally
            {
                ChaosFlashOverlay.CloseActive();
                ChaosFlashOverlay.SkipPlatformChecksForTests = false;
                ChaosFlashOverlay.Schedule = schedule;
                ChaosFlashOverlay.ConfigureWindow = configure;
                X11Overlay.RaiseRequestedForTests = oldRaise;
                CoreSettings.Current.ChaosPinOnTop = pin;
                spawning.SetValue(null, wasSpawning);
                Directory.Delete(dir, true);
            }
        });
    }

    [Fact]
    public async Task WashFadesOnTheCurveLoopsTheGifAndPanicClosesIt()
    {
        var gif = WriteGif(out var dir);
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            Setup();
            var steps = new List<(Action Run, TimeSpan At)>();
            var schedule = ChaosFlashOverlay.Schedule;
            try
            {
                ChaosFlashOverlay.SkipPlatformChecksForTests = true;
                ChaosFlashOverlay.Schedule = (a, t) => steps.Add((a, t));
                await ChaosFlashOverlay.ShowPath(TwoScreens, gif, 4500, 0.30);

                Assert.Single(ChaosFlashOverlay.Shown);
                Assert.Equal(new PixelPoint(0, 0), ChaosFlashOverlay.Shown[0].Position);
                Assert.Equal(3200, ChaosFlashOverlay.Shown[0].Width);
                Assert.True(ChaosFlashOverlay.IsAnimating);
                Assert.Equal(0, ChaosFlashOverlay.Alpha);
                var first = ChaosFlashOverlay.Shown[0].Spiral.Source;
                ChaosFlashOverlay.NextFrame();
                Assert.NotSame(first, ChaosFlashOverlay.Shown[0].Spiral.Source);

                // Fade-in lands on the peak at 500 ms; the last step is the close at 4500 + 700.
                Assert.Equal(TimeSpan.FromMilliseconds(5200), steps[^1].At);
                foreach (var s in steps) if (s.At <= TimeSpan.FromMilliseconds(500)) s.Run();
                Assert.Equal(0.30, ChaosFlashOverlay.Alpha, 10);

                // Panic: down now, and the pending fade steps are dead.
                PanicSurfaces.StopAll("chaos-flash test");
                Assert.False(ChaosFlashOverlay.IsShowing || ChaosFlashOverlay.IsAnimating);
                foreach (var s in steps.Take(steps.Count - 1)) s.Run();
                Assert.False(ChaosFlashOverlay.IsShowing);
                Assert.Equal(0, ChaosFlashOverlay.Alpha);

                // A newer wash is not closed by the old wash's last step; left alone it closes on its own.
                var stale = steps[^1];
                steps.Clear();
                await ChaosFlashOverlay.ShowPath(TwoScreens, gif, 600, 0.10);
                stale.Run();
                Assert.True(ChaosFlashOverlay.IsShowing);
                foreach (var s in steps.ToArray()) s.Run();
                Assert.False(ChaosFlashOverlay.IsShowing);
            }
            finally
            {
                ChaosFlashOverlay.CloseActive();
                ChaosFlashOverlay.SkipPlatformChecksForTests = false;
                ChaosFlashOverlay.Schedule = schedule;
                Directory.Delete(dir, true);
            }
        });
    }

    [Fact]
    public async Task StillUsesStageWidthAndACompletedWashReusesItsWindow()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-chaosflash-still-").FullName;
        var path = Path.Combine(dir, "wide.png");
        using (var bitmap = new SkiaSharp.SKBitmap(3000, 1000))
        using (var image = SkiaSharp.SKImage.FromBitmap(bitmap))
        using (var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100))
            File.WriteAllBytes(path, data.ToArray());
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            Setup();
            var schedule = ChaosFlashOverlay.Schedule;
            var oldRaise = X11Overlay.RaiseRequestedForTests;
            var raised = new List<global::Avalonia.Controls.TopLevel>();
            var steps = new List<(Action Run, TimeSpan At)>();
            try
            {
                X11Overlay.RaiseRequestedForTests = w =>
                {
                    if (!ChaosFlashOverlay.Shown.Any(flash => ReferenceEquals(flash, w))) return;
                    Assert.True(Assert.IsAssignableFrom<global::Avalonia.Controls.Window>(w).IsVisible);
                    raised.Add(w);
                };
                ChaosFlashOverlay.SkipPlatformChecksForTests = true;
                ChaosFlashOverlay.Schedule = (a, t) => steps.Add((a, t));
                await ChaosFlashOverlay.ShowPath(TwoScreens, path, 600, .1);
                var window = Assert.Single(ChaosFlashOverlay.Shown);
                Assert.Same(window, Assert.Single(raised));
                Assert.Equal(2560, ((global::Avalonia.Media.Imaging.Bitmap)window.Spiral.Source!).PixelSize.Width);
                Assert.False(ChaosFlashOverlay.IsAnimating);
                foreach (var step in steps.ToArray()) step.Run();
                Assert.False(ChaosFlashOverlay.IsShowing);
                Assert.Null(window.Spiral.Source);
                Assert.Contains(window, ChaosFlashOverlay.Shown);
                Assert.True(window.IsVisible);
                Assert.Equal(TimeSpan.FromSeconds(8), steps.Last().At);
                var hide = steps.Last().Run;
                hide();
                Assert.False(window.IsVisible);
                steps.Clear();
                // Other overlays can request a raise while the async decode yields to the dispatcher.
                var unrelated = new Window();
                try { unrelated.Show(); X11Overlay.Raise(unrelated); }
                finally { unrelated.Close(); }
                Assert.Single(raised);
                await ChaosFlashOverlay.ShowPath(TwoScreens, path, 600, .1);
                Assert.Same(window, Assert.Single(ChaosFlashOverlay.Shown));
                Assert.Equal(2, raised.Count); // retained window raised again after Show
                ChaosFlashOverlay.RaiseActive(); // WPF ChaosFlashOverlay.cs:82
                Assert.Equal(3, raised.Count);
                Assert.All(raised, w => Assert.Same(window, w));
                hide(); // a grace callback from the old wash cannot hide its replacement
                Assert.True(window.IsVisible);
                PanicSurfaces.StopAll("chaos-flash still test");
                Assert.Empty(ChaosFlashOverlay.Shown);
            }
            finally
            {
                ChaosFlashOverlay.CloseActive();
                ChaosFlashOverlay.SkipPlatformChecksForTests = false;
                ChaosFlashOverlay.Schedule = schedule;
                X11Overlay.RaiseRequestedForTests = oldRaise;
                Directory.Delete(dir, true);
            }
        });
    }

    [Fact]
    public async Task HeroIsLocalOnlyStillAndIndependentAndPanicClosesBothSurfaces()
    {
        var gif = WriteGif(out var dir);
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            Setup();
            var schedule = ChaosFlashOverlay.Schedule;
            try
            {
                ChaosFlashOverlay.SkipPlatformChecksForTests = true;
                ChaosFlashOverlay.Schedule = (_, _) => { };
                var shown = 0;
                await ChaosFlashOverlay.ShowHeroPath(TwoScreens, "https://example.invalid/poster.gif", false, () => shown++);
                Assert.Empty(ChaosFlashOverlay.HeroShown);
                Assert.Equal(0, shown);
                await ChaosFlashOverlay.ShowPath(TwoScreens, gif, 600, .1);
                var wash = Assert.Single(ChaosFlashOverlay.Shown);
                var frame = wash.Spiral.Source;
                var acceptedBeforeDecode = false;
                await ChaosFlashOverlay.ShowHeroPath(TwoScreens, gif, true, () =>
                {
                    acceptedBeforeDecode = ChaosFlashOverlay.HeroShown.Count == 1 && ChaosFlashOverlay.HeroShown[0].Spiral.Source == null;
                    shown++;
                });
                Assert.True(acceptedBeforeDecode);
                Assert.False(ChaosFlashOverlay.IsHeroAnimating);
                var hero = Assert.Single(ChaosFlashOverlay.HeroShown);
                Assert.NotSame(wash, hero);
                Assert.Equal(1, shown);
                Assert.Same(frame, wash.Spiral.Source);
                var heroFrame = hero.Spiral.Source;
                ChaosFlashOverlay.NextFrame();
                Assert.Same(heroFrame, hero.Spiral.Source);
                Assert.NotSame(frame, wash.Spiral.Source);
                ChaosFlashOverlay.StopHero();
                Assert.Null(hero.Spiral.Source);
                Assert.True(ChaosFlashOverlay.IsShowing && ChaosFlashOverlay.IsAnimating);
                await ChaosFlashOverlay.ShowHeroPath(TwoScreens, gif, false);
                Assert.True(ChaosFlashOverlay.IsHeroAnimating);
                Assert.Same(hero, Assert.Single(ChaosFlashOverlay.HeroShown));
                PanicSurfaces.StopAll("chaos-flash hero test");
                Assert.Empty(ChaosFlashOverlay.Shown);
                Assert.Empty(ChaosFlashOverlay.HeroShown);
            }
            finally
            {
                ChaosFlashOverlay.CloseActive();
                ChaosFlashOverlay.SkipPlatformChecksForTests = false;
                ChaosFlashOverlay.Schedule = schedule;
                Directory.Delete(dir, true);
            }
        });
    }

    [Fact]
    public Task RemoteUrlNeverReachesTheFileDecoder() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        if (!OperatingSystem.IsLinux()) return Task.CompletedTask;
        // On Linux this URL is also a valid relative file name. A file probe would decode it.
        var host = Guid.NewGuid().ToString("N") + ".invalid";
        var dir = Path.Combine("https:", host);
        var file = Path.Combine(dir, "poster.gif");
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllBytes(file, Convert.FromBase64String(TinyGif));
            var (frames, _) = ChaosFlashOverlay.Decode($"https://{host}/poster.gif", 640, false);
            try { Assert.Empty(frames); }
            finally { foreach (var frame in frames) frame.Dispose(); }
        }
        finally { Directory.Delete(dir, true); }
        return Task.CompletedTask;
    });

    [Fact]
    public void StageIncludesNegativeOriginsAndVerticalOffsets()
    {
        Assert.Equal(new PixelRect(-1600, -200, 3520, 1280),
            ChaosFlashOverlay.StageBounds(new[] { new PixelRect(-1600, -200, 1600, 900), new PixelRect(0, 0, 1920, 1080) }));
        Assert.Equal(default, ChaosFlashOverlay.StageBounds(Array.Empty<PixelRect>()));
    }

    [Fact]
    public async Task ShowPicksLocalPoolAndUsesChosenScreenOrVirtualStage()
    {
        var gif = WriteGif(out var dir);
        Directory.CreateDirectory(Path.Combine(dir, "images"));
        File.Move(gif, Path.Combine(dir, "images", "tiny.gif"));
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            Setup();
            var oldAssets = CorePaths.EffectiveAssetsProvider;
            var oldQuery = ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride;
            var schedule = ChaosFlashOverlay.Schedule;
            try
            {
                CorePaths.EffectiveAssetsProvider = () => dir;
                ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride = _ =>
                    TwoScreens.Select((b, i) => MultiMonitorResultTests.MakeScreen(1, b, b, i == 0)).ToArray();
                ChaosFlashOverlay.SkipPlatformChecksForTests = true;
                ChaosFlashOverlay.Schedule = (_, _) => { };
                CoreSettings.Current.GlobalTargetMonitor = 1;
                CoreSettings.Current.DualMonitorEnabled = false;
                ChaosFlashOverlay.Show(new global::Avalonia.Controls.Border());
                await ChaosFlashOverlay.LastShow!;
                var secondary = Assert.Single(ChaosFlashOverlay.Shown);
                Assert.Equal(1280, secondary.Width);
                Assert.Equal(new PixelPoint(1920, 0), secondary.Position);
                Assert.NotNull(secondary.Spiral.Source);
                CoreSettings.Current.GlobalTargetMonitor = -1;
                CoreSettings.Current.DualMonitorEnabled = true;
                ChaosFlashOverlay.Show(new global::Avalonia.Controls.Border());
                await ChaosFlashOverlay.LastShow!;
                var stage = Assert.Single(ChaosFlashOverlay.Shown);
                Assert.Equal(3200, stage.Width);
                // WPF ChaosFlashOverlay.LayoutTiles: one picture per screen, the second reads the first's frame.
                var tiles = ((global::Avalonia.Controls.Panel)stage.Content!).Children.OfType<global::Avalonia.Controls.Image>().ToArray();
                Assert.Equal(2, tiles.Length);
                Assert.Same(stage.Spiral, tiles[0]);
                Assert.Equal((1920d, 1280d, 1024d), (tiles[1].Margin.Left, tiles[1].Width, tiles[1].Height));
                Assert.Same(stage.Spiral.Source, tiles[1].Source);
                CoreSettings.Current.DualMonitorEnabled = false;
                ChaosFlashOverlay.Show(new global::Avalonia.Controls.Border());
                await ChaosFlashOverlay.LastShow!;
                Assert.Single(((global::Avalonia.Controls.Panel)Assert.Single(ChaosFlashOverlay.Shown).Content!).Children.OfType<global::Avalonia.Controls.Image>());
            }
            finally
            {
                ChaosFlashOverlay.CloseActive();
                ChaosFlashOverlay.SkipPlatformChecksForTests = false;
                ChaosFlashOverlay.Schedule = schedule;
                CorePaths.EffectiveAssetsProvider = oldAssets;
                ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride = oldQuery;
                Directory.Delete(dir, true);
            }
        });
    }

    // WPF EffectPayloadFiring.cs:58-59: a popped braindrain bubble (Chaos, or the dashboard glitch trigger)
    // opens the wash through the shared payload host; panic takes it down.
    [Theory]
    [InlineData(null)]
    [InlineData(0.3)]
    public async Task BraindrainPayloadOpensTheWashAndPanicClosesIt(double? opacity)
    {
        var gif = WriteGif(out var dir);
        Directory.CreateDirectory(Path.Combine(dir, "images"));
        File.Move(gif, Path.Combine(dir, "images", "tiny.gif"));
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            Setup();
            var oldAssets = CorePaths.EffectiveAssetsProvider;
            var oldQuery = ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride;
            var schedule = ChaosFlashOverlay.Schedule;
            var dual = CoreSettings.Current.DualMonitorEnabled;
            var lifetimeField = typeof(Application).GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .Single(f => typeof(IApplicationLifetime).IsAssignableFrom(f.FieldType));
            var oldLifetime = Application.Current!.ApplicationLifetime;
            var main = new Window();
            try
            {
                CorePaths.EffectiveAssetsProvider = () => dir;
                ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride = _ =>
                    TwoScreens.Select((b, i) => MultiMonitorResultTests.MakeScreen(1, b, b, i == 0)).ToArray();
                ChaosFlashOverlay.SkipPlatformChecksForTests = true;
                ChaosFlashOverlay.Schedule = (_, _) => { };
                CoreSettings.Current.DualMonitorEnabled = false;
                lifetimeField.SetValue(Application.Current, new ClassicDesktopStyleApplicationLifetime { MainWindow = main });
                var before = ChaosFlashOverlay.LastShow;
                BubblePayloadHost.Fire(new ConditioningControlPanel.Services.Chaos.OverlayPayload("braindrain", opacity));
                Assert.NotSame(before, ChaosFlashOverlay.LastShow);
                await ChaosFlashOverlay.LastShow!;
                Assert.NotNull(Assert.Single(ChaosFlashOverlay.Shown).Spiral.Source);
                PanicSurfaces.StopAll("braindrain payload test");
                Assert.Empty(ChaosFlashOverlay.Shown);
            }
            finally
            {
                lifetimeField.SetValue(Application.Current, oldLifetime);
                main.Close();
                ChaosFlashOverlay.CloseActive();
                ChaosFlashOverlay.SkipPlatformChecksForTests = false;
                ChaosFlashOverlay.Schedule = schedule;
                CoreSettings.Current.DualMonitorEnabled = dual;
                CorePaths.EffectiveAssetsProvider = oldAssets;
                ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride = oldQuery;
                Directory.Delete(dir, true);
            }
        });
    }

    [Fact]
    public async Task PanicOrphansAnInFlightDecode()
    {
        var gif = WriteGif(out var dir);
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            Setup();
            var oldQuery = ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride;
            try
            {
                ChaosFlashOverlay.SkipPlatformChecksForTests = true;
                // Real screens, so the queued hero would show if panic did not orphan it.
                var screens = TwoScreens.Select((b, i) => MultiMonitorResultTests.MakeScreen(1, b, b, i == 0)).ToArray();
                ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride = _ => screens;
                var shown = 0;
                var heroBefore = ChaosFlashOverlay.LastHeroShow;
                ChaosFlashOverlay.ShowHero(new global::Avalonia.Controls.Border(), gif, 600, .1, false, () => shown++);
                var pending = ChaosFlashOverlay.ShowPath(TwoScreens, gif, 600, .1);
                PanicSurfaces.StopAll("pending chaos-flash test");
                await pending;
                await global::Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { });
                if (ChaosFlashOverlay.LastHeroShow is { } hero && hero != heroBefore) await hero;
                Assert.Equal(0, shown);
                Assert.Empty(ChaosFlashOverlay.HeroShown);
                Assert.Empty(ChaosFlashOverlay.Shown);
            }
            finally
            {
                ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride = oldQuery;
                ChaosFlashOverlay.CloseActive();
                ChaosFlashOverlay.SkipPlatformChecksForTests = false;
                Directory.Delete(dir, true);
            }
        });
    }

    [Fact]
    public void DecodeKeepsAtMostMaxFramesStridedAcrossTheAnimation() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup(); // Bitmap creation needs Skia even when this is the first test in the process.
        var gif = WriteGif(out var dir);
        try
        {
            var (frames, delay) = SpiralOverlay.Decode(gif, 0, maxFrames: 2);   // 3 frames x 30 ms -> every 2nd
            try
            {
                Assert.Equal(2, frames.Count);
                Assert.Equal(TimeSpan.FromMilliseconds(60), delay);
            }
            finally { foreach (var f in frames) f.Dispose(); }
        }
        finally { Directory.Delete(dir, true); }
    });

    [Fact]
    public void OversizedAnimationWashesAsOneCappedStill() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup();
        var dir = Directory.CreateTempSubdirectory("ccp-chaosflash-").FullName;
        var gif = Path.Combine(dir, "huge.gif");
        File.WriteAllBytes(gif, ChaosGifCascadeOverlayTests.BuildGif(4097, 2));   // past WPF's 4096x4096 canvas cap
        try
        {
            var (frames, _) = ChaosFlashOverlay.Decode(gif, 3000, false);
            try
            {
                Assert.Single(frames);
                Assert.Equal(ChaosFlashWash.MaxDecodeDim, frames[0].PixelSize.Width);
            }
            finally { foreach (var f in frames) f.Dispose(); }
        }
        finally { Directory.Delete(dir, true); }
    });

    [Fact]
    public async Task APlatformWithoutClickThroughShowsNothing()
    {
        var gif = WriteGif(out var dir);
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            Setup();
            var schedule = ChaosFlashOverlay.Schedule;
            try
            {
                ChaosFlashOverlay.Schedule = (_, _) => { };
                await ChaosFlashOverlay.ShowPath(TwoScreens, gif, 4500, 0.30);   // headless windows: no X11 click-through
                Assert.False(ChaosFlashOverlay.IsShowing || ChaosFlashOverlay.IsAnimating);
                var shown = 0;
                await ChaosFlashOverlay.ShowHeroPath(TwoScreens, gif, false, () => shown++);
                Assert.Empty(ChaosFlashOverlay.HeroShown);
                Assert.Equal(0, shown);
            }
            finally
            {
                ChaosFlashOverlay.CloseActive();
                ChaosFlashOverlay.ResetRefusalForTests();
                ChaosFlashOverlay.Schedule = schedule;
                Directory.Delete(dir, true);
            }
        });
    }

    internal static string WriteGif(out string dir)
    {
        dir = Directory.CreateTempSubdirectory("ccp-chaosflash-").FullName;
        var gif = Path.Combine(dir, "tiny.gif");
        File.WriteAllBytes(gif, Convert.FromBase64String(TinyGif));
        return gif;
    }

    private static void Setup()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }
}
