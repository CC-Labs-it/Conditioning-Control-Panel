using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaster;
using ConditioningControlPanel.Services.Flash;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>Natasha's red flash roll, blinking halo, 4 s draining dodge ring, and lifetime floor
/// (WPF FlashService.cs:725-744, 1878-1890, 1929-1933, 1989, 2042-2047, 2734, 3205-3234).</summary>
public sealed class FlashNatashaTests
{
    private sealed class SteppedClock : TimeProvider
    {
        public long Now = 1_000_000;
        public override long GetTimestamp() => Now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    private sealed class FixedRollRandom(int value) : Random
    {
        public override int Next(int maxValue) => value < maxValue ? value : 0;
        public override double NextDouble() => 0.99;
    }

    private sealed class DummyHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
    }

    private static Task OnUi(Action<AppSettings, SteppedClock> body) =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<AvApp>().WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            FlashOverlay.ResetClosedForTests();
            var s = CoreSettings.Current;
            var saved = (s.ChasterFlashDodge, s.ChasterTabEnabled, s.ChasterLockId, s.ChasterPaused,
                Prices: s.ChasterPrices?.ToList(), s.FlashGlowEnabled, s.PerformanceMode, s.AutoPerformanceMode,
                s.PerkEffects, s.FlashMotionStyle, s.UnifiedOverlayHost, s.FlashSolidMode, s.FlashStayUntilPopped);
            var (beatWas, clockWas, present, rngWas, deckWas, idleWas, xpWas, granted, chasterWas, getSec, setSec) = (
                BeatLoop.Time, FlashOverlay.Clock, FlashOverlay.Present, FlashOverlay.Rng, FlashOverlay.DeckOn,
                FlashOverlay.IdleSeconds, CoreProgression.AddXPProvider, PrizeOwnership.IsGranted, ChasterHead.Service,
                CoreSecrets.RetrieveProvider, CoreSecrets.StoreProvider);
            var dir = Directory.CreateTempSubdirectory("ccp-flash-natasha-").FullName;
            var secrets = new Dictionary<string, string?>();
            var clock = new SteppedClock();
            ChasterService? chaster = null;
            try
            {
                (FlashOverlay.Clock, BeatLoop.Time, FlashOverlay.Present, FlashOverlay.DeckOn, FlashOverlay.IdleSeconds) =
                    (clock, clock, (_, _, _) => true, () => false, () => 0);
                (CoreProgression.AddXPProvider, PrizeOwnership.IsGranted) = ((_, _) => { }, _ => false);
                (CoreSecrets.RetrieveProvider, CoreSecrets.StoreProvider) = (k => secrets.GetValueOrDefault(k), (k, v) => secrets[k] = v);
                new SecretChasterTokenStore().Write(new ChasterStoredTokens("acc", "ref", DateTime.UtcNow.AddHours(1)));
                (s.ChasterTabEnabled, s.ChasterLockId, s.ChasterPaused, s.ChasterFlashDodge, s.FlashGlowEnabled,
                    s.PerformanceMode, s.AutoPerformanceMode, s.PerkEffects, s.FlashMotionStyle, s.UnifiedOverlayHost,
                    s.FlashSolidMode, s.FlashStayUntilPopped) =
                    (true, "l1", false, true, false, false, false, PerkEffectsMode.Off, FlashMotionStyle.Still, false, false, false);
                s.ChasterPrices = new List<string> { NatashasFavourite.EventId };
                chaster = new ChasterService(new ChasterClient(new DummyHandler()), new SecretChasterTokenStore(),
                    System.IO.Path.Combine(dir, "tab.json"),
                    () => new ChasterOptions(s.ChasterTabEnabled, s.ChasterLockId,
                        new HashSet<string>(s.ChasterPrices ?? new List<string>(), StringComparer.Ordinal), Paused: s.ChasterPaused));
                ChasterHead.Service = chaster;
                body(s, clock);
            }
            finally
            {
                FlashOverlay.CloseAll(false);
                ChasterHead.Service = chasterWas;
                chaster?.Dispose();
                (BeatLoop.Time, FlashOverlay.Clock, FlashOverlay.Present, FlashOverlay.Rng, FlashOverlay.DeckOn,
                    FlashOverlay.IdleSeconds, CoreProgression.AddXPProvider, PrizeOwnership.IsGranted,
                    CoreSecrets.RetrieveProvider, CoreSecrets.StoreProvider) =
                    (beatWas, clockWas, present, rngWas, deckWas, idleWas, xpWas, granted, getSec, setSec);
                (s.ChasterFlashDodge, s.ChasterTabEnabled, s.ChasterLockId, s.ChasterPaused, s.FlashGlowEnabled,
                    s.PerformanceMode, s.AutoPerformanceMode, s.PerkEffects, s.FlashMotionStyle, s.UnifiedOverlayHost,
                    s.FlashSolidMode, s.FlashStayUntilPopped) =
                    (saved.ChasterFlashDodge, saved.ChasterTabEnabled, saved.ChasterLockId, saved.ChasterPaused, saved.FlashGlowEnabled,
                        saved.PerformanceMode, saved.AutoPerformanceMode, saved.PerkEffects, saved.FlashMotionStyle, saved.UnifiedOverlayHost,
                        saved.FlashSolidMode, saved.FlashStayUntilPopped);
                s.ChasterPrices = saved.Prices ?? new List<string>();
                try { Directory.Delete(dir, true); } catch { }
            }
            return Task.CompletedTask;
        });

    // Captured at construction, before OnUi swaps the seam (a static initializer runs lazily, inside it).
    private readonly Func<int> _productionIdleSeconds = FlashOverlay.IdleSeconds;
    private static Screen? _screen;
    private static FlashOverlayWindow ShowOne(TimeSpan? lifetime = null, bool clickable = true, int hydra = 0)
    {
        if (_screen is null) { var p = new Window(); _screen = p.Screens.All[0]; p.Close(); }
        var pic = new Bitmap(AssetLoader.Open(new Uri("avares://CCP.Avalonia/Resources/features/flash.png")));
        Assert.True(FlashOverlay.Show(pic, new PixelRect(100, 100, 400, 300), "a.png", _screen, 1, TimeSpan.Zero,
            lifetime ?? TimeSpan.FromSeconds(2), clickable, ambient: false, hydra));
        return FlashOverlay.Active[^1].Window;
    }

    private static Arc? FindDodgeArc(FlashOverlayWindow w) => w.GetVisualDescendants().OfType<Arc>().FirstOrDefault();

    [Fact]
    public Task Natasha_roll_applies_blinking_red_halo_draining_ring_and_min_lifetime() => OnUi((s, clock) =>
    {
        FlashOverlay.Rng = new Random(12345);
        var redCount = 0;
        for (var i = 0; i < 200; i++) { var c = ShowOne(); if (c.IsNatasha && FindDodgeArc(c) != null) redCount++; FlashOverlay.CloseAll(false); }
        Assert.InRange(redCount, 10, 35);

        FlashOverlay.Rng = new FixedRollRandom(0);
        var w = ShowOne(TimeSpan.FromSeconds(2));
        Assert.True(w.IsNatasha);
        Assert.Equal(w.SpawnedAt + TimeSpan.FromMilliseconds(NatashasFavourite.DodgeMs).Ticks, w.NatashaDodgeUntil);
        Assert.Equal(w.SpawnedAt + TimeSpan.FromMilliseconds(NatashasFavourite.DodgeMinLifetimeMs).Ticks, w.ExpiresAt);
        Assert.Equal(1, w.GlowShadow.Count);
        Assert.Equal(NatashasFavourite.HaloBlurDip, w.GlowShadow[0].Blur, 6);
        Assert.Equal((NatashasFavourite.R, NatashasFavourite.G, NatashasFavourite.B), (w.GlowShadow[0].Color.R, w.GlowShadow[0].Color.G, w.GlowShadow[0].Color.B));
        var restAlpha = (byte)Math.Clamp(NatashasFavourite.HaloOpacity * 255, 0, 255);
        var peakAlpha = (byte)Math.Clamp((NatashasFavourite.HaloOpacity + 2.0 * NatashasFavourite.WashPeak) * 255, 0, 255);
        Assert.Equal(restAlpha, w.GlowShadow[0].Color.A);

        var arc = Assert.IsType<Arc>(FindDodgeArc(w));
        Assert.Equal(360, arc.SweepAngle, 3);
        Assert.True(w.Pulsing);
        clock.Now += TimeSpan.FromSeconds(NatashasFavourite.PulseSec / 2).Ticks; BeatLoop.StepAll();
        Assert.Equal(peakAlpha, w.GlowShadow[0].Color.A);
        clock.Now += TimeSpan.FromSeconds(NatashasFavourite.PulseSec / 2).Ticks; BeatLoop.StepAll();
        Assert.Equal(restAlpha, w.GlowShadow[0].Color.A);
        clock.Now += TimeSpan.FromSeconds(NatashasFavourite.PulseGapSec + NatashasFavourite.PulseSec / 2).Ticks; BeatLoop.StepAll();
        Assert.Equal(peakAlpha, w.GlowShadow[0].Color.A);

        clock.Now = w.SpawnedAt + TimeSpan.FromMilliseconds(NatashasFavourite.DodgeMs / 2).Ticks; BeatLoop.StepAll();
        Assert.Equal(180, arc.SweepAngle, 2);
        clock.Now = w.SpawnedAt + TimeSpan.FromMilliseconds(NatashasFavourite.DodgeMs).Ticks; BeatLoop.StepAll();
        Assert.Equal(0, arc.SweepAngle, 2);
        Assert.False(arc.IsEffectivelyVisible);
        Assert.True(w.Pulsing);
        w.Close();
        Assert.False(w.Pulsing);

        var longFlash = ShowOne(TimeSpan.FromSeconds(8));
        Assert.Equal(longFlash.SpawnedAt + TimeSpan.FromSeconds(8).Ticks, longFlash.ExpiresAt);
        Assert.True(longFlash.NatashaDodgeRing?.IsVisible);
        longFlash.BeginExit(FlashExit.Begin(FlashExitStyle.Pop, MotionLevel.Full, seed: 1));
        Assert.False(longFlash.NatashaDodgeRing?.IsVisible);
    });

    [Fact]
    public Task Natasha_performance_tier_skips_halo_but_keeps_ring_and_stops_loop_at_4s() => OnUi((s, clock) =>
    {
        s.PerformanceMode = true;
        FlashOverlay.Rng = new FixedRollRandom(0);
        var w = ShowOne(TimeSpan.FromSeconds(2));
        Assert.True(w.IsNatasha);
        Assert.Equal(0, w.GlowShadow.Count);
        var arc = Assert.IsType<Arc>(FindDodgeArc(w));
        Assert.Equal(360, arc.SweepAngle, 3);
        Assert.Equal(w.SpawnedAt + TimeSpan.FromMilliseconds(NatashasFavourite.DodgeMinLifetimeMs).Ticks, w.ExpiresAt);
        Assert.True(w.Pulsing);
        clock.Now = w.SpawnedAt + TimeSpan.FromMilliseconds(NatashasFavourite.DodgeMs).Ticks; BeatLoop.StepAll();
        Assert.False(arc.IsEffectivelyVisible);
        Assert.False(w.Pulsing);
    });

    [Fact]
    public Task Natasha_gates_and_exclusions_block_roll_and_skip_deck() => OnUi((s, _) =>
    {
        FlashOverlay.Rng = new FixedRollRandom(0);
        s.ChasterFlashDodge = false; Assert.False(ShowOne().IsNatasha); FlashOverlay.CloseAll(false); s.ChasterFlashDodge = true;
        s.ChasterPrices = new List<string>(); Assert.False(ShowOne().IsNatasha); FlashOverlay.CloseAll(false); s.ChasterPrices = new List<string> { NatashasFavourite.EventId };
        Assert.False(ShowOne(clickable: false).IsNatasha); FlashOverlay.CloseAll(false);
        s.FlashSolidMode = true; Assert.False(ShowOne(clickable: true).IsNatasha); FlashOverlay.CloseAll(false); s.FlashSolidMode = false;
        FlashOverlay.IdleSeconds = () => NatashasFavourite.DodgeIdleSec; Assert.False(ShowOne().IsNatasha); FlashOverlay.CloseAll(false); FlashOverlay.IdleSeconds = () => 0;
        // The first flash of a burst sees a fresh 61 s idle, not the previous cached read (WPF FlashService.cs:1880).
        var fresh = DesktopIdle.FreshReader;
        (FlashOverlay.IdleSeconds, DesktopIdle.FreshReader) = (_productionIdleSeconds, () => NatashasFavourite.DodgeIdleSec + 1);
        try { Assert.False(ShowOne().IsNatasha); FlashOverlay.CloseAll(false); }
        finally { (FlashOverlay.IdleSeconds, DesktopIdle.FreshReader) = (() => 0, fresh); }
        Assert.False(ShowOne(hydra: 1).IsNatasha); FlashOverlay.CloseAll(false);
        FlashOverlay.DeckOn = () => true;
        var red = ShowOne();
        Assert.True(red.IsNatasha);
        Assert.NotNull(FindDodgeArc(red));
        Assert.Null(red.Deck);
    });
}
