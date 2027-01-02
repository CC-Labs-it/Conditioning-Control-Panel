using System;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Logging;
using Xunit;

namespace CCP.Core.Tests;

public sealed class MacLogPathsTests
{
    [Theory]
    [InlineData("/Users/Zoë Test/Library/Logs/a", "/Users/", "/Library/Logs/a")]
    [InlineData("file:///Users/Alex%20Taylor/Movies/a", "/Users/", "/Movies/a")]
    [InlineData("file://localhost/Users/O'Neil/Downloads/a", "/Users/", "/Downloads/a")]
    [InlineData("/System/Volumes/Data/Users/Alex/Library/a", "/System/Volumes/Data/Users/", "/Library/a")]
    [InlineData("/Volumes/Alex's Media/clip", "/Volumes/", "/clip")]
    [InlineData("/Volumes/Doe, Jane/clip", "/Volumes/", "/clip")]
    [InlineData("/Volumes/Doe,Jane/clip", "/Volumes/", "/clip")]
    [InlineData("/Users/Doe,Jane/Library/a", "/Users/", "/Library/a")]
    [InlineData("/Volumes/Doe;Jane/clip", "/Volumes/", "/clip")]
    [InlineData("/Users/Doe;Jane/Library/a", "/Users/", "/Library/a")]
    [InlineData("/Users/Doe, Jane/Library/a", "/Users/", "/Library/a")]
    [InlineData("/Volumes/Backup/Users/Alex/clip", "/Volumes/", "/clip")]
    [InlineData("/private/var/folders/ab/folder_123/T/clip", "/private/var/folders/", "/T/clip")]
    [InlineData("file:///var/folders/zz/folder-123/C/clip", "/var/folders/", "/C/clip")]
    [InlineData("/home/user/clip", "/home/", "/clip")]
    public void WriterAndReportUseOneRule(string path, string prefix, string suffix)
    {
        var line = "read '" + path + "'";
        var written = "read '~" + suffix + "'";
        var report = "read '" + prefix + "<redacted>" + suffix + "'";
        Assert.Equal(written, MacLogPaths.Paths.Replace(line, "~"));
        Assert.Equal(report, MacLogPaths.Paths.Replace(line, "$1<redacted>"));
        if (OperatingSystem.IsMacOS())
        {
            Assert.Equal(written, LogRedactor.Redact(line));
            var (scrubbed, counts) = LogScrubber.Scrub(line);
            Assert.Equal(report, scrubbed);
            Assert.Equal(1, counts.Paths);
        }
    }

    [Fact]
    public void RetainedAudioTraceLinesAreScrubbedBeforeDisplayOnMac()
    {
        var path = System.IO.Path.GetTempFileName();
        try
        {
            const string earlier = "/Volumes/Doe,Jane/clip";
            const string latest = "/Users/Doe;Jane/Library/a";
            System.IO.File.WriteAllText(path + ".1", earlier);
            System.IO.File.WriteAllText(path, latest);
            var trace = new ConditioningControlPanel.Services.Audio.AudioDiagnosticTrace(path);
            var expected = OperatingSystem.IsMacOS() ? new[] { "~/clip", "~/Library/a" } : new[] { earlier, latest };
            Assert.Equal(string.Join(Environment.NewLine, expected), trace.Tail(2));
        }
        finally
        {
            System.IO.File.Delete(path);
            System.IO.File.Delete(path + ".1");
        }
    }

    [Fact]
    public void AdjacentPathsAreBothHiddenAndRoutesStayReadable()
    {
        const string paths = "/Users/first,file:///Users/second/path";
        Assert.Equal("~,~/path", MacLogPaths.Paths.Replace(paths, "~"));
        const string routes = "https://example.test/Users/alice /users/alice /home/root/clip /Users/root/clip";
        Assert.Equal(routes, MacLogPaths.Paths.Replace(routes, "~"));
    }
}
