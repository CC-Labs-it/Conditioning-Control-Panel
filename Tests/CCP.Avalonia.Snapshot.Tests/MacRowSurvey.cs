using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Xunit;

namespace CCP.Avalonia.Snapshot.Tests;

public sealed class MacRowSurvey
{
    [Fact]
    public async Task CompareKnownMacImages()
    {
        Assert.True(OperatingSystem.IsMacOS());
        var root = Path.Combine(Environment.GetEnvironmentVariable("GITHUB_WORKSPACE")!,
            "Tests", "CCP.Avalonia.Snapshot.Tests", "Snapshots");
        using var report = new StreamWriter(new FileStream(Environment.GetEnvironmentVariable("CCP_LAYOUT_REPORT")!, FileMode.CreateNew));
        foreach (var id in new [] { "win-layered-audio", "release-content-mod-manager-rows" })
        {
            var ex = await Record.ExceptionAsync(() => new VerifiedRowSnapshotTests().VerifiedRowRenderIsLocked(id));
            Assert.NotNull(ex);
            var expected = Path.Combine(root, id + ".verified.png");
            var result = Path.Combine(root, id + ".received.png");
            Assert.Equal("VerifyException", ex.GetType().Name);
            Assert.Contains(id + ".received.png", ex.Message);
            Assert.Contains("PNG SSIM", ex.Message);
            Assert.Contains("below threshold 0.9950", ex.Message);
            Assert.Contains("Equal:" + Environment.NewLine + "  - Received: " + id + ".received.txt", ex.Message);
            Assert.True(File.Exists(expected) && File.Exists(result));
            string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
            report.WriteLine($"MACROW {id} {ex.GetType().FullName} {Hash(expected)} {Hash(result)}");
        }
    }
}
