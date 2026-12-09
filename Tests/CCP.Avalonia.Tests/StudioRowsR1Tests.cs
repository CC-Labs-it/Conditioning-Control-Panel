using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls.Rows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Avalonia.Views.Features;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Readable Rows on the six Studio pages of lane R1 (parity push 2026-12-09): each page reads as its WPF
/// 7.4.5 twin, every option row a <see cref="RowLabel"/> with an emblem in the shared label column, and no
/// pre-7.4 hand-styled label (13 px SemiBold TextBlock) is left in an option row. With
/// CCP_TEST_EVIDENCE_DIR set, each page is also drawn whole at 1100 px wide for the eye check.
/// </summary>
public sealed class StudioRowsR1Tests
{
    private static void Boot()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont()
                .With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                .ConfigureFonts(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
    }

    private static UserControl Make(string page) => page switch
    {
        "Flash" => new FlashFeatureControl(),
        "Visuals" => new VisualsFeatureControl(),
        "BubblePop" => new BubblePopFeatureControl(),
        "BubbleCount" => new BubbleCountFeatureControl(),
        "BouncingText" => new BouncingTextFeatureControl(),
        "Subliminal" => new SubliminalFeatureControl(),
        _ => throw new ArgumentOutOfRangeException(nameof(page)),
    };

    /// <summary>WPF 7.4.5 Features/FlashFeatureControl.xaml:42-50: the hero pill holds the Enable label and toggle
    /// and nothing else; WPF has no button that fires one flash by hand on this page.</summary>
    [Fact]
    public Task Flash_hero_pill_has_no_test_button_as_WPF() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Boot();
        var view = new FlashFeatureControl();
        var window = new Window { Width = 1100, Height = 780, Content = view };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(view.FindControl<Button>("BtnTestFlash"));
            var pill = Assert.IsType<StackPanel>(view.FindControl<CheckBox>("ChkEnable")!.Parent);
            Assert.Equal(2, pill.Children.Count);
            Assert.IsType<TextBlock>(pill.Children[0]);
            Assert.Empty(view.GetLogicalDescendants().OfType<Button>()
                .Where(b => b.GetLogicalDescendants().OfType<global::ConditioningControlPanel.Avalonia.Controls.IconLabel>().Any(l => l.Key == "btn_test_2")));
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    /// <summary>The page's option rows as WPF 7.4.5 writes them (RowLabels in the page's own markup).</summary>
    [Theory]
    [InlineData("Flash", 26, "flash")]
    [InlineData("Visuals", 6, "flash")]
    [InlineData("BubblePop", 21, "bubbles")]
    [InlineData("BubbleCount", 4, "bubblecount")]
    [InlineData("BouncingText", 19, "bouncingtext")]
    // Subliminal: the 11 RowLabels of WPF Features/SubliminalFeatureControl.xaml plus the 6 of the Afterglow options
    // box it hosts in the gold box (:270 <ctl:AfterglowOptionsBox/>, Controls/Super/AfterglowOptionsBox.xaml:42-115).
    [InlineData("Subliminal", 17, "subliminal")]
    public Task Page_reads_as_its_WPF_rows(string page, int rowLabels, string scene) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Boot();
        var view = Make(page);
        var window = new Window { Width = 1100, Height = 780, Content = view };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var labels = view.GetLogicalDescendants().OfType<RowLabel>().ToList();
            Assert.Equal(rowLabels, labels.Count);
            Assert.All(labels, l => Assert.NotNull(l.Emblem));
            Assert.All(labels, l => Assert.False(string.IsNullOrWhiteSpace(l.ShownText), "a row label drew no text"));

            // No pre-7.4 label left: a 13 px SemiBold TextBlock sitting directly in an option row grid.
            var oldLabels = view.GetLogicalDescendants().OfType<TextBlock>()
                .Where(t => t.Parent is Grid g && g.MinHeight >= 46 && t.FontSize == 13 && t.FontWeight == global::Avalonia.Media.FontWeight.SemiBold)
                .Select(t => t.Text).ToList();
            Assert.Empty(oldLabels);

            // The side card is the Live Preview frame, on the scene WPF 7.4.5 names for this page.
            var preview = Assert.IsType<global::ConditioningControlPanel.Controls.Preview.EffectPreview>(view.FindControl<Border>("SideArt")!.Child);
            Assert.Equal(scene, preview.Scene);

            if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } evidence)
            {
                Directory.CreateDirectory(evidence);
                view.Measure(new Size(1100, double.PositiveInfinity));
                window.Height = Math.Max(400, Math.Ceiling(view.DesiredSize.Height));
                Dispatcher.UIThread.RunJobs();
                Dispatcher.UIThread.RunJobs();
                using var frame = window.CaptureRenderedFrame();
                frame?.Save(Path.Combine(evidence, $"{page}FeatureControl.png"));
            }
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });
}
