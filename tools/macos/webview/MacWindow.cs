using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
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
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Lookup(nint app, nint sel, nint id);
    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    [return: MarshalAs(UnmanagedType.I1)] private static extern bool CGPreflightScreenCaptureAccess();

    private static nint Get(nint obj, string name) => Send(obj, sel_registerName(name));
    private static string? Text(nint value) => Marshal.PtrToStringUTF8(Get(value, "UTF8String"));

    public static bool TemporaryHome()
    {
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

    // Resolve the live WKWebView's window through this process's NSApplication on both sides.
    private static (nint Window, nint Id) Owned(NativeWebView view)
    {
        if (pthread_main_np() == 0 || view.TryGetPlatformHandle() is not IAppleWKWebViewPlatformHandle apple) return default;
        var web = apple.GetWKWebViewRetained();
        if (web == 0) return default;
        try
        {
            var window = Get(web, "window");
            var id = Get(window, "windowNumber");
            var app = Get(objc_getClass("NSApplication"), "sharedApplication");
            return window != 0 && id > 0 && id <= int.MaxValue &&
                Lookup(app, sel_registerName("windowWithWindowNumber:"), id) == window ? (window, id) : default;
        }
        finally { Get(web, "release"); }
    }

    public static async Task<string> Capture(NativeWebView view, Action<int> recordId)
    {
        if (!CGPreflightScreenCaptureAccess()) return "no-access";
        var before = Owned(view);
        if (before.Id <= 0) return "no-owned-window";
        recordId((int)before.Id);
        var path = Path.GetFullPath("window.png");
        using var task = Process.Start(new ProcessStartInfo("/usr/sbin/screencapture") {
            UseShellExecute = false, ArgumentList = { "-x", "-o", $"-l{before.Id}", path }
        }) ?? throw new InvalidOperationException();
        try { await task.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException) { task.Kill(); throw new IOException(); }
        if (Owned(view) != before || task.ExitCode != 0) throw new InvalidOperationException();
        using var image = SkiaSharp.SKBitmap.Decode(path) ?? throw new InvalidDataException();
        // Compare the flat video centre with the page margin, excluding window chrome.
        var centre = image.GetPixel(image.Width / 2, image.Height / 2);
        var edge = image.GetPixel(image.Width / 16, image.Height / 2);
        return centre.Alpha > 240 && edge.Alpha > 240 && centre.Green > edge.Green + 20 ? "contrast-ok" : "blank-or-unexpected";
    }
}
