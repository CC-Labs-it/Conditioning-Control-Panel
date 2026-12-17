using System;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Avalonia.Platform;
using Serilog.Events;
using Xunit;

namespace CCP.Avalonia.Tests;

// WPF Services/UI/UiHangWatchdog.cs: verdict, durable report, sentinel, recovery and next-launch replay.
public class UiHangWatchdogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ccp-hang-" + Guid.NewGuid().ToString("N"));
    [Fact]
    public void SuspendedTimeIsExcludedButAwakeSilenceSurvivesResume()
    {
        long wall = 0, asleep = 0;
        var dog = new UiHangWatchdog(_dir, () => wall - asleep);
        dog.EndStartup();
        dog.Beat();
        wall += 8000;
        wall += 3_600_000;
        asleep += 3_600_000;
        Assert.Equal(8000L, dog.SilenceMs);
        Assert.False(UiHangWatchdog.IsHung(dog.SilenceMs, dog.Started));
        wall += 7000;
        Assert.Equal(15000L, dog.SilenceMs);
        Assert.True(UiHangWatchdog.IsHung(dog.SilenceMs, dog.Started));
        wall += 12000;
        wall += 12000;
        Assert.Equal(39000L, dog.SilenceMs);
        dog.Beat();
        Assert.Equal(0L, dog.SilenceMs);
        var first = WatchdogClock.AwakeMs();
        Assert.True(WatchdogClock.AwakeMs() >= first);
    }

    private string Sentinel => Path.Combine(_dir, "ui_hang.pending");

    // The stack capture is its own test class (UiThreadStackCaptureTests); here a stub keeps each report instant.
    private static UiHangWatchdog Dog(string dir) => new(dir) { CaptureStacks = _ => "(stub stack)" };

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void StartupGetsTheLongBudgetAndARunningAppTheShortOne()
    {
        Assert.False(UiHangWatchdog.IsHung(10_000, hasPumpedOnce: true));
        Assert.True(UiHangWatchdog.IsHung(10_001, hasPumpedOnce: true));
        Assert.False(UiHangWatchdog.IsHung(119_000, hasPumpedOnce: false));
        Assert.True(UiHangWatchdog.IsHung(120_001, hasPumpedOnce: false));
    }

    [Fact]
    public async System.Threading.Tasks.Task BeatsBetweenStartupStepsKeepTheStartupBudgetUntilStartupEnds()
    {
        var dog = Dog(_dir);
        dog.Beat();   // a frame between two steps behind the splash
        Assert.False(dog.Started);
        Assert.False(UiHangWatchdog.IsHung(30_000, dog.Started));   // a slow cold step is not a hang

        var prior = UiHangWatchdog.Current;
        UiHangWatchdog.Current = dog;
        try { await ConditioningControlPanel.Avalonia.App.StartBehindSplash(null, _ => System.Threading.Tasks.Task.CompletedTask, () => null); }
        finally { UiHangWatchdog.Current = prior; }
        Assert.False(dog.Started);   // WPF: the first beat after OnStartup returns
        dog.Beat();
        Assert.True(dog.Started);
        Assert.True(UiHangWatchdog.IsHung(10_001, dog.Started));
    }

    [Fact]
    public void AHangWritesOneReportAndSentinelPerEpisodeAndRecoveryDisarmsIt()
    {
        var dog = Dog(_dir);
        dog.Observe(12_000, started: true);
        dog.Observe(15_000, started: true);   // same episode: no second report

        var report = Assert.Single(Directory.GetFiles(_dir, "hang_*.txt"));
        var text = File.ReadAllText(report);
        Assert.StartsWith("CCP UI-hang report", text);
        Assert.Contains("silence    : 12s", text);
        Assert.Contains("phase      : running", text);
        Assert.Equal(text, File.ReadAllText(Sentinel));

        dog.Observe(100, started: true);
        Assert.False(File.Exists(Sentinel));
        Assert.True(File.Exists(report));   // the report stays for the bug reporter
    }

    [Fact]
    public void ReportsAreCappedPerSessionAndTheNewestFourKept()
    {
        var dog = Dog(_dir);
        for (int i = 0; i < UiHangWatchdog.MaxReportsPerSession; i++)
        {
            var path = dog.WriteHangReport(20_000, startedPumping: false);
            Assert.NotNull(path);
            File.Move(path!, Path.Combine(_dir, $"hang_2026010{i}_000000.txt"));
            File.SetLastWriteTimeUtc(Path.Combine(_dir, $"hang_2026010{i}_000000.txt"), DateTime.UtcNow.AddMinutes(i - 10));
        }
        Assert.Null(dog.WriteHangReport(20_000, startedPumping: false));
        Assert.Contains("STARTUP (dispatcher never pumped)", File.ReadAllText(Sentinel));
        // Each write prunes to the newest four; the oldest (renamed) report went.
        Assert.Equal(UiHangWatchdog.KeepReports, Directory.GetFiles(_dir, "hang_*.txt").Length);
        Assert.False(File.Exists(Path.Combine(_dir, "hang_20260100_000000.txt")));
    }

    [Fact]
    public void APruneThatCannotListTheFolderDoesNotThrowIntoTheReport()
    {
        // WPF CleanupOldReports has its own try: a pruning failure must not skip the log line and the dump.
        Dog(Path.Combine(_dir, "missing")).PruneReports();
    }

    [Fact]
    public void TheNextLaunchReplaysTheSentinelOnceAtErrorAndCleanExitClearsIt()
    {
        Dog(_dir).Observe(30_000, started: true);
        var sink = new ListSink();
        var logger = new Serilog.LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();

        UiHangWatchdog.ConsumeAndReportPreviousHang(logger, _dir);
        UiHangWatchdog.ConsumeAndReportPreviousHang(logger, _dir);

        var e = Assert.Single(sink.Events);
        Assert.Equal(LogEventLevel.Error, e.Level);
        Assert.Contains("PREVIOUS SESSION HUNG", e.RenderMessage());
        Assert.Contains("silence    : 30s", e.RenderMessage());
        Assert.False(File.Exists(Sentinel));

        Dog(_dir).Observe(30_000, started: true);
        UiHangWatchdog.ClearSentinelOnCleanExit(_dir);
        Assert.False(File.Exists(Sentinel));
    }

    private sealed class ListSink : Serilog.Core.ILogEventSink
    {
        public readonly System.Collections.Generic.List<LogEvent> Events = new();
        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
