using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Media;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c36 #12-#14: the Programs intro card against WPF Windows/ProgramsIntroPopup.xaml(.cs).</summary>
public sealed class ProgramsIntroPopupTests
{
    private static void EnsureAvalonia()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static Color Ink(TextBlock t) => ((ISolidColorBrush)t.Foreground!).Color;

    [Fact]
    public void CardAndCopyCarryWpfsNumbers() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureAvalonia();
        var popup = new ProgramsIntroPopup();
        try
        {
            var card = (Border)popup.Content!;
            Assert.Equal(Color.Parse("#FF151528"), ((ISolidColorBrush)card.Background!).Color);   // WPF xaml:16
            var texts = popup.GetLogicalDescendants().OfType<TextBlock>().ToList();

            var tagline = texts.Single(t => t.Text == "Multi-day arcs, not one-off sessions.");   // WPF xaml:112
            Assert.Equal(Color.Parse("#FFE4E4F0"), Ink(tagline));
            Assert.Equal(14, tagline.FontSize);
            Assert.Equal(21, tagline.LineHeight);

            var bullets = texts.Where(t => t.FontSize > 9 && t.TextWrapping == TextWrapping.Wrap && Grid.GetColumn(t) == 1
                                           && t.Parent is Grid).ToList();   // WPF xaml:127-170
            Assert.Equal(4, bullets.Count);
            Assert.All(bullets, b => { Assert.Equal(15, b.FontSize); Assert.Equal(23, b.LineHeight); });

            var footer = texts.Single(t => t.Text!.StartsWith("Pick one to begin."));   // WPF xaml:174
            Assert.Equal(Color.Parse("#FFC9C9DC"), Ink(footer));
            Assert.Equal(13, footer.FontSize);
            Assert.Equal(18, footer.LineHeight);
            if (System.Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } evidence)
            {
                System.IO.Directory.CreateDirectory(evidence);
                popup.Show();
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                using var frame = popup.CaptureRenderedFrame();
                frame?.Save(System.IO.Path.Combine(evidence, "c36-12-programs-intro.png"));
            }
        }
        finally { popup.Close(); }
    });

    /// <summary>#14 WPF PickFeaturedProgram (xaml.cs:135-158) reads the live service library first.</summary>
    [Fact]
    public void FeaturedProgramComesFromTheLiveLibrary() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureAvalonia();
        var old = ConditioningControlPanel.Avalonia.App.Programs;
        var dir = System.IO.Directory.CreateTempSubdirectory("ccp-intro-c36-").FullName;
        try
        {
            var svc = ConditioningControlPanel.Avalonia.App.Programs =
                new ConditioningControlPanel.Services.Program.ProgramService(System.IO.Path.Combine(dir, "programs.json"), readOnly: true);
            var featured = ProgramsIntroPopup.PickFeaturedProgram();
            Assert.NotNull(featured);
            Assert.Contains(featured!, svc.Library);   // the same instance, not a fresh built-in copy
        }
        finally
        {
            ConditioningControlPanel.Avalonia.App.Programs?.Dispose();
            ConditioningControlPanel.Avalonia.App.Programs = old;
            System.IO.Directory.Delete(dir, true);
        }
    });
}
