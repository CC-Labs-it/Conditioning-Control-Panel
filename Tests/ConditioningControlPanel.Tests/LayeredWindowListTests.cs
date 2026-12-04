using System;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Services;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// ccp-bugs #1823: the hang report lists this process's visible layered top-level windows (class,
/// size, title read without a window message), since the wedge sits in a layered window's resize.
/// </summary>
public class LayeredWindowListTests
{
    [Fact]
    public void Rows_print_class_size_and_title()
    {
        var text = LayeredWindowList.Format(new[]
        {
            new LayeredWindowList.Row("HwndWrapper[ConditioningControlPanel;;abc]", 1920, 1080, "Flash"),
            new LayeredWindowList.Row("HwndWrapper[ConditioningControlPanel;;def]", 300, 200, ""),
        });
        var lines = text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("layered windows (visible, top-level, this process): 2", lines[0]);
        Assert.Equal("  HwndWrapper[ConditioningControlPanel;;abc]  1920x1080  \"Flash\"", lines[1]);
        Assert.Equal("  HwndWrapper[ConditioningControlPanel;;def]  300x200  \"\"", lines[2]);
        Assert.Equal(3, lines.Length);
    }

    [Fact]
    public void No_layered_windows_says_none()
    {
        var text = LayeredWindowList.Format(Array.Empty<LayeredWindowList.Row>());
        Assert.Contains(": 0", text);
        Assert.Contains("  (none)", text);
    }

    [Fact]
    public void A_title_stays_on_one_line_and_is_capped()
    {
        var title = "two\r\nlines \"quoted\"" + new string('x', 200);
        var text = LayeredWindowList.Format(new[] { new LayeredWindowList.Row("C", 1, 1, title) });
        var row = text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)[1];
        Assert.DoesNotContain('\r', row);
        Assert.DoesNotContain('\n', row);
        Assert.Contains("two  lines 'quoted'", row);
        Assert.EndsWith("...\"", row);
        Assert.True(row.Length < LayeredWindowList.MaxTitleChars + 20);
    }

    [Fact]
    public void A_long_list_is_cut_with_a_count()
    {
        var rows = Enumerable.Range(0, LayeredWindowList.MaxRows + 7)
            .Select(i => new LayeredWindowList.Row("C" + i, i, i, "t")).ToArray();
        var lines = LayeredWindowList.Format(rows).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(1 + LayeredWindowList.MaxRows + 1, lines.Length);
        Assert.Equal("  ... and 7 more", lines[^1]);
    }

    [Fact]
    public void Capture_runs_off_any_dispatcher_and_returns_rows()
        => Assert.NotNull(LayeredWindowList.Capture());   // a test host has no layered windows; it must not throw

    [Fact]
    public void The_capture_uses_no_api_that_sends_a_window_message()
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "ConditioningControlPanel", "Services", "UI", "LayeredWindowList.cs"));
        var code = string.Join("\n", src.Split('\n').Where(l => !l.TrimStart().StartsWith("///") && !l.TrimStart().StartsWith("//")));
        Assert.DoesNotContain("SendMessage", code);
        Assert.DoesNotContain(" GetWindowText(", code);
        Assert.DoesNotContain("GetWindowTextW", code);
        Assert.Contains("InternalGetWindowText", code);

        var watchdog = File.ReadAllText(Path.Combine(RepoRoot(), "ConditioningControlPanel", "Services", "UI", "UiHangWatchdog.cs"));
        Assert.Contains("LayeredWindowList.Format(LayeredWindowList.Capture())", watchdog);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "ConditioningControlPanel", "Resources")))
            dir = dir.Parent;
        Assert.True(dir != null, "could not locate the repo root");
        return dir!.FullName;
    }
}
