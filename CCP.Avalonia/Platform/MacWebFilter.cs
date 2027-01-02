using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Avalonia.Platform;
using Avalonia.Threading;

namespace ConditioningControlPanel.Avalonia.Platform;

// Attach Apple's request filter before the first navigation. Keep callback
// ownership separate from the native view and the lifetime of its adapter.
internal static class MacWebFilter
{
    private const string Library = "libCCPWebFilter.dylib";
    private static readonly ConcurrentDictionary<long, Action<bool>> Pending = new();
    private static long _next;
    private static readonly Report Completed = Finish;
    private delegate void Report(long ticket, int installed);

    [DllImport(Library)]
    private static extern int ccp_web_attach(IntPtr view, [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string rules, long ticket, Report callback);
    [DllImport(Library)] private static extern IntPtr ccp_web_document(IntPtr view);
    [DllImport("/usr/lib/libobjc.A.dylib")] private static extern IntPtr sel_registerName(string name);
    [DllImport("/usr/lib/libobjc.A.dylib")] private static extern void objc_msgSend(IntPtr obj, IntPtr selector);
    [DllImport("/usr/lib/libSystem.B.dylib")] private static extern void free(IntPtr buffer);

    internal static (string Name, string Rules) Policy(bool blockAds)
    {
        // Use the shared WebKit rules verbatim, including Home's top-page exemption.
        var rules = ScrolllerWebKitFilter.RulesFor(blockAds);
        return ("ccp-web-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rules))), rules);
    }

    private static void Finish(long ticket, int installed)
    {
        // A managed exception must never unwind into an Objective-C completion block.
        try
        {
            if (Pending.TryRemove(ticket, out var report))
                Dispatcher.UIThread.Post(() => report(installed == 1));
        }
        catch { }
    }

    internal static void Attach(IAppleWKWebViewPlatformHandle handle, bool ads, Action<bool> ready)
    {
        Dispatcher.UIThread.VerifyAccess();
        var ticket = Interlocked.Increment(ref _next);
        Pending[ticket] = ready;
        IntPtr view = IntPtr.Zero;
        try
        {
            var policy = Policy(ads);
            view = handle.GetWKWebViewRetained();
            if (view == IntPtr.Zero || ccp_web_attach(view, policy.Name, policy.Rules, ticket, Completed) != 1)
                Finish(ticket, 0);
            else
                DispatcherTimer.RunOnce(() => Finish(ticket, 0), TimeSpan.FromSeconds(15));
        }
        catch { Finish(ticket, 0); }
        finally { if (view != IntPtr.Zero) objc_msgSend(view, sel_registerName("release")); }
    }

    internal static string? CurrentDocumentUrl(IAppleWKWebViewPlatformHandle handle)
    {
        if (!Dispatcher.UIThread.CheckAccess()) return null;
        var view = handle.GetWKWebViewRetained();
        if (view == IntPtr.Zero) return null;
        try
        {
            var copy = ccp_web_document(view);
            if (copy == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringUTF8(copy); }
            finally { free(copy); }
        }
        finally { objc_msgSend(view, sel_registerName("release")); }
    }
}
