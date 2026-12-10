using System;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Platform.Deeper;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services.Deeper;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Tabs;

public partial class SettingsTabView
{
    private readonly EnhancementFetcher _browserDiscoveryFetcher = new();
    // WPF binds discovery on App.DeeperHost (App.xaml.cs:3520), apart from the library bridge's own host
    // (BrowserEnhancementBridge.cs:21), so a library re-evaluation never touches a discovered enhancement.
    private readonly EnhancementHostService _browserDiscoveryHost = new();
    private IDisposable? _browserDiscoveryAchievements;
    private WebHostVideoTimeSource? _browserDiscoverySource;
    private CancellationTokenSource? _browserDiscoveryCancellation;
    private bool _browserDiscoveryPanicStopped;
    // WPF MainWindow.DeeperTab.cs:218: dedupe per-page so reload/re-bind does not badger the user repeatedly.
    private string? _browserWebcamPromptShownForUrl;
    private Dialogs.MessageDialog? _browserWebcamPromptDialog;
    internal EnhancementHostService BrowserDiscoveryHost => _browserDiscoveryHost;
    internal WebHostVideoTimeSource? BrowserDiscoverySource => _browserDiscoverySource;

    internal void StopBrowserDiscoveryForPanic()
    {
        _browserDiscoveryPanicStopped = true;
        // A stopping Speak session releases its hold; after panic it must not play the page video.
        Interlocked.Increment(ref _browserPanicGeneration);
        _browserDiscoverySource?.RetirePlayback();
        _browserWebcamPromptShownForUrl = null;
        StopBrowserDiscovery(suppressCompletion: true);
        StopBrowserEnhancement();
    }

    internal void ResetBrowserDiscoveryOnDetach()
    {
        _browserWebcamPromptShownForUrl = null;
        StopBrowserDiscovery();
    }

    /// <summary>Navigation start, panic, detach and engine stop: cancel and unbind the discovered enhancement.</summary>
    internal void StopBrowserDiscovery(bool suppressCompletion = false)
    {
        CancelBrowserDiscovery();
        UnloadBrowserDiscovery(suppressCompletion);
    }

    private void UnloadBrowserDiscovery(bool suppressCompletion = false)
    {
        var achievements = _browserDiscoveryAchievements;
        _browserDiscoveryAchievements = null;
        var source = _browserDiscoverySource;
        _browserDiscoverySource = null;
        // Panic, Six-Blink Stop and Bind failures must unsubscribe before Unload so duration-less Stop fallback never credits.
        if (suppressCompletion)
        {
            achievements?.Dispose();
            achievements = null;
        }
        try
        {
            _browserDiscoveryHost.Unload();
        }
        finally
        {
            achievements?.Dispose();
            source?.Dispose();
        }
    }
    internal Func<string, CancellationToken, Task<Enhancement?>>? BrowserDiscoveryFetch;
    internal Func<CancellationToken, Task>? BrowserDiscoveryDelay;

    private void CancelBrowserDiscovery()
    {
        _browserDiscoveryCancellation?.Cancel();
        _browserDiscoveryCancellation?.Dispose();
        _browserDiscoveryCancellation = null;
        if (_browserWebcamPromptDialog is { } prompt)
        {
            _browserWebcamPromptDialog = null;
            prompt.Close(false);
        }
        DeeperBrowserBadge.IsVisible = false;
        DeeperBrowserBadge.Tag = null;
    }

    internal static string? BrowserDiscoveryReference(string? page, string? description)
    {
        if (!Uri.TryCreate(page, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !UrlSafety.HostMatches(uri, DeeperConfig.MetadataScrapeAllowlist) ||
            !uri.AbsolutePath.Contains("/video/", StringComparison.OrdinalIgnoreCase)) return null;
        var match = Regex.Match(description ?? "", @"ccp:(?<url>https?://\S+)", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups["url"].Value.TrimEnd(',', '.', ')', ']') : null;
    }

    /// <summary>
    /// The discovery script returns <c>JSON.stringify([text])</c>. WebKitGTK hands back that JSON as-is;
    /// WebView2 wraps it in one more JSON string literal. Only a raw result starting with <c>"</c> is
    /// unwrapped, so the page text itself (which may start with a quote) is decoded exactly once.
    /// </summary>
    internal static string? ParseBrowserDiscoveryResult(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var json = raw.TrimStart();
        if (json.StartsWith('"')) json = JsonSerializer.Deserialize<string>(json);
        return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<string[]>(json)?.FirstOrDefault();
    }

    // WPF BrowserAutoDiscovery.cs:85-145.
    internal async Task DiscoverBrowserEnhancementAsync(Uri page)
    {
        if (_browserDiscoveryPanicStopped) return;
        var pageUrl = page.ToString();
        if (!string.Equals(_browserWebcamPromptShownForUrl, pageUrl, StringComparison.OrdinalIgnoreCase))
            _browserWebcamPromptShownForUrl = null;
        StopBrowserDiscovery();
        var cancellation = _browserDiscoveryCancellation = new CancellationTokenSource();
        var ct = cancellation.Token;
        try
        {
            if (BrowserDiscoveryReference(page.ToString(), "ccp:https://example.com") == null) return;
            await (BrowserDiscoveryDelay?.Invoke(ct) ?? Task.Delay(700, ct));
            ct.ThrowIfCancellationRequested();
            const string script = "(function(){var s=['meta[name=description]','meta[property=\"og:description\"]','.video-description','#video-description','div.description','div[class*=description]'],o=[];for(var i=0;i<s.length;i++){var e=document.querySelector(s[i]);if(e){var v=e.tagName==='META'?e.getAttribute('content'):e.innerText;if(v)o.push(v);}}return JSON.stringify([o.join('\\n')]);})()";
            var raw = await BrowserWebHost.InvokeScriptAsync(script);
            ct.ThrowIfCancellationRequested();
            var description = ParseBrowserDiscoveryResult(raw);
            var reference = BrowserDiscoveryReference(page.ToString(), description);
            if (reference == null) return;
            var enhancement = await (BrowserDiscoveryFetch?.Invoke(reference, ct) ?? _browserDiscoveryFetcher.FetchAsync(reference, ct));
            ct.ThrowIfCancellationRequested();
            if (enhancement == null || !BrowserEnhancementDispatcher.Supports(enhancement)) return;
            UnloadBrowserDiscovery();
            if (!_browserDiscoveryHost.LoadFromMemory(enhancement, page.ToString())) return;
            int generation = Volatile.Read(ref _browserPanicGeneration);
            var source = _browserDiscoverySource = new WebHostVideoTimeSource(BrowserWebHost, BrowserAutomaticPolling, 0,
                () => Volatile.Read(ref _browserPanicGeneration) == generation);
            var webcam = new BrowserEnhancementWebcam();
            // WPF BrowserAutoDiscovery.cs:167 binds on the real dispatcher, which runs Speak (IActionDispatcher.cs:374).
            var dispatcher = new SpeakActionDispatcher(BrowserSpeakSessionFactory ?? BrowserSpeakRuntime.CreateSession, new BrowserEnhancementDispatcher());
            _browserDiscoveryAchievements?.Dispose();
            _browserDiscoveryAchievements = App.WatchEnhancementCompletions(_browserDiscoveryHost);
            if (!_browserDiscoveryHost.Bind(source, source.Attach, source.Detach, dispatcher, webcam))
            {
                webcam.Dispose();
                StopBrowserDiscovery(suppressCompletion: true);
                return;
            }
            var name = string.IsNullOrEmpty(enhancement.Metadata?.Name) ? "(untitled)" : enhancement.Metadata.Name;
            TxtDeeperBrowserBadge.Text = name;
            DeeperBrowserBadge.Tag = $"{name}\n{page}";
            DeeperBrowserBadge.IsVisible = true;
            await MaybePromptBrowserWebcamAsync(pageUrl, enhancement, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Debug("Browser discovery failed: {Error}", ex.Message); }
    }

    // WPF MainWindow.DeeperTab.cs:325-355: prompt once per page URL when a bound enhancement needs webcam.
    private async Task MaybePromptBrowserWebcamAsync(string pageUrl, Enhancement enhancement, CancellationToken ct)
    {
        if (!EnhancementCapabilities.NeedsWebcam(enhancement)) return;
        if (WebcamTracker.Instance.IsRunning || WebcamTracker.Instance.IsStarting) return;
        if (!string.IsNullOrEmpty(_browserWebcamPromptShownForUrl) &&
            string.Equals(_browserWebcamPromptShownForUrl, pageUrl, StringComparison.OrdinalIgnoreCase))
            return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        _browserWebcamPromptShownForUrl = pageUrl;

        var dialog = new Dialogs.MessageDialog(
            Loc.Get("browser_webcam_prompt_title"),
            Loc.Get("browser_webcam_prompt_body"),
            showCancel: true,
            okText: Loc.Get("btn_yes"),
            cancelText: Loc.Get("btn_no"),
            icon: Dialogs.MessageIcon.Question);   // WPF MainWindow.DeeperTab.cs:341 YesNo + Question
        _browserWebcamPromptDialog = dialog;
        try
        {
            var accepted = await dialog.ShowDialogSafe<bool?>(owner) == true;
            if (!accepted || _browserDiscoveryPanicStopped || ct.IsCancellationRequested) return;
            BtnWebcamTracking_Click(this, new RoutedEventArgs());
        }
        finally
        {
            if (ReferenceEquals(_browserWebcamPromptDialog, dialog)) _browserWebcamPromptDialog = null;
        }
    }
}
