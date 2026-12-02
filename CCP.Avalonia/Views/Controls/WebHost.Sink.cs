using System;
using System.Threading.Tasks;
using Avalonia.Platform;
using ConditioningControlPanel.Services.Video.Browser;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Controls;

// WPF ChaosWebViewHost.cs:1581-1600 (#938): hosted local pages send their audio to the output device the
// user picked. Set HostedPageSink before the first navigation; remote pages never get it.
public partial class WebHost
{
    internal bool HostedPageSink { get; set; }
    internal bool HandleVideoPermissions { get; set; }
    internal Func<string, Task<bool>>? SinkScriptInstaller { get; set; }
    private Task<bool>? _sinkInstall;

    /// <summary>Once per engine, before the held navigation is released.</summary>
    private Task<bool>? SinkInstall()
    {
        // The video page runs its own routing script, so install only the permission handler.
        if (HandleVideoPermissions && (OperatingSystem.IsWindows() || SinkScriptInstaller != null))
            return _sinkInstall ??= InstallSinkAsync(string.Empty);
        if (!HostedPageSink || BrowserSinkLabel.Resolve() is not { } label) return null;
        return _sinkInstall ??= InstallSinkAsync(BrowserSinkLabel.RoutingScript(label));
    }

    private async Task<bool> InstallSinkAsync(string script)
    {
        try
        {
            if (SinkScriptInstaller is { } install) return await install(script);
            if (OperatingSystem.IsWindows()) { await InstallWindowsSink(script); return true; }
            // WebKitGTK exposes no setSinkId, so the script stays inert there and never runs the mic probe.
            return await Platform.WebViewCarrier.InstallAsync(_web?.TryGetPlatformHandle(), script);
        }
        catch (Exception ex) { Log.Debug("WebHost: sink routing install failed: {E}", ex.Message); return false; }
    }

    // WPF BrowserVideoSurface.cs:219-235 denies every other permission on the video surface.
    // Hosted pages handle only the microphone (WPF ChaosWebViewHost.cs:1374-1389).
    internal bool? DecideSinkPermission(bool microphone, string? uri)
    {
        if (microphone) return Platform.WebAssetServer.AllowsSharedMicrophone(uri);
        return HandleVideoPermissions ? false : null;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private async Task InstallWindowsSink(string script)
    {
        if (_web?.TryGetPlatformHandle() is not IWindowsWebView2PlatformHandle win || win.CoreWebView2 == IntPtr.Zero)
            throw new InvalidOperationException("WebView2 core unavailable");
        var core = Microsoft.Web.WebView2.Core.CoreWebView2.CreateFromComICoreWebView2(win.CoreWebView2);
        core.PermissionRequested += (_, e) =>
        {
            var microphone = e.PermissionKind == Microsoft.Web.WebView2.Core.CoreWebView2PermissionKind.Microphone;
            if (DecideSinkPermission(microphone, e.Uri) is not { } allow) return;
            e.State = allow
                ? Microsoft.Web.WebView2.Core.CoreWebView2PermissionState.Allow
                : Microsoft.Web.WebView2.Core.CoreWebView2PermissionState.Deny;
            e.Handled = true;
        };
        if (script.Length > 0) await core.AddScriptToExecuteOnDocumentCreatedAsync(script);
    }
}
