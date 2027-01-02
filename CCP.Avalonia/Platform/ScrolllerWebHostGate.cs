using System;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// The Scrolller gate on every web view this head makes (WPF: "ScrolllerWebGate in EVERY WebView2 host"). Every web view
/// is a <see cref="Views.Controls.WebHost"/> (the only place a NativeWebView is built; ScrolllerWebGateTests pins that),
/// and WebHost calls <see cref="Attach"/> on its engine and HOLDS its first navigation until the gate reports: Windows
/// (WebView2) gets <see cref="ScrolllerWebView2Gate"/>, Linux (WebKitGTK) gets <see cref="ScrolllerWebKitFilter"/>.
/// The ready callback runs once on the UI thread: true = gated, false = the gate could not be had (the host then
/// refuses every page that is not this head's own). Never throws.
/// </summary>
internal static class ScrolllerWebHostGate
{
    /// <summary>How often, and how many times, a Windows adapter is asked again for a core that does not exist yet.</summary>
    internal static readonly TimeSpan CoreRetry = TimeSpan.FromMilliseconds(100);
    internal const int CoreRetries = 50;

    /// <summary>An ad-blocking host (Home) holds its page until its filter is on, as WPF adds it at core init
    /// (BrowserService.cs:523-539): a core later than 5 s is still attached, and no core at all leaves Home held, never
    /// unfiltered. Its own 15 s startup watch (WebHost.ExpireStartup) reports a dead engine meanwhile.</summary>
    internal static int CoreTries(bool blockAds) => blockAds ? 3000 : CoreRetries;

    /// <summary>How long a Linux view waits for the WebKit filter (store load / compile on the GLib thread) before it is
    /// reported "no gate" (remote pages refused, local ones load) rather than left blank.</summary>
    internal static readonly TimeSpan LinuxGateWait = TimeSpan.FromSeconds(5);

    /// <summary><paramref name="newEngine"/> runs on the UI thread for every engine the view builds (and when one is
    /// destroyed: the view is held again) and returns that engine's report.</summary>
    public static void Attach(NativeWebView web, Func<Action<bool>> newEngine, Func<bool> blockAds, Func<string?, string?, bool> shouldBlockAds)
    {
        static void OnUi(Action go) { if (Dispatcher.UIThread.CheckAccess()) go(); else Dispatcher.UIThread.Post(go); }
        web.AdapterDestroyed += (_, _) => OnUi(() => newEngine());
        web.AdapterCreated += (_, e) =>
        {
            IPlatformHandle? handle = null;
            try { handle = e.TryGetPlatformHandle() ?? web.TryGetPlatformHandle(); } catch { }
            OnUi(() => OnAdapter(handle, () => { try { return web.TryGetPlatformHandle(); } catch { return null; } }, newEngine(), blockAds(), shouldBlockAds));
        };
    }

    /// <summary>One report with a deadline (UI thread): <see cref="Expire"/> reports "no gate" if nothing came yet; a late
    /// "gated" still goes through (the filter is on that engine), a late failure after the deadline does not.</summary>
    internal sealed class Deadline(Action<bool> ready)
    {
        private bool _answered;
        public void Expire()
        {
            if (_answered) return;
            _answered = true;
            Log.Warning("ScrolllerWebHostGate: the WebKit filter did not report in time; only this head's own pages load");
            ready(false);
        }
        public void Report(bool ok) { if (_answered && !ok) return; _answered = true; ready(ok); }
    }

    /// <summary>One adapter's handle onto its gate (UI thread: WebView2 objects are bound to it). A Windows core that is not
    /// there yet is asked for again (<paramref name="handleAgain"/>) until it is, or until the retries run out.</summary>
    internal static void OnAdapter(IPlatformHandle? handle, Func<IPlatformHandle?> handleAgain, Action<bool> ready, bool blockAds = false, Func<string?, string?, bool>? shouldBlockAds = null)
    {
        try
        {
            switch (handle)
            {
                case IWindowsWebView2PlatformHandle when OperatingSystem.IsWindows():
                    // Not &&: a failed Scrolller hook must not leave the Home browser without its ad filter.
                    AttachWindows(handle, handleAgain, ready, CoreTries(blockAds), blockAds,
                        core => AttachWebView2(core) & (!blockAds || AttachAdWebView2(core, shouldBlockAds!)),
                        retry => DispatcherTimer.RunOnce(retry, CoreRetry));
                    return;
                case IAppleWKWebViewPlatformHandle apple when OperatingSystem.IsMacOS():
                    MacWebFilter.Attach(apple, blockAds, ready);
                    return;
                case IGtkWebViewPlatformHandle g:
                    var deadline = LinuxDeadline(ready, blockAds, expire => DispatcherTimer.RunOnce(expire, LinuxGateWait));
                    AttachLinuxFilter(g.WebKitWebView, blockAds, ok => Dispatcher.UIThread.Post(() => deadline.Report(ok)), (view, ads, done) => ScrolllerWebKitFilter.Attach(view, ads, done));
                    return;
                default:
                    Log.Warning("ScrolllerWebHostGate: no Scrolller gate for a {Engine} web view; only this head's own pages load in it",
                        handle?.HandleDescriptor ?? "missing");
                    ready(false);
                    return;
            }
        }
        catch (Exception ex)
        {
            Log.Warning("ScrolllerWebHostGate: attach failed: {E}", ex.Message);
            ready(false);
        }
    }

    /// <summary>Home (<paramref name="blockAds"/>) gets no deadline: it waits for the filter's own report (ScrolllerWebKitFilter
    /// reports every failure), so a slow compile never releases it unfiltered.</summary>
    internal static Deadline LinuxDeadline(Action<bool> ready, bool blockAds, Action<Action> expireLater)
    {
        var deadline = new Deadline(ready);
        if (!blockAds) expireLater(deadline.Expire);
        return deadline;
    }

    internal static void AttachLinuxFilter(IntPtr view, bool blockAds, Action<bool> ready,
        Action<IntPtr, bool, Action<bool>> attach) => attach(view, blockAds, ready);

    internal static string? CurrentDocumentUrl(IPlatformHandle? handle)
    {
        try
        {
            return handle switch
            {
                IWindowsWebView2PlatformHandle w when OperatingSystem.IsWindows() => ReadWebView2Url(w.CoreWebView2),
                IGtkWebViewPlatformHandle g when OperatingSystem.IsLinux() => ScrolllerWebKitFilter.CurrentDocumentUrl(g.WebKitWebView),
                IAppleWKWebViewPlatformHandle apple when OperatingSystem.IsMacOS() => MacWebFilter.CurrentDocumentUrl(apple),
                _ => null
            };
        }
        catch (Exception ex) { Log.Debug("Browser document URL unavailable: {E}", ex.Message); return null; }
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string? ReadWebView2Url(IntPtr core) => ScrolllerWebView2Gate.CurrentDocumentUrl(core);
    internal static void AttachWindows(IPlatformHandle? handle, Func<IPlatformHandle?> handleAgain, Action<bool> ready, int left, bool blockAds,
        Func<IntPtr, bool> attach, Action<Action> retryLater)
    {
        var core = handle is IWindowsWebView2PlatformHandle w ? w.CoreWebView2 : IntPtr.Zero;
        if (core != IntPtr.Zero) { ready(attach(core)); return; }
        if (left == CoreTries(blockAds)) Log.Warning("ScrolllerWebHostGate: the adapter has no CoreWebView2 yet; waiting for it");
        if (left <= 0)
        {
            if (blockAds) { Log.Warning("ScrolllerWebHostGate: no CoreWebView2 after {N} tries; this browser stays held", CoreTries(blockAds)); return; }
            Log.Warning("ScrolllerWebHostGate: no CoreWebView2 after {N} tries; only this head's own pages load in this web view", CoreTries(blockAds));
            ready(false);
            return;
        }
        retryLater(() => AttachWindows(handleAgain(), handleAgain, ready, left - 1, blockAds, attach, retryLater));
    }

    /// <summary>Its own method, so the WebView2 SDK is only ever loaded on Windows.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool AttachWebView2(IntPtr core) => ScrolllerWebView2Gate.Attach(core);
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool AttachAdWebView2(IntPtr core, Func<string?, string?, bool> shouldBlockAds) => ScrolllerWebView2Gate.AttachAds(core, shouldBlockAds);
}
