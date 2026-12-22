using ConditioningControlPanel.Services.LocalLlm;
using Xunit;

namespace CCP.Core.Tests.LocalLlm;

public sealed class DownloadRateTests
{
    [Fact]
    public void FollowsTheLastSecondsAndSurvivesAResumeAndARestart()
    {
        var rate = new DownloadRate();
        Assert.Null(rate.Add(0, 0));
        Assert.Null(rate.Add(250, 4_000_000_000));   // the part from an earlier download
        Assert.Equal(1000, rate.Add(2250, 4_000_002_000));
        Assert.Equal(0, rate.Add(9000, 4_000_002_000) ?? 0);   // stalled
        Assert.Null(rate.Add(9250, 0));   // damaged, so it starts over
        Assert.Equal(500, rate.Add(11250, 1000));
    }

    [Fact]
    public void FormatsBytesAndRates()
    {
        Assert.Equal("512 B", DownloadRate.FormatBytes(512));
        Assert.Equal("1.5 KB", DownloadRate.FormatBytes(1536));
        Assert.Equal("2.0 MB", DownloadRate.FormatBytes(2 * 1024 * 1024));
        Assert.Equal("3.0 GB", DownloadRate.FormatBytes(3L * 1024 * 1024 * 1024));
        Assert.Equal("", DownloadRate.FormatRate(0));
        Assert.Equal("1.0 MB/s", DownloadRate.FormatRate(1024 * 1024));
    }
}
