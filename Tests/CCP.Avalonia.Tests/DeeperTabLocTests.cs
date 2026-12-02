using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class DeeperTabLocTests
{
    [Theory]
    [InlineData("de")]
    [InlineData("it")]
    public void ImportTooltipAndWebcamIntroUseSharedStrings(string language) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current == null)
            AppBuilder.Configure<ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();

        var loc = LocalizationManager.Instance;
        var previous = loc.CurrentLanguage;
        var view = new DeeperTabView();
        var host = new Window { Content = view };
        try
        {
            host.Show();
            loc.SetLanguage(language);
            Dispatcher.UIThread.RunJobs();

            var import = view.FindControl<Button>("BtnDeeperImport")!;
            var intro = view.FindControl<TextBlock>("DeeperWebcamIntro")!;
            Assert.Multiple(
                () => Assert.Equal(Loc.Get("deeper_tab_import_tooltip"), ToolTip.GetTip(import)),
                () => Assert.Equal(Loc.Get("deeper_webcam_card_intro"), intro.Text));
        }
        finally
        {
            host.Close();
            loc.SetLanguage(previous);
        }
    });
}
