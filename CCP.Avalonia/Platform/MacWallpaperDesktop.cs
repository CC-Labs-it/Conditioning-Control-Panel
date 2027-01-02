using System;
using System.Runtime.InteropServices;
using Avalonia.Threading;

namespace ConditioningControlPanel.Avalonia.Platform;

// All AppKit objects stay on the main thread. The adapter passes local file
// URLs to NSWorkspace directly, without scripting Finder or System Events.
internal sealed class MacWallpaperDesktop : IMacWallpaperDesktop
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private static readonly string Epoch = Guid.NewGuid().ToString("N");
    [DllImport("libCCPWallpaper.dylib")] private static extern ulong ccp_wallpaper_space_version();

    // A generation can certify that we stayed in one Space. It is never a
    // persistent Space identifier and a relaunch starts with a different epoch.
    public string? SpaceVersion
    {
        get
        {
            try
            {
                var value = ccp_wallpaper_space_version();
                return value == 0 ? null : Epoch + "-" + value;
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return null; }
        }
    }
    private const string Core = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string Graphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";

    private static class Keys
    {
        private static readonly nint AppKit = NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");
        internal static readonly nint Scale = Key("NSWorkspaceDesktopImageScalingKey");
        internal static readonly nint Clip = Key("NSWorkspaceDesktopImageAllowClippingKey");
        private static nint Key(string name) => Required(Marshal.ReadIntPtr(NativeLibrary.GetExport(AppKit, name)));
    }

    private static nint Required(nint value) => value != 0 ? value : throw new InvalidOperationException();
    private static nint Call(nint target, string selector) => Send(target, Sel(selector));
    private static nint Call(nint target, string selector, nint arg) => SendOne(target, Sel(selector), arg);
    private static nint Text(string value) =>
        Required(SendString(Class("NSString"), Sel("stringWithUTF8String:"), value));
    private static string String(nint value) =>
        Marshal.PtrToStringUTF8(Required(Call(value, "UTF8String"))) ?? throw new InvalidOperationException();

    private static nint Begin()
    {
        if (!MacWallpaperPlatform.Allowed || !Dispatcher.UIThread.CheckAccess())
            throw new InvalidOperationException();
        return Required(PushPool());
    }

    // Match by display UUID across reconnects and restarts, never array index.
    private static string Id(nint screen)
    {
        var number = Required(Call(Call(screen, "deviceDescription"), "objectForKey:", Text("NSScreenNumber")));
        var uuid = Required(CGDisplayCreateUUIDFromDisplayID((uint)Call(number, "unsignedIntValue")));
        try
        {
            var text = Required(CFUUIDCreateString(0, uuid));
            try { return String(text); }
            finally { CFRelease(text); }
        }
        finally { CFRelease(uuid); }
    }

    private static nint[] Screens()
    {
        var array = Required(Call(Class("NSScreen"), "screens"));
        int count = checked((int)Call(array, "count"));
        if (count is <= 0 or > 32) throw new InvalidOperationException();
        var result = new nint[count];
        for (int i = 0; i < count; i++) result[i] = Required(Call(array, "objectAtIndex:", i));
        return result;
    }

    public MacScreen[] Read()
    {
        var pool = Begin();
        try
        {
            var workspace = Required(Call(Class("NSWorkspace"), "sharedWorkspace"));
            var screens = Screens();
            var result = new MacScreen[screens.Length];
            for (int i = 0; i < screens.Length; i++)
            {
                var screen = screens[i];
                var url = Required(Call(workspace, "desktopImageURLForScreen:", screen));
                if (Call(url, "isFileURL") == 0) throw new InvalidOperationException();
                var options = Required(Call(workspace, "desktopImageOptionsForScreen:", screen));
                var scale = Call(options, "objectForKey:", Keys.Scale);
                var clip = Call(options, "objectForKey:", Keys.Clip);
                result[i] = new MacScreen(Id(screen), new MacPicture(String(Call(url, "path")),
                    scale == 0 ? null : (int)Call(scale, "integerValue"),
                    clip == 0 ? null : Call(clip, "boolValue") != 0));
            }
            return result;
        }
        finally { PopPool(pool); }
    }

    public bool Set(string display, MacPicture picture)
    {
        var pool = Begin();
        try
        {
            var workspace = Required(Call(Class("NSWorkspace"), "sharedWorkspace"));
            foreach (var screen in Screens())
            {
                if (Id(screen) != display) continue;
                var url = Required(Call(Class("NSURL"), "fileURLWithPath:", Text(picture.Path)));
                var current = Required(Call(workspace, "desktopImageOptionsForScreen:", screen));
                // Keep the fill color and every option outside the two we control.
                var options = Required(Call(current, "mutableCopy"));
                try
                {
                    SetOption(options, Keys.Scale, picture.Scale);
                    SetOption(options, Keys.Clip, picture.Clip == null ? null : picture.Clip.Value ? 1 : 0);
                    return SetImage(workspace, Sel("setDesktopImageURL:forScreen:options:error:"),
                        url, screen, options, out _);
                }
                finally { Release(options, Sel("release")); }
            }
            return false;
        }
        finally { PopPool(pool); }
    }

    private static void SetOption(nint options, nint key, int? number)
    {
        if (number == null) Remove(options, Sel("removeObjectForKey:"), key);
        else SetValue(options, Sel("setObject:forKey:"),
            Required(Call(Class("NSNumber"), "numberWithInteger:", number.Value)), key);
    }

    [DllImport(ObjC, EntryPoint = "objc_autoreleasePoolPush")] private static extern nint PushPool();
    [DllImport(ObjC, EntryPoint = "objc_autoreleasePoolPop")] private static extern void PopPool(nint pool);
    [DllImport(ObjC, EntryPoint = "objc_getClass")] private static extern nint Class(string name);
    [DllImport(ObjC, EntryPoint = "sel_registerName")] private static extern nint Sel(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Send(nint obj, nint sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint SendOne(nint obj, nint sel, nint arg);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint SendString(nint obj, nint sel, string arg);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void Release(nint obj, nint sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void Remove(nint obj, nint sel, nint key);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SetValue(nint obj, nint sel, nint value, nint key);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SetImage(nint obj, nint sel, nint url, nint screen, nint options, out nint error);
    [DllImport(Graphics)] private static extern nint CGDisplayCreateUUIDFromDisplayID(uint display);
    [DllImport(Core)] private static extern nint CFUUIDCreateString(nint allocator, nint uuid);
    [DllImport(Core)] private static extern void CFRelease(nint value);
}
