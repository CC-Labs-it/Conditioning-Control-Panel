#pragma warning disable CA1416 // Win32Desktop is proven through its replaceable delegates: nothing here reaches Windows
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.WallpaperEngine;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Lane h5 (2026-12-09): Studio > Wallpaper's engine on this head, ported from WPF 7.4.5 WallpaperService.Collage.cs.
/// Static, Own image and the restore rules run against a fake desktop (never the real one of the machine running the
/// tests), the Linux backends against a fake gsettings / xfconf / Plasma that keeps state, and the Windows backend by
/// the exact arguments it would hand SystemParametersInfo, SendNotifyMessage and the registry.
/// </summary>
public sealed class WallpaperEngineTests
{
    // ================================================================ the engine (fake desktop)

    private sealed class FakeDesk : IWallpaperPlatform
    {
        public readonly List<string> Calls = new();
        public string? Lost;
        public string? Snapshot = "the-users-own";
        public bool RestoreOk = true;
        public string? Capture() { Calls.Add("capture"); return Snapshot; }
        public string? CaptureForCollage() { Calls.Add("capture-collage"); return Snapshot; }
        public bool Apply(string path) { Calls.Add("apply " + Path.GetFileName(path)); return true; }
        public bool Apply(string path, WallpaperFit fit) { Calls.Add($"apply {Path.GetFileName(path)} {fit}"); return true; }
        public bool Restore(string snapshot) { Calls.Add("restore " + snapshot); return RestoreOk; }
        public string? WhyNotWritable() => Lost;
    }

    private sealed class Rig : IDisposable
    {
        public readonly string Root = Directory.CreateTempSubdirectory("ccp-wp-engine-").FullName;
        public readonly AppSettings S = new();
        public readonly FakeDesk Desk = new();
        public readonly WallpaperHost Host;
        public int Composes;
        public bool Engine;
        private readonly string? _savedSettings;
        private readonly string _settingsPath = Path.Combine(CorePaths.UserData, "settings.json");

        public Rig()
        {
            _savedSettings = File.Exists(_settingsPath) ? File.ReadAllText(_settingsPath) : null;
            var images = Directory.CreateDirectory(Path.Combine(Root, "assets", "images", "theme")).FullName;
            File.WriteAllText(Path.Combine(images, "a.png"), "x");
            File.WriteAllText(Path.Combine(images, "b.png"), "x");
            Directory.CreateDirectory(Path.Combine(Root, "out"));
            S.CollageWallpaperEnabled = true;
            S.CollageMode = WallpaperMode.Static;
            S.CollageWallpaperFit = WallpaperFit.Fill;
            S.CollageWallpaperRotate = false;
            Host = new WallpaperHost(Desk)
            {
                Settings = () => S,
                EngineRunning = () => Engine,
                CollageOutputDir = () => Path.Combine(Root, "out"),
                SelectionSnapshot = () => new CollageSources.Selection
                {
                    AssetsRoot = Path.Combine(Root, "assets"),
                    ImagesRoot = Path.Combine(Root, "assets", "images"),
                },
            };
            Host.Composer = (sources, dir, _, _, _) =>
            {
                var file = Path.Combine(dir, $"ccp_collage_{++Composes}.jpg");
                File.WriteAllText(file, string.Join("|", sources.Select(Path.GetFileName)));
                return file;
            };
        }

        public async Task Settle()
        {
            await Host.LastCompose;
            await Host.WhenIdle;
            await Host.LastCompose;
            await Host.WhenIdle;
        }

        public void Dispose()
        {
            try { Host.StopCollage(); Host.WhenIdle.Wait(2000); } catch { }
            if (_savedSettings is null) File.Delete(_settingsPath); else File.WriteAllText(_settingsPath, _savedSettings);
            try { Directory.Delete(Root, true); } catch { }
        }
    }

    [Fact]
    public async Task Static_captures_first_then_writes_the_collage_with_its_fit_and_stop_puts_the_users_own_back()
    {
        using var rig = new Rig();
        rig.Host.StartCollage();
        await rig.Settle();

        Assert.Equal(new[] { "capture-collage", "apply ccp_collage_1.jpg Fill" }, rig.Desk.Calls);
        Assert.Equal("the-users-own", rig.S.WallpaperOriginalPath);   // the #692 breadcrumb, written before the write
        Assert.True(rig.Host.CollageRunning);
        var shown = rig.Host.CurrentSavableWallpaper();
        Assert.NotNull(shown);
        Assert.Equal("a.png|b.png", string.Join("|", File.ReadAllText(shown!).Split('|').OrderBy(x => x)));

        rig.Host.StopCollage();
        await rig.Host.WhenIdle;
        Assert.Equal("restore the-users-own", rig.Desk.Calls.Last());
        Assert.Equal("", rig.S.WallpaperOriginalPath);
        Assert.False(File.Exists(shown), "the temp collage goes with the stop");
        Assert.Null(rig.Host.CurrentSavableWallpaper());
    }

    [Fact]
    public async Task Own_image_goes_up_where_it_is_and_a_new_pick_shows_at_once()
    {
        using var rig = new Rig();
        var mine = Path.Combine(rig.Root, "mine.png");
        var other = Path.Combine(rig.Root, "other.png");
        File.WriteAllText(mine, "x");
        File.WriteAllText(other, "x");
        rig.S.CollageMode = WallpaperMode.OwnImage;
        rig.S.CollageOwnImagePath = mine;
        rig.S.CollageWallpaperFit = WallpaperFit.Center;

        rig.Host.StartCollage();
        await rig.Settle();
        Assert.Equal(new[] { "capture-collage", "apply mine.png Center" }, rig.Desk.Calls);
        Assert.Equal(0, rig.Composes);
        Assert.Equal(mine, rig.Host.CurrentSavableWallpaper());

        rig.S.CollageOwnImagePath = other;
        rig.Host.ApplyOwnImageNow();
        await rig.Host.WhenIdle;
        Assert.Equal("apply other.png Center", rig.Desk.Calls.Last());

        rig.Host.StopCollage();
        await rig.Host.WhenIdle;
        Assert.True(File.Exists(other), "the user's own picture is never deleted");
        Assert.Equal("restore the-users-own", rig.Desk.Calls.Last());
    }

    [Fact]
    public async Task A_slideshow_or_a_missing_original_is_left_alone()
    {
        using var rig = new Rig();
        rig.Desk.Lost = "slideshow";
        rig.Host.StartCollage();
        await rig.Settle();
        Assert.Empty(rig.Desk.Calls.Where(c => c.StartsWith("apply") || c.StartsWith("capture")));
        Assert.False(rig.Host.CollageRunning);
        Assert.Equal("", rig.S.WallpaperOriginalPath);

        rig.Desk.Lost = null;
        rig.Desk.Snapshot = null;
        rig.Host.StartCollage();
        await rig.Settle();
        Assert.DoesNotContain(rig.Desk.Calls, c => c.StartsWith("apply"));
        Assert.False(rig.Host.CollageRunning);
    }

    [Fact]
    public async Task Run_with_CCP_keeps_it_up_after_the_engine_stops_but_panic_always_takes_it_down()
    {
        using var rig = new Rig();
        rig.S.CollageRunWithCcp = false;
        Assert.False(WallpaperHost.ShouldBeUp(rig.S, engineRunning: false));
        Assert.True(WallpaperHost.ShouldBeUp(rig.S, engineRunning: true));
        rig.S.CollageRunWithCcp = true;
        Assert.True(WallpaperHost.ShouldBeUp(rig.S, engineRunning: false));
        rig.S.CollageWallpaperEnabled = false;
        Assert.False(WallpaperHost.ShouldBeUp(rig.S, engineRunning: true));
        rig.S.CollageWallpaperEnabled = true;

        rig.Host.ApplyRunPolicy();   // Run with CCP on: up with no session at all
        await rig.Settle();
        Assert.True(rig.Host.CollageRunning);

        var previous = WallpaperHead.Service;
        WallpaperHead.Service = rig.Host;
        try
        {
            WallpaperHead.PanicStop();
            await rig.Host.WhenIdle;
        }
        finally { WallpaperHead.Service = previous; }
        Assert.False(rig.Host.CollageRunning);
        Assert.Equal("restore the-users-own", rig.Desk.Calls.Last());
        Assert.Equal("", rig.S.WallpaperOriginalPath);
    }

    [Fact]
    public async Task A_crash_leaves_the_breadcrumb_and_the_next_launch_puts_the_wallpaper_back_once()
    {
        using var rig = new Rig();
        rig.Host.StartCollage();
        await rig.Settle();
        Assert.Equal("the-users-own", rig.S.WallpaperOriginalPath);

        // The process dies here. Next launch: a new host over the same settings heals it (WallpaperHead.Initialize).
        var desk = new FakeDesk { RestoreOk = false };
        var next = new WallpaperHost(desk) { Settings = () => rig.S };
        Assert.False(await next.RestoreStaleAsync());
        Assert.Equal(new[] { "restore the-users-own" }, desk.Calls);
        Assert.Equal("", rig.S.WallpaperOriginalPath);   // tried once, then dropped: never a loop at every launch
    }

    [Fact]
    public async Task A_failed_restore_in_session_keeps_the_breadcrumb_for_the_next_launch()
    {
        using var rig = new Rig();
        rig.Host.StartCollage();
        await rig.Settle();
        rig.Desk.RestoreOk = false;
        rig.Host.StopCollage();
        await rig.Host.WhenIdle;
        Assert.Equal("the-users-own", rig.S.WallpaperOriginalPath);
    }

    [Fact]
    public async Task The_Takeover_shuffle_never_lands_over_the_collage_and_a_stray_deactivate_keeps_it()
    {
        using var rig = new Rig();
        var pool = Directory.CreateDirectory(Path.Combine(rig.Root, "pool")).FullName;
        File.WriteAllText(Path.Combine(pool, "p.png"), "x");
        rig.S.WallpaperSourceFolder = pool;
        rig.Host.StartCollage();
        await rig.Settle();
        var before = rig.Desk.Calls.Count;
        Assert.False(await rig.Host.ShuffleAsync());
        Assert.True(await rig.Host.DeactivateAsync());   // a Takeover pulse revert: the collage owns the desktop
        Assert.Equal(before, rig.Desk.Calls.Count);
        Assert.Equal("the-users-own", rig.S.WallpaperOriginalPath);
    }

    [Fact]
    public async Task Exit_and_logoff_flush_the_restore_before_returning()
    {
        using var rig = new Rig();
        rig.Host.StartCollage();
        await rig.Settle();
        rig.Host.StopAndFlush(TimeSpan.FromSeconds(3));
        Assert.Equal("restore the-users-own", rig.Desk.Calls.Last());
        Assert.True(rig.Host.WhenIdle.IsCompleted);
    }

    [Fact]
    public async Task A_fit_change_restarts_with_the_new_fit_and_the_users_fit_comes_back_between()
    {
        using var rig = new Rig();
        rig.Engine = true;
        rig.Host.StartCollage();
        await rig.Settle();
        rig.S.CollageWallpaperFit = WallpaperFit.Span;
        rig.Host.RestartCollage();
        await rig.Settle();
        var tail = rig.Desk.Calls.Skip(2).ToArray();
        Assert.Equal(new[] { "restore the-users-own", "capture-collage", "apply ccp_collage_2.jpg Span" }, tail);
    }

    [Fact]
    public async Task Dynamic_with_no_engine_here_hands_over_to_Static_as_WPF_falls_back()
    {
        using var rig = new Rig();
        rig.S.CollageMode = WallpaperMode.Dynamic;
        Assert.True(rig.Host.DynamicUnavailable);
        rig.Host.StartCollage();
        await rig.Settle();
        Assert.Contains("apply ccp_collage_1.jpg Fill", rig.Desk.Calls);
    }

    // ================================================================ doors and lifecycle (where WPF calls App.Wallpaper)

    private static string RepoFile(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { RepoRoot() }.Concat(parts).ToArray()));

    private static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    /// <summary>WPF 7.4.5 reaches Studio > Wallpaper from the Studio rack (right-click off-only) and the palette, and
    /// calls the engine on every engine start, every stop (unless Run with CCP), panic, launch with Run with CCP,
    /// logoff and exit. Presets, sessions, the scheduler and the Home tiles carry no wallpaper setting in WPF, so
    /// there is nothing more to open here (a session or scheduled start reaches it through the engine start).</summary>
    [Fact]
    public void Every_WPF_door_and_lifecycle_call_is_wired_on_this_head()
    {
        var row = SettingsPaletteIndex.All.Single(e => e.Id == "rack.wallpaper");
        var was = SettingsPaletteIndex.WallpaperDoorAvailableProvider;
        try
        {
            SettingsPaletteIndex.WallpaperDoorAvailableProvider = () => true;
            Assert.True(row.Available);
        }
        finally { SettingsPaletteIndex.WallpaperDoorAvailableProvider = was; }

        var app = RepoFile("CCP.Avalonia", "App.axaml.cs");
        Assert.Contains("WallpaperDoorAvailableProvider = () => true;", app);
        Assert.Contains("WallpaperHead.Service?.StopAndFlush(", app);       // logoff / OS shutdown
        Assert.Contains("WallpaperHead.Service?.ShutdownAsync().Wait(", app);           // exit
        Assert.Contains("Platform.WallpaperHead.Initialize()", app);

        var startStop = RepoFile("CCP.Avalonia", "Views", "Windows", "MainShellWindow.StartStop.cs");
        var started = startStop[startStop.IndexOf("internal void OnEngineStarted()", StringComparison.Ordinal)..];
        Assert.Contains("WallpaperHead.Service?.StartCollage()", started[..started.IndexOf("internal void ", 10, StringComparison.Ordinal)]);
        Assert.Contains("if (!WallpaperHost.ShouldBeUp(CoreSettings.Current, engineRunning: false)) Platform.WallpaperHead.Service?.StopCollage();", startStop);

        var launch = RepoFile("CCP.Avalonia", "Views", "Windows", "MainShellWindow.LaunchSettings.cs");
        Assert.Contains("CoreSettings.Current.CollageRunWithCcp && CoreSettings.Current.HasAcceptedAgeVerification", launch);

        Assert.Contains("new(\"wallpaper\", _ => Platform.WallpaperHead.PanicStop()", RepoFile("CCP.Avalonia", "Views", "Windows", "PanicSurfaces.cs"));

        var rack = RepoFile("CCP.Avalonia", "Views", "Tabs", "StudioTabView.axaml.cs");
        var entry = rack[rack.IndexOf("Add(\"wallpaper\"", StringComparison.Ordinal)..];
        entry = entry[..entry.IndexOf("});", StringComparison.Ordinal)];
        Assert.Contains("PanelWallpaper?.SwitchOffFromRack()", entry);   // right-click only ever switches it OFF
        Assert.DoesNotContain("CollageWallpaperEnabled = true", entry);
    }

    // ================================================================ Linux desktops (fake state, never the real one)

    /// <summary>A fake desktop that keeps every key it is given, so a restore is proven by comparing state.</summary>
    private sealed class FakeLinux
    {
        public readonly Dictionary<string, string> State = new();
        public readonly List<string[]> Calls = new();
        public Func<string, string[], string?>? Plasma;

        public string? Run(string exe, string[] args)
        {
            Calls.Add(new[] { exe }.Concat(args).ToArray());
            switch (exe)
            {
                case "gsettings":
                    var key = args[1] + "/" + args[2];
                    if (args[0] == "get") return State.TryGetValue(key, out var v) ? v : null;
                    State[key] = args[3];
                    return "";
                case "xfconf-query":
                    if (args.Contains("-l")) return string.Join("\n", State.Keys.Where(k => k.StartsWith("/backdrop")));
                    var prop = args[3];
                    int set = Array.IndexOf(args, "-s");
                    if (set < 0) return State.TryGetValue(prop, out var x) ? x : null;
                    State[prop] = args[set + 1];
                    return "";
                default:
                    return Plasma?.Invoke(exe, args);
            }
        }
    }

    [Theory]
    [InlineData("GNOME", "gnome")]
    [InlineData("ubuntu:GNOME", "gnome")]
    [InlineData("Budgie:GNOME", "gnome")]
    [InlineData("Pantheon", "gnome")]
    [InlineData("Unity", "gnome")]
    [InlineData("X-Cinnamon", "cinnamon")]
    [InlineData("MATE", "mate")]
    [InlineData("XFCE", "xfce")]
    [InlineData("KDE", "kde")]
    [InlineData("sway", null)]
    [InlineData("Hyprland", null)]
    [InlineData("LXQt", null)]
    [InlineData("", null)]
    public void Each_desktop_gets_its_own_setter_and_the_rest_are_named(string desktop, string? backend)
    {
        Assert.Equal(backend, LinuxWallpaperPlatform.BackendFor(desktop));
        var platform = new LinuxWallpaperPlatform((_, _) => throw new Exception("must not run"), desktop);
        if (backend == null)
        {
            Assert.Equal(desktop.Length == 0 ? "unknown" : desktop, platform.UnsupportedDesktop);
            Assert.NotNull(platform.WhyNotWritable());
            Assert.Null(platform.CaptureForCollage());
            Assert.False(platform.Apply("/tmp/x.png", WallpaperFit.Fill));
        }
        else Assert.Null(platform.UnsupportedDesktop);
    }

    [Theory]
    [InlineData("X-Cinnamon", "org.cinnamon.desktop.background", "picture-uri")]
    [InlineData("MATE", "org.mate.background", "picture-filename")]
    public void Cinnamon_and_MATE_write_their_own_schema_with_the_fit_and_put_both_keys_back(string desktop, string schema, string key)
    {
        var own = Path.GetTempFileName();
        var ccp = Path.GetTempFileName();
        try
        {
            var fake = new FakeLinux();
            var value = key == "picture-uri" ? "'" + new Uri(own).AbsoluteUri + "'" : "'" + own + "'";
            fake.State[schema + "/" + key] = value;
            fake.State[schema + "/picture-options"] = "'scaled'";
            var before = new Dictionary<string, string>(fake.State);
            var platform = new LinuxWallpaperPlatform(fake.Run, desktop);

            var snapshot = platform.CaptureForCollage();
            Assert.NotNull(snapshot);
            Assert.True(platform.Apply(ccp, WallpaperFit.Stretch));
            Assert.Equal("'stretched'", fake.State[schema + "/picture-options"]);
            Assert.Contains(Path.GetFileName(ccp), fake.State[schema + "/" + key]);
            Assert.True(platform.Restore(snapshot!));
            Assert.Equal(before, fake.State);

            // "Windows setting" keeps the user's own fit: only the picture is written.
            fake.Calls.Clear();
            Assert.True(platform.Apply(ccp, WallpaperFit.Windows));
            Assert.DoesNotContain(fake.Calls, c => c[0] == "gsettings" && c[1] == "set" && c[3] == "picture-options");
        }
        finally { File.Delete(own); File.Delete(ccp); }
    }

    [Fact]
    public void Cinnamon_with_a_slideshow_is_kept()
    {
        var fake = new FakeLinux();
        fake.State["org.cinnamon.desktop.background.slideshow/slideshow-enabled"] = "true";
        Assert.Equal("slideshow", new LinuxWallpaperPlatform(fake.Run, "X-Cinnamon").WhyNotWritable());
        fake.State["org.cinnamon.desktop.background.slideshow/slideshow-enabled"] = "false";
        Assert.Null(new LinuxWallpaperPlatform(fake.Run, "X-Cinnamon").WhyNotWritable());
    }

    [Fact]
    public void GNOME_writes_light_and_dark_takes_a_plain_colour_desktop_and_clears_back_to_it()
    {
        var ccp = Path.GetTempFileName();
        try
        {
            var fake = new FakeLinux();
            const string schema = "org.gnome.desktop.background";
            fake.State[schema + "/picture-uri"] = "''";
            fake.State[schema + "/picture-uri-dark"] = "''";
            fake.State[schema + "/picture-options"] = "'none'";
            var before = new Dictionary<string, string>(fake.State);
            var platform = new LinuxWallpaperPlatform(fake.Run, "GNOME");

            Assert.Null(platform.Capture());                    // the Takeover keeps refusing a plain colour (as before)
            var snapshot = platform.CaptureForCollage();        // Studio > Wallpaper takes it (WPF solid-colour marker)
            Assert.NotNull(snapshot);
            Assert.True(platform.Apply(ccp, WallpaperFit.Windows));
            Assert.Equal("'zoom'", fake.State[schema + "/picture-options"]);   // a 'none' fit would hide the picture
            Assert.Equal(fake.State[schema + "/picture-uri"], fake.State[schema + "/picture-uri-dark"]);
            Assert.True(platform.Restore(snapshot!));
            Assert.Equal(before, fake.State);
        }
        finally { File.Delete(ccp); }
    }

    [Fact]
    public void GNOME_forks_without_a_dark_key_still_work()
    {
        var own = Path.GetTempFileName();
        var ccp = Path.GetTempFileName();
        try
        {
            var fake = new FakeLinux();
            const string schema = "org.gnome.desktop.background";
            fake.State[schema + "/picture-uri"] = "'" + new Uri(own).AbsoluteUri + "'";
            fake.State[schema + "/picture-options"] = "'zoom'";
            var platform = new LinuxWallpaperPlatform(fake.Run, "Budgie:GNOME");
            var snapshot = platform.CaptureForCollage();
            Assert.NotNull(snapshot);
            Assert.True(platform.Apply(ccp, WallpaperFit.Fit));
            Assert.False(fake.State.ContainsKey(schema + "/picture-uri-dark"));
            Assert.Equal("'scaled'", fake.State[schema + "/picture-options"]);
            Assert.True(platform.Restore(snapshot!));
            Assert.Equal("'zoom'", fake.State[schema + "/picture-options"]);
        }
        finally { File.Delete(own); File.Delete(ccp); }
    }

    [Fact]
    public void XFCE_covers_every_monitor_and_workspace_writes_the_style_first_and_puts_both_back()
    {
        var own1 = Path.GetTempFileName();
        var own2 = Path.GetTempFileName();
        var ccp = Path.GetTempFileName();
        try
        {
            var fake = new FakeLinux();
            fake.State["/backdrop/screen0/monitorHDMI-1/workspace0/last-image"] = own1;
            fake.State["/backdrop/screen0/monitorHDMI-1/workspace0/image-style"] = "4";
            fake.State["/backdrop/screen0/monitoreDP-1/workspace1/last-image"] = own2;
            fake.State["/backdrop/screen0/monitoreDP-1/workspace1/image-style"] = "3";
            var before = new Dictionary<string, string>(fake.State);
            var platform = new LinuxWallpaperPlatform(fake.Run, "XFCE");

            var snapshot = platform.CaptureForCollage();
            Assert.NotNull(snapshot);
            fake.Calls.Clear();
            Assert.True(platform.Apply(ccp, WallpaperFit.Span));
            Assert.All(fake.State.Where(kv => kv.Key.EndsWith("last-image")), kv => Assert.Equal(ccp, kv.Value));
            Assert.All(fake.State.Where(kv => kv.Key.EndsWith("image-style")), kv => Assert.Equal("6", kv.Value));
            var writes = fake.Calls.Where(c => c.Contains("-s")).Select(c => c[4]).ToList();
            Assert.EndsWith("image-style", writes[0]);   // xfdesktop repaints on the image, with the style it reads then
            Assert.True(platform.Restore(snapshot!));
            Assert.Equal(before, fake.State);

            fake.State["/backdrop/screen0/monitorHDMI-1/workspace0/backdrop-cycle-enable"] = "true";
            Assert.Equal("slideshow", platform.WhyNotWritable());
        }
        finally { File.Delete(own1); File.Delete(own2); File.Delete(ccp); }
    }

    [Fact]
    public void Plasma_writes_the_fill_mode_before_the_image_restores_each_screen_and_falls_back_to_its_own_setter()
    {
        var own = Path.GetTempFileName();
        var ccp = Path.GetTempFileName();
        try
        {
            var ownUri = new Uri(own).AbsoluteUri;
            var scripts = new List<string>();
            var fake = new FakeLinux
            {
                Plasma = (exe, args) =>
                {
                    if (exe != "qdbus6") return null;
                    var script = args[3];
                    scripts.Add(script);
                    if (script.Contains("wallpaperPlugin)")) return "[\"plugin:org.kde.image\",\"plugin:org.kde.image\"]";
                    if (script.StartsWith("print(JSON")) return System.Text.Json.JsonSerializer.Serialize(new[] { new[] { "1", ownUri, "1" }, new[] { "2", ownUri, "6" } });
                    return "1";
                },
            };
            var platform = new LinuxWallpaperPlatform(fake.Run, "KDE");
            Assert.Null(platform.WhyNotWritable());
            var snapshot = platform.CaptureForCollage();
            Assert.NotNull(snapshot);
            scripts.Clear();
            Assert.True(platform.Apply(ccp, WallpaperFit.Center));
            Assert.True(scripts[0].IndexOf("writeConfig('FillMode', 6)", StringComparison.Ordinal) < scripts[0].IndexOf("writeConfig('Image'", StringComparison.Ordinal));
            scripts.Clear();
            Assert.True(platform.Restore(snapshot!));
            Assert.Equal(2, scripts.Count);
            Assert.Contains("writeConfig('FillMode', 1)", scripts[0]);
            Assert.Contains("writeConfig('FillMode', 6)", scripts[1]);

            // A slideshow plugin on any screen: kept.
            fake.Plasma = (exe, args) => exe == "qdbus6" ? "[\"plugin:org.kde.image\",\"plugin:org.kde.slideshow\"]" : null;
            Assert.Equal("slideshow", new LinuxWallpaperPlatform(fake.Run, "KDE").WhyNotWritable());

            // No qdbus at all: plasma-apply-wallpaperimage sets the picture with the fill mode.
            var applied = new List<string[]>();
            var noDbus = new LinuxWallpaperPlatform((exe, args) =>
            {
                if (exe != "plasma-apply-wallpaperimage") return null;
                applied.Add(args);
                return "";
            }, "KDE");
            Assert.True(noDbus.Apply(ccp, WallpaperFit.Fit));
            Assert.Equal(new[] { "--fill-mode", "preserveAspectFit", ccp }, applied.Single());
        }
        finally { File.Delete(own); File.Delete(ccp); }
    }

    [Fact]
    public void Plasma6_filters_disconnected_containments_and_supports_KPackage_wallpaper_directories()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-plasma6-").FullName;
        var ownFile = Path.Combine(dir, "limine-splash.png");
        var kpackageDir = Directory.CreateDirectory(Path.Combine(dir, "Next")).FullName;
        var ccp = Path.Combine(dir, "ccp_collage_1.jpg");
        File.WriteAllText(ownFile, "x");
        File.WriteAllText(ccp, "x");
        try
        {
            var ownFileUri = new Uri(ownFile).AbsoluteUri;
            var kpackageUri = new Uri(kpackageDir).AbsoluteUri;
            Assert.True(LinuxWallpaperPlatform.KdeLocalPath(ownFileUri));
            Assert.True(LinuxWallpaperPlatform.KdeLocalPath(kpackageUri));
            Assert.True(LinuxWallpaperPlatform.KdeLocalPath(kpackageDir));
            Assert.False(LinuxWallpaperPlatform.KdeLocalPath(""));
            Assert.False(LinuxWallpaperPlatform.KdeLocalPath("file:///does/not/exist/missing.png"));
            Assert.False(LinuxWallpaperPlatform.KdeLocalPath("https://example.com/wall.png"));

            // Simulate 3 active screens (0, 1, 2) plus stale disconnected containment 54 (screen 3, Image="", slideshow).
            var containments = new List<(string Id, int Screen, string Plugin, string Image, string Fill)>
            {
                ("45", 0, "org.kde.image", ownFileUri, "2"),
                ("51", 1, "org.kde.image", kpackageUri, "1"),
                ("53", 2, "org.kde.image", kpackageDir, "2"),
                ("54", 3, "org.kde.slideshow", "", "2"),
            };
            const int screenCount = 3;
            var scripts = new List<string>();
            var fake = new FakeLinux
            {
                Plasma = (exe, args) =>
                {
                    if (exe != "qdbus6") return null;
                    var script = args[3];
                    scripts.Add(script);
                    bool filtersActive = script.Contains("d.screen >= 0 && d.screen < screenCount");
                    var visible = filtersActive ? containments.Where(c => c.Screen >= 0 && c.Screen < screenCount) : containments;
                    if (script.Contains("wallpaperPlugin)"))
                        return System.Text.Json.JsonSerializer.Serialize(visible.Select(c => "plugin:" + c.Plugin).ToArray());
                    if (script.StartsWith("print(JSON"))
                        return System.Text.Json.JsonSerializer.Serialize(visible.Select(c => new[] { c.Id, c.Image, c.Fill }).ToArray());
                    return "1";
                },
            };

            var platform = new LinuxWallpaperPlatform(fake.Run, "KDE");
            Assert.Null(platform.WhyNotWritable());
            var snapshot = platform.CaptureForCollage();
            Assert.NotNull(snapshot);
            Assert.DoesNotContain("\"54\"", snapshot!);

            scripts.Clear();
            Assert.True(platform.Apply(ccp, WallpaperFit.Fill));
            Assert.Single(scripts);
            Assert.Contains("if (d.screen < 0 || d.screen >= screenCount) return;", scripts[0]);
            Assert.Contains("[\"45\",\"51\",\"53\"].indexOf(String(d.id))", scripts[0]);
            Assert.DoesNotContain("\"54\"", scripts[0]);

            scripts.Clear();
            Assert.True(platform.Restore(snapshot!));
            Assert.Equal(3, scripts.Count);
            Assert.Contains("String(d.id) !== \"45\"", scripts[0]);
            Assert.Contains("String(d.id) !== \"51\"", scripts[1]);
            Assert.Contains("String(d.id) !== \"53\"", scripts[2]);
            Assert.Contains(System.Text.Json.JsonSerializer.Serialize(kpackageUri), scripts[1]);
            Assert.Contains(System.Text.Json.JsonSerializer.Serialize(kpackageDir), scripts[2]);
            Assert.All(scripts, s => Assert.Contains("print(written)", s));
            fake.Plasma = (_, _) => "0";
            Assert.False(platform.Restore(snapshot!));
            fake.Plasma = (exe, _) => exe == "plasma-apply-wallpaperimage" ? "1" : null;
            Assert.False(platform.Apply(ccp, WallpaperFit.Fill));
        }
        finally { Directory.Delete(dir, true); }
    }

    // ================================================================ Windows (arguments only, never the desktop)

    private sealed class FakeWin32 : IWin32Desktop
    {
        public readonly List<string> Calls = new();
        public string? Reported = @"C:\Users\me\Pictures\beach.jpg";
        public int Type;
        public int Status;
        public List<string> Monitors = new();
        public string? Style = "10|0";
        public readonly HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase) { @"C:\Users\me\Pictures\beach.jpg" };
        public string? SpiGetWallpaper() => Reported;
        public bool SpiSetWallpaper(string path) { Calls.Add("set " + path); return true; }
        public int BackgroundType() => Type;
        public int SlideshowStatus() => Status;
        public IReadOnlyList<string> MonitorWallpapers() => Monitors;
        public string? ReadStyle() => Style;
        public void WriteStyle(string packed) { Calls.Add("style " + packed); Style = packed; }
        public string? TranscodedImageCacheSource() => null;
        public string? TranscodedCachePath => @"C:\Users\me\AppData\Roaming\Microsoft\Windows\Themes\TranscodedWallpaper";
        public string FrozenOriginalPath => @"C:\ccp\temp\ccp_original_wallpaper.jpg";
        public bool Exists(string path) => Files.Contains(path);
        public void Copy(string from, string to) { Calls.Add($"copy {from} -> {to}"); Files.Add(to); }
        public void Delete(string path) { Calls.Add("delete " + path); Files.Remove(path); }
    }

    [Fact]
    public void Windows_writes_the_fit_before_the_picture_and_restores_the_users_fit_then_their_picture()
    {
        var desk = new FakeWin32 { Style = "6|0" };
        var platform = new WindowsWallpaperPlatform(desk);
        var snapshot = platform.CaptureForCollage();
        Assert.NotNull(snapshot);
        desk.Calls.Clear();

        Assert.True(platform.Apply(@"C:\ccp\temp\ccp_collage_1.jpg", WallpaperFit.Span));
        Assert.Equal(new[] { "style 22|0", @"set C:\ccp\temp\ccp_collage_1.jpg" }, desk.Calls);

        desk.Calls.Clear();
        Assert.True(platform.Restore(snapshot!));
        Assert.Equal("style 6|0", desk.Calls[0]);
        Assert.Equal(@"set C:\Users\me\Pictures\beach.jpg", desk.Calls[1]);

        // Windows setting: the user's fit is never touched.
        desk.Calls.Clear();
        Assert.True(platform.Apply(@"C:\x.jpg", WallpaperFit.Windows));
        Assert.Equal(new[] { @"set C:\x.jpg" }, desk.Calls);
    }

    [Theory]
    [InlineData(WallpaperFit.Fill, "10|0")]
    [InlineData(WallpaperFit.Fit, "6|0")]
    [InlineData(WallpaperFit.Stretch, "2|0")]
    [InlineData(WallpaperFit.Span, "22|0")]
    [InlineData(WallpaperFit.Center, "0|0")]
    [InlineData(WallpaperFit.Windows, null)]
    public void Windows_fit_styles_are_WPFs(WallpaperFit fit, string? style) => Assert.Equal(style, WindowsWallpaperPlatform.FitStyle(fit));

    [Fact]
    public void Windows_solid_colour_is_cleared_back_and_its_own_cache_is_never_set_from_itself()
    {
        var desk = new FakeWin32 { Type = 1 };
        var platform = new WindowsWallpaperPlatform(desk);
        var snapshot = platform.CaptureForCollage();
        Assert.Contains(WindowsWallpaperPlatform.SolidColorMarker, snapshot);
        desk.Calls.Clear();
        Assert.True(platform.Restore(snapshot!));
        Assert.Equal("set ", desk.Calls.Last());   // SPI with an empty path: the plain colour comes back (#692)

        // Windows only names its transcoded cache: a frozen copy is what comes back (#1584).
        var cache = new FakeWin32 { Reported = null };
        cache.Files.Add(cache.TranscodedCachePath!);
        var p2 = new WindowsWallpaperPlatform(cache);
        var snap2 = p2.CaptureForCollage();
        Assert.NotNull(snap2);
        Assert.Contains(cache.Calls, c => c.StartsWith("copy ") && c.EndsWith("ccp_original_wallpaper.jpg"));
        cache.Calls.Clear();
        Assert.True(p2.Restore(snap2!));
        Assert.Equal(@"set C:\ccp\temp\ccp_original_wallpaper.jpg", cache.Calls.Last());
        Assert.DoesNotContain(cache.Calls, c => c.Contains("TranscodedWallpaper") && c.StartsWith("set"));
    }

    [Theory]
    [InlineData(2, 0, "slideshow")]
    [InlineData(0, 2, "slideshow")]
    [InlineData(3, 0, "Spotlight")]
    [InlineData(0, 0, null)]
    public void Windows_keeps_a_desktop_one_write_would_lose(int type, int status, string? why)
    {
        Assert.Equal(why, WindowsWallpaperPlatform.DesktopLossReason(type, status, Array.Empty<string>()));
        Assert.Equal("a different picture per monitor",
            WindowsWallpaperPlatform.DesktopLossReason(0, 0, new[] { @"C:\a.jpg", @"C:\b.jpg" }));
        Assert.Null(WindowsWallpaperPlatform.DesktopLossReason(0, 0, new[] { @"C:\a.jpg", @"c:\A.JPG" }));
    }

    /// <summary>WPF WallpaperService.cs:654 WindowsDefaultWallpaper: the first neutral cover for an online picture.</summary>
    [Fact]
    public void Windows_neutral_cover_is_the_stock_Windows_picture()
    {
        var platform = new WindowsWallpaperPlatform(new FakeWin32());
        var expected = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Web", "Wallpaper", "Windows", "img0.jpg");
        Assert.Equal(expected, ((IWallpaperPlatform)platform).NeutralPicture());
        Assert.Null(((IWallpaperPlatform)new FakeDesk()).NeutralPicture());
    }

    [Fact]
    public void Windows_reads_a_WPF_breadcrumb_with_its_saved_fit()
    {
        var desk = new FakeWin32();
        var platform = new WindowsWallpaperPlatform(desk) { LegacyStyle = () => "2|0" };
        Assert.True(platform.Restore(@"C:\Users\me\Pictures\beach.jpg"));
        Assert.Equal(new[] { "style 2|0", @"set C:\Users\me\Pictures\beach.jpg" }, desk.Calls);
    }

    [Fact]
    public void Win32_set_hands_SystemParametersInfo_and_the_broadcast_exactly_WPFs_arguments()
    {
        var spi = new List<(int Action, int Param, string? Path, int Flags)>();
        var notify = new List<(IntPtr Hwnd, uint Msg, IntPtr W, IntPtr L)>();
        var reg = new List<string>();
        var desk = new Win32Desktop
        {
            FrozenOriginalPath = Path.Combine(Path.GetTempPath(), "never-written.jpg"),
        };
        desk.SpiSet = (a, p, path, f) => { spi.Add((a, p, path, f)); return 1; };
        desk.SpiGet = (a, p, sb, f) => { spi.Add((a, p, null, f)); sb.Append(@"C:\w.jpg"); return 1; };
        desk.Notify = (h, m, w, l) => { notify.Add((h, m, w, l)); return true; };
        desk.RegGet = (key, name) => { reg.Add($"get {key}\\{name}"); return name == "WallpaperStyle" ? "10" : name == "TileWallpaper" ? "0" : null; };
        desk.RegSet = (key, name, value) => reg.Add($"set {key}\\{name}={value}");
        desk.RegDelete = (key, name) => reg.Add($"delete {key}\\{name}");
        desk.DesktopWallpaper = () => null;

        Assert.True(desk.SpiSetWallpaper(@"C:\ccp\ccp_collage_1.jpg"));
        Assert.Equal((0x0014, 0, @"C:\ccp\ccp_collage_1.jpg", 0x01), spi.Single());   // SPI_SETDESKWALLPAPER, SPIF_UPDATEINIFILE
        Assert.Equal((new IntPtr(0xffff), 0x001Au, new IntPtr(0x0014), IntPtr.Zero), notify.Single());   // WM_SETTINGCHANGE broadcast (#1453)

        spi.Clear();
        Assert.Equal(@"C:\w.jpg", desk.SpiGetWallpaper());
        Assert.Equal(0x0073, spi.Single().Action);   // SPI_GETDESKWALLPAPER

        Assert.Equal("10|0", desk.ReadStyle());
        desk.WriteStyle("22|0");
        Assert.Contains(@"set Control Panel\Desktop\WallpaperStyle=22", reg);
        Assert.Contains(@"set Control Panel\Desktop\TileWallpaper=0", reg);
        desk.WriteStyle(WindowsWallpaperPlatform.NoStyleMarker);
        Assert.Contains(@"delete Control Panel\Desktop\WallpaperStyle", reg);
        Assert.Contains(@"delete Control Panel\Desktop\TileWallpaper", reg);

        // A refused set never broadcasts.
        notify.Clear();
        desk.SpiSet = (_, _, _, _) => 0;
        Assert.False(desk.SpiSetWallpaper(@"C:\x.jpg"));
        Assert.Empty(notify);
    }
}
