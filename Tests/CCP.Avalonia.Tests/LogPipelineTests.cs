using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Logging;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// WPF Services/Logging/LogPipeline.cs on this head: the file on disk is <c>session-yyyyMMdd-HHmmss.log</c>,
/// one per run, opening with WPF's header and closing with its footer, with the category column, redaction
/// of user paths and account names, the repeat cap's summary line and the 8 MB cap; the bug report reads
/// that file.
/// </summary>
public sealed class LogPipelineTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ccp-pipe-" + Guid.NewGuid().ToString("N"));

    public LogPipelineTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void TheCapIsEightMegabytes() => Assert.Equal(8L * 1024 * 1024, LogPipeline.FileSizeLimitBytes);

    [Fact]
    public void ARunWritesOneSessionFileWithWpfsHeaderLinesAndFooter()
    {
        var env = LogPipeline.EnvironmentProvider;
        var swallow = LogPipeline.SwallowProvider;
        var assets = LogRedactor.AssetsRootProvider;
        var sessionFile = BugReportService.SessionLogFile;
        try
        {
            LogPipeline.ResetForTests();
            LogPipeline.EnvironmentProvider = () => ("en", "ccp-default");
            LogPipeline.SwallowProvider = () => (3, "Foo.cs:1 3");
            var logger = LogPipeline.Build(_dir, verbose: false, new FlightRecorder(_dir, LogPipeline.SessionId));
            BugReportService.SessionLogFile = () => LogPipeline.SessionFilePath;

            logger.Information("[Assets] opened {Path}", @"C:\Users\alice\Pictures\x.png");
            logger.Information($"[Auth] signed in as alice@example.com from /home/alice/ccp");
            logger.Debug("[TEST] debug stays in the ring");
            logger.Warning("[TEST] one warning");
            for (int i = 0; i < 25; i++) logger.Information("[Emote] xfade to {Emote}", i);
            LogPipeline.WriteSessionFooter();

            var files = Directory.GetFiles(_dir, "*.log").Where(f => !Path.GetFileName(f).StartsWith("diag-")).ToArray();
            var file = Assert.Single(files);
            Assert.Matches(@"^session-\d{8}-\d{6}\.log$", Path.GetFileName(file));
            Assert.Equal(file, LogPipeline.SessionFilePath);
            Assert.Equal(file, BugReportService.PickLogFile(_dir));

            var lines = File.ReadAllLines(file);
            Assert.StartsWith("== CCP v", lines[0]);
            Assert.Contains(" session ", lines[0]);
            Assert.Contains("install=%APP% data=%DATA% lang=en mod=ccp-default", lines[1]);

            var body = string.Join("\n", lines);
            Assert.DoesNotContain("alice", body);
            Assert.Contains("[Assets       ] opened ~", body);
            Assert.Contains("<email>", body);
            Assert.DoesNotContain("debug stays in the ring", body);
            Assert.Equal(20, lines.Count(l => Regex.IsMatch(l, @"\] xfade to \d+$")));
            Assert.Contains("(suppressed 5 similar '[Emote] xfade to {Emote}' in the last 60s)", body);

            Assert.Matches(new Regex(@"^== end: uptime \d+:\d\d:\d\d warn=1 err=0 suppressed=5 swallowed=3 ==$"), lines[^2]);
            Assert.Equal("   swallowed at Foo.cs:1 3", lines[^1]);
        }
        finally
        {
            LogPipeline.ResetForTests();
            LogPipeline.EnvironmentProvider = env;
            LogPipeline.SwallowProvider = swallow;
            LogRedactor.AssetsRootProvider = assets;
            BugReportService.SessionLogFile = sessionFile;
        }
    }
}
