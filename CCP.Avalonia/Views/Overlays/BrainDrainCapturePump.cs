using System;
using System.Buffers;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

// WPF Services/Compositor/BrainDrainCapturePump.cs:73-112. The desktop blit can stall forever.
// The worker owns every GDI handle and shutdown never waits for it.
internal sealed class BrainDrainCapturePump
{
    // A taken frame owns its buffer until the UI has finished copying it.
    internal sealed class Frame(int width, int height, byte[] pixels, ArrayPool<byte>? pool = null) : IDisposable
    {
        public int Width { get; } = width;
        public int Height { get; } = height;
        public byte[] Pixels { get; } = pixels;
        private ArrayPool<byte>? _pool = pool;
        public void Dispose() => Interlocked.Exchange(ref _pool, null)?.Return(Pixels);
    }
    internal const uint DesktopCopy = 0x00CC0020; // SRCCOPY, without CAPTUREBLT.
    private static readonly Frame Stopped = new(0, 0, Array.Empty<byte>());
    private readonly Func<Frame?> _capture;
    private readonly TimeSpan _interval;
    private Frame? _frame;
    private volatile float _sigma, _meltAmplitude;
    internal float Sigma => _sigma;
    internal float MeltAmplitude => _meltAmplitude;
    /// <summary>The run's look, fixed for the pump's life as WPF's pump fixes it: the tier's downscale (the source
    /// frame is 1/downscale of the monitor) and the melt flag ("braindrain_melt").</summary>
    internal int Downscale { get; }
    internal bool Melt { get; }
    /// <summary>The short edge the melt's noise cells are sized off: the run's FIRST monitor's capture, shared by
    /// every monitor's pump as WPF's one pump shares it (BrainDrainCapturePump.cs:659). 0 = this pump's own frame.</summary>
    internal int NoiseShortEdge { get; }
    // 200: the overlay pulse's doubled strength (WPF BrainDrainLayer melt clamp, the legacy ceiling).
    // WPF BrainDrainLayer.SetIntensity / Pulse: sigma and melt amplitude both follow the intensity.
    internal void SetBlur(int strength) => SetBlur(strength, strength);

    /// <summary>WPF BrainDrainCapturePump.SetBlur(sigma, meltAmplitude): the blur from <paramref name="strength"/> and
    /// the melt warp from <paramref name="meltStrength"/>, which differ only during a pulse slam (WPF
    /// BrainDrainLayer.Pulse keeps the amplitude SetIntensity last set).</summary>
    internal void SetBlur(int strength, int meltStrength)
    {
        _sigma = BrainDrainLook.Sigma(Math.Clamp(strength, 1, 200), Downscale);
        _meltAmplitude = BrainDrainLook.MeltAmplitude(Math.Clamp(meltStrength, 1, 200), Downscale);
    }

    private readonly PixelRect _windowsBounds;
    private readonly bool _useWindowsCapture;

    internal BrainDrainCapturePump(PixelRect bounds, TimeSpan interval, int downscale = 4, bool melt = false, int noiseShortEdge = 0)
        : this(null, interval, downscale, melt, noiseShortEdge)
    {
        _windowsBounds = bounds;
        _useWindowsCapture = true;
        _capture = () => CaptureDesktop(bounds, Downscale);
        Start();
    }

    /// <summary>Any frame source: <paramref name="capture"/> hands over the RAW shrunk desktop (opaque BGRA,
    /// 1/downscale of the monitor); the pump blurs and melts it on this thread before publishing.</summary>
    internal BrainDrainCapturePump(Func<Frame?>? capture, TimeSpan interval, int downscale = 4, bool melt = false, int noiseShortEdge = 0)
    {
        _capture = capture ?? (() => null);
        _interval = interval > TimeSpan.Zero ? interval : TimeSpan.FromSeconds(1.0 / 30);
        Downscale = Math.Max(1, downscale);
        Melt = melt;
        NoiseShortEdge = Math.Max(0, noiseShortEdge);
        if (capture != null) Start();
    }
    private bool _started;
    private void Start()
    {
        if (_started) return;
        _started = true;
        // WPF BrainDrainCapturePump.cs:250-255: background, named, BelowNormal so the grab never competes with the UI.
        new Thread(Loop) { IsBackground = true, Name = "BrainDrain-Capture", Priority = ThreadPriority.BelowNormal }.Start();
    }

    /// <summary>Set by <see cref="Shutdown"/> so a waiting pump wakes at once (WPF's <c>_wake</c>).</summary>
    private readonly ManualResetEventSlim _wake = new(false);

    /// <summary>WPF BrainDrainCapturePump.cs:329-330: the wait after a tick is the interval MINUS the tick's own work,
    /// never below zero, so the pump holds its 30 or 60 fps however long the grab and the blur took.</summary>
    internal static TimeSpan NextWait(TimeSpan interval, TimeSpan work)
    {
        var remaining = interval - work;
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    internal Frame? Take()
    {
        while (true)
        {
            var frame = Volatile.Read(ref _frame);
            if (frame == null || ReferenceEquals(frame, Stopped)) return null;
            if (ReferenceEquals(Interlocked.CompareExchange(ref _frame, null, frame), frame)) return frame;
        }
    }

    internal void Shutdown()
    {
        Interlocked.Exchange(ref _frame, Stopped)?.Dispose();
        try { _wake.Set(); } catch (ObjectDisposedException) { }
    }

    private void Loop()
    {
        // WPF BrainDrainCapturePump.Loop: the melt's drift is wall clock owned by this thread, so its speed is
        // independent of the capture cadence and of the UI. The picture work runs here, never on the UI thread.
        var phase = System.Diagnostics.Stopwatch.StartNew();
        var fx = new BrainDrainFrameFx();
        var tick = new System.Diagnostics.Stopwatch();
        IDisposable? hdrSession = null;
        Func<Frame?> captureFn = _capture;

        if (_useWindowsCapture && OperatingSystem.IsWindows())
        {
            var hdrInfo = Platform.HdrDisplayProbe.ForMonitor(_windowsBounds);
            if (hdrInfo.IsHdrActive)
            {
                var dxgi = new Platform.DxgiHdrCapture(_windowsBounds);
                hdrSession = dxgi;
                float whiteNits = hdrInfo.SdrWhiteLevelNits;
                captureFn = () => (OperatingSystem.IsWindows() ? dxgi.Capture(Downscale, whiteNits) : null)
                    ?? CaptureDesktopHdrFallback(_windowsBounds, Downscale);
            }
        }

        try
        {
            while (!ReferenceEquals(Volatile.Read(ref _frame), Stopped))
            {
                tick.Restart();
                Frame? frame = null;
                try
                {
                    frame = captureFn();
                    if (frame != null)
                        fx.Apply(frame.Pixels, frame.Width, frame.Height, _sigma, Melt, _meltAmplitude,
                                 (float)phase.Elapsed.TotalSeconds, Downscale, NoiseShortEdge);
                }
                catch (Exception ex) { Serilog.Log.Debug(ex, "Brain Drain capture failed"); }
                if (frame != null)
                {
                    while (true)
                    {
                        var old = Volatile.Read(ref _frame);
                        if (ReferenceEquals(old, Stopped)) { frame.Dispose(); return; }
                        if (ReferenceEquals(Interlocked.CompareExchange(ref _frame, frame, old), old))
                        { old?.Dispose(); break; }
                    }
                }
                if (ReferenceEquals(Volatile.Read(ref _frame), Stopped)) return;
                _wake.Wait(NextWait(_interval, tick.Elapsed));
            }
        }
        finally
        {
            hdrSession?.Dispose();
        }
    }

    private static Frame? CaptureDesktopHdrFallback(PixelRect bounds, int downscale)
    {
        var frame = CaptureDesktop(bounds, downscale);
        if (frame != null)
            Platform.HdrToneMap.SoftRolloffSrgbBgra(frame.Pixels, checked(frame.Width * frame.Height * 4));
        return frame;
    }

    // WPF OverlayService.cs:2674-2726: shrink the physical monitor bounds while copying.
    // SRCCOPY without CAPTUREBLT excludes layered windows, including the overlay itself.
    private static Frame? CaptureDesktop(PixelRect bounds, int downscale)
    {
        if (!OperatingSystem.IsWindows() || bounds.Width <= 0 || bounds.Height <= 0) return null;
        // WPF BrainDrainCapturePump.CreateSlot: 1/downscale of the monitor, even sizes.
        int width = Math.Max(2, (bounds.Width / downscale) & ~1), height = Math.Max(2, (bounds.Height / downscale) & ~1);
        var info = new BitmapInfo { Header = new BitmapHeader { Size = (uint)Marshal.SizeOf<BitmapHeader>(), Width = width,
            Height = -height, Planes = 1, BitCount = 32 } };
        IntPtr dc = IntPtr.Zero, memory = IntPtr.Zero, bitmap = IntPtr.Zero, previous = IntPtr.Zero;
        try
        {
            dc = GetDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) return null;
            memory = CreateCompatibleDC(dc);
            if (memory == IntPtr.Zero) return null;
            bitmap = CreateDIBSection(dc, ref info, 0, out var bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero || bits == IntPtr.Zero) return null;
            previous = SelectObject(memory, bitmap);
            if (previous == IntPtr.Zero || previous == new IntPtr(-1)) { previous = IntPtr.Zero; return null; }
            SetStretchBltMode(memory, 4); // HALFTONE, WPF BrainDrainCapturePump.cs:495.
            if (!StretchBlt(memory, 0, 0, width, height, dc, bounds.X, bounds.Y, bounds.Width, bounds.Height, DesktopCopy)) return null;
            if (!GdiFlush()) return null; // DIB writes must finish before reading its memory.
            int length = checked(width * height * 4);
            var pool = ArrayPool<byte>.Shared;
            var pixels = pool.Rent(length);
            try
            {
                Marshal.Copy(bits, pixels, 0, length);
                // GDI's fourth byte is undefined. Frames are opaque BGRA.
                for (int i = 3; i < length; i += 4) pixels[i] = 255;
                return new Frame(width, height, pixels, pool);
            }
            catch { pool.Return(pixels); throw; }
        }
        finally
        {
            if (previous != IntPtr.Zero) SelectObject(memory, previous);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (memory != IntPtr.Zero) DeleteDC(memory);
            if (dc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, dc);
        }
    }

    // WPF BrainDrainCapturePump.cs:431-439,524-529: blur the small capture on the worker (Core, shared with the melt).
    internal static void Blur(byte[] pixels, int width, int height, float sigma) => BrainDrainFrameFx.Blur(pixels, width, height, sigma);

    [StructLayout(LayoutKind.Sequential)] private struct BitmapHeader
    {
        public uint Size; public int Width, Height; public ushort Planes, BitCount;
        public uint Compression, SizeImage; public int XPelsPerMeter, YPelsPerMeter; public uint ClrUsed, ClrImportant;
    }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo { public BitmapHeader Header; public uint Color; }
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr dest, int x, int y, int width, int height, IntPtr src, int sx, int sy, int sw, int sh, uint rop);
}
