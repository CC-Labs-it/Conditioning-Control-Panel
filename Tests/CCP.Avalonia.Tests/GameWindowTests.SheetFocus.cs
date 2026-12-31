using Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Games;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>NOT READ PrizeSheetHost (lane z20): when the counter sheet asks for the page's keyboard, as WPF
/// (PrizeCounterHostService.Sheet.cs:108-109): at once as the sheet opens, and for a game's sheet once more when its page
/// first answers. A wallet door's ready takes nothing, so a player who went to another app while a cold page loaded is not
/// pulled back to the door when it answers.</summary>
public sealed partial class GameWindowTests
{
    [Fact]
    public void PrizeSheet_AWalletDoorFocusesThePageAsItOpens_NotAgainOnReady() => RunSheet((shell, launcher, sent) =>
    {
        launcher.RefreshAccount();
        Click(launcher.FindControl<Button>("SpChip")!);
        Assert.True(PrizeSheetHost.IsOpen);
        var view = PrizeSheetHost.OpenView!;
        int asked = view.FocusAsks;
        Assert.True(asked >= 1);   // the open itself
        ReadySheet(sent);
        Assert.Equal(asked, view.FocusAsks);   // WPF: a wallet door's ready posts the init only
    });

    [Fact]
    public void GameSheet_FocusesThePageAsItOpensAndOnceMoreWhenThePageAnswers() => RunGameSheet((shell, g, steps, fireBudget) =>
    {
        GameCounterSheet.Capture = _ => System.Threading.Tasks.Task.FromResult<global::Avalonia.Media.Imaging.Bitmap?>(null);
        Assert.Null(GameWindow.LaunchPrizeCounter("backroom", "backroom", _ => { }));
        var view = PrizeSheetHost.OpenView!;
        int asked = view.FocusAsks;
        Assert.True(asked >= 1);
        CounterUnderTest.Now()!.Ready();
        Assert.Equal(asked + 1, view.FocusAsks);   // WPF: `if (game != null) _host?.FocusWeb()` in the ready
    });
}
