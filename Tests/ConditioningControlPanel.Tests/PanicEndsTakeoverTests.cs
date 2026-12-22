using System;
using System.Linq;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>Owner call 2026-12-02: the panic key ends Takeover, it never only skips one action.
/// A source scan, because the panic tail runs inside MainWindow and no unit test can drive it.</summary>
public class PanicEndsTakeoverTests
{
    [Fact]
    public void ThePanicTailEndsTakeoverAndNeverRestartsIt()
    {
        var tail = Body("MainWindow/MainWindow.xaml.cs", "private void RunPanicStopTail(");
        Assert.DoesNotContain("App.Autonomy?.Start()", tail);
        // Both branches (engine running, engine off) end it.
        var calls = tail.Split("EndTakeoverForPanic()").Length - 1;
        Assert.True(calls >= 2, $"EndTakeoverForPanic() is called {calls} time(s) in the panic tail; both branches need it");
    }

    [Fact]
    public void EndingTakeoverForPanicSwitchesTheSettingOff()
    {
        var body = Body("MainWindow/MainWindow.Autonomy.cs", "internal void EndTakeoverForPanic()");
        Assert.Contains("App.Autonomy?.Stop()", body);
        Assert.Contains("AutonomyModeEnabled = false", body);
    }

    private static string Body(string file, string signature)
    {
        var text = System.IO.File.ReadAllText(System.IO.Path.Combine(SourceRoot(), file));
        var i = text.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(i >= 0, $"{signature} not found in {file}");
        var end = text.IndexOf("\n        }", i, StringComparison.Ordinal);
        return end > i ? text.Substring(i, end - i) : text.Substring(i);
    }

    private static string SourceRoot()
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = System.IO.Path.Combine(dir.FullName, "ConditioningControlPanel", "ConditioningControlPanel.csproj");
            if (System.IO.File.Exists(candidate)) return System.IO.Path.GetDirectoryName(candidate)!;
            dir = dir.Parent;
        }
        throw new System.IO.DirectoryNotFoundException("ConditioningControlPanel project not found");
    }
}
