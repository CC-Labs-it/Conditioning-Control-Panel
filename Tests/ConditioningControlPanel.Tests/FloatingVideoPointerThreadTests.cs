using System;
using System.IO;
using ConditioningControlPanel.Services.Video.Floating;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// ccp-bugs #1808: the floating video's mouse hook ran on the UI thread, so while a floating video was
/// up every click on the PC waited on it during a UI stall. It now runs on its own thread, and its
/// callbacks only post work to the UI thread (the hit test and every frame call run there).
/// </summary>
public class FloatingVideoPointerThreadTests
{
    private static string Pointer() => File.ReadAllText(Path.Combine(RepoRoot(), "ConditioningControlPanel",
        "Services", "Video", "Floating", "FloatingVideoPointer.cs"));

    private static string Body(string src, string from, string to)
    {
        int a = src.IndexOf(from, StringComparison.Ordinal);
        Assert.True(a >= 0, from);
        int b = src.IndexOf(to, a + from.Length, StringComparison.Ordinal);
        Assert.True(b > a, to);
        return src.Substring(a, b - a);
    }

    [Fact]
    public void The_hook_runs_on_its_own_thread()
        => Assert.Contains("new GlobalMouseHook(ownThread: true)", Pointer());

    [Fact]
    public void Hook_callbacks_only_post_to_the_ui_thread()
    {
        var src = Pointer();
        var down = Body(src, "private static bool OnDown", "private static void OnMove");
        var move = Body(src, "private static void OnMove", "private static void OnUp");
        var up = Body(src, "private static void OnUp", "private static void Down(");
        foreach (var hookSide in new[] { down, move, up })
        {
            Assert.Contains("Post(", hookSide);
            foreach (var uiOnly in new[] { "PointerDown", "PointerMove", "PointerUp", "WindowFromPoint", "Targets", "_held" })
                Assert.DoesNotContain(uiOnly, hookSide);
        }
        Assert.Contains("BeginInvoke", Body(src, "private static void Post(", "private const uint GA_ROOT"));
    }

    [Theory]
    [InlineData(10.4, 20.4, 10, 20, true)]
    [InlineData(10.6, 20.0, 10, 20, false)]
    [InlineData(10.0, 20.0, int.MinValue, int.MinValue, false)]   // after a resync: always move
    public void A_step_to_the_same_rounded_spot_needs_no_move(double x, double y, int lastX, int lastY, bool same)
        => Assert.Equal(same, FloatingVideoMoveRule.SameSpot(x, y, lastX, lastY));

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "ConditioningControlPanel", "Resources")))
            dir = dir.Parent;
        Assert.True(dir != null, "could not locate the repo root");
        return dir!.FullName;
    }
}
