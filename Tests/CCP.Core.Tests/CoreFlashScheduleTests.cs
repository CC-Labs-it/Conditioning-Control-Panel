using ConditioningControlPanel;
using Xunit;

namespace CCP.Core.Tests;

// WPF FlashService.ScheduleNextFlash / TriggerFlash rules, now CoreFlash.
[Collection(SessionStatics.Name)]
public sealed class CoreFlashScheduleTests
{
    [Theory]
    [InlineData(60, 0.5, 60)]      // 3600/60, no jitter at mid roll
    [InlineData(60, 0.0, 42)]      // -30%
    [InlineData(60, 0.999999, 78)] // ~+30%
    [InlineData(0, 0.5, 3600)]     // frequency floors at 1/hour
    [InlineData(180, 0.0, 14)]     // 20 s -30%
    [InlineData(3600, 0.0, 3)]     // 0.7 s floors at 3 s
    public void Interval_is_3600_over_frequency_jittered_30pct_min_3s(int freq, double roll, double expected)
        => Assert.Equal(expected, CoreFlash.NextIntervalSeconds(freq, roll), 3);

    [Fact]
    public void Switched_off_interval_uses_the_five_second_disabled_recheck()
    {
        Assert.Equal(CoreFlash.DisabledRecheck.TotalSeconds, CoreFlash.NextIntervalSeconds(enabled: false, frequency: 60, roll: 0.5), 6);
        Assert.True(CoreFlash.DisabledRecheck <= System.TimeSpan.FromSeconds(10));
        Assert.Equal(60.0, CoreFlash.NextIntervalSeconds(enabled: true, frequency: 60, roll: 0.5), 6);
    }

    [Theory]
    [InlineData(true, true, false, false, true)]
    [InlineData(false, true, false, false, false)] // stopped
    [InlineData(true, false, false, false, false)] // feature off
    [InlineData(true, true, true, false, false)]   // previous burst still spawning
    [InlineData(true, true, false, true, false)]   // display change settling
    public void Tick_fires_only_when_running_enabled_idle_and_display_settled(bool running, bool enabled, bool busy, bool settling, bool fires)
        => Assert.Equal(fires, CoreFlash.ShouldFire(running, enabled, busy, settling));

    // WPF FlashService :682: with "suppress flashes" on, a do-not-disturb app in front skips the
    // scheduled spawn; another app in front lets it through.
    [Fact]
    public void The_scheduler_tick_fires_the_ambient_provider_not_the_point_fired_one()
    {
        var s = CoreSettings.Current;
        var enabled = s.FlashEnabled;
        var (show, ambient) = (CoreFlash.ShowProvider, CoreFlash.AmbientShowProvider);
        var tick = typeof(CoreFlash).GetMethod("OnTick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        int point = 0, scheduled = 0;
        try
        {
            s.FlashEnabled = true;
            CoreFlash.ShowProvider = () => point++;
            CoreFlash.AmbientShowProvider = () => scheduled++;
            CoreFlash.Start();
            tick.Invoke(null, new object?[] { null });
            Assert.Equal((0, 1), (point, scheduled));
        }
        finally
        {
            CoreFlash.Stop();
            s.FlashEnabled = enabled;
            (CoreFlash.ShowProvider, CoreFlash.AmbientShowProvider) = (show, ambient);
        }
    }

    private sealed class Sink : Serilog.Core.ILogEventSink
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Messages { get; } = new();
        public void Emit(Serilog.Events.LogEvent e) => Messages.Enqueue(e.RenderMessage());
    }

    [Fact]
    public void A_tick_skipped_because_a_burst_is_busy_leaves_a_log_line()
    {
        var s = CoreSettings.Current;
        var (enabled, busy, ambient, previous) = (s.FlashEnabled, CoreFlash.IsBusyProvider, CoreFlash.AmbientShowProvider, Serilog.Log.Logger);
        var tick = typeof(CoreFlash).GetMethod("OnTick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var sink = new Sink();
        using var logger = new Serilog.LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        var shown = 0;
        try
        {
            s.FlashEnabled = true;
            CoreFlash.IsBusyProvider = () => true;
            CoreFlash.AmbientShowProvider = () => shown++;
            CoreFlash.Start();
            Serilog.Log.Logger = logger;
            tick.Invoke(null, new object?[] { null });
            Assert.Equal(0, shown);
            Assert.Contains(sink.Messages, m => m.StartsWith("Flash skipped"));
        }
        finally
        {
            CoreFlash.Stop();
            Serilog.Log.Logger = previous;
            (s.FlashEnabled, CoreFlash.IsBusyProvider, CoreFlash.AmbientShowProvider) = (enabled, busy, ambient);
        }
    }

    [Fact]
    public void Dnd_app_in_front_skips_the_scheduled_flash()
    {
        var s = CoreSettings.Current;
        var (list, on, enabled) = (s.DndProcessList, s.DndSuppressFlashes, s.FlashEnabled);
        var (show, front0) = (CoreFlash.ShowProvider, ConditioningControlPanel.Services.UI.DndGuard.ForegroundProcess);
        var tick = typeof(CoreFlash).GetMethod("OnTick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        int shown = 0;
        var front = "mpv";
        try
        {
            (s.DndProcessList, s.DndSuppressFlashes, s.FlashEnabled) = (new System.Collections.Generic.List<string> { "mpv" }, true, true);
            CoreFlash.ShowProvider = () => shown++;
            ConditioningControlPanel.Services.UI.DndGuard.ForegroundProcess = () => front;
            ConditioningControlPanel.Services.UI.DndGuard.ResetCacheForTests();
            CoreFlash.Start();
            tick.Invoke(null, new object?[] { null });
            Assert.Equal(0, shown);
            front = "firefox";
            ConditioningControlPanel.Services.UI.DndGuard.ResetCacheForTests();
            tick.Invoke(null, new object?[] { null });
            Assert.Equal(1, shown);
        }
        finally
        {
            CoreFlash.Stop();
            (s.DndProcessList, s.DndSuppressFlashes, s.FlashEnabled) = (list, on, enabled);
            (CoreFlash.ShowProvider, ConditioningControlPanel.Services.UI.DndGuard.ForegroundProcess) = (show, front0);
            ConditioningControlPanel.Services.UI.DndGuard.ResetCacheForTests();
        }
    }
    [Fact]
    public void Stop_always_cleans_up_the_head_including_idle_point_fired_bursts()
    {
        var was = CoreFlash.StopProvider;
        var stops = 0;
        try
        {
            CoreFlash.StopProvider = () => stops++;
            CoreFlash.Stop();
            CoreFlash.Stop();
            Assert.False(CoreFlash.IsRunning);
            Assert.Equal(2, stops);
        }
        finally { CoreFlash.StopProvider = was; }
    }

    // WPF FlashService.cs:915-946 (#1377): starting while FlashEnabled is false must keep a 5 s
    // recheck going instead of leaving no timer, so flipping FlashEnabled on mid-run fires.
    [Fact]
    public void Switched_off_start_keeps_rechecking_and_fires_once_enabled_mid_run()
    {
        var s = CoreSettings.Current;
        var (enabled, freq) = (s.FlashEnabled, s.FlashFrequency);
        var (show, ambient, busy, clock) = (CoreFlash.ShowProvider, CoreFlash.AmbientShowProvider, CoreFlash.IsBusyProvider, CoreFlash.Clock);
        var fake = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        int shown = 0;
        try
        {
            CoreFlash.Stop();
            (s.FlashEnabled, s.FlashFrequency) = (false, 60);
            CoreFlash.Clock = fake;
            CoreFlash.ShowProvider = null;
            CoreFlash.AmbientShowProvider = () => shown++;
            CoreFlash.IsBusyProvider = () => false;

            CoreFlash.Start();
            fake.Advance(System.TimeSpan.FromSeconds(5));
            Assert.Equal(0, shown);

            s.FlashEnabled = true;
            fake.Advance(System.TimeSpan.FromSeconds(5));
            Assert.Equal(1, shown);

            // Now on the enabled cadence (60/h = 42..78 s), so another 5 s does not fire again.
            fake.Advance(System.TimeSpan.FromSeconds(5));
            Assert.Equal(1, shown);
        }
        finally
        {
            CoreFlash.Stop();
            (s.FlashEnabled, s.FlashFrequency) = (enabled, freq);
            (CoreFlash.ShowProvider, CoreFlash.AmbientShowProvider, CoreFlash.IsBusyProvider, CoreFlash.Clock) = (show, ambient, busy, clock);
        }
    }

    // WPF FlashService.cs:525-531 (#1377): Start() while already running and waiting for enable
    // re-arms immediately instead of waiting out the disabled recheck; Start() when already armed
    // with an enabled interval leaves the pending countdown intact.
    [Fact]
    public void Start_while_waiting_for_enable_rearms_immediately_without_disturbing_an_armed_schedule()
    {
        var s = CoreSettings.Current;
        var (enabled, freq) = (s.FlashEnabled, s.FlashFrequency);
        var (show, ambient, busy, clock) = (CoreFlash.ShowProvider, CoreFlash.AmbientShowProvider, CoreFlash.IsBusyProvider, CoreFlash.Clock);
        var fake = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        int shown = 0;
        try
        {
            CoreFlash.Stop();
            (s.FlashEnabled, s.FlashFrequency) = (false, 180); // 180/h -> 14..26 s
            CoreFlash.Clock = fake;
            CoreFlash.ShowProvider = null;
            CoreFlash.AmbientShowProvider = () => shown++;
            CoreFlash.IsBusyProvider = () => false;

            CoreFlash.Start();
            fake.Advance(System.TimeSpan.FromSeconds(1)); // 4 s left on the 5 s disabled recheck
            s.FlashEnabled = true;
            CoreFlash.Start(); // replaces the 5 s disabled recheck with a 14..26 s enabled interval
            fake.Advance(System.TimeSpan.FromSeconds(4)); // old 5 s recheck would have fired here
            Assert.Equal(0, shown);
            fake.Advance(System.TimeSpan.FromSeconds(22)); // 26 s since Start() -> enabled interval fired
            Assert.Equal(1, shown);

            // Already running and enabled (60/h = 42..78 s): a second Start() must not reset the timer.
            CoreFlash.Stop();
            (s.FlashEnabled, s.FlashFrequency) = (true, 60);
            CoreFlash.Start();
            fake.Advance(System.TimeSpan.FromSeconds(40));
            CoreFlash.Start();
            fake.Advance(System.TimeSpan.FromSeconds(38)); // 78 s since first Start, only 38 s (< 42 s min) since second
            Assert.Equal(2, shown);
        }
        finally
        {
            CoreFlash.Stop();
            (s.FlashEnabled, s.FlashFrequency) = (enabled, freq);
            (CoreFlash.ShowProvider, CoreFlash.AmbientShowProvider, CoreFlash.IsBusyProvider, CoreFlash.Clock) = (show, ambient, busy, clock);
        }
    }

}
