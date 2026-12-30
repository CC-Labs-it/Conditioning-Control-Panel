using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using LibVLCSharp.Shared;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class VideoThumbnailTests
{
    // WPF MainWindow.Assets.cs:921-925: real thumbnail extraction, off-thread and silent.
    [Fact]
    public Task RealAudioClipProducesASilentSmallFrameAndFreesTheDecoder() => Run(async () =>
    {
        var clip = Path.Combine(AppContext.BaseDirectory, "Assets", "help-clip-audio-2s.mp4");
        // Positive control: this fixture and audio callback really detect decoded audio.
        var heard = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var media = new Media(LibVlcAudio.Shared!, clip, FromType.FromPath))
        using (var player = new MediaPlayer(LibVlcAudio.Shared!))
        {
            player.SetAudioFormat("S16N", 48000, 1);
            player.SetAudioCallbacks((_, _, count, _) => { if (count > 0) heard.TrySetResult(); }, null, null, null, null);
            media.AddOption(":no-video");
            try { Assert.True(player.Play(media)); await heard.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
            finally { await Task.Run(player.Stop); }
        }
        MediaPlayer? decoder = null;
        VlcFrameSink? frames = null;
        var samples = 0;
        var decodedWidth = 0;
        using var thumbnail = await VideoThumbnail.LoadAsync(clip, TimeSpan.FromSeconds(10), (player, sink) =>
        {
            decoder = player;
            frames = sink;
            player.SetAudioFormat("S16N", 48000, 1);
            player.SetAudioCallbacks((_, _, count, _) => Interlocked.Add(ref samples, (int)count), null, null, null, null);
            // Stop precedes Free. Observe the decoder-sized bitmap, before the final copy/resize.
            player.Stopped += (_, _) => decodedWidth = sink.Bitmap?.PixelSize.Width ?? 0;
        });
        Assert.NotNull(thumbnail); // fails if the production decoder always returns null
        Assert.IsType<global::Avalonia.Media.Imaging.WriteableBitmap>(thumbnail);
        Assert.Equal(VideoThumbnail.Side, thumbnail.PixelSize.Width);
        Assert.InRange(thumbnail.PixelSize.Height, 1, VideoThumbnail.Side);
        Assert.Equal(VideoThumbnail.Side, decodedWidth); // fails if resizing happens only after a full-size UI copy
        Assert.Equal(0, samples);
        Assert.True(frames!.FrameCount > 0);
        Assert.True(frames.Freed);
        Assert.Null(frames.Bitmap);
        Assert.Equal(IntPtr.Zero, decoder!.NativeReference);
        Assert.False(OpenWindows.OpenedSinceMark); // a thumbnail is not a visible panic surface
    });

    // WPF MainWindow.Assets.cs:940-948: failed thumbnails leave the placeholder and finish loading.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task FailureAndExpiredDeadlineFreeTheNativePlayerAndBuffer(bool expired) => Run(async () =>
    {
        var invalid = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(invalid, new byte[16]);
            var path = expired ? Path.Combine(AppContext.BaseDirectory, "Assets", "help-clip-audio-2s.mp4") : invalid;
            MediaPlayer? decoder = null;
            VlcFrameSink? frames = null;
            using var thumbnail = await VideoThumbnail.LoadAsync(path,
                expired ? TimeSpan.Zero : TimeSpan.FromMilliseconds(250), (player, sink) => { decoder = player; frames = sink; });
            Assert.Null(thumbnail);
            Assert.NotNull(decoder);
            Assert.True(frames!.Freed);
            Assert.Null(frames.Bitmap);
            Assert.Equal(IntPtr.Zero, decoder.NativeReference);
            Assert.False(OpenWindows.OpenedSinceMark);
        }
        finally { File.Delete(invalid); }
    });

    [Fact]
    public Task CloneWriteableBitmapProducesIndependentReadablePixelCopy() => Run(() =>
    {
        var src = new global::Avalonia.Media.Imaging.WriteableBitmap(
            new PixelSize(4, 3),
            new Vector(96, 96),
            global::Avalonia.Platform.PixelFormat.Bgra8888,
            global::Avalonia.Platform.AlphaFormat.Opaque);
        using (var fb = src.Lock())
        {
            for (int y = 0; y < 3; y++)
                for (int x = 0; x < 4; x++)
                    System.Runtime.InteropServices.Marshal.WriteInt32(fb.Address + y * fb.RowBytes + x * 4, unchecked((int)0xFF112233));
        }

        using var copy = VideoThumbnail.CloneWriteableBitmap(src);
        src.Dispose();

        Assert.NotNull(copy);
        Assert.Equal(new PixelSize(4, 3), copy.PixelSize);
        using var copyFb = copy.Lock();
        Assert.Equal(unchecked((int)0xFF112233), System.Runtime.InteropServices.Marshal.ReadInt32(copyFb.Address));
        return Task.CompletedTask;
    });

    [Fact]
    public Task LoadCachedAsyncCachesInIsolatedDirSkipsTempMediaAndRecoversFromCorruptEntry() => Run(async () =>
    {
        var clip = Path.Combine(AppContext.BaseDirectory, "Assets", "help-clip-audio-2s.mp4");
        var cacheDir = Directory.CreateTempSubdirectory("ccp-vt-cache-").FullName;
        var tempRoot = Directory.CreateTempSubdirectory("ccp-vt-skip-").FullName;
        var oldCacheDir = VideoThumbnail.CacheDirectory;
        VideoThumbnail.CacheDirectory = () => cacheDir;
        try
        {
            // 1. Cold miss writes cache entry via real VLC decode; second call hits disk without invoking decoder.
            using var first = await VideoThumbnail.LoadCachedAsync(clip);
            Assert.NotNull(first);
            Assert.IsType<global::Avalonia.Media.Imaging.WriteableBitmap>(first);
            var cachedFiles = Directory.GetFiles(cacheDir, "*.vt1");
            var cacheFile = Assert.Single(cachedFiles);

            using var hit = await VideoThumbnail.LoadCachedAsync(clip, _ => throw new InvalidOperationException("cache hit should not decode"));
            Assert.NotNull(hit);
            Assert.Equal(first.PixelSize, hit.PixelSize);

            // 2. Corrupt cache entry is deleted and falls back cleanly to decoding.
            File.WriteAllBytes(cacheFile, new byte[] { 1, 2, 3, 4 });
            var fallbackCalls = 0;
            using var recovered = await VideoThumbnail.LoadCachedAsync(clip, p => { fallbackCalls++; return VideoThumbnail.LoadAsync(p); });
            Assert.Equal(1, fallbackCalls);
            Assert.NotNull(recovered);
            Assert.Single(Directory.GetFiles(cacheDir, "*.vt1"));

            // 3. Temp paths (Path.GetTempPath(), CorePaths.MediaTemp(), ccp_temp_*) and missing files are never cached.
            var inTemp = Path.Combine(tempRoot, "temp_vid.mp4");
            File.Copy(clip, inTemp);
            var ccpTemp = Path.Combine(AppContext.BaseDirectory, "Assets", $"ccp_temp_{Guid.NewGuid():N}.mp4");
            File.Copy(clip, ccpTemp);
            try
            {
                var beforeCount = Directory.GetFiles(cacheDir, "*.vt1").Length;
                using var tempDecoded = await VideoThumbnail.LoadCachedAsync(inTemp);
                using var ccpTempDecoded = await VideoThumbnail.LoadCachedAsync(ccpTemp);
                using var missingDecoded = await VideoThumbnail.LoadCachedAsync(Path.Combine(tempRoot, "missing.mp4"));
                Assert.NotNull(tempDecoded);
                Assert.NotNull(ccpTempDecoded);
                Assert.Null(missingDecoded);
                Assert.Equal(beforeCount, Directory.GetFiles(cacheDir, "*.vt1").Length);
            }
            finally { if (File.Exists(ccpTemp)) File.Delete(ccpTemp); }
        }
        finally
        {
            VideoThumbnail.CacheDirectory = oldCacheDir;
            try { Directory.Delete(cacheDir, true); } catch { }
            try { Directory.Delete(tempRoot, true); } catch { }
        }
    });

    [Fact]
    public Task LoadCachedAsyncEnforcesMaxEntriesAndMaxBytesBudget() => Run(async () =>
    {
        var clip = Path.Combine(AppContext.BaseDirectory, "Assets", "help-clip-audio-2s.mp4");
        var cacheDir = Directory.CreateTempSubdirectory("ccp-vt-evict-").FullName;
        var oldCacheDir = VideoThumbnail.CacheDirectory;
        VideoThumbnail.CacheDirectory = () => cacheDir;
        try
        {
            var baseUtc = DateTime.UtcNow.AddHours(-3);
            for (int i = 0; i < VideoThumbnail.MaxCacheEntries + 5; i++)
            {
                var path = Path.Combine(cacheDir, $"seed-{i:D4}.vt1");
                File.WriteAllBytes(path, new byte[64]);
                File.SetLastWriteTimeUtc(path, baseUtc.AddSeconds(i));
            }

            using var decoded = await VideoThumbnail.LoadCachedAsync(clip);
            Assert.NotNull(decoded);

            var remaining = new DirectoryInfo(cacheDir).GetFiles("*.vt1");
            Assert.Equal(VideoThumbnail.MaxCacheEntries, remaining.Length);
            Assert.True(remaining.Sum(f => f.Length) <= VideoThumbnail.MaxCacheBytes);
            Assert.DoesNotContain(remaining, f => f.Name == "seed-0000.vt1");
            Assert.Contains(remaining, f => f.Name != $"seed-0000.vt1" && !f.Name.StartsWith("seed-", StringComparison.Ordinal));
        }
        finally
        {
            VideoThumbnail.CacheDirectory = oldCacheDir;
            try { Directory.Delete(cacheDir, true); } catch { }
        }
    });

    private static Task Run(Func<Task> test) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        // Required, not skipped: these tests must actually exercise the production native decoder.
        if (LibVlcAudio.Shared == null) _ = new LibVlcAudio("--aout=dummy");
        await test();
    });
}
