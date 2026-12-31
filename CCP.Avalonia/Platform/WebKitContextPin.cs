using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia.Platform;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

// WebKitGTK drops its default WebKitWebContext from a static destructor inside exit(), on the process main thread.
// Avalonia runs WebKit on its GLib thread, so when every view is already gone that last unref frees the process pool on
// the wrong thread and aborts (WTF AtomStringImpl::remove "atom in the string table of an other thread", or
// RunLoop::TimerBase): SIGABRT and a core dump after every clean exit. One extra reference per context keeps it alive
// through exit; Avalonia never releases the contexts it creates itself, so only the default one changes lifetime.
//
// At the same time, switch each context to WEBKIT_CACHE_MODEL_DOCUMENT_BROWSER (1) on the GLib main loop so WebKitGTK
// keeps a bounded MemoryCache for stills/icons instead of DOCUMENT_VIEWER (0), which sets MemoryCache::disabled = 1
// and causes every Wall tile swap to re-decode from scratch (accelerating BitmapImageSource duplicate decodes).
//
// Pre-spawn, configure WebKitMemoryPressureSettings (kill_threshold = 0.0 so Breakout ~2.7 GB / DtRH ~1.4 GB are
// never killed, leaving WebProcessMemoryGuard's 6 GB hard kill in charge) before the first NativeWebView creates
// WebKitWebsiteDataManager / NetworkProcess. Note: webkit_website_data_manager_set_memory_pressure_settings only
// configures NetworkProcess (WebProcessPool::s_networkProcessMemoryPressureHandlerConfiguration); WebKitWebProcess
// itself ignores it and UI-process WTF::MemoryPressureHandler (the animated-GIF leak is handled in the web frontend).
internal static class WebKitContextPin
{
    internal const int DocumentBrowserCacheModel = 1;
    internal const uint DefaultMemoryLimitMb = 3072;
    internal const double ConservativeThreshold = 0.40;
    internal const double StrictThreshold = 0.70;
    internal const double KillThreshold = 0.0;
    internal const double PollIntervalSeconds = 5.0;

    internal sealed record MemoryPressureApi(
        Func<IntPtr> New,
        Action<IntPtr, uint> SetMemoryLimit,
        Action<IntPtr, double> SetConservativeThreshold,
        Action<IntPtr, double> SetStrictThreshold,
        Action<IntPtr, double> SetKillThreshold,
        Action<IntPtr, double> SetPollInterval,
        Action<IntPtr> ApplyToDataManager,
        Action<IntPtr> Free);

    private static readonly HashSet<IntPtr> Pinned = new();
    private static readonly object CacheLock = new();
    private static readonly object ConfigLock = new();
    private static bool _configured;
    private static SetCacheModelFn? _setCacheModel;
    private static readonly IdleFunc ApplyCacheModelCb = ApplyCacheModelOnGlib;

    /// <summary>
    /// Configures WebKitGTK's pre-spawn memory pressure settings before the first NativeWebView constructs the default
    /// WebKitWebsiteDataManager and spawns child processes. Uses NativeLibrary.TryLoad as fallback if WebKitGTK is not
    /// loaded yet (ScrolllerWebKitFilter.LoadedLibrary uses RTLD_NOLOAD). Safe and no-op off Linux or on older builds.
    /// </summary>
    internal static void EnsureConfigured(bool wpe = false)
    {
        if (!OperatingSystem.IsLinux()) return;
        lock (ConfigLock)
        {
            if (_configured) return;
            IntPtr webkit = IntPtr.Zero;
            bool loadedHere = false;
            try
            {
                var names = wpe ? new[] { "libWPEWebKit-2.0.so.1" } : ScrolllerWebKitFilter.Libraries;
                foreach (var name in names)
                    if ((webkit = ScrolllerWebKitFilter.LoadedLibrary(name)) != IntPtr.Zero) break;
                if (webkit == IntPtr.Zero)
                {
                    foreach (var name in names)
                    {
                        if (NativeLibrary.TryLoad(name, out webkit))
                        {
                            loadedHere = true;
                            break;
                        }
                    }
                }
                if (webkit == IntPtr.Zero) return;

                if (!TryBindMemoryPressureApi(webkit, out var api))
                {
                    // Older WebKitGTK (< 2.34) or build without memory pressure exports: do not retry every view.
                    _configured = true;
                    return;
                }

                var limitMb = ChooseMemoryLimitMb(ReadTotalRamMb());
                if (ConfigureMemoryPressure(api, limitMb))
                {
                    _configured = true;
                    Log.Debug("WebKitMemoryPressureSettings configured pre-spawn (limit={LimitMb}MB, conservative={Conservative:0.00}, strict={Strict:0.00}, kill={Kill:0.00}, poll={Poll:0.0}s)",
                        limitMb, ConservativeThreshold, StrictThreshold, KillThreshold, PollIntervalSeconds);
                }
            }
            catch (Exception ex) { Log.Debug("WebKit memory pressure setup skipped: {E}", ex.Message); }
            finally
            {
                // Only drop RTLD_NOLOAD ref if already loaded; keep TryLoad handle pinned so static WebKit settings survive until NativeWebView binds.
                if (webkit != IntPtr.Zero && !loadedHere) NativeLibrary.Free(webkit);
            }
        }
    }

    internal static uint ChooseMemoryLimitMb(ulong? totalRamMb) =>
        totalRamMb is { } ram && ram > 0
            ? (uint)Math.Clamp(ram / 2, 1024UL, (ulong)DefaultMemoryLimitMb)
            : DefaultMemoryLimitMb;

    internal static bool ConfigureMemoryPressure(MemoryPressureApi api, uint memoryLimitMb)
    {
        var settings = api.New();
        if (settings == IntPtr.Zero) return false;
        try
        {
            api.SetMemoryLimit(settings, memoryLimitMb);
            api.SetConservativeThreshold(settings, ConservativeThreshold);
            api.SetStrictThreshold(settings, StrictThreshold);
            api.SetKillThreshold(settings, KillThreshold);
            api.SetPollInterval(settings, PollIntervalSeconds);
            api.ApplyToDataManager(settings);
            return true;
        }
        finally
        {
            api.Free(settings);
        }
    }

    private static bool TryBindMemoryPressureApi(IntPtr webkit, out MemoryPressureApi api)
    {
        api = null!;
        if (!NativeLibrary.TryGetExport(webkit, "webkit_memory_pressure_settings_new", out var newPtr)
            || !NativeLibrary.TryGetExport(webkit, "webkit_memory_pressure_settings_set_memory_limit", out var limitPtr)
            || !NativeLibrary.TryGetExport(webkit, "webkit_memory_pressure_settings_set_conservative_threshold", out var consPtr)
            || !NativeLibrary.TryGetExport(webkit, "webkit_memory_pressure_settings_set_strict_threshold", out var strictPtr)
            || !NativeLibrary.TryGetExport(webkit, "webkit_memory_pressure_settings_set_kill_threshold", out var killPtr)
            || !NativeLibrary.TryGetExport(webkit, "webkit_memory_pressure_settings_set_poll_interval", out var pollPtr)
            || !NativeLibrary.TryGetExport(webkit, "webkit_memory_pressure_settings_free", out var freePtr)
            || !NativeLibrary.TryGetExport(webkit, "webkit_website_data_manager_set_memory_pressure_settings", out var setMgrPtr))
        {
            return false;
        }

        var fnNew = Marshal.GetDelegateForFunctionPointer<SettingsNewFn>(newPtr);
        var fnLimit = Marshal.GetDelegateForFunctionPointer<SettingsSetLimitFn>(limitPtr);
        var fnCons = Marshal.GetDelegateForFunctionPointer<SettingsSetDoubleFn>(consPtr);
        var fnStrict = Marshal.GetDelegateForFunctionPointer<SettingsSetDoubleFn>(strictPtr);
        var fnKill = Marshal.GetDelegateForFunctionPointer<SettingsSetDoubleFn>(killPtr);
        var fnPoll = Marshal.GetDelegateForFunctionPointer<SettingsSetDoubleFn>(pollPtr);
        var fnFree = Marshal.GetDelegateForFunctionPointer<SettingsFreeFn>(freePtr);
        var fnSetMgr = Marshal.GetDelegateForFunctionPointer<SetDataManagerMemoryPressureFn>(setMgrPtr);

        api = new MemoryPressureApi(
            () => fnNew(),
            (s, mb) => fnLimit(s, mb),
            (s, v) => fnCons(s, v),
            (s, v) => fnStrict(s, v),
            (s, v) => fnKill(s, v),
            (s, v) => fnPoll(s, v),
            s => fnSetMgr(s),
            s => fnFree(s));
        return true;
    }

    internal static ulong? ParseMemTotalMb(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            if (!line.StartsWith("MemTotal:", StringComparison.Ordinal)) continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && ulong.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var kb))
                return kb / 1024;
        }
        return null;
    }

    private static ulong? ReadTotalRamMb()
    {
        try { return ParseMemTotalMb(File.ReadLines("/proc/meminfo")); }
        catch { return null; }
    }

    internal static void Pin(IPlatformHandle? handle)
    {
        if (!OperatingSystem.IsLinux()) return;
        var (view, wpe) = WebViewZoom.LinuxView(handle);
        if (view == IntPtr.Zero) return;
        EnsureConfigured(wpe);
        IntPtr webkit = IntPtr.Zero;
        try
        {
            foreach (var name in wpe ? new[] { "libWPEWebKit-2.0.so.1" } : ScrolllerWebKitFilter.Libraries)
                if ((webkit = ScrolllerWebKitFilter.LoadedLibrary(name)) != IntPtr.Zero) break;
            if (webkit == IntPtr.Zero) return;
            if (!NativeLibrary.TryGetExport(webkit, "webkit_web_view_get_context", out var getContextPtr)) return;
            var getContext = Marshal.GetDelegateForFunctionPointer<Fn1>(getContextPtr);
            var context = getContext(view);
            if (!PinContext(context, g_object_ref)) return;
            if (NativeLibrary.TryGetExport(webkit, "webkit_web_context_set_cache_model", out var setModelPtr))
            {
                lock (CacheLock) _setCacheModel ??= Marshal.GetDelegateForFunctionPointer<SetCacheModelFn>(setModelPtr);
                g_idle_add(ApplyCacheModelCb, context);
            }
        }
        catch (Exception ex) { Log.Debug("WebKit context pin unavailable: {E}", ex.Message); }
        finally { if (webkit != IntPtr.Zero) NativeLibrary.Free(webkit); }
    }

    private static int ApplyCacheModelOnGlib(IntPtr context)
    {
        try
        {
            SetCacheModelFn? fn;
            lock (CacheLock) fn = _setCacheModel;
            fn?.Invoke(context, DocumentBrowserCacheModel);
        }
        catch (Exception ex) { Log.Debug("WebKit cache model setup skipped: {E}", ex.Message); }
        return 0;   // G_SOURCE_REMOVE: run once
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
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SetCacheModelFn(IntPtr context, int cacheModel);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int IdleFunc(IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr SettingsNewFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SettingsSetLimitFn(IntPtr settings, uint memoryLimitMb);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SettingsSetDoubleFn(IntPtr settings, double value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SettingsFreeFn(IntPtr settings);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SetDataManagerMemoryPressureFn(IntPtr settings);
    [DllImport("libgobject-2.0.so.0")] private static extern IntPtr g_object_ref(IntPtr obj);
    [DllImport("libglib-2.0.so.0")] private static extern uint g_idle_add(IdleFunc fn, IntPtr data);
}
