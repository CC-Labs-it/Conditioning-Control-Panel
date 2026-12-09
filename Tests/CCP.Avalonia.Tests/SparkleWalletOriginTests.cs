using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Prizes;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c10 item 15 (WPF MainWindow.SparkleFly.cs:31-33): the panel's stars start where they
/// were earned. A winter gift flies from the present on the title bar, a level-up from the profile
/// bubble, everything else from the window's bottom middle (null).</summary>
public sealed class SparkleWalletOriginTests
{
    [Fact]
    public void A_winter_gift_flies_from_the_present() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<AvApp>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        MainShellWindow? shell = null;
        try
        {
            shell = new MainShellWindow { Width = 1400, Height = 900 };
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(WinterGiftButton.Current);
            Assert.Same(WinterGiftButton.Current, shell.SparkleOriginFor(SparkleSource.Gift));
            Assert.Same(shell.Named<Control>("BtnProfileBubble"), shell.SparkleOriginFor(SparkleSource.LevelUp));
            Assert.Null(shell.SparkleOriginFor(SparkleSource.Place));
        }
        finally { shell?.Close(); }
    });
}
