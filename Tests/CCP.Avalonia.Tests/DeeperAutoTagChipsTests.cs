using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services.Deeper;
using Xunit;
using IconKind = FluentIcons.Common.Symbol;

namespace CCP.Avalonia.Tests;

/// <summary>The Deeper library row's auto-tag chips as WPF 7.4.5 draws them (MainWindow.DeeperHub.cs:203-221): the
/// localised name on each tag's own house chip colour, TextLight words. Still to CCP_TEST_EVIDENCE_DIR.</summary>
public sealed class DeeperAutoTagChipsTests
{
    [Fact]
    public Task Each_tag_reads_its_localised_name_on_its_own_chip_colour() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        AmbientBeatLoopsTests.Setup();
        var app = global::Avalonia.Application.Current!;
        IBrush Res(string key) { Assert.True(app.TryGetResource(key, app.ActualThemeVariant, out var v), key); return (IBrush)v!; }

        var haptics = DeeperTabViewModel.AutoTag(EnhancementAutoTagger.TagHaptics);
        var webcam = DeeperTabViewModel.AutoTag(EnhancementAutoTagger.TagWebcam);
        var other = DeeperTabViewModel.AutoTag("vr");
        Assert.Equal(Loc.Get("deeper_library_autotag_haptics"), haptics.Label);
        Assert.Equal(Loc.Get("deeper_library_autotag_webcam"), webcam.Label);
        Assert.Equal("Haptics", haptics.Label);
        Assert.Equal("Webcam", webcam.Label);
        Assert.Equal("vr", other.Label);
        Assert.Same(Res("DeeperHubHapticsChipBgBrush"), haptics.Background);
        Assert.Same(Res("DeeperHubWebcamChipBgBrush"), webcam.Background);
        Assert.Same(Res("DeeperAccentTransparent20Brush"), other.Background);
        Assert.NotEqual(((ISolidColorBrush)haptics.Background).Color, ((ISolidColorBrush)webcam.Background).Color);
        Assert.All(new[] { haptics, webcam, other }, t => Assert.Same(Res("TextLightBrush"), t.Foreground));
        Assert.Equal(IconKind.PhoneVibrate, haptics.Glyph);
        Assert.Equal(IconKind.Camera, webcam.Glyph);
        Assert.Equal(IconKind.Circle, other.Glyph);
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_library_row_shows_the_chips() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        AmbientBeatLoopsTests.Setup();
        Directory.CreateDirectory(DeeperLocalLibrary.DefaultFolder);
        var path = Path.Combine(DeeperLocalLibrary.DefaultFolder, $"autotag-{Guid.NewGuid():N}.ccpenh.json");
        var e = new Enhancement { MediaType = MediaTypes.Audio, MediaSource = "/tmp/none.mp3" };
        e.Metadata.Name = "Tagged session";
        e.Metadata.Creator = "j6";
        e.Metadata.AutoTags.Add(EnhancementAutoTagger.TagHaptics);
        e.Metadata.AutoTags.Add(EnhancementAutoTagger.TagWebcam);
        File.WriteAllText(path, EnhancementSerializer.Save(e));
        var view = new DeeperTabView();
        var host = new Window { Width = 1100, Height = 700, Content = view };
        try
        {
            host.Show();
            var model = view.DataContext as DeeperTabViewModel ?? new DeeperTabViewModel();
            view.DataContext = model;
            // other test files can leave rows in the shared library folder: search this one onto the screen
            model.SetSearch("Tagged session");
            model.ReloadLibrary();
            Dispatcher.UIThread.RunJobs();
            var row = model.FilteredEntries.Single(r => DeeperTabViewModel.PathsEqual(r.Entry.FilePath, path));
            Assert.Equal(new[] { "Haptics", "Webcam" }, row.Tags.Select(t => t.Label));
            host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } dir)
            {
                Directory.CreateDirectory(dir);
                HeadlessRendering.RenderLiveTree(host);
                using var frame = host.CaptureRenderedFrame();
                frame?.Save(Path.Combine(dir, "deeper-library-autotag-chips.png"));
            }
            var chips = view.GetVisualDescendants().OfType<TextBlock>().Where(t => t.DataContext is DeeperAutoTagVm).ToList();
            Assert.Equal(new[] { "Haptics", "Webcam" }, chips.Select(t => t.Text));
            Assert.All(chips, t => Assert.True(t.IsEffectivelyVisible));
        }
        finally { host.Close(); File.Delete(path); }
        return Task.CompletedTask;
    });
}
