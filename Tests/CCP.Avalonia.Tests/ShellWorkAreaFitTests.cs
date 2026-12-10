using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Lane z10 (audit d2 NOT READ, MainWindow.WorkAreaFit.cs): WPF refits the panel to the work area at first placement and on
/// a DPI change only (MainWindow.WindowChrome.cs:427). A move to another monitor of the same scale, or a topology change,
/// is left alone on Windows. Linux keeps the screen-move refit because X11 reports one scale for every monitor.
/// </summary>
public sealed class ShellWorkAreaFitTests
{
    [Fact]
    public void OnlyLinuxRefitsOnAScreenMove()
    {
        Assert.False(MainShellWindow.RefitsOnScreenMove(windows: true));
        Assert.True(MainShellWindow.RefitsOnScreenMove(windows: false));
    }
}
