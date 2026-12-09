using System.Globalization;
using System.Text;
using System.Text.Json;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

/// <summary>
/// WPF's video engine for the Goon Assets cache (ConditioningControlPanel/Services/Media/Transfer/WinRtVideoTranscoder.cs),
/// WinRT <see cref="MediaTranscoder"/> disk to disk with hardware acceleration, run for the plain net10.0 Avalonia head.
/// The parent (CCP.Avalonia Platform/WindowsMediaHelper.cs) computes every target from CCP.Core VideoTranscodeLane and passes
/// it here, so the numbers live in one place. Protocol: stdout lines only, the parent kills the process to cancel.
/// <list type="bullet">
/// <item><c>probe &lt;src&gt;</c>: one JSON line {w,h,durMs,bitrate}, or <c>null</c> when the shell cannot describe it.</item>
/// <item><c>transcode &lt;src&gt; &lt;dst&gt; &lt;bitrate&gt; &lt;w&gt; &lt;h&gt;</c>: H.264/AAC MP4 (w = h = 0 keeps the 720p profile's size),
/// <c>progress &lt;0-100&gt;</c> lines as it goes.</item>
/// <item><c>preview &lt;src&gt; &lt;dst&gt; &lt;bitrate&gt; &lt;w&gt; &lt;h&gt; &lt;fps&gt; &lt;startMs&gt; &lt;stopMs&gt;</c>: the silent micro-preview.</item>
/// </list>
/// Exit 0 = done, 3 = Windows cannot transcode this source (the cache's no-decoder), 2 = bad arguments, 1 = failed.
/// </summary>
internal static class MediaTranscode
{
    internal const int Unsupported = 3;

    internal static async Task<int> Run(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            switch (args[0])
            {
                case "probe" when args.Length == 2:
                    await Console.Out.WriteLineAsync(await ProbeAsync(args[1]));
                    return 0;
                case "transcode" when args.Length == 6:
                {
                    var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD720p);
                    profile.Video.Bitrate = UInt(args[3]);
                    if (UInt(args[4]) is > 0 and var w && UInt(args[5]) is > 0 and var h)
                    {
                        profile.Video.Width = w;
                        profile.Video.Height = h;
                    }
                    return await RunAsync(args[1], args[2], profile, null, null, progress: true);
                }
                case "preview" when args.Length == 9:
                {
                    var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.Vga);
                    profile.Audio = null;   // a preview with sound is a jump-scare
                    profile.Video.Bitrate = UInt(args[3]);
                    profile.Video.Width = UInt(args[4]);
                    profile.Video.Height = UInt(args[5]);
                    try
                    {
                        if (profile.Video.FrameRate != null)
                        {
                            profile.Video.FrameRate.Numerator = UInt(args[6]);
                            profile.Video.FrameRate.Denominator = 1;
                        }
                    }
                    catch { /* some profiles refuse a framerate override; 30fps of 2s is survivable */ }
                    var start = TimeSpan.FromMilliseconds(double.Parse(args[7], CultureInfo.InvariantCulture));
                    var stop = TimeSpan.FromMilliseconds(double.Parse(args[8], CultureInfo.InvariantCulture));
                    return await RunAsync(args[1], args[2], profile, start, stop, progress: false);
                }
                default:
                    return 2;
            }
        }
        catch (Exception ex)
        {
            await Console.Out.WriteLineAsync("error " + ex.Message.Replace('\n', ' '));
            return 1;
        }
    }

    private static uint UInt(string s) => uint.Parse(s, CultureInfo.InvariantCulture);

    /// <summary>Width/height/duration/bitrate off the Windows property handler (WPF ProbeAsync); a zero-everything probe
    /// is the shell shrugging, not an answer.</summary>
    private static async Task<string> ProbeAsync(string path)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path));   // WinRT refuses forward slashes
            var props = await file.Properties.GetVideoPropertiesAsync();
            int w = (int)props.Width, h = (int)props.Height;
            int durMs = (int)Math.Min(int.MaxValue, props.Duration.TotalMilliseconds);
            long bitrate = props.Bitrate;
            if (w <= 0 && h <= 0 && durMs <= 0 && bitrate <= 0) return "null";
            return JsonSerializer.Serialize(new { w, h, durMs, bitrate });
        }
        catch { return "null"; }
    }

    /// <summary>WPF RunAsync: prepare, refuse what Windows cannot read as unsupported, transcode with progress.</summary>
    private static async Task<int> RunAsync(string srcPath, string tmpOut, MediaEncodingProfile profile,
        TimeSpan? trimStart, TimeSpan? trimStop, bool progress)
    {
        srcPath = Path.GetFullPath(srcPath);   // WinRT refuses forward slashes
        tmpOut = Path.GetFullPath(tmpOut);
        Directory.CreateDirectory(Path.GetDirectoryName(tmpOut)!);
        StorageFile src, dst;
        try
        {
            src = await StorageFile.GetFileFromPathAsync(srcPath);
            var dstDir = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(tmpOut)!);
            dst = await dstDir.CreateFileAsync(Path.GetFileName(tmpOut), CreationCollisionOption.ReplaceExisting);
        }
        catch (Exception ex)
        {
            await Console.Out.WriteLineAsync("unsupported io: " + ex.Message.Replace('\n', ' '));
            return Unsupported;
        }

        var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true };
        if (trimStart.HasValue) transcoder.TrimStartTime = trimStart.Value;
        if (trimStop.HasValue) transcoder.TrimStopTime = trimStop.Value;

        var prep = await transcoder.PrepareFileTranscodeAsync(src, dst, profile);
        if (!prep.CanTranscode)
        {
            TryDelete(tmpOut);
            await Console.Out.WriteLineAsync("unsupported " + prep.FailureReason);
            return Unsupported;
        }
        var op = prep.TranscodeAsync();
        if (progress)
        {
            int last = -1;
            op.Progress = (_, percent) =>
            {
                int p = (int)Math.Clamp(percent, 0, 100);
                if (p == last) return;
                last = p;
                try { Console.Out.WriteLine("progress " + p.ToString(CultureInfo.InvariantCulture)); Console.Out.Flush(); }
                catch { /* the parent went away; the kill follows */ }
            };
        }
        try { await op.AsTask(); }
        catch
        {
            TryDelete(tmpOut);
            throw;
        }
        await Console.Out.WriteLineAsync("done");
        return 0;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
