using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Every panic route on both heads cancels pending AI follow-ups (getbacktome delays and their
/// nested effects): a source scan, because most of these routes need a live desktop to drive.</summary>
public sealed class PanicCancelsAiScanTests
{
    [Theory]
    [InlineData("CCP.Avalonia/Views/Windows/MainShellWindow.PanicKey.cs", "private void HandlePanicKeyPressRungs(DateTime now, bool fromStopButton)", "CancelPendingAi();")]   // row C35 moved the handler's body here
    [InlineData("CCP.Avalonia/Views/Windows/PanicSurfaces.cs", "internal static IReadOnlyList<Surface> All", "MainShellWindow.CancelPendingAi()")]   // tray + voice (PanicSurfacesTests)
    [InlineData("CCP.Core/Services/RemoteControl/RemoteCommands.cs", "public static void StopEffects(bool force", "if (force) try { Commands.AiCommandService.CancelAll(); }")]
    [InlineData("ConditioningControlPanel/MainWindow/MainWindow.xaml.cs", "private void HandlePanicKeyPress()", "CancelPendingAi();")]
    [InlineData("ConditioningControlPanel/MainWindow/MainWindow.xaml.cs", "private void RunEmergencyPanicTeardown()", "CancelPendingAi();")]
    [InlineData("ConditioningControlPanel/MainWindow/MainWindow.RemoteControl.cs", "internal bool TriggerPanicFromRemote()", "CancelPendingAi();")]
    [InlineData("ConditioningControlPanel/Services/RemoteControlService.cs", "private void StopAllRemoteEffects(RemoteEndCause cause)", "if (force) MainWindow.CancelPendingAi();")]   // main 28078c756: RemoteEndCause, force = Panic
    public void PanicRouteCancelsPendingAi(string file, string signature, string call)
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), file)).ReplaceLineEndings("\n");   // CRLF checkouts (windows-latest)
        var start = src.IndexOf(signature, System.StringComparison.Ordinal);
        Assert.True(start >= 0, $"{signature} not found in {file}");
        var end = src.IndexOf("\n        }\n", start, System.StringComparison.Ordinal);
        var body = System.Text.RegularExpressions.Regex.Replace(src.Substring(start, end - start), @"\s+", " ");
        Assert.Contains(call, body);
    }

    /// <summary>WPF MainWindow.xaml.cs:1664 and :1668: a panic press that a lock card, the palette, a video grace
    /// pause or a game hand-off takes still stops the Sparkles flight and lifts Lights Down, so both stops sit
    /// before the rung is decided on this head too (no stop here is weaker than WPF's panic key).</summary>
    [Theory]
    [InlineData("Games.SparkleFlightDirector.Stop();")]
    [InlineData("Overlays.LightsDownOverlay.CloseAll();")]
    public void EveryPanicPressStopsItBeforeAnyRungCanReturn(string call)
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia/Views/Windows/MainShellWindow.PanicKey.cs")).ReplaceLineEndings("\n");
        var start = src.IndexOf("private void HandlePanicKeyPress(DateTime now, bool fromStopButton)", System.StringComparison.Ordinal);
        var rung = src.IndexOf("PanicPolicy.Decide(", start, System.StringComparison.Ordinal);
        var pause = src.IndexOf("if (TryGamePauseOnEscape(", start, System.StringComparison.Ordinal);
        var at = src.IndexOf(call, start, System.StringComparison.Ordinal);
        Assert.True(start >= 0 && rung > start && pause > start, "handler shape changed");
        Assert.True(at > pause && at < rung, $"{call} must run after a game's Escape pause and before the rung is decided");
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
