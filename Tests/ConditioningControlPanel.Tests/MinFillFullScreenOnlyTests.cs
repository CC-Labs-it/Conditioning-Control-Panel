using System;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Services.Video;
using Newtonsoft.Json.Linq;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// ccp-bugs #1813: "Loop short videos" and "Fill the minimum with other videos" are skipped on
/// purpose for floating windows, and the options page now says so. A note under each row reads
/// "full screen only", and both rows grey out while Floating is the pick. Playback is unchanged.
/// </summary>
public class MinFillFullScreenOnlyTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_rows_are_editable_exactly_when_the_loop_can_apply(bool floating)
    {
        Assert.Equal(!floating, MandatoryVideoPresentation.MinFillEditable(floating));
        // The page and the player agree: a floating video never loops or fills.
        Assert.Equal(MandatoryVideoPresentation.MinFillEditable(floating),
            VideoMinLoop.Applies(enabled: true, minSeconds: 60, floating: floating));
    }

    [Fact]
    public void Floating_still_skips_both_at_playback()
    {
        // Unchanged behaviour, pinned here so the note stays true: a short clip under a floating
        // window is filtered like it was with both options off.
        Assert.True(VideoMinLoop.FilterDropsShortClip(loopEnabled: true, minSeconds: 60, floating: true, clipSeconds: 20));
        Assert.False(VideoMinLoop.FilterDropsShortClip(loopEnabled: true, minSeconds: 60, floating: false, clipSeconds: 20));
    }

    [Fact]
    public void The_page_shows_the_note_under_both_rows_and_greys_them_while_floating()
    {
        var xaml = Source("Features", "VideoFeatureControl.xaml");
        var code = Source("Features", "VideoFeatureControl.xaml.cs");

        var loopRow = xaml.IndexOf("x:Name=\"RowVideoLoopShort\"", StringComparison.Ordinal);
        var loopNote = xaml.IndexOf("x:Name=\"TxtVideoLoopShortNote\"", StringComparison.Ordinal);
        var fillRow = xaml.IndexOf("x:Name=\"RowVideoFillShort\"", StringComparison.Ordinal);
        var fillNote = xaml.IndexOf("x:Name=\"TxtVideoFillShortNote\"", StringComparison.Ordinal);
        Assert.True(loopRow >= 0 && loopNote > loopRow && fillRow > loopNote && fillNote > fillRow);
        Assert.Equal(2, Count(xaml, "{loc:Str video_minfill_floating_note}"));
        // The notes are always shown, so nobody has to flip to Floating to learn it.
        foreach (var name in new[] { "TxtVideoLoopShortNote", "TxtVideoFillShortNote" })
        {
            Assert.DoesNotContain(name + ".Visibility", code);
            var at = xaml.IndexOf("x:Name=\"" + name + "\"", StringComparison.Ordinal);
            var tag = xaml[at..xaml.IndexOf("/>", at, StringComparison.Ordinal)];
            Assert.DoesNotContain("Visibility=", tag);
        }

        Assert.Contains("bool minFillEditable = VideoShow.MinFillEditable(s.MandatoryVideoFloating);", code);
        Assert.Contains("RowVideoLoopShort.IsEnabled = RowVideoFillShort.IsEnabled = minFillEditable;", code);
        Assert.Contains("RowVideoLoopShort.Opacity = RowVideoFillShort.Opacity = minFillEditable ? 1.0 : 0.5;", code);
        // View only: the page never writes either setting from the floating pick.
        Assert.DoesNotContain("MandatoryVideoLoopShortClips = false", code);
        Assert.DoesNotContain("MandatoryVideoFillShortWithOthers = false", code);
    }

    [Fact]
    public void Every_language_has_the_note()
    {
        var files = Directory.GetFiles(Path.GetDirectoryName(SourceRoots.FindProductFile("Localization", "Languages", "en.json"))!, "*.json");
        Assert.Equal(10, files.Length);
        foreach (var file in files)
        {
            var bytes = File.ReadAllBytes(file);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, file + " has a BOM");
            var value = (string?)JObject.Parse(File.ReadAllText(file))["video_minfill_floating_note"];
            Assert.False(string.IsNullOrWhiteSpace(value), file);
            Assert.DoesNotContain("—", value);   // house copy: no em-dashes
            Assert.DoesNotContain("!", value);
        }
    }

    private static int Count(string text, string what)
    {
        var n = 0;
        for (var at = text.IndexOf(what, StringComparison.Ordinal); at >= 0; at = text.IndexOf(what, at + what.Length, StringComparison.Ordinal)) n++;
        return n;
    }

    private static string Source(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { RepoRoot(), "ConditioningControlPanel" }.Concat(parts).ToArray()));

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !d.GetDirectories("ConditioningControlPanel").Any(x => File.Exists(Path.Combine(x.FullName, "ConditioningControlPanel.csproj"))))
            d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
