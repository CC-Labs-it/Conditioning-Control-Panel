using System;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Controls
{
    /// <summary>
    /// Preview bug 18: after the window was maximised, the page kept drawing at its old size in the top-left of the browser
    /// card until something re-hosted it (a fullscreen video). Avalonia.Controls.WebView 12.1.1 tells WebView2 its new size
    /// from the control's SizeChanged (NativeWebViewControlHost.UpdateAdapterSize), and the adapter then reads the size of
    /// the native window (WebView2BaseAdapter.SizeChangedCore, GetWindowRect first). The native window itself is only moved
    /// by NativeControlHost in a job posted at AfterRender, so when the adapter's read lands before that move it hands
    /// WebView2 the OLD size, and the adapter's own same-size check never asks again. Once every size change has settled
    /// (Background, after the AfterRender move), this sets the WebView2 bounds again from the native window's real size,
    /// which is what the adapter meant to do.
    /// </summary>
    public partial class WebHost
    {
        private bool _boundsResyncQueued;

        /// <summary>Test seam: replaces the native call; gets the view's platform handle.</summary>
        internal Action<IPlatformHandle?>? NativeBoundsResyncForTests { get; set; }

        private void WatchNativeBounds(NativeWebView native) =>
            native.SizeChanged += (_, _) => QueueNativeBoundsResync(native);

        private void QueueNativeBoundsResync(NativeWebView native)
        {
            if (_boundsResyncQueued) return;
            _boundsResyncQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                _boundsResyncQueued = false;
                if (!ReferenceEquals(_web, native)) return;
                IPlatformHandle? handle = null;
                try { handle = native.TryGetPlatformHandle(); }
                catch (Exception ex) { Log.Debug("WebHost: bounds resync handle failed: {E}", ex.Message); }
                if (NativeBoundsResyncForTests is { } seam) { seam(handle); return; }
                ResyncWindowsBounds(handle);
            }, DispatcherPriority.Background);
        }

        /// <summary>WebView2 only: put_Bounds from the native window's size, then NotifyParentWindowPositionChanged,
        /// the two calls WebView2BaseAdapter.SizeChangedCore makes. Linux engines size with their widget.</summary>
        private static void ResyncWindowsBounds(IPlatformHandle? handle)
        {
            if (!OperatingSystem.IsWindows()) return;
            if (handle is not IWindowsWebView2PlatformHandle win || win.CoreWebView2Controller == IntPtr.Zero || handle.Handle == IntPtr.Zero) return;
            try
            {
                if (!GetWindowRect(handle.Handle, out var rect)) return;
                var bounds = BoundsFromWindow(rect);
                if (bounds.Right <= 0 || bounds.Bottom <= 0) return;
                var controller = win.CoreWebView2Controller;
                Marshal.ThrowExceptionForHR(Marshal.GetDelegateForFunctionPointer<BoundsSetter>(Slot(controller, PutBoundsSlot))(controller, bounds));
                Marshal.ThrowExceptionForHR(Marshal.GetDelegateForFunctionPointer<ControllerCall>(Slot(controller, NotifyParentMovedSlot))(controller));
            }
            catch (Exception ex) { Log.Debug("WebHost: bounds resync failed: {E}", ex.Message); }
        }

        /// <summary>The window rectangle as WebView2 bounds: origin 0,0 in the native window, its width and height.</summary>
        internal static NativeRect BoundsFromWindow(NativeRect window) =>
            new() { Left = 0, Top = 0, Right = window.Right - window.Left, Bottom = window.Bottom - window.Top };

        // ICoreWebView2Controller: IUnknown (0-2), get_IsVisible 3, put_IsVisible 4, get_Bounds 5, put_Bounds 6,
        // get/put_ZoomFactor 7/8 (Platform/WebViewZoom), ... get/put_ParentWindow 21/22, NotifyParentWindowPositionChanged 23.
        internal const int PutBoundsSlot = 6;
        internal const int NotifyParentMovedSlot = 23;

        private static IntPtr Slot(IntPtr controller, int index) => Marshal.ReadIntPtr(Marshal.ReadIntPtr(controller), index * IntPtr.Size);

        [StructLayout(LayoutKind.Sequential)]
        internal struct NativeRect { public int Left, Top, Right, Bottom; }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int BoundsSetter(IntPtr controller, NativeRect bounds);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ControllerCall(IntPtr controller);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    }
}
