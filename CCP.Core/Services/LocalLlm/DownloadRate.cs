using System.Collections.Generic;
using System.Linq;

namespace ConditioningControlPanel.Services.LocalLlm;

/// <summary>Download speed over the last seconds, from progress reports. One thread at a time.</summary>
public sealed class DownloadRate
{
    private const long WindowMs = 6000;
    private const double Jump = 2e9;   // bytes per second; a resumed file reports what was already there in one step

    private readonly Queue<(long Ms, long Bytes)> _samples = new();

    /// <summary>Bytes per second, or null while there is too little to tell.</summary>
    public double? Add(long ms, long bytes)
    {
        if (_samples.Count > 0 && _samples.Last() is var last
            && (bytes < last.Bytes || bytes - last.Bytes > Jump * System.Math.Max(ms - last.Ms, 1) / 1000)) _samples.Clear();
        _samples.Enqueue((ms, bytes));
        while (ms - _samples.Peek().Ms > WindowMs) _samples.Dequeue();
        var first = _samples.Peek();
        return ms - first.Ms < 1000 ? null : (bytes - first.Bytes) * 1000.0 / (ms - first.Ms);
    }

    public static string FormatBytes(long bytes)
    {
        const double kb = 1024, mb = kb * 1024, gb = mb * 1024;
        if (bytes >= gb) return (bytes / gb).ToString("0.0") + " GB";
        if (bytes >= mb) return (bytes / mb).ToString("0.0") + " MB";
        if (bytes >= kb) return (bytes / kb).ToString("0.0") + " KB";
        return bytes + " B";
    }

    public static string FormatRate(double bytesPerSecond) =>
        bytesPerSecond <= 0 ? "" : FormatBytes((long)bytesPerSecond) + "/s";
}
