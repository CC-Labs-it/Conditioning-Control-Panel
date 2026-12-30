using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using LibVLCSharp.Shared;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>WPF MainWindow.Assets.cs:921-925 uses the shell's video thumbnail. Decode one
/// silent frame with the head's existing VLC instead. Missing codecs leave the placeholder.</summary>
internal static class VideoThumbnail
{
    /// <summary>The tiles of Library > Assets are up to 230 wide on a panel that grows with its window (WPF's were 100).</summary>
    internal const int Side = 360;
    internal const int MaxCacheEntries = 128;
    internal const long MaxCacheBytes = 32L * 1024 * 1024;
    private const string CacheExtension = ".vt1";
    private const int HeaderBytes = 6 + 3 * sizeof(int);
    private static readonly byte[] CacheMagic = "CCPVT1"u8.ToArray();
    private static readonly object CacheLock = new();

    internal static Task<Bitmap?> LoadAsync(string path) => LoadAsync(path, TimeSpan.FromSeconds(5));

    /// <summary>Test seams for <see cref="LoadForAssetsAsync"/> and bounded disk cache directory.</summary>
    internal static Func<bool> IsWindows = OperatingSystem.IsWindows;
    internal static Func<string, Bitmap?> Shell = path => ShellVideoThumbnail.Load(path, _ => null, Side);
    internal static Func<string, Task<Bitmap?>> Portable = LoadCachedAsync;
    internal static Func<string> CacheDirectory = DefaultCacheDirectory;

    private static string DefaultCacheDirectory()
    {
        var userData = CorePaths.UserData;
        return string.IsNullOrWhiteSpace(userData)
            ? Path.Combine(Path.GetTempPath(), "ccp-video-thumbs")
            : Path.Combine(userData, "cache", "video-thumbs");
    }

    /// <summary>The Assets tab's video tiles (audit-c23 item 12): on Windows the shell's own thumbnail, the
    /// frame Explorer shows, as WPF MainWindow.Assets.cs:799-807, 921-925; elsewhere one silent VLC frame.</summary>
    internal static Task<Bitmap?> LoadForAssetsAsync(string path)
        => IsWindows() ? Task.FromResult(Shell(path)) : Portable(path);

    internal static Task<Bitmap?> LoadCachedAsync(string path) => LoadCachedAsync(path, LoadAsync);

    internal static async Task<Bitmap?> LoadCachedAsync(string path, Func<string, Task<Bitmap?>> decode)
    {
        if (!TryGetCacheKey(path, out var key))
            return await decode(path).ConfigureAwait(false);

        var dir = CacheDirectory();
        if (string.IsNullOrWhiteSpace(dir))
            return await decode(path).ConfigureAwait(false);

        var cacheFile = Path.Combine(dir, key + CacheExtension);
        if (TryReadCache(cacheFile) is { } hit)
            return hit;

        var decoded = await decode(path).ConfigureAwait(false);
        if (decoded is WriteableBitmap wb)
            TryWriteCache(dir, cacheFile, wb);
        return decoded;
    }

    internal static WriteableBitmap? CloneWriteableBitmap(WriteableBitmap? source)
    {
        if (source == null) return null;
        var size = source.PixelSize;
        if (size.Width <= 0 || size.Height <= 0) return null;
        var copy = new WriteableBitmap(
            size,
            source.Dpi,
            source.Format ?? PixelFormat.Bgra8888,
            source.AlphaFormat ?? AlphaFormat.Opaque);
        using var srcFb = source.Lock();
        using var dstFb = copy.Lock();
        var rowBytes = (uint)Math.Min(srcFb.RowBytes, dstFb.RowBytes);
        for (var y = 0; y < size.Height; y++)
        {
            Unsafe.CopyBlockUnaligned(
                ref At(dstFb.Address + y * dstFb.RowBytes),
                ref At(srcFb.Address + y * srcFb.RowBytes),
                rowBytes);
        }
        return copy;
    }

    private static ref byte At(IntPtr p) => ref Unsafe.AddByteOffset(ref Unsafe.NullRef<byte>(), p);

    // Per-call observation only: tests inspect the real player and sink without replacing decoding.
    internal static async Task<Bitmap?> LoadAsync(string path, TimeSpan timeout,
        Action<MediaPlayer, VlcFrameSink>? opened = null)
    {
        var vlc = LibVlcAudio.Shared;
        if (vlc == null) return null;
        using var media = new Media(vlc, path, FromType.FromPath);
        media.AddOption(LibVlcSilence.NoAudioOption);
        using var player = new MediaPlayer(vlc);
        var ready = new TaskCompletionSource<Bitmap?>(TaskCreationOptions.RunContinuationsAsynchronously);
        VlcFrameSink? sink = null;
        sink = new VlcFrameSink(player, () => media, _ => { }, () =>
        {
            if (ready.Task.IsCompleted) return;
            WriteableBitmap? copy = null;
            try
            {
                copy = CloneWriteableBitmap(sink!.Bitmap);
                if (!ready.TrySetResult(copy))
                {
                    copy?.Dispose();
                    copy = null;
                }
            }
            catch
            {
                copy?.Dispose();
                ready.TrySetResult(null);
            }
        }, decodeWidth: Side);
        Bitmap? result = null;
        try
        {
            opened?.Invoke(player, sink);
            if (player.Play(media)) result = await ready.Task.WaitAsync(timeout).ConfigureAwait(false);
        }
        catch { } // Corrupt/unsupported media: WPF leaves its placeholder too.
        finally
        {
            // Stop joins the decoder before freeing its callback buffer. Never block the UI.
            await Task.Run(player.Stop).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                ready.TrySetResult(null); // queued blits must not create an unowned bitmap after timeout
                sink.Free();
            });
        }
        // A frame can race the timeout; dispose it if the caller will never receive it.
        if (result == null && ready.Task.IsCompletedSuccessfully) ready.Task.Result?.Dispose();
        return result;
    }

    private static bool TryGetCacheKey(string? path, out string cacheKey)
    {
        cacheKey = "";
        if (string.IsNullOrWhiteSpace(path)) return false;
        string fullPath;
        try { fullPath = Path.GetFullPath(path); }
        catch { return false; }

        if (Path.GetFileName(fullPath).StartsWith("ccp_temp_", StringComparison.Ordinal)) return false;
        if (IsUnderDirectory(fullPath, Path.GetTempPath())) return false;
        var mediaTemp = CorePaths.MediaTemp();
        if (!string.IsNullOrWhiteSpace(mediaTemp) && IsUnderDirectory(fullPath, mediaTemp)) return false;

        try
        {
            var info = new FileInfo(fullPath);
            if (!info.Exists) return false;
            var payload = $"{fullPath}\0{info.Length}\0{info.LastWriteTimeUtc.Ticks}\0{Side}";
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
            cacheKey = Convert.ToHexString(hash).ToLowerInvariant();
            return true;
        }
        catch { return false; }
    }

    private static bool IsUnderDirectory(string fullPath, string dirPath)
    {
        try
        {
            var dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dirPath));
            if (string.IsNullOrEmpty(dir)) return false;
            return fullPath.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || fullPath.StartsWith(dir + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static WriteableBitmap? TryReadCache(string cacheFile)
    {
        try
        {
            if (!File.Exists(cacheFile)) return null;
            using (var fs = new FileStream(cacheFile, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (fs.Length < HeaderBytes)
                {
                    fs.Dispose();
                    DeleteQuiet(cacheFile);
                    return null;
                }
                Span<byte> header = stackalloc byte[HeaderBytes];
                fs.ReadExactly(header);
                if (!header[..6].SequenceEqual(CacheMagic))
                {
                    fs.Dispose();
                    DeleteQuiet(cacheFile);
                    return null;
                }
                int width = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(6, 4));
                int height = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(10, 4));
                int rowBytes = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(14, 4));
                if (width < 1 || width > Side || height < 1 || height > Side || rowBytes != width * 4)
                {
                    fs.Dispose();
                    DeleteQuiet(cacheFile);
                    return null;
                }
                long expectedLength = HeaderBytes + (long)height * rowBytes;
                if (fs.Length != expectedLength)
                {
                    fs.Dispose();
                    DeleteQuiet(cacheFile);
                    return null;
                }
                var wb = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
                try
                {
                    using var fb = wb.Lock();
                    var rowBuffer = new byte[rowBytes];
                    for (var y = 0; y < height; y++)
                    {
                        fs.ReadExactly(rowBuffer);
                        Marshal.Copy(rowBuffer, 0, fb.Address + y * fb.RowBytes, rowBytes);
                    }
                }
                catch
                {
                    wb.Dispose();
                    throw;
                }
                TouchThrottled(cacheFile);
                return wb;
            }
        }
        catch
        {
            DeleteQuiet(cacheFile);
            return null;
        }
    }

    private static void TryWriteCache(string dir, string cacheFile, WriteableBitmap wb)
    {
        if ((wb.Format ?? PixelFormat.Bgra8888) != PixelFormat.Bgra8888) return;
        var size = wb.PixelSize;
        if (size.Width < 1 || size.Width > Side || size.Height < 1 || size.Height > Side) return;

        string? tmp = null;
        try
        {
            Directory.CreateDirectory(dir);
            tmp = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(cacheFile)}.{Guid.NewGuid():N}.tmp");
            int rowBytes = size.Width * 4;
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                Span<byte> header = stackalloc byte[HeaderBytes];
                CacheMagic.CopyTo(header);
                BinaryPrimitives.WriteInt32LittleEndian(header.Slice(6, 4), size.Width);
                BinaryPrimitives.WriteInt32LittleEndian(header.Slice(10, 4), size.Height);
                BinaryPrimitives.WriteInt32LittleEndian(header.Slice(14, 4), rowBytes);
                fs.Write(header);

                using var fb = wb.Lock();
                var rowBuffer = new byte[rowBytes];
                for (var y = 0; y < size.Height; y++)
                {
                    Marshal.Copy(fb.Address + y * fb.RowBytes, rowBuffer, 0, rowBytes);
                    fs.Write(rowBuffer);
                }
                fs.Flush();
            }
            lock (CacheLock)
            {
                File.Move(tmp, cacheFile, overwrite: true);
                tmp = null;
                EnforceCacheBudget(dir, cacheFile);
            }
        }
        catch
        {
            if (tmp != null) DeleteQuiet(tmp);
        }
    }

    private static void EnforceCacheBudget(string dir, string keepPath)
    {
        try
        {
            var files = new DirectoryInfo(dir).EnumerateFiles("*" + CacheExtension).ToList();
            if (files.Count == 0) return;
            long totalBytes = files.Sum(f => f.Length);
            if (files.Count <= MaxCacheEntries && totalBytes <= MaxCacheBytes) return;

            var keepFull = Path.GetFullPath(keepPath);
            int remaining = files.Count;
            foreach (var file in files.OrderBy(f => f.LastWriteTimeUtc))
            {
                if (remaining <= MaxCacheEntries && totalBytes <= MaxCacheBytes) break;
                if (string.Equals(file.FullName, keepFull, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    long len = file.Length;
                    file.Delete();
                    remaining--;
                    totalBytes -= len;
                }
                catch { }
            }
        }
        catch { }
    }

    private static void TouchThrottled(string cacheFile)
    {
        try
        {
            var now = DateTime.UtcNow;
            if (now - File.GetLastWriteTimeUtc(cacheFile) > TimeSpan.FromSeconds(60))
                File.SetLastWriteTimeUtc(cacheFile, now);
        }
        catch { }
    }

    private static void DeleteQuiet(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
