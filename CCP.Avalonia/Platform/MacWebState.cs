using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia.Platform;
using Avalonia.Threading;
using static ConditioningControlPanel.Avalonia.Platform.MacWebNative;

namespace ConditioningControlPanel.Avalonia.Platform;

// Change only the WKWebView itself. Hiding an ancestor or the native view
// elsewhere must not turn a "shown" notification into an unconditional reveal.
internal sealed class MacWebVisibility
{
    private IntPtr _hiddenByUs;

    // The sheet belongs to the host. A native adapter can be replaced while it is down.
    internal bool GameCut { get; set; }
    internal bool NeedsUpdate => GameCut || _hiddenByUs != IntPtr.Zero;
    internal void Detach() => _hiddenByUs = IntPtr.Zero;

    internal bool Apply(IAppleWKWebViewPlatformHandle handle, bool shown)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!OperatingSystem.IsMacOS()) return false;
        var view = handle.GetWKWebViewRetained();
        if (view == IntPtr.Zero) return false;
        try
        {
            return Apply(view, shown, () => Hidden(view, Sel("isHidden")) != 0,
                hidden => SetHidden(view, Sel("setHidden:"), hidden ? (byte)1 : (byte)0));
        }
        finally { Send(view, Sel("release")); }
    }

    internal bool Apply(IntPtr view, bool shown, Func<bool> hidden, Action<bool> setHidden)
    {
        if (view == IntPtr.Zero) return false;
        if (_hiddenByUs != view) _hiddenByUs = IntPtr.Zero;
        if (GameCut) shown = false;
        if (!shown && !hidden())
        {
            setHidden(true);
            if (hidden()) _hiddenByUs = view;
        }
        else if (shown && _hiddenByUs == view)
        {
            if (hidden()) setHidden(false);
            if (!hidden()) _hiddenByUs = IntPtr.Zero;
        }
        return hidden() == !shown;
    }
}

// WKWebView.fullscreenState is observable. Forward only completed native
// transitions to the existing host rules. Never request fullscreen here.
internal sealed class MacWebFullscreen : IDisposable
{
    private static readonly ConcurrentDictionary<IntPtr, MacWebFullscreen> Live = new();
    private static readonly Lazy<IntPtr> ObserverClass = new(CreateClass);
    private static readonly ObserverCallback Callback = Observe;
    private readonly Action _enter, _exit;
    private IntPtr _view, _observer, _key;
    private bool _observing, _fullscreen;
    private int _disposed;

    internal MacWebFullscreen(Action enter, Action exit) => (_enter, _exit) = (enter, exit);

    internal static MacWebFullscreen Attach(IAppleWKWebViewPlatformHandle handle, Action enter, Action exit)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        var watch = new MacWebFullscreen(enter, exit);
        try
        {
            watch._view = Require(handle.GetWKWebViewRetained());
            if (Responds(watch._view, Sel("respondsToSelector:"), Sel("fullscreenState")) == 0)
                throw new NotSupportedException();
            watch._observer = Require(Send(Send(ObserverClass.Value, Sel("alloc")), Sel("init")));
            var key = StringValue(GetClass("NSString"), Sel("stringWithUTF8String:"), "fullscreenState");
            watch._key = Require(Send(key, Sel("retain")));
            Live[watch._observer] = watch;
            AddObserver(watch._view, Sel("addObserver:forKeyPath:options:context:"),
                watch._observer, watch._key, 0, watch._observer);
            watch._observing = true;
            return watch;
        }
        catch
        {
            watch.Dispose();
            throw;
        }
    }

    private static IntPtr Require(IntPtr value) => value != IntPtr.Zero ? value : throw new InvalidOperationException();

    private static IntPtr CreateClass()
    {
        var cls = Require(Allocate(GetClass("NSObject"), "CCPWebFullscreenObserver", 0));
        if (AddMethod(cls, Sel("observeValueForKeyPath:ofObject:change:context:"),
            Marshal.GetFunctionPointerForDelegate(Callback), "v@:@@@^v") == 0)
        {
            Discard(cls);
            throw new InvalidOperationException();
        }
        Register(cls);
        return cls;
    }

    private static void Observe(IntPtr self, IntPtr cmd, IntPtr key, IntPtr view, IntPtr change, IntPtr context)
    {
        if (self != context || !Live.TryGetValue(self, out var watch) || view != watch._view) return;
        try
        {
            var state = State(view, Sel("fullscreenState"));
            Dispatcher.UIThread.Post(() => watch.Changed(state));
        }
        catch (InvalidOperationException) { } // Dispatcher shutdown.
    }

    internal void Changed(nint state)
    {
        // WKFullscreenState values 1 and 3 are transitions. A cancelled
        // transition can report the same settled state again.
        if (Volatile.Read(ref _disposed) != 0 || (state != 0 && state != 2) || _fullscreen == (state == 2)) return;
        _fullscreen = state == 2;
        if (_fullscreen) _enter(); else _exit();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0 || _view == IntPtr.Zero) return;
        if (Dispatcher.UIThread.CheckAccess()) Detach();
        else Dispatcher.UIThread.Post(Detach);
    }

    private void Detach()
    {
        if (_observing) RemoveObserver(_view, Sel("removeObserver:forKeyPath:context:"), _observer, _key, _observer);
        if (_observer != IntPtr.Zero) Live.TryRemove(_observer, out _);
        if (_key != IntPtr.Zero) Send(_key, Sel("release"));
        if (_observer != IntPtr.Zero) Send(_observer, Sel("release"));
        Send(_view, Sel("release"));
        _view = _observer = _key = IntPtr.Zero;
    }
}

internal static class MacWebNative
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void ObserverCallback(IntPtr self, IntPtr cmd, IntPtr key, IntPtr view, IntPtr change, IntPtr context);
    [DllImport(ObjC, EntryPoint = "objc_getClass")] internal static extern IntPtr GetClass(string name);
    [DllImport(ObjC, EntryPoint = "sel_registerName")] internal static extern IntPtr Sel(string name);
    [DllImport(ObjC, EntryPoint = "objc_allocateClassPair")] internal static extern IntPtr Allocate(IntPtr parent, string name, nuint bytes);
    [DllImport(ObjC, EntryPoint = "objc_registerClassPair")] internal static extern void Register(IntPtr cls);
    [DllImport(ObjC, EntryPoint = "objc_disposeClassPair")] internal static extern void Discard(IntPtr cls);
    [DllImport(ObjC, EntryPoint = "class_addMethod")] internal static extern byte AddMethod(IntPtr cls, IntPtr selector, IntPtr callback, string types);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] internal static extern IntPtr Send(IntPtr obj, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] internal static extern IntPtr StringValue(IntPtr obj, IntPtr selector, string value);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] internal static extern byte Responds(IntPtr obj, IntPtr selector, IntPtr method);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] internal static extern byte Hidden(IntPtr obj, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] internal static extern void SetHidden(IntPtr obj, IntPtr selector, byte hidden);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] internal static extern nint State(IntPtr obj, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] internal static extern void AddObserver(IntPtr obj, IntPtr selector, IntPtr observer, IntPtr key, nuint options, IntPtr context);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] internal static extern void RemoveObserver(IntPtr obj, IntPtr selector, IntPtr observer, IntPtr key, IntPtr context);
}
