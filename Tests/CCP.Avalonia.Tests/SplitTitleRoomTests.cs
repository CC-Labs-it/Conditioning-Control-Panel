using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Features;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF Features/SplitFeatureCard.xaml.cs:166-177 RestRoom and :690-698 CapGrownTitle: a resting half's name
/// ends in an ellipsis before the seam (the pill sits 27 px in, the seam has come that far across), and a V2 corner
/// takes its room from both the resting and the grown cap. Before z9 this head left a resting name uncapped, so a
/// long localised title ran on under the half's diagonal clip and was cut mid-letter.</summary>
public sealed class SplitTitleRoomTests
{
    private const string LongTitle = "Bewusstseinslöschung und noch viel mehr";

    [Fact]
    public Task ARestingTitleEndsBeforeTheSeamAndACornerTakesItsRoom() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var card = new SplitFeatureCard { TitleA = LongTitle, TitleB = LongTitle };
        var window = new Window { Width = 260, Height = 180, Content = card, Background = Brushes.Black };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var root = card.FindControl<Grid>("ContentRoot")!;
            var a = card.FindControl<TextBlock>("TxtTitleA")!;
            var b = card.FindControl<TextBlock>("TxtTitleB")!;
            double w = root.Bounds.Width, h = root.Bounds.Height;
            Assert.True(w > 0 && h > 0);

            double rest = Math.Max(30, w * (1 - 27 / h) - 8 - 19);
            Assert.Equal(rest, a.MaxWidth, 3);
            Assert.Equal(rest, b.MaxWidth, 3);
            Assert.True(a.Bounds.Width <= rest + 0.5, $"the resting name is {a.Bounds.Width} wide, room {rest}");
            Save(window, "split-title-rest");

            card.SuperA = "Vortex";
            Dispatcher.UIThread.RunJobs();
            if (card.CornerA != null)
            {
                double inset = global::ConditioningControlPanel.Avalonia.Controls.Super.SuperCorner.Leg + 2;
                Assert.Equal(Math.Max(30, w * (1 - 27 / h) - inset - 19), a.MaxWidth, 3);
                Assert.Equal(rest, b.MaxWidth, 3);   // half B has no corner
                Save(window, "split-title-rest-corner");
            }

            // A resize re-caps (WPF OnContentSizeChanged).
            window.Width = 340;
            Dispatcher.UIThread.RunJobs();
            double w2 = root.Bounds.Width, h2 = root.Bounds.Height;
            Assert.NotEqual(w, w2);
            Assert.Equal(Math.Max(30, w2 * (1 - 27 / h2) - 8 - 19), b.MaxWidth, 3);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    private static void Save(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        using var frame = window.CaptureRenderedFrame();
        frame?.Save(Path.Combine(dir, name + ".png"));
    }
}
