using System;
using System.Collections.Generic;
using System.Text;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;
using D = ConditioningControlPanel.Avalonia.Platform.WaylandForeground.Desktop;

namespace CCP.Avalonia.Tests;

// Lane k1: do-not-disturb on native Wayland. WPF DoNotDisturbGuard reads the process behind the foreground window;
// X sees only XWayland clients there, so each desktop that offers a call is asked (KWin script over D-Bus, sway IPC,
// Hyprland's socket). GNOME's Introspect refuses callers outside its portal allow-list.
public sealed class WaylandForegroundTests
{
    private static Func<string, string?> Env(params (string Key, string Value)[] vars)
    {
        var map = new Dictionary<string, string>();
        foreach (var (k, v) in vars) map[k] = v;
        return k => map.TryGetValue(k, out var v) ? v : null;
    }

    [Fact]
    public void Each_desktop_is_asked_through_its_own_call()
    {
        Assert.Equal(D.Kde, WaylandForeground.Detect(Env(("XDG_CURRENT_DESKTOP", "KDE"))));
        Assert.Equal(D.Kde, WaylandForeground.Detect(Env(("KDE_FULL_SESSION", "true"))));
        Assert.Equal(D.Sway, WaylandForeground.Detect(Env(("SWAYSOCK", "/run/user/1000/sway-ipc.sock"), ("XDG_CURRENT_DESKTOP", "sway"))));
        Assert.Equal(D.Hyprland, WaylandForeground.Detect(Env(("HYPRLAND_INSTANCE_SIGNATURE", "abc"), ("XDG_CURRENT_DESKTOP", "Hyprland"))));
        Assert.Equal(D.Gnome, WaylandForeground.Detect(Env(("XDG_CURRENT_DESKTOP", "ubuntu:GNOME"))));
        Assert.Equal(D.Other, WaylandForeground.Detect(Env(("XDG_CURRENT_DESKTOP", "COSMIC"))));
        Assert.Equal(D.None, WaylandForeground.Detect(Env()));
    }

    [Fact]
    public void Sway_tree_gives_the_focused_window_and_every_window()
    {
        const string tree = """
        {"id":1,"type":"root","nodes":[{"id":2,"type":"output","nodes":[{"id":3,"type":"workspace",
          "nodes":[{"id":4,"pid":4100,"app_id":"mpv","focused":true,"nodes":[]},{"id":5,"pid":4200,"app_id":"foot","focused":false,"nodes":[]}],
          "floating_nodes":[{"id":6,"pid":4300,"app_id":"pavucontrol","focused":false,"nodes":[]}]}]}]}
        """;
        var (focused, all) = WaylandForeground.ParseSway(tree);
        Assert.Equal(4100, focused);
        Assert.Equal(new[] { 4100, 4200, 4300 }, all);
        Assert.Equal(0, WaylandForeground.ParseSway("""{"nodes":[{"pid":7,"focused":false}],"focused":true}""").Focused);   // a workspace has focus
        Assert.Null(WaylandForeground.ParseSway("").Focused);
    }

    [Fact]
    public void An_i3_ipc_request_carries_magic_length_and_type()
    {
        var m = WaylandForeground.I3Message(4, "");
        Assert.Equal("i3-ipc", Encoding.ASCII.GetString(m, 0, 6));
        Assert.Equal(0, BitConverter.ToInt32(m, 6));
        Assert.Equal(4, BitConverter.ToInt32(m, 10));
        Assert.Equal(14, m.Length);
    }

    [Fact]
    public void Hyprland_answers_parse_to_pids()
    {
        Assert.Equal(5150, WaylandForeground.ParseHyprPid("""{"address":"0x1","class":"mpv","pid":5150}"""));
        Assert.Equal(0, WaylandForeground.ParseHyprPid("{}"));   // nothing focused
        Assert.Null(WaylandForeground.ParseHyprPid(""));
        Assert.Equal(new List<int> { 1, 2 }, WaylandForeground.ParseHyprClients("""[{"pid":1},{"pid":2},{"pid":-1}]"""));
    }

    [Fact]
    public void The_kwin_script_calls_this_process_back_on_both_plasma_versions()
    {
        var js = WaylandForeground.KWinScript(":1.42");
        Assert.Contains("\":1.42\"", js);
        Assert.Contains(WaylandForeground.ObjectPath, js);
        Assert.Contains(WaylandForeground.Interface, js);
        Assert.Contains("workspace.windowActivated", js);   // Plasma 6
        Assert.Contains("workspace.clientActivated", js);   // Plasma 5
        Assert.Contains("callDBus(", js);
        Assert.DoesNotContain("\r", js);
    }

    [Fact]
    public void A_kwin_push_is_kept_until_the_next_one()
    {
        var p = WaylandForeground.ParsePush("4100", "4100,4200,,x")!.Value;
        Assert.Equal(4100, p.Active);
        Assert.Equal(new[] { 4100, 4200 }, p.All);
        Assert.Null(WaylandForeground.ParsePush("x", ""));
        Assert.Null(WaylandForeground.ParsePush("-3", ""));
        var none = WaylandForeground.ParsePush("0", "")!.Value;
        Assert.Equal(0, none.Active);
        Assert.Empty(none.All);
        var push = new WaylandForeground.KWinPush();
        Assert.True(push.Accept(Environment.ProcessId.ToString(), "1,2"));
        Assert.False(push.Accept("bad", "1"));   // ignored, the last good push stays
    }

    [Fact]
    public void Off_wayland_the_foreground_read_stays_x11()
    {
        var saved = WaylandForeground.GetEnv;
        try
        {
            WaylandForeground.GetEnv = Env(("XDG_SESSION_TYPE", "x11"), ("XDG_CURRENT_DESKTOP", "KDE"));
            Assert.False(WaylandForeground.IsWaylandSession());
            WaylandForeground.GetEnv = Env(("WAYLAND_DISPLAY", "wayland-0"));
            Assert.Equal(OperatingSystem.IsLinux(), WaylandForeground.IsWaylandSession());
            Assert.Null(WaylandForeground.ActivePid());   // no desktop named: no answer, X11 decides
        }
        finally { WaylandForeground.GetEnv = saved; }
    }
}
