using System;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using Avalonia.Platform;
using ConditioningControlPanel.Services.Tc;
using Microsoft.Web.WebView2.Core;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// WPF TcHostService.Expo.cs MapExpo on this head's Windows engine: the ready Llama Expo folder becomes
/// <c>https://ccp.expo/</c> (<see cref="TcRules.ExpoBase"/>) on the T&amp;C window's own CoreWebView2, read-only, with the
/// same access kind WPF uses (Allow: the page, served from this head's loopback origin, may fetch it cross-origin).
/// WebKitGTK has no https virtual host, so Linux (and a Windows engine that has no core yet) takes the loopback base
/// that WebAssetServer serves on the page's own origin (<c>GameWindow.Tc.Expo.cs</c>). UI thread only.
/// </summary>
internal static class TcExpoVirtualHost
{
    /// <summary>True when <paramref name="folder"/> is now <c>https://ccp.expo/</c> on this engine.</summary>
    internal static bool Map(IPlatformHandle? handle, string folder)
    {
        if (!OperatingSystem.IsWindows() || handle is not IWindowsWebView2PlatformHandle win || win.CoreWebView2 == IntPtr.Zero) return false;
        try { return Windows(win.CoreWebView2, folder); }
        catch (Exception ex) { Log.Warning("Tc: ccp.expo mapping failed: {E}", ex.Message); return false; }
    }

    // Keep SDK activation behind the Windows adapter boundary, as SpiralWebView2Policy does.
    [MethodImpl(MethodImplOptions.NoInlining)]
    [SupportedOSPlatform("windows")]
    private static bool Windows(IntPtr core, string folder)
    {
        CoreWebView2.CreateFromComICoreWebView2(core)
            .SetVirtualHostNameToFolderMapping(TcRules.ExpoHost, folder, CoreWebView2HostResourceAccessKind.Allow);
        return true;
    }
}
