using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Games;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    [Fact]
    public void PieceByPiece_ClosingBoardStopsCounterWatch() => RunBoard(() =>
    {
        var board = GameWindow.Launch(GameWindow.PbpId)!;
        board.HandleMessage("{\"type\":\"open-prize-counter\"}");
        var counter = CounterUnderTest.Now()!;
        Assert.True(counter.IsSheetOver(board));   // WPF GameCounterSheet: the sheet inside the board's own window
        var sent = new List<JObject>();
        board.Posted += json => sent.Add(JObject.Parse(json));
        board.Close();
        counter.CloseFor("back");
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(sent);
    });

    [Theory]
    [InlineData("back", true)]
    [InlineData("panic", false)]
    public void PieceByPiece_CounterDoorReturnsWardrobeAndFocus(string reason, bool focus) => RunBoard(() =>
    {
        var board = GameWindow.Launch(GameWindow.PbpId)!;
        board.Web.Focusable = true;
        board.PbpOsAnimations = () => Task.FromResult(true);
        var sent = new List<JObject>();
        board.Posted += json => sent.Add(JObject.Parse(json));
        board.HandleMessage("{\"type\":\"ready\"}");
        Dispatcher.UIThread.RunJobs();   // the board's own first focus (keys work before the first click) lands at launch
        board.HandleMessage("{\"type\":\"open-prize-counter\"}");
        var counter = CounterUnderTest.Now()!;
        Assert.True(counter.IsSheetOver(board));
        counter.Ready();
        var init = counter.Sent.Single(x => (string?)x["type"] == "init");
        Assert.Equal("chess", (string?)init["tab"]);
        Assert.Equal("piecebypiece", (string?)init["from"]);
        board.HandleMessage("{\"type\":\"open-prize-counter\"}");
        Assert.Same(counter.Surface, CounterUnderTest.Now()!.Surface);   // the same sheet, brought forward
        var other = new Button();
        var panel = new StackPanel();
        board.Content = null;
        panel.Children.Add(board.Web);
        panel.Children.Add(other);
        board.Content = panel;
        Assert.True(other.Focus());
        sent.Clear();
        counter.CloseFor(reason);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { "owned", "pbp:look" }, sent.Select(x => (string?)x["type"]).Where(t => t is "owned" or "pbp:look"));
        Assert.Equal(focus, board.Web.IsFocused);
    });
}
