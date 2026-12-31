// PORTED-IN-PART from ConditioningControlPanel/MainWindow/MainWindow.Browser.cs.
// Navigation, offline gating, profile clearing, tray restoration and the HTTPS-only missing-engine
// escape hatch are live. WebHost also has a script channel and the card reapplies its mute script.
// BrowserPopout.cs wires pop-out, focus and return without discarding the native page.
// First load uses the mod default (WPF MainWindow.Browser.cs:225).
// Native engine mute and construction retry are live (WebHost). Media reporting: BrowserMedia.cs. Missing: asynchronous
// init retry and general document-created scripts. Page fullscreen, its zoom and mirroring live in
// MainShellWindow.BrowserFullscreen.cs.
// The remote controller's HypnoTube video (play_hypnotube) plays here with the same autoplay request. Watch links request video autoplay once the page is parsed,
// with navigation completion as the fallback (ArmVideoAutoPlay).
// Profile account/art work belongs to its separate ledger rows. Site-radio mod sync lives on the card.

using System;
using System.Threading.Tasks;
using System.Text.Json;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using Serilog;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Browser;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        // ============================== the embedded browser ==============================

        private const string BambiCloudHome = "https://bambicloud.com/";
        private const string HypnoTubeHome = "https://hypnotube.com/";

        /// <summary>The Settings tab, which hosts the browser card. Resolved on every read, and
        /// its controls reached with FindControl: this window loads with AvaloniaXamlLoader.Load,
        /// so its generated fields are never assigned (MainShellWindow.TabNavigation.cs).</summary>
        private Tabs.SettingsTabView? BrowserPage => Named<Tabs.SettingsTabView>("SettingsTab");

        private WebHost? BrowserView => BrowserPage?.FindControl<WebHost>("BrowserWebHost");
        internal bool HasBrowserEngine => BrowserView is { HasEngine: true };

        /// <summary>Panic surface "browser-media" (WPF b9368d963 PanicEndBrowserMedia): page video stops, fullscreen drops.</summary>
        internal void PanicPauseBrowserMedia()
        {
            StopBrowserAudioSync();
            BrowserPage?.StopBrowserEnhancementForPanic();
            LockCardWindow.EndWebVideo();
            ExitBrowserPopoutFullscreen();
            // Invalidate a delayed autoplay before the page is asked to stop (WPF MainWindow.Browser.cs:973-990).
            CancelVideoAutoPlay();
            if (BrowserView is not { } host) return;
            // A watch-chip request still waiting for the gate must not load after panic.
            host.CancelPendingNavigation();
            host.CancelBrowserZoom();
            _ = host.InvokeScriptAsync(WebHostMedia.PanicPauseScript + (BrowserPage?.BrowserEnhanceResumeScript() ?? ""));
            // WPF PanicEndBrowserMedia -> EndWebVideoTakeover (Browser.cs:995): the controller's page goes too.
            EndRemoteBrowserVideo();
        }

        /// <summary>WPF MainWindow.Browser.cs:973: stop pending takeover playback and page fullscreen.</summary>
        internal void EndWebVideoTakeover()
        {
            LockCardWindow.EndWebVideo();
            ExitBrowserPopoutFullscreen(); // WPF MainWindow.Browser.cs:990
            CancelVideoAutoPlay();
            if (BrowserView is { } host) _ = host.InvokeScriptAsync(WebHostTakeover.StopScript);
            EndRemoteBrowserVideo();
        }

        // ============================== the remote controller's video ==============================

        // WPF Browser.cs:3150: true only while a controller's play_hypnotube page is up, so a stop never
        // takes the page the user was browsing themselves.
        private bool _remoteBrowserVideoActive;

        /// <summary>WPF ScreenOwningWebHostName (Browser.cs:3440): a host above the panel that would hide the video.</summary>
        private static string? ScreenOwningWebHostName() =>
            Games.GameWindow.IsArcademyOpen() ? "The Arcademy"
            : Games.GameWindow.IsDtrhOpen() ? "Down the Rabbit Hole"
            : IntakeHostWindow.IsAnyOpen() ? "Graded Intake" : null;

        /// <summary>WPF PlayHypnotubeFromRemote (Browser.cs:3188): the URL is already allowlisted by Core
        /// RemoteCommands. Null = handed to the browser, else the reason the controller sees.</summary>
        internal string? PlayHypnotubeFromRemote(string url)
        {
            var ownedBy = ScreenOwningWebHostName();
            if (ownedBy != null) return Loc.GetF("remote_browser_screen_busy", ownedBy);
            // WPF NavigateToUrlInBrowser returns false with no browser (:698): a web view with no engine draws only
            // its fallback panel (and NavigateToUrlInBrowser would open the link outside CCP), so the controller
            // is refused instead of told "ok" for a video that cannot play.
            if (BrowserView is not { HasEngine: true } || BrowserBlockedOffline(userInitiated: false))
                return Loc.Get("remote_browser_unavailable");
            _remoteBrowserVideoActive = true;
            RevealBrowserForRemoteVideo(true);
            // WPF :3209: the controller's video takes the media session over.
            ++_browserMediaClaimGeneration;
            BrowserMediaSession.Shared.ReplaceSession(BrowserMediaSession.MediaOwner.Remote, takeover: true);
            if (NavigateToUrlInBrowser(url, autoPlayFullscreen: true, userInitiated: false)) return null;
            _remoteBrowserVideoActive = false;
            RevealBrowserForRemoteVideo(false);
            ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared.OnMediaStopped("remote-browser-unavailable");
            return Loc.Get("remote_browser_unavailable");
        }

        /// <summary>A web video page the companion opened goes into the Library's media log, marked as the
        /// companion's, named by its pool title (else its address slug). Logged when the page is asked for,
        /// so a link that never plays can still be found there (preview bug 30 request).</summary>
        internal static void LogCompanionWebVideo(string url, string? title)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(title))
                {
                    var pool = CoreMods.Service?.GetVideoLinks();
                    if (pool != null)
                        foreach (var kv in pool)
                            if (string.Equals(kv.Value?.Trim(), url.Trim(), StringComparison.OrdinalIgnoreCase)) { title = kv.Key; break; }
                }
                if (string.IsNullOrWhiteSpace(title)) title = ConditioningControlPanel.Helpers.HtUrlHelper.DeriveTitleFromUrl(url);
                App.MediaHistory?.RecordCompanionLink(url, title);
            }
            catch (Exception ex) { Log.Debug("MediaHistory: companion web video not logged: {Error}", ex.Message); }
        }

        /// <summary>WPF App.AiEffects.cs:82-113 (MediaCommand.HypnoTubeSurface): opens an AI-requested
        /// HypnoTube video in the embedded browser takeover. Refused when another web host owns the
        /// screen, offline, or the browser has no engine (never falls back to an external browser).</summary>
        internal bool PlayHypnoTubeFromAi(string url)
        {
            if (ScreenOwningWebHostName() != null) return false;
            if (BrowserView is not { HasEngine: true } || BrowserBlockedOffline(userInitiated: false))
            {
                Log.Warning("MediaCommand: AI HypnoTube video not opened, browser not available");
                return false;
            }
            // WPF App.AiEffects.cs:98-101 (owner 2026-10-13): a video asked for in chat plays whole.
            ++_browserMediaClaimGeneration;
            ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared.ReplaceSession(
                ConditioningControlPanel.Services.Browser.BrowserMediaSession.MediaOwner.Autonomy,
                takeover: true, playerAskedFor: true);
            if (NavigateToUrlInBrowser(url, autoPlayFullscreen: true, userInitiated: false))
            {
                Log.Information("MediaCommand: AI HypnoTube video opened on {Host}", ConditioningControlPanel.Services.Logging.UrlLog.Host(url));
                LogCompanionWebVideo(url, null);
                return true;
            }
            ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared.OnMediaStopped("navigation-failed");
            Log.Warning("MediaCommand: AI HypnoTube video not opened, browser not available");
            return false;
        }

        /// <summary>WPF StopBrowserVideoFromRemote (Browser.cs:3228) via EndWebVideoTakeover's remote branch
        /// (:995): the page stops, back to the site home, then the blindfold goes back on.</summary>
        internal void StopBrowserVideoFromRemote()
        {
            if (!_remoteBrowserVideoActive) return;
            // WPF :3234 ForceEndCore("remote-stop"): teardown first, then the session ends.
            try { EndWebVideoTakeover(); }
            finally { ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared.OnMediaStopped("remote-stop"); }
        }

        /// <summary>The remote branch of WPF EndWebVideoTakeover (:995); a no-op unless a controller's video is up.</summary>
        private void EndRemoteBrowserVideo()
        {
            if (!_remoteBrowserVideoActive) return;
            _remoteBrowserVideoActive = false;
            try
            {
                // WPF MainWindow.Browser.cs:993-1001 returns the host before the card covers it.
                if (Named<Border>("RemoteControlOverlay")?.IsVisible == true)
                    _browserPopoutWindow?.Close();
                NavigateBrowserToCurrentSiteHome();
            }
            finally { RevealBrowserForRemoteVideo(false); }
        }

        private int _browserRequestGeneration;
        private int _browserMediaClaimGeneration;
        private bool _takeoverNavigationPending;
        private Action<Uri, bool>? _pendingVideoAutoPlay;
        private WebHost? _pendingVideoHost;
        private Action? _pendingVideoNavigation;
        private WebHost? _cutHost;
        private Action<string>? _cutMessage;
        private Action? _cutNavigation;


        // WPF MainWindow.Browser.cs:793-815 arms once before navigation, and :835-837
        // waits 1.5 seconds before injection.
        internal Func<Task> BrowserAutoPlayDelay = () => Task.Delay(1500);

        // WebHost has no DOMContentLoaded event (WPF MainWindow.Browser.cs:786-821), so the document is polled.
        // timeOrigin tells the requested document from the page it replaces.
        internal const string BrowserDocumentStateScript =
            "JSON.stringify({url:location.href,state:document.readyState,started:performance.timeOrigin})";
        internal Func<Task> BrowserDomPollDelay = () => Task.Delay(100);

        /// <summary>Any new navigation, panic or takeover stop drops a pending or delayed autoplay.</summary>
        private void CancelVideoAutoPlay()
        {
            ++_browserRequestGeneration;
            _takeoverNavigationPending = false;
            CancelTakeoverGestureRetry();
            LockCardWindow.CancelWebVideoTakeover();
            if (_cutHost != null)
            {
                if (_cutMessage != null) _cutHost.WebMessage -= _cutMessage;
                if (_cutNavigation != null) _cutHost.NavigationBeginning -= _cutNavigation;
            }
            _cutHost = null;
            _cutMessage = null;
            _cutNavigation = null;
            if (_pendingVideoHost != null && _pendingVideoAutoPlay != null)
                _pendingVideoHost.NavigationFinished -= _pendingVideoAutoPlay;
            if (_pendingVideoHost != null && _pendingVideoNavigation != null)
                _pendingVideoHost.NavigationBeginning -= _pendingVideoNavigation;
            _pendingVideoHost = null;
            _pendingVideoAutoPlay = null;
            // An injected playlist script may still be polling for its play button on this page.
            if (_playlistPollHost is { } poll) { _playlistPollHost = null; _ = poll.InvokeScriptAsync(WebHostTakeover.PlaylistCancelScript); }
            _pendingVideoNavigation = null;
        }

        private WebHost? _playlistPollHost;

        private static bool WantsVideoAutoPlay(string url, WebHost host) => host.HasEngine;

        private static bool IsBambiPlaylist(string url) =>
            url.Contains("bambicloud.com/playlist/", StringComparison.OrdinalIgnoreCase);

        /// <summary>Runs the autoplay script once, when the requested document is parsed or, as the
        /// fallback, after the next successful navigation completes (WPF MainWindow.Browser.cs:786-821).
        /// Playlists wait for completion (:736-757). Starts before the document commits are redirects;
        /// a start after it is the user leaving, and disarms.</summary>
        /// <param name="since">When the navigation was issued; a document with an older time origin is the old page.</param>
        private void ArmVideoAutoPlay(WebHost host, string url, bool appDriven = false, long? since = null)
        {
            var request = _browserRequestGeneration;
            var issued = since ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var chain = new System.Collections.Generic.HashSet<Uri> { new(url) };
            var playlist = IsBambiPlaylist(url);
            bool fired = false, committed = false;
            void Fire(bool success)
            {
                if (fired || request != _browserRequestGeneration) return;
                fired = committed = true;
                _takeoverNavigationPending = false;
                host.NavigationFinished -= OnFinished;
                _pendingVideoAutoPlay = null;
                if (success) _ = PlayThenDisarmAsync(); else Disarm();
            }
            async Task PlayThenDisarmAsync()
            {
                try { await PlayVideoAfterLoadAsync(host, request, appDriven, playlist); }
                finally { if (request == _browserRequestGeneration) Disarm(); }
            }
            void Disarm()
            {
                host.NavigationBeginning -= OnNavigation;
                if (_pendingVideoNavigation == OnNavigation) { _pendingVideoNavigation = null; _pendingVideoHost = null; }
            }
            void OnFinished(Uri completedUrl, bool success) => Fire(success);
            void OnNavigation()
            {
                if (request != _browserRequestGeneration) return;
                if (committed) { CancelVideoAutoPlay(); return; }
                if (host.ActiveNavigation is { } next) chain.Add(next);
            }
            async Task PollDocumentAsync()
            {
                for (var i = 0; i < 600; i++)   // a minute; completion stays the fallback
                {
                    await BrowserDomPollDelay();
                    if (fired || request != _browserRequestGeneration) return;
                    var doc = ReadBrowserDocument(await host.InvokeScriptAsync(BrowserDocumentStateScript));
                    if (fired || request != _browserRequestGeneration) return;
                    if (doc is not { } d || d.Started <= issued || !chain.Contains(d.Url)) continue;
                    committed = true;
                    if (d.State != "loading") { Fire(true); return; }
                }
            }
            _pendingVideoHost = host;
            _pendingVideoAutoPlay = OnFinished;
            _pendingVideoNavigation = OnNavigation;
            host.NavigationFinished += OnFinished;
            host.NavigationBeginning += OnNavigation;
            if (!playlist) _ = PollDocumentAsync();
        }

        // WebView2 returns the JSON quoted, WebKitGTK raw.
        private static (Uri Url, string? State, double Started)? ReadBrowserDocument(string? result)
        {
            if (result == null) return null;
            try
            {
                using var outer = JsonDocument.Parse(result);
                var json = outer.RootElement.ValueKind == JsonValueKind.String ? outer.RootElement.GetString()! : result;
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                return Uri.TryCreate(root.GetProperty("url").GetString(), UriKind.Absolute, out var url)
                    ? (url, root.GetProperty("state").GetString(), root.GetProperty("started").GetDouble()) : null;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or System.Collections.Generic.KeyNotFoundException or FormatException) { return null; }
        }

        private async Task PlayVideoAfterLoadAsync(WebHost host, int request, bool appDriven, bool playlist)
        {
            await BrowserAutoPlayDelay();
            if (request != _browserRequestGeneration) return;
            // The card re-applies mute only on completion; a parsed page can play before that.
            await host.SetMutedAsync(host.MediaPaused || CoreSettings.Current.BrowserVideoMuted);
            if (request != _browserRequestGeneration) return;
            if (!playlist)
            {
                await host.HoldVideoVolumeAsync();
                if (request != _browserRequestGeneration) return;
                ArmTakeoverGestureRetry(host);
            }
            // BambiCloud playlists take their own autoplay script (WPF AutoPlayBambiCloudPlaylistAsync).
            if (playlist)
            {
                _playlistPollHost = host;
                await host.InvokeScriptAsync(WebHostTakeover.PlaylistAutoPlayScript);
                return;
            }
            // User-requested watch links do not need the cut metadata channel.
            if (!appDriven)
            {
                await host.InvokeScriptAsync(WebHostTakeover.VideoAutoPlayScript);
                return;
            }
            var token = Guid.NewGuid().ToString("N");
            if (appDriven)
            {
                void OnMessage(string body)
                {
                    try
                    {
                        using var json = JsonDocument.Parse(body);
                        var root = json.RootElement;
                        if (!root.TryGetProperty("type", out var type) || type.GetString() != "ccpCutMetadata"
                            || !root.TryGetProperty("request", out var id) || id.GetString() != token
                            || !root.TryGetProperty("dur", out var duration) || !duration.TryGetDouble(out var seconds)
                            || !double.IsFinite(seconds) || seconds <= 0 || seconds > long.MaxValue / 1000d
                            || request != _browserRequestGeneration) return;
                        var media = ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared;
                        if (!media.IsTakeover || media.Owner is null or ConditioningControlPanel.Services.Browser.BrowserMediaSession.MediaOwner.User or ConditioningControlPanel.Services.Browser.BrowserMediaSession.MediaOwner.AvatarLink) return;
                        var settings = CoreSettings.Current;
                        if (!settings.VideoCutRandomStart || settings.VideoMaxDurationSeconds <= 0) return;
                        host.WebMessage -= OnMessage;
                        _cutMessage = null;
                        var offset = ConditioningControlPanel.Services.Video.VideoLengthCapRules.StartOffsetMs(
                            settings.VideoMaxDurationSeconds, (long)(seconds * 1000), Random.Shared);
                        _ = host.InvokeScriptAsync("if(window.__ccpCutRequest==='" + token
                            + "') window.__ccpSetCutStart?.(" + (offset / 1000d).ToString(CultureInfo.InvariantCulture) + ");");
                    }
                    catch (JsonException) { }
                    catch (InvalidOperationException) { }
                }
                void OnNavigation() => CancelVideoAutoPlay();
                _cutHost = host;
                _cutMessage = OnMessage;
                _cutNavigation = OnNavigation;
                host.WebMessage += OnMessage;
                host.NavigationBeginning += OnNavigation;
            }
            await host.InvokeScriptAsync(WebHost.CarrierShim + WebHostTakeover.VideoAutoPlayScript.Replace("__CCP_CUT_REQUEST__", token));
        }

        /// <summary>Homepage of whichever site radio is selected. BambiCloud is the default, as on
        /// WPF, including the "both deselected after an external link" case.</summary>
        private string SiteHomeUrl() =>
            BrowserPage?.FindControl<RadioButton>("RbHypnoTube")?.IsChecked == true
                ? HypnoTubeHome : BambiCloudHome;

        /// <summary>The offline gate, checked FIRST by every entry point below - #867 moved it
        /// above the lazy-init branch on WPF because underneath it the first click still built a
        /// browser and loaded a page, the one thing the block exists to prevent.</summary>
        /// <param name="userInitiated">WPF toasts only for navigation the user asked for; so does
        /// this, and it picks the log level.</param>
        private static bool BrowserBlockedOffline(bool userInitiated = true)
        {
            if (!CoreSettings.Current.OfflineMode) return false;
            if (userInitiated)
            {
                Log.Information("Browser action blocked by offline mode");
                App.Notifications.Show(Loc.Get("browser_toast_offline_blocked"),
                    Helpers.NotificationType.Warning, TimeSpan.FromSeconds(6));
            }
            else Log.Debug("Browser navigation blocked by offline mode");
            return true;
        }

        /// <summary>Points the web view at a URL. A missing host (the tab is not in the tree, as in
        /// a single-view render) is a no-op that returns false, never a throw.</summary>
        private bool NavigateBrowser(string url, bool linkNavigation = false, bool autoPlayFullscreen = false, bool appDriven = false)
        {
            CancelVideoAutoPlay();
            try
            {
                var host = BrowserView;
                if (host == null) return false;
                var target = new Uri(url);
                if (BrowserPage?.PrepareBrowserNavigation() == false) return false;
                // WPF MainWindow.Browser.cs:458,730: later links waiting for init use 50%.
                host.SetBrowserZoom(host.BrowserZoomReady || (linkNavigation && host.BrowserZoom is not null) ? 0.5 : 0.75);
                if (autoPlayFullscreen && WantsVideoAutoPlay(url, host))
                {
                    _takeoverNavigationPending = true;
                    LockCardWindow.BeginWebVideoTakeover();
                    ArmVideoAutoPlay(host, url, appDriven);
                }
                if (!host.Navigate(target)) { CancelVideoAutoPlay(); return false; }   // even when equal: WPF #867, re-click goes home
                Log.Information("Browser navigated to {Host}", ConditioningControlPanel.Services.Logging.UrlLog.Host(url));
                return true;
            }
            catch (Exception ex)
            {
                CancelVideoAutoPlay();
                Log.Warning("Browser navigation failed for {Host}: {ErrorType}", ConditioningControlPanel.Services.Logging.UrlLog.Host(url), ex.GetType().Name);
                return false;
            }
        }

        // WPF BrowserService.cs:1463 applies the fit after a successful navigation.
        internal void OnBrowserHeaderFitNavigation(WebHost host, Uri url, bool success)
        {
            if (success && ConditioningControlPanel.Services.Browser.BambiCloudHeaderFit.AppliesTo(url.AbsoluteUri))
                _ = host.InvokeScriptAsync(ConditioningControlPanel.Services.Browser.BambiCloudHeaderFit.Script);
        }

        /// <summary>WPF's <c>_browser.NavigationCompleted</c> handler (MainWindow.Browser.cs:132-160),
        /// whose audio-sync injection (WPF :145-159) runs from the same NavigationFinished in
        /// MainShellWindow.BrowserAudioSync.cs (AudioSyncNavigationFinished). Forwarded by
        /// SettingsTabView from its WebHost with the LIVE url, so a link clicked inside the page
        /// is looked up too, not just the URL we asked for.</summary>
        internal void OnBrowserNavigationCompleted(Uri url)
        {
            _takeoverNavigationPending = false;
            if (BrowserPage?.FindControl<TextBlock>("TxtBrowserStatus") is { } status)
            {
                // Bound, not assigned: a local Text under {loc:Str} is undone on a language change.
                status.Bind(TextBlock.TextProperty, new global::Avalonia.Data.Binding("[label_connected_2]")
                    { Source = LocalizationManager.Instance, Mode = global::Avalonia.Data.BindingMode.OneWay });
                status.Foreground = new global::Avalonia.Media.SolidColorBrush(global::Avalonia.Media.Color.FromRgb(0, 230, 118));
            }
            TriggerCatalogueLookupForNavigation(url.AbsoluteUri);   // escaped, like CoreWebView2.Source
        }

        /// <summary>WPF MainWindow.Browser.cs:225: first load uses the mod's exact URL,
        /// not a site root.</summary>
        // Explicit Reload continues to use the selected site.
        internal void LoadInitialBrowserHome()
        {
            if (BrowserBlockedOffline()) return;
            RevealDashboardBrowser("browser-init");
            NavigateBrowser(App.Mods?.GetDefaultBrowserUrl() ?? BambiCloudHome);
        }

        private void NavigateBrowserToCurrentSiteHome()
        {
            RevealDashboardBrowser("reload");   // WPF Browser.cs:3153 / :603 (site-toggle)
            NavigateBrowser(SiteHomeUrl());
        }

        /// <summary>The site radios' one entry point. Click, not IsCheckedChanged, for the WPF
        /// reason (#867) and an Avalonia one: clicking the site you are already on must still take
        /// you home, and a programmatic IsChecked write raises IsCheckedChanged here, so a change
        /// handler would navigate behind the user's back on every sync.</summary>
        internal void BrowserSiteToggle_Click(object? sender, RoutedEventArgs e)
        {
            if (BrowserBlockedOffline()) return;
            NavigateBrowserToCurrentSiteHome();
        }

        /// <summary>Toolbar reload: back onto the selected site's homepage. The way out of a stuck
        /// page, since re-clicking an already-checked radio raises no change event.</summary>
        internal void BtnReloadBrowser_Click(object? sender, RoutedEventArgs e)
        {
            if (BrowserBlockedOffline()) return;
            NavigateBrowserToCurrentSiteHome();
        }

        /// <summary>Navigates the embedded browser and brings its tab forward. Public because
        /// the callers live elsewhere on WPF (speech-bubble links, the remote controller).</summary>
        /// <param name="autoPlayFullscreen">Requests video playback and fullscreen once the page has loaded.
        /// BambiCloud playlists take their own autoplay script.</param>
        public bool NavigateToUrlInBrowser(string url, bool autoPlayFullscreen = false, bool userInitiated = true)
        {
            if (!PrepareBrowserNavigation(url, autoPlayFullscreen, userInitiated)) { CancelVideoAutoPlay(); return false; }
            // WPF MainWindow/MainWindow.Browser.cs:487-498: HTTPS only, after the offline gate.
            // ponytail: an unavailable adapter is known immediately; no 12-second ready poll is needed.
            // The navigation may rebuild a failed adapter first (WebHost.RetryFailedConstruction).
            var navigated = NavigateBrowser(url, linkNavigation: true, autoPlayFullscreen: autoPlayFullscreen, appDriven: !userInitiated);
            if (userInitiated && BrowserView is { HasEngine: false })
            {
                // reports false with no engine; the fallback panel still names the URL
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
                    Platform.ExternalOpener.Open(url);
                return true;
            }
            return navigated;
        }

        internal async System.Threading.Tasks.Task<bool?> NavigateCompanionUrlAsync(string url)
        {
            CancelVideoAutoPlay();
            if (!PrepareBrowserNavigation(url, true, true)) return false;
            if (BrowserPage?.PrepareBrowserNavigation() == false) return false;
            var host = BrowserView;
            if (host == null) return false;
            // A companion link is a link (WPF NavigateToUrlInBrowser :729): 50% once the browser exists.
            host.SetBrowserZoom(host.BrowserZoomReady || host.BrowserZoom is not null ? 0.5 : 0.75);
            var request = _browserRequestGeneration;
            var takeover = WantsVideoAutoPlay(url, host);
            // WPF CompanionLinkLauncher.cs:48 / AvatarTubeWindow.Speech.cs:1610: claim the media session
            // as AvatarLink before navigating and release it if the embedded browser cannot take the link.
            var media = BrowserMediaSession.Shared;
            var mediaClaim = ++_browserMediaClaimGeneration;
            media.ReplaceSession(BrowserMediaSession.MediaOwner.AvatarLink, takeover: true);
            if (takeover) { _takeoverNavigationPending = true; LockCardWindow.BeginWebVideoTakeover(); }
            void ReleaseClaim()
            {
                if (takeover && request == _browserRequestGeneration) { _takeoverNavigationPending = false; LockCardWindow.EndWebVideo(); }
                if (mediaClaim == _browserMediaClaimGeneration && media.Owner == BrowserMediaSession.MediaOwner.AvatarLink)
                    media.OnMediaStopped("embedded-browser-unavailable");
            }
            bool? result;
            var issued = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            try { result = await host.NavigateWhenReadyAsync(new Uri(url)); }
            catch { ReleaseClaim(); throw; }
            if (result != true) ReleaseClaim();
            // Armed only once this request was the one that loaded: panic or a newer navigation
            // during the gate wait bumps the generation, and a refused or cancelled wait plays nothing.
            if (result == true && request == _browserRequestGeneration && WantsVideoAutoPlay(url, host))
                ArmVideoAutoPlay(host, url, since: issued);
            return result;
        }

        private bool PrepareBrowserNavigation(string url, bool autoPlayFullscreen, bool userInitiated)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            if (BrowserBlockedOffline(userInitiated)) return false;

            FocusBrowserSurface(); // WPF MainWindow.Browser.cs:331-385

            // Move the radios to match the URL, deselecting both for an external link so that
            // clicking either one afterwards navigates back to it. Safe to write: the handlers
            // above are Click-driven, so nothing here starts a second navigation.
            var lower = url.ToLowerInvariant();
            var bambi = BrowserPage?.FindControl<RadioButton>("RbBambiCloud");
            var hypno = BrowserPage?.FindControl<RadioButton>("RbHypnoTube");
            if (bambi != null) bambi.IsChecked = lower.Contains("bambicloud.com");
            if (hypno != null) hypno.IsChecked = lower.Contains("hypnotube.com");

            return true;
        }

        // ============================== the profile viewer ==============================

        /// <summary>Clears the search box and puts the "search for a user" plate back up.</summary>
        internal void BtnClearProfile_Click(object? sender, RoutedEventArgs e)
        {
            var search = ProfilePage?.FindControl<TextBox>("TxtProfileSearch");
            if (search != null) search.Text = "";
            ClearProfileViewer();
        }

        /// <summary>Takes whoever's card is up off the screen. Every line of the WPF body is
        /// presentation over controls this head carries. WPF also stops the OgBorderAnimation
        /// storyboard; here collapsing the container re-gates the loop (MainShellWindow.ProfileFx.cs
        /// listens to its IsVisible). Ends in
        /// SetProfileViewingSelf(true): nothing on screen belongs to anyone else any more, so the
        /// "back to me" chip retires and Customize and Privacy come back.</summary>
        internal void ClearProfileViewer()
        {
            try
            {
                var page = ProfilePageIfCreated;
                if (page == null) return;
                page.InvalidateProfileRequests();
                LoadProfilePicture(null);

                var wrapper = page.FindControl<Grid>("ProfileCardWrapper");
                if (wrapper != null) wrapper.IsVisible = false;
                var empty = page.FindControl<Border>("NoProfileSelected");
                if (empty != null) empty.IsVisible = true;
                var grid = page.FindControl<ItemsControl>("ProfileAchievementGrid");
                if (grid != null) grid.ItemsSource = null;
                var ogBorder = page.FindControl<Border>("OgBorderContainer");
                if (ogBorder != null) ogBorder.IsVisible = false;
                var ogBadge = page.FindControl<Border>("OgBannerBadge");
                if (ogBadge != null) ogBadge.IsVisible = false;
                var patreon = page.FindControl<Image>("ProfilePatreonTierBadge");
                if (patreon != null) patreon.IsVisible = false;

                var badge = page.FindControl<Image>("ProfilePatreonBadge");
                if (badge != null) badge.IsVisible = false;
                var banner = page.FindControl<Border>("ProfilePatreonTierBanner");
                if (banner != null) banner.IsVisible = false;
                SetProfileViewingSelf(true);
            }
            catch (Exception ex) { Log.Debug("ClearProfileViewer: {E}", ex.Message); }
        }

        /// <summary>WPF MainWindow.Browser.cs:1677 BtnChangeDisplayName_Click; the request goes through CoreAccount.</summary>
        internal async System.Threading.Tasks.Task ChangeDisplayNameAsync()
        {
            var button = ProfilePage?.FindControl<Button>("BtnChangeDisplayName");
            try
            {
                var s = CoreSettings.Current;
                var stillCurrent = Platform.AccountSeed.CaptureSession();
                var currentName = s.UserDisplayName ?? "";
                var dialog = new Dialogs.DisplayNameDialog(isChangeName: true, currentName: currentName);
                if (await dialog.ShowDialogSafe<bool?>(this) != true) return;   // a hidden panel still gets the ask (OwnedDialog)

                if (!stillCurrent()) return;
                var newName = dialog.DisplayName;
                if (string.Equals(newName, currentName, StringComparison.Ordinal)) return;

                if (button != null) button.IsEnabled = false;
                var (success, error, resultName) = await CoreAccount.ChangeDisplayNameAsync(newName);
                if (!stillCurrent()) return;
                if (success && resultName != null)
                {
                    s.UserDisplayName = resultName;
                    CoreSettings.Save();
                    var name = ProfilePageIfCreated?.FindControl<TextBlock>("TxtProfileViewerName");
                    if (_profileViewingSelf)
                    {
                        if (name != null) name.Text = resultName;
                        ApplyOwnProfileWardrobe();
                    }
                    UpdateQuickLoginUI();
                }
                else
                    await MessageDialog.ShowAsync(this, Loc.Get("title_name_change_failed"), error ?? Loc.Get("msg_failed_to_change_display_name"), MessageIcon.Warning);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Error changing display name");
                await MessageDialog.ShowAsync(this, Loc.Get("label_error"), Loc.Get("msg_error_changing_name"), MessageIcon.Error);
            }
            finally
            {
                if (button != null) button.IsEnabled = true;
            }
        }

        /// <summary>WPF MainWindow.Browser.cs:1730 BtnDeleteProfile_Click: type DELETE, delete server-side, then a
        /// full sign-out that pushes nothing and wipes the quest file (AccountSeed.Logout(accountDeleted: true)).</summary>
        internal async System.Threading.Tasks.Task DeleteProfileAsync()
        {
            // WPF MainWindow.Browser.cs:1826-1828: both doors (Profile bin, Settings > Data) are off during the request.
            Button?[] doors = { ProfilePageIfCreated?.FindControl<Button>("BtnDeleteProfile"), AppSettingsPageIfCreated?.SectionData.BtnDeleteAccount };
            try
            {
                // ShowDialogSafe: a hidden or lost owner still gets the ask, and a close without DELETE is No.
                var stillCurrent = Platform.AccountSeed.CaptureSession();
                var account = CoreAccount.UnifiedUserId ?? CoreSettings.Current.UnifiedId;
                if (await new Dialogs.DisplayNameDialog("delete").ShowDialogSafe<bool?>(this) != true || !stillCurrent()) return;

                foreach (var d in doors) if (d != null) d.IsEnabled = false;
                var (success, error) = await CoreAccount.DeleteAccountAsync();
                if (!stillCurrent())
                {
                    if (success && !string.IsNullOrEmpty(account)) Platform.ProfileEquipSync.DeleteShelf(account);
                    return;
                }
                if (success)
                {
                    await Platform.AccountSeed.Logout(accountDeleted: true);
                    UpdateQuickLoginUI(accountChanged: true);
                    ClearProfileViewer();
                    await MessageDialog.ShowAsync(this, Loc.Get("title_profile_deleted"), Loc.Get("msg_profile_deleted"), MessageIcon.Information);
                }
                else
                    await MessageDialog.ShowAsync(this, Loc.Get("title_deletion_failed"), error ?? Loc.Get("msg_failed_to_delete_profile"), MessageIcon.Warning);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Error deleting profile");
                await MessageDialog.ShowAsync(this, Loc.Get("label_error"), Loc.Get("msg_error_deleting_profile"), MessageIcon.Error);
            }
            finally
            {
                foreach (var d in doors) if (d != null) d.IsEnabled = true;
            }
        }
    }
}
