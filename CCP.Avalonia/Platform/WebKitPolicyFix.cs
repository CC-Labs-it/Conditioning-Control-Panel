using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform;
using Avalonia.Threading;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// Fixes four WebKitGTK policy/navigation defects in Avalonia.Controls.WebView 12.1.1's
/// <c>GtkWebViewAdapter</c> on Linux:
/// <list type="number">
///   <item>Returning TRUE from <c>decide-policy</c> without calling <c>webkit_policy_decision_ignore</c>
///         lets WebKit finalize the decision as <c>use()</c>, so cancelled navigations and handled/suppressed
///         popups still proceed.</item>
///   <item>Returning TRUE for <c>WEBKIT_POLICY_DECISION_TYPE_RESPONSE</c> bypasses WebKit's default
///         MIME-type response decision handler.</item>
///   <item><c>WebKitWebView::create</c> is never connected, so JavaScript <c>window.open</c> clicks
///         silently drop instead of routing through <c>WebHost</c>'s popup policy.</item>
///   <item><c>decide-policy</c> fires for every subframe (e.g. ad iframes on HypnoTube video pages) as well
///         as the main frame; driving top-level navigation lifecycle from <c>load-changed</c>
///         (<c>STARTED</c>/<c>REDIRECTED</c>/<c>FINISHED</c>, main frame only) stops subframe loads from
///         poisoning <c>ActiveNavigation</c> or tearing down fullscreen, audio sync and Deeper.</item>
/// </list>
/// All GLib/GTK calls run on the GLib thread via <c>g_idle_add</c>, against the WebKit library Avalonia
/// already loaded (<c>RTLD_NOLOAD</c>). Never throws.
/// </summary>
internal static class WebKitPolicyFix
{
    internal const int PolicyDecisionNavigationAction = 0;
    internal const int PolicyDecisionNewWindowAction = 1;
    internal const int PolicyDecisionResponse = 2;

    internal const int LoadEventStarted = 0;
    internal const int LoadEventRedirected = 1;
    internal const int LoadEventCommitted = 2;
    internal const int LoadEventFinished = 3;

    internal enum PolicyOutcome
    {
        Fallthrough,
        Ignore,
    }

    internal static PolicyOutcome EvaluatePolicyDecision(
        int decisionType,
        string? rawUri,
        Func<Uri?, bool> allowNavigation,
        Func<Uri?, bool> handleNewWindow)
    {
        switch (decisionType)
        {
            case PolicyDecisionNavigationAction:
                return allowNavigation(ParseAbsoluteUri(rawUri)) ? PolicyOutcome.Fallthrough : PolicyOutcome.Ignore;
            case PolicyDecisionNewWindowAction:
                return handleNewWindow(ParseAbsoluteUri(rawUri)) ? PolicyOutcome.Ignore : PolicyOutcome.Fallthrough;
            default:
                // WEBKIT_POLICY_DECISION_TYPE_RESPONSE (2): fall through to WebKit's default MIME handler.
                return PolicyOutcome.Fallthrough;
        }
    }

    internal static Uri? ParseAbsoluteUri(string? rawUri) =>
        !string.IsNullOrEmpty(rawUri) && Uri.TryCreate(rawUri, UriKind.Absolute, out var uri) ? uri : null;

    /// <summary>Locates the private <c>_decidePolicySignal</c> field on <c>GtkWebViewAdapter</c> (or a subclass).</summary>
    internal static FieldInfo? FindDecidePolicySignalField(Type adapterType)
    {
        for (var t = adapterType; t != null; t = t.BaseType)
        {
            var field = t.GetField("_decidePolicySignal", BindingFlags.Instance | BindingFlags.NonPublic);
            if (field != null) return field;
        }
        return null;
    }

    /// <summary>Extracts and clears <c>_decidePolicySignal</c> so <c>GtkWebViewAdapter.DisposeSafe</c> will not
    /// double-disconnect it. Returns true only when a live disposable signal was taken.</summary>
    internal static bool TryTakeDecidePolicySignal(object adapter, out IDisposable? signal)
    {
        signal = null;
        var field = FindDecidePolicySignalField(adapter.GetType());
        if (field == null) return false;
        if (field.GetValue(adapter) is not IDisposable current) return false;
        field.SetValue(adapter, null);
        signal = current;
        return true;
    }

    /// <summary>Installs the WebKitGTK policy, create-window, and top-level load-changed hooks on the GLib thread.
    /// Resolves to a disposable guard once installed, or null off Linux / when unsupported.</summary>
    internal static Task<IDisposable?> AttachAsync(
        IPlatformHandle? handle,
        Func<Uri?, bool> allowNavigation,
        Func<Uri?, bool> handleNewWindow,
        Action<Uri?> onTopLevelLoadStarted,
        Action onTopLevelLoadFinished)
    {
        if (!OperatingSystem.IsLinux() || handle is not IGtkWebViewPlatformHandle gtk || gtk.WebKitWebView == IntPtr.Zero)
            return Task.FromResult<IDisposable?>(null);

        try
        {
            var api = Api.Load();
            if (api == null) return Task.FromResult<IDisposable?>(null);

            var done = new TaskCompletionSource<IDisposable?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var connection = new Connection(
                handle,
                gtk.WebKitWebView,
                api,
                allowNavigation,
                handleNewWindow,
                onTopLevelLoadStarted,
                onTopLevelLoadFinished,
                done);

            api.ObjectRef(gtk.WebKitWebView);
            var gcHandle = GCHandle.Alloc(connection);
            connection.AttachHandle = gcHandle;
            try
            {
                if (api.IdleAdd(AttachIdleCallback, GCHandle.ToIntPtr(gcHandle)) != 0)
                    return done.Task;
            }
            catch
            {
                gcHandle.Free();
                api.ObjectUnref(gtk.WebKitWebView);
                throw;
            }
            gcHandle.Free();
            api.ObjectUnref(gtk.WebKitWebView);
            return Task.FromResult<IDisposable?>(null);
        }
        catch (Exception ex)
        {
            Log.Debug("WebKitPolicyFix: attach unavailable: {E}", ex.Message);
            return Task.FromResult<IDisposable?>(null);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int IdleFn(IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint IdleAddFn(IdleFn callback, IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Fn1(IntPtr a);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Fn1Void(IntPtr a);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DecidePolicyFn(IntPtr view, IntPtr decision, int type, IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr CreateWindowFn(IntPtr view, IntPtr action, IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void LoadChangedFn(IntPtr view, int loadEvent, IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate ulong ConnectDecideFn(IntPtr instance, [MarshalAs(UnmanagedType.LPUTF8Str)] string signal, DecidePolicyFn cb, IntPtr data, IntPtr destroy, int flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate ulong ConnectCreateFn(IntPtr instance, [MarshalAs(UnmanagedType.LPUTF8Str)] string signal, CreateWindowFn cb, IntPtr data, IntPtr destroy, int flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate ulong ConnectLoadFn(IntPtr instance, [MarshalAs(UnmanagedType.LPUTF8Str)] string signal, LoadChangedFn cb, IntPtr data, IntPtr destroy, int flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void DisconnectFn(IntPtr instance, ulong id);

    private static readonly IdleFn AttachIdleCallback = OnAttachIdle;
    private static readonly IdleFn DetachIdleCallback = OnDetachIdle;

    private static int OnAttachIdle(IntPtr data)
    {
        var handle = GCHandle.FromIntPtr(data);
        var conn = (Connection)handle.Target!;
        conn.AttachOnGlib();
        return 0;
    }

    private static int OnDetachIdle(IntPtr data)
    {
        var handle = GCHandle.FromIntPtr(data);
        var conn = (Connection)handle.Target!;
        conn.DetachOnGlib();
        handle.Free();
        return 0;
    }

    private sealed class Connection : IDisposable
    {
        private readonly object _adapter;
        private readonly IntPtr _view;
        private readonly Api _api;
        private readonly Func<Uri?, bool> _allowNavigation;
        private readonly Func<Uri?, bool> _handleNewWindow;
        private readonly Action<Uri?> _onTopLevelLoadStarted;
        private readonly Action _onTopLevelLoadFinished;
        private readonly TaskCompletionSource<IDisposable?> _done;
        private readonly DecidePolicyFn _decideCb;
        private readonly CreateWindowFn _createCb;
        private readonly LoadChangedFn _loadCb;
        private readonly Func<Uri?, bool> _allowNavThunk;
        private readonly Func<Uri?, bool> _handlePopupThunk;

        private ulong _decideId, _createId, _loadId;
        private int _disposed;
        private int _viewRefHeld = 1;
        internal GCHandle AttachHandle;

        public Connection(
            object adapter,
            IntPtr view,
            Api api,
            Func<Uri?, bool> allowNavigation,
            Func<Uri?, bool> handleNewWindow,
            Action<Uri?> onTopLevelLoadStarted,
            Action onTopLevelLoadFinished,
            TaskCompletionSource<IDisposable?> done)
        {
            _adapter = adapter;
            _view = view;
            _api = api;
            _allowNavigation = allowNavigation;
            _handleNewWindow = handleNewWindow;
            _onTopLevelLoadStarted = onTopLevelLoadStarted;
            _onTopLevelLoadFinished = onTopLevelLoadFinished;
            _done = done;
            _decideCb = OnDecidePolicy;
            _createCb = OnCreateWindow;
            _loadCb = OnLoadChanged;
            _allowNavThunk = InvokeAllowNavigation;
            _handlePopupThunk = InvokeHandleNewWindow;
        }

        private void ReleaseViewRef()
        {
            if (Interlocked.Exchange(ref _viewRefHeld, 0) == 1)
            {
                try { _api.ObjectUnref(_view); } catch { }
            }
        }

        private void FreeAttachHandle()
        {
            if (AttachHandle.IsAllocated) AttachHandle.Free();
        }

        private bool InvokeAllowNavigation(Uri? navUri)
        {
            bool allowed = true;
            WebKitGlibWait.Invoke(() =>
            {
                if (Volatile.Read(ref _disposed) == 0) allowed = _allowNavigation(navUri);
            });
            return allowed;
        }

        private bool InvokeHandleNewWindow(Uri? popupUri)
        {
            bool handled = false;
            WebKitGlibWait.Invoke(() =>
            {
                if (Volatile.Read(ref _disposed) == 0) handled = _handleNewWindow(popupUri);
            });
            return handled;
        }

        internal void AttachOnGlib()
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                ReleaseViewRef();
                FreeAttachHandle();
                _done.TrySetResult(null);
                return;
            }
            try
            {
                if (TryTakeDecidePolicySignal(_adapter, out var oldSignal))
                {
                    oldSignal!.Dispose();
                    _decideId = _api.ConnectDecide(_view, "decide-policy", _decideCb, IntPtr.Zero, IntPtr.Zero, 0);
                    _loadId = _api.ConnectLoad(_view, "load-changed", _loadCb, IntPtr.Zero, IntPtr.Zero, 0);
                }
                else
                {
                    Log.Debug("WebKitPolicyFix: GtkWebViewAdapter._decidePolicySignal not found; keeping adapter decide-policy");
                }
                _createId = _api.ConnectCreate(_view, "create", _createCb, IntPtr.Zero, IntPtr.Zero, 0);
                if (_decideId == 0 && _createId == 0 && _loadId == 0)
                {
                    ReleaseViewRef();
                    FreeAttachHandle();
                    _done.TrySetResult(null);
                    return;
                }
                // Keep AttachHandle allocated (pinning this Connection and its delegates) until DetachOnGlib runs.
                _done.TrySetResult(this);
            }
            catch (Exception ex)
            {
                Log.Debug("WebKitPolicyFix: install failed: {E}", ex.Message);
                DisconnectSignals();
                ReleaseViewRef();
                FreeAttachHandle();
                _done.TrySetResult(null);
            }
        }

        private int OnDecidePolicy(IntPtr view, IntPtr decision, int type, IntPtr _)
        {
            if (Volatile.Read(ref _disposed) != 0 || decision == IntPtr.Zero
                || (type != PolicyDecisionNavigationAction && type != PolicyDecisionNewWindowAction))
                return 0;
            try
            {
                var action = _api.DecisionGetAction(decision);
                var request = action != IntPtr.Zero ? _api.ActionGetRequest(action) : IntPtr.Zero;
                var uriPtr = request != IntPtr.Zero ? _api.RequestGetUri(request) : IntPtr.Zero;
                var rawUri = uriPtr != IntPtr.Zero ? Marshal.PtrToStringUTF8(uriPtr) : null;

                var outcome = EvaluatePolicyDecision(type, rawUri, _allowNavThunk, _handlePopupThunk);
                if (outcome == PolicyOutcome.Ignore)
                {
                    _api.PolicyDecisionIgnore(decision);
                    return 1;
                }
                return 0;
            }
            catch (Exception ex)
            {
                Log.Debug("WebKitPolicyFix: decide-policy failed: {E}", ex.Message);
                return 0;
            }
        }

        private IntPtr OnCreateWindow(IntPtr view, IntPtr action, IntPtr _)
        {
            if (Volatile.Read(ref _disposed) != 0 || action == IntPtr.Zero) return IntPtr.Zero;
            try
            {
                var request = _api.ActionGetRequest(action);
                var uriPtr = request != IntPtr.Zero ? _api.RequestGetUri(request) : IntPtr.Zero;
                var rawUri = uriPtr != IntPtr.Zero ? Marshal.PtrToStringUTF8(uriPtr) : null;
                if (ParseAbsoluteUri(rawUri) is { } popupUri)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (Volatile.Read(ref _disposed) == 0) _handleNewWindow(popupUri);
                    });
                }
            }
            catch (Exception ex)
            {
                Log.Debug("WebKitPolicyFix: create signal failed: {E}", ex.Message);
            }
            return IntPtr.Zero;
        }

        private void OnLoadChanged(IntPtr view, int loadEvent, IntPtr _)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            try
            {
                if (loadEvent is LoadEventStarted or LoadEventRedirected)
                {
                    var uriPtr = _api.ViewGetUri(view);
                    var uri = ParseAbsoluteUri(uriPtr != IntPtr.Zero ? Marshal.PtrToStringUTF8(uriPtr) : null);
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (Volatile.Read(ref _disposed) == 0) _onTopLevelLoadStarted(uri);
                    });
                }
                else if (loadEvent == LoadEventFinished)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (Volatile.Read(ref _disposed) == 0) _onTopLevelLoadFinished();
                    });
                }
            }
            catch (Exception ex)
            {
                Log.Debug("WebKitPolicyFix: load-changed failed: {E}", ex.Message);
            }
        }

        private void DisconnectSignals()
        {
            if (_decideId != 0) { _api.Disconnect(_view, _decideId); _decideId = 0; }
            if (_createId != 0) { _api.Disconnect(_view, _createId); _createId = 0; }
            if (_loadId != 0) { _api.Disconnect(_view, _loadId); _loadId = 0; }
        }

        internal void DetachOnGlib()
        {
            try { DisconnectSignals(); }
            catch (Exception ex) { Log.Debug("WebKitPolicyFix: disconnect failed: {E}", ex.Message); }
            finally
            {
                ReleaseViewRef();
                FreeAttachHandle();
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            var detachHandle = GCHandle.Alloc(this);
            try
            {
                if (_api.IdleAdd(DetachIdleCallback, GCHandle.ToIntPtr(detachHandle)) == 0)
                {
                    detachHandle.Free();
                }
            }
            catch
            {
                detachHandle.Free();
            }
        }
    }

    private sealed class Api
    {
        public required Fn1 DecisionGetAction, ActionGetRequest, RequestGetUri, ViewGetUri, ObjectRef;
        public required Fn1Void PolicyDecisionIgnore, ObjectUnref;
        public required ConnectDecideFn ConnectDecide;
        public required ConnectCreateFn ConnectCreate;
        public required ConnectLoadFn ConnectLoad;
        public required DisconnectFn Disconnect;
        public required IdleAddFn IdleAdd;

        private static Api? _cached;

        public static Api? Load()
        {
            if (_cached != null) return _cached;
            IntPtr webkit = IntPtr.Zero;
            foreach (var name in ScrolllerWebKitFilter.Libraries)
                if ((webkit = ScrolllerWebKitFilter.LoadedLibrary(name)) != IntPtr.Zero) break;
            var glib = ScrolllerWebKitFilter.LoadedLibrary("libglib-2.0.so.0");
            var gobject = ScrolllerWebKitFilter.LoadedLibrary("libgobject-2.0.so.0");
            if (webkit == IntPtr.Zero || glib == IntPtr.Zero || gobject == IntPtr.Zero) return null;

            static T F<T>(IntPtr lib, string sym) where T : Delegate =>
                Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(lib, sym));

            _cached = new Api
            {
                DecisionGetAction = F<Fn1>(webkit, "webkit_navigation_policy_decision_get_navigation_action"),
                ActionGetRequest = F<Fn1>(webkit, "webkit_navigation_action_get_request"),
                RequestGetUri = F<Fn1>(webkit, "webkit_uri_request_get_uri"),
                ViewGetUri = F<Fn1>(webkit, "webkit_web_view_get_uri"),
                PolicyDecisionIgnore = F<Fn1Void>(webkit, "webkit_policy_decision_ignore"),
                ObjectRef = F<Fn1>(gobject, "g_object_ref"),
                ObjectUnref = F<Fn1Void>(gobject, "g_object_unref"),
                ConnectDecide = F<ConnectDecideFn>(gobject, "g_signal_connect_data"),
                ConnectCreate = F<ConnectCreateFn>(gobject, "g_signal_connect_data"),
                ConnectLoad = F<ConnectLoadFn>(gobject, "g_signal_connect_data"),
                Disconnect = F<DisconnectFn>(gobject, "g_signal_handler_disconnect"),
                IdleAdd = F<IdleAddFn>(glib, "g_idle_add"),
            };
            return _cached;
        }
    }
}
