using System;
using System.Buffers;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia;
using SkiaSharp;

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
    private volatile float _sigma;
    internal float Sigma => _sigma;
    // 200: the overlay pulse's doubled strength (WPF BrainDrainLayer melt clamp, the legacy ceiling).
    internal void SetBlur(int strength) => _sigma = Math.Clamp(strength, 1, 200) * 0.14f / 12f;

    internal BrainDrainCapturePump(PixelRect bounds, TimeSpan interval)
    {
        _capture = () => CaptureDesktop(bounds, () => _sigma);
        _interval = interval > TimeSpan.Zero ? interval : TimeSpan.FromSeconds(1.0 / 30);
        Start();
    }

    internal BrainDrainCapturePump(Func<Frame?> capture, TimeSpan interval)
    {
        _capture = capture;
        _interval = interval > TimeSpan.Zero ? interval : TimeSpan.FromSeconds(1.0 / 30);
        Start();
    }
    private void Start() => new Thread(Loop) { IsBackground = true, Name = "BrainDrain-Capture" }.Start();

    internal Frame? Take()
    {
        while (true)
        {
            var frame = Volatile.Read(ref _frame);
            if (frame == null || ReferenceEquals(frame, Stopped)) return null;
            if (ReferenceEquals(Interlocked.CompareExchange(ref _frame, null, frame), frame)) return frame;
        }
    }

    internal void Shutdown() => Interlocked.Exchange(ref _frame, Stopped)?.Dispose();

    private void Loop()
    {
        while (!ReferenceEquals(Volatile.Read(ref _frame), Stopped))
        {
            Frame? frame = null;
            try { frame = _capture(); }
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
            Thread.Sleep(_interval);
        }
    }

    // WPF OverlayService.cs:2674-2726: shrink the physical monitor bounds while copying.
    // SRCCOPY without CAPTUREBLT excludes layered windows, including the overlay itself.
    private static Frame? CaptureDesktop(PixelRect bounds, Func<float> sigma)
    {
        if (!OperatingSystem.IsWindows() || bounds.Width <= 0 || bounds.Height <= 0) return null;
        int width = Math.Max(2, bounds.Width / 4), height = Math.Max(2, bounds.Height / 4);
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
                Blur(pixels, width, height, sigma());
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

    // WPF BrainDrainCapturePump.cs:431-439,524-529: blur the small capture on the worker.
    internal static void Blur(byte[] pixels, int width, int height, float sigma)
    {
        if (sigma <= 0.05f) return;
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var src = new SKBitmap(info); using var dst = new SKBitmap(info);
        Marshal.Copy(pixels, 0, src.GetPixels(), checked(width * height * 4));
        using var filter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp);
        using var paint = new SKPaint { ImageFilter = filter };
        using var canvas = new SKCanvas(dst);
        canvas.DrawBitmap(src, 0, 0, paint); canvas.Flush();
        Marshal.Copy(dst.GetPixels(), pixels, 0, checked(width * height * 4));
    }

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
