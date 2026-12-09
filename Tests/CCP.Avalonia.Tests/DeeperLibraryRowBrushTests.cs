using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Media;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services.Deeper;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF MainWindow.DeeperHub.cs:199-201, 235 and 273-294: a library row's type badge sits on the theme's
/// DeeperHubAudioBadgeBgBrush / DeeperHubVideoBadgeBgBrush (#40FF69B4 / #407B5CFF), and the media-source glyph is the
/// Deeper accent (#7B5CFF) for a URL or a present file and TextMutedBrush for a missing one.</summary>
public sealed class DeeperLibraryRowBrushTests
{
    private static DeeperLibraryRowVm Row(EnhancementLibraryEntry entry) =>
        (DeeperLibraryRowVm)typeof(DeeperTabViewModel).GetMethod("BuildRow", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, new object[] { entry })!;

    private static Color ColorOf(IBrush brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

    [Fact]
    public Task RowBadgeAndSourceGlyphUseWpfsThemeBrushes() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        AmbientBeatLoopsTests.Setup();
        var present = Path.Combine(Path.GetTempPath(), $"deeper-row-{Guid.NewGuid():N}.mp3");
        File.WriteAllBytes(present, new byte[4]);
        try
        {
            var audio = Row(new EnhancementLibraryEntry { Name = "a", MediaType = MediaTypes.Audio, MediaSource = present });
            Assert.Equal(Color.Parse("#40FF69B4"), ColorOf(audio.MediaTypeBadgeBg));
            Assert.Equal(Color.Parse("#7B5CFF"), ColorOf(audio.MediaSourceBrush));

            var url = Row(new EnhancementLibraryEntry { Name = "u", MediaType = MediaTypes.Video, MediaSource = "https://hypnotube.com/video/x" });
            Assert.Equal(Color.Parse("#407B5CFF"), ColorOf(url.MediaTypeBadgeBg));
            Assert.Equal(Color.Parse("#7B5CFF"), ColorOf(url.MediaSourceBrush));

            var missing = Row(new EnhancementLibraryEntry { Name = "m", MediaType = MediaTypes.Video, MediaSource = present + ".gone.mp4" });
            Assert.Equal(Color.Parse("#A7A7C1"), ColorOf(missing.MediaSourceBrush));
        }
        finally { File.Delete(present); }
        return Task.CompletedTask;
    });
}
