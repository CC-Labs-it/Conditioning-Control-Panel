using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Controls;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c27 item 10: the wallet's help and invite cards keep Tab inside themselves (WPF
/// Controls/SparkleWallet.xaml:78, 100, <c>KeyboardNavigation.TabNavigation="Cycle"</c>).</summary>
public sealed class SparkleWalletTabCycleTests
{
    private static void Platform()
    {
        if (Application.Current is null)
            AppBuilder.Configure<AvApp>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static void AssertCycles(Control card, string first, string last)
    {
        var host = new Window { Width = 500, Height = 500, Content = new StackPanel { Children = { new Button { Content = "outside" }, card } } };
        try
        {
            host.Show();
            var a = card.FindControl<Button>(first)!;
            var b = card.FindControl<Button>(last)!;
            host.Activate();
            Assert.True(b.Focus(NavigationMethod.Tab));
            host.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Assert.Same(a, host.FocusManager!.GetFocusedElement());   // Tab off the last comes back round
            host.KeyPress(Key.Tab, RawInputModifiers.Shift, PhysicalKey.Tab, null);
            Assert.Same(b, host.FocusManager!.GetFocusedElement());   // Shift+Tab off the first too
        }
        finally { host.Close(); }
    }

    [Fact]
    public void TheInviteCardCyclesTab() => AvaloniaTestDispatcher.Run(() =>
    {
        Platform();
        AssertCycles(new SparkleWalletInviteCard(), "CloseButton", "VisitButton");
    });

    [Fact]
    public void TheHelpCardCyclesTab() => AvaloniaTestDispatcher.Run(() =>
    {
        Platform();
        AssertCycles(new SparkleWalletHelpCard(), "HelpLaterButton", "HelpVisitButton");
    });
}
