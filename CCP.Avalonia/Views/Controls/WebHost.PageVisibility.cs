using System;
using System.Runtime.InteropServices;
using Avalonia.Platform;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Controls
{
    /// <summary>
    /// Tell the engine the page is hidden or shown, the way a collapsed WPF WebView2 is hidden to its browser (WPF
    /// CounterSheetView.cs:836-840): a hidden page stops painting and its animation frames stop. Hiding the Avalonia control
    /// alone does not do it (NativeWebView only resizes on a visibility change, and the game windows run Chromium without its
    /// occlusion tracker). WebView2: <c>ICoreWebView2Controller.put_IsVisible</c>. WebKitGTK: the web view widget hidden or
    /// shown inside its toplevel on the GLib thread (an unmapped WebKitWebView is a hidden page).
    /// </summary>
    public partial class WebHost
    {
        /// <summary>What the last call told the engine (null = never told: shown, the engine's default).</summary>
        internal bool? PageShownToBrowser { get; private set; }
        private Platform.MacWebVisibility? _macVisibility;

        // Only the game's own loopback view can be cut. Rain's wardrobe has its
        // own WebAssetServer and never goes through MacGameWebView.Prepare.
        private bool MacCounterHost(Uri source) => MacLocalGame || source.AbsolutePath == "/rain-wardrobe/index.html";

        internal bool OwnsMacCounterGame()
        {
            if (Source is not { IsAbsoluteUri: true } source || source.Scheme != Uri.UriSchemeHttp
                || source.Host != "127.0.0.1" || source.Port <= 0 || source.UserInfo.Length != 0
                || !MacCounterHost(source)
                || AllowNavigation is not { } allowed) return false;
            bool SameGame(Uri uri) => uri.IsAbsoluteUri && uri.Scheme == source.Scheme &&
                uri.Authority == source.Authority && uri.UserInfo.Length == 0 && allowed(uri);
            try
            {
                return allowed(source) && (CurrentUrl == null || SameGame(CurrentUrl))
                    && (ActiveNavigation == null || SameGame(ActiveNavigation));
            }
            catch (Exception ex) { Log.Debug("WebHost: game unavailable ({Type})", ex.GetType().Name); return false; }
        }

        // A successful top-level completion gets a new identity even on a reload
        // of the exact same URI. The gate's engine number changes on both adapter
        // destruction and creation, including reuse of the same NativeWebView.
        private object? _macCounterDocument;

        internal Func<bool> PinMacCounterDocument()
        {
            var document = _macCounterDocument;
            var engine = _scrolllerEngine;
            var native = _web;
            var invoke = ScriptInvoker;
            var source = Source;
            var uri = CurrentUrl;
            return () => document != null && uri != null && OwnsMacCounterGame()
                && ReferenceEquals(document, _macCounterDocument) && _scrolllerEngine == engine
                && ReferenceEquals(native, _web) && ReferenceEquals(invoke, ScriptInvoker) && HasEngine
                && ReferenceEquals(Source, source) && ReferenceEquals(CurrentUrl, uri)
                && ActiveNavigation == null && !_awaitingReplacementStart && !_panicBlank;
        }

        internal bool MacGameCut => _macVisibility?.GameCut == true;

        internal bool SetMacGameCut(bool cut)
        {
            if (!OperatingSystem.IsMacOS() || (cut ? !OwnsMacCounterGame() : !MacGameCut)) return false;
            (_macVisibility ??= new()).GameCut = cut;
            return ApplyMacVisibility();
        }

        private bool ApplyMacVisibility(IPlatformHandle? handle = null)
        {
            if (PageShownToBrowser == null && _macVisibility?.NeedsUpdate != true) return false;
            try
            {
                handle ??= _web?.TryGetPlatformHandle();
                return handle is IAppleWKWebViewPlatformHandle apple
                    && (_macVisibility ??= new()).Apply(apple, PageShownToBrowser != false);
            }
            catch (Exception ex) { Log.Debug("WebHost: visibility unavailable ({Type})", ex.GetType().Name); return false; }
        }

        internal void SetPageShownToBrowser(bool shown)
        {
            if (PageShownToBrowser == shown) return;
            PageShownToBrowser = shown;
            try
            {
                var handle = _web?.TryGetPlatformHandle();
                if (OperatingSystem.IsMacOS()) ApplyMacVisibility(handle);
                else if (OperatingSystem.IsWindows() && handle is IWindowsWebView2PlatformHandle win && win.CoreWebView2Controller != IntPtr.Zero)
                {
                    var controller = win.CoreWebView2Controller;
                    var setter = Marshal.ReadIntPtr(Marshal.ReadIntPtr(controller), 4 * IntPtr.Size);
                    Marshal.ThrowExceptionForHR(Marshal.GetDelegateForFunctionPointer<WindowsVisibleSetter>(setter)(controller, shown ? 1 : 0));
                }
                else if (OperatingSystem.IsLinux() && handle is IGtkWebViewPlatformHandle gtk && gtk.WebKitWebView != IntPtr.Zero)
                    GtkShow.Queue(gtk.WebKitWebView, shown);
            }
            catch (Exception ex) { Log.Debug("WebHost: page visibility {Shown} failed: {E}", shown, ex.Message); }
        }

        private static class GtkShow
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SourceFunc(IntPtr data);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint IdleAdd(SourceFunc callback, IntPtr data);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Fn1Void(IntPtr p);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Fn1(IntPtr p);
            private sealed record Api(IdleAdd Enqueue, Fn1Void Show, Fn1Void Hide, Fn1 Ref, Fn1Void Unref);
            private sealed record Request(IntPtr View, bool Shown, Api Api);
            private static Api? _api;
            private static readonly SourceFunc Apply = OnIdle;

            internal static void Queue(IntPtr view, bool shown)
            {
                var api = _api ??= Load();
                if (api == null) return;
                api.Ref(view);
                var state = GCHandle.Alloc(new Request(view, shown, api));
                if (api.Enqueue(Apply, GCHandle.ToIntPtr(state)) != 0) return;
                state.Free();
                api.Unref(view);
            }

            private static Api? Load()
            {
                var gtk = Platform.ScrolllerWebKitFilter.LoadedLibrary("libgtk-3.so.0");
                var glib = Platform.ScrolllerWebKitFilter.LoadedLibrary("libglib-2.0.so.0");
                var gobject = Platform.ScrolllerWebKitFilter.LoadedLibrary("libgobject-2.0.so.0");
                if (gtk == IntPtr.Zero || glib == IntPtr.Zero || gobject == IntPtr.Zero) return null;
                T F<T>(IntPtr lib, string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(lib, name));
                return new Api(F<IdleAdd>(glib, "g_idle_add"), F<Fn1Void>(gtk, "gtk_widget_show"), F<Fn1Void>(gtk, "gtk_widget_hide"),
                    F<Fn1>(gobject, "g_object_ref"), F<Fn1Void>(gobject, "g_object_unref"));
            }

            private static int OnIdle(IntPtr data)
            {
                var state = GCHandle.FromIntPtr(data);
                var r = (Request)state.Target!;
                try { if (r.Shown) r.Api.Show(r.View); else r.Api.Hide(r.View); }
                catch (Exception ex) { Log.Debug("WebHost: GTK page visibility failed: {E}", ex.Message); }
                finally { r.Api.Unref(r.View); state.Free(); }
                return 0;
            }
        }
    }
}
