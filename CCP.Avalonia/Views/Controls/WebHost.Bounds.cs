using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Controls
{
    /// <summary>
    /// Preview bugs 18 and 53: after the window was maximised, the page kept drawing at its old size in the top-left of the
    /// browser card until something re-hosted it (a fullscreen video). Avalonia.Controls.WebView 12.1.1 tells WebView2 its
    /// size only from the control's own SizeChanged (NativeWebViewControlHost.UpdateAdapterSize), and the adapter then reads
    /// the size of the native window (WebView2BaseAdapter.SizeChangedCore, GetWindowRect first). The panel sits in a Viewbox
    /// (MainShellWindow ShellViewbox, Stretch Fill), so a maximise changes only the Viewbox's scale: the web view's own size
    /// never changes and WebView2 is never told, while Avalonia's NativeControlHost, which watches the bounds of every
    /// ancestor, does move and resize the native window to the scaled size (round 3 listened to the view's own SizeChanged
    /// and so never ran either). This watches what NativeControlHost watches, the bounds and visibility of the view and of
    /// every ancestor, and once a change has settled (Background, after NativeControlHost's AfterRender move) sets the
    /// WebView2 bounds from the native window's real size, when they differ.
    /// </summary>
    public partial class WebHost
    {
        private bool _boundsResyncQueued;

        /// <summary>Test seam: replaces the native call; gets the view's platform handle.</summary>
        internal Action<IPlatformHandle?>? NativeBoundsResyncForTests { get; set; }

        private void WatchNativeBounds(NativeWebView native)
        {
            var watched = new List<Visual>();
            void OnChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
            {
                if (e.Property == Visual.BoundsProperty || e.Property == Visual.IsVisibleProperty) QueueNativeBoundsResync(native);
            }
            void Unwatch()
            {
                foreach (var v in watched) v.PropertyChanged -= OnChanged;
                watched.Clear();
            }
            native.AttachedToVisualTree += (_, _) =>
            {
                Unwatch();
                for (Visual? v = native; v != null; v = v.GetVisualParent())
                {
                    v.PropertyChanged += OnChanged;
                    watched.Add(v);
                }
                QueueNativeBoundsResync(native);
            };
            native.DetachedFromVisualTree += (_, _) => Unwatch();
        }

        // A reparented player can change native scale without a managed Bounds change.
        internal void ResyncAfterFullscreenMove()
        {
            if (_web is { } native) QueueNativeBoundsResync(native);
        }

        private void QueueNativeBoundsResync(NativeWebView native)
        {
            if (_boundsResyncQueued) return;
            _boundsResyncQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                _boundsResyncQueued = false;
                if (!ReferenceEquals(_web, native) || !native.IsEffectivelyVisible) return;
                IPlatformHandle? handle = null;
                try { handle = native.TryGetPlatformHandle(); }
                catch (Exception ex) { Log.Debug("WebHost: bounds resync handle failed: {E}", ex.Message); }
                if (NativeBoundsResyncForTests is { } seam) { seam(handle); return; }
                ResyncWindowsBounds(handle);
            }, DispatcherPriority.Background);
        }

        /// <summary>WebView2 only: put_Bounds from the native window's size, then NotifyParentWindowPositionChanged, the two
        /// calls WebView2BaseAdapter.SizeChangedCore makes, skipped when WebView2 already has that size or the native window
        /// is hidden (a hidden one is parked at its unscaled size). Linux engines size with their widget.</summary>
        private static void ResyncWindowsBounds(IPlatformHandle? handle)
        {
            if (!OperatingSystem.IsWindows()) return;
            if (handle is not IWindowsWebView2PlatformHandle win || win.CoreWebView2Controller == IntPtr.Zero || handle.Handle == IntPtr.Zero) return;
            try
            {
                if (!IsWindowVisible(handle.Handle) || !GetWindowRect(handle.Handle, out var rect)) return;
                var bounds = BoundsFromWindow(rect);
                if (bounds.Right <= 0 || bounds.Bottom <= 0) return;
                var controller = win.CoreWebView2Controller;
                if (Marshal.GetDelegateForFunctionPointer<BoundsGetter>(Slot(controller, GetBoundsSlot))(controller, out var now) >= 0
                    && !NeedsBounds(now, bounds)) return;
                Marshal.ThrowExceptionForHR(Marshal.GetDelegateForFunctionPointer<BoundsSetter>(Slot(controller, PutBoundsSlot))(controller, bounds));
                Marshal.ThrowExceptionForHR(Marshal.GetDelegateForFunctionPointer<ControllerCall>(Slot(controller, NotifyParentMovedSlot))(controller));
                Log.Debug("WebHost: WebView2 bounds {OldW}x{OldH} -> {W}x{H}", now.Right - now.Left, now.Bottom - now.Top, bounds.Right, bounds.Bottom);
            }
            catch (Exception ex) { Log.Debug("WebHost: bounds resync failed: {E}", ex.Message); }
        }

        /// <summary>The window rectangle as WebView2 bounds: origin 0,0 in the native window, its width and height.</summary>
        internal static NativeRect BoundsFromWindow(NativeRect window) =>
            new() { Left = 0, Top = 0, Right = window.Right - window.Left, Bottom = window.Bottom - window.Top };

        /// <summary>WebView2's bounds differ from the ones the native window asks for.</summary>
        internal static bool NeedsBounds(NativeRect now, NativeRect wanted) =>
            now.Left != wanted.Left || now.Top != wanted.Top || now.Right != wanted.Right || now.Bottom != wanted.Bottom;

        // ICoreWebView2Controller: IUnknown (0-2), get_IsVisible 3, put_IsVisible 4, get_Bounds 5, put_Bounds 6,
        // get/put_ZoomFactor 7/8 (Platform/WebViewZoom), ... get/put_ParentWindow 21/22, NotifyParentWindowPositionChanged 23.
        internal const int GetBoundsSlot = 5;
        internal const int PutBoundsSlot = 6;
        internal const int NotifyParentMovedSlot = 23;

        private static IntPtr Slot(IntPtr controller, int index) => Marshal.ReadIntPtr(Marshal.ReadIntPtr(controller), index * IntPtr.Size);

        [StructLayout(LayoutKind.Sequential)]
        internal struct NativeRect { public int Left, Top, Right, Bottom; }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int BoundsGetter(IntPtr controller, out NativeRect bounds);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int BoundsSetter(IntPtr controller, NativeRect bounds);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ControllerCall(IntPtr controller);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr hwnd);
    }
}
