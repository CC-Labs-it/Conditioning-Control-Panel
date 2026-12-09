using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class LayeredAudioWindowPickerTests
{
    /// <summary>Unread-list read of LayeredAudioWindow (WPF LayeredAudioWindow.xaml.cs:236): the picker's two
    /// filters read "Audio Files" and "All Files", as the WPF English literals.</summary>
    [Fact]
    public void TheAddFilePickerNamesItsFiltersAsWpf()
    {
        var types = LayeredAudioWindow.PickerTypes();
        Assert.Equal(new[] { "Audio Files", "All Files" }, new[] { types[0].Name, types[1].Name });
        Assert.Equal(new[] { "*.mp3", "*.wav", "*.ogg", "*.flac", "*.m4a", "*.aac", "*.wma" }, types[0].Patterns);
        Assert.Equal(new[] { "*.*" }, types[1].Patterns);
    }
}
