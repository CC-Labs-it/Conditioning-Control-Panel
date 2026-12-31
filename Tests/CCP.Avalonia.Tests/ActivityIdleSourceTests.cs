using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF App.xaml.cs:2864 starts the ActivityTracker once; here ActivityIdleSource starts the Core tracker,
/// hands it to IdleSignal (the IdleStateChanged bark's source) and takes it back at exit.</summary>
public sealed class ActivityIdleSourceTests
{
    [Fact]
    public void StartSetsTheTrackerAndTheIdleSignalAndStopDetaches() => AvaloniaTestDispatcher.Run(() =>
    {
        var (oldTracker, oldSignal) = (ActivityIdleTracker.Current, IdleSignal.Source);
        try
        {
            var tracker = ActivityIdleSource.Start();
            Assert.Same(tracker, ActivityIdleTracker.Current);
            Assert.Same(tracker, IdleSignal.Source);
            ActivityIdleSource.Stop();
            Assert.Null(IdleSignal.Source);
        }
        finally
        {
            ActivityIdleSource.Stop();
            (ActivityIdleTracker.Current, IdleSignal.Source) = (oldTracker, oldSignal);
        }
    });

    [Fact]
    public void AppStartupStartsTheTrackerBeforeTheBarkSources()
    {
        var src = Regex.Replace(File.ReadAllText(Path.Combine(Root(), "CCP.Avalonia", "App.axaml.cs")),
            @"//[^\n]*|/\*.*?\*/|@?""(?:[^""\\]|\\.)*""", " ", RegexOptions.Singleline);
        // The EMI Desk session moments attach between the quests and the two heads (they read the tracker's first-session count).
        Assert.Matches(@"Platform\.ActivityIdleSource\.Start\(\);\s*StartQuests\(\);\s*(?:if \(Sessions != null\) [\w.]+\.EmiSessionMoments\.Attach\(Sessions\);\s*)?Platform\.CompanionHead\.Start\(\);\s*Platform\.BarkHead\.Start\(\);", src);
        Assert.Matches(@"Platform\.ActivityIdleSource\.Stop\(\);", src);
    }

    private static string Root([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
