using System;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using ConditioningControlPanel.Services.Browser;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// WPF Services/Browser/BrowserFullscreenMirrors.cs (#1639): a live DWM thumbnail of the fullscreen browser host,
/// drawn letterboxed into a copy window on another screen. DWM draws it from the surface it composes anyway, so
/// there is no second player, no sound and no display clone. Windows only: elsewhere no copy opens.
/// </summary>
internal sealed class Win32BrowserCopyThumb : IDisposable
{
    private readonly IntPtr _source, _dest;
    private IntPtr _thumb;

    private Win32BrowserCopyThumb(IntPtr source, IntPtr dest, IntPtr thumb) { _source = source; _dest = dest; _thumb = thumb; }

    /// <summary>WPF Show (:85-112): a thumbnail DWM refuses, or a source with no size, gives no copy, since a black
    /// screen is worse than none.</summary>
    internal static IDisposable? Open(TopLevel source, TopLevel copy)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var s = source.TryGetPlatformHandle();
        var d = copy.TryGetPlatformHandle();
        if (s?.HandleDescriptor != "HWND" || d?.HandleDescriptor != "HWND" || s.Handle == IntPtr.Zero || d.Handle == IntPtr.Zero) return null;
        int hr = DwmRegisterThumbnail(d.Handle, s.Handle, out var thumb);
        if (hr == 0 && thumb == IntPtr.Zero) hr = unchecked((int)0x80004005);
        Size size = default;
        int sizeHr = hr == 0 ? DwmQueryThumbnailSourceSize(thumb, out size) : hr;
        Log.Information("Browser fullscreen copy: register=0x{Hr:X8} source=0x{SizeHr:X8} {W}x{H}", hr, sizeHr, size.Cx, size.Cy);
        if (hr != 0 || sizeHr != 0 || size.Cx <= 0 || size.Cy <= 0)
        {
            if (thumb != IntPtr.Zero) DwmUnregisterThumbnail(thumb);
            return null;
        }
        var t = new Win32BrowserCopyThumb(s.Handle, d.Handle, thumb);
        t.Point();
        return t;
    }

    /// <summary>WPF Point (:225-240): the whole host picture, centred in the copy, never cropped.</summary>
    internal void Point()
    {
        if (_thumb == IntPtr.Zero || !GetClientRect(_source, out var src) || !GetClientRect(_dest, out var dest)) return;
        var (l, t, r, b) = BrowserFullscreenMirrorRule.FitRect(src.Right, src.Bottom, dest.Right, dest.Bottom);
        var p = new ThumbProps
        {
            Flags = TnpRectDestination | TnpVisible | TnpSourceClientAreaOnly | TnpOpacity,
            Destination = new Rect32 { Left = l, Top = t, Right = r, Bottom = b },
            Opacity = 255, Visible = true, SourceClientAreaOnly = true,
        };
        DwmUpdateThumbnailProperties(_thumb, ref p);
    }

    public void Dispose()
    {
        var thumb = _thumb;
        _thumb = IntPtr.Zero;
        try { if (thumb != IntPtr.Zero) DwmUnregisterThumbnail(thumb); }
        catch (Exception ex) { Log.Debug("Browser fullscreen copy unregister: {E}", ex.Message); }
    }

    private const int TnpRectDestination = 1, TnpOpacity = 4, TnpVisible = 8, TnpSourceClientAreaOnly = 0x10;

    [StructLayout(LayoutKind.Sequential)] private struct Rect32 { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Size { public int Cx, Cy; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ThumbProps
    {
        public int Flags;
        public Rect32 Destination, Source;
        public byte Opacity;
        [MarshalAs(UnmanagedType.Bool)] public bool Visible;
        [MarshalAs(UnmanagedType.Bool)] public bool SourceClientAreaOnly;
    }

    [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
    [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(IntPtr thumb);
    [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref ThumbProps props);
    [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out Size size);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out Rect32 rect);
}
