using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Video;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Port of WPF 7.4.7 <c>MinFillFullScreenOnlyTests</c> (ccp-bugs #1813): "Loop short videos" and "Fill the minimum
/// with other videos" are skipped on purpose for floating windows, and the options page says so. A note under each
/// row reads "full screen only", and both rows grey out while Floating is the pick. Playback is unchanged.
/// </summary>
public sealed class MinFillFullScreenOnlyTests
{
    private static void EnsureApp()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_rows_are_editable_exactly_when_the_loop_can_apply(bool floating)
    {
        Assert.Equal(!floating, MandatoryVideoPresentation.MinFillEditable(floating));
        Assert.Equal(MandatoryVideoPresentation.MinFillEditable(floating),
            VideoMinLoop.Applies(enabled: true, minSeconds: 60, floating: floating));
    }

    [Fact]
    public void Floating_still_skips_both_at_playback()
    {
        Assert.True(VideoMinLoop.FilterDropsShortClip(loopEnabled: true, minSeconds: 60, floating: true, clipSeconds: 20));
        Assert.False(VideoMinLoop.FilterDropsShortClip(loopEnabled: true, minSeconds: 60, floating: false, clipSeconds: 20));
    }

    [Fact]
    public void The_page_shows_the_note_under_both_rows_and_greys_them_while_floating_in_the_markup()
    {
        var xaml = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "Views", "Features", "VideoFeatureControl.axaml"));
        var code = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "Views", "Features", "VideoFeatureControl.axaml.cs"));

        var loopRow = xaml.IndexOf("x:Name=\"RowVideoLoopShort\"", StringComparison.Ordinal);
        var loopNote = xaml.IndexOf("x:Name=\"TxtVideoLoopShortNote\"", StringComparison.Ordinal);
        var fillRow = xaml.IndexOf("x:Name=\"RowVideoFillShort\"", StringComparison.Ordinal);
        var fillNote = xaml.IndexOf("x:Name=\"TxtVideoFillShortNote\"", StringComparison.Ordinal);
        Assert.True(loopRow >= 0 && loopNote > loopRow && fillRow > loopNote && fillNote > fillRow);
        Assert.Equal(2, Count(xaml, "{loc:Str video_minfill_floating_note}"));
        foreach (var name in new[] { "TxtVideoLoopShortNote", "TxtVideoFillShortNote" })
        {
            Assert.DoesNotContain(name + ".IsVisible", code);
            var at = xaml.IndexOf("x:Name=\"" + name + "\"", StringComparison.Ordinal);
            var tag = xaml[at..xaml.IndexOf("/>", at, StringComparison.Ordinal)];
            Assert.DoesNotContain("IsVisible=", tag);
        }

        Assert.Contains("RowVideoLoopShort.IsEnabled = RowVideoFillShort.IsEnabled = minFillEditable;", code);
        Assert.Contains("RowVideoLoopShort.Opacity = RowVideoFillShort.Opacity = minFillEditable ? 1.0 : 0.5;", code);
        Assert.DoesNotContain("MandatoryVideoLoopShortClips = false", code);
        Assert.DoesNotContain("MandatoryVideoFillShortWithOthers = false", code);
    }

    [Fact]
    public async Task Floating_greys_both_rows_and_never_writes_either_setting()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            EnsureApp();
            var s = CoreSettings.Current;
            var (savedFloat, savedLoop, savedFill) = (s.MandatoryVideoFloating, s.MandatoryVideoLoopShortClips, s.MandatoryVideoFillShortWithOthers);
            s.MandatoryVideoFloating = false;
            s.MandatoryVideoLoopShortClips = true;
            s.MandatoryVideoFillShortWithOthers = true;
            var card = new VideoFeatureControl();
            var host = new Window { Content = card };
            host.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                var loop = card.FindControl<Grid>("RowVideoLoopShort")!;
                var fill = card.FindControl<Grid>("RowVideoFillShort")!;
                var loopNote = card.FindControl<TextBlock>("TxtVideoLoopShortNote")!;
                var fillNote = card.FindControl<TextBlock>("TxtVideoFillShortNote")!;
                Assert.True(loop.IsEnabled && fill.IsEnabled);
                Assert.Equal(1.0, loop.Opacity);
                Assert.True(loopNote.IsVisible && fillNote.IsVisible, "the note is always shown");
                Assert.Equal(Loc.Get("video_minfill_floating_note"), loopNote.Text);

                var cmb = card.FindControl<ComboBox>("CmbAppearance")!;
                cmb.SelectedIndex = 1;
                Dispatcher.UIThread.RunJobs();
                Assert.True(s.MandatoryVideoFloating);
                Assert.False(loop.IsEnabled);
                Assert.False(fill.IsEnabled);
                Assert.Equal(0.5, loop.Opacity);
                Assert.Equal(0.5, fill.Opacity);
                Assert.True(loopNote.IsVisible && fillNote.IsVisible);
                Assert.True(s.MandatoryVideoLoopShortClips && s.MandatoryVideoFillShortWithOthers, "view only");

                cmb.SelectedIndex = 0;
                Dispatcher.UIThread.RunJobs();
                Assert.True(loop.IsEnabled && fill.IsEnabled);
                Assert.Equal(1.0, fill.Opacity);
            }
            finally
            {
                host.Close();
                (s.MandatoryVideoFloating, s.MandatoryVideoLoopShortClips, s.MandatoryVideoFillShortWithOthers) = (savedFloat, savedLoop, savedFill);
            }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void Every_language_has_the_note()
    {
        var files = Directory.GetFiles(Path.Combine(RepoRoot(), "CCP.Core", "Localization", "Languages"), "*.json");
        Assert.Equal(10, files.Length);
        foreach (var file in files)
        {
            var bytes = File.ReadAllBytes(file);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, file + " has a BOM");
            using var doc = JsonDocument.Parse(bytes);
            Assert.True(doc.RootElement.TryGetProperty("video_minfill_floating_note", out var v), file);
            var value = v.GetString();
            Assert.False(string.IsNullOrWhiteSpace(value), file);
            Assert.DoesNotContain("—", value);
            Assert.DoesNotContain("!", value);
        }
    }

    private static int Count(string text, string what)
    {
        var n = 0;
        for (var at = text.IndexOf(what, StringComparison.Ordinal); at >= 0; at = text.IndexOf(what, at + what.Length, StringComparison.Ordinal)) n++;
        return n;
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
