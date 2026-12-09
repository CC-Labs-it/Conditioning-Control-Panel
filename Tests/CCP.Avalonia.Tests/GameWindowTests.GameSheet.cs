using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.PrizeCounter;
using Newtonsoft.Json.Linq;
using Xunit;
using Step = ConditioningControlPanel.Avalonia.Views.Controls.CounterSheetRulesHead.GameStep;

namespace CCP.Avalonia.Tests;

/// <summary>Row h3 (WPF Controls/GameCounterSheet.cs, PrizeCounterHostService.Sheet.cs): the Prize Counter opened from inside a
/// game is the same sheet as in the panel, in the game's own window: the game's last frame goes still under the scrim, then
/// the game's native view is cut out; the sheet slides back up, then the game comes back. No separate counter window.</summary>
public sealed partial class GameWindowTests
{
    private sealed record FakeGame(Window Window, WebHost Web);

    /// <summary>A game window as the counter sees one: a window whose content is the game's web view (no engine headless).</summary>
    private static void RunGameSheet(Action<MainShellWindow, FakeGame, List<string>, Action<Action?>> body) => RunSheet((shell, launcher, _) =>
    {
        var old = (GameWindow.CounterGameHostOf, GameCounterSheet.Capture, GameCounterSheet.CutGame, GameCounterSheet.After);
        var steps = new List<string>();
        void OnStep(GameCounterSheet _, Step s) => steps.Add(s.ToString());
        GameCounterSheet.Stepped += OnStep;
        var web = new WebHost();
        var game = new Window { Width = 1100, Height = 760, Content = web };
        try
        {
            launcher.Hide();
            game.Show();
            Dispatcher.UIThread.RunJobs();
            GameWindow.CounterGameHostOf = from => from == "backroom" ? (game, web) : (null, null);
            GameCounterSheet.CutGame = (w, cut) => { Assert.Same(web, w); steps.Add(cut ? "cut-native" : "uncut-native"); return true; };
            Action? budget = null;
            GameCounterSheet.After = (_, a) => { steps.Add("budget-armed"); budget = a; };
            body(shell, new FakeGame(game, web), steps, _ => budget?.Invoke());
        }
        finally
        {
            GameCounterSheet.Stepped -= OnStep;
            PrizeSheetHost.CloseForPanic();
            game.Close();
            (GameWindow.CounterGameHostOf, GameCounterSheet.Capture, GameCounterSheet.CutGame, GameCounterSheet.After) = old;
        }
    });

    private static WriteableBitmap TinyFrame() => new(new PixelSize(64, 40), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);

    /// <summary>A stand-in for the game's last frame that reads in a proof still (the real one comes from the engine).</summary>
    private static Bitmap FakeGameFrame()
    {
        var frame = new Border
        {
            Width = 1100, Height = 760,
            Background = new global::Avalonia.Media.LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = { new(global::Avalonia.Media.Color.FromRgb(0x3A, 0x1A, 0x5C), 0), new(global::Avalonia.Media.Color.FromRgb(0xC8, 0x3C, 0x8C), 1) },
            },
            Child = new TextBlock { Text = "the game's last frame", FontSize = 48, Foreground = global::Avalonia.Media.Brushes.White,
                HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center },
        };
        frame.Measure(new Size(1100, 760));
        frame.Arrange(new Rect(0, 0, 1100, 760));
        var rtb = new RenderTargetBitmap(new PixelSize(1100, 760));
        rtb.Render(frame);
        return rtb;
    }

    [Fact]
    public void GameSheet_OpensInsideTheGame_StillThenCut_ItThawsOnlyOnceItIsUp() => RunGameSheet((shell, g, steps, fireBudget) =>
    {
        var still = new TaskCompletionSource<Bitmap?>();
        GameCounterSheet.Capture = web => { Assert.Same(g.Web, web); steps.Add("capture"); return still.Task; };
        var heard = new List<string>();

        Assert.Null(GameWindow.LaunchPrizeCounter("backroom", "backroom", r => steps.Add("game-hears:" + r)));
        // The same sheet the panel carries, in the game's own window: no counter window anywhere.
        Assert.Equal(CounterSheetRules.Surface.GameSheet, PrizeSheetHost.OpenSurface);
        Assert.Null(GameWindow.OpenForTests(GameWindow.PrizeCounterId));
        var view = PrizeSheetHost.OpenView!;
        Assert.Same(g.Window, view.DoorWindow);
        Assert.True(view.IsDown);
        var sheet = PrizeSheetHost.OpenGame!;
        Assert.Same(g.Window, sheet.Window);
        // WPF order: the sheet opens, then Freeze asks for the still; the game stays drawn until the still is in.
        Assert.Equal(new[] { "Freeze", "capture", "budget-armed" }, steps);
        Assert.False(sheet.IsCut);
        Assert.False(sheet.ShowsStill);

        CounterSheetViewTests.ShootIf(g.Window, "game-sheet-1-before-still.png");
        still.SetResult(FakeGameFrame());
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { "Freeze", "capture", "budget-armed", "Still", "cut-native", "Cut" }, steps);
        Assert.True(sheet.ShowsStill);
        Assert.True(sheet.IsCut);
        fireBudget(null);   // the budget runs out after the still: nothing more happens
        Assert.Equal(6, steps.Count);

        // The strip over the window's top edge dims with the scrim, so the whole game reads as under the sheet.
        Assert.Equal(CounterSheetRules.GameTopDip, sheet.Strip.Bounds.Height);
        Assert.Equal(view.ScrimLayer.Opacity, sheet.Strip.Opacity);
        Assert.Equal(1, sheet.Strip.Opacity);

        // The page's init: from the game's door on its tab, and no `sheet` flag (the page draws its own wallet line).
        var page = CounterUnderTest.Now()!;
        Assert.True(page.IsSheetOver(g.Window));
        page.Ready();
        var init = page.Sent.Single(o => (string?)o["type"] == "init");
        Assert.Equal(("backroom", "backroom"), ((string?)init["from"], (string?)init["tab"]));
        Assert.Null(init["sheet"]);
        Assert.Null(init["walletAt"]);
        Assert.Null(init["walletFly"]);   // WPF :610: only a wallet door's sheet has a wallet star
        Assert.NotNull(init["fogColour"]); // WPF :626: every counter init, the game's sheet too
        CounterSheetViewTests.ShootIf(g.Window, "game-sheet-2-down.png");

        // Close: the sheet goes up (Motion Off cuts at once), the game is put back and its still dropped, then the game
        // hears the close and resumes.
        page.HandleMessage("{\"type\":\"close\"}");
        Dispatcher.UIThread.RunJobs();
        CounterSheetViewTests.ShootIf(g.Window, "game-sheet-3-closed.png");
        Assert.Equal(new[] { "uncut-native", "Thaw", "game-hears:back" }, steps.Skip(6));
        Assert.False(sheet.IsCut);
        Assert.False(sheet.ShowsStill);
        Assert.False(PrizeSheetHost.IsOpen);
        Assert.False(view.IsDown);
        Assert.Equal(0, sheet.Strip.Opacity);
        _ = heard;
    });

    [Fact]
    public void GameSheet_NoStillInTimeStillCutsTheGame_AndPanicThawsIt() => RunGameSheet((shell, g, steps, fireBudget) =>
    {
        GameCounterSheet.Capture = _ => { steps.Add("capture"); return new TaskCompletionSource<Bitmap?>().Task; };   // never answers
        GameWindow.LaunchPrizeCounter("backroom", null, r => steps.Add("game-hears:" + r));
        var sheet = PrizeSheetHost.OpenGame!;
        fireBudget(null);   // WPF StillBudget: the game is cut out by then either way
        Assert.Equal(new[] { "Freeze", "capture", "budget-armed", "cut-native", "Cut" }, steps);
        Assert.True(sheet.IsCut);
        Assert.False(sheet.ShowsStill);

        PanicSurfaces.All.Single(x => x.Id == "games").Stop(shell);
        Dispatcher.UIThread.RunJobs();
        Assert.False(PrizeSheetHost.IsOpen);
        Assert.Equal(new[] { "uncut-native", "Thaw", "game-hears:panic" }, steps.Skip(5));
        Assert.False(sheet.IsCut);
    });

    [Fact]
    public void GameSheet_TheSameDoorReopensOnItsTab_EscapeIsTheSheetsBack_AWalletPressTakesTheWallet() => RunGameSheet((shell, g, steps, fireBudget) =>
    {
        GameCounterSheet.Capture = _ => Task.FromResult<Bitmap?>(TinyFrame());
        GameWindow.LaunchPrizeCounter("backroom", "backroom");
        Dispatcher.UIThread.RunJobs();
        var page = CounterUnderTest.Now()!;
        page.Ready();
        var sheet = PrizeSheetHost.OpenGame!;

        // The same door asked again on another tab: the same sheet reloads there, never a second counter.
        GameWindow.LaunchPrizeCounter("backroom", "desk");
        Assert.Same(sheet, PrizeSheetHost.OpenGame);
        Assert.Null(GameWindow.OpenForTests(GameWindow.PrizeCounterId));
        page.Ready();
        Assert.Equal("desk", (string?)page.Sent.Last(o => (string?)o["type"] == "init")["tab"]);

        // Escape over the game is the sheet's back (PanicPolicy.KeptEscapeGoesTo: the counter before every game).
        var s = CoreSettings.Current;
        (s.PanicKey, s.PanicKeyEnabled) = ("Escape", true);
        g.Window.Activate();
        Dispatcher.UIThread.RunJobs();
        Assert.True(PrizeSheetHost.InFront);
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
        shell.HandlePanicKeyPress(t0); Dispatcher.UIThread.RunJobs();
        Assert.Equal("kept-escape", (string?)page.Sent[^1]["type"]);
        Assert.True(PrizeSheetHost.IsOpen);

        // A wallet press: one counter at a time, the game's sheet goes up (and thaws) and the wallet's comes down.
        int thaws = steps.Count(x => x == "Thaw");
        shell.Show();
        Dispatcher.UIThread.RunJobs();
        var (oldLauncher, oldPanel) = (PrizeSheetHost.LauncherDoor, PrizeSheetHost.PanelDoor);
        try
        {
            (PrizeSheetHost.LauncherDoor, PrizeSheetHost.PanelDoor) = (() => null, () => shell);
            GameWindow.LaunchPrizeCounter("wallet");
            Assert.Equal(thaws + 1, steps.Count(x => x == "Thaw"));
            Assert.Equal(CounterSheetRules.Surface.DoorSheet, PrizeSheetHost.OpenSurface);
            Assert.Same(shell, PrizeSheetHost.OpenView!.DoorWindow);
            Assert.False(sheet.IsCut);
        }
        finally { (PrizeSheetHost.LauncherDoor, PrizeSheetHost.PanelDoor) = (oldLauncher, oldPanel); }
        _ = fireBudget;
    });

    [Fact]
    public void GameSheet_AGameWindowThatIsNotUpTakesTheCounterWindow() => RunGameSheet((shell, g, steps, _) =>
    {
        g.Window.Hide();   // WPF For: a window that cannot carry a sheet (not up) gets the counter window instead
        var w = GameWindow.LaunchPrizeCounter("backroom");
        Assert.NotNull(w);
        Assert.False(PrizeSheetHost.IsOpen);
        Assert.Empty(steps);
        w!.CloseFor("back");
        Dispatcher.UIThread.RunJobs();
    });
}
