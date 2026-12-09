using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Launcher;
using ConditioningControlPanel.Services.UI;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The launcher's doors (declutter wave 2, twin of WPF feat/declutter-doors): the right side
/// opens on GAMES and TOOLS and no tiles; a door opens its page; Back returns.</summary>
public sealed class LauncherDoorsTests
{
    private static void Run(Action<MainShellWindow> body, MotionLevel motion = MotionLevel.Off)
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var service = new SettingsService();
            CoreSettings.ServiceProvider = () => service;
            CoreSettings.Current.Welcomed = true;
            CoreSettings.Current.HasAcceptedAgeVerification = true;
            CoreSettings.Current.MotionLevel = motion;
            CoreSettings.Current.LauncherLastPlayedId = "";
            CoreSettings.Current.LauncherSeenNewIds = new List<string>();
            var (oldIn, oldLab) = (CoreAccount.IsLoggedInProvider, CoreEntitlement.HasLabProvider);
            CoreAccount.IsLoggedInProvider = () => true;
            CoreEntitlement.HasLabProvider = () => true;
            var shell = new MainShellWindow();
            try
            {
                shell.Show();
                Dispatcher.UIThread.RunJobs();
                body(shell);
            }
            finally
            {
                LauncherWindow.Instance?.Close();
                LauncherWindow.Boot = BootDecision.PanelFirst;
                ConditioningControlPanel.Avalonia.Platform.StartupLadder.ResetForTests();
                LockdownService.Current = null;
                (CoreAccount.IsLoggedInProvider, CoreEntitlement.HasLabProvider) = (oldIn, oldLab);
                shell.Close();
                CoreSettings.ServiceProvider = null;
            }
        });
    }

    private static LauncherWindow OpenLauncher(MainShellWindow shell)
    {
        Assert.True(LauncherWindow.BackToLauncher(shell));
        shell.StepLauncherFade(1);
        Dispatcher.UIThread.RunJobs();
        return LauncherWindow.Instance!;
    }

    private static string[] Tiles(LauncherWindow w) =>
        w.FindControl<UniformGrid>("GamesGrid")!.Children.Select(c => (string)c.Tag!).ToArray();

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, b));

    [Fact]
    public void Opens_on_two_doors_and_no_tiles() => Run(shell =>
    {
        var w = OpenLauncher(shell);
        Assert.Null(w.OpenDoor);
        Assert.Empty(Tiles(w));
        Assert.True(w.FindControl<UniformGrid>("DoorsHost")!.IsVisible);
        Assert.False(w.FindControl<ScrollViewer>("GamesScroller")!.IsVisible);
        Assert.False(w.FindControl<StackPanel>("DoorPageHeader")!.IsVisible);
        Assert.Equal(new object[] { LauncherDoor.Games, LauncherDoor.Tools }, w.DoorButtons.Select(b => b.Tag!).ToArray());
    });

    [Fact]
    public void A_door_page_lists_that_doors_cards_and_Back_returns() => Run(shell =>
    {
        var w = OpenLauncher(shell);
        Click(w.DoorButtons[0]);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(LauncherDoor.Games, w.OpenDoor);
        // WPF LauncherCatalogue.Build: the Back Room, Terms & Conditioning, one Breakout card, then every game WPF lists
        // (the Arcademy and Goon included: WPF LauncherCatalogue.cs:298, 330).
        Assert.Equal(new[] { "backroom", "tc", "breakout", "piecebypiece", "race", "raceclassic", "dtrh", "arcademy", "goon", "intake" }, Tiles(w));
        Assert.True(w.FindControl<StackPanel>("DoorPageHeader")!.IsVisible);
        Assert.Equal(Loc.Get("launcher_section_games"), w.FindControl<TextBlock>("GamesEyebrow")!.Text);
        Assert.Empty(w.DoorButtons);

        Click(w.FindControl<Button>("DoorBack")!);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(w.OpenDoor);
        Assert.Empty(Tiles(w));
        Assert.Equal(2, w.DoorButtons.Count);

        Click(w.DoorButtons[1]);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(LauncherDoor.Tools, w.OpenDoor);
        var tools = Tiles(w);
        Assert.Equal(new[] { "deepereditor", "sessioneditor", "modcreator", "loom" },
            tools.Where(id => id != "justdrop").ToArray());
        Assert.Equal(Loc.Get("launcher_door_tools"), w.FindControl<TextBlock>("GamesEyebrow")!.Text);
        // Tools get no desktop shortcut.
        foreach (var tile in w.FindControl<UniformGrid>("GamesGrid")!.Children)
            Assert.DoesNotContain(tile.GetVisualDescendants().OfType<Button>(), b => Equals(b.Tag, "tile-shortcut"));
    });

    [Fact]
    public void Every_game_this_head_launches_stays_reachable() => Run(shell =>
    {
        var w = OpenLauncher(shell);
        w.SeatDoorPage(LauncherDoor.Games);
        var page = Tiles(w).ToHashSet();
        // Every game this head hosts has a card on the page (the demo through the one Breakout card).
        foreach (var card in LauncherWindow.VisibleCards)
            Assert.Contains(LauncherDoorRules.ListedId(card.Id), page);
        Assert.NotNull(LauncherCards.Find("breakoutdemo"));
        // The one card: the full game for an entitled account, the demo otherwise.
        Assert.Equal("breakout", LauncherWindow.LaunchIdFor("breakout"));
        CoreAccount.IsLoggedInProvider = () => false;
        Assert.Equal("breakoutdemo", LauncherWindow.LaunchIdFor("breakout"));
    });

    [Fact]
    public void Doors_are_named_for_UI_automation_and_focus_follows_the_keyboard() => Run(shell =>
    {
        var w = OpenLauncher(shell);
        var games = w.DoorButtons[0];
        Assert.Equal(Loc.Get("launcher_section_games") + ", " + string.Format(Loc.Get("launcher_door_count_games"), 10),
            AutomationProperties.GetName(games));
        Assert.Equal("LauncherDoor_games", AutomationProperties.GetAutomationId(games));
        Assert.Equal("LauncherDoor_tools", AutomationProperties.GetAutomationId(w.DoorButtons[1]));

        games.Focus(NavigationMethod.Tab);
        Click(games);
        Dispatcher.UIThread.RunJobs();
        var back = w.FindControl<Button>("DoorBack")!;
        Assert.True(back.IsFocused);
        Assert.Equal(Loc.Get("btn_back"), AutomationProperties.GetName(back));

        Click(back);
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.DoorButtons[0].IsFocused);
    });

    [Fact]
    public void Continue_shows_for_the_last_played_game_and_hides_when_locked_or_unknown() => Run(shell =>
    {
        var w = OpenLauncher(shell);
        Assert.Null(w.ContinueButton);

        CoreSettings.Current.LauncherLastPlayedId = "nope";
        w.SeatDoorPage(null);
        Assert.Null(w.ContinueButton);

        CoreSettings.Current.LauncherLastPlayedId = "loom";          // a tool is never continued
        w.SeatDoorPage(null);
        Assert.Null(w.ContinueButton);

        CoreSettings.Current.LauncherLastPlayedId = "breakoutdemo";  // the folded card answers
        w.SeatDoorPage(null);
        Assert.NotNull(w.ContinueButton);
        Assert.Equal(Loc.GetF("launcher_door_continue", Loc.Get("launcher_game_breakout_title")),
            AutomationProperties.GetName(w.ContinueButton!));

        CoreSettings.Current.LauncherLastPlayedId = "intake";
        CoreEntitlement.HasLabProvider = () => false;
        var oldPremium = CoreAccount.HasPremiumAccessProvider;
        var oldWeek = CoreSettings.Current.IntakePassSpentWeek;
        try
        {
            // Graded Intake is locked on WPF's !IntakePass.CanStartIntake (LauncherCatalogue.cs:311): a free
            // account whose weekly pass is spent.
            CoreAccount.HasPremiumAccessProvider = () => false;
            CoreSettings.Current.IntakePassSpentWeek = ConditioningControlPanel.Services.IntakePassService.CurrentWeekKey();
            w.SeatDoorPage(null);
            Assert.Null(w.ContinueButton);
        }
        finally
        {
            CoreAccount.HasPremiumAccessProvider = oldPremium;
            CoreSettings.Current.IntakePassSpentWeek = oldWeek;
        }
    });

    [Fact]
    public void Continue_label_fits_the_pill_and_constrains_long_words()
    {
        var oldProvider = CoreSettings.ServiceProvider;
        try
        {
            Run(shell =>
            {
                var w = OpenLauncher(shell);
                CoreSettings.Current.LauncherLastPlayedId = "breakoutdemo";
                w.SeatDoorPage(null);
                var button = Assert.IsType<Button>(w.ContinueButton);
                Assert.Equal(560, button.MaxWidth);
                var label = Assert.IsType<DockPanel>(button.Content);
                Assert.Equal(new Thickness(18, 0, 20, 0), label.Margin);
                var words = Assert.IsType<TextBlock>(label.Children[1]);
                words.Text = "Continue: Terms & Conditioning with a very long title";
                label.Measure(new Size(200, 46));
                label.Arrange(new Rect(0, 0, 200, 46));
                Assert.True(words.Bounds.Right <= label.Bounds.Width, $"Words end at {words.Bounds.Right}, width {label.Bounds.Width}");
                Assert.Equal(global::Avalonia.Media.TextTrimming.CharacterEllipsis, words.TextTrimming);
            });
        }
        finally { CoreSettings.ServiceProvider = oldProvider; }
    }

    [Fact]
    public void A_launch_from_a_page_is_remembered_and_Continue_opens_it() => Run(shell =>
    {
        var w = OpenLauncher(shell);
        w.SeatDoorPage(LauncherDoor.Games);
        Assert.True(w.Play(LauncherCards.Find("intake")!));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("intake", CoreSettings.Current.LauncherLastPlayedId);
        Assert.Equal("gradedintake", shell.CurrentTab);
        // A tool is not remembered.
        LauncherWindow.BackToLauncher(shell);
        shell.StepLauncherFade(1);
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.Play(LauncherCards.FindAny("sessioneditor")!));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("intake", CoreSettings.Current.LauncherLastPlayedId);
    });

    [Fact]
    public void New_stamp_shows_until_the_games_page_is_opened() => Run(shell =>
    {
        var w = OpenLauncher(shell);
        Assert.NotNull(w.NewStamp);   // the Breakout and Piece by Piece cards are NEW
        w.SeatDoorPage(LauncherDoor.Games);
        Assert.Contains("breakout", CoreSettings.Current.LauncherSeenNewIds);
        w.SeatDoorPage(null);
        Assert.Null(w.NewStamp);
    });

    [Fact]
    public void ShowDoor_opens_on_the_page_and_Lockdown_refuses_it() => Run(shell =>
    {
        Assert.True(LauncherWindow.ShowDoor(shell, LauncherDoor.Tools));
        shell.StepLauncherFade(1);
        Dispatcher.UIThread.RunJobs();
        var w = LauncherWindow.Instance!;
        Assert.True(w.IsVisible);
        Assert.Equal(LauncherDoor.Tools, w.OpenDoor);
        Assert.Contains("loom", Tiles(w));

        // Already up: the page swaps in place.
        Assert.True(LauncherWindow.ShowDoor(shell, LauncherDoor.Games));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(LauncherDoor.Games, w.OpenDoor);

        w.OpenPanel();
        Dispatcher.UIThread.RunJobs();
        Assert.True(shell.IsVisible);
        var lockdown = LockdownService.Current = new LockdownService();
        try
        {
            lockdown.Activate(TimeSpan.FromMinutes(30));
            Assert.True(MainShellWindow.LockdownActive);
            Assert.False(LauncherWindow.ShowDoor(shell, LauncherDoor.Games));
            Assert.True(shell.IsVisible);
        }
        finally { lockdown.Deactivate(); }
    });

    [Fact]
    public void With_motion_on_the_open_beat_lands_on_the_clock_and_the_doors_rest_after() => Run(shell =>
    {
        var w = OpenLauncher(shell);
        Click(w.DoorButtons[0]);
        for (int i = 0; i < 30 && w.OpenDoor == null; i++) w.StepFx(0.05);
        Assert.Equal(LauncherDoor.Games, w.OpenDoor);
        Assert.NotEmpty(Tiles(w));
        Click(w.FindControl<Button>("DoorBack")!);
        for (int i = 0; i < 30 && w.OpenDoor != null; i++) w.StepFx(0.05);
        Assert.Null(w.OpenDoor);
        for (int i = 0; i < 40; i++) w.StepFx(0.05);
        Assert.All(w.DoorButtons, b => Assert.Equal(1, ((Control)b.Parent!).Opacity, 3));
    }, MotionLevel.Full);

    // WPF LauncherDoorCard.SetHover: the title takes Lighten(hue, 0.55); GAMES is #FF69B4.
    private static readonly global::Avalonia.Media.Color GamesTitleLit = global::Avalonia.Media.Color.FromRgb(255, 187, 221);

    [Fact]
    public void The_panel_door_link_opens_the_named_door_and_Lockdown_opens_nothing() => Run(shell =>
    {
        var (hook, fallback, locked) = (PanelDoorLink.OpenLauncherDoor, PanelDoorLink.Fallback, PanelDoorLink.IsLockedDown);
        try
        {
            Assert.True(PanelDoorLink.Open("tools"));
            shell.StepLauncherFade(1);
            Dispatcher.UIThread.RunJobs();
            var w = LauncherWindow.Instance!;
            Assert.True(w.IsVisible);
            Assert.Equal(LauncherDoor.Tools, w.OpenDoor);

            w.OpenPanel();
            Dispatcher.UIThread.RunJobs();
            var lockdown = LockdownService.Current = new LockdownService();
            try
            {
                lockdown.Activate(TimeSpan.FromMinutes(30));
                Assert.False(PanelDoorLink.Open("games"));
                Dispatcher.UIThread.RunJobs();
                Assert.True(shell.IsVisible);
                Assert.False(w.IsVisible);
                Assert.Equal(LauncherDoor.Tools, w.OpenDoor);
            }
            finally { lockdown.Deactivate(); }
        }
        finally { (PanelDoorLink.OpenLauncherDoor, PanelDoorLink.Fallback, PanelDoorLink.IsLockedDown) = (hook, fallback, locked); }
    });

    [Fact]
    public void Hover_lights_the_door_title_and_zooms_its_picture_on_the_clock() => Run(shell =>
    {
        var w = OpenLauncher(shell);
        for (int i = 0; i < 40; i++) w.StepFx(0.05);
        var rest = w.DoorPose(0);
        Assert.Equal(1, rest.Zoom, 3);
        Assert.NotEqual(GamesTitleLit, rest.Title);

        w.DoorHover(w.DoorButtons[0], true);
        w.StepFx(0.05);
        var mid = w.DoorPose(0);
        Assert.InRange(mid.Zoom, 1.0001, 1.0299);   // still moving: a tween, not a snap
        for (int i = 0; i < 20; i++) w.StepFx(0.05);
        var lit = w.DoorPose(0);
        Assert.Equal(GamesTitleLit, lit.Title);
        Assert.True(lit.Zoom is > 1.029 and < 1.061, "zoom " + lit.Zoom);

        w.DoorHover(w.DoorButtons[0], false);
        for (int i = 0; i < 20; i++) w.StepFx(0.05);
        Assert.Equal(1, w.DoorPose(0).Zoom, 3);
        Assert.Equal(rest.Title, w.DoorPose(0).Title);
    }, MotionLevel.Full);

    [Fact]
    public void Motion_off_hover_snaps_and_the_pictures_stay_still() => Run(shell =>
    {
        var w = OpenLauncher(shell);
        Assert.Equal(1, w.DoorPose(0).Drift, 3);
        w.DoorHover(w.DoorButtons[0], true);
        var lit = w.DoorPose(0);
        Assert.Equal(GamesTitleLit, lit.Title);
        Assert.Equal(1.03, lit.Zoom, 3);
        for (int i = 0; i < 100; i++) w.StepFx(0.1);
        Assert.Equal(1.03, w.DoorPose(0).Zoom, 3);
        Assert.Equal(1, w.DoorPose(0).Drift, 3);
        Assert.Equal(1, w.DoorPose(1).Drift, 3);
        w.DoorHover(w.DoorButtons[0], false);
        Assert.Equal(1, w.DoorPose(0).Zoom, 3);
    });
}
