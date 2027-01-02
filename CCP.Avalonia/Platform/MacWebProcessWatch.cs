using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia.Platform;
using Avalonia.Threading;

namespace ConditioningControlPanel.Avalonia.Platform;

// WKWebView reports process death to its navigation delegate. Forward the original
// delegate's selectors unchanged and observe termination and navigation failures separately.
// Do not replace any methods on Avalonia's classes or install a process-wide hook.
internal sealed class MacWebProcessWatch : IDisposable
{
    private static readonly ConcurrentDictionary<IntPtr, MacWebProcessWatch> Watches = new();
    private static readonly Lazy<IntPtr> ProxyClass = new(CreateProxyClass);
    private readonly Action _failed;
    private IntPtr _view, _previous, _proxy;
    private int _disposed;
    internal Action<string>? NavigationFailed { get; set; }

    private MacWebProcessWatch(Action failed) => _failed = failed;

    internal static MacWebProcessWatch Attach(IAppleWKWebViewPlatformHandle handle, Action failed)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        var watch = new MacWebProcessWatch(failed);
        try
        {
            watch._view = Required(handle.GetWKWebViewRetained());
            var original = Required(Send(watch._view, Selector("navigationDelegate")));
            watch._previous = Required(Send(original, Selector("retain")));
            watch._proxy = Required(Send(Send(ProxyClass.Value, Selector("alloc")), Selector("init")));
            Watches[watch._proxy] = watch;
            SendObject(watch._view, Selector("setNavigationDelegate:"), watch._proxy);
            if (!watch.Attached) throw new InvalidOperationException();
            return watch;
        }
        catch
        {
            watch.Dispose();
            throw;
        }
    }

    internal bool Attached => _proxy != IntPtr.Zero && Send(_view, Selector("navigationDelegate")) == _proxy;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (Dispatcher.UIThread.CheckAccess()) Detach();
        else Dispatcher.UIThread.Post(Detach);
    }

    private void Detach()
    {
        // Avalonia may have removed or replaced its delegate during adapter teardown.
        if (Attached) SendObject(_view, Selector("setNavigationDelegate:"), _previous);
        if (_proxy != IntPtr.Zero) Watches.TryRemove(_proxy, out _);
        Release(ref _proxy);
        Release(ref _previous);
        Release(ref _view);
    }

    private static void Release(ref IntPtr obj)
    {
        if (obj != IntPtr.Zero) Send(obj, Selector("release"));
        obj = IntPtr.Zero;
    }

    private static IntPtr Required(IntPtr obj) => obj != IntPtr.Zero ? obj : throw new InvalidOperationException();

    // Root native callbacks for the life of the Objective-C class. The runtime forwards
    // unimplemented selectors with their original signatures and completion blocks.
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte Responds(IntPtr self, IntPtr cmd, IntPtr selector);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Forward(IntPtr self, IntPtr cmd, IntPtr selector);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Terminated(IntPtr self, IntPtr cmd, IntPtr view);
    private static readonly Responds CanRespond = Respond;
    private static readonly Forward Target = ForwardTo;
    private static readonly Terminated Termination = OnTerminated;
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Failed(IntPtr self, IntPtr cmd, IntPtr view, IntPtr navigation, IntPtr error);
    private static readonly Failed NavigationFailure = OnNavigationFailure;

    private static byte Respond(IntPtr self, IntPtr cmd, IntPtr selector)
    {
        if (ClassResponds(ProxyClass.Value, selector) != 0) return 1;
        return Watches.TryGetValue(self, out var watch) ? SendBool(watch._previous, cmd, selector) : (byte)0;
    }

    private static IntPtr ForwardTo(IntPtr self, IntPtr cmd, IntPtr selector) =>
        Watches.TryGetValue(self, out var watch) ? watch._previous : IntPtr.Zero;

    private static void OnTerminated(IntPtr self, IntPtr cmd, IntPtr view)
    {
        if (!Watches.TryGetValue(self, out var watch) || view != watch._view) return;
        if (SendBool(watch._previous, Selector("respondsToSelector:"), cmd) != 0)
            SendObject(watch._previous, cmd, view);
        try
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (Volatile.Read(ref watch._disposed) == 0 && watch.Attached) watch._failed();
            });
        }
        catch (InvalidOperationException) { } // The dispatcher may already be shutting down.
    }

    // Reuse the status names already displayed for WebView2 navigation errors.
    // Unknown domains, replaced loads and cancellations keep the original fallback.
    internal static string? KnownFailure(string? domain, long code) => domain != "NSURLErrorDomain" ? null : code switch
    {
        -1001 => "Timeout",
        -1003 or -1006 => "HostNameNotResolved",
        -1004 => "CannotConnect",
        -1005 => "ConnectionAborted",
        -1009 => "Disconnected",
        _ => null
    };

    private static void OnNavigationFailure(IntPtr self, IntPtr cmd, IntPtr view, IntPtr navigation, IntPtr error)
    {
        if (!Watches.TryGetValue(self, out var watch) || view != watch._view) return;
        // A subscriber may dispose the host during notification. Keep Avalonia's
        // delegate alive until it has received the original callback and arguments.
        var previous = Send(watch._previous, Selector("retain"));
        try
        {
            try
            {
                if (Volatile.Read(ref watch._disposed) == 0 && watch.Attached && error != IntPtr.Zero
                    && watch.NavigationFailed is { } notify)
                {
                    var domain = Send(Send(error, Selector("domain")), Selector("UTF8String"));
                    var name = KnownFailure(Marshal.PtrToStringUTF8(domain), Send(error, Selector("code")).ToInt64());
                    if (name != null) notify(name);
                }
            }
            catch (Exception) { } // An observer cannot interrupt native completion.
            if (SendBool(previous, Selector("respondsToSelector:"), cmd) != 0)
                SendFailure(previous, cmd, view, navigation, error);
        }
        finally { Send(previous, Selector("release")); }
    }

    private static IntPtr CreateProxyClass()
    {
        var cls = Required(Allocate(Required(GetClass("NSObject")), "CCPMacWebNavigationObserver", 0));
        try
        {
            void Add(string name, Delegate callback, string types)
            {
                if (AddMethod(cls, Selector(name), Marshal.GetFunctionPointerForDelegate(callback), types) == 0)
                    throw new InvalidOperationException();
            }
            Add("respondsToSelector:", CanRespond, "B@::");
            Add("forwardingTargetForSelector:", Target, "@@::");
            Add("webViewWebContentProcessDidTerminate:", Termination, "v@:@");
            Add("webView:didFailProvisionalNavigation:withError:", NavigationFailure, "v@:@@@");
            Add("webView:didFailNavigation:withError:", NavigationFailure, "v@:@@@");
            Register(cls);
            return cls;
        }
        catch
        {
            Discard(cls);
            throw;
        }
    }

    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendFailure(IntPtr obj, IntPtr selector, IntPtr view, IntPtr navigation, IntPtr error);
    [DllImport(ObjC, EntryPoint = "objc_getClass")] private static extern IntPtr GetClass(string name);
    [DllImport(ObjC, EntryPoint = "sel_registerName")] private static extern IntPtr Selector(string name);
    [DllImport(ObjC, EntryPoint = "objc_allocateClassPair")] private static extern IntPtr Allocate(IntPtr parent, string name, nuint bytes);
    [DllImport(ObjC, EntryPoint = "objc_registerClassPair")] private static extern void Register(IntPtr cls);
    [DllImport(ObjC, EntryPoint = "objc_disposeClassPair")] private static extern void Discard(IntPtr cls);
    [DllImport(ObjC, EntryPoint = "class_addMethod")] private static extern byte AddMethod(IntPtr cls, IntPtr selector, IntPtr method, string types);
    [DllImport(ObjC, EntryPoint = "class_respondsToSelector")] private static extern byte ClassResponds(IntPtr cls, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr obj, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SendObject(IntPtr obj, IntPtr selector, IntPtr value);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern byte SendBool(IntPtr obj, IntPtr selector, IntPtr value);
}
