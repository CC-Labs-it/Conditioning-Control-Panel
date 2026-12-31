using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Localization;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class SpiralLibraryLocalizationTests
{
    [Fact]
    public Task LibraryHeaderFollowsLanguageChanges() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var loc = LocalizationManager.Instance;
        var previous = loc.CurrentLanguage;
        var view = new SpiralFeatureControl();
        var host = new Window { Content = view };
        try
        {
            host.Show();
            var button = view.FindControl<Button>("BtnOpenSpiralFolder")!;
            var header = Assert.IsType<Grid>(button.Parent);
            foreach (var language in new[] { "en", "de" })
            {
                loc.SetLanguage(language);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(loc.Get("tooltip_spiral_library"), ToolTip.GetTip(header));
                Assert.Equal(loc.Get("btn_spiral_open_folder"), button.Content is TextBlock text ? text.Text : button.Content as string);
            }
        }
        finally
        {
            host.Close();
            loc.SetLanguage(previous);
            Dispatcher.UIThread.RunJobs();
        }
        return Task.CompletedTask;
    });
}
