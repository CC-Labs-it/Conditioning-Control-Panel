using System;
using System.Runtime.InteropServices;
using Avalonia;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>How big a monitor really is, as it says itself (EDID, through GDI or RandR). The gaze dot needs it: the
/// eyes turn by centimetres on the glass, not by pixels. Any thread.</summary>
internal static class MonitorCentimetres
{
    /// <summary>What the monitor at these desktop pixels says, null when there is none or it says nothing. Tests swap it.</summary>
    internal static Func<PixelRect, (double Width, double Height)?> Ask = AskSystem;

    internal static (double Width, double Height) Of(PixelRect pixels, double scale)
    {
        try { if (Ask(pixels) is { } said && Plausible(said, pixels)) return said; }
        catch (Exception ex) { Log.Debug(ex, "[Webcam] monitor size unknown"); }
        // The scale people choose keeps things about equally big, so it says roughly how small the pixels are.
        double perCm = 96 * (scale is > .25 and < 8 ? scale : 1) / 2.54;
        return (pixels.Width / perCm, pixels.Height / perCm);
    }

    /// <summary>Projectors and virtual screens report zeros, or a size of another shape than their picture.</summary>
    internal static bool Plausible((double Width, double Height) cm, PixelRect pixels) =>
        cm.Width is > 15 and < 300 && cm.Height is > 8 and < 200 && pixels is { Width: > 0, Height: > 0 }
        && Math.Abs(cm.Width / cm.Height * pixels.Height / pixels.Width - 1) < .15;

    /// <summary>The same monitor: a calibration made in another arrangement must not measure this one. Calibrations
    /// keep whole DIPs, so the size may be a few pixels short.</summary>
    internal static bool Same(PixelRect monitor, PixelRect pixels) => monitor.Position == pixels.Position
        && Math.Abs(monitor.Width - pixels.Width) <= 8 && Math.Abs(monitor.Height - pixels.Height) <= 8;

    private static (double, double)? AskSystem(PixelRect pixels)
    {
        if (OperatingSystem.IsLinux()) return X11ScreenSettle.Centimetres(pixels);
        if (OperatingSystem.IsMacOS()) return MacDisplayGeometry.Centimetres(pixels);
        if (!OperatingSystem.IsWindows()) return null;
        var monitor = MonitorFromPoint(new Pixel { X = pixels.X + pixels.Width / 2, Y = pixels.Y + pixels.Height / 2 }, 0);
        if (monitor == IntPtr.Zero) return null;
        var info = Marshal.AllocHGlobal(104);   // MONITORINFOEXW: 40-byte header, 32 UTF-16 chars.
        try
        {
            Marshal.WriteInt32(info, 104);
            if (!GetMonitorInfoW(monitor, info)) return null;
            int left = Marshal.ReadInt32(info, 4), top = Marshal.ReadInt32(info, 8);
            if (!Same(new PixelRect(left, top, Marshal.ReadInt32(info, 12) - left, Marshal.ReadInt32(info, 16) - top), pixels)) return null;
            var dc = CreateDCW(null, Marshal.PtrToStringUni(info + 40), null, IntPtr.Zero);
            if (dc == IntPtr.Zero) return null;
            try { return (GetDeviceCaps(dc, 4) / 10.0, GetDeviceCaps(dc, 6) / 10.0); }   // HORZSIZE, VERTSIZE in mm
            finally { DeleteDC(dc); }
        }
        finally { Marshal.FreeHGlobal(info); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Pixel { public int X, Y; }
    [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr MonitorFromPoint(Pixel point, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool GetMonitorInfoW(IntPtr monitor, IntPtr info);
    [DllImport("gdi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern IntPtr CreateDCW(string? driver, string? device, string? port, IntPtr mode);
    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern int GetDeviceCaps(IntPtr dc, int index);
    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern bool DeleteDC(IntPtr dc);
}
