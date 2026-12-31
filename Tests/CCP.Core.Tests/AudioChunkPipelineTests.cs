using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Audio;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>The audio-sync download + chunk pipeline moved from the WPF head (VideoDownloader, ChunkManager,
/// App.GetMediaTempPath -> CorePaths.MediaTemp), driven against a loopback video and a fake decoder.</summary>
[Collection(SessionStatics.Name)]
public sealed class AudioChunkPipelineTests : IDisposable
{
    private HttpListener _listener = new();
    private readonly string _baseUrl = "";
    private readonly byte[] _video = new byte[5000];
    private readonly string _assets = Path.Combine(Path.GetTempPath(), "ccp-audio-chunk-" + Guid.NewGuid().ToString("N"));
    private readonly Func<string>? _oldProvider = CorePaths.EffectiveAssetsProvider;

    public AudioChunkPipelineTests()
    {
        VideoDownloader.TrustLoopbackForTests = true; // loopback http listener; AudioSyncUrlRules refuses it in production
        new Random(7).NextBytes(_video);
        // HttpListener cannot bind port 0, so it claims a random port itself and retries on a clash
        // (no reserve-then-close window another process could steal).
        var rng = new Random();
        for (var attempt = 0; ; attempt++)
        {
            _baseUrl = $"http://127.0.0.1:{rng.Next(20000, 60000)}";
            _listener.Prefixes.Add(_baseUrl + "/");
            try { _listener.Start(); break; }
            catch (HttpListenerException) when (attempt < 50)
            {
                _listener = new HttpListener();
            }
        }
        _ = ServeAsync();
        Directory.CreateDirectory(_assets);
        CorePaths.EffectiveAssetsProvider = () => _assets;
    }

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); } catch { return; }
            ctx.Response.ContentLength64 = _video.Length;
            await ctx.Response.OutputStream.WriteAsync(_video);
            ctx.Response.Close();
        }
    }

    public void Dispose()
    {
        _listener.Close();
        CorePaths.EffectiveAssetsProvider = _oldProvider;
        try { Directory.Delete(_assets, true); } catch { }
    }

    private static AudioSyncSettings Settings() => new() { ChunkDurationSeconds = 60 };

    [Fact]
    public void MediaTemp_IsAssetsDotTemp_AndFallsBackToSystemTempWhenAssetsFail()
    {
        var expected = Path.Combine(_assets, ".temp");
        Assert.Equal(expected, CorePaths.MediaTemp());
        Assert.True(Directory.Exists(expected));

        CorePaths.EffectiveAssetsProvider = () => throw new IOException("no assets");
        Assert.Equal(Path.GetTempPath(), CorePaths.MediaTemp());
    }

    [Theory]
    [InlineData("https://x.test/clip.MP4?sig=1", true)]
    [InlineData("https://x.test/a.webm", true)]
    [InlineData("https://cdn.x.test/abc", true)]
    [InlineData("https://x.test/video/123", true)]
    [InlineData("https://x.test/page.html", false)]
    [InlineData("", false)]
    public void IsLikelyVideoUrl_MatchesExtensionsAndCdnPatterns(string url, bool expected)
        => Assert.Equal(expected, VideoDownloader.IsLikelyVideoUrl(url));

    [Fact]
    public void DownloadProgress_PercentIsNullWithoutATotal()
    {
        Assert.Equal(25, new DownloadProgressEventArgs(250, 1000).PercentComplete);
        Assert.Null(new DownloadProgressEventArgs(250, null).PercentComplete);
    }

    [Fact]
    public async Task DownloadAsync_WritesTheVideoIntoMediaTemp_AndReportsTheFinalTotal()
    {
        using var downloader = new VideoDownloader();
        DownloadProgressEventArgs? last = null;
        downloader.ProgressChanged += (_, e) => last = e;

        var path = await downloader.DownloadAsync(_baseUrl + "/v.mp4", TestContext.Current.CancellationToken);

        Assert.Equal(Path.Combine(_assets, ".temp"), Path.GetDirectoryName(path));
        Assert.StartsWith("haptic_video_", Path.GetFileName(path));
        Assert.Equal(_video, File.ReadAllBytes(path));
        Assert.Equal(100, last!.PercentComplete);
        File.Delete(path);
    }

    [Fact]
    public void Initialize_SplitsTheDurationIntoChunks_LastOneClamped()
    {
        using var chunks = new ChunkManager(Settings(), (_, _, _, _) => Array.Empty<float>());
        chunks.Initialize(_baseUrl + "/v.mp4", TimeSpan.FromSeconds(150));

        Assert.Equal(0, chunks.GetChunkIndexForTime(TimeSpan.FromSeconds(59)));
        Assert.Equal(2, chunks.GetChunkIndexForTime(TimeSpan.FromSeconds(130)));
        Assert.False(chunks.IsFirstChunkReady);
        Assert.False(chunks.IsChunkReady(3));
    }

    [Fact]
    public async Task FirstChunk_DownloadsOnce_DecodesItsRangeOnly_AndFillsTheTrack()
    {
        var calls = new List<(string Path, TimeSpan Start, TimeSpan End)>();
        float[] Decode(string path, TimeSpan start, TimeSpan end, System.Threading.CancellationToken _)
        {
            lock (calls) calls.Add((path, start, end));
            var samples = new float[44100 * 2];
            for (int i = 0; i < samples.Length; i++) samples[i] = (float)Math.Sin(i * 0.05) * 0.8f;
            return samples;
        }

        var chunks = new ChunkManager(Settings(), Decode);
        AudioChunk? ready = null;
        chunks.ChunkReady += (_, c) => ready = c;
        chunks.Initialize(_baseUrl + "/v.mp4", TimeSpan.FromSeconds(150));

        await chunks.StartFirstChunkAsync(TestContext.Current.CancellationToken);
        await chunks.EnsureChunkReadyAsync(2, TestContext.Current.CancellationToken);

        Assert.True(chunks.IsFirstChunkReady);
        Assert.True(chunks.IsChunkReady(2));
        Assert.False(chunks.IsChunkReady(1));
        Assert.Equal(2, ready!.Index);
        Assert.True(chunks.Track.IsChunkLoaded(0));
        Assert.Equal(2, calls.Count);
        Assert.Equal(calls[0].Path, calls[1].Path); // downloaded once, reused for every chunk
        Assert.Equal((TimeSpan.Zero, TimeSpan.FromSeconds(60)), (calls[0].Start, calls[0].End));
        Assert.Equal((TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(150)), (calls[1].Start, calls[1].End));
        Assert.Equal(_video, File.ReadAllBytes(calls[0].Path));

        chunks.Dispose();
        Assert.False(File.Exists(calls[0].Path)); // the cached video goes with the manager
    }

    /// <summary>A decoder for the buffering tests: chunk 0 decodes at once, every other chunk counts its starts and
    /// holds until the test opens its gate, giving up when its token is cancelled as the real decoder does.</summary>
    private sealed class HeldDecoder
    {
        public readonly Dictionary<int, int> Starts = new();
        public readonly Dictionary<int, int> Cancelled = new();
        public readonly System.Threading.ManualResetEventSlim Gate = new(false);
        private readonly System.Threading.SemaphoreSlim _entered = new(0);

        public float[] Decode(string path, TimeSpan start, TimeSpan end, System.Threading.CancellationToken ct)
        {
            var index = (int)(start.TotalSeconds / 60);
            var samples = new float[44100];
            for (int i = 0; i < samples.Length; i++) samples[i] = (float)Math.Sin(i * 0.05) * 0.8f;
            if (index == 0) return samples;
            lock (Starts) Starts[index] = Starts.GetValueOrDefault(index) + 1;
            _entered.Release();
            try { Gate.Wait(ct); }
            catch (OperationCanceledException) { lock (Starts) Cancelled[index] = Cancelled.GetValueOrDefault(index) + 1; throw; }
            return samples;
        }

        public bool WaitEntered(int ms = 5000) => _entered.Wait(ms);
        public int StartsOf(int index) { lock (Starts) return Starts.GetValueOrDefault(index); }
        public int CancelsOf(int index) { lock (Starts) return Cancelled.GetValueOrDefault(index); }
    }

    private static void WaitUntil(Func<bool> done, string what)
        => Assert.True(System.Threading.SpinWait.SpinUntil(done, 5000), what);

    /// <summary>Preview bug 33 (SOD's log, 16:30:11): a web video that resumes at 1,030 s starts with the chunk under
    /// the playhead and the next one both unprocessed. Each playback tick started whichever of the two was not yet
    /// running and cancelled the other, so chunks 3 and 4 restarted each other every tick (273 starts in a minute).
    /// The running chunk is the one under the playhead: it is left to finish, and the next chunk starts after it.</summary>
    [Fact]
    public async Task AResumeMidVideo_RunsTheChunkUnderThePlayheadOnce_ThenTheNextOne()
    {
        var decoder = new HeldDecoder();
        using var chunks = new ChunkManager(Settings(), decoder.Decode);
        chunks.Initialize(_baseUrl + "/v.mp4", TimeSpan.FromSeconds(600));
        await chunks.StartFirstChunkAsync(TestContext.Current.CancellationToken);
        Assert.True(chunks.IsFirstChunkReady);

        var resume = TimeSpan.FromSeconds(200);   // chunk 3 of 60 s chunks, chunk 4 not started either
        chunks.CheckBufferAndProcess(resume);
        Assert.True(decoder.WaitEntered(), "chunk 3 never started - the test proves nothing");
        for (int tick = 1; tick <= 12; tick++)   // the page reports the playhead about every 33 ms
        {
            await Task.Delay(35, TestContext.Current.CancellationToken);
            chunks.CheckBufferAndProcess(resume + TimeSpan.FromMilliseconds(33 * tick));
        }
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(1, decoder.StartsOf(3));
        Assert.Equal(0, decoder.CancelsOf(3));
        Assert.Equal(0, decoder.StartsOf(4));

        decoder.Gate.Set();
        WaitUntil(() => chunks.IsChunkReady(3), "chunk 3 never finished");
        chunks.CheckBufferAndProcess(resume + TimeSpan.FromSeconds(1));
        WaitUntil(() => chunks.IsChunkReady(4), "chunk 4 never followed");
        Assert.Equal(1, decoder.StartsOf(3));
        Assert.Equal(1, decoder.StartsOf(4));
    }

    /// <summary>The other half of bug 33: a seek far away still cancels the chunk being worked on, which the playhead
    /// has left, and starts the chunk under the new position.</summary>
    [Fact]
    public async Task ASeekAway_CancelsTheChunkThePlayheadLeft()
    {
        var decoder = new HeldDecoder();
        using var chunks = new ChunkManager(Settings(), decoder.Decode);
        chunks.Initialize(_baseUrl + "/v.mp4", TimeSpan.FromSeconds(600));
        await chunks.StartFirstChunkAsync(TestContext.Current.CancellationToken);

        chunks.CheckBufferAndProcess(TimeSpan.FromSeconds(200));
        Assert.True(decoder.WaitEntered(), "chunk 3 never started");
        chunks.CheckBufferAndProcess(TimeSpan.FromSeconds(400));   // the user jumped to chunk 6
        Assert.True(decoder.WaitEntered(), "chunk 6 never started");
        Assert.Equal(1, decoder.CancelsOf(3));
        Assert.Equal(1, decoder.StartsOf(6));
        Assert.False(chunks.IsChunkReady(3));

        decoder.Gate.Set();
        WaitUntil(() => chunks.IsChunkReady(6), "chunk 6 never finished");
    }

    /// <summary>Two seconds of beats, soft and hard, over a hum, then near silence.</summary>
    private static float[] Beats()
    {
        var samples = new float[44100 * 4];
        for (int i = 0; i < 44100 * 3; i++)
        {
            var beat = i % 22050 < 6000 ? ((i / 22050) % 2 == 0 ? 0.9 : 0.35) : 0.05;
            samples[i] = (float)(beat * (0.6 * Math.Sin(i * 0.012) + 0.3 * Math.Sin(i * 0.45)));
        }
        return samples;
    }

    // ccp-bugs #2052: the sliders were read only while a five-minute chunk was analysed.
    [Theory]
    [InlineData(nameof(AudioSyncSettings.Sensitivity))]
    [InlineData(nameof(AudioSyncSettings.BassWeight))]
    [InlineData(nameof(AudioSyncSettings.RmsWeight))]
    [InlineData(nameof(AudioSyncSettings.OnsetWeight))]
    [InlineData(nameof(AudioSyncSettings.Smoothing))]
    [InlineData(nameof(AudioSyncSettings.MinIntensity))]
    [InlineData(nameof(AudioSyncSettings.MaxIntensity))]
    public async Task ASliderMovedDuringAVideoReshapesTheLoadedChunkWithoutDecodingAgain(string slider)
    {
        var decodes = 0;
        var settings = Settings();
        if (slider == nameof(AudioSyncSettings.MaxIntensity)) settings.Sensitivity = 3.0;   // loud enough to meet the maximum
        using var chunks = new ChunkManager(settings, (_, _, _, _) => { decodes++; return Beats(); });
        chunks.Initialize(_baseUrl + "/v.mp4", TimeSpan.FromSeconds(60));
        await chunks.StartFirstChunkAsync(TestContext.Current.CancellationToken);
        var before = Read(chunks.Track);

        var property = typeof(AudioSyncSettings).GetProperty(slider)!;
        property.SetValue(settings, slider switch
        {
            nameof(AudioSyncSettings.Sensitivity) => 3.0,
            nameof(AudioSyncSettings.Smoothing) => 0.9,
            nameof(AudioSyncSettings.MinIntensity) => 0.5,
            nameof(AudioSyncSettings.MaxIntensity) => 0.5,
            _ => (double)property.GetValue(settings)! > 0.5 ? 0.0 : 1.0,
        });

        // The same levels as a chunk analysed with the new settings from the start.
        var expected = new AudioAnalyzer().Analyze(Beats(), settings);
        WaitUntil(() => chunks.Track.GetIntensityAt(TimeSpan.Zero) == expected[0] && Same(chunks.Track, expected), slider + " never reached the track");
        Assert.NotEqual(before, Read(chunks.Track));
        Assert.Equal(1, decodes);

        static float[] Read(HapticTrack track)
        {
            var levels = new float[300];
            for (int i = 0; i < levels.Length; i++) levels[i] = track.GetIntensityAt(TimeSpan.FromSeconds(i / 100.0));
            return levels;
        }
        static bool Same(HapticTrack track, float[] expected)
        {
            for (int i = 0; i < expected.Length - 1; i++)
                if (Math.Abs(track.GetIntensityAt(TimeSpan.FromSeconds((i + 1e-4) / track.ExactSamplesPerSecond)) - expected[i]) > 0.01) return false;
            return true;
        }
    }

    // ccp-bugs #1971: read at 86 a second instead of 86.13, a five-minute chunk ran almost half a second late by its end.
    [Fact]
    public async Task AHitLateInALongChunkIsReadAtItsOwnTime_AndIsABeat()
    {
        const double hit = 290.0;
        var samples = new float[44100 * 300];
        for (int i = 0; i < samples.Length; i++) samples[i] = (float)(0.02 * Math.Sin(i * 0.01));
        for (int i = 0; i < 6000; i++) samples[(int)(hit * 44100) + i] = (float)(0.9 * Math.Sin(i * 0.015) * Math.Exp(-i / 2500.0));
        using var chunks = new ChunkManager(new AudioSyncSettings { ChunkDurationSeconds = 300, Smoothing = 0 }, (_, _, _, _) => samples);
        chunks.Initialize(_baseUrl + "/v.mp4", TimeSpan.FromSeconds(300));
        await chunks.StartFirstChunkAsync(TestContext.Current.CancellationToken);

        double loudest = 0; float best = -1;
        for (var t = 285.0; t < 295; t += 0.01)
            if (chunks.Track.GetIntensityAt(TimeSpan.FromSeconds(t)) is var level && level > best) (best, loudest) = (level, t);
        Assert.InRange(loudest, hit - 0.08, hit + 0.08);

        var beats = chunks.Track.BeatsAfter(TimeSpan.FromSeconds(hit - 1), TimeSpan.FromSeconds(2));
        Assert.Contains(beats, ms => ms is > 920 and < 1080);
        Assert.Empty(chunks.Track.BeatsAfter(TimeSpan.FromSeconds(400), TimeSpan.FromSeconds(3)));
    }

    // ccp-bugs #2052: a mostly silent video has a quiet threshold of 0, and nothing at all was lifted to the minimum.
    [Theory]
    [InlineData(0.3)]
    [InlineData(0.95)]
    public void SilenceNeverBecomesTheMinimum_InAnyBand(double smoothing)
    {
        const int second = 44100;
        var samples = new float[second * 40];
        for (int i = second; i < second * 3; i++) samples[i] = (float)(0.8 * Math.Sin(i * 0.03) * (i % 11025 < 5000 ? 1 : 0.1));
        var settings = new AudioSyncSettings { MinIntensity = 0.5, Smoothing = smoothing };

        var level = new AudioAnalyzer().Analyze(samples, settings, true, out var low, out var high);

        int At(double seconds) => (int)(seconds * AudioAnalyzer.ExactOutputRate);
        Assert.True(level[At(2)] >= 0.2);
        for (int i = At(5); i < level.Length; i++)
            Assert.True(level[i] < 0.01 && low[i] < 0.01 && high[i] < 0.01, $"frame {i}: {level[i]}, {low[i]}, {high[i]}");
        Assert.Equal(0f, level[0]);
    }

    [Fact]
    public async Task BandSplitSwitchedOnDuringAVideoGetsItsTracks_AndADisposedManagerIgnoresTheSliders()
    {
        var settings = Settings();
        settings.BandSplit = false;
        var chunks = new ChunkManager(settings, (_, _, _, _) => Beats());
        chunks.Initialize(_baseUrl + "/v.mp4", TimeSpan.FromSeconds(60));
        await chunks.StartFirstChunkAsync(TestContext.Current.CancellationToken);
        Assert.False(chunks.LowBandTrack.IsChunkLoaded(0));

        settings.BandSplit = true;
        WaitUntil(() => chunks.LowBandTrack.IsChunkLoaded(0) && chunks.HighBandTrack.IsChunkLoaded(0), "no band tracks");

        chunks.Dispose();
        var level = chunks.Track.GetIntensityAt(TimeSpan.FromSeconds(0.2));
        settings.Smoothing = 0.95;
        await Task.Delay(ChunkManager.ReshapeDelayMs * 3, TestContext.Current.CancellationToken);
        Assert.Equal(level, chunks.Track.GetIntensityAt(TimeSpan.FromSeconds(0.2)));
    }

    [Fact]
    public async Task EmptyDecode_LeavesTheChunkNotReady_AndRaisesNoChunkReady()
    {
        using var chunks = new ChunkManager(Settings(), (_, _, _, _) => Array.Empty<float>());
        var raised = false;
        chunks.ChunkReady += (_, _) => raised = true;
        chunks.Initialize(_baseUrl + "/v.mp4", TimeSpan.FromSeconds(90));

        await chunks.StartFirstChunkAsync(TestContext.Current.CancellationToken);

        Assert.False(chunks.IsFirstChunkReady);
        Assert.False(raised);
    }
}
