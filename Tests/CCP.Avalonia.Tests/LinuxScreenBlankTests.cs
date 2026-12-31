using System;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.Fyp.Online;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// E12-1: WPF counts a switched-off display as away (ScrolllerAwayWatcher, GUID_CONSOLE_DISPLAY_STATE). On Linux the
/// screen sources fold into the same display state, so a blanked, unlocked screen starts no fresh Scrolller fetch.
/// Driven with fake signals; the bus, X and Wayland readers only feed <see cref="LinuxScreenBlank"/>.
/// </summary>
[Collection(ScrolllerRelayCollection.Name)]   // ScrolllerPolicy is process-wide
public sealed class LinuxScreenBlankTests : IDisposable
{
    private readonly LinuxScreenBlank _state = new(d => ScrolllerAwayHost.Tracker.SetDisplay(d));

    public void Dispose()
    {
        LinuxScreenWatch.State.Clear();
        ScrolllerAwayHost.Tracker.Reset();
    }

    [Fact]
    public void A_screensaver_going_active_on_an_unlocked_session_is_away()
    {
        ScrolllerAwayHost.Tracker.Reset();
        _state.Report("org.freedesktop.ScreenSaver", ScreenSignal.Saver, false);
        Assert.False(ScrolllerPolicy.Away);
        _state.Report("org.freedesktop.ScreenSaver", ScreenSignal.Saver, true);   // ActiveChanged(true)
        Assert.True(ScrolllerPolicy.Away);
        _state.Report("org.freedesktop.ScreenSaver", ScreenSignal.Saver, false);  // ActiveChanged(false)
        Assert.False(ScrolllerPolicy.Away);
        _state.Report("org.gnome.ScreenSaver", ScreenSignal.Saver, true);
        Assert.True(ScrolllerPolicy.Away);
    }

    [Fact]
    public void A_panel_powered_down_is_away_and_lit_again_is_back()
    {
        ScrolllerAwayHost.Tracker.Reset();
        _state.Report("mutter", ScreenSignal.Power, LinuxScreenWatch.MutterBlank(0)!.Value);
        Assert.False(ScrolllerPolicy.Away);
        _state.Report("mutter", ScreenSignal.Power, LinuxScreenWatch.MutterBlank(3)!.Value);
        Assert.True(ScrolllerPolicy.Away);
        _state.Report("mutter", ScreenSignal.Power, LinuxScreenWatch.MutterBlank(0)!.Value);
        Assert.False(ScrolllerPolicy.Away);
        _state.Report("x11", ScreenSignal.Power, LinuxScreenWatch.X11Blank(dpmsEnabled: true, powerLevel: 1, saverState: 0));
        Assert.True(ScrolllerPolicy.Away);
    }

    [Fact]
    public void With_no_power_source_an_idle_desktop_past_the_blank_time_is_away()
    {
        ScrolllerAwayHost.Tracker.Reset();
        // Only a screensaver service (KDE on Wayland): it says nothing about the panel, so idle counts.
        _state.Report("org.freedesktop.ScreenSaver", ScreenSignal.Saver, false);
        _state.Report("wayland-idle", ScreenSignal.Idle, true);
        Assert.True(ScrolllerPolicy.Away);
        _state.Report("wayland-idle", ScreenSignal.Idle, false);   // input resumed
        Assert.False(ScrolllerPolicy.Away);
        _state.Report("logind-idle", ScreenSignal.Idle, true);
        Assert.True(ScrolllerPolicy.Away);

        // A power source that says the panel is lit outranks the idle guess (dimmed still counts as watched).
        _state.Report("mutter", ScreenSignal.Power, false);
        Assert.False(ScrolllerPolicy.Away);
        _state.Drop("mutter");                                      // PowerSaveMode unknown again
        Assert.True(ScrolllerPolicy.Away);
        Assert.Equal(ScrolllerAwayRule.DisplayOff, _state.Display);
    }

    [Fact]
    public void A_lock_still_wins_over_a_lit_screen()
    {
        ScrolllerAwayHost.Tracker.Reset();
        _state.Report("mutter", ScreenSignal.Power, false);
        ScrolllerAwayHost.Tracker.SetLocked(true);
        Assert.True(ScrolllerPolicy.Away);
        ScrolllerAwayHost.Tracker.SetLocked(false);
        Assert.False(ScrolllerPolicy.Away);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    public void Mutter_power_save_modes(int mode, bool blank) => Assert.Equal(blank, LinuxScreenWatch.MutterBlank(mode));

    [Fact]
    public void Mutter_unknown_mode_drops_the_source() => Assert.Null(LinuxScreenWatch.MutterBlank(-1));

    [Theory]
    [InlineData(true, 0, 0, false)]
    [InlineData(true, 1, 0, true)]
    [InlineData(true, 3, 0, true)]
    [InlineData(false, 3, 0, false)]   // DPMS off: the level is stale, the panel stays lit
    [InlineData(false, 0, 1, true)]    // the X blanker is running
    public void X11_dpms_and_blanker(bool enabled, int level, int saver, bool blank)
        => Assert.Equal(blank, LinuxScreenWatch.X11Blank(enabled, level, saver));

    [Fact]
    public void The_screensaver_services_watched_include_freedesktop_gnome_cinnamon_and_mate()
    {
        var names = LinuxScreenWatch.Savers.Select(s => s.Name).ToArray();
        Assert.Contains("org.freedesktop.ScreenSaver", names);
        Assert.Contains("org.gnome.ScreenSaver", names);
        Assert.Contains("org.cinnamon.ScreenSaver", names);
        Assert.Contains("org.mate.ScreenSaver", names);
    }

    [Fact]
    public void The_wayland_fallback_asks_for_the_notification_that_honours_inhibitors_and_reports_edges()
    {
        var w = WaylandIdleNotify.Message;
        var announced = new[] { w(2, 0, new object[] { 7u, "wl_seat", 7u }), w(2, 0, new object[] { 9u, "ext_idle_notifier_v1", 2u }),
            w(3, 0, new object[] { 1u }), w(6, 0, Array.Empty<object>()), w(6, 1, Array.Empty<object>()) }.SelectMany(x => x).ToArray();
        var notify = new WaylandIdleNotify(LinuxScreenWatch.BlankIdleMs, honourInhibitors: true);
        var edges = new System.Collections.Generic.List<bool>();
        notify.IdleChanged = edges.Add;
        using var tx = new MemoryStream();
        notify.Run(new MemoryStream(announced), tx);
        var sent = Convert.ToHexString(tx.ToArray());
        // get_idle_notification (request 1) even on a v2 notifier: a held inhibitor keeps the screen lit too.
        Assert.Contains(Convert.ToHexString(w(5, 1, new object[] { 6u, LinuxScreenWatch.BlankIdleMs, 4u })), sent);
        Assert.DoesNotContain(Convert.ToHexString(w(5, 2, new object[] { 6u, LinuxScreenWatch.BlankIdleMs, 4u })), sent);
        Assert.Equal(new[] { true, false }, edges);

        // The awareness probe keeps v2's input notification.
        var awareness = new WaylandIdleNotify(30_000);
        using var tx2 = new MemoryStream();
        awareness.Run(new MemoryStream(announced), tx2);
        Assert.Contains(Convert.ToHexString(w(5, 2, new object[] { 6u, 30_000u, 4u })), Convert.ToHexString(tx2.ToArray()));
    }

    [Fact]
    public void On_linux_the_away_host_starts_and_stops_the_screen_watch_beside_logind()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "CCP.Avalonia", "Platform"))) dir = dir.Parent;
        var host = File.ReadAllText(Path.Combine(dir!.FullName, "CCP.Avalonia", "Platform", "ScrolllerAwayHost.cs"));
        Assert.Contains("{ _ = Logind.StartAsync(); LinuxScreenWatch.Start(); }", host);
        Assert.Contains("{ Logind.Stop(); LinuxScreenWatch.Stop(); }", host);
        Assert.Contains("\"logind-idle\", ScreenSignal.Idle", host);
    }
}
