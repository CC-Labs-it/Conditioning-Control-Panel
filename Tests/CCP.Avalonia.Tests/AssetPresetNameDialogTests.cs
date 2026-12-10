using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>audit-c23 item 9: WPF names a new asset preset in its own small window (MainWindow.Assets.cs:1560-1631):
/// "Enter a name for this preset:", the default name pre-filled, Save before Cancel, neither a default button.</summary>
public sealed class AssetPresetNameDialogTests
{
    private static string? Text(Button b) => (b.Content as TextBlock)?.Text;

    [Fact]
    public Task SaveReturnsTheNameAndCancelReturnsNothing() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var owner = new Window();
        owner.Show();
        try
        {
            var dlg = new AssetPresetNameDialog("Save Asset Preset", "Preset 3");
            var shown = dlg.ShowDialogSafe<bool?>(owner);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Save Asset Preset", dlg.Title);
            Assert.Equal(350, dlg.Width);
            Assert.Contains(dlg.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "Enter a name for this preset:");
            Assert.Equal("Preset 3", dlg.NameBox.Text);
            Assert.Equal("Save", Text(dlg.SaveButton));
            Assert.Equal("Cancel", Text(dlg.CancelButton));
            var row = (StackPanel)dlg.SaveButton.Parent!;
            Assert.True(row.Children.IndexOf(dlg.SaveButton) < row.Children.IndexOf(dlg.CancelButton));
            Assert.False(dlg.SaveButton.IsDefault || dlg.CancelButton.IsDefault || dlg.SaveButton.IsCancel || dlg.CancelButton.IsCancel);
            dlg.NameBox.Text = "  Evening  ";
            dlg.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(await shown);
            Assert.Equal("  Evening  ", dlg.ResultText);

            var second = new AssetPresetNameDialog("t", "Preset 4");
            var again = second.ShowDialogSafe<bool?>(owner);
            Dispatcher.UIThread.RunJobs();
            second.CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(await again);
        }
        finally { owner.Close(); }
    });
}
