using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c32 item 7: the ? help overlay lists its rows in WPF's order. WPF MainWindow.xaml:2979-3015 puts the
/// Prize Counter row, then Rain (shown only while RainV2Gate.On), after Avatar Companion and before the Modding guide.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class HelpOverlayOrderTests
{
    private static readonly string[] Markers =
    {
        "Click=\"BtnTutorialAwareness_Click\"",
        "Click=\"BtnTutorialAvatar_Click\"",
        "x:Name=\"BtnHelpPrizeCounter\"",
        "x:Name=\"HelpRainRow\"",
        "Click=\"BtnTutorialModding_Click\"",
    };

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    private static int[] Positions(string relative)
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot(), relative));
        return Markers.Select(m =>
        {
            var at = text.IndexOf(m, System.StringComparison.Ordinal);
            Assert.True(at >= 0, $"{m} missing from {relative}");
            Assert.Equal(-1, text.IndexOf(m, at + 1, System.StringComparison.Ordinal));
            return at;
        }).ToArray();
    }

    [Fact]
    public Task TheOpenOverlayDrawsTheRowsInThatOrder() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var language = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        var shell = new MainShellWindow();
        shell.Show();
        try
        {
            shell.FindControl<Border>("MainTutorialOverlay")!.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            var prize = shell.FindControl<Button>("BtnHelpPrizeCounter")!;
            prize.BringIntoView();
            Dispatcher.UIThread.RunJobs();
            shell.UpdateLayout();
            double Y(string name) => shell.FindControl<Button>(name)!.TranslatePoint(new Point(0, 0), shell)!.Value.Y;
            Assert.True(Y("BtnTutorialAvatar") < Y("BtnHelpPrizeCounter"));
            Assert.True(Y("BtnHelpPrizeCounter") < Y("BtnTutorialModding"));
            if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } evidence)
            {
                Directory.CreateDirectory(evidence);
                using var frame = shell.CaptureRenderedFrame();
                frame?.Save(Path.Combine(evidence, "HelpOverlay-row-order.png"));
            }
        }
        finally { shell.Close(); LocalizationManager.Instance.SetLanguage(language); }
        return Task.CompletedTask;
    });

    [Fact]
    public void PrizeCounterAndRainSitBetweenAvatarAndTheModdingGuideAsInWpf()
    {
        foreach (var file in new[] { "ConditioningControlPanel/MainWindow/MainWindow.xaml", "CCP.Avalonia/Views/Windows/MainShellWindow.axaml" })
        {
            var at = Positions(file);
            for (var i = 1; i < at.Length; i++)
                Assert.True(at[i - 1] < at[i], $"{file}: {Markers[i - 1]} must come before {Markers[i]}");
        }
    }
}
