using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Awareness;
using ConditioningControlPanel.Services.UI;

namespace ConditioningControlPanel.Avalonia.Platform;

// NSWorkspace supplies application names for DND. Window metadata is a separate,
// permission-gated operation for the existing awareness observer. No image is captured.
internal static class MacWindows
{
    private static bool Available => OperatingSystem.IsMacOSVersionAtLeast(15) &&
        RuntimeInformation.ProcessArchitecture == Architecture.Arm64 && !SandboxNet.Active &&
        Environment.GetEnvironmentVariable("CCP_USERDATA_DIR") is null &&
        Environment.GetEnvironmentVariable("GITHUB_ACTIONS") is null &&
        Environment.GetEnvironmentVariable("CI") is null;

    internal readonly record struct App(int Pid, string Name, bool Regular);
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Bounds(double X, double Y, double Width, double Height);

    internal static List<string> Names(IEnumerable<App> apps, int ownPid)
    {
        var result = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in apps)
        {
            if (app.Pid <= 0 || !app.Regular || app.Pid == ownPid || string.IsNullOrWhiteSpace(app.Name)) continue;
            var name = DndProcessList.Normalize(app.Name);
            if (name.Length != 0) result.Add(name);
        }
        return new List<string>(result);
    }

    internal static bool Covers(Bounds window, Bounds display) =>
        display.Width > 0 && display.Height > 0 &&
        window.X <= display.X && window.Y <= display.Y &&
        window.X + window.Width >= display.X + display.Width &&
        window.Y + window.Height >= display.Y + display.Height;

    internal static ForegroundSample? Match(App app, int owner, int number, int layer,
        string title, Bounds window, IReadOnlyList<Bounds> screens)
    {
        if (app.Pid <= 0 || owner != app.Pid || number <= 0 || layer != 0 ||
            window.Width < 1 || window.Height < 1 || string.IsNullOrWhiteSpace(app.Name)) return null;
        bool full = false;
        if (app.Regular && app.Name is not ("Dock" or "WindowServer" or "SystemUIServer"))
            foreach (var screen in screens)
                if (Covers(window, screen)) { full = true; break; }
        return X11ActiveWindow.CreateSample((nint)number, title, app.Name, !app.Regular, full);
    }

    internal static List<string> Running()
    {
        if (!Available) return new();
        try { return Native.Running(); }
        catch { return new(); }
    }

    internal static string ForegroundProcess()
    {
        if (!Available) return "";
        try { return DndProcessList.Normalize(Native.Front().Name); }
        catch { return ""; }
    }

    internal static uint ForegroundPid()
    {
        if (!Available || X11ActiveWindow.Disabled) return 0;
        try { return (uint)Math.Max(0, Native.Front().Pid); }
        catch { return 0; }
    }

    internal static string Title(bool requested, Func<string> read) => requested ? read() : "";

    internal static bool StillCurrent(int original, int current, bool granted) =>
        granted && original > 0 && current == original;

    internal static ForegroundSample? Read(bool withTitle = true)
    {
        if (!Available || X11ActiveWindow.Disabled) return null;
        try { return Native.Sample(withTitle); }
        catch { return null; }
    }

    internal static ForegroundSample? Fullscreen() =>
        Read(withTitle: false) is { IsFullscreen: true } sample ? sample : null;

    internal static (string Title, string Process) Foreground()
    {
        var sample = Read();
        return sample is null ? ("", "") : (sample.Title, sample.ProcessName);
    }

    private static class Native
    {
        private const string Obj = "/usr/lib/libobjc.A.dylib";
        private const string CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
        private static readonly nint Graphics = NativeLibrary.Load(CG);
        static Native() { }

        [DllImport(Obj)] private static extern nint objc_autoreleasePoolPush();
        [DllImport(Obj)] private static extern void objc_autoreleasePoolPop(nint pool);
        [DllImport(Obj)] private static extern nint objc_getClass(string name);
        [DllImport(Obj)] private static extern nint sel_registerName(string name);
        [DllImport(Obj, EntryPoint = "objc_msgSend")] private static extern nint Get(nint obj, nint selector);
        [DllImport(Obj, EntryPoint = "objc_msgSend")] private static extern int Pid(nint obj, nint selector);
        [DllImport(Obj, EntryPoint = "objc_msgSend")] private static extern nint At(nint obj, nint selector, nint argument);
        [DllImport(CG)] private static extern byte CGPreflightScreenCaptureAccess();
        [DllImport(CG)] private static extern nint CGWindowListCopyWindowInfo(uint options, uint relativeTo);
        [DllImport(CG)] private static extern int CGGetActiveDisplayList(uint max, [Out] uint[] ids, out uint count);
        [DllImport(CG)] private static extern Bounds CGDisplayBounds(uint display);
        [DllImport(CG)] private static extern byte CGRectMakeWithDictionaryRepresentation(nint dict, out Bounds value);
        [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        private static extern void CFRelease(nint value);

        private static nint Send(nint obj, string name) => Get(obj, sel_registerName(name));
        private static nint Workspace => Send(objc_getClass("NSWorkspace"), "sharedWorkspace");
        private static string Text(nint value) => Marshal.PtrToStringUTF8(Send(value, "UTF8String")) ?? "";
        private static App Describe(nint app) => new(Pid(app, sel_registerName("processIdentifier")),
            Text(Send(Send(app, "executableURL"), "lastPathComponent")), Send(app, "activationPolicy") == 0);

        internal static App Front()
        {
            nint pool = objc_autoreleasePoolPush();
            try { return Describe(Send(Workspace, "frontmostApplication")); }
            finally { objc_autoreleasePoolPop(pool); }
        }

        private static IEnumerable<nint> Objects(nint array)
        {
            nint count = Send(array, "count");
            for (int i = 0; i < count && i < 8192; i++)
                yield return At(array, sel_registerName("objectAtIndex:"), i);
        }

        internal static List<string> Running()
        {
            nint pool = objc_autoreleasePoolPush();
            try
            {
                var apps = new List<App>();
                foreach (var app in Objects(Send(Workspace, "runningApplications"))) apps.Add(Describe(app));
                return Names(apps, Environment.ProcessId);
            }
            finally { objc_autoreleasePoolPop(pool); }
        }

        private static nint Entry(nint dict, string key) =>
            At(dict, sel_registerName("objectForKey:"), Marshal.ReadIntPtr(NativeLibrary.GetExport(Graphics, key)));

        private static int Number(nint dict, string key) => Pid(Entry(dict, key), sel_registerName("intValue"));

        internal static ForegroundSample? Sample(bool withTitle)
        {
            if (CGPreflightScreenCaptureAccess() == 0) return null;
            App app = Front();
            if (app.Pid <= 0 || app.Pid == Environment.ProcessId) return null;
            nint pool = objc_autoreleasePoolPush(), list = 0;
            try
            {
                var screens = new List<Bounds>();
                var displays = new uint[32];
                if (CGGetActiveDisplayList((uint)displays.Length, displays, out var count) == 0)
                    for (int i = 0; i < count && i < displays.Length; i++) screens.Add(CGDisplayBounds(displays[i]));
                list = CGWindowListCopyWindowInfo(1 | 16, 0); // On-screen only, excluding desktop elements
                if (list == 0) return null;
                foreach (var item in Objects(list))
                {
                    if (Number(item, "kCGWindowOwnerPID") != app.Pid || Number(item, "kCGWindowLayer") != 0)
                        continue;
                    nint rect = Entry(item, "kCGWindowBounds");
                    if (rect == 0 || CGRectMakeWithDictionaryRepresentation(rect, out var bounds) == 0) continue;
                    var sample = Match(app, app.Pid, Number(item, "kCGWindowNumber"), 0,
                        Title(withTitle, () => Text(Entry(item, "kCGWindowName"))), bounds, screens);
                    if (sample != null)
                        return StillCurrent(app.Pid, Front().Pid, CGPreflightScreenCaptureAccess() != 0)
                            ? sample : null;
                }
                return null;
            }
            finally
            {
                if (list != 0) CFRelease(list);
                objc_autoreleasePoolPop(pool);
            }
        }
    }
}
