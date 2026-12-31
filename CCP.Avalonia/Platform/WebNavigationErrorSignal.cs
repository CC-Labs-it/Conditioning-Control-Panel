using System;
using System.Runtime.InteropServices;
using Avalonia.Platform;
using Avalonia.Threading;
namespace ConditioningControlPanel.Avalonia.Platform;
// WPF EnhancementPlayerWindow.xaml.cs:1838: a failed page load names CoreWebView2NavigationCompletedEventArgs.WebErrorStatus
// ("ConnectionAborted", "HostNameNotResolved"). Avalonia's NavigationCompleted carries only IsSuccess, so this listens
// where the engine reports the reason: WebView2's own NavigationCompleted on Windows (the same enum WPF prints), and
// WebKitGTK's load-failed on Linux, whose GError message is the closest name WebKit gives ("Could not resolve host").
internal sealed class WebNavigationErrorSignal(Action detach) : IDisposable {
    private Action? _detach = detach;
    public void Dispose() { var stop = _detach; _detach = null; stop?.Invoke(); }

    internal static IDisposable Attach(IPlatformHandle? handle, Action<string> failed) {
        if (OperatingSystem.IsWindows() && handle is IWindowsWebView2PlatformHandle win) return Windows(win, failed);
        var view = handle switch { IGtkWebViewPlatformHandle gtk => gtk.WebKitWebView, ILinuxWpePlatformHandle wpe => wpe.WebKitWebView, _ => IntPtr.Zero };
        if (!OperatingSystem.IsLinux() || view == IntPtr.Zero) throw new NotSupportedException("Navigation error signal unavailable");
        g_object_ref(view); var live = true;
        // WebKitWebView::load-failed (view, load_event, failing_uri, GError*, data). FALSE keeps WebKit's own handling.
        LoadFailed callback = (_, _, _, error, _) => {
            var name = ErrorMessage(error);
            if (name != null) Dispatcher.UIThread.Post(() => { if (live) failed(name); });
            return 0;
        };
        var id = g_signal_connect_data(view, "load-failed", callback, IntPtr.Zero, IntPtr.Zero, 0);
        if (id == 0) { g_object_unref(view); throw new InvalidOperationException("Navigation error signal unavailable"); }
        return new WebNavigationErrorSignal(() => { live = false; g_signal_handler_disconnect(view, id); g_object_unref(view); GC.KeepAlive(callback); });
    }

    // GError { GQuark domain; gint code; gchar *message; }: the message sits after two 32-bit fields.
    private static string? ErrorMessage(IntPtr error) {
        if (error == IntPtr.Zero) return null;
        var message = Marshal.ReadIntPtr(error, 8);
        var text = message == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(message);
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static IDisposable Windows(IWindowsWebView2PlatformHandle handle, Action<string> failed) {
        var core = Microsoft.Web.WebView2.Core.CoreWebView2.CreateFromComICoreWebView2(handle.CoreWebView2);
        EventHandler<Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs> callback =
            (_, e) => { if (!e.IsSuccess) failed(e.WebErrorStatus.ToString()); };
        core.NavigationCompleted += callback;
        return new WebNavigationErrorSignal(() => core.NavigationCompleted -= callback);
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int LoadFailed(IntPtr view, int loadEvent, IntPtr failingUri, IntPtr error, IntPtr data);
    [DllImport("libgobject-2.0.so.0")] private static extern IntPtr g_object_ref(IntPtr view);
    [DllImport("libgobject-2.0.so.0")] private static extern void g_object_unref(IntPtr view);
    [DllImport("libgobject-2.0.so.0")] private static extern ulong g_signal_connect_data(IntPtr view, [MarshalAs(UnmanagedType.LPUTF8Str)] string signal, LoadFailed callback, IntPtr data, IntPtr destroy, int flags);
    [DllImport("libgobject-2.0.so.0")] private static extern void g_signal_handler_disconnect(IntPtr view, ulong id);
}
