using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Lane j7 (wave H, 2026-12-09): the WPF 7.4.5 assets nudge on this head. Three cards with an
/// arrow on the Library source bar, the Folders zone and the Start button; offered once per
/// profile after Start here (fresh) or at launch with an empty library (upgrade), never in
/// Lockdown or Strict Lock; Help replays it without spending anything. Same table and rules as
/// WPF Tests/ConditioningControlPanel.Tests/AssetsNudgeCardTests.cs. Proof stills of the three
/// cards over the panel go to C:/Projects/ccp-p9-proof/j7/ when C:/Projects exists.
/// </summary>
public sealed class AssetsNudgeTests
{
    private const string ProofDir = "C:/Projects/ccp-p9-proof/j7";

    [Theory]
    // shown, age, fresh, empty, lockdown, strict -> offered
    [InlineData(false, true, true, false, false, false, true)]    // fresh install, even on Both
    [InlineData(false, true, false, true, false, false, true)]    // upgrade, empty library
    [InlineData(false, true, false, false, false, false, false)]  // upgrade with assets: knows the way
    [InlineData(true, true, true, true, false, false, false)]     // once per profile
    [InlineData(false, false, true, true, false, false, false)]   // never before the age check
    [InlineData(false, true, true, true, true, false, false)]     // never in Lockdown
    [InlineData(false, true, true, true, false, true, false)]     // never in Strict Lock
    public void OfferedOnceOnlyWhereItHelps(bool shown, bool age, bool fresh, bool empty, bool lockdown, bool strict, bool expected)
        => Assert.Equal(expected, AssetsNudgePlan.ShouldOffer(shown, age, fresh, empty, lockdown, strict));

    [Theory]
    [InlineData(ConditioningControlPanel.Models.MotionLevel.Full, true, true)]
    [InlineData(ConditioningControlPanel.Models.MotionLevel.Reduced, true, false)]
    [InlineData(ConditioningControlPanel.Models.MotionLevel.Off, true, false)]
    [InlineData(ConditioningControlPanel.Models.MotionLevel.Full, false, false)]
    public void ArrowHoldsStillUnderReducedMotion(ConditioningControlPanel.Models.MotionLevel level, bool system, bool moves)
        => Assert.Equal(moves, AssetsNudgePlan.ArrowMoves(level, system));

    [Fact]
    public void ThreeCardsInWpfOrder()
    {
        Assert.Equal(new[] { "source", "add", "enable" }, AssetsNudgePlan.Steps.Select(s => s.Id).ToArray());
        Assert.Equal(new[] { "assets", "assets", "settings" }, AssetsNudgePlan.Steps.Select(s => s.Tab).ToArray());
    }

    [Fact]
    public void UpgradesAreOfferedAtLaunchAndTheCardNeverActivates()
    {
        var root = RepoRoot();
        var firstRun = File.ReadAllText(Path.Combine(root, "CCP.Avalonia", "Views", "Windows", "MainShellWindow.FirstRun.cs"));
        Assert.Contains("if (!fresh) OfferAssetsNudgeIfNeeded(freshInstall: false);", firstRun);
        var startHere = File.ReadAllText(Path.Combine(root, "CCP.Avalonia", "Views", "Windows", "MainShellWindow.StartHere.cs"));
        Assert.Contains("ShowStartHereCard(() => OfferAssetsNudgeIfNeeded(freshInstall: true))", startHere);
        var nudge = File.ReadAllText(Path.Combine(root, "CCP.Avalonia", "Views", "Windows", "MainShellWindow.AssetsNudge.cs"));
        // The passive path (WPF Dispatcher.BeginInvoke(PresentOrInbox)): since df6738e9ee the offer goes through
        // StartupLadder.PostOffer, which keeps the panic generation and still ends in PresentOrInbox.
        Assert.Contains("Platform.StartupLadder.PostOffer(", nudge);
        var ladder = File.ReadAllText(Path.Combine(root, "CCP.Avalonia", "Platform", "StartupLadder.cs"));
        Assert.Matches(@"void PostOffer\(InboxItem item[^)]*\)\s*\{[^}]*if \(generation == PresentationGeneration\) PresentOrInbox\(item\);", ladder);
        Assert.DoesNotContain("ShowDialog", nudge);
        var axaml = File.ReadAllText(Path.Combine(root, "CCP.Avalonia", "Views", "Windows", "AssetsNudgeCard.axaml"));
        Assert.Contains("ShowActivated=\"False\"", axaml);
    }

    [Fact]
    public Task FreshInstallWalksTheThreeCardsWithArrowsOnTheRealControls() => Shell(shell =>
    {
        CoreSettings.Current.AssetsNudgeShown = false;
        shell.OfferAssetsNudgeIfNeeded(freshInstall: true);
        Dispatcher.UIThread.RunJobs();
        var card = shell.AssetsNudgeCardOpen;
        Assert.NotNull(card);
        Assert.True(card!.IsVisible);
        Assert.Same(shell, card.Owner);
        Assert.True(CoreSettings.Current.AssetsNudgeShown);   // spent when the cards open

        var assets = shell.Named<ConditioningControlPanel.Avalonia.Views.Tabs.AssetsTabView>("AssetsTab")!;
        var targets = new Control[]
        {
            assets.FindControl<Control>("RemoteSourceChips")!,
            assets.FindControl<Control>("ZoneFolders")!,
            shell.Named<Button>("BtnStart")!,
        };
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(i, card.Index);
            Assert.Equal(AssetsNudgePlan.Steps[i].Tab, shell.CurrentTab);
            Assert.Equal(Loc.Get(AssetsNudgePlan.Steps[i].TitleKey), card.FindControl<TextBlock>("TxtTitle")!.Text);
            var arrow = card.VisibleArrow;
            Assert.NotNull(arrow);

            // The arrow's tip sits over the target, and the card never covers the control it points at.
            var scale = shell.RenderScaling;
            var t = targets[i];
            var tl = t.PointToScreen(new Point(0, 0));
            var br = t.PointToScreen(new Point(t.Bounds.Width, t.Bounds.Height));
            var tip = card.Position.X + (arrow!.Bounds.X + arrow.Bounds.Width / 2) * scale;
            Assert.InRange(tip, tl.X, br.X);
            var cardTop = card.Position.Y;
            var cardBottom = card.Position.Y + card.Bounds.Height * scale;
            Assert.True(cardBottom <= tl.Y + 1 || cardTop >= br.Y - 1,
                $"card {i} ({cardTop}..{cardBottom}) overlaps its target ({tl.Y}..{br.Y})");
            // The arrow points at its target from whichever side the card found room on; Start sits at the foot.
            Assert.Equal(cardTop >= br.Y - 1 ? "ArrowUp" : "ArrowDown", arrow.Name);
            if (i == 2) Assert.Equal("ArrowDown", arrow.Name);

            SaveComposite(shell, card, $"AssetsNudge-{i + 1}-{AssetsNudgePlan.Steps[i].Id}.png");
            card.FindControl<Button>("BtnNext")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Dispatcher.UIThread.RunJobs();
        Assert.False(card.IsVisible);   // the last Next ("Got it") closes it
        Assert.Null(shell.AssetsNudgeCardOpen);

        // Spent: a second offer opens nothing.
        shell.OfferAssetsNudgeIfNeeded(freshInstall: true);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(shell.AssetsNudgeCardOpen);
    });

    [Fact]
    public Task StartHereClosingOffersTheNudge() => Shell(shell =>
    {
        var oldTime = ConditioningControlPanel.Avalonia.Platform.StartupLadder.Time;
        var clock = new ConditioningControlPanel.Avalonia.Platform.StartupLadder.TestClock();
        ConditioningControlPanel.Avalonia.Platform.StartupLadder.Time = clock;
        try
        {
            CoreSettings.Current.StartHereShown = false;
            CoreSettings.Current.AssetsNudgeShown = false;
            shell.OfferStartHereIfNeeded();
            Dispatcher.UIThread.RunJobs();
            var startHere = shell.OwnedWindows.OfType<StartHereCard>().Single();
            Assert.Null(shell.AssetsNudgeCardOpen);   // never on top of Start here
            startHere.Close();
            Dispatcher.UIThread.RunJobs();
            // The passive path spaces two cards by its settle time (WPF StartupPresenter pacing).
            clock.Advance(ConditioningControlPanel.Services.Startup.StartupQueueCore.PassiveSettle);
            ConditioningControlPanel.Avalonia.Platform.StartupLadder.PumpHeld();
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(shell.AssetsNudgeCardOpen);
            Assert.True(CoreSettings.Current.AssetsNudgeShown);
            shell.AssetsNudgeCardOpen!.Close();
        }
        finally { ConditioningControlPanel.Avalonia.Platform.StartupLadder.Time = oldTime; }
    });

    /// <summary>Owner 2026-12-11 (desk747w obs-no-videos-guide-over-room.png): an empty library offers the nudge at
    /// launch, and with the dressing room down it walked the panel to Library > Assets behind the room and floated its
    /// first card over the room. It now waits: nothing opens, nothing is spent and the panel stays where it was while
    /// the room is down; the room's close starts it. A panic close files it as an Inbox row instead.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task TheNudgeWaitsForTheDressingRoomToClose(bool panic) => Shell(shell =>
    {
        var oldPanel = DressingRoomHost.PanelDoor;
        var oldUrl = DressingRoomHost.PageUrl;
        var oldPage = ConditioningControlPanel.Avalonia.Views.Controls.CounterSheetView.PageFactory;
        try
        {
            DressingRoomHost.PanelDoor = () => shell;
            DressingRoomHost.PageUrl = () => new Uri("http://127.0.0.1/dressing/room/index.html");
            ConditioningControlPanel.Avalonia.Views.Controls.CounterSheetView.PageFactory = _ => new Border();   // no web engine
            shell.ShowTab("settings");
            Dispatcher.UIThread.RunJobs();
            Assert.True(DressingRoomHost.Open());
            Dispatcher.UIThread.RunJobs();
            SaveFrame(shell, $"room-open-before-offer{(panic ? "-panic" : "")}.png", ZpopDir);

            CoreSettings.Current.AssetsNudgeShown = false;
            shell.OfferAssetsNudgeIfNeeded(freshInstall: true);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(shell.AssetsNudgeCardOpen);                 // no card over the room
            Assert.Equal("settings", shell.CurrentTab);             // the panel was not walked to Assets behind it
            Assert.False(CoreSettings.Current.AssetsNudgeShown);    // nothing spent
            Assert.NotNull(shell.AssetsNudgeWaitingOnRoom);
            Assert.True(DressingRoomHost.IsOpen);
            SaveFrame(shell, $"room-open-offer-waits{(panic ? "-panic" : "")}.png", ZpopDir);

            if (panic) DressingRoomHost.CloseForPanic();
            else DressingRoomHost.CloseFor(DressingRoomHost.CloseBack);
            Dispatcher.UIThread.RunJobs();
            var clock = (ConditioningControlPanel.Avalonia.Platform.StartupLadder.TestClock)ConditioningControlPanel.Avalonia.Platform.StartupLadder.Time;
            clock.Advance(ConditioningControlPanel.Services.Startup.StartupQueueCore.PassiveSettle);
            ConditioningControlPanel.Avalonia.Platform.StartupLadder.PumpHeld();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(shell.AssetsNudgeWaitingOnRoom);

            if (panic)
            {
                Assert.Null(shell.AssetsNudgeCardOpen);   // nothing pops after a panic
                Assert.False(CoreSettings.Current.AssetsNudgeShown);
                Assert.True(ConditioningControlPanel.Avalonia.Platform.StartupLadder.Inbox.Contains("intro:assetsnudge"));
                return;
            }
            var card = shell.AssetsNudgeCardOpen;
            Assert.NotNull(card);                      // the room closed: the cards start
            Assert.True(CoreSettings.Current.AssetsNudgeShown);
            Assert.Equal(AssetsNudgePlan.Steps[0].Tab, shell.CurrentTab);
            SaveComposite(shell, card!, "room-closed-nudge-starts.png", ZpopDir);
            card!.Close();
        }
        finally
        {
            DressingRoomHost.CloseForPanic();
            DressingRoomHost.PanelDoor = oldPanel;
            DressingRoomHost.PageUrl = oldUrl;
            ConditioningControlPanel.Avalonia.Views.Controls.CounterSheetView.PageFactory = oldPage;
        }
    });

    private const string ZpopDir = "C:/Projects/ccp-p9-proof/zpop";

    // desk747x: on a calm launch the cards open with the panel, before anyone reaches the hanger. Opening the room
    // then puts the cards aside, and they come back once the room closes.
    [Fact]
    public Task TheCardsStepAsideWhenTheRoomOpensOverThem() => Shell(shell =>
    {
        var oldPanel = DressingRoomHost.PanelDoor;
        var oldUrl = DressingRoomHost.PageUrl;
        var oldPage = ConditioningControlPanel.Avalonia.Views.Controls.CounterSheetView.PageFactory;
        try
        {
            DressingRoomHost.PanelDoor = () => shell;
            DressingRoomHost.PageUrl = () => new Uri("http://127.0.0.1/dressing/room/index.html");
            ConditioningControlPanel.Avalonia.Views.Controls.CounterSheetView.PageFactory = _ => new Border();
            shell.ShowAssetsNudge();
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(shell.AssetsNudgeCardOpen);

            Assert.True(DressingRoomHost.Open());
            Dispatcher.UIThread.RunJobs();
            Assert.Null(shell.AssetsNudgeCardOpen);              // no card over the room
            Assert.NotNull(shell.AssetsNudgeWaitingOnRoom);

            DressingRoomHost.CloseFor(DressingRoomHost.CloseBack);
            Dispatcher.UIThread.RunJobs();
            var clock = (ConditioningControlPanel.Avalonia.Platform.StartupLadder.TestClock)ConditioningControlPanel.Avalonia.Platform.StartupLadder.Time;
            clock.Advance(ConditioningControlPanel.Services.Startup.StartupQueueCore.PassiveSettle);
            ConditioningControlPanel.Avalonia.Platform.StartupLadder.PumpHeld();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(shell.AssetsNudgeWaitingOnRoom);
            Assert.NotNull(shell.AssetsNudgeCardOpen);           // back once the room closed
            shell.AssetsNudgeCardOpen!.Close();
        }
        finally
        {
            DressingRoomHost.CloseForPanic();
            DressingRoomHost.PanelDoor = oldPanel;
            DressingRoomHost.PageUrl = oldUrl;
            ConditioningControlPanel.Avalonia.Views.Controls.CounterSheetView.PageFactory = oldPage;
        }
    });

    [Fact]
    public Task TheCardLeavesWithItsPage() => Shell(shell =>
    {
        shell.ShowAssetsNudge();
        Dispatcher.UIThread.RunJobs();
        var card = shell.AssetsNudgeCardOpen!;
        foreach (var own in new[] { "assets", "folders" })   // its own page, and the Folders pill of that page
        {
            shell.ShowTab(own);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(card, shell.AssetsNudgeCardOpen);
        }
        shell.ShowTab("quests");
        Dispatcher.UIThread.RunJobs();
        Assert.False(card.IsVisible);
        Assert.Null(shell.AssetsNudgeCardOpen);
        Assert.Equal("quests", shell.CurrentTab);
        var inbox = ConditioningControlPanel.Avalonia.Platform.StartupLadder.Inbox;
        Assert.False(inbox.Contains("intro:assetsnudge"));   // a replay leaves nothing behind

        CoreSettings.Current.AssetsNudgeShown = false;       // the one offer, left at once: it waits in the Inbox
        shell.OfferAssetsNudgeIfNeeded(freshInstall: true);
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(shell.AssetsNudgeCardOpen);
        shell.ShowTab("quests");
        Dispatcher.UIThread.RunJobs();
        Assert.Null(shell.AssetsNudgeCardOpen);
        Assert.True(inbox.Contains("intro:assetsnudge"));

        inbox.Remove("intro:assetsnudge");
        shell.ShowAssetsNudge(offered: true);          // the last card sits on Home, leaves with Home and is done
        Dispatcher.UIThread.RunJobs();
        card = shell.AssetsNudgeCardOpen!;
        for (int i = 0; i < 2; i++)
        {
            card.FindControl<Button>("BtnNext")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }
        Assert.Equal((2, "settings"), (card.Index, shell.CurrentTab));
        Assert.Same(card, shell.AssetsNudgeCardOpen);
        shell.ShowTab("assets");
        Dispatcher.UIThread.RunJobs();
        Assert.Null(shell.AssetsNudgeCardOpen);
        Assert.False(inbox.Contains("intro:assetsnudge"));
    });

    [Fact]
    public Task HelpReplaysItWithoutSpendingTheOffer() => Shell(shell =>
    {
        CoreSettings.Current.AssetsNudgeShown = false;
        shell.SetTutorialOverlay(true);
        Dispatcher.UIThread.RunJobs();
        var row = shell.Named<Button>("BtnHelpAssetsNudge")!;
        Assert.True(row.IsEffectivelyVisible);
        Assert.Equal(Loc.Get("help_assetsnudge"), row.Content);
        SaveFrame(shell, "Help-GettingPicturesIn.png");
        row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.False(shell.Named<Control>("MainTutorialOverlay")!.IsVisible);
        Assert.NotNull(shell.AssetsNudgeCardOpen);
        Assert.False(CoreSettings.Current.AssetsNudgeShown);   // a replay counts nothing
        shell.AssetsNudgeCardOpen!.Close();
    });

    [Fact]
    public Task StrictLockNeverSeesIt() => Shell(shell =>
    {
        CoreSettings.Current.AssetsNudgeShown = false;
        CoreSettings.Current.StrictLockEnabled = true;
        shell.OfferAssetsNudgeIfNeeded(freshInstall: true);
        shell.ShowAssetsNudge();
        Dispatcher.UIThread.RunJobs();
        Assert.Null(shell.AssetsNudgeCardOpen);
        Assert.False(CoreSettings.Current.AssetsNudgeShown);
    });

    private static void SaveFrame(Window w, string name, string dir = ProofDir)
    {
        if (!Directory.Exists("C:/Projects")) return;
        Directory.CreateDirectory(dir);
        using var frame = w.CaptureRenderedFrame();
        frame?.Save(Path.Combine(dir, name));
    }

    /// <summary>The panel's frame with the card's frame drawn where the card sits on screen.</summary>
    private static void SaveComposite(Window shell, Window card, string name, string dir = ProofDir)
    {
        if (!Directory.Exists("C:/Projects")) return;
        Directory.CreateDirectory(dir);
        using var back = shell.CaptureRenderedFrame();
        if (back == null || card.Content is not Control root) return;
        // The card's own pixels with their alpha (a headless frame of a transparent window paints
        // its clear colour white, which a real desktop never shows).
        using var front = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(root.Bounds.Width), (int)Math.Ceiling(root.Bounds.Height)));
        front.Render(root);
        var origin = shell.PointToScreen(new Point(0, 0));
        var dx = card.Position.X - origin.X + root.Bounds.X;
        var dy = card.Position.Y - origin.Y + root.Bounds.Y;
        using var rtb = new RenderTargetBitmap(back.PixelSize);
        using (var ctx = rtb.CreateDrawingContext())
        {
            ctx.DrawImage(back, new Rect(0, 0, back.PixelSize.Width, back.PixelSize.Height));
            ctx.DrawImage(front, new Rect(dx, dy, front.PixelSize.Width, front.PixelSize.Height));
        }
        rtb.Save(Path.Combine(dir, name));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "CCP.Avalonia"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static Task Shell(Action<MainShellWindow> body) => Run(() =>
    {
        var oldSettings = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        CoreSettings.Current.Welcomed = true;
        CoreSettings.Current.HasAcceptedAgeVerification = true;
        CoreSettings.Current.FirstRunAssetsPromptShown = true;
        CoreSettings.Current.WhatMovedCardShown = 1;
        CoreSettings.Current.StartHereShown = true;
        CoreSettings.Current.AssetsNudgeShown = true;
        CoreSettings.Current.StrictLockEnabled = false;
        MainShellWindow? shell = null;
        try
        {
            shell = new MainShellWindow { Width = 1400, Height = 900 };
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            foreach (var w in shell.OwnedWindows.OfType<ConditioningControlPanel.Services.Startup.IPassiveStartupSurface>().Cast<Window>().ToList()) w.Close();
            ConditioningControlPanel.Avalonia.Platform.StartupLadder.ResetForTests();
            body(shell);
        }
        finally
        {
            shell?.Close();
            Dispatcher.UIThread.RunJobs();
            ConditioningControlPanel.Avalonia.Platform.StartupLadder.ResetForTests();
            CoreSettings.ServiceProvider = oldSettings;
        }
    });

    private static Task Run(Action body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
        {
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        }
        LocalizationManager.Instance.SetLanguage("en");
        body();
        return Task.CompletedTask;
    });
}
