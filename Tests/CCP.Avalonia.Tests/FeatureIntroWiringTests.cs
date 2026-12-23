using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Skia;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>win-feature-intro: the shell's real doors open the one-shot cards (WPF
/// MainWindow.TabNavigation.cs MaybeShowFeatureIntro / OnDashboardTabVisibilityChanged), and a
/// startup modal or update dialog holds them unspent (WPF FeatureIntroPopup.xaml.cs:211).</summary>
public sealed class FeatureIntroWiringTests
{
    private static readonly FieldInfo UpdateOffered =
        typeof(AppUpdater).GetField("_offering", BindingFlags.Static | BindingFlags.NonPublic)!;

    private static readonly FieldInfo UpdaterBusy =
        typeof(AppUpdater).GetField("_busy", BindingFlags.Static | BindingFlags.NonPublic)!;

    private static Task Run(Action<List<Window>, MainShellWindow> body, params string[] unseen) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        StartupLadder.ResetForTests();
        FeatureIntroPopup.ResetForTests();
        var seen = CoreSettings.Current.SeenFeatureIntros;
        var was = seen.ToList();
        // Every card spent except the ones under test, so the Dashboard's launch cards stay out of the way.
        foreach (var k in FeatureIntros.All.Keys) if (!seen.Contains(k)) seen.Add(k);
        foreach (var k in unseen) seen.Remove(k);
        var opened = new List<Window>();
        using var hook = Window.WindowOpenedEvent.AddClassHandler<Window>((w, _) => opened.Add(w));
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            body(opened, shell);
        }
        finally
        {
            foreach (var w in opened.Where(w => w != shell).ToArray()) w.Close();
            shell.Close();
            MainShellWindow.IsStartupDialogShowing = false;
            UpdateOffered.SetValue(null, false);
            UpdaterBusy.SetValue(null, false);
            seen.Clear();
            seen.AddRange(was);
            CoreSettings.Save();
            StartupLadder.ResetForTests();
            FeatureIntroPopup.ResetForTests();
            Dispatcher.UIThread.RunJobs();
        }
        return Task.CompletedTask;
    });

    // Lockdown is a page inside Play's zones with no pill (NavSections hidden): the Play wall card's
    // ShowTab is its way in since the rail entries left (cd426fe36).
    private static void ClickLockdown(MainShellWindow shell) => ClickNav(shell, null, () => shell.ShowTab("lockdown"));

    /// <summary>A strip pill: open its section first, then click the pill the user sees.</summary>
    private static void ClickPill(MainShellWindow shell, string section, string pill)
    {
        shell.OpenNavSection(section);
        Dispatcher.UIThread.RunJobs();
        ClickNav(shell, null, () => shell.PageStrip!.PillFor(pill)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
    }

    private static void ClickNav(MainShellWindow shell, string? button, Action? go = null)
    {
        // Each click is a fresh offer: forget the ladder's one-passive-at-a-time settle and the
        // card's pacing, so only the gate under test can refuse it.
        StartupLadder.ResetForTests();
        FeatureIntroPopup.ResetForTests();
        if (go != null) go();
        else shell.Named<Button>(button!)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static string? CardTitle(List<Window> opened) =>
        opened.OfType<FeatureIntroPopup>().SingleOrDefault()?.FindControl<TextBlock>("TxtTitle")?.Text;

    [Fact]
    public Task LockdownDoorOpensItsCardOnceAndSpendsIt() => Run((opened, shell) =>
    {
        Assert.Empty(opened.OfType<FeatureIntroPopup>());
        ClickLockdown(shell);
        Assert.Equal(FeatureIntros.All["lockdown"].Title, CardTitle(opened));
        Assert.Contains("lockdown", CoreSettings.Current.SeenFeatureIntros);

        ClickLockdown(shell);   // past the pacing: the seen flag alone refuses
        Assert.Single(opened.OfType<FeatureIntroPopup>());
    }, "lockdown");

    [Fact]
    public Task StartupModalAndUpdateDialogHoldTheCardUnspent() => Run((opened, shell) =>
    {
        MainShellWindow.IsStartupDialogShowing = true;
        ClickLockdown(shell);
        Assert.Empty(opened.OfType<FeatureIntroPopup>());
        Assert.DoesNotContain("lockdown", CoreSettings.Current.SeenFeatureIntros);
        Assert.True(StartupLadder.Inbox.Contains("intro:lockdown")); // ModalUp parks it for later

        MainShellWindow.IsStartupDialogShowing = false;
        UpdateOffered.SetValue(null, true);
        ClickLockdown(shell);
        Assert.Empty(opened.OfType<FeatureIntroPopup>());
        Assert.DoesNotContain("lockdown", CoreSettings.Current.SeenFeatureIntros);

        UpdateOffered.SetValue(null, false);
        ClickLockdown(shell);
        Assert.Equal(FeatureIntros.All["lockdown"].Title, CardTitle(opened));
    }, "lockdown");

    [Fact]
    public Task LaunchingOnTheDashboardOpensNeitherTheFreeFeatureNorTheOneAccountCard() => Run((opened, shell) =>
    {
        // Owner survey 2026-12-11 (a deliberate difference from WPF, which queues both here): the shell lands on the
        // Dashboard and no "Today's Free Feature" card and no "One Account" (web app + one shared account) card opens,
        // and neither is filed as an Inbox row in its place.
        void AssertNone()
        {
            Assert.Empty(opened.OfType<FeatureIntroPopup>());
            Assert.DoesNotContain("daily-free", CoreSettings.Current.SeenFeatureIntros);
            Assert.DoesNotContain("one-account", CoreSettings.Current.SeenFeatureIntros);
            Assert.False(StartupLadder.Inbox.Contains("intro:daily-free"));
            Assert.False(StartupLadder.Inbox.Contains("intro:one-account"));
        }
        AssertNone();
        if (System.IO.Directory.Exists("C:/Projects"))
        {
            System.IO.Directory.CreateDirectory("C:/Projects/ccp-p9-proof/zpop");
            using var frame = shell.CaptureRenderedFrame();
            frame?.Save("C:/Projects/ccp-p9-proof/zpop/dashboard-launch-no-free-feature-no-one-account.png");
        }
        // Walking back onto the Dashboard does not bring the free-feature card either.
        ClickNav(shell, null, () => shell.ShowTab("studio"));
        ClickNav(shell, null, () => shell.ShowTab("settings"));
        Assert.Equal("settings", shell.CurrentTab);
        shell.OnDashboardTabVisibilityChanged(true);
        Dispatcher.UIThread.RunJobs();
        AssertNone();
        // The daily free feature keeps its Dashboard box.
        var box = shell.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == "MysteryFlipHost");
        Assert.NotNull(box);
        Assert.True(box!.IsEffectivelyVisible);
    }, "daily-free", "one-account");

    [Fact]
    public Task StudioDoorOpensStudioRackAndRemoteControlOpensNothing() => Run((opened, shell) =>
    {
        // WPF MainWindow.TabNavigation.cs:505: the rack card rides case "studio"; case
        // "remotecontrol" (a Social pill) calls nothing.
        ClickPill(shell, "social", "remotecontrol");
        Assert.Empty(opened.OfType<FeatureIntroPopup>());
        Assert.DoesNotContain("studio-rack", CoreSettings.Current.SeenFeatureIntros);

        ClickPill(shell, "studio", "studio");
        Assert.Equal(FeatureIntros.All["studio-rack"].Title, CardTitle(opened));
        Assert.Contains("studio-rack", CoreSettings.Current.SeenFeatureIntros);
    }, "studio-rack");

    [Fact]
    public Task StudioRackCardNeverOpensOverEmisHint() => Run((opened, shell) =>
    {
        ClickNav(shell, null, () => shell.BeginDiscovery(0));   // "Show me": Studio > Bubbles, "Click a bubble" on it
        Assert.Equal("studio", shell.CurrentTab);
        Assert.Empty(opened.OfType<FeatureIntroPopup>());
        Assert.DoesNotContain("studio-rack", CoreSettings.Current.SeenFeatureIntros);
        Assert.False(StartupLadder.Inbox.Contains("intro:studio-rack"));

        Assert.True(shell.HoldsIntroForEmi("studio-rack"));
        Assert.False(shell.HoldsIntroForEmi("remotemedia"));   // the Scrolller card is never held

        shell.ShowTab("settings");
        ClickPill(shell, "studio", "studio");   // the next ordinary visit brings it
        Assert.Equal(FeatureIntros.All["studio-rack"].Title, CardTitle(opened));
    }, "studio-rack");

    [Fact]
    public Task AWaitingStudioRackCardStaysAwayFromEmisHint() => Run((opened, shell) =>
    {
        StartupLadder.ResetForTests();
        FeatureIntroPopup.ResetForTests();
        var other = new FeatureIntroPopup(FeatureIntros.All["lockdown"]);   // a passive card up: the next one waits
        other.Show(shell);
        shell.ShowTab("studio");
        Dispatcher.UIThread.RunJobs();
        Assert.Single(opened.OfType<FeatureIntroPopup>());
        shell.ShowTab("settings");
        shell.BeginDiscovery(0);
        Dispatcher.UIThread.RunJobs();
        other.Close();
        ((StartupLadder.TestClock)StartupLadder.Time).Advance(TimeSpan.FromMinutes(1));
        StartupLadder.PumpHeld();
        Dispatcher.UIThread.RunJobs();
        Assert.Single(opened.OfType<FeatureIntroPopup>());
        Assert.DoesNotContain("studio-rack", CoreSettings.Current.SeenFeatureIntros);

        shell.ShowTab("settings");
        ClickPill(shell, "studio", "studio");
        Assert.Contains("studio-rack", CoreSettings.Current.SeenFeatureIntros);
    }, "studio-rack");

    [Fact]
    public Task ManualUpdateCheckWaitingOnTheNetworkDoesNotHoldTheCard() => Run((opened, shell) =>
    {
        // WPF App.xaml.cs:5492-5507: _isCheckingForUpdates is separate; IsUpdateDialogActive rises
        // only once a newer version is found, so a pending check neither refuses nor parks the card.
        UpdaterBusy.SetValue(null, true);
        ClickLockdown(shell);
        Assert.Equal(FeatureIntros.All["lockdown"].Title, CardTitle(opened));
        Assert.False(StartupLadder.Inbox.Contains("intro:lockdown"));
    }, "lockdown");

    [Fact]
    public Task ManuallyOpenedWhatsNewDoesNotHoldTheCard() => Run((opened, shell) =>
    {
        // WPF UpdatesSettingsSection.xaml.cs:74 opens What's New with a plain ShowDialog; only the
        // startup RunModal sets IsStartupDialogShowing, so a manual open never parks a card.
        var news = new ConditioningControlPanel.Avalonia.Views.Dialogs.WhatsNewDialog("Update", "Notes");
        news.Show(shell);
        Assert.False(MainShellWindow.IsStartupDialogShowing);
        ClickLockdown(shell);
        Assert.Equal(FeatureIntros.All["lockdown"].Title, CardTitle(opened));
    }, "lockdown");

    [Fact]
    public Task LongLockdownCardKeepsItsDismissButtonReachable() => Run((opened, shell) =>
    {
        ClickLockdown(shell);
        var popup = opened.OfType<FeatureIntroPopup>().Single();
        var scroll = popup.FindControl<ScrollViewer>("CardScroll");
        Assert.NotNull(scroll);
        // The WPF card scrolls its five long bullets instead of clipping its only exit action.
        popup.SizeToContent = SizeToContent.Manual;
        popup.Height = 400; // a constrained work area still leaves every action reachable
        Dispatcher.UIThread.RunJobs();
        popup.UpdateLayout();
        Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
        scroll.ScrollToEnd();
        popup.UpdateLayout();
        Assert.True(scroll.Offset.Y > 0);
        var dismiss = popup.FindControl<Button>("BtnDismiss")!;
        var at = dismiss.TranslatePoint(new Point(0, 0), scroll)!.Value;
        Assert.InRange(at.Y, 0, scroll.Bounds.Height - dismiss.Bounds.Height);
    }, "lockdown");

    [Fact]
    public Task BulletBodyTypographyMatchesWpfSpec() => Run((opened, shell) =>
    {
        // WPF ConditioningControlPanel/Windows/FeatureIntroPopup.xaml.cs:320-327 sets
        // FontSize = 15 and LineHeight = 23 on each bullet body TextBlock.
        ClickLockdown(shell);
        var popup = opened.OfType<FeatureIntroPopup>().Single();
        var host = popup.FindControl<StackPanel>("BulletsHost");
        Assert.NotNull(host);
        var expected = FeatureIntros.All["lockdown"].Bullets;
        var bodies = host.Children
            .OfType<Grid>()
            .Select(row => row.Children.OfType<TextBlock>().Single(tb => Grid.GetColumn(tb) == 1))
            .ToList();
        Assert.Equal(expected.Length, bodies.Count);
        Assert.All(bodies, body =>
        {
            Assert.Equal(15, body.FontSize);
            Assert.Equal(23, body.LineHeight);
        });
    }, "lockdown");

    [Fact]
    public Task OneAccountCtaUsesOpenPlayWebAppFallbackAndRespectsPanic() => Run((opened, shell) =>
    {
        var seen = CoreSettings.Current.SeenFeatureIntros;
        var previousOpen = MainShellWindow.OpenWebAppLink;
        var links = new List<string>();
        var browserTakesIt = false;
        MainShellWindow.OpenWebAppLink = (_, url) =>
        {
            links.Add(url);
            return Task.FromResult(browserTakesIt);
        };
        try
        {
            // The card no longer opens at launch (owner 2026-12-11); its CTA is still pinned when it is shown.
            // No browser -> link-copied fallback dialog, then retire banner.
            seen.Remove(MainShellWindow.WebBannerSeenKey);
            Assert.Empty(opened.OfType<FeatureIntroPopup>());
            FeatureIntroPopup.ShowIfFirstTime("one-account", shell, null);
            Dispatcher.UIThread.RunJobs();
            var popup = Assert.Single(opened.OfType<FeatureIntroPopup>());
            Assert.Equal(FeatureIntros.All["one-account"].Title, popup.FindControl<TextBlock>("TxtTitle")?.Text);
            if (System.IO.Directory.Exists("C:/Projects"))
            {
                System.IO.Directory.CreateDirectory("C:/Projects/ccp-p9-proof/zpop");
                using var frame = popup.CaptureRenderedFrame();
                frame?.Save("C:/Projects/ccp-p9-proof/zpop/removed-from-launch-one-account-card.png");
            }
            popup.FindControl<Button>("BtnAction")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Empty(shell.OwnedWindows.OfType<FeatureIntroPopup>());
            Assert.Equal(new[] { "https://app.cclabs.app" }, links);
            var prompt = Assert.Single(shell.OwnedWindows.OfType<ConditioningControlPanel.Avalonia.Views.Dialogs.MessageDialog>());
            Assert.Contains("https://app.cclabs.app", prompt.FindControl<TextBlock>("TxtMessage")!.Text);
            Assert.DoesNotContain(MainShellWindow.WebBannerSeenKey, seen);
            prompt.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(MainShellWindow.WebBannerSeenKey, seen);

            // Browser takes the link: no fallback dialog, banner beat retires immediately.
            seen.Remove("one-account");
            seen.Remove(MainShellWindow.WebBannerSeenKey);
            FeatureIntroPopup.ResetForTests();
            browserTakesIt = true;
            FeatureIntroPopup.ShowIfFirstTime("one-account", shell, null);
            Dispatcher.UIThread.RunJobs();
            var second = Assert.Single(shell.OwnedWindows.OfType<FeatureIntroPopup>());
            second.FindControl<Button>("BtnAction")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(2, links.Count);
            Assert.Empty(shell.OwnedWindows.OfType<ConditioningControlPanel.Avalonia.Views.Dialogs.MessageDialog>());
            Assert.Contains(MainShellWindow.WebBannerSeenKey, seen);

            // Panic before the queued CTA runs cancels it without opening a link or retiring the beat.
            seen.Remove("one-account");
            seen.Remove(MainShellWindow.WebBannerSeenKey);
            FeatureIntroPopup.ResetForTests();
            StartupLadder.ResetForTests();
            browserTakesIt = false;
            FeatureIntroPopup.ShowIfFirstTime("one-account", shell, null);
            Dispatcher.UIThread.RunJobs();
            var third = Assert.Single(shell.OwnedWindows.OfType<FeatureIntroPopup>());
            third.FindControl<Button>("BtnAction")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PanicSurfaces.All.Single(s => s.Id == "upgrade-intro").Stop(shell);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(2, links.Count);
            Assert.Empty(shell.OwnedWindows.OfType<ConditioningControlPanel.Avalonia.Views.Dialogs.MessageDialog>());
            Assert.DoesNotContain(MainShellWindow.WebBannerSeenKey, seen);
        }
        finally
        {
            MainShellWindow.OpenWebAppLink = previousOpen;
        }
    }, "one-account");
}
