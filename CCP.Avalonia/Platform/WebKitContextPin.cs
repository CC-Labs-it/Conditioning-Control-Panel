using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Avalonia.Platform;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

// WebKitGTK drops its default WebKitWebContext from a static destructor inside exit(), on the process main thread.
// Avalonia runs WebKit on its GLib thread, so when every view is already gone that last unref frees the process pool on
// the wrong thread and aborts (WTF AtomStringImpl::remove "atom in the string table of an other thread", or
// RunLoop::TimerBase): SIGABRT and a core dump after every clean exit. One extra reference per context keeps it alive
// through exit; Avalonia never releases the contexts it creates itself, so only the default one changes lifetime.
internal static class WebKitContextPin
{
    private static readonly HashSet<IntPtr> Pinned = new();

    internal static void Pin(IPlatformHandle? handle)
    {
        if (!OperatingSystem.IsLinux()) return;
        var (view, wpe) = WebViewZoom.LinuxView(handle);
        if (view == IntPtr.Zero) return;
        IntPtr webkit = IntPtr.Zero;
        try
        {
            foreach (var name in wpe ? new[] { "libWPEWebKit-2.0.so.1" } : ScrolllerWebKitFilter.Libraries)
                if ((webkit = ScrolllerWebKitFilter.LoadedLibrary(name)) != IntPtr.Zero) break;
            if (webkit == IntPtr.Zero) return;
            var getContext = Marshal.GetDelegateForFunctionPointer<Fn1>(NativeLibrary.GetExport(webkit, "webkit_web_view_get_context"));
            PinContext(getContext(view), g_object_ref);
        }
        catch (Exception ex) { Log.Debug("WebKit context pin unavailable: {E}", ex.Message); }
        finally { if (webkit != IntPtr.Zero) NativeLibrary.Free(webkit); }
    }

    /// <summary>Takes one reference on a context not pinned before; true when it took one (WebKitContextPinTests).</summary>
    internal static bool PinContext(IntPtr context, Func<IntPtr, IntPtr> objectRef)
    {
        if (context == IntPtr.Zero) return false;
        lock (Pinned)
        {
            if (!Pinned.Add(context)) return false;
            objectRef(context);
            return true;
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Fn1(IntPtr view);
    [DllImport("libgobject-2.0.so.0")] private static extern IntPtr g_object_ref(IntPtr obj);
}
