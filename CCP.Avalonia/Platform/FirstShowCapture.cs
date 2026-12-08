using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Platform;

// WPF Services/Compositor/BrainDrainCapturePump.cs:73-112, 377-420, 426-529. The GDI
// call and Skia work stay on this worker: a stalled desktop blit must never block the UI.
internal sealed class FirstShowCapture
{
    private readonly PixelRect _bounds;
    private readonly bool _melt;
    private readonly Func<PixelRect, byte[]?>? _readX11;
    private volatile bool _stop;
    private byte[]? _pending;

    internal static Func<string, string?> GetEnv = Environment.GetEnvironmentVariable;
    internal static Func<PixelRect, byte[]?> ReadX11 = bounds =>
        X11ScreenCapture.Read(new CaptureMonitor("", new System.Drawing.Rectangle(bounds.X, bounds.Y, bounds.Width, bounds.Height), 1));
    // Wayland keeps the milky veil: an XWayland root grab is black over native windows (ScreenFrameSource.cs:26-30).
    internal static bool IsWaylandSession() =>
        !string.IsNullOrEmpty(GetEnv("WAYLAND_DISPLAY")) ||
        string.Equals(GetEnv("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase);
    internal static bool IsX11Session() =>
        OperatingSystem.IsLinux() && !IsWaylandSession() && !string.IsNullOrEmpty(GetEnv("DISPLAY"));
    internal static bool CanCaptureX11(string? handleDescriptor, IntPtr handle) =>
        IsX11Session() && handleDescriptor == "XID" && handle != IntPtr.Zero;

    internal FirstShowCapture(PixelRect bounds, bool melt, Func<PixelRect, byte[]?>? readX11 = null)
    {
        _bounds = bounds; _melt = melt; _readX11 = readX11;
        new Thread(Run) { IsBackground = true, Name = "FirstShow-Capture", Priority = ThreadPriority.BelowNormal }.Start();
    }
    internal byte[]? Take() => Interlocked.Exchange(ref _pending, null);
    internal void Stop() { _stop = true; Interlocked.Exchange(ref _pending, null); }

    // WPF BrainDrainCapturePump.cs:106-112: exclude every show window from the blit.
    // Linux X11 grabs one snapshot per beat (no WDA_EXCLUDEFROMCAPTURE); Wayland keeps the veil.
    internal static bool CanCapture(Window stage)
    {
        var handle = stage.TryGetPlatformHandle();
        if (OperatingSystem.IsWindows())
            return handle?.HandleDescriptor == "HWND" && handle.Handle != IntPtr.Zero &&
                Win32Overlay.CaptureExcluded(stage, handle.Handle);
        return CanCaptureX11(handle?.HandleDescriptor, handle?.Handle ?? IntPtr.Zero);
    }
    internal static bool CanCapture(Window? stage, Window? emi, Window? speech, Func<Window, bool>? excluded = null)
    {
        excluded ??= CanCapture;
        return stage != null && emi != null && speech != null && excluded(stage) && excluded(emi) && excluded(speech);
    }
    internal static bool CanCaptureAffinity(uint affinity) => affinity == Win32Overlay.ExcludeFromCapture;

    private void Run()
    {
        if (!OperatingSystem.IsWindows() && !IsX11Session()) return;
        Retry(RunOnce, () => _stop, () => Thread.Sleep(1000));
    }
    internal static void Retry(Action attempt, Func<bool> stopped, Action delay)
    {
        while (!stopped())
        {
            attempt();
            if (!stopped()) delay();
        }
    }

    private void RunOnce()
    {
        if (OperatingSystem.IsWindows()) { RunOnceWin32(); return; }
        if (IsX11Session()) RunOnceX11();
    }

    internal static SKImage? GrabX11(PixelRect bounds, Func<PixelRect, byte[]?>? read = null)
    {
        if (!IsX11Session() || bounds.Width <= 0 || bounds.Height <= 0) return null;
        var bytes = (read ?? ReadX11)(bounds);
        long expected = (long)bounds.Width * bounds.Height * 4;
        if (bytes == null || bytes.LongLength != expected) return null;
        int w = Math.Max(2, (bounds.Width / 4) & ~1), h = Math.Max(2, (bounds.Height / 4) & ~1);
        // Rgb888x ignores the 4th byte as GDI does; RenderFrame swaps R/B back.
        using var full = SKImage.FromPixelCopy(new SKImageInfo(bounds.Width, bounds.Height, SKColorType.Rgb888x, SKAlphaType.Opaque), bytes, checked(bounds.Width * 4));
        if (full == null) return null;
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque));
        if (surface == null) return null;
        surface.Canvas.DrawImage(full, new SKRect(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Linear));
        return surface.Snapshot();
    }

    private void RunOnceX11()
    {
        try
        {
            using var raw = GrabX11(_bounds, _readX11);
            if (raw == null) return;
            using var tile = _melt ? MakeNoise() : null;
            var clock = Stopwatch.StartNew();
            if (!_melt)
            {
                var png = RenderFrame(raw, null, 0);
                if (!_stop && png != null) Interlocked.Exchange(ref _pending, png);
                while (!_stop) Thread.Sleep(40);
                return;
            }
            while (!_stop)
            {
                long start = clock.ElapsedMilliseconds;
                var png = RenderFrame(raw, tile, (float)clock.Elapsed.TotalSeconds);
                if (!_stop && png != null) Interlocked.Exchange(ref _pending, png);
                int wait = (int)Math.Clamp(40 - (clock.ElapsedMilliseconds - start), 0, 40);
                if (wait > 0) Thread.Sleep(wait);
            }
        }
        catch (Exception ex) { Serilog.Log.Debug(ex, "First show X11 capture unavailable"); }
        finally { Interlocked.Exchange(ref _pending, null); }
    }

    private void RunOnceWin32()
    {
        IntPtr dc = IntPtr.Zero, bitmap = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            int w = Math.Max(2, (_bounds.Width / 4) & ~1), h = Math.Max(2, (_bounds.Height / 4) & ~1);
            dc = CreateCompatibleDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) return;
            var info = new BitmapInfo { Size = Marshal.SizeOf<BitmapInfo>(), Width = w, Height = -h, Planes = 1, BitCount = 32 };
            bitmap = CreateDIBSection(dc, ref info, 0, out var bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero || bits == IntPtr.Zero) return;
            old = SelectObject(dc, bitmap);
            if (old == IntPtr.Zero || old == new IntPtr(-1)) { old = IntPtr.Zero; return; }
            SetStretchBltMode(dc, 4); // HALFTONE
            using var tile = _melt ? MakeNoise() : null;
            var clock = Stopwatch.StartNew();
            while (!_stop)
            {
                long start = clock.ElapsedMilliseconds;
                var screen = GetDC(IntPtr.Zero);
                if (screen != IntPtr.Zero)
                {
                    try
                    {
                        // Exclusion affinity prevents the show windows feeding back into this blit.
                        if (StretchBlt(dc, 0, 0, w, h, screen, _bounds.X, _bounds.Y, _bounds.Width, _bounds.Height, 0x00CC0020))
                        {
                            GdiFlush();
                            // The unused fourth GDI byte is not reliably opaque. Rgb888x ignores it.
                            using var raw = WrapPixels(w, h, bits);
                            if (raw != null)
                            {
                                var png = RenderFrame(raw, tile, (float)clock.Elapsed.TotalSeconds);
                                if (!_stop && png != null) Interlocked.Exchange(ref _pending, png);
                            }
                        }
                    }
                    finally { ReleaseDC(IntPtr.Zero, screen); }
                }
                int wait = (int)Math.Clamp(40 - (clock.ElapsedMilliseconds - start), 0, 40);
                if (wait > 0) Thread.Sleep(wait);
            }
        }
        catch (Exception ex) { Serilog.Log.Debug(ex, "First show capture unavailable"); }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(dc, old);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (dc != IntPtr.Zero) DeleteDC(dc);
            Interlocked.Exchange(ref _pending, null);
        }
    }

    // WPF BrainDrainCapturePump.cs:116-148, 500-505: GDI leaves the fourth byte undefined.
    internal static SKImage? WrapPixels(int width, int height, IntPtr bits) =>
        SKImage.FromPixels(new SKImageInfo(width, height, SKColorType.Rgb888x, SKAlphaType.Opaque), bits, width * 4);

    // WPF BrainDrainCapturePump.cs:228-238, 431-477, 510-527 and 656-676.
    internal static SKImage? MakeNoise()
    {
        using var shader = SKShader.CreatePerlinNoiseTurbulence(12f / 256, 12f / 256 * .65f, 2, 7, new SKSizeI(256, 256));
        using var surface = SKSurface.Create(new SKImageInfo(256, 256, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (surface == null) return null;
        using var paint = new SKPaint { Shader = shader };
        surface.Canvas.DrawRect(0, 0, 256, 256, paint);
        return surface.Snapshot();
    }
    internal static byte[]? RenderFrame(SKImage raw, SKImage? tile, float seconds)
    {
        int w = raw.Width, h = raw.Height;
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (surface == null) return null;
        using var swap = SKColorFilter.CreateColorMatrix(new float[] { 0,0,1,0,0, 0,1,0,0,0, 1,0,0,0,0, 0,0,0,1,0 });
        using var blur = SKImageFilter.CreateBlur(70 * .14f / 4 / 3, 70 * .14f / 4 / 3);
        float coverage = Math.Max(8f, Math.Min(w, h) * .20f) * 12;
        using var drift = tile == null ? null : SKShader.CreateImage(tile, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat,
            new SKSamplingOptions(SKFilterMode.Linear), SKMatrix.CreateScaleTranslation(coverage / 256, coverage / 256, 2.5f * MathF.Sin(seconds * .55f), 6 * seconds % coverage));
        using var noise = drift == null ? null : SKImageFilter.CreateShader(drift);
        const float amplitude = 1 + 70 * .045f;
        using var melt = noise == null ? null : SKImageFilter.CreateDisplacementMapEffect(SKColorChannel.R, SKColorChannel.G, amplitude, noise, blur);
        using var paint = new SKPaint { ColorFilter = swap, ImageFilter = melt ?? blur, FilterQuality = SKFilterQuality.Low };
        if (melt != null)
        {
            float gutter = amplitude * .5f + 2;
            surface.Canvas.Translate(w * .5f, h * .5f);
            surface.Canvas.Scale((w + 2 * gutter) / w, (h + 2 * gutter) / h);
            surface.Canvas.Translate(-w * .5f, -h * .5f);
        }
        surface.Canvas.DrawImage(raw, 0, 0, paint);
        using var frame = surface.Snapshot();
        using var png = frame.Encode(SKEncodedImageFormat.Png, 100);
        return png?.ToArray();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        internal int Size, Width, Height; internal short Planes, BitCount;
        internal int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, int rop);
}
