using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls.Rows;
using ConditioningControlPanel.Avalonia.Views.Controls.Studio;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Controls.Preview;
using ConditioningControlPanel.Controls.Preview.Scenes;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Lane W of the parity push (2026-12-09): the Studio Wallpaper page ported from WPF 7.4.5
/// (Views/Controls/Studio/WallpaperFeatureControl.xaml(.cs)). It loads and writes the same Collage* settings,
/// shows the same rows per mode, keeps Run with CCP behind its warning, places the "wallpaper" preview where WPF
/// does, and reaches the desktop only through the engine (lane h5: Platform/WallpaperHead, door open 2026-12-09).
/// Proof renders (1100 px wide) go to C:/Projects/ccp-p9-proof/w/ when that folder's parent exists.
/// </summary>
public sealed class WallpaperFeatureControlTests
{
    private const string ProofDir = "C:/Projects/ccp-p9-proof/w";

    private static void EnsureApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont()
                .With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                .ConfigureFonts(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static void Click(Button b)
    {
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void Save(Window w, string name)
    {
        // A lane's own evidence folder when it names one, else the page's first proof folder.
        var dir = Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } evidence ? evidence : ProofDir;
        if (!Directory.Exists("C:/Projects") && dir == ProofDir) return;
        Directory.CreateDirectory(dir);
        var size = new PixelSize((int)Math.Ceiling(w.Bounds.Width), (int)Math.Ceiling(w.Bounds.Height));
        using var rtb = new RenderTargetBitmap(size, new Vector(96, 96));
        rtb.Render(w);
        rtb.Save(Path.Combine(dir, name));
    }

    /// <summary>Runs <paramref name="body"/> on a fresh settings service, putting settings.json back after.</summary>
    private static void WithSettings(Action<SettingsService> body)
    {
        var settingsPath = Path.Combine(CorePaths.UserData, "settings.json");
        var saved = File.Exists(settingsPath) ? File.ReadAllBytes(settingsPath) : null;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        try { body(service); }
        finally
        {
            service.SealForReset();
            if (saved is null) File.Delete(settingsPath); else File.WriteAllBytes(settingsPath, saved);
        }
    }

    [Fact]
    public Task The_page_loads_and_writes_the_collage_settings_as_WPF() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        WithSettings(service =>
        {
            var s = service.Current;
            s.CollageWallpaperEnabled = false;
            s.CollageMode = WallpaperMode.Static;
            s.CollageWallpaperRotate = true;
            s.CollageWallpaperIntervalSeconds = 60;
            s.CollageWallpaperFit = WallpaperFit.Fill;
            s.PerformanceMode = false;
            var page = new WallpaperFeatureControl();
            var w = new Window { Width = 1100, Height = 800, Content = page };
            w.Show();
            Dispatcher.UIThread.RunJobs();
            try
            {
                var enable = page.FindControl<CheckBox>("ChkEnable")!;
                var fit = page.FindControl<ComboBox>("CmbWpFit")!;
                var hint = page.FindControl<TextBlock>("TxtWpHint")!;
                Assert.False(enable.IsChecked);
                Assert.Equal((int)WallpaperFit.Fill, fit.SelectedIndex);
                Assert.True(page.FindControl<Grid>("RowWpInterval")!.IsVisible, "Rotate on shows the interval");
                Assert.False(page.FindControl<Grid>("RowWpOwnImage")!.IsVisible);
                Assert.Equal("1m", page.FindControl<RowValue>("TxtWpIntervalPretty")!.Text);

                enable.IsChecked = true;
                Assert.True(s.CollageWallpaperEnabled);
                Assert.False(hint.IsVisible, "Static has nothing to say here");

                // Dynamic: no fit row, Save says why it is greyed, and this head says Dynamic is unavailable.
                Click(page.FindControl<Button>("BtnWpDynamic")!);
                Assert.Equal(WallpaperMode.Dynamic, s.CollageMode);
                Assert.False(page.FindControl<Grid>("RowWpFit")!.IsVisible);
                Assert.True(page.FindControl<TextBlock>("TxtWpSaveDynamic")!.IsVisible);
                Assert.True(hint.IsVisible);
                Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("hint_wallpaper_dynamic_unavailable"), hint.Text);
                Assert.False(page.FindControl<Button>("BtnWpSave")!.IsEnabled, "nothing of ours is up, so nothing to save");

                // Own image with nothing picked: the picker opens; a cancel keeps the mode.
                page.PickOwnImageOverride = () => Task.FromResult<string?>(null);
                Click(page.FindControl<Button>("BtnWpOwn")!);
                Assert.Equal(WallpaperMode.Dynamic, s.CollageMode);
                var file = Path.Combine(Directory.CreateTempSubdirectory("ccp-wp-own-").FullName, "mine.png");
                File.WriteAllBytes(file, new byte[] { 1 });
                page.PickOwnImageOverride = () => Task.FromResult<string?>(file);
                Click(page.FindControl<Button>("BtnWpOwn")!);
                Assert.Equal(WallpaperMode.OwnImage, s.CollageMode);
                Assert.Equal(file, s.CollageOwnImagePath);
                Assert.True(page.FindControl<Grid>("RowWpOwnImage")!.IsVisible);
                Assert.False(page.FindControl<Grid>("RowWpRotate")!.IsVisible);
                Assert.False(page.FindControl<Grid>("RowWpInterval")!.IsVisible);
                Assert.Equal("mine.png", page.FindControl<TextBlock>("TxtWpOwnImage")!.Text);

                // Back to Static: the interval slider and the typed box write the same setting.
                Click(page.FindControl<Button>("BtnWpStatic")!);
                page.FindControl<Slider>("SliderWpInterval")!.Value = 120;
                Assert.Equal(120, s.CollageWallpaperIntervalSeconds);
                Assert.Equal("2m", page.FindControl<RowValue>("TxtWpIntervalPretty")!.Text);
                fit.SelectedIndex = (int)WallpaperFit.Center;
                Assert.Equal(WallpaperFit.Center, s.CollageWallpaperFit);
                page.FindControl<CheckBox>("ChkWpRotate")!.IsChecked = false;
                Assert.False(s.CollageWallpaperRotate);
                Assert.False(page.FindControl<Grid>("RowWpInterval")!.IsVisible);

                // A write from elsewhere (preset, cloud restore) repaints the page.
                s.CollageWallpaperEnabled = false;
                Dispatcher.UIThread.RunJobs();
                Assert.False(enable.IsChecked);
                Directory.Delete(Path.GetDirectoryName(file)!, true);
            }
            finally { w.Close(); }
        });
        return Task.CompletedTask;
    });

    [Fact]
    public Task Performance_mode_refuses_Dynamic_and_run_with_CCP_needs_the_warning() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        WithSettings(service =>
        {
            var s = service.Current;
            s.CollageMode = WallpaperMode.Static;
            s.PerformanceMode = true;
            s.CollageRunWithCcp = false;
            var page = new WallpaperFeatureControl();
            var w = new Window { Width = 1100, Height = 800, Content = page };
            w.Show();
            Dispatcher.UIThread.RunJobs();
            try
            {
                Click(page.FindControl<Button>("BtnWpDynamic")!);
                Assert.Equal(WallpaperMode.Static, s.CollageMode);
                var hint = page.FindControl<TextBlock>("TxtWpHint")!;
                Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("hint_wallpaper_dynamic_perf"), hint.Text);

                var run = page.FindControl<CheckBox>("ChkWpRunWithCcp")!;
                page.ConfirmRunWithCcpOverride = () => Task.FromResult(false);
                run.IsChecked = true;
                Dispatcher.UIThread.RunJobs();
                Assert.False(s.CollageRunWithCcp);
                Assert.False(run.IsChecked, "a cancelled warning snaps the toggle back");

                page.ConfirmRunWithCcpOverride = () => Task.FromResult(true);
                run.IsChecked = true;
                Dispatcher.UIThread.RunJobs();
                Assert.True(s.CollageRunWithCcp);
                run.IsChecked = false;
                Assert.False(s.CollageRunWithCcp);
            }
            finally { w.Close(); }
        });
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_rack_lists_the_page_only_when_the_head_opens_the_door() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var was = SettingsPaletteIndex.WallpaperDoorAvailableProvider;
        try
        {
            foreach (var (provider, listed) in new (Func<bool>?, bool)[] { (null, false), (() => false, false), (() => true, true) })
            {
                SettingsPaletteIndex.WallpaperDoorAvailableProvider = provider;
                WithSettings(_ =>
                {
                    var rack = new StudioTabView();
                    var host = new Window { Content = rack };
                    try
                    {
                        host.Show();
                        Dispatcher.UIThread.RunJobs();
                        var panel = rack.FindControl<WallpaperFeatureControl>("PanelWallpaper");
                        Assert.NotNull(panel);
                        Assert.Equal(listed, rack.HostedFeaturePanels.Contains(panel!));
                        Assert.False(rack.FindControl<ScrollViewer>("HostWallpaper")!.IsVisible);
                    }
                    finally { host.Close(); }
                });
            }
        }
        finally { SettingsPaletteIndex.WallpaperDoorAvailableProvider = was; }
        return Task.CompletedTask;
    });

    /// <summary>Safety: the page never writes a wallpaper itself. Every change goes through the engine
    /// (WallpaperHead.Service, the one queue with the capture and restore), exactly where WPF calls App.Wallpaper.</summary>
    [Fact]
    public void The_page_never_touches_a_wallpaper_writer()
    {
        var lines = File.ReadAllLines(Path.Combine(RepoRoot(), "CCP.Avalonia", "Views", "Controls", "Studio", "WallpaperFeatureControl.axaml.cs"));
        var code = string.Join("\n", lines.Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));
        foreach (var banned in new[] { "SystemParametersInfo", "gsettings", "xfconf", "qdbus", "IWallpaperPlatform", "Process.Start", ".Apply(", "Win32Desktop" })
            Assert.DoesNotContain(banned, code);
        foreach (var engineCall in new[] { "RestartCollage", "ApplyRunPolicy", "RefreshCollageSchedule", "ApplyOwnImageNow", "CurrentSavableWallpaper", "WallpaperSaver.SaveCopy" })
            Assert.Contains(engineCall, code);
    }

    [Fact]
    public Task A_Linux_desktop_with_no_wallpaper_interface_is_named_on_the_page() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var was = global::ConditioningControlPanel.Avalonia.Platform.WallpaperHead.UnsupportedDesktop;
        global::ConditioningControlPanel.Avalonia.Platform.WallpaperHead.UnsupportedDesktop = "sway";
        try
        {
            WithSettings(service =>
            {
                var s = service.Current;
                s.CollageWallpaperEnabled = false;
                s.CollageMode = WallpaperMode.Static;
                var page = new WallpaperFeatureControl();
                var w = new Window { Width = 1100, Height = 800, Content = page };
                w.Show();
                Dispatcher.UIThread.RunJobs();
                try
                {
                    var hint = page.FindControl<TextBlock>("TxtWpHint")!;
                    // WPF RefreshHint :201: off says nothing, as for a slideshow desktop on Windows.
                    Assert.False(hint.IsVisible);
                    Save(w, "WallpaperFeatureControl-linux-unsupported-off.png");
                    s.CollageWallpaperEnabled = true;
                    Dispatcher.UIThread.RunJobs();
                    Save(w, "WallpaperFeatureControl-linux-unsupported-on.png");
                    Assert.True(hint.IsVisible, "switched on: the page says why nothing changes");
                    Assert.Equal(ConditioningControlPanel.Localization.Loc.GetF("hint_wallpaper_desktop_unsupported", "sway"), hint.Text);
                    Assert.Contains("sway", hint.Text);
                    // Dynamic draws in a window, not through the setter: the setter's limit is not its reason.
                    s.CollageMode = WallpaperMode.Dynamic;
                    Dispatcher.UIThread.RunJobs();
                    Assert.NotEqual(ConditioningControlPanel.Localization.Loc.GetF("hint_wallpaper_desktop_unsupported", "sway"), hint.Text);
                }
                finally { w.Close(); }
            });
        }
        finally { global::ConditioningControlPanel.Avalonia.Platform.WallpaperHead.UnsupportedDesktop = was; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Proof_renders_the_page_at_1100_with_the_wallpaper_preview() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        EffectPreview.GateOverride = () => (MotionLevel.Full, false, true, true);
        try
        {
            WithSettings(service =>
            {
                var s = service.Current;
                s.CollageWallpaperEnabled = true;
                s.CollageMode = WallpaperMode.Static;
                s.CollageWallpaperRotate = true;
                s.CollageWallpaperIntervalSeconds = 90;
                var page = new WallpaperFeatureControl();
                var scroll = new ScrollViewer { Content = page, Padding = new Thickness(2, 0, 14, 10) };
                var w = new Window { Width = 1100, Height = 640, Content = scroll };
                w.Show();
                Dispatcher.UIThread.RunJobs();
                try
                {
                    var preview = page.FindControl<EffectPreview>("Preview")!;
                    var scene = Assert.IsType<WallpaperPreviewScene>(preview.SceneInstance);
                    for (int i = 0; i < 60; i++) scene.Tick(0.05);
                    preview.InvalidateVisual();
                    Dispatcher.UIThread.RunJobs();
                    Save(w, "WallpaperFeatureControl.png");

                    s.CollageMode = WallpaperMode.Dynamic;
                    Dispatcher.UIThread.RunJobs();
                    Save(w, "WallpaperFeatureControl-dynamic.png");
                }
                finally { w.Close(); }
            });
        }
        finally { EffectPreview.GateOverride = null; }
        return Task.CompletedTask;
    });

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
