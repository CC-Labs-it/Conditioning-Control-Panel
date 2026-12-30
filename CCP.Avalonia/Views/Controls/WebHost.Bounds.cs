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
                if (OperatingSystem.IsWindows()) ResyncWindowsBounds(handle);
                else if (OperatingSystem.IsLinux()) ResyncLinuxBounds(handle);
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

        /// <summary>GTK logical window size for an X11 holder pixel size at GTK's integer scale factor.</summary>
        internal static (int Width, int Height) GtkWindowSizeForHolder(int holderWidth, int holderHeight, int scaleFactor)
        {
            var scale = Math.Max(1, scaleFactor);
            return (Math.Max(1, (holderWidth + scale - 1) / scale),
                Math.Max(1, (holderHeight + scale - 1) / scale));
        }

        /// <summary>True when GTK's toplevel window size disagrees with the target logical size.</summary>
        internal static bool NeedsLinuxResize(int currentWidth, int currentHeight, int targetWidth, int targetHeight) =>
            targetWidth > 0 && targetHeight > 0 && (currentWidth != targetWidth || currentHeight != targetHeight);

        /// <summary>
        /// Linux WebKitGTK (X11 / XWayland): Avalonia's NativeWebView calls <c>GtkX11WebViewAdapter.SizeChanged</c>
        /// with the control's unscaled layout size (e.g. inside <c>ShellViewbox</c>) and without dividing by GTK's
        /// integer scale factor, asynchronously resizing the embedded <c>GtkWindow</c> out of sync with Avalonia's
        /// X11 holder (<c>DumbWindow</c>) and leaving dead click zones or clipped controls. After layout settles
        /// (Background priority, after <c>X11NativeControlHost.ShowInBounds</c>), resync the child X11 window and
        /// GTK toplevel to the holder's real pixel dimensions.
        /// </summary>
        private static void ResyncLinuxBounds(IPlatformHandle? handle)
        {
            if (!OperatingSystem.IsLinux()) return;
            if (handle is not IGtkWebViewPlatformHandle gtk || gtk.WebKitWebView == IntPtr.Zero
                || handle.HandleDescriptor != "XID" || handle.Handle == IntPtr.Zero) return;
            try
            {
                if (!EnsureLinuxDisplay()) return;
                var childXid = handle.Handle;
                if (XQueryTree(_x11Display, childXid, out var root, out var parentXid, out var children, out _) == 0) return;
                if (children != IntPtr.Zero) XFree(children);
                if (parentXid == IntPtr.Zero || parentXid == root) return;
                if (!ReadX11WindowAttrs(_x11Display, parentXid, out _, out _, out var holderW, out var holderH, out var mapState)) return;
                if (mapState == 0 || holderW <= 0 || holderH <= 0) return;

                if (ReadX11WindowAttrs(_x11Display, childXid, out var cx, out var cy, out var cw, out var ch, out _)
                    && (cx != 0 || cy != 0 || cw != holderW || ch != holderH))
                {
                    XMoveResizeWindow(_x11Display, childXid, 0, 0, (uint)holderW, (uint)holderH);
                    XFlush(_x11Display);
                }
                GtkResize.Queue(gtk.WebKitWebView, holderW, holderH);
            }
            catch (Exception ex) { Log.Debug("WebHost: Linux bounds resync failed: {E}", ex.Message); }
        }

        private static IntPtr _x11Display;
        private static bool _noX11Display;

        private static bool EnsureLinuxDisplay()
        {
            if (_noX11Display) return false;
            if (_x11Display == IntPtr.Zero && (_x11Display = XOpenDisplay(IntPtr.Zero)) == IntPtr.Zero)
            {
                _noX11Display = true;
                return false;
            }
            return true;
        }

        // XWindowAttributes offsets on 64-bit Linux (matching Platform/X11BrowserCopyThumb.cs).
        [StructLayout(LayoutKind.Explicit, Size = 136)]
        private struct X11WindowAttrs
        {
            [FieldOffset(0)] public int X;
            [FieldOffset(4)] public int Y;
            [FieldOffset(8)] public int Width;
            [FieldOffset(12)] public int Height;
            [FieldOffset(92)] public int MapState;
        }

        private static bool ReadX11WindowAttrs(IntPtr display, IntPtr window, out int x, out int y, out int width, out int height, out int mapState)
        {
            if (XGetWindowAttributes(display, window, out var attrs) == 0)
            {
                x = y = width = height = mapState = 0;
                return false;
            }
            x = attrs.X;
            y = attrs.Y;
            width = attrs.Width;
            height = attrs.Height;
            mapState = attrs.MapState;
            return true;
        }

        /// <summary>Coalesces repeated resize resyncs per WebKitWebView so rapid window drags or tab switches
        /// queue at most one GLib idle callback per view and always apply the latest dimensions.</summary>
        internal sealed class GtkResizeCoalescer
        {
            private readonly object _gate = new();
            private readonly Dictionary<IntPtr, Pending> _pending = new();

            internal sealed class Pending
            {
                public IntPtr View;
                public int HolderWidth;
                public int HolderHeight;
            }

            internal Pending? EnqueueOrUpdate(IntPtr view, int holderWidth, int holderHeight)
            {
                lock (_gate)
                {
                    if (_pending.TryGetValue(view, out var existing))
                    {
                        existing.HolderWidth = holderWidth;
                        existing.HolderHeight = holderHeight;
                        return null;
                    }
                    var entry = new Pending { View = view, HolderWidth = holderWidth, HolderHeight = holderHeight };
                    _pending[view] = entry;
                    return entry;
                }
            }

            internal (int Width, int Height) Take(IntPtr view, Pending entry)
            {
                lock (_gate)
                {
                    if (_pending.TryGetValue(view, out var current) && ReferenceEquals(current, entry))
                        _pending.Remove(view);
                    return (entry.HolderWidth, entry.HolderHeight);
                }
            }

            internal void Cancel(IntPtr view, Pending entry)
            {
                lock (_gate)
                {
                    if (_pending.TryGetValue(view, out var current) && ReferenceEquals(current, entry))
                        _pending.Remove(view);
                }
            }
        }

        private static class GtkResize
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SourceFunc(IntPtr data);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint IdleAdd(SourceFunc callback, IntPtr data);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Fn1(IntPtr p);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Fn1Int(IntPtr p);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Fn1Void(IntPtr p);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void GetSizeFn(IntPtr win, out int w, out int h);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ResizeFn(IntPtr win, int w, int h);

            private sealed record Api(IdleAdd Enqueue, Fn1 GetToplevel, Fn1Int IsToplevel, Fn1Int GetScaleFactor, GetSizeFn GetSize, ResizeFn Resize, Fn1 Ref, Fn1Void Unref);
            private sealed record Request(GtkResizeCoalescer.Pending Entry, Api Api);
            private static Api? _api;
            private static readonly GtkResizeCoalescer Coalescer = new();
            private static readonly SourceFunc Apply = OnIdle;

            internal static void Queue(IntPtr view, int holderWidth, int holderHeight)
            {
                var api = _api ??= Load();
                if (api == null) return;
                var entry = Coalescer.EnqueueOrUpdate(view, holderWidth, holderHeight);
                if (entry == null) return;
                api.Ref(view);
                var state = GCHandle.Alloc(new Request(entry, api));
                try
                {
                    if (api.Enqueue(Apply, GCHandle.ToIntPtr(state)) != 0) return;
                }
                catch
                {
                    Coalescer.Cancel(view, entry);
                    state.Free();
                    api.Unref(view);
                    throw;
                }
                Coalescer.Cancel(view, entry);
                state.Free();
                api.Unref(view);
            }

            private static Api? Load()
            {
                var gtk = Platform.ScrolllerWebKitFilter.LoadedLibrary("libgtk-3.so.0");
                var glib = Platform.ScrolllerWebKitFilter.LoadedLibrary("libglib-2.0.so.0");
                var gobject = Platform.ScrolllerWebKitFilter.LoadedLibrary("libgobject-2.0.so.0");
                if (gtk == IntPtr.Zero || glib == IntPtr.Zero || gobject == IntPtr.Zero) return null;
                static T F<T>(IntPtr lib, string name) where T : Delegate =>
                    Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(lib, name));
                return new Api(
                    F<IdleAdd>(glib, "g_idle_add"),
                    F<Fn1>(gtk, "gtk_widget_get_toplevel"),
                    F<Fn1Int>(gtk, "gtk_widget_is_toplevel"),
                    F<Fn1Int>(gtk, "gtk_widget_get_scale_factor"),
                    F<GetSizeFn>(gtk, "gtk_window_get_size"),
                    F<ResizeFn>(gtk, "gtk_window_resize"),
                    F<Fn1>(gobject, "g_object_ref"),
                    F<Fn1Void>(gobject, "g_object_unref"));
            }

            private static int OnIdle(IntPtr data)
            {
                var state = GCHandle.FromIntPtr(data);
                var r = (Request)state.Target!;
                var view = r.Entry.View;
                var (holderW, holderH) = Coalescer.Take(view, r.Entry);
                try
                {
                    var toplevel = r.Api.GetToplevel(view);
                    if (toplevel != IntPtr.Zero && r.Api.IsToplevel(toplevel) != 0)
                    {
                        var (targetW, targetH) = GtkWindowSizeForHolder(holderW, holderH, r.Api.GetScaleFactor(toplevel));
                        r.Api.GetSize(toplevel, out var curW, out var curH);
                        if (NeedsLinuxResize(curW, curH, targetW, targetH))
                        {
                            r.Api.Resize(toplevel, targetW, targetH);
                            Log.Debug("WebHost: GTK window bounds {OldW}x{OldH} -> {W}x{H}", curW, curH, targetW, targetH);
                        }
                    }
                }
                catch (Exception ex) { Log.Debug("WebHost: GTK bounds resync failed: {E}", ex.Message); }
                finally { r.Api.Unref(view); state.Free(); }
                return 0;
            }
        }

        [DllImport("libX11.so.6")] private static extern IntPtr XOpenDisplay(IntPtr name);
        [DllImport("libX11.so.6")] private static extern int XFlush(IntPtr display);
        [DllImport("libX11.so.6")] private static extern int XFree(IntPtr data);
        [DllImport("libX11.so.6")] private static extern int XQueryTree(IntPtr display, IntPtr window, out IntPtr root, out IntPtr parent, out IntPtr children, out uint count);
        [DllImport("libX11.so.6")] private static extern int XGetWindowAttributes(IntPtr display, IntPtr window, out X11WindowAttrs attributes);
        [DllImport("libX11.so.6")] private static extern int XMoveResizeWindow(IntPtr display, IntPtr window, int x, int y, uint width, uint height);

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
