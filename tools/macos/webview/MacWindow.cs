using System.Runtime.InteropServices;
using Avalonia.Platform;

internal static class MacWindow
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport("/System/Library/Frameworks/Foundation.framework/Foundation")]
    private static extern nint NSHomeDirectory();
    [DllImport("/usr/lib/libSystem.B.dylib")] internal static extern int pthread_main_np();
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint StringFrom(nint obj, nint sel, string value);
    [DllImport(ObjC)] private static extern nint objc_getClass(string name);
    [DllImport(ObjC)] private static extern nint sel_registerName(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Send(nint obj, nint sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern Rect Bounds(nint obj, nint sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Bitmap(nint obj, nint sel, Rect rect);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void Cache(nint obj, nint sel, Rect rect, nint image);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Encode(nint obj, nint sel, nint format, nint options);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public double X, Y, Width, Height; }

    private static nint Get(nint obj, string name) => Send(obj, sel_registerName(name));
    private static string? Text(nint value) => Marshal.PtrToStringUTF8(Get(value, "UTF8String"));

    public static bool TemporaryHome()
    {
        // Foundation may spell the runner temp root /var or /private/var. Python resolves it.
        var home = NSHomeDirectory();
        var expected = Path.Combine(Environment.CurrentDirectory, "home");
        var path = StringFrom(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), expected);
        var resolved = Text(Get(home, "stringByResolvingSymlinksInPath"));
        return resolved != null && resolved == Text(Get(path, "stringByResolvingSymlinksInPath"))
            && Directory.Exists(expected) && Environment.GetEnvironmentVariable("HOME") == expected;
    }

    public static bool OwnBundle(string id) =>
        id.StartsWith("org.ccp.s5.x", StringComparison.Ordinal)
        && Text(Get(Get(objc_getClass("NSBundle"), "mainBundle"), "bundleIdentifier")) == id;

    // Only the NSWindow containing this WKWebView. No desktop enumeration or screen recording API.
    public static bool Capture(IAppleWKWebViewPlatformHandle apple)
    {
        var web = apple.GetWKWebViewRetained();
        if (web == 0) return false;
        try
        {
            var view = Get(Get(web, "window"), "contentView");
            if (view == 0) return false;
            var bounds = Bounds(view, sel_registerName("bounds"));
            var image = Bitmap(view, sel_registerName("bitmapImageRepForCachingDisplayInRect:"), bounds);
            if (image == 0) return false;
            Cache(view, sel_registerName("cacheDisplayInRect:toBitmapImageRep:"), bounds, image);
            var png = Encode(image, sel_registerName("representationUsingType:properties:"), 4,
                Get(objc_getClass("NSDictionary"), "dictionary"));
            var length = checked((int)Get(png, "length"));
            if (length <= 0) return false;
            byte[] data = new byte[length];
            Marshal.Copy(Get(png, "bytes"), data, 0, length);
            File.WriteAllBytes("window.png", data);
            return true;
        }
        finally { Get(web, "release"); }
    }
}
