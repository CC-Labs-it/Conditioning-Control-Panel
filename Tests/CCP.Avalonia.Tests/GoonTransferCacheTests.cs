using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.Transfer;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Goon's compressed media cache as WPF runs it (GoonHostService.cs:256-263, App.xaml.cs:269-271,
/// WinRtVideoTranscoder.cs): the pool, the engine seeds, the targets, the Windows helper protocol and the Linux libVLC
/// chain.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class GoonTransferCacheTests
{
    [Fact]
    public void ThePoolIsTheActiveLibraryUnsampledWithoutDeselectedFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "ccp-q2-pool-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "images", "sub"));
            Directory.CreateDirectory(Path.Combine(root, "videos"));
            File.WriteAllBytes(Path.Combine(root, "images", "a.png"), new byte[10]);
            File.WriteAllBytes(Path.Combine(root, "images", "sub", "b.webp"), new byte[20]);
            File.WriteAllBytes(Path.Combine(root, "images", "off.jpg"), new byte[5]);
            File.WriteAllBytes(Path.Combine(root, "images", "empty.gif"), Array.Empty<byte>());
            File.WriteAllBytes(Path.Combine(root, "images", "notes.txt"), new byte[5]);
            File.WriteAllBytes(Path.Combine(root, "videos", "v.mp4"), new byte[30]);
            File.WriteAllBytes(Path.Combine(root, "videos", "v.mkv"), new byte[30]);
            var disabled = new HashSet<string>(new[] { "images/off.jpg" }, StringComparer.OrdinalIgnoreCase);
            var pool = GameMediaManifest.EnumerateActive(root, disabled).ToList();
            Assert.Equal(new[] { ("images/a.png", 10L, true), ("images/sub/b.webp", 20L, true), ("videos/v.mp4", 30L, false) },
                pool.Select(p => (p.Rel, p.Bytes, p.IsImage)).OrderBy(p => p.Rel));
            Assert.All(pool, p => Assert.True(File.Exists(p.Full)));
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void TargetsAreWpfsProfiles()
    {
        var big = new VideoTranscodeLane.VideoProbe(1920, 1080, 60_000, 6_000_000);
        Assert.Equal((1_800_000L, 1280u, 720u), VideoTranscodeEngines.TranscodeTarget(big));
        Assert.Equal((1_800_000L, 0u, 0u), VideoTranscodeEngines.TranscodeTarget(null));
        Assert.Equal((900_000L, 640u, 360u), VideoTranscodeEngines.TranscodeTarget(new VideoTranscodeLane.VideoProbe(640, 360, 1000, 500_000)));
        var (w, h, start, stop) = VideoTranscodeEngines.PreviewTarget(big);
        Assert.Equal((426u, 240u, 7200d, 9200d), (w, h, start, stop));
        Assert.Equal((426u, 240u, 0d, 2000d), VideoTranscodeEngines.PreviewTarget(null));
    }

    [Fact]
    public void TheEngineIsSeededOnEachSystem()
    {
        var saved = (VideoTranscodeLane.Probe, VideoTranscodeLane.Transcode, VideoTranscodeLane.Preview);
        try
        {
            (VideoTranscodeLane.Probe, VideoTranscodeLane.Transcode, VideoTranscodeLane.Preview) = (null, null, null);
            VideoTranscodeEngines.Install();
            bool expected = !OperatingSystem.IsWindows() || WindowsMediaHelper.Available;
            Assert.Equal(expected, VideoTranscodeLane.Probe != null);
            Assert.Equal(expected, VideoTranscodeLane.Transcode != null);
            Assert.Equal(expected, VideoTranscodeLane.Preview != null);
        }
        finally { (VideoTranscodeLane.Probe, VideoTranscodeLane.Transcode, VideoTranscodeLane.Preview) = saved; }
    }

    [Fact]
    public async Task TheWindowsHelperSpeaksWpfsEngine()
    {
        var saved = WindowsMediaHelper.Run;
        var calls = new List<string[]>();
        var tmp = Path.Combine(Path.GetTempPath(), "ccp-q2-out-" + Guid.NewGuid().ToString("N") + ".mp4");
        try
        {
            WindowsMediaHelper.Run = (args, onLine, _) =>
            {
                calls.Add(args);
                switch (args[0])
                {
                    case "probe": onLine("{\"w\":1920,\"h\":1080,\"durMs\":60000,\"bitrate\":6000000}"); return Task.FromResult(0);
                    case "transcode":
                        onLine("progress 40"); onLine("progress 100"); onLine("done");
                        File.WriteAllBytes(args[2], new byte[7]);
                        return Task.FromResult(0);
                    default: return Task.FromResult(3);
                }
            };
            var probe = await WindowsMediaHelper.ProbeAsync("C:/in.mp4", CancellationToken.None);
            Assert.Equal(new VideoTranscodeLane.VideoProbe(1920, 1080, 60_000, 6_000_000), probe);
            var progress = new List<double>();
            var result = await WindowsMediaHelper.TranscodeAsync("C:/in.mp4", tmp, probe, progress.Add, CancellationToken.None);
            Assert.Equal(new[] { "transcode", "C:/in.mp4", tmp, "1800000", "1280", "720" }, calls[1]);
            Assert.Equal(new[] { 40d, 100d }, progress);
            Assert.Equal(new VideoTranscodeLane.TranscodeResult(tmp, "mp4", "avc1", 1280, 720, 60_000, 7), result);
            var refused = await Assert.ThrowsAsync<TranscodeUnsupportedException>(
                () => WindowsMediaHelper.PreviewAsync("C:/in.mp4", tmp, probe, CancellationToken.None));
            Assert.Equal(TransferFailReasons.NoDecoder, refused.Reason);
            Assert.Equal(new[] { "preview", "C:/in.mp4", tmp, "350000", "426", "240", "15", "7200", "9200" }, calls[2]);
            Assert.False(File.Exists(tmp));   // a refused job leaves nothing behind
        }
        finally
        {
            WindowsMediaHelper.Run = saved;
            try { File.Delete(tmp); } catch { }
        }
    }

    [Fact]
    public void TheLinuxChainIsTheOneCheckedWithCvlc()
    {
        Assert.Equal("#transcode{vcodec=h264,venc=x264{profile=main,preset=veryfast},vb=1800,width=1280,height=720,"
            + "acodec=mp4a,ab=128,channels=2,samplerate=44100}:std{access=file,mux=mp4,dst='/tmp/a b/it\\'s.mp4'}",
            LibVlcTranscoder.TranscodeChain(LibVlcTranscoder.Encoders[0], 1_800_000, 1280, 720, "/tmp/a b/it's.mp4"));
        Assert.Contains("width=1280,height=720", LibVlcTranscoder.TranscodeChain(LibVlcTranscoder.Encoders[0], 1_800_000, 0, 0, "/o.mp4"));
        Assert.Equal("#transcode{vcodec=h264,venc=avcodec{codec=h264},vb=350,width=426,height=240,fps=15,acodec=none}"
            + ":std{access=file,mux=mp4,dst='/o.mp4'}", LibVlcTranscoder.PreviewChain(LibVlcTranscoder.Encoders[1], 426, 240, "/o.mp4"));
    }
}
