using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit d8 A3: the Spiral card's two action buttons read as WPF's, with a plain hyphen
/// (Features/SpiralFeatureControl.xaml:147 and :155), not an em dash. The leading emoji in WPF's
/// Content is drawn as the Fluent icon beside the text here (decision 2026-10-10).</summary>
public sealed class SpiralCardButtonTextTests
{
    [Fact]
    public Task Loom_and_corner_gif_buttons_read_as_wpf() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();

        var wpf = File.ReadAllText(Path.Combine(ConditioningControlPanel.Tests.SourceRoots.RepoRoot,
            "ConditioningControlPanel", "Features", "SpiralFeatureControl.xaml"));
        string WpfText(string name)
        {
            var m = Regex.Match(wpf, "x:Name=\"" + name + "\"\\s+Content=\"[^ ]+ ([^\"]+)\"");
            Assert.True(m.Success, name);
            return m.Groups[1].Value;
        }
        Assert.Equal("THE LOOM - weave your own spiral", WpfText("BtnOpenLoom"));
        Assert.Equal("CORNER GIFs - pin a GIF to a screen corner", WpfText("BtnCornerGifs"));

        var card = new SpiralFeatureControl();
        var host = new Window { Content = card, Width = 720, Height = 1100 };
        host.Show();
        try
        {
            var loom = card.FindControl<Button>("BtnOpenLoom")!;
            var loomText = loom.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).Where(t => !string.IsNullOrEmpty(t));
            Assert.Contains(WpfText("BtnOpenLoom"), loomText);
            var gifs = card.FindControl<Button>("BtnCornerGifs")!;
            var gifLabel = gifs.GetVisualDescendants().OfType<global::ConditioningControlPanel.Avalonia.Controls.IconLabel>().Single();
            Assert.Equal(WpfText("BtnCornerGifs"), gifLabel.Text);

            if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } evidence)
            {
                Directory.CreateDirectory(evidence);
                loom.BringIntoView();
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                using var frame = host.CaptureRenderedFrame();
                frame?.Save(Path.Combine(evidence, "SpiralCard-loom-corner-gif-buttons.png"));
            }
        }
        finally { host.Close(); }
        return Task.CompletedTask;
    });
}
