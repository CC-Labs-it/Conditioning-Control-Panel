using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Transfer;
using LibVLCSharp.Shared;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// The video engine behind the Goon Assets cache (CCP.Core VideoTranscodeLane), seeded at start as WPF seeds
    /// WinRtVideoTranscoder (App.xaml.cs:271). Every target (720p H.264 at 85% of the source bitrate, the 426x240 silent
    /// two-second preview at 15 fps) comes from the lane; only the engine differs. Windows runs WPF's own engine, the WinRT
    /// MediaTranscoder, through the CCP.Ocr.Windows helper published beside the head (this TFM cannot reference WinRT).
    /// Linux runs the libVLC the head already plays through, as a stream-output transcode to MP4; a libVLC with no H.264
    /// encoder writes a file with no picture, which is refused as no-decoder, the lane's honest answer.
    /// </summary>
    internal static class VideoTranscodeEngines
    {
        internal static void Install()
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    if (!WindowsMediaHelper.Available) { Log.Information("[Transfer] no media helper beside the exe; videos over 5 MB stay as they are"); return; }
                    VideoTranscodeLane.Probe = WindowsMediaHelper.ProbeAsync;
                    VideoTranscodeLane.Transcode = WindowsMediaHelper.TranscodeAsync;
                    VideoTranscodeLane.Preview = WindowsMediaHelper.PreviewAsync;
                }
                else
                {
                    VideoTranscodeLane.Probe = LibVlcTranscoder.ProbeAsync;
                    VideoTranscodeLane.Transcode = LibVlcTranscoder.TranscodeAsync;
                    VideoTranscodeLane.Preview = LibVlcTranscoder.PreviewAsync;
                }
            }
            catch (Exception ex) { Log.Warning("[Transfer] video engine install failed: {E}", ex.Message); }
        }

        /// <summary>The transcode target for a probe, as WinRtVideoTranscoder.TranscodeAsync sets its profile: 0 x 0 keeps
        /// the 720p profile's own size when the source size is unknown.</summary>
        internal static (long Bitrate, uint W, uint H) TranscodeTarget(VideoTranscodeLane.VideoProbe? probe)
        {
            long bitrate = VideoTranscodeLane.TargetBitrateFor(probe?.Bitrate ?? 0);
            if (probe is { Width: > 0, Height: > 0 } p)
            {
                var (w, h) = VideoTranscodeLane.FitEven(p.Width, p.Height, VideoTranscodeLane.MaxWidth, VideoTranscodeLane.MaxHeight);
                return (bitrate, w, h);
            }
            return (bitrate, 0, 0);
        }

        /// <summary>WinRtVideoTranscoder.MakePreviewAsync's size and trim window.</summary>
        internal static (uint W, uint H, double StartMs, double StopMs) PreviewTarget(VideoTranscodeLane.VideoProbe? probe)
        {
            var (w, h) = probe is { Width: > 0, Height: > 0 } p
                ? VideoTranscodeLane.FitEven(p.Width, p.Height, VideoTranscodeLane.PreviewWidth, VideoTranscodeLane.PreviewHeight)
                : ((uint)VideoTranscodeLane.PreviewWidth, (uint)VideoTranscodeLane.PreviewHeight);
            var (start, stop) = VideoTranscodeLane.PreviewWindow(probe?.DurMs ?? 0);
            return (w, h, start, stop);
        }

        internal static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    /// <summary>Windows: WPF's WinRT engine in CCP.Ocr.Windows.exe (MediaTranscode.cs there). One process per job, stdout
    /// lines only; a cancel kills it.</summary>
    internal static class WindowsMediaHelper
    {
        private static string HelperPath => Path.Combine(AppContext.BaseDirectory, "CCP.Ocr.Windows.exe");
        internal static bool Available => OperatingSystem.IsWindows() && File.Exists(HelperPath);
        private const int Unsupported = 3;

        /// <summary>Runs the helper with <paramref name="args"/>, handing each stdout line on; the exit code. A seam for tests.</summary>
        internal static Func<string[], Action<string>, CancellationToken, Task<int>> Run = RunHelperAsync;

        internal static async Task<VideoTranscodeLane.VideoProbe?> ProbeAsync(string path, CancellationToken ct)
        {
            string? json = null;
            int code = await Run(new[] { "probe", path }, line => json ??= line, ct).ConfigureAwait(false);
            if (code != 0 || string.IsNullOrWhiteSpace(json) || json.Trim() == "null") return null;
            var o = JObject.Parse(json);
            return new VideoTranscodeLane.VideoProbe((int?)o["w"] ?? 0, (int?)o["h"] ?? 0, (int?)o["durMs"] ?? 0, (long?)o["bitrate"] ?? 0);
        }

        internal static async Task<VideoTranscodeLane.TranscodeResult> TranscodeAsync(string srcPath, string tmpOut,
            VideoTranscodeLane.VideoProbe? probe, Action<double>? onProgress, CancellationToken ct)
        {
            var (bitrate, w, h) = VideoTranscodeEngines.TranscodeTarget(probe);
            int code = await Run(new[] { "transcode", srcPath, tmpOut, Num(bitrate), Num(w), Num(h) }, line =>
            {
                if (onProgress == null || !line.StartsWith("progress ", StringComparison.Ordinal)) return;
                if (double.TryParse(line.AsSpan(9), NumberStyles.Float, CultureInfo.InvariantCulture, out var p))
                    try { onProgress(p); } catch { /* a UI subscriber must never kill an encode */ }
            }, ct).ConfigureAwait(false);
            Settle(code, srcPath, tmpOut, ct);
            // WPF reports the profile's size; 0 x 0 = the 720p profile's own.
            int outW = w > 0 ? (int)w : VideoTranscodeLane.MaxWidth, outH = h > 0 ? (int)h : VideoTranscodeLane.MaxHeight;
            return new VideoTranscodeLane.TranscodeResult(tmpOut, "mp4", "avc1", outW, outH, probe?.DurMs ?? 0, new FileInfo(tmpOut).Length);
        }

        internal static async Task<long> PreviewAsync(string srcPath, string tmpOut, VideoTranscodeLane.VideoProbe? probe, CancellationToken ct)
        {
            var (w, h, start, stop) = VideoTranscodeEngines.PreviewTarget(probe);
            int code = await Run(new[] { "preview", srcPath, tmpOut, Num(VideoTranscodeLane.PreviewBitrate), Num(w), Num(h),
                Num(VideoTranscodeLane.PreviewFps), Num(start), Num(stop) }, _ => { }, ct).ConfigureAwait(false);
            Settle(code, srcPath, tmpOut, ct);
            return new FileInfo(tmpOut).Length;
        }

        private static string Num(double v) => v.ToString(CultureInfo.InvariantCulture);

        private static void Settle(int code, string srcPath, string tmpOut, CancellationToken ct)
        {
            if (ct.IsCancellationRequested) { VideoTranscodeEngines.TryDelete(tmpOut); throw new OperationCanceledException(ct); }
            if (code == 0 && File.Exists(tmpOut)) return;
            VideoTranscodeEngines.TryDelete(tmpOut);
            if (code == Unsupported)
            {
                Log.Information("[Transfer] Windows cannot transcode {Path}", srcPath);
                throw new TranscodeUnsupportedException(TransferFailReasons.NoDecoder);
            }
            throw new IOException("media helper exit " + code);
        }

        private static async Task<int> RunHelperAsync(string[] args, Action<string> onLine, CancellationToken ct)
        {
            var info = new ProcessStartInfo(HelperPath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8 };
            foreach (var a in args) info.ArgumentList.Add(a);
            using var process = Process.Start(info) ?? throw new IOException("media helper did not start");
            using var job = WindowsHelperJob.Attach(process);
            using var reg = ct.Register(() => { try { process.Kill(entireProcessTree: true); } catch { } });
            string? line;
            while ((line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) != null) onLine(line);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            return process.ExitCode;
        }
    }

    /// <summary>Linux: a libVLC stream-output transcode on an engine of its own (a wedged encode never touches the
    /// shared audio and video engine). Checked with cvlc 3.0.20 on Ubuntu 24.04: 12 s of 1080p to 720p H.264 Main/AAC MP4
    /// in 1.3 s, the preview to 426x240 15 fps with no audio track; an encoder libVLC lacks yields a file with no video.</summary>
    internal static class LibVlcTranscoder
    {
        private static LibVLC? _engine;
        private static readonly object Gate = new();
        /// <summary>The video encoders tried in turn: libVLC's x264 module, then libavcodec's H.264.</summary>
        internal static readonly string[] Encoders = { "x264{profile=main,preset=veryfast}", "avcodec{codec=h264}" };

        private static LibVLC Engine()
        {
            lock (Gate)
            {
                if (_engine != null) return _engine;
                LibVlcAudio.InitializeNative();
                return _engine = new LibVLC("--quiet", "--no-sub-autodetect-file", "--no-lua");
            }
        }

        internal static string TranscodeChain(string encoder, long bitrate, uint w, uint h, string dst) =>
            "#transcode{vcodec=h264,venc=" + encoder + ",vb=" + (bitrate / 1000).ToString(CultureInfo.InvariantCulture)
            + (w > 0 && h > 0 ? ",width=" + w + ",height=" + h : ",width=" + VideoTranscodeLane.MaxWidth + ",height=" + VideoTranscodeLane.MaxHeight)
            + ",acodec=mp4a,ab=128,channels=2,samplerate=44100}:std{access=file,mux=mp4,dst=" + Quote(dst) + "}";

        internal static string PreviewChain(string encoder, uint w, uint h, string dst) =>
            "#transcode{vcodec=h264,venc=" + encoder + ",vb=" + (VideoTranscodeLane.PreviewBitrate / 1000).ToString(CultureInfo.InvariantCulture)
            + ",width=" + w + ",height=" + h + ",fps=" + VideoTranscodeLane.PreviewFps
            + ",acodec=none}:std{access=file,mux=mp4,dst=" + Quote(dst) + "}";

        // sout option values: a path in single quotes, any quote or backslash escaped.
        private static string Quote(string path) => "'" + path.Replace("\\", "\\\\").Replace("'", "\\'") + "'";

        internal static async Task<VideoTranscodeLane.VideoProbe?> ProbeAsync(string path, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            using var media = new Media(Engine(), path, FromType.FromPath);
            var status = await LibVlcAudio.ParseAsync(media, MediaParseOptions.ParseLocal, 5000).ConfigureAwait(false);
            if (status != MediaParsedStatus.Done) return null;
            var video = media.Tracks.FirstOrDefault(t => t.TrackType == TrackType.Video);
            int w = (int)video.Data.Video.Width, h = (int)video.Data.Video.Height;
            int durMs = (int)Math.Clamp(media.Duration, 0, int.MaxValue);
            long bytes = new FileInfo(path).Length;
            long bitrate = durMs > 0 ? bytes * 8000 / durMs : 0;
            if (w <= 0 && h <= 0 && durMs <= 0) return null;
            return new VideoTranscodeLane.VideoProbe(w, h, durMs, bitrate);
        }

        internal static async Task<VideoTranscodeLane.TranscodeResult> TranscodeAsync(string srcPath, string tmpOut,
            VideoTranscodeLane.VideoProbe? probe, Action<double>? onProgress, CancellationToken ct)
        {
            var (bitrate, w, h) = VideoTranscodeEngines.TranscodeTarget(probe);
            var size = await RunChainAsync(srcPath, tmpOut, enc => TranscodeChain(enc, bitrate, w, h, tmpOut),
                Array.Empty<string>(), onProgress, ct).ConfigureAwait(false);
            return new VideoTranscodeLane.TranscodeResult(tmpOut, "mp4", "avc1", size.W, size.H, probe?.DurMs ?? 0, new FileInfo(tmpOut).Length);
        }

        internal static async Task<long> PreviewAsync(string srcPath, string tmpOut, VideoTranscodeLane.VideoProbe? probe, CancellationToken ct)
        {
            var (w, h, start, stop) = VideoTranscodeEngines.PreviewTarget(probe);
            var trim = new[] { global::ConditioningControlPanel.Services.LibVlcSilence.NoAudioOption, ":start-time=" + (start / 1000).ToString("0.###", CultureInfo.InvariantCulture),
                ":stop-time=" + (stop / 1000).ToString("0.###", CultureInfo.InvariantCulture) };
            await RunChainAsync(srcPath, tmpOut, enc => PreviewChain(enc, w, h, tmpOut), trim, null, ct).ConfigureAwait(false);
            return new FileInfo(tmpOut).Length;
        }

        /// <summary>Each encoder in turn until one writes a picture; none = no-decoder.</summary>
        private static async Task<(int W, int H)> RunChainAsync(string srcPath, string tmpOut, Func<string, string> chain,
            string[] extra, Action<double>? onProgress, CancellationToken ct)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(tmpOut)!);
            if (!File.Exists(srcPath)) throw new TranscodeUnsupportedException("io: missing source");
            foreach (var encoder in Encoders)
            {
                ct.ThrowIfCancellationRequested();
                VideoTranscodeEngines.TryDelete(tmpOut);
                bool ended = await RunOnceAsync(srcPath, chain(encoder), extra, onProgress, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested) { VideoTranscodeEngines.TryDelete(tmpOut); throw new OperationCanceledException(ct); }
                if (ended && File.Exists(tmpOut) && new FileInfo(tmpOut).Length > 0)
                {
                    var picture = await VideoSizeAsync(tmpOut).ConfigureAwait(false);
                    if (picture is { } size) return size;
                }
                Log.Debug("[Transfer] libVLC encoder {Encoder} wrote no picture for {Path}", encoder, srcPath);
            }
            VideoTranscodeEngines.TryDelete(tmpOut);
            Log.Information("[Transfer] libVLC cannot transcode {Path} (no H.264 encoder or decoder)", srcPath);
            throw new TranscodeUnsupportedException(TransferFailReasons.NoDecoder);
        }

        /// <summary>One sout run; true when it reached the end, false on an error. Never touches the player inside a
        /// libVLC event (LibVlcAudio.ParseAsync's rule): the events only complete a task that resumes elsewhere.</summary>
        private static async Task<bool> RunOnceAsync(string srcPath, string sout, string[] extra, Action<double>? onProgress, CancellationToken ct)
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var options = new List<string> { ":sout=" + sout, ":no-sout-all", ":sout-keep" };
            options.AddRange(extra);
            var media = new Media(Engine(), srcPath, FromType.FromPath, options.ToArray());
            var player = new MediaPlayer(media);
            int last = -1;
            player.EndReached += (_, _) => done.TrySetResult(true);
            player.EncounteredError += (_, _) => done.TrySetResult(false);
            if (onProgress != null)
                player.PositionChanged += (_, e) =>
                {
                    int p = (int)Math.Clamp(e.Position * 100, 0, 100);
                    if (p == last) return;
                    last = p;
                    try { onProgress(p); } catch { }
                };
            using var reg = ct.Register(() => done.TrySetResult(false));
            try
            {
                if (!player.Play()) return false;
                return await done.Task.ConfigureAwait(false);
            }
            finally
            {
                await Task.Run(() =>
                {
                    try { player.Stop(); } catch { }   // closes the mux; off every libVLC thread
                    player.Dispose();
                    media.Dispose();
                }).ConfigureAwait(false);
            }
        }

        private static async Task<(int W, int H)?> VideoSizeAsync(string path)
        {
            using var media = new Media(Engine(), path, FromType.FromPath);
            var status = await LibVlcAudio.ParseAsync(media, MediaParseOptions.ParseLocal, 5000).ConfigureAwait(false);
            if (status != MediaParsedStatus.Done) return null;
            foreach (var t in media.Tracks)
                if (t.TrackType == TrackType.Video) return ((int)t.Data.Video.Width, (int)t.Data.Video.Height);
            return null;
        }
    }
}
