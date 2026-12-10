using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Skia;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Audit e7 item 1: WPF's first-run Welcome step keeps the 46x46 logo slot and its 14px gap in the title row whatever the
/// art does (FirstRunWizard.xaml:119, the Image has no visibility rule; .xaml.cs:585-587 only sets its Source), so a logo
/// that cannot load leaves an empty square and the title stays where it is. This head used to hide the Image and slide the
/// title 60px left.
/// </summary>
public sealed class FirstRunWelcomeLogoTests
{
    [Fact]
    public Task AMissingLogoKeepsItsSlotAndTheTitleStaysPut() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureAvalonia();
        var old = FirstRunWizard.LogoLoader;
        double withLogo, withoutLogo;
        try
        {
            withLogo = TitleX(shoot: "first-run-logo.png");
            FirstRunWizard.LogoLoader = _ => null;   // neither PNG resolves
            withoutLogo = TitleX(shoot: "first-run-logo-missing.png", expectEmptySlot: true);
        }
        finally { FirstRunWizard.LogoLoader = old; }
        Assert.Equal(withLogo, withoutLogo, 3);
        return Task.CompletedTask;
    });

    private static double TitleX(string shoot, bool expectEmptySlot = false)
    {
        var wizard = new FirstRunWizard();
        try
        {
            wizard.Show();
            Dispatcher.UIThread.RunJobs();
            var logo = wizard.FindControl<Image>("ImgWelcomeLogo")!;
            var title = wizard.FindControl<TextBlock>("TxtAppTitle")!;
            Assert.True(logo.IsVisible);
            Assert.Equal(46, logo.Width);
            Assert.Equal(new Size(46 + 14, 46), logo.DesiredSize);   // the row keeps the slot and its gap, art or none
            Assert.Equal(new Thickness(0, 0, 14, 0), logo.Margin);
            if (expectEmptySlot) Assert.Null(logo.Source);
            else Assert.NotNull(logo.Source);
            var titleAt = title.TranslatePoint(default, wizard)!.Value.X;
            CounterSheetViewTests.ShootIf(wizard, shoot);
            return titleAt;
        }
        finally { wizard.Close(); }
    }

    private static void EnsureAvalonia()
    {
        if (Application.Current is not null) return;
        AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
    }
}
