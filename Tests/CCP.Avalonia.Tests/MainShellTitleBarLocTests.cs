using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class MainShellTitleBarLocTests
{
    [Fact]
    public void ShellPillLabelsAndTooltipsUseGerman()
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();

            var loc = LocalizationManager.Instance;
            var previous = loc.CurrentLanguage;
            var shell = new MainShellWindow();
            try
            {
                shell.Show();
                loc.SetLanguage("de");
                Dispatcher.UIThread.RunJobs();

                string? PillLabel(string name)
                {
                    var pill = shell.FindControl<Border>(name)!;
                    var children = Assert.IsType<StackPanel>(pill.Child).Children;
                    return Assert.Single(children.OfType<TextBlock>()).Text;
                }

                object? Tip(string name) => ToolTip.GetTip(shell.FindControl<Control>(name)!);

                Assert.Multiple(
                    () => Assert.Equal(Loc.Get("titlebar_takeover_label"), PillLabel("TakeoverActivePill")),
                    () => Assert.Equal(Loc.Get("titlebar_takeover_tip"), Tip("TakeoverActivePill")),
                    () => Assert.Equal(Loc.Get("titlebar_mic_label"), PillLabel("MicActivePill")),
                    () => Assert.Equal(Loc.Get("titlebar_mic_tip"), Tip("MicActivePill")),
                    () => Assert.Equal(Loc.Get("titlebar_camera_label"), PillLabel("WebcamActivePill")),
                    () => Assert.Equal(Loc.Get("titlebar_camera_tip"), Tip("WebcamActivePill")),
                    () => Assert.Equal(Loc.Get("titlebar_minimize_tip"), Tip("BtnMinimize")),
                    () => Assert.Equal(Loc.Get("titlebar_maximize_tip"), Tip("BtnMaximize")),
                    () => Assert.Equal(Loc.Get("titlebar_close_tip"), Tip("BtnClose")),
                    () => Assert.Equal(Loc.Get("tooltip_start_options"), Tip("BtnStartMenu")));
            }
            finally
            {
                shell.Close();
                loc.SetLanguage(previous);
            }
        });
    }
}
