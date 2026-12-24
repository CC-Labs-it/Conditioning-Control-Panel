using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Platform;

// WPF Services/Compositor/BrainDrainCapturePump.cs:73-112, 377-420, 426-529. The GDI
// call and Skia work stay on this worker: a stalled desktop blit must never block the UI.
internal sealed class FirstShowCapture
{
    private readonly PixelRect _bounds;
    private readonly bool _melt;
    private volatile bool _stop;
    private byte[]? _pending;

    internal static Func<string, string?> GetEnv = Environment.GetEnvironmentVariable;
    // The monitor shrunk to 1/4 (even sizes) by the X11 composer, with the show's own windows left out (the stage is
    // override-redirect, EMI and her speech card keep-above), as WPF's GDI shrink leaves its layered windows out.
    internal static Func<PixelRect, byte[]?> ReadX11 = bounds =>
    {
        if (DesktopFrames.Session != FrameSession.X11 || DesktopFrames.Source is not { } source) return null;
        using var frame = source.Capture(bounds, 4);
        if (frame == null) return null;
        var bytes = new byte[frame.Width * frame.Height * 4];
        Buffer.BlockCopy(frame.Pixels, 0, bytes, 0, bytes.Length);
        return bytes;
    };
    // Wayland keeps the milky veil: an XWayland root grab is black over native windows (ScreenFrameSource.cs:26-30).
    internal static bool IsWaylandSession() =>
        !string.IsNullOrEmpty(GetEnv("WAYLAND_DISPLAY")) ||
        string.Equals(GetEnv("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase);
    internal static bool IsX11Session() =>
        OperatingSystem.IsLinux() && !IsWaylandSession() && !string.IsNullOrEmpty(GetEnv("DISPLAY"));
    internal static bool CanCaptureX11(string? handleDescriptor, IntPtr handle) =>
        IsX11Session() && handleDescriptor == "XID" && handle != IntPtr.Zero;

    internal FirstShowCapture(PixelRect bounds, bool melt)
    {
        _bounds = bounds; _melt = melt;
        new Thread(Run) { IsBackground = true, Name = "FirstShow-Capture", Priority = ThreadPriority.BelowNormal }.Start();
    }
    internal byte[]? Take() => Interlocked.Exchange(ref _pending, null);
    internal void Stop() { _stop = true; Interlocked.Exchange(ref _pending, null); }

    // WPF BrainDrainCapturePump.cs:106-112: exclude every show window from the blit.
    // Linux X11 composes the desktop without the show windows, live like Windows; Wayland keeps the veil.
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
        if (_stop || (!OperatingSystem.IsWindows() && !IsX11Session())) return;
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
        if (OperatingSystem.IsWindows())
        {
            var hdrInfo = HdrDisplayProbe.ForMonitor(_bounds);
            if (hdrInfo.IsHdrActive && RunOnceWin32Hdr(hdrInfo.SdrWhiteLevelNits)) return;
            RunOnceWin32();
            return;
        }
        if (IsX11Session()) RunOnceX11();
    }

    internal static bool ShouldRetryInitialHdrFrame(bool gotAnyFrame, bool unavailable, long elapsedMs)
        => !gotAnyFrame && !unavailable && elapsedMs < 500;

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private bool RunOnceWin32Hdr(float sdrWhiteLevelNits)
    {
        bool gotAnyFrame = false;
        try
        {
            using var dxgi = new DxgiHdrCapture(_bounds);
            using var tile = _melt ? MakeNoise() : null;
            var clock = Stopwatch.StartNew();
            while (!_stop)
            {
                long start = clock.ElapsedMilliseconds;
                using var frame = dxgi.Capture(4, sdrWhiteLevelNits, gotAnyFrame ? 0 : 100);
                if (frame == null)
                {
                    if (!gotAnyFrame && !ShouldRetryInitialHdrFrame(gotAnyFrame, dxgi.IsUnavailable, clock.ElapsedMilliseconds))
                        return false;
                }
                else
                {
                    gotAnyFrame = true;
                    using var raw = SKImage.FromPixelCopy(
                        new SKImageInfo(frame.Width, frame.Height, SKColorType.Rgb888x, SKAlphaType.Opaque),
                        frame.Pixels, checked(frame.Width * 4));
                    if (raw != null)
                    {
                        var png = RenderFrame(raw, tile, (float)clock.Elapsed.TotalSeconds);
                        if (!_stop && png != null) Interlocked.Exchange(ref _pending, png);
                    }
                }
                int wait = gotAnyFrame ? (int)Math.Clamp(40 - (clock.ElapsedMilliseconds - start), 0, 40) : 0;
                if (wait > 0) Thread.Sleep(wait);
            }
            return true;
        }
        catch (Exception ex) { Serilog.Log.Debug(ex, "First show DXGI HDR capture unavailable; falling back to GDI"); return gotAnyFrame; }
        finally { Interlocked.Exchange(ref _pending, null); }
    }

    internal static SKImage? GrabX11(PixelRect bounds)
    {
        if (!IsX11Session() || bounds.Width <= 0 || bounds.Height <= 0) return null;
        var bytes = ReadX11(bounds);
        int w = Math.Max(2, (bounds.Width / 4) & ~1), h = Math.Max(2, (bounds.Height / 4) & ~1);
        if (bytes == null || bytes.LongLength != (long)w * h * 4) return null;
        // The small BGRX frame wrapped as Rgb888x, its fourth byte ignored as GDI's (WrapPixels); RenderFrame swaps R/B back.
        return SKImage.FromPixelCopy(new SKImageInfo(w, h, SKColorType.Rgb888x, SKAlphaType.Opaque), bytes, checked(w * 4));
    }

    private void RunOnceX11()
    {
        try
        {
            // Live, as the Windows blit below: the show's windows are not in the frame, so nothing feeds back.
            using var tile = _melt ? MakeNoise() : null;
            var clock = Stopwatch.StartNew();
            while (!_stop)
            {
                long start = clock.ElapsedMilliseconds;
                using var raw = GrabX11(_bounds);
                if (raw == null) return;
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
