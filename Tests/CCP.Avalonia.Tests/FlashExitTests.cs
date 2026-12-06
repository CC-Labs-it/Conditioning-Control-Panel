using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class FlashExitTests
{
    private static void EnsureApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<AvApp>().WithInterFont()
                .With(ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                .ConfigureFonts(ConditioningControlPanel.Avalonia.Platform.AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private sealed class SteppedClock : TimeProvider
    {
        public long Now = TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    private sealed class SettingsScope : IDisposable
    {
        private readonly Func<SettingsService?>? _provider = CoreSettings.ServiceProvider;
        private readonly TimeProvider _clock = FlashOverlay.Clock;
        private readonly string _dir = Directory.CreateTempSubdirectory("ccp-flash-exit-").FullName;
        public SettingsService Service { get; }

        public SettingsScope(SteppedClock? clock = null)
        {
            Service = new SettingsService(Path.Combine(_dir, "settings.json"));
            (Service.Current.FlashOpacity, Service.Current.FadeDuration, Service.Current.GentleVisuals, Service.Current.GentleFadeSeconds) = (80, 50, false, 0.75);
            CoreSettings.ServiceProvider = () => Service;
            if (clock != null) FlashOverlay.Clock = clock;
        }

        public void Dispose()
        {
            FlashOverlay.Clock = _clock;
            CoreSettings.ServiceProvider = _provider;
            try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        }
    }

    private static void Step(FlashOverlayWindow w, SteppedClock clock, double seconds, double dt = 0.016)
    {
        var end = clock.Now + (long)(seconds * TimeSpan.TicksPerSecond);
        var inc = (long)(dt * TimeSpan.TicksPerSecond);
        while (clock.Now < end) { clock.Now = Math.Min(end, clock.Now + inc); w.FadeFrame(); }
    }

    // WPF FlashService.cs:3555-3647: past expiry, target is 0 so fade reverses from current alpha without brightening.
    [Fact]
    public Task Expire_during_fade_in_reverses_from_current_alpha_without_brightening_and_closes() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var scope = new SettingsScope();
        EnsureApp();
        var w = new FlashOverlayWindow();
        var closed = false;
        w.Closed += (_, _) => closed = true;
        try
        {
            w.Show();
            w.Run(0.8, TimeSpan.FromMilliseconds(800), TimeSpan.FromSeconds(10));
            var wait = Stopwatch.StartNew();
            while (w.DisplayedAlpha < 0.08 && wait.Elapsed < TimeSpan.FromSeconds(2)) await Task.Delay(15);
            var peak = w.DisplayedAlpha;
            Assert.InRange(peak, 0.05, 0.6);
            w.Expire();
            var prev = peak;
            wait.Restart();
            while (!closed && wait.Elapsed < TimeSpan.FromSeconds(3))
            {
                await Task.Delay(10);
                var now = w.DisplayedAlpha;
                Assert.True(now <= prev + 1e-9, $"alpha brightened after Expire: {prev:0.000} -> {now:0.000} (peak {peak:0.000})");
                prev = now;
            }
            Assert.True(closed);
            Assert.Equal(0, w.DisplayedAlpha, 6);
        }
        finally { w.Close(); }
    });

    [Fact]
    public Task Close_during_fade_in_stops_further_alpha_writes() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var scope = new SettingsScope();
        EnsureApp();
        var w = new FlashOverlayWindow();
        try
        {
            w.Show();
            w.Run(0.8, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(10));
            var wait = Stopwatch.StartNew();
            while (w.DisplayedAlpha == 0 && wait.Elapsed < TimeSpan.FromSeconds(2)) await Task.Delay(15);
            var atClose = w.DisplayedAlpha;
            Assert.InRange(atClose, 0.001, 0.799);
            w.Close();
            await Task.Delay(350);
            Assert.Equal(atClose, w.DisplayedAlpha, 9);
        }
        finally { w.Close(); }
    });

    // WPF FlashService.cs:3555-3647: Opacity and FadeDuration sliders are read live every frame.
    [Fact]
    public Task Opacity_and_fade_sliders_update_a_live_flash_window() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var clock = new SteppedClock();
        using var scope = new SettingsScope(clock);
        EnsureApp();
        var s = scope.Service.Current;
        (s.FlashOpacity, s.FadeDuration) = (60, 100);
        var w = new FlashOverlayWindow();
        var closed = false;
        w.Closed += (_, _) => closed = true;
        try
        {
            w.Show();
            w.Run(0.6, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5));
            Step(w, clock, 1.0); Assert.Equal(0.6, w.DisplayedAlpha, 6);
            s.FlashOpacity = 90; Step(w, clock, 0.5); Assert.Equal(0.9, w.DisplayedAlpha, 6);
            s.FlashOpacity = 40; Step(w, clock, 0.6); Assert.Equal(0.4, w.DisplayedAlpha, 6); Assert.False(closed);
            s.FadeDuration = 200; // 2 s full ramp: fade-out from 0.4 takes 0.8 s
            Step(w, clock, 2.9); Assert.True(w.IsFadingOut);
            Step(w, clock, 0.4); Assert.InRange(w.DisplayedAlpha, 0.15, 0.25); Assert.False(closed);
            Step(w, clock, 0.5); Assert.True(closed); Assert.Equal(0, w.DisplayedAlpha, 6);
        }
        finally { w.Close(); }
        return Task.CompletedTask;
    });

    // WPF FlashService.cs:3546: a stalled frame advances the ramp by at most 0.1 s.
    [Fact]
    public Task A_stalled_frame_moves_the_ramp_at_most_a_tenth_of_a_second() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var clock = new SteppedClock();
        using var scope = new SettingsScope(clock);
        EnsureApp();
        var s = scope.Service.Current;
        (s.FlashOpacity, s.FadeDuration) = (80, 100);
        var w = new FlashOverlayWindow();
        try
        {
            w.Show();
            w.Run(0.8, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10));
            clock.Now += TimeSpan.TicksPerSecond / 2;
            w.FadeFrame();
            Assert.Equal(0.1, w.DisplayedAlpha, 6);
        }
        finally { w.Close(); }
        return Task.CompletedTask;
    });

    // WPF FlashService.cs:3562-3563: GentleVisuals lengthens live fade-in and fade-out without shortening slower fades.
    [Fact]
    public Task Gentle_visuals_updates_reach_a_live_flash_window() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var clock = new SteppedClock();
        using var scope = new SettingsScope(clock);
        EnsureApp();
        var s = scope.Service.Current;
        (s.FlashOpacity, s.FadeDuration) = (80, 20);
        var w = new FlashOverlayWindow();
        var closed = false;
        w.Closed += (_, _) => closed = true;
        try
        {
            w.Show();
            w.Run(0.8, TimeSpan.FromSeconds(0.2), TimeSpan.FromSeconds(10));
            Step(w, clock, 0.05); Assert.InRange(w.DisplayedAlpha, 0.20, 0.28);
            (s.GentleVisuals, s.GentleFadeSeconds) = (true, 2.0);
            Step(w, clock, 0.2); Assert.InRange(w.DisplayedAlpha, 0.30, 0.40);
            s.GentleVisuals = false; Step(w, clock, 0.2); Assert.Equal(0.8, w.DisplayedAlpha, 6);
            w.Expire();
            (s.GentleVisuals, s.GentleFadeSeconds) = (true, 1.6);
            Step(w, clock, 0.4); Assert.InRange(w.DisplayedAlpha, 0.50, 0.60); Assert.False(closed);
            Step(w, clock, 1.0); Assert.True(closed); Assert.Equal(0, w.DisplayedAlpha, 6);
        }
        finally { w.Close(); }
        return Task.CompletedTask;
    });

    // WPF FlashService.cs:3496-3502: quantiser skips sub-epsilon steps and always writes exact target and 0.
    [Fact]
    public void ShouldWriteAlpha_quantises_steps_and_always_lands_terminals()
    {
        const double eps = 1.0 / 32.0;
        Assert.False(FlashOverlayWindow.ShouldWriteAlpha(0.50, 0.51, 1.0, eps));
        Assert.True(FlashOverlayWindow.ShouldWriteAlpha(0.50, 0.50 + eps, 1.0, eps));
        Assert.True(FlashOverlayWindow.ShouldWriteAlpha(0.999, 1.0, 1.0, eps));
        Assert.True(FlashOverlayWindow.ShouldWriteAlpha(0.001, 0.0, 0.0, eps));
        Assert.False(FlashOverlayWindow.ShouldWriteAlpha(0.5, double.NaN, 1.0, eps));
        int writes = 0; double last = 0, alpha = 0;
        while (alpha < 1.0)
        {
            alpha = Math.Min(1.0, alpha + 1.0 / 240.0);
            if (FlashOverlayWindow.ShouldWriteAlpha(last, alpha, 1.0, eps)) { writes++; last = alpha; }
        }
        Assert.Equal(1.0, last, 9);
        Assert.InRange(writes, 1, 33);
    }
}
