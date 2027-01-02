using System;
using System.IO;
using System.Runtime.InteropServices;
using ConditioningControlPanel.Services.Season;

internal static class Program
{
    // Match the fixed-width integers in Probe.m. No native strings or device IDs cross this boundary.
    private enum Result { Ok, Unsupported, Error }

    [DllImport("libAudioProbe.dylib")]
    private static extern Result ProbeDevices(int input, out int count, out int defaultMatch, out int status);

    [DllImport("libAudioProbe.dylib")]
    private static extern Result ProbeRender([In] float[] left, [In] float[] right, int frames, int rate,
        out int consumed, out int rendered, out long status);

    private static int Main(string[] args)
    {
        if (args.Length != 1 || !OperatingSystem.IsMacOSVersionAtLeast(15) ||
            RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
            return 2;

        using var report = new StreamWriter(args[0], append: true) { AutoFlush = true };
        try { return Assess(report); }
        catch (Exception ex)
        {
            // A framework or loader message may include local paths.
            report.WriteLine($"exception={ex.GetType().Name}");
            return 1;
        }
    }

    private static int Assess(TextWriter report)
    {
        // Exercise the real in-memory resampler with 100 ms of stereo zeros, without a player.
        var clip = WinterClip.FromInterleaved(new float[4800 * 2], 2, 48000);
        if (WinterSoundsMixer.Rate != 44100 || clip.Length != 4410 || clip.Channels.Length != 2)
            throw new InvalidDataException("Unexpected fixture format");
        foreach (var channel in clip.Channels)
            if (channel.Length != clip.Length || Array.Exists(channel, value => value != 0))
                throw new InvalidDataException("Invalid silent fixture");

        report.WriteLine($"fixture=stereo_float32 rate={WinterSoundsMixer.Rate} frames={clip.Length}");
        bool failed = false;
        foreach (var input in new[] { 0, 1 })
        {
            string direction = input == 0 ? "output" : "input";
            var result = ProbeDevices(input, out int count, out int match, out int status);
            if (result == Result.Ok)
            {
                string route = match switch { 1 => "listed", 0 => "absent", _ => "unmatched" };
                report.WriteLine($"{direction}=Ok devices={count} default={route}");
            }
            else
            {
                report.WriteLine($"{direction}={result} os_status={status}");
                failed |= result != Result.Unsupported;
            }
        }

        var render = ProbeRender(clip.Channels[0], clip.Channels[1], clip.Length, WinterSoundsMixer.Rate,
            out int consumed, out int rendered, out long code);
        report.WriteLine($"offline={render} consumed={consumed} rendered={rendered} code={code}");
        return !failed && (render == Result.Unsupported ||
            (render == Result.Ok && consumed == clip.Length && rendered == clip.Length)) ? 0 : 1;
    }
}
