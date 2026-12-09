using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF Services/Video/VideoDiag.cs and App.xaml.cs:460, 466, 2539: the flush-on-write video/panic trace,
/// its tail in the bug report under "===== video/panic diagnostic trace (video-diag.log) =====", and the moments
/// that write to it on the video, panic and stop paths.</summary>
public class BugReportVideoTraceTests
{
    [Fact]
    public void TraceLinesLandRedactedAndReachTheBugReportSection()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ccp-videodiag-" + Guid.NewGuid().ToString("N"));
        VideoDiag.Start(dir);
        // Start is once per process: a trace another test started keeps its own file, which is fine to read.
        VideoDiag.Log("PANIC", "handling panic press (engineRunning=False, uiStall=0ms)");
        VideoDiag.Flush();
        var tail = VideoDiag.Tail(200);
        Assert.Contains("PANIC: handling panic press (engineRunning=False, uiStall=0ms)", tail);
        Assert.Contains("SESSION: ---- app start", tail);
        Assert.Matches(@"==== \d{4}-\d{2}-\d{2} \(local, UTC", tail);
        Assert.Equal("video-diag.log", Path.GetFileName(VideoDiag.FilePath));

        var old = BugReportService.DiagnosticTailProvider;
        BugReportService.DiagnosticTailProvider = VideoDiag.Tail;
        try
        {
            var draft = new BugReportService().CreateDraft("trace", "", includeAppLog: true);
            Assert.Contains("===== video/panic diagnostic trace (video-diag.log) =====", draft.ScrubbedAppLog);
            Assert.Contains("handling panic press", draft.ScrubbedAppLog);
        }
        finally { BugReportService.DiagnosticTailProvider = old; }
    }

    [Fact]
    public void HeadWiresTheTraceAtWpfsMoments()
    {
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(RepoRoot(), Path.Combine(parts)));
        var program = Read("CCP.Avalonia", "Program.cs");
        Assert.Contains("BugReportService.DiagnosticTailProvider = Platform.VideoDiag.Tail;", program);
        Assert.Contains("VideoSurfaceHealth.DiagSink = Platform.VideoDiag.Log;", program);
        Assert.Contains("CoreStopTrace.BeginProvider = Platform.StopTrace.Begin;", program);
        Assert.Contains("Platform.VideoDiag.Start();", Read("CCP.Avalonia", "App.axaml.cs"));

        var panic = Read("CCP.Avalonia", "Views", "Windows", "MainShellWindow.PanicKey.cs");
        foreach (var line in new[] { "handling panic press (engineRunning=", "panic press handled (press #",
                     "press consumed as video grace pause", "dismissing the open lock card", "RECEIVED by the global hook - queueing handler",
                     "override mode - stopping every surface in one pass", "panic key while leashed with the panic off - leash safety only" })
            Assert.Contains(line, panic);
        var surfaces = Read("CCP.Avalonia", "Views", "Windows", "PanicSurfaces.cs");
        Assert.Contains("StopTrace.Begin(\"panic stop-all\")", surfaces);
        Assert.Contains("\"stop-all pass complete\"", surfaces);
        var video = Read("CCP.Avalonia", "Views", "Overlays", "MandatoryVideoOverlay.cs");
        foreach (var line in new[] { "\"BEGIN {0} strict={1} voutRetry={2} blurBg={3} hwDecode={4} dualMon={5}\"", "END (natural-end path)",
                     "GRACE PAUSE engaged - video held", "grace pause RELEASED (", "CloseAll begin (", "CloseAll end after " })
            Assert.Contains(line, video);
        var dog = Read("CCP.Avalonia", "Platform", "UiHangWatchdog.cs");
        Assert.Contains("VideoDiag.Log(\"WATCHDOG\", \"UI thread recovered\")", dog);
    }

    [Fact]
    public void StopTraceLinesReadAsWpf()
    {
        Assert.Equal("stop:begin source=panic stop-all engine=on windows=3 privMB=812",
            StopTrace.BeginLine("panic stop-all", true, 3, 812));
        Assert.Equal("stop:end source=engine stop took 40ms privMB=?", StopTrace.EndLine("engine stop", 40, -1));
        Assert.Null(StopTrace.Line("panic stop-all", 999, new List<(string, long)> { ("engine", 900) }));
        Assert.Equal("[StopTrace] panic stop-all took 1500 ms; slowest engine 1200; steps audio=200 engine=1200 after=100",
            StopTrace.Line("panic stop-all", 1500, new List<(string, long)> { ("audio", 200), ("engine", 1200), ("idle", 0) }));
    }

    [Fact]
    public void StallFactsReadTheLinuxMeminfo()
    {
        var mem = StallFacts.FromMeminfo(new[]
        {
            "MemTotal:       16000000 kB", "MemAvailable:    4000000 kB", "CommitLimit:    20000000 kB", "Committed_AS:   12000000 kB",
        });
        Assert.NotNull(mem);
        Assert.Equal(75u, mem!.Value.LoadPct);
        Assert.Equal(8000000UL * 1024, mem.Value.CommitAvailBytes);
        Assert.Equal(" | op=? gc0+0 gc1+0 gc2+0 gcPause+0ms privMB=10 sys load 75% commit avail 7812/19531 MB phys avail 3906 MB",
            StallFacts.Line("?", default, default, 10, mem));
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
