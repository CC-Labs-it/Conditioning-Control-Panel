using System;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Platform;

// Read only the system preference. The shared motion policy still owns the
// user's level and the Gentle Visuals cap.
internal sealed class MacSystemMotion(Func<long> now, Func<bool> onMain, Func<Action, bool> post,
    Func<bool> hasWindow, Func<bool?> reduceMotion)
{
    internal static bool Probe() => Desktop.Preference?.AnimationsEnabled ?? true;

    private long _stamp = long.MinValue;
    private int _refreshing;
    private bool _confirmedDesktop;
    private bool _enabled = true; // Keep existing behavior in a renderer with no AppKit window.

    internal bool AnimationsEnabled
    {
        get
        {
            if (Due() && Interlocked.CompareExchange(ref _refreshing, 1, 0) == 0)
            {
                // A competing UI read can finish between checking the clock and taking the slot.
                if (!Due()) Volatile.Write(ref _refreshing, 0);
                else
                {
                    try
                    {
                        if (onMain()) Sample();
                        else if (!post(Sample)) Complete();
                    }
                    catch { Complete(); } // Dispatcher no longer available.
                }
            }
            return Volatile.Read(ref _enabled);
        }
    }

    private bool Due()
    {
        long stamp = Volatile.Read(ref _stamp);
        return stamp == long.MinValue || now() - stamp >= 1000;
    }

    private void Complete(bool wait = true)
    {
        if (wait) Volatile.Write(ref _stamp, now());
        Volatile.Write(ref _refreshing, 0);
    }

    private void Sample()
    {
        bool wait = true;
        try
        {
            // A headless dispatcher can run on a worker even when it reports UI access.
            if (!onMain()) return;
            if (!hasWindow())
            {
                // A pre-window layout pass must not delay the first actual system read.
                wait = _confirmedDesktop;
                return;
            }
            if (!_confirmedDesktop)
            {
                _confirmedDesktop = true;
                Volatile.Write(ref _enabled, false); // Await a positive answer before allowing full motion.
            }
            if (reduceMotion() is bool reduce) Volatile.Write(ref _enabled, !reduce);
        }
        catch { } // Keep the last reading across a transient AppKit failure.
        finally { Complete(wait); }
    }

    internal static bool MacHandle(nint handle, string? descriptor) =>
        handle != 0 && (string.Equals(descriptor, "NSWindow", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(descriptor, "NSView", StringComparison.OrdinalIgnoreCase));

    private static class Desktop
    {
        internal static readonly MacSystemMotion? Preference =
            OperatingSystem.IsMacOSVersionAtLeast(15) && RuntimeInformation.ProcessArchitecture == Architecture.Arm64 &&
            !SandboxNet.Active && Environment.GetEnvironmentVariable("CCP_USERDATA_DIR") is null &&
            Environment.GetEnvironmentVariable("CI") is null && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") is null
                ? new(() => Environment.TickCount64, OnMain, Post, HasWindow, Read)
                : null;

        private static bool OnMain() => pthread_main_np() != 0 && Dispatcher.UIThread.CheckAccess();

        private static bool Post(Action sample)
        {
            if (global::Avalonia.Application.Current == null) return false;
            Dispatcher.UIThread.Post(sample);
            return true;
        }

        private static bool HasWindow()
        {
            if (global::Avalonia.Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
                return false;
            static bool Native(Window window) => window.TryGetPlatformHandle() is { } handle &&
                MacHandle(handle.Handle, handle.HandleDescriptor);
            if (desktop.MainWindow is { } main && Native(main)) return true;
            foreach (var window in desktop.Windows)
                if (Native(window)) return true;
            return false;
        }

        private static bool? Read()
        {
            var type = objc_getClass("NSWorkspace");
            var responds = sel_registerName("respondsToSelector:");
            var shared = sel_registerName("sharedWorkspace");
            var reduce = sel_registerName("accessibilityDisplayShouldReduceMotion");
            if (type == 0 || responds == 0 || shared == 0 || reduce == 0 || Responds(type, responds, shared) == 0)
                return null;
            var workspace = Send(type, shared);
            if (workspace == 0 || Responds(workspace, responds, reduce) == 0) return null;
            return ReadFlag(workspace, reduce) switch { 0 => false, 1 => true, _ => null };
        }

        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        [DllImport("/usr/lib/libSystem.B.dylib")] private static extern int pthread_main_np();
        [DllImport(ObjC)] private static extern nint objc_getClass(string name);
        [DllImport(ObjC)] private static extern nint sel_registerName(string name);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Send(nint receiver, nint selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern byte Responds(nint receiver, nint selector, nint method);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern byte ReadFlag(nint receiver, nint selector);
    }
}
