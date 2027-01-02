using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Controls;
using Newtonsoft.Json;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// The game's last frame as a still picture (WPF <c>Controls/GameCounterSheet.cs</c> CaptureAsync), for the Prize Counter sheet
/// that opens over a game: the still sits under the scrim while the game's native view is cut out. One path per engine, each
/// the engine's own capture of what the page shows, so the page's DOM HUD is in it:
/// WebView2 <c>CapturePreviewAsync</c> (exactly what WPF calls), WebKitGTK <c>webkit_web_view_get_snapshot</c> of the visible
/// region (X11 and Wayland sessions alike: the web process renders it, nothing is read off the screen). When neither answers
/// (WPE, an old engine, a failure), the page hands over its own largest canvas from inside an animation frame, where a WebGL
/// canvas still holds the frame it just drew without <c>preserveDrawingBuffer</c>.
/// </summary>
internal static class WebViewStill
{
    /// <summary>How long the page's own canvas is waited on (the WPF still budget is 350 ms in all).</summary>
    internal const int PageFramePollMs = 40, PageFramePolls = 6;

    internal static Task<Bitmap?> CaptureAsync(WebHost web) =>
        OperatingSystem.IsMacOS() ? CaptureMacGameAsync(web) : CaptureEngineAsync(web);

    internal static async Task<Bitmap?> CaptureMacGameAsync(WebHost web)
    {
        var current = web.PinMacCounterDocument();
        try
        {
            var bmp = await FromPageCanvas(web, current).ConfigureAwait(true);
            if (bmp == null || current()) return bmp;
            bmp.Dispose();
        }
        catch (Exception ex) { Log.Debug("GameStill: page frame unavailable ({Type})", ex.GetType().Name); }
        return null;
    }

    private static async Task<Bitmap?> CaptureEngineAsync(WebHost web)
    {
        IPlatformHandle? handle = null;
        try { handle = web.NativeView?.TryGetPlatformHandle(); }
        catch (Exception ex) { Log.Debug("GameStill: no platform handle: {E}", ex.Message); }
        Bitmap? still = null;
        try
        {
            if (OperatingSystem.IsWindows() && handle is IWindowsWebView2PlatformHandle win && win.CoreWebView2 != IntPtr.Zero)
                still = await CaptureWebView2(win.CoreWebView2).ConfigureAwait(true);
            else if (OperatingSystem.IsLinux() && handle is IGtkWebViewPlatformHandle gtk && gtk.WebKitWebView != IntPtr.Zero)
                still = await GtkSnapshot.CaptureAsync(gtk.WebKitWebView).ConfigureAwait(true);
        }
        catch (Exception ex) { Log.Debug("GameStill: engine capture failed: {E}", ex.Message); }
        if (still != null) return still;
        try { return await FromPageCanvas(web).ConfigureAwait(true); }
        catch (Exception ex) { Log.Debug("GameStill: page frame failed: {E}", ex.Message); return null; }
    }

    // ============================== Windows: WebView2 ==============================

    [MethodImpl(MethodImplOptions.NoInlining)]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static async Task<Bitmap?> CaptureWebView2(IntPtr core)
    {
        var view = Microsoft.Web.WebView2.Core.CoreWebView2.CreateFromComICoreWebView2(core);
        using var ms = new MemoryStream();
        await view.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Jpeg, ms).ConfigureAwait(true);
        if (ms.Length == 0) return null;
        ms.Position = 0;
        return new Bitmap(ms);
    }

    // ============================== any engine: the page's own canvas ==============================

    /// <summary>Asks for the frame inside the next animation frame (after the game's own draw of it), then reads it.</summary>
    internal const string PageFrameAsk =
        "(function(){try{window.__ccpStill='';requestAnimationFrame(function(){try{var best=null,area=0;" +
        "document.querySelectorAll('canvas').forEach(function(c){var r=c.getBoundingClientRect();var a=r.width*r.height;" +
        "if(a>area&&c.width>0&&c.height>0){area=a;best=c;}});window.__ccpStill=best?best.toDataURL('image/jpeg',0.85):'-';}" +
        "catch(e){window.__ccpStill='-';}});}catch(e){}return 1;})()";

    internal const string PageFrameRead = "(function(){var s=window.__ccpStill||'';if(s)window.__ccpStill='';return s;})()";

    private static async Task<Bitmap?> FromPageCanvas(WebHost web, Func<bool>? current = null)
    {
        if (!web.HasEngine || current?.Invoke() == false) return null;
        var asked = await web.InvokeScriptAsync(PageFrameAsk).ConfigureAwait(true);
        if (current?.Invoke() == false || asked == null) return null;
        for (int i = 0; i < PageFramePolls; i++)
        {
            await Task.Delay(PageFramePollMs).ConfigureAwait(true);
            if (current?.Invoke() == false) return null;
            var raw = await web.InvokeScriptAsync(PageFrameRead).ConfigureAwait(true);
            if (current?.Invoke() == false) return null;
            var url = Unquote(raw);
            if (string.IsNullOrEmpty(url)) continue;
            return DecodeDataUrl(url);
        }
        return null;
    }

    /// <summary>WebView2 hands a string back as a JSON literal, WebKitGTK raw (WebHost.InvokeScriptAsync).</summary>
    internal static string? Unquote(string? raw)
    {
        if (string.IsNullOrEmpty(raw) || raw == "null") return null;
        if (raw[0] != '"') return raw;
        try { return JsonConvert.DeserializeObject<string>(raw); }
        catch (JsonException) { return null; }
    }

    /// <summary>A <c>data:image/...;base64,</c> picture, or null (the page said <c>-</c>: no canvas to read).</summary>
    internal static Bitmap? DecodeDataUrl(string url)
    {
        int comma = url.IndexOf(',');
        if (!url.StartsWith("data:image/", StringComparison.Ordinal) || comma < 0) return null;
        var bytes = Convert.FromBase64String(url[(comma + 1)..]);
        if (bytes.Length == 0) return null;
        using var ms = new MemoryStream(bytes);
        return new Bitmap(ms);
    }

    // ============================== Linux: WebKitGTK ==============================

    /// <summary><c>webkit_web_view_get_snapshot</c> on the GLib thread (every WebKit call is queued there, as WebViewAudio
    /// does), its cairo image copied out there, the bitmap made on the UI thread.</summary>
    private static class GtkSnapshot
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SourceFunc(IntPtr data);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint IdleAdd(SourceFunc callback, IntPtr data);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ReadyCallback(IntPtr source, IntPtr result, IntPtr data);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void GetSnapshot(IntPtr view, int region, int options, IntPtr cancellable, ReadyCallback callback, IntPtr data);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr GetSnapshotFinish(IntPtr view, IntPtr result, out IntPtr error);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Fn1(IntPtr p);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Fn1Void(IntPtr p);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Fn1Int(IntPtr p);

        private const int RegionVisible = 0, OptionsNone = 0, CairoImageSurface = 0, CairoArgb32 = 0, CairoRgb24 = 1;

        private sealed record Api(IdleAdd Enqueue, GetSnapshot Snapshot, GetSnapshotFinish Finish, Fn1 Ref, Fn1Void Unref, Fn1Void ErrorFree,
            Fn1Int SurfaceType, Fn1Void Flush, Fn1Int Width, Fn1Int Height, Fn1Int Stride, Fn1Int Format, Fn1 Data, Fn1Void Destroy);

        private sealed class Request(IntPtr view, Api api)
        {
            internal readonly IntPtr View = view;
            internal readonly Api Api = api;
            internal readonly TaskCompletionSource<(byte[] Pixels, int W, int H, int Stride, bool Opaque)?> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal GCHandle Self;
        }

        private static Api? _api;
        private static bool _tried;
        private static readonly SourceFunc Start = OnStart;
        private static readonly ReadyCallback Ready = OnReady;

        private static Api? Load()
        {
            if (_tried) return _api;
            _tried = true;
            IntPtr webkit = IntPtr.Zero;
            foreach (var name in ScrolllerWebKitFilter.Libraries)
                if ((webkit = ScrolllerWebKitFilter.LoadedLibrary(name)) != IntPtr.Zero) break;
            var glib = ScrolllerWebKitFilter.LoadedLibrary("libglib-2.0.so.0");
            var gobject = ScrolllerWebKitFilter.LoadedLibrary("libgobject-2.0.so.0");
            var cairo = ScrolllerWebKitFilter.LoadedLibrary("libcairo.so.2");
            if (webkit == IntPtr.Zero || glib == IntPtr.Zero || gobject == IntPtr.Zero || cairo == IntPtr.Zero) return null;
            T F<T>(IntPtr lib, string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(lib, name));
            try
            {
                _api = new Api(F<IdleAdd>(glib, "g_idle_add"), F<GetSnapshot>(webkit, "webkit_web_view_get_snapshot"),
                    F<GetSnapshotFinish>(webkit, "webkit_web_view_get_snapshot_finish"), F<Fn1>(gobject, "g_object_ref"),
                    F<Fn1Void>(gobject, "g_object_unref"), F<Fn1Void>(glib, "g_error_free"),
                    F<Fn1Int>(cairo, "cairo_surface_get_type"), F<Fn1Void>(cairo, "cairo_surface_flush"),
                    F<Fn1Int>(cairo, "cairo_image_surface_get_width"), F<Fn1Int>(cairo, "cairo_image_surface_get_height"),
                    F<Fn1Int>(cairo, "cairo_image_surface_get_stride"), F<Fn1Int>(cairo, "cairo_image_surface_get_format"),
                    F<Fn1>(cairo, "cairo_image_surface_get_data"), F<Fn1Void>(cairo, "cairo_surface_destroy"));
            }
            catch (Exception ex) { Log.Debug("GameStill: WebKitGTK snapshot API missing: {E}", ex.Message); _api = null; }
            return _api;
        }

        internal static async Task<Bitmap?> CaptureAsync(IntPtr view)
        {
            if (Load() is not { } api) return null;
            var request = new Request(view, api);
            api.Ref(view);   // the view outlives the queued call even if its adapter goes meanwhile
            request.Self = GCHandle.Alloc(request);
            try
            {
                if (api.Enqueue(Start, GCHandle.ToIntPtr(request.Self)) == 0) { Release(request); return null; }
            }
            catch { Release(request); throw; }
            var shot = await request.Done.Task.ConfigureAwait(false);
            if (shot is not { } s) return null;
            return await Dispatcher.UIThread.InvokeAsync(() => ToBitmap(s.Pixels, s.W, s.H, s.Stride, s.Opaque));
        }

        private static void Release(Request r)
        {
            try { r.Api.Unref(r.View); } catch (Exception ex) { Log.Debug("GameStill: unref: {E}", ex.Message); }
            if (r.Self.IsAllocated) r.Self.Free();
            r.Done.TrySetResult(null);
        }

        private static int OnStart(IntPtr data)
        {
            var r = (Request)GCHandle.FromIntPtr(data).Target!;
            try { r.Api.Snapshot(r.View, RegionVisible, OptionsNone, IntPtr.Zero, Ready, data); }
            catch (Exception ex) { Log.Debug("GameStill: snapshot start: {E}", ex.Message); Release(r); }
            return 0;   // once
        }

        private static void OnReady(IntPtr source, IntPtr result, IntPtr data)
        {
            var r = (Request)GCHandle.FromIntPtr(data).Target!;
            (byte[], int, int, int, bool)? shot = null;
            try
            {
                var surface = r.Api.Finish(r.View, result, out var error);
                if (error != IntPtr.Zero) r.Api.ErrorFree(error);
                if (surface != IntPtr.Zero)
                {
                    try
                    {
                        r.Api.Flush(surface);
                        int format = r.Api.Format(surface);
                        if (r.Api.SurfaceType(surface) == CairoImageSurface && (format == CairoArgb32 || format == CairoRgb24))
                        {
                            int w = r.Api.Width(surface), h = r.Api.Height(surface), stride = r.Api.Stride(surface);
                            var bits = r.Api.Data(surface);
                            if (w > 0 && h > 0 && stride >= w * 4 && bits != IntPtr.Zero)
                            {
                                var pixels = new byte[checked(stride * h)];
                                Marshal.Copy(bits, pixels, 0, pixels.Length);
                                shot = (pixels, w, h, stride, format == CairoRgb24);
                            }
                        }
                    }
                    finally { r.Api.Destroy(surface); }
                }
            }
            catch (Exception ex) { Log.Debug("GameStill: snapshot finish: {E}", ex.Message); }
            try { r.Api.Unref(r.View); } catch (Exception ex) { Log.Debug("GameStill: unref: {E}", ex.Message); }
            if (r.Self.IsAllocated) r.Self.Free();
            r.Done.TrySetResult(shot);
        }
    }

    /// <summary>A cairo image (premultiplied ARGB32 or RGB24, native-endian: BGRA in memory on x64) as a bitmap.</summary>
    internal static Bitmap ToBitmap(byte[] pixels, int width, int height, int stride, bool opaque)
    {
        if (opaque) for (int y = 0; y < height; y++) for (int x = 0; x < width; x++) pixels[y * stride + x * 4 + 3] = 255;
        var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            return new Bitmap(global::Avalonia.Platform.PixelFormat.Bgra8888, global::Avalonia.Platform.AlphaFormat.Premul,
                pin.AddrOfPinnedObject(), new PixelSize(width, height), new Vector(96, 96), stride);
        }
        finally { pin.Free(); }
    }
}
