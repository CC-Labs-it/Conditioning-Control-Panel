using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.UI;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The nav rework's rehomed surfaces through the shell (WPF NavRehomeTests, 3fc1ae652; lane
/// sync6-nav-rail-d): the Home System bubble opens Settings > Monitors, the one home of the monitor
/// picker and the four video rows; Library > Folders paints the assets folder chip; the strip's ONE
/// help button shows the lit pill's help (declutter wave 1, WPF f04bd6a52e, replacing the per-pill
/// badges of d0ec7aa8d); the rail medallions follow the active mod's art.
/// </summary>
public sealed class NavRehomeShellTests
{
    private static void Setup()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
    }

    /// <summary>Twin of the WPF NavPillHelpTests.OneHelpButtonShowsTheLitPillsHelp width check: at the
    /// default window's strip width (1469 px) the pill tray of EVERY section ends before the help
    /// button (Companion's bar is the full one); on Settings, which draws no pills, the button is
    /// hidden, and a section change that hides it while it holds focus moves the focus off it.</summary>
    [Fact]
    public async Task TheTrayEndsBeforeTheHelpButtonAt1469AndSettingsHidesIt()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            Setup();
            const double width = 1469;
            var strip = new SectionTabStrip { MotionOverride = MotionLevel.Off, Width = width };
            var w = new Window { Width = width + 40, Height = 300, Content = strip };
            try
            {
                w.Show();
                foreach (var s in NavSections.Order.Where(x => NavStripTable.ShowsPills(x.Key)))
                {
                    strip.Show(s.Key, s.DefaultTab);
                    Dispatcher.UIThread.RunJobs();
                    w.UpdateLayout();
                    var help = strip.HelpButtonForTests;
                    Assert.Equal(1, help.Opacity);
                    // Measured from the last pill, not the track's bounds: a track squeezed by its
                    // column reports the squeezed width, but its horizontal StackPanel still lays every
                    // pill at full width, so the last pill's right edge (plus the track's padding and
                    // border) is where the tray really ends.
                    var track = strip.Track;
                    var lastPill = (Control)strip.PillFor(strip.PillKeys[^1])!.Parent!;
                    double trackRight = lastPill.TranslatePoint(new Point(lastPill.Bounds.Width, 0), strip)!.Value.X
                        + track.Padding.Right + track.BorderThickness.Right;
                    double helpLeft = help.TranslatePoint(default, strip)!.Value.X;
                    Assert.True(trackRight <= helpLeft + 0.5,
                        $"{s.Key}: the tray ({trackRight:0.#}) runs under the help button ({helpLeft:0.#})");
                    Assert.True(helpLeft + help.Bounds.Width <= width + 0.5, $"{s.Key}: the help button leaves the strip");
                }

                // Focus on the help button, then a section with nothing to explain: the button hides
                // and gives the keyboard focus up (never left on an invisible control).
                strip.Show(NavSections.Companion, NavSections.Find(NavSections.Companion)!.DefaultTab);
                Dispatcher.UIThread.RunJobs();
                Assert.True(strip.HelpButtonForTests.Focus(NavigationMethod.Tab));
                Assert.True(strip.HelpButtonForTests.IsFocused);
                strip.Show(NavSections.Settings, NavSections.Find(NavSections.Settings)!.DefaultTab);
                Dispatcher.UIThread.RunJobs();
                var hidden = strip.HelpButtonForTests;
                Assert.Equal(0, hidden.Opacity);
                Assert.False(hidden.IsHitTestVisible);
                Assert.False(hidden.Focusable);
                Assert.Null(strip.HelpShownFor);
                Assert.False(hidden.IsFocused);
            }
            finally { w.Close(); }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task SystemBubbleOpensMonitors_TheOneHomeOfThePickerAndVideoRows()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            Setup();
            var s = CoreSettings.Current;
            bool fillBefore = s.FillAllMonitorsWithVideo;
            var shellBefore = ExternalOpener.Shell;
            MainShellWindow? w = null;
            try
            {
                w = new MainShellWindow();
                w.Show();
                Dispatcher.UIThread.RunJobs();

                w.ShowTab("settings");
                var dash = w.Named<SettingsTabView>("SettingsTab")!;
                dash.FindControl<Button>("VelvetBtnSystem")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("appsettings", w.CurrentTab);
                var page = w.Named<AppSettingsTabView>("AppSettingsTab")!;
                Assert.Equal("monitors", page.CheckedSectionKey);
                // WPF OpenAppSettingsSection scrolls the section into view, not just the pill lit.
                var scroll = page.FindControl<ScrollViewer>("SectionScroll")!;
                var stack = page.FindControl<StackPanel>("SectionStack")!;
                var monY = page.FindControl<Control>("SectionMonitors")!.TranslatePoint(default, stack)!.Value.Y;
                Assert.True(monY > 0);
                Assert.True(scroll.Offset.Y >= monY - 4 - 0.5, $"offset {scroll.Offset.Y} < Monitors y {monY}");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("monitors", page.CheckedSectionKey);
                Assert.EndsWith(Loc.Get("settings_section_monitors"), w.Named<SectionTabStrip>("SectionStrip")!.CrumbText);

                // Monitors is the one home of the picker (WPF 5a3123f71): General no longer draws it.
                var monitors = page.FindControl<MonitorsSettingsSection>("SectionMonitors")!;
                Assert.Single(monitors.GetVisualDescendants().OfType<MonitorTargetPicker>());
                Assert.Empty(page.FindControl<GeneralSettingsSection>("SectionGeneral")!.GetVisualDescendants().OfType<MonitorTargetPicker>());

                // A row writes its setting, and a write from elsewhere repaints the row.
                var fill = monitors.FindControl<CheckBox>("ChkFillAllMon")!;
                fill.IsChecked = !fillBefore;
                Assert.Equal(!fillBefore, s.FillAllMonitorsWithVideo);
                s.FillAllMonitorsWithVideo = fillBefore;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(fillBefore, fill.IsChecked);

                // Settings > Data > Open logs folder (WPF 7e50c9381) hands the logs folder to the opener.
                var logs = Path.Combine(CorePaths.UserData, "logs");
                Directory.CreateDirectory(logs);
                string? opened = null;
                ExternalOpener.Shell = t => { opened = t; return true; };
                w.OpenAppSettingsSection("data");
                page.FindControl<DataSettingsSection>("SectionData")!.FindControl<Button>("BtnOpenLogsFolder")!
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(logs, opened);
            }
            finally
            {
                ExternalOpener.Shell = shellBefore;
                s.FillAllMonitorsWithVideo = fillBefore;
                w?.Close();
            }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task TheFoldersKeyLandsOnTheAssetsFolderChip_AndOneHelpButtonShowsTheLitPillsHelp()
    {
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            Setup();
            var motionBefore = CoreSettings.Current.MotionLevel;
            MainShellWindow? w = null;
            try
            {
                CoreSettings.Current.MotionLevel = MotionLevel.Full;   // NavGlow is off under Off
                w = new MainShellWindow();
                w.Show();
                Dispatcher.UIThread.RunJobs();

                w.ShowTab("assets");
                var assets = w.Named<AssetsTabView>("AssetsTab")!;
                await assets.AssetScan;
                Dispatcher.UIThread.RunJobs();
                var strip = w.Named<SectionTabStrip>("SectionStrip")!;
                // Already on the page, so only the zone landing (ScrollToZone) can repaint the chip.
                assets.FindControl<TextBlock>("TxtAssetsFolderPath")!.Text = "";
                w.ShowTab("folders");   // old favourites, tips and tours still say it; the pill is gone since 2026-12-24
                Assert.Equal("assets", strip.ActivePillKey);
                await assets.AssetScan;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("folders", w.CurrentTab);
                Assert.True(assets.IsVisible);
                Assert.Equal(CorePaths.EffectiveAssets, assets.FindControl<TextBlock>("TxtAssetsFolderPath")!.Text);
                // The landing glows the chip and the preset picker once (WPF AssetsTabView :25-68).
                Assert.Equal(1, Glows(assets.FindControl<Control>("ZoneFolders")!));
                // An empty library hides the preset picker (24 December 2026), and a hidden box cannot glow.
                var presets = assets.FindControl<Control>("CmbAssetPresets")!;
                Assert.Equal(presets.IsEffectivelyVisible ? 1 : 0, Glows(presets));

                // Declutter wave 1 (2026-11-15): no pill carries a "?" badge of its own (its host
                // holds the pill and nothing else); every pill still says its line in its tooltip.
                var helpButton = strip.HelpButtonForTests;
                foreach (var key in strip.PillKeys)
                {
                    var pill = strip.PillFor(key)!;
                    Assert.Single(((Panel)pill.Parent!).Children);
                    Assert.DoesNotContain(helpButton, pill.GetVisualDescendants());
                    Assert.Contains(Loc.Get("nav_help_" + key), (string)ToolTip.GetTip(pill)!);
                }

                // ONE help button at the strip's right end shows the lit pill's help card.
                w.UpdateLayout();
                var lit = strip.ActivePillKey!;
                Assert.Equal(lit, strip.HelpShownFor);
                Assert.Equal(Loc.Get("nav_help_" + lit), strip.HelpLineShown);
                Assert.Equal(1, helpButton.Opacity);
                Assert.True(helpButton.IsHitTestVisible && helpButton.Focusable);
                var card = Assert.IsAssignableFrom<Panel>(ToolTip.GetTip(helpButton));
                Assert.Contains(card.Children.OfType<TextBlock>(), t => t.Text == strip.HelpLineShown);
                var last = (Control)strip.PillFor(strip.PillKeys[^1])!.Parent!;
                double lastRight = last.TranslatePoint(new Point(last.Bounds.Width, 0), strip)!.Value.X;
                double at = helpButton.TranslatePoint(default, strip)!.Value.X;
                Assert.True(at >= lastRight, "the help button overlaps the pills");
                Assert.True(at + helpButton.Bounds.Width <= strip.Bounds.Width + 0.5, "the help button is clipped");

                // It follows the lit pill.
                var other = strip.PillKeys.FirstOrDefault(k => k != lit && NavStripTable.ActivePill(k) == k
                    && NavSections.Find(strip.Section)!.Tabs.First(t => t.Key == k).Kind is NavTabKind.Tab or NavTabKind.Zone);
                if (other != null)
                {
                    strip.PillFor(other)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(other, strip.ActivePillKey);
                }
                Assert.Equal(strip.ActivePillKey, strip.HelpShownFor);
                Assert.Equal(Loc.Get("nav_help_" + strip.ActivePillKey), strip.HelpLineShown);

                // The host stays the pill's size.
                w.UpdateLayout();
                var host = (Control)strip.PillFor("assets")!.Parent!;
                Assert.Equal(strip.PillFor("assets")!.Bounds.Size, host.Bounds.Size);
            }
            finally { w?.Close(); CoreSettings.Current.MotionLevel = motionBefore; }
        });
    }

    private static int Glows(Visual v) =>
        global::Avalonia.Controls.Primitives.AdornerLayer.GetAdornerLayer(v)?.Children
            .OfType<global::ConditioningControlPanel.Avalonia.Controls.NavGlowRing>()
            .Count(r => global::Avalonia.Controls.Primitives.AdornerLayer.GetAdornedElement(r) == v) ?? 0;

    [Fact]
    public async Task RailMedallionsWearTheActiveModsDoorArt()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            Setup();
            var dir = Directory.CreateTempSubdirectory();
            var png = Path.Combine(dir.FullName, "door.png");
            using (var bmp = new WriteableBitmap(new PixelSize(6, 3), new Vector(96, 96)))
                bmp.Save(png);
            var previous = CoreModArt.OverridePathProvider;
            var previousMod = CoreMods.ActiveModPackageProvider;
            var previousModId = CoreMods.ActiveModIdProvider;
            MainShellWindow? w = null;
            try
            {
                // The app-wide helpers (neon signs, radio) sign up once, with the first window of the run.
                var first = new MainShellWindow();
                first.Show();
                Dispatcher.UIThread.RunJobs();
                first.Close();
                var before = ModListeners();
                w = new MainShellWindow();
                w.Show();
                Dispatcher.UIThread.RunJobs();
                var play = w.Named<Image>("ImgDoorPlay")!;
                Assert.False(play.IsVisible); // the neon sign (owner, 2026-12-24; RailSignsTests)
                Assert.False(w.Named<Border>("ShadeDoorSocial")!.IsVisible);

                CoreModArt.OverridePathProvider = p => p is "nav/door_play.png" or "nav/door_social.png" ? png : null;
                var package = new ModPackage(new ModManifest(), null, false);
                CoreMods.ActiveModPackageProvider = () => package;
                CoreMods.ActiveModIdProvider = () => "door-art-mod";   // neon is on for CCP Default only
                CoreMods.RaiseModChanged(null, package);
                Dispatcher.UIThread.RunJobs();
                Assert.True(play.IsVisible);
                Assert.Equal(new PixelSize(128, 64), ((Bitmap)play.Source!).PixelSize); // the mod's 2:1 art at the 128px cap
                Assert.Equal(new PixelSize(128, 64), ((Bitmap)w.Named<Image>("ImgDoorSocial")!.Source!).PixelSize);

                w.Close();
                // The window leaves with its subscriber (P68).
                Assert.Empty(ModListeners().Except(before).Select(l => $"{l.Method.DeclaringType}.{l.Method.Name} on {l.Target ?? "the class itself"}"));
            }
            finally
            {
                CoreModArt.OverridePathProvider = previous;
                CoreMods.ActiveModPackageProvider = previousMod;
                CoreMods.ActiveModIdProvider = previousModId;
                w?.Close();
                dir.Delete(true);
            }
            return Task.CompletedTask;
        });
    }

    private static System.Delegate[] ModListeners()
        => (typeof(CoreMods).GetField(nameof(CoreMods.ModChanged), BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null) as System.Delegate)?.GetInvocationList() ?? System.Array.Empty<System.Delegate>();
}
