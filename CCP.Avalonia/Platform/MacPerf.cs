using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia.Threading;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

internal sealed class MacPerf : IDisposable
{
    private const long MiB = 1024 * 1024;
    private static readonly Lazy<long?> PhysicalBytes = new(() => ReadNumber("hw.memsize", 8));
    private readonly Timer _timer;
    private int _pending, _disposed;
    private long _previous = Stopwatch.GetTimestamp();
    private TimeSpan _cpu = Environment.CpuUsage.TotalTime;

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "sysctlbyname")]
    private static extern int Sysctl(string name, out long value, ref nuint bytes, nint newValue, nuint newSize);

    // hw.memsize is a 64-bit byte count. sysctl.proc_translated is a 32-bit flag
    // and may be absent. No machine name, hardware serial or model identifier.
    private static long? ReadNumber(string name, nuint expected)
    {
        if (!OperatingSystem.IsMacOS()) return null;
        try
        {
            nuint bytes = expected;
            if (Sysctl(name, out long value, ref bytes, 0, 0) != 0 || bytes != expected) return null;
            return expected == 4 ? (int)value : value;
        }
        catch { return null; }
    }

    internal static string Execution(Architecture arch, long? translated) => arch switch
    {
        Architecture.Arm64 => "Apple silicon native",
        Architecture.X64 when translated == 1 => "Apple silicon via Rosetta 2",
        _ => "unsupported process architecture"
    };

    internal static string RuntimeLine()
    {
        var arch = RuntimeInformation.ProcessArchitecture;
        var mode = Execution(arch, arch == Architecture.X64 ? ReadNumber("sysctl.proc_translated", 4) : null);
        return string.Create(CultureInfo.InvariantCulture,
            $"macOS {Environment.OSVersion.Version}, process={arch}, OS={RuntimeInformation.OSArchitecture}, {mode}, logical CPUs={Environment.ProcessorCount}");
    }

    internal static string PrivateMemory()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            return FormatPrivate(process.PrivateMemorySize64);
        }
        catch { return FormatPrivate(0); }
    }

    // Some platforms return zero for an unsupported process counter.
    internal static string FormatPrivate(long bytes) =>
        bytes > 0 ? (bytes / MiB).ToString(CultureInfo.InvariantCulture) + " MB" : "unavailable";

    // Darwin has no Windows commit-limit equivalent. Report distinct quantities
    // without treating the GC budget as physical RAM or RSS as private bytes.
    internal static string MemoryLine()
    {
        long rss = -1, managed = -1;
        try { rss = Environment.WorkingSet; } catch { }
        try { managed = GC.GetTotalMemory(false); } catch { }
        return FormatMemory(rss, managed, PhysicalBytes.Value);
    }

    internal static string FormatMemory(long rss, long managed, long? physical)
    {
        static string Size(long bytes) => bytes < 0 ? "?" : (bytes / MiB).ToString(CultureInfo.InvariantCulture);
        return $"rssMiB={Size(rss)} managedMiB={Size(managed)} physicalMiB={Size(physical is > 0 ? physical.Value : -1)}";
    }

    internal static double? CorePercent(TimeSpan used, TimeSpan elapsed) =>
        used < TimeSpan.Zero || elapsed <= TimeSpan.Zero ? null : 100.0 * used.Ticks / elapsed.Ticks;

    internal static MacPerf? Start(string? setting)
    {
        if (!OperatingSystem.IsMacOS() || setting != "1") return null;
        try { return new MacPerf(); }
        catch { return null; }
    }

    private MacPerf() => _timer = new Timer(Post, null, 2000, 2000);

    // One callback at most, even if the UI is stuck for many timer periods.
    private void Post(object? state)
    {
        if (Volatile.Read(ref _disposed) != 0 || Interlocked.Exchange(ref _pending, 1) != 0) return;
        long posted = Stopwatch.GetTimestamp();
        try { Dispatcher.UIThread.Post(() => Sample(posted), DispatcherPriority.Input); }
        catch { Volatile.Write(ref _pending, 0); }
    }

    private void Sample(long posted)
    {
        try
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            long now = Stopwatch.GetTimestamp();
            var cpu = Environment.CpuUsage.TotalTime;
            var percent = CorePercent(cpu - _cpu, Stopwatch.GetElapsedTime(_previous, now));
            _previous = now;
            _cpu = cpu;
            double wait = Stopwatch.GetElapsedTime(posted, now).TotalMilliseconds;
            Log.Information("[MacPerf] UI wait={Delay:F0} ms, CPU={Cpu:F1}% of one core, {Memory}",
                wait, percent, MemoryLine());
            if (wait >= 250) Log.Information("[MacPerf] slow at: {State}", HangContext.DescribeCompact());
        }
        catch (Exception ex) { Log.Debug("[MacPerf] sample unavailable ({Type})", ex.GetType().Name); }
        finally { Volatile.Write(ref _pending, 0); }
    }

    public void Dispose()
    {
        Volatile.Write(ref _disposed, 1);
        _timer.Dispose();
    }
}
