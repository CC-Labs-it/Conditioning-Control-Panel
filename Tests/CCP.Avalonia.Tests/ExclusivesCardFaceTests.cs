using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Audit c33 item 6. WPF MainWindow.Exclusives.cs:585-593 draws a card title in Fredoka 15 SemiBold and :458-464 a
/// group header title in Fredoka 22 SemiBold. With CCP_TEST_EVIDENCE_DIR set, the shelf is drawn for the eye check.
/// </summary>
public sealed class ExclusivesCardFaceTests
{
    [Fact]
    public Task Card_titles_and_group_titles_wear_Fredoka() => WithVault(view =>
    {
        var texts = view.GetVisualDescendants().OfType<TextBlock>().ToList();
        var cards = texts.Where(t => t.Name == "CardTitle").ToList();
        var groups = texts.Where(t => t.Name == "GroupTitle").ToList();
        Assert.NotEmpty(cards);
        Assert.Equal(3, groups.Count);
        Assert.All(cards, t =>
        {
            Assert.Equal(new[] { "Fredoka", "Segoe UI" }, t.FontFamily.FamilyNames);
            Assert.Equal(15, t.FontSize);
            Assert.Equal(FontWeight.SemiBold, t.FontWeight);
        });
        Assert.All(groups, t =>
        {
            Assert.Equal(new[] { "Fredoka", "Segoe UI" }, t.FontFamily.FamilyNames);
            Assert.Equal(22, t.FontSize);
            Assert.Equal(FontWeight.SemiBold, t.FontWeight);
        });
        if (System.Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } evidence)
        {
            System.IO.Directory.CreateDirectory(evidence);
            view.FindControl<ItemsControl>("ExclusivesShelf")!.BringIntoView();
            Dispatcher.UIThread.RunJobs();
            using var frame = ((Window)TopLevel.GetTopLevel(view)!).CaptureRenderedFrame();
            frame?.Save(System.IO.Path.Combine(evidence, "Exclusives-shelf.png"));
        }
    });

    internal static Task WithVault(System.Action<ExclusivesTabView> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureAvalonia();
        var view = new ExclusivesTabView { Width = 1400, Height = 900 };
        var host = new Window { Width = 1400, Height = 900, Content = view };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            body(view);
        }
        finally { host.Close(); }
        return Task.CompletedTask;
    });

    internal static void EnsureAvalonia()
    {
        if (Application.Current is not null) return;
        global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
    }
}
