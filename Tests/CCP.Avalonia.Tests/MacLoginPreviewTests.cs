using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;
using State = ConditioningControlPanel.Avalonia.Platform.MacLoginItem.State;

namespace CCP.Avalonia.Tests;

// Only a test control, with no connection to the system preferences service.
public sealed class MacLoginPreviewTests
{
    [Fact]
    public void ShowAllThreeToggleStates() => AvaloniaTestDispatcher.Run(() =>
    {
        ChatThresholdLinksTests.Setup();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 28 };
        var surface = new Border
        {
            [!Border.BackgroundProperty] = new DynamicResourceExtension("DarkerBgBrush"),
            Padding = new Thickness(22), Child = row
        };
        foreach (var state in new[] { State.Off, State.RequiresApproval, State.Enabled })
        {
            var toggle = new CheckBox
            {
                [!CheckBox.ThemeProperty] = new DynamicResourceExtension("ToggleStyle"),
                IsChecked = MacLoginItem.Checked(state), VerticalAlignment = VerticalAlignment.Center
            };
            MacLoginItem.ShowPendingPosition(toggle);
            row.Children.Add(toggle);
        }
        var host = new Window { Width = 232, Height = 68, Content = surface };
        try
        {
            host.Show();
            HeadlessRendering.RenderLiveTree(host);
            var positions = surface.GetVisualDescendants().OfType<Border>().Where(t => t.Name == "thumb").ToArray();
            Assert.Equal(3, positions.Length);
            Assert.Equal(14, positions[1].Margin.Left);
            var path = Environment.GetEnvironmentVariable("CCP_LOGIN_RENDER")!;
            Assert.True(Path.IsPathFullyQualified(path));
            using var image = new RenderTargetBitmap(new PixelSize(696, 204), new Vector(288, 288));
            image.Render(surface);
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            image.Save(file);
        }
        finally { host.Close(); }
    });
}
