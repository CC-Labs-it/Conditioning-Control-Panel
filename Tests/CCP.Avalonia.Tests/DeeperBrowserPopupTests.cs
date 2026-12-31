using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using ConditioningControlPanel.Models.Deeper;
using Xunit;

namespace CCP.Avalonia.Tests;

// WPF 7.4.3 (5afdd4a8d8): the Deeper editor preview and the player swallow every popup.
public class DeeperBrowserPopupTests
{
    private static void Setup()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    [Fact]
    public Task PlayerAndEditorSwallowPopups() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var player = new EnhancementPlayerWindow(null, null);
        var editor = new DeeperEditorWindow(new Enhancement { MediaSource = "*" }, null);
        try
        {
            Assert.True(player.FindControl<WebHost>("VideoBrowser")!.SuppressNewWindows);
            Assert.True(editor.FindControl<WebHost>("BrowserPreview")!.SuppressNewWindows);
        }
        finally { player.Close(); editor.Close(); }
        return Task.CompletedTask;
    });
}
