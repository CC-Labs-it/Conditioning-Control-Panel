using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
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
            // The audio badge is the theme's own brush, and that brush is the active mod's accent at 0x40: pink on
            // the default theme. Another test that left a mod theme behind makes the accent differ (red on CI,
            // 13 December 2026, purple from a mod), and the brush keeps the accent it was first built with, so the
            // test pins the key and the 0x40 wash, never a literal colour.
            var app = global::Avalonia.Application.Current!;
            Assert.True(app.TryGetResource("DeeperHubAudioBadgeBgBrush", app.ActualThemeVariant, out var themed));
            Assert.Same(themed, audio.MediaTypeBadgeBg);
            Assert.Equal(0x40, ColorOf(audio.MediaTypeBadgeBg).A);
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

    // Still of three rows (present audio, URL video, missing video) in the real tab: C:/Projects/ccp-p9-proof/y24/.
    [Fact]
    public Task RowsRenderWithTheThemeBrushes() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        AmbientBeatLoopsTests.Setup();
        if (!Directory.Exists("C:/Projects")) return Task.CompletedTask;
        var tag = $"y24brush{Guid.NewGuid():N}"[..14];
        Directory.CreateDirectory(DeeperLocalLibrary.DefaultFolder);
        var media = Path.Combine(Path.GetTempPath(), $"{tag}.mp3");
        File.WriteAllBytes(media, new byte[4]);
        var files = new[]
        {
            (name: $"{tag} audio here", type: MediaTypes.Audio, source: media),
            (name: $"{tag} url video", type: MediaTypes.Video, source: "https://hypnotube.com/video/x"),
            (name: $"{tag} gone video", type: MediaTypes.Video, source: media + ".gone.mp4"),
        }.Select(f =>
        {
            var e = new Enhancement { MediaType = f.type, MediaSource = f.source };
            e.Metadata.Name = f.name;
            var path = Path.Combine(DeeperLocalLibrary.DefaultFolder, $"{f.name.Replace(' ', '-')}.ccpenh.json");
            File.WriteAllText(path, EnhancementSerializer.Save(e));
            return path;
        }).ToList();
        var view = new DeeperTabView();
        var host = new global::Avalonia.Controls.Window { Width = 1100, Height = 700, Content = view };
        try
        {
            host.Show();
            var model = (DeeperTabViewModel)view.DataContext!;
            model.SetSearch(tag);
            model.ReloadLibrary();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(3, model.FilteredEntries.Count);
            host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Directory.CreateDirectory("C:/Projects/ccp-p9-proof/y24");
            HeadlessRendering.RenderLiveTree(host);
            using var frame = host.CaptureRenderedFrame();
            frame?.Save("C:/Projects/ccp-p9-proof/y24/10-11-deeper-library-row-brushes.png");
        }
        finally { host.Close(); foreach (var f in files) File.Delete(f); File.Delete(media); }
        return Task.CompletedTask;
    });
}
