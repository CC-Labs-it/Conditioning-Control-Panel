using System;
using System.Collections.Generic;
using System.IO;
using Avalonia.Controls;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>ccp-bugs #1918, #1979: what a Linux freeze outside a session leaves behind to read.</summary>
public class LinuxFreezeEvidenceTests
{
    [Fact]
    public void AStatLineIsReadFromItsLastBracket()
    {
        var stat = LinuxThreadFacts.Parse("41 (vlc (gif) :0) R 1 41 41 0 -1 4194368 10 0 0 0 250 30 0 0 20 0 9 0 100");
        Assert.Equal(new LinuxThreadFacts.ThreadStat("vlc (gif) :0", 'R', 280), stat);
        Assert.Null(LinuxThreadFacts.Parse(""));
        Assert.Null(LinuxThreadFacts.Parse("41 (short) R 1 2"));
    }

    [Fact]
    public void TheReportSaysWhatTheUiThreadWaitsForAndWhoIsBusy()
    {
        var old = LinuxThreadFacts.Root;
        var root = Path.Combine(Path.GetTempPath(), "ccp-threads-" + Guid.NewGuid().ToString("N"));
        LinuxThreadFacts.Root = root;
        try
        {
            Thread(root, 10, "main", 'S', 500);
            Thread(root, 11, "decode", 'R', 100);
            Thread(root, 12, "quiet", 'S', 7);
            File.WriteAllText(Path.Combine(root, "10", "wchan"), "futex_wait_queue");
            File.WriteAllText(Path.Combine(root, "10", "syscall"), "202 0x7f0000001000 0x80 0x0\n");

            var text = LinuxThreadFacts.Describe(10, () => Thread(root, 11, "decode", 'R', 195), 1000);

            Assert.Contains("UI thread 10 S 0% in=futex_wait_queue syscall=202", text);
            Assert.DoesNotContain("0x7f", text);
            Assert.Contains("decode R 95%", text);
            Assert.True(text.IndexOf("decode", StringComparison.Ordinal) < text.IndexOf("quiet", StringComparison.Ordinal), text);
            Assert.Contains("3 threads in all", text);

            Assert.Contains("UI thread not found", LinuxThreadFacts.Describe(99, () => { }, 1000));
            LinuxThreadFacts.Root = Path.Combine(root, "gone");
            Assert.StartsWith("(thread states unavailable", LinuxThreadFacts.Describe(10, () => { }, 1000));
        }
        finally
        {
            LinuxThreadFacts.Root = old;
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static void Thread(string root, int tid, string name, char state, int ticks)
    {
        var dir = Directory.CreateDirectory(Path.Combine(root, tid.ToString())).FullName;
        File.WriteAllText(Path.Combine(dir, "stat"), $"{tid} ({name}) {state} 1 1 1 0 -1 0 0 0 0 0 {ticks} 0 0 0 20 0 3 0 1");
    }

    [Fact]
    public void DrawingThatStopsWhileTheUiThreadAnswersIsWrittenOnce_AndItsEndToo()
    {
        long now = 0;
        Action? frame = null;
        var asked = 0;
        var lines = new List<string>();
        var watch = new DrawingWatch(() => now, done => { asked++; frame = done; return true; }, lines.Add);
        void Beats(int n) { for (var i = 0; i < n; i++) { now += 2000; watch.Beat(); } }

        Beats(DrawingWatch.BeatsPerFrame);
        Assert.Equal(1, asked);
        now += 16;
        frame!();                                  // drawn: nothing to say
        Beats(DrawingWatch.BeatsPerFrame);
        Assert.Equal(2, asked);
        Assert.Empty(lines);

        Beats(30);                                 // a minute without the second frame
        Assert.Equal(2, asked);
        Assert.StartsWith("drawing stopped: no frame for 10s while the UI thread still answers", Assert.Single(lines));
        frame!();
        Assert.Equal(2, lines.Count);
        Assert.Equal("drawing resumed after 60s", lines[1]);
        Beats(DrawingWatch.BeatsPerFrame);
        Assert.Equal(3, asked);
    }

    [Fact]
    public void AHiddenWindowOwesNoFrame()
    {
        long now = 0;
        var lines = new List<string>();
        var watch = new DrawingWatch(() => now, _ => false, lines.Add);
        for (var i = 0; i < 60; i++) { now += 2000; watch.Beat(); }
        Assert.Empty(lines);
    }

    [Fact]
    public void APressIsNamedAfterTheControlTheCodeNamed_NeverItsText() => AvaloniaTestDispatcher.Run(() =>
    {
        LabWebcamStatusTests.Setup();
        var label = new TextBlock { Text = "a private word" };
        var button = new Button { Name = "BtnReportBug", Content = label };
        var window = new Window { Content = new StackPanel { Name = "Row", Children = { button } } };
        window.Show();
        try
        {
            Assert.Equal("press BtnReportBug in Window", HangContext.DescribePress(window, label));
            Assert.Equal("press BtnReportBug in Window", HangContext.DescribePress(window, button));
            Assert.Equal("press ? in Window", HangContext.DescribePress(window, null));
        }
        finally { window.Close(); }
    });
}
