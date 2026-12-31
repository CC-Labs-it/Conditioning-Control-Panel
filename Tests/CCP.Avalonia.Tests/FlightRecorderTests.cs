using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;
using Serilog.Events;
using Serilog.Parsing;
using Xunit;

namespace CCP.Avalonia.Tests;

// WPF Services/Logging/FlightRecorderSink.cs, LogPipeline.cs:99 and App.xaml.cs LogCrashDetails (DumpIfActive("crash")).
public class FlightRecorderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ccp-fr-" + Guid.NewGuid().ToString("N"));
    private static readonly MessageTemplateParser Parser = new();

    public FlightRecorderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static LogEvent Event(string template, LogEventLevel level = LogEventLevel.Debug, Exception? ex = null) =>
        new(DateTimeOffset.Now, level, ex, Parser.Parse(template), Array.Empty<LogEventProperty>());

    private string[] Dumps() => Directory.GetFiles(_dir, "diag-*.log");

    [Fact]
    public void TheRingKeepsTheNewestEventsAndRedactsTheDump()
    {
        var sink = new FlightRecorder(_dir);
        for (int i = 0; i < FlightRecorder.Capacity + 50; i++)
            sink.Emit(Event("[TEST] line " + i + "."));
        sink.Emit(Event("[TEST] opened /home/alice/private.mp4"));

        var text = File.ReadAllText(sink.Dump("manual")!);
        Assert.Contains("line " + (FlightRecorder.Capacity + 49) + ".", text);
        Assert.DoesNotContain("line 50.", text);
        Assert.Contains("line 51.", text);
        Assert.Contains("reason=manual", text);
        Assert.DoesNotContain("/home/alice", text);
    }

    [Fact]
    public void AnErrorDumpsOnceAMinuteButNotAShutdownCancellation()
    {
        var restore = FlightRecorder.ShuttingDown;
        try
        {
            var sink = new FlightRecorder(_dir);
            FlightRecorder.ShuttingDown = () => true;
            sink.Emit(Event("[TEST] cancelled", LogEventLevel.Error, new TaskCanceledException()));
            Assert.Empty(Dumps());

            FlightRecorder.ShuttingDown = () => false;
            sink.Emit(Event("[TEST] boom", LogEventLevel.Error, new InvalidOperationException("boom")));
            Assert.Single(Dumps());
            sink.Emit(Event("[TEST] boom", LogEventLevel.Error, new InvalidOperationException("boom")));
            Assert.Single(Dumps());
        }
        finally { FlightRecorder.ShuttingDown = restore; }
    }

    [Fact]
    public void OnlyTheNewestFiveDumpsAreKept()
    {
        for (int i = 0; i < 7; i++)
            File.WriteAllText(Path.Combine(_dir, $"diag-2026090{i}-000000-old.log"), "old");
        var sink = new FlightRecorder(_dir);
        sink.Emit(Event("[TEST] something"));
        sink.Dump("manual");

        Assert.Equal(FlightRecorder.KeepDumps, Dumps().Length);
        Assert.DoesNotContain(Dumps(), f => f.Contains("20260900") || f.Contains("20260901"));
        Assert.Equal(Dumps().OrderBy(f => f, StringComparer.OrdinalIgnoreCase).Last(), FlightRecorder.NewestDump(_dir));
    }

    [Fact]
    public void InstallFeedsTheBugReportAndTheCrashLogDumpsTheRing()
    {
        var previous = FlightRecorder.Current;
        var dump = BugReportService.FlightRecorderDump;
        var newest = BugReportService.NewestFlightRecorderDump;
        try
        {
            var sink = FlightRecorder.Install(_dir);
            sink.Emit(Event("[TEST] before the crash"));

            new CrashLog(_dir, "1", _ => { }).Write("DISPATCHER", new InvalidOperationException("boom"));
            var crash = Assert.Single(Dumps());
            Assert.EndsWith("-crash.log", crash);
            Assert.Contains("before the crash", File.ReadAllText(crash));

            Assert.NotNull(BugReportService.FlightRecorderDump);
            Assert.Equal(crash, BugReportService.NewestFlightRecorderDump!(_dir));
        }
        finally
        {
            FlightRecorder.Current = previous;
            BugReportService.FlightRecorderDump = dump;
            BugReportService.NewestFlightRecorderDump = newest;
        }
    }
}
