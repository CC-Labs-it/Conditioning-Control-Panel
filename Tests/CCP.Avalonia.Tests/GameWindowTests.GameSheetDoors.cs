using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services.PrizeCounter;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Sheet versus window, door by door, against WPF PrizeCounterHostService.Sheet.cs: every door in
/// <see cref="PrizeCounterRules.GameDoors"/> (Back Room, Racing Thoughts, Piece by Piece, Rain's wardrobe) slides the 2D
/// sheet down inside its own game window when that window is up (WPF GameHostOf + GameSheetFor), and opens the counter
/// window when it is not (WPF For returns null). The page-message routes of the first three are pinned end to end in
/// BackRoomWindowTests, GameWindowTests.GlassroadCounter and GameWindowTests.PbpCounter; Rain's is pinned here.</summary>
public sealed partial class GameWindowTests
{
    [Theory]
    [InlineData("backroom", "backroom")]
    [InlineData("glassroad", "kart")]
    [InlineData("piecebypiece", "chess")]
    [InlineData("rain-wardrobe", "rain")]
    public void GameSheetDoor_SheetOverItsOwnGame_WindowWhenTheGameIsNotUp(string door, string tab) => RunSheet((shell, launcher, _) =>
    {
        Assert.Contains(door, PrizeCounterRules.GameDoors);
        Assert.Equal(CounterSheetRules.Surface.GameSheet, CounterSheetRules.PickSurface(door, hasOpener: true, force3D: false));
        var old = (GameWindow.CounterGameHostOf, GameCounterSheet.Capture, GameCounterSheet.CutGame, GameCounterSheet.After);
        var web = new WebHost();
        var game = new Window { Width = 1100, Height = 760, Content = web };
        try
        {
            launcher.Hide();
            game.Show();
            Dispatcher.UIThread.RunJobs();
            GameCounterSheet.Capture = _ => Task.FromResult<Bitmap?>(null);
            GameCounterSheet.CutGame = (_, _) => true;
            GameCounterSheet.After = (_, a) => a();
            GameWindow.CounterGameHostOf = from => from == door ? (game, web) : (null, null);
            string? heard = null;

            // The game is up: the sheet, inside the game's own window, never a counter window.
            Assert.Null(GameWindow.LaunchPrizeCounter(door, tab, r => heard = r));
            var counter = CounterUnderTest.Now()!;
            Assert.True(counter.IsSheetOver(game));
            Assert.Equal(CounterSheetRules.Surface.GameSheet, PrizeSheetHost.OpenSurface);
            Assert.True(PrizeSheetHost.OpenGame!.IsCut);
            counter.Ready();
            Assert.Equal(door, (string?)counter.Sent.Single(o => (string?)o["type"] == "init")["from"]);

            // A second press of the same door keeps the one sheet (WPF BringForward), never a second counter.
            Assert.Null(GameWindow.LaunchPrizeCounter(door, tab));
            Assert.Same(counter.Surface, CounterUnderTest.Now()!.Surface);

            // A press on the scrim closes it as a plain back, and the game comes back once it is up.
            var scrim = ((CounterSheetView)counter.Surface).ScrimLayer;
            scrim.RaiseEvent(new PointerPressedEventArgs(scrim, new Pointer(1, PointerType.Mouse, true), game, new Point(500, 400),
                0, new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));
            Dispatcher.UIThread.RunJobs();
            Assert.False(PrizeSheetHost.IsOpen);
            Assert.Equal(PrizeCounterRules.CloseBack, heard);

            // Panic closes it at once (PanicSurfaces "games").
            heard = null;
            Assert.Null(GameWindow.LaunchPrizeCounter(door, tab, r => heard = r));
            Assert.True(PrizeSheetHost.IsOpen);
            PanicSurfaces.All.Single(x => x.Id == "games").Stop(shell);
            Assert.False(PrizeSheetHost.IsOpen);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(PrizeCounterRules.ClosePanic, heard);

            // The game is not up (WPF GameHostOf null): the counter window opens instead.
            GameWindow.CounterGameHostOf = _ => (null, null);
            var w = GameWindow.LaunchPrizeCounter(door, tab);
            Assert.NotNull(w);
            Assert.False(PrizeSheetHost.IsOpen);
            w!.CloseFor(PrizeCounterRules.CloseBack);
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            PrizeSheetHost.CloseForPanic();
            game.Close();
            (GameWindow.CounterGameHostOf, GameCounterSheet.Capture, GameCounterSheet.CutGame, GameCounterSheet.After) = old;
        }
    });

    /// <summary>Rain's wardrobe end to end through the real door map: the page's <c>open-counter</c> (WPF
    /// RainWardrobeHostService.Route -> CounterLauncher -> Launch("rain-wardrobe", tab)) slides the sheet down inside the
    /// wardrobe's own window (WPF GameHostOf "rain-wardrobe" = RainWardrobeHostService.CounterHost).</summary>
    [Fact]
    public void GameSheetDoor_RainWardrobeOpenCounterSlidesTheSheetOverTheWardrobe() => RunSheet((shell, launcher, _) =>
    {
        var old = (GameCounterSheet.Capture, GameCounterSheet.CutGame, GameCounterSheet.After, RainWardrobeHost.Active);
        var root = Path.Combine(AppContext.BaseDirectory, "Resources", "web");
        var host = new RainWardrobeHost(root, Path.GetTempPath());
        try
        {
            launcher.Hide();
            GameCounterSheet.Capture = _ => Task.FromResult<Bitmap?>(null);
            GameCounterSheet.CutGame = (_, _) => true;
            GameCounterSheet.After = (_, a) => a();
            RainWardrobeHost.Active = host;
            host.Window.Show();
            Dispatcher.UIThread.RunJobs();

            host.Message("{\"type\":\"open-counter\",\"tab\":\"rain\"}");
            Dispatcher.UIThread.RunJobs();
            var counter = CounterUnderTest.Now()!;
            Assert.True(counter.IsSheetOver(host.Window));
            counter.Ready();
            var init = counter.Sent.Single(o => (string?)o["type"] == "init");
            Assert.Equal("rain-wardrobe", (string?)init["from"]);
            Assert.Null(init["sheet"]);   // over a game the page draws its own wallet line

            PanicSurfaces.All.Single(x => x.Id == "games").Stop(shell);
            Assert.False(PrizeSheetHost.IsOpen);

            // The wardrobe gone: the same frame from a closed host opens nothing; no window was up, so a door with no
            // game on screen takes the counter window (WPF GameHostOf null).
            host.Dispose();
            Assert.Null(RainWardrobeHost.Active);
            var w = GameWindow.LaunchPrizeCounter("rain-wardrobe", "rain");
            Assert.NotNull(w);
            w!.CloseFor(PrizeCounterRules.CloseBack);
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            PrizeSheetHost.CloseForPanic();
            host.Dispose();
            (GameCounterSheet.Capture, GameCounterSheet.CutGame, GameCounterSheet.After, RainWardrobeHost.Active) = old;
        }
    });
}
