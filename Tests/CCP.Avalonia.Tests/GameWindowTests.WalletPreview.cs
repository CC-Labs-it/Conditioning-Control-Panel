#if DEBUG
using Avalonia.Controls;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c27 item 13 (DEBUG only): the launcher chip follows the header wallet rule (WPF LauncherWindow.Choreo.cs:620-627,
/// MainWindow.SparkleWallet.cs:100, Core SheetHostRules.HeaderWallet): with the shop preview on it shows the preview's own
/// wallet, signed in or not, and never the real balance.</summary>
public sealed partial class GameWindowTests
{
    [Fact]
    public void PrizeSheet_ThePreviewWalletShowsOnTheLauncherChipSignedOut() => RunSheet((shell, launcher, sent) =>
    {
        var (oldOn, oldSp, oldIn) = (MainShellWindow.WalletPreviewOn, MainShellWindow.WalletPreviewSp, CoreAccount.IsLoggedInProvider);
        try
        {
            CoreAccount.IsLoggedInProvider = () => false;
            launcher.RefreshAccount();
            Assert.False(launcher.FindControl<Button>("SpChip")!.IsVisible);   // signed out, no preview: no chip
            (MainShellWindow.WalletPreviewOn, MainShellWindow.WalletPreviewSp) = (() => true, () => 777);
            launcher.RefreshAccount();
            Assert.True(launcher.FindControl<Button>("SpChip")!.IsVisible);
            Assert.Equal("777", launcher.FindControl<TextBlock>("SpReadout")!.Text);
            Assert.Equal(777, MainShellWindow.HeaderWalletValue(123).Value);
            Assert.True(MainShellWindow.HeaderWalletValue(123).PreviewMark);
        }
        finally { (MainShellWindow.WalletPreviewOn, MainShellWindow.WalletPreviewSp, CoreAccount.IsLoggedInProvider) = (oldOn, oldSp, oldIn); launcher.RefreshAccount(); }
    });
}
#endif
