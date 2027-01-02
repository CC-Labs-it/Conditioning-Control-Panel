using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

// Temporary Mac capture of the actual button template. No synthetic desktop input.
public sealed class MacPanelSurvey
{
    [Fact]
    public Task InspectTrafficLights() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        ChatThresholdLinksTests.Setup();
        var rows = new StackPanel { Margin = new Thickness(18), Spacing = 6 };
        var card = new Border { Background = SolidColorBrush.Parse("#171323"), Child = rows };
        var window = new Window { Width = 112, Height = 156, Content = card };
        for (int i = 0; i < 3; i++)
        {
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            var right = new StackPanel();
            var buttons = Enumerable.Range(0, 3).Select(_ => new Button { Height = 36 }).ToArray();
            foreach (var b in buttons) right.Children.Add(b);
            Assert.True(MacPanelChrome.Arrange(left, right, buttons[0], buttons[1], buttons[2]));
            rows.Children.Add(left);
        }
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var marks = card.GetVisualDescendants().OfType<IconGlyph>().ToArray();
            Assert.Equal(9, marks.Length);
            for (var i = 0; i < marks.Length; i++)
            {
                Assert.False(marks[i].IsVisible);
                Assert.False(marks[i].IsFallback);
                marks[i].IsVisible = i >= 3;
            }
            marks[8].Kind = FluentIcons.Common.Symbol.Copy;
            window.UpdateLayout();
            using var bmp = new global::Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(448, 624), new Vector(384, 384));
            bmp.Render(card);
            var root = Environment.GetEnvironmentVariable("CCP_TRAFFIC")!;
            Assert.True(Path.IsPathFullyQualified(root));
            using var output = new FileStream(Path.Combine(root,"traffic.png"), FileMode.CreateNew);
            bmp.Save(output);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });
}
