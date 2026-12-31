using System;
using System.Linq;
using System.IO;
using Path = System.IO.Path;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class DashboardDecorationTests
{
    [Fact]
    public Task MysteryDoorbellFlipReversalAndTeardown() => WithShell((shell, tab, time) =>
    {
        var badge = tab.FindControl<Border>("MysteryBadge")!;
        var glow = tab.FindControl<Border>("MysteryGlow")!;
        var face = tab.FindControl<Border>("MysteryRevealFace")!;
        var host = tab.FindControl<Grid>("MysteryFlipHost")!;
        var plate = Assert.IsType<Grid>(Assert.Single(host.Children));
        var scale = (ScaleTransform)((TransformGroup)plate.RenderTransform!).Children[0];
        tab.ApplyDashboardDecoration(true, true);
        Assert.True(badge.IsVisible);
        Assert.Null(badge.Effect);
        time.Advance(TimeSpan.FromSeconds(.9)); BeatLoop.StepAll();
        Assert.Equal(.95, glow.Opacity, 3);
        Assert.Equal(1.12, ((ScaleTransform)((TransformGroup)badge.RenderTransform!).Children[0]).ScaleX, 3);
        host.RaiseEvent(new PointerEventArgs(InputElement.PointerEnteredEvent, host,
            new Pointer(1, PointerType.Mouse, true), shell, default, 0, PointerPointProperties.None, KeyModifiers.None));
        Assert.False(badge.IsVisible);
        Assert.Equal(DateTime.Now.ToString("yyyy-MM-dd"), CoreSettings.Current.DailyGiftLastRevealDate);
        time.Advance(TimeSpan.FromSeconds(.075)); BeatLoop.StepAll();
        Assert.InRange(scale.ScaleX, .8, .99);
        double before = scale.ScaleX;
        host.RaiseEvent(new PointerEventArgs(InputElement.PointerExitedEvent, host,
            new Pointer(1, PointerType.Mouse, true), shell, default, 0, PointerPointProperties.None, KeyModifiers.None)); // reverse before crossing
        Assert.Equal(before, scale.ScaleX);
        time.Advance(TimeSpan.FromSeconds(.15)); BeatLoop.StepAll();
        Assert.Equal(1, scale.ScaleX); Assert.False(face.IsVisible);
        tab.RequestMysteryFace(true);
        time.Advance(TimeSpan.FromSeconds(.15)); BeatLoop.StepAll();
        Assert.True(face.IsVisible); Assert.Equal(0, scale.ScaleX);
        time.Advance(TimeSpan.FromSeconds(.15)); BeatLoop.StepAll();
        Assert.Equal(1, scale.ScaleX);
        tab.RequestMysteryFace(false);
        tab.ApplyDashboardDecoration(false, false); // motion off during turn settles wanted face
        Assert.False(face.IsVisible); Assert.Equal(1, scale.ScaleX);
        tab.RequestMysteryFace(true); Assert.True(face.IsVisible); // still reveals without motion
        shell.ShowTab("appsettings"); Dispatcher.UIThread.RunJobs();
        Assert.False(face.IsVisible);
        shell.ShowTab("settings"); Dispatcher.UIThread.RunJobs();
        Assert.False(badge.IsVisible); // tab bounce never re-arms an opened gift
        CoreSettings.Current.DailyGiftLastRevealDate = "";
        tab.ApplyDashboardDecoration(false, false);
        Assert.True(badge.IsVisible); Assert.Equal(.55, glow.Opacity, 3);
    });

    // WPF SettingsTabView.xaml:1030-1032: the NEW TODAY badge wears its own gold halo
    // (DropShadowEffect #FFD54A, Blur 10, Opacity 0.85); here a BoxShadow, never an Effect on a tile.
    [Fact]
    public Task MysteryBadgeWearsWpfsGoldHaloAsABoxShadow() => WithShell((shell, tab, time) =>
    {
        var badge = tab.FindControl<Border>("MysteryBadge")!;
        Assert.Null(badge.Effect);
        Assert.Equal(1, badge.BoxShadow.Count);
        var shadow = badge.BoxShadow[0];
        Assert.Equal(Color.FromArgb(0xD9, 0xFF, 0xD5, 0x4A), shadow.Color);
        Assert.Equal(10, shadow.Blur);
        Assert.Equal(0, shadow.OffsetX); Assert.Equal(0, shadow.OffsetY); Assert.Equal(0, shadow.Spread);
        Assert.False(shadow.IsInset);
    });

    // WPF SettingsTabView.xaml:1936-2084: the account strip is three columns (faces, bubble bar, "?")
    // with no diagnostics door; the Linux head's wrench is gone with its handler.
    [Fact]
    public Task AccountStripCarriesNoDiagnosticsWrench() => WithShell((shell, tab, time) =>
    {
        Assert.Null(tab.FindControl<Button>("BtnOpenDiagnostics"));
        var grid = Assert.IsType<Grid>(tab.FindControl<Border>("AccountStrip")!.Child);
        Assert.Equal(3, grid.ColumnDefinitions.Count);
        Assert.Equal(3, Grid.GetColumnSpan(tab.FindControl<Border>("AccountStripSheen")!));
        Assert.DoesNotContain(grid.GetLogicalDescendants().OfType<IconGlyph>(), g => g.Kind.ToString() == "WrenchScrewdriver");
        Assert.Null(typeof(SettingsTabView).GetMethod("BtnOpenDiagnostics_Click",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic));
    });

    [Fact]
    public Task MysteryRevealUsesDailyFeatureAndPremiumTierRules() => WithShell((shell, tab, time) =>
    {
        var oldDaily = CoreEntitlement.DailyFreeKeyProvider;
        var oldPremium = CoreEntitlement.HasPremiumProvider;
        try
        {
            CoreEntitlement.DailyFreeKeyProvider = () => "dtrh";
            CoreEntitlement.HasPremiumProvider = () => false;
            tab.ApplyDashboardDecoration(false, false);
            Assert.Equal("Down the Rabbit Hole", tab.FindControl<TextBlock>("MysteryRevealName")!.Text);
            var badge = tab.FindControl<TierBadge>("MysteryRevealBadge")!;
            Assert.Equal(1, badge.Tier); Assert.True(badge.FreeToday);
            CoreEntitlement.HasPremiumProvider = () => true;
            tab.ApplyDashboardDecoration(false, false);
            Assert.Equal(0, badge.Tier); Assert.False(badge.FreeToday);
        }
        finally
        {
            CoreEntitlement.DailyFreeKeyProvider = oldDaily;
            CoreEntitlement.HasPremiumProvider = oldPremium;
        }
    });

    [Fact]
    public Task MysteryRepaintsOnLanguageChangeWithoutMotionChange() => WithShell((shell, _, time) =>
    {
        var oldDaily = CoreEntitlement.DailyFreeKeyProvider;
        var language = LocalizationManager.Instance.CurrentLanguage;
        var tab = new SettingsTabView();
        var window = new Window { Content = tab };
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs();
            string key = "takeover";
            CoreEntitlement.DailyFreeKeyProvider = () => key;
            tab.RefreshMysteryFace();
            var name = tab.FindControl<TextBlock>("MysteryRevealName")!;
            Assert.Equal(Loc.Get("tab_takeover"), name.Text);
            key = "dtrh";
            LocalizationManager.Instance.SetLanguage("fr");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Down the Rabbit Hole", name.Text);
            Assert.Equal(Loc.Get("mosaic_free_today"), tab.CardMystery.Title);
        }
        finally
        {
            window.Close();
            CoreEntitlement.DailyFreeKeyProvider = oldDaily;
            LocalizationManager.Instance.SetLanguage(language);
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public Task MysteryRepaintsOnModChangeWithoutMotionChange() => WithShell((shell, tab, time) =>
    {
        var oldDaily = CoreEntitlement.DailyFreeKeyProvider;
        var oldId = CoreMods.ActiveModIdProvider;
        var oldArt = CoreModArt.OverridePathProvider;
        string key = "takeover", mod = "first";
        var requests = new ConcurrentQueue<string>(); // the shell's tabs warm art on pool threads through this provider
        try
        {
            CoreEntitlement.DailyFreeKeyProvider = () => key;
            CoreMods.ActiveModIdProvider = () => mod;
            CoreModArt.OverridePathProvider = path => { requests.Enqueue(path); return null; };
            tab.ApplyDashboardDecoration(false, false);
            var art = tab.FindControl<Border>("MysteryRevealFace")!.GetLogicalDescendants()
                .OfType<Border>().Select(b => b.Background).OfType<ImageBrush>().First();
            var previousArt = art.Source;
            Assert.NotNull(previousArt);
            requests.Clear();
            key = "dtrh"; mod = "second";
            CoreMods.RaiseModChanged(null, new ConditioningControlPanel.Models.ModPackage(
                ConditioningControlPanel.Models.BuiltInMods.CCPDefault, null, isBuiltIn: true));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Down the Rabbit Hole", tab.FindControl<TextBlock>("MysteryRevealName")!.Text);
            Assert.Contains("features/dtrh.png", requests);
            Assert.NotSame(previousArt, art.Source);
        }
        finally
        {
            CoreEntitlement.DailyFreeKeyProvider = oldDaily;
            CoreMods.ActiveModIdProvider = oldId;
            CoreModArt.OverridePathProvider = oldArt;
        }
    });

    [Fact]
    public Task MysteryRepaintsWhenTodayChanges() => WithShell((shell, tab, time) =>
    {
        var oldDaily = CoreEntitlement.DailyFreeKeyProvider;
        var oldPremium = CoreEntitlement.HasPremiumProvider;
        var daily = new DailyFreeService(fetchOverride: false);
        string key = "unknown";
        var repaint = ConditioningControlPanel.Avalonia.App.WireDailyRepaints(daily, shell);
        try
        {
            CoreEntitlement.DailyFreeKeyProvider = () => key;
            CoreEntitlement.HasPremiumProvider = () => false;
            tab.ApplyDashboardDecoration(false, false);
            Dispatcher.UIThread.RunJobs();
            // RefreshNavPremiumTags normally reruns the dashboard FX gate. Park that gate so
            // this checks the daily event's own repaint rather than the incidental FX pass.
            typeof(MainShellWindow).GetField("_dashboardFxInitialized",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(shell, false);
            var badge = tab.FindControl<TierBadge>("MysteryRevealBadge")!;
            Assert.Equal(0, badge.Tier);
            key = "dtrh";
            daily.NotifyInputsChanged();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Down the Rabbit Hole", tab.FindControl<TextBlock>("MysteryRevealName")!.Text);
            Assert.Equal(1, badge.Tier);
            Assert.True(badge.FreeToday);
        }
        finally
        {
            daily.TodayChanged -= repaint;
            CoreEntitlement.DailyFreeKeyProvider = oldDaily;
            CoreEntitlement.HasPremiumProvider = oldPremium;
        }
    });

    // WPF MainWindow.Presets.cs:1211,1274: try the plain box, including mod overrides, first.
    [Fact]
    public Task MysteryVoiceAndUnknownTryPlainBoxBeforeThemedArt() => WithShell((shell, tab, time) =>
    {
        var oldDaily = CoreEntitlement.DailyFreeKeyProvider;
        var oldId = CoreMods.ActiveModIdProvider;
        var oldArt = CoreModArt.OverridePathProvider;
        var scratch = Directory.CreateTempSubdirectory("ccp-mystery-box-");
        var path = Path.Combine(scratch.FullName, "box.png");
        using (var bitmap = new WriteableBitmap(new PixelSize(12, 6), new Vector(96, 96))) bitmap.Save(path);
        var requests = new ConcurrentQueue<string>(); // the shell's tabs warm art on pool threads through this provider
        try
        {
            string key = "voice";
            CoreEntitlement.DailyFreeKeyProvider = () => key;
            CoreMods.ActiveModIdProvider = () => ConditioningControlPanel.Models.BuiltInMods.DronificationId;
            CoreModArt.OverridePathProvider = name => { requests.Enqueue(name); return name == "features/mysterybox.png" ? path : null; };
            var art = tab.FindControl<Border>("MysteryRevealFace")!.GetLogicalDescendants()
                .OfType<Border>().Select(b => b.Background).OfType<ImageBrush>().First();
            foreach (var current in new[] { "voice", "unknown" })
            {
                key = current;
                requests.Clear();
                tab.RefreshMysteryFace();
                Assert.Contains("features/mysterybox.png", requests);
                Assert.DoesNotContain("features/mysterybox_drone.png", requests);
                Assert.Equal(2, Assert.IsType<Bitmap>(art.Source).Size.AspectRatio);
            }
        }
        finally
        {
            CoreEntitlement.DailyFreeKeyProvider = oldDaily;
            CoreMods.ActiveModIdProvider = oldId;
            CoreModArt.OverridePathProvider = oldArt;
            scratch.Delete(true);
        }
    });

    [Fact]
    public Task MysteryRepaintsUpdatedArtForSameModId() => WithShell((shell, tab, time) =>
    {
        var oldDaily = CoreEntitlement.DailyFreeKeyProvider;
        var oldId = CoreMods.ActiveModIdProvider;
        var oldArt = CoreModArt.OverridePathProvider;
        var scratch = Directory.CreateTempSubdirectory("ccp-mystery-update-");
        var first = Path.Combine(scratch.FullName, "first.png");
        var second = Path.Combine(scratch.FullName, "second.png");
        using (var bitmap = new WriteableBitmap(new PixelSize(12, 6), new Vector(96, 96))) bitmap.Save(first);
        using (var bitmap = new WriteableBitmap(new PixelSize(6, 12), new Vector(96, 96))) bitmap.Save(second);
        try
        {
            var selected = first;
            CoreEntitlement.DailyFreeKeyProvider = () => "dtrh";
            CoreMods.ActiveModIdProvider = () => "same-mod";
            CoreModArt.OverridePathProvider = name => name == "features/dtrh.png" ? selected : null;
            tab.ApplyDashboardDecoration(false, false);
            var art = tab.FindControl<Border>("MysteryRevealFace")!.GetLogicalDescendants()
                .OfType<Border>().Select(b => b.Background).OfType<ImageBrush>().First();
            Assert.Equal(2, Assert.IsType<Bitmap>(art.Source).Size.AspectRatio);
            selected = second;
            CoreMods.RaiseModChanged(null, new ConditioningControlPanel.Models.ModPackage(
                ConditioningControlPanel.Models.BuiltInMods.CCPDefault, null, isBuiltIn: true));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(.5, Assert.IsType<Bitmap>(art.Source).Size.AspectRatio);
        }
        finally
        {
            CoreEntitlement.DailyFreeKeyProvider = oldDaily;
            CoreMods.ActiveModIdProvider = oldId;
            CoreModArt.OverridePathProvider = oldArt;
            scratch.Delete(true);
        }
    });

    // WPF MainWindow.Presets.cs:1086, :1171-1208: reveal and click follow TodayKey.
    [Fact]
    public Task MysterySelectionIgnoresOtherEligibleGrants() => WithShell((shell, tab, time) =>
    {
        var oldDaily = CoreEntitlement.DailyFreeKeyProvider;
        var oldFree = CoreEntitlement.IsFreeTodayProvider;
        var oldPremium = CoreEntitlement.HasPremiumProvider;
        var oldArt = CoreModArt.OverridePathProvider;
        try
        {
            CoreEntitlement.DailyFreeKeyProvider = () => "dtrh";
            CoreEntitlement.IsFreeTodayProvider = key => key is "takeover" or "awareness" or "dtrh";
            CoreEntitlement.HasPremiumProvider = () => false;
            var artRequests = new ConcurrentQueue<string>(); // the shell's tabs warm art on pool threads through this provider
            CoreModArt.OverridePathProvider = path => { artRequests.Enqueue(path); return null; };
            tab.ApplyDashboardDecoration(false, false);
            Assert.Equal("Down the Rabbit Hole", tab.FindControl<TextBlock>("MysteryRevealName")!.Text);
            var badge = tab.FindControl<TierBadge>("MysteryRevealBadge")!;
            Assert.Equal(1, badge.Tier);
            Assert.True(badge.FreeToday);
            Assert.Contains("features/dtrh.png", artRequests);
            Assert.DoesNotContain("features/takeover.png", artRequests);
            var box = tab.FindControl<ConditioningControlPanel.Avalonia.Views.Features.FeatureCard>("CardMystery")!;
            // Declutter wave 2: a DtRH Drop day opens the launcher's Games door (Core PanelDoorLink),
            // where the game's card lives now; the panel stays on Home.
            var hook = ConditioningControlPanel.Services.UI.PanelDoorLink.OpenLauncherDoor;
            var opened = new List<string>();
            var before = shell.CurrentTab;
            try
            {
                ConditioningControlPanel.Services.UI.PanelDoorLink.OpenLauncherDoor = opened.Add;
                box.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(
                    ConditioningControlPanel.Avalonia.Views.Features.FeatureCard.ClickEvent, box));
                Dispatcher.UIThread.RunJobs();
            }
            finally { ConditioningControlPanel.Services.UI.PanelDoorLink.OpenLauncherDoor = hook; }
            Assert.Equal(new[] { "games" }, opened);
            Assert.Equal(before, shell.CurrentTab);
        }
        finally
        {
            CoreEntitlement.DailyFreeKeyProvider = oldDaily;
            CoreEntitlement.IsFreeTodayProvider = oldFree;
            CoreEntitlement.HasPremiumProvider = oldPremium;
            CoreModArt.OverridePathProvider = oldArt;
        }
    });

    // WPF MainWindow.UiUpdates.cs:134: ApplyModFeatureNames repaints the ? box, so a mod switch reloads its reveal art.
    [Fact]
    public Task ModSwitchRepaintsMysteryRevealArt() => WithShell((shell, tab, time) =>
    {
        var oldDaily = CoreEntitlement.DailyFreeKeyProvider;
        var oldMod = CoreMods.ActiveModIdProvider;
        var oldArt = CoreModArt.OverridePathProvider;
        try
        {
            CoreEntitlement.DailyFreeKeyProvider = () => "fyp";
            tab.ApplyDashboardDecoration(false, false);
            var brush = tab.FindControl<Border>("MysteryRevealFace")!.GetLogicalDescendants().OfType<Border>()
                .Select(b => b.Background).OfType<ImageBrush>().First();
            var before = brush.Source;
            Assert.NotNull(before);
            CoreModArt.OverridePathProvider = _ => null;
            CoreMods.ActiveModIdProvider = () => "mystery-tile-test-mod";
            CoreMods.RaiseModChanged(null, new ConditioningControlPanel.Models.ModPackage(new ConditioningControlPanel.Models.ModManifest(), null, false));
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(brush.Source);
            Assert.NotSame(before, brush.Source); // repainted for the new mod, not left on the old decode
        }
        finally
        {
            CoreEntitlement.DailyFreeKeyProvider = oldDaily;
            CoreMods.ActiveModIdProvider = oldMod;
            CoreModArt.OverridePathProvider = oldArt;
        }
    });

    [Fact]
    public Task ClosingAppInfoRestoresMinimizedShell() => WithShell((shell, tab, time) =>
    {
        tab.VelvetBtnAppInfo_Click(null, new global::Avalonia.Interactivity.RoutedEventArgs());
        var popup = Assert.IsType<ConditioningControlPanel.Avalonia.Views.Features.FeaturePopupWindow>(tab.AppInfoPopup);
        shell.WindowState = WindowState.Minimized;
        popup.Close();
        Assert.Equal(WindowState.Normal, shell.WindowState);
        Assert.Null(tab.AppInfoPopup);
    });

    [Fact]
    public Task StillLogoDriftsAndSheensOnlyWhileAllowed() => WithShell((shell, tab, time) =>
    {
        var logo = tab.FindControl<AnimatedLogoImage>("ImgLogo")!;
        using var stream = AssetLoader.Open(new Uri(AnimatedLogoImage.ArtworkUri));
        logo.SetArtwork(new Bitmap(stream));
        var face = tab.FindControl<Border>("LogoFaceLogo")!;
        var scale = (ScaleTransform)face.RenderTransform!;
        var sheen = tab.FindControl<Rectangle>("LogoSheen")!;
        tab.ApplyDashboardDecoration(true, true);
        time.Advance(TimeSpan.FromSeconds(20)); BeatLoop.StepAll();
        Assert.Equal(1.02, scale.ScaleX, 3);
        // Every random gap is an integer in [25,40]; sample both edges of each possible pass.
        bool swept = false;
        for (int i = 0; i < 84; i++)
        {
            time.Advance(TimeSpan.FromSeconds(.25)); BeatLoop.StepAll();
            swept |= sheen.Opacity > .1;
        }
        Assert.True(swept);
        tab.ApplyDashboardDecoration(false, false);
        Assert.Equal(1, scale.ScaleX); Assert.Equal(0, sheen.Opacity);
        Assert.DoesNotContain(BeatLoop.Running, l => l.Owner == face);
        tab.ApplyDashboardDecoration(true, true);
        shell.WindowState = WindowState.Minimized;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, scale.ScaleX); Assert.Equal(0, sheen.Opacity);
        Assert.DoesNotContain(BeatLoop.Running, l => l.Owner == face);
        shell.WindowState = WindowState.Normal;
        Dispatcher.UIThread.RunJobs();
        logo.SetArtwork(null);
        tab.ApplyDashboardDecoration(true, true);
        Assert.DoesNotContain(BeatLoop.Running, l => l.Owner == face);
    });

    [Fact]
    public Task BrowserUnavailableShowsFailureAndAnyCompletedNavigationShowsConnected() => WithShell((shell, tab, time) =>
    {
        var status = tab.FindControl<TextBlock>("TxtBrowserStatus")!;
        var host = tab.FindControl<WebHost>("BrowserWebHost")!;
        tab.SyncBrowserPrompt();
        Assert.Equal(Loc.Get(host.FailureStatusKey), status.Text);
        Assert.Equal(1, status.Opacity);
        Assert.DoesNotContain(BeatLoop.Running, l => l.Owner == status);
        status.Text = "Offline";
        var offline = status.Text;
        tab.SyncBrowserPrompt();
        Assert.Equal(offline, status.Text);
        status.Text = Loc.Get("label_loading");
        // WPF writes Connected for every completed navigation, failures included
        // (MainWindow.Browser.cs:139-144, BrowserService.cs:1450-1458); that is what stops the pulse.
        host.OnNavigationCompleted(new Uri("https://example.invalid/"), false);
        Assert.Equal(Loc.Get("label_connected_2"), status.Text);
        Assert.Equal(1, status.Opacity);
        Assert.DoesNotContain(BeatLoop.Running, l => l.Owner == status);
        Assert.Equal("label_missing_dll", WebHost.FailureKey(new DllNotFoundException()));
        Assert.Equal("label_com_error", WebHost.FailureKey(new System.Runtime.InteropServices.COMException()));
        Assert.Equal("label_not_installed", WebHost.FailureKey(new InvalidOperationException()));
        Assert.Equal("label_error_2", WebHost.FailureKey(new Exception()));
    });

    // WPF SettingsTabView.xaml:1228,1614,1929,1946 and HomeDepthTests: the lip, bezel, ledge and sheen.
    [Fact]
    public Task BrowserBezelInsetsTheScreenAndTheLedgeStaysOffIt() => WithShell((shell, tab, _) =>
    {
        T C<T>(string n) where T : Control => tab.FindControl<T>(n)!;
        var bezel = C<Border>("BrowserBezel");
        var body = C<Border>("BrowserFoldBody");
        var ledge = C<Border>("AccountLedgeUp");
        body.IsVisible = true;
        shell.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Assert.True(bezel.IsVisible);
        Rect R(Control c) => new(c.TranslatePoint(default, shell)!.Value, c.Bounds.Size);
        Rect b = R(bezel), s = R(body), l = R(ledge);
        Assert.True(b.Width > 100 && b.Height > 100, $"bezel {b}");
        Assert.InRange(s.Left - b.Left, 4, 6);
        Assert.InRange(b.Right - s.Right, 4, 6);
        Assert.InRange(s.Top - b.Top, 4, 6);
        Assert.InRange(b.Bottom - s.Bottom, 4, 6);
        var cell = (Panel)bezel.Parent!;
        Assert.True(cell.Children.IndexOf(bezel) < cell.Children.IndexOf(body), "the bezel paints under the screen");
        Assert.Equal(global::ConditioningControlPanel.Services.UI.DepthLaw.LedgeUpPx, ledge.Height);
        Assert.True(l.Top >= s.Bottom, $"ledge {l.Top} over the screen ending {s.Bottom}");
        // WPF :1193 Margin 0,0,0,10 (and the Tonight Board's 12, :1873): the ledge falls in the gap, not on the card.
        var frame = R(C<Border>("BrowserCardFrame"));
        Assert.True(l.Top >= frame.Bottom, $"ledge {l.Top} over the card ending {frame.Bottom}");
        Assert.Equal(new Thickness(0, 0, 0, 10), C<Border>("BrowserCardFrame").Margin);
        Assert.Equal(new Thickness(0, 0, 0, 12), C<Border>("DashBillboard").Margin);
        Assert.All(new Control[] { bezel, ledge, C<Border>("BrowserLip"), C<Border>("AccountStripSheen") },
            c => Assert.False(c.IsHitTestVisible, c.Name));
        body.IsVisible = false;   // a folded card keeps its header only
        Assert.False(bezel.IsVisible);
    });

    private static Task WithShell(Action<MainShellWindow, SettingsTabView, SteppedTime> check) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var old = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        CoreSettings.Current.MotionLevel = ConditioningControlPanel.Models.MotionLevel.Full;
        CoreSettings.Current.PerformanceMode = false;
        CoreSettings.Current.DailyGiftLastRevealDate = "";
        var time = new SteppedTime(); BeatLoop.Time = time;
        var shell = new MainShellWindow();
        try
        {
            shell.Show(); shell.Activate(); Dispatcher.UIThread.RunJobs();
            check(shell, shell.FindControl<SettingsTabView>("SettingsTab")!, time);
        }
        finally
        {
            shell.Close(); Dispatcher.UIThread.RunJobs();
            BeatLoop.Time = TimeProvider.System; CoreSettings.ServiceProvider = old;
        }
        return Task.CompletedTask;
    });
}
