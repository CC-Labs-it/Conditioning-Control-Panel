using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Services.Logging;
using Serilog.Core;
using Serilog.Events;
using Serilog.Parsing;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// WPF's session log pieces, now in CCP.Core so both heads write the same file: one
/// <c>session-yyyyMMdd-HHmmss.log</c> per run with WPF's header and footer, retention of 20 files and
/// 20 MB, the 14-day sweep of the old daily files, the repeat cap with its summary line, and the
/// redaction of user paths and account names before a line reaches disk. Mirrors the WPF suites
/// SessionLogTests, LogThrottleTests and LogFormatTests.
/// </summary>
public sealed class LogSessionFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ccp-core-sess-" + Guid.NewGuid().ToString("N"));
    private static readonly MessageTemplateParser Parser = new();

    public LogSessionFileTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private sealed class Capture : ILogEventSink
    {
        public readonly List<LogEvent> Events = new();
        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }

    private void Session(string stamp, int bytes = 16)
        => File.WriteAllText(Path.Combine(_dir, "session-" + stamp + ".log"), new string('x', bytes));

    private string[] Sessions() => Directory.GetFiles(_dir, "session-*.log");

    private static LogEvent Event(string template, LogEventLevel level = LogEventLevel.Information,
        params LogEventProperty[] props) =>
        new(DateTimeOffset.Now, level, null, Parser.Parse(template), props);

    [Fact]
    public void TheNumbersAreWpfs()
    {
        Assert.Equal(20, SessionLog.MaxSessionFiles);
        Assert.Equal(20L * 1024 * 1024, SessionLog.MaxSessionBytes);
        Assert.Equal(14, SessionLog.LegacyAppLogDays);
        Assert.Equal(20, ThrottlingSink.BurstLimit);
        Assert.Equal(60_000, ThrottlingSink.WindowMs);
        Assert.Equal("session-20261209-181920.log", SessionLog.FileName("20261209-181920"));
    }

    [Fact]
    public void Prune_KeepsTheNewestTwenty()
    {
        for (int i = 0; i < 25; i++) Session($"202609{i:D2}-000000");

        SessionLog.Prune(_dir);

        var left = Sessions().Select(Path.GetFileName).ToArray();
        Assert.Equal(SessionLog.MaxSessionFiles, left.Length);
        Assert.DoesNotContain("session-20260900-000000.log", left);
        Assert.Contains("session-20260924-000000.log", left);
    }

    [Fact]
    public void Prune_AlsoCapsTotalSizeAtTwentyMegabytes()
    {
        for (int i = 0; i < 5; i++) Session($"202609{i:D2}-000000", bytes: 6 * 1024 * 1024);

        SessionLog.Prune(_dir);

        long total = Sessions().Sum(f => new FileInfo(f).Length);
        Assert.True(total <= SessionLog.MaxSessionBytes, $"folder still holds {total} bytes");
        Assert.Contains(Sessions(), f => f.EndsWith("session-20260904-000000.log", StringComparison.Ordinal));
    }

    [Fact]
    public void Sweep_RemovesDailyFilesOlderThanFourteenDaysOnly()
    {
        var stale = Path.Combine(_dir, "app-20260101.log");
        var fresh = Path.Combine(_dir, "app-20260903.log");
        File.WriteAllText(stale, "old");
        File.WriteAllText(fresh, "recent");
        File.SetLastWriteTime(stale, DateTime.Now.AddDays(-15));
        File.SetLastWriteTime(fresh, DateTime.Now.AddDays(-13));
        Session("20260904-000000");

        SessionLog.SweepLegacyAppLogs(_dir);

        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(fresh));
        Assert.Single(Sessions());
    }

    [Fact]
    public void Prepare_WritesTheHeaderWithRedactorTokensForPaths()
    {
        var path = SessionLog.Prepare(_dir, "20261209-101112", "7.4.5", "it", "ccp-default");

        Assert.EndsWith("session-20261209-101112.log", path);
        var header = File.ReadAllLines(path);
        Assert.StartsWith("== CCP v7.4.5 session ", header[0]);
        Assert.Contains(" pid ", header[0]);
        Assert.EndsWith(" ==", header[0]);
        Assert.StartsWith("os=", header[1]);
        Assert.Contains("install=%APP% data=%DATA%", header[1]);
        Assert.Contains("lang=it", header[1]);
        Assert.Contains("mod=ccp-default", header[1]);
    }

    [Fact]
    public void Footer_StatesWhatTheRunCostAndTheBusiestSwallowSites()
    {
        var path = SessionLog.Prepare(_dir, "20261209-101113", "7.4.5", "en", "none");
        SessionLog.WriteFooter(_dir, "20261209-101113", TimeSpan.FromSeconds(3725),
            warnings: 4, errors: 2, suppressed: 380, swallowed: 12, swallowSummary: "VideoService.cs:412 9\nApp.cs:12 3");

        var lines = File.ReadAllLines(path);
        Assert.Equal("== end: uptime 1:02:05 warn=4 err=2 suppressed=380 swallowed=12 ==", lines[^3]);
        Assert.Equal("   swallowed at VideoService.cs:412 9", lines[^2]);
        Assert.Equal("   swallowed at App.cs:12 3", lines[^1]);
    }

    [Fact]
    public void Throttle_PassesTwentyThenWritesOneSummaryInPlaceOfTheStorm()
    {
        var capture = new Capture();
        var sink = new ThrottlingSink(capture);
        var cat = new LogEventProperty(CategoryEnricher.PropertyName, new ScalarValue("Emote"));
        for (int i = 0; i < 500; i++) sink.Emit(Event("[EMOTE] xfade to {Emote}", LogEventLevel.Information, cat));

        Assert.Equal(ThrottlingSink.BurstLimit, capture.Events.Count);
        Assert.Equal(480, sink.TotalSuppressed);

        sink.Dispose();
        var summary = capture.Events[^1];
        Assert.Equal(ThrottlingSink.BurstLimit + 1, capture.Events.Count);

        using var sw = new StringWriter();
        new CcpLineFormatter().Format(summary, sw);
        Assert.Contains("[Emote        ] (suppressed 480 similar '[EMOTE] xfade to {Emote}' in the last 60s)", sw.ToString());
    }

    [Fact]
    public void Counting_SeparatesWarningsFromErrors()
    {
        var sink = new CountingSink();
        sink.Emit(Event("[TEST] a", LogEventLevel.Warning));
        sink.Emit(Event("[TEST] b", LogEventLevel.Error));
        sink.Emit(Event("[TEST] c", LogEventLevel.Fatal));
        Assert.Equal(1, sink.Warnings);
        Assert.Equal(2, sink.Errors);
    }

    [Theory]
    [InlineData(@"C:\Users\alice\AppData\Roaming\x.json", "alice")]
    [InlineData("/home/alice/.local/share/x.json", "alice")]
    public void ALinePassingAUserPathAsAPropertyReachesDiskRedacted(string path, string name)
    {
        var e = Event("[Assets] opened {Path}", LogEventLevel.Information,
            new LogEventProperty("Path", new ScalarValue(path)));
        new CategoryEnricher().Enrich(e, new NoFactory());
        new RedactingEnricher().Enrich(e, new NoFactory());

        using var sw = new StringWriter();
        new CcpLineFormatter().Format(e, sw);
        var line = sw.ToString();
        Assert.DoesNotContain(name, line);
        Assert.Contains("opened ~", line);
        Assert.Contains("[Assets       ]", line);
    }

    [Fact]
    public void AnInterpolatedLineWithAnAccountNameAndPathIsRedactedByTheFormatter()
    {
        // About half the call sites interpolate, so the path sits in the TEMPLATE where no enricher sees it.
        var e = Event("[Auth] signed in as alice@example.com handle u_9f2a71bcd from C:/Users/alice/Desktop");
        using var sw = new StringWriter();
        new CcpLineFormatter().Format(e, sw);
        var line = sw.ToString();
        Assert.DoesNotContain("alice", line);
        Assert.DoesNotContain("u_9f2a71bcd", line);
        Assert.Contains("<email>", line);
        Assert.Contains("u_…1bcd", line);
    }

    private sealed class NoFactory : ILogEventPropertyFactory
    {
        public LogEventProperty CreateProperty(string name, object? value, bool destructureObjects = false)
            => new(name, new ScalarValue(value));
    }
}
