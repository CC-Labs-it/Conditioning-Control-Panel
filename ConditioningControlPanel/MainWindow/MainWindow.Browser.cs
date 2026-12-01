using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ConditioningControlPanel.Services.Logging;
using Rectangle = System.Windows.Shapes.Rectangle;
using NAudio.Wave;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Helpers;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel
{
    // Browser tab: embedded WebView2 browser, popout/fullscreen, and Profile Viewer (nested).
    public partial class MainWindow
    {
        #region Browser

        // True only while InitializeBrowserAsync is between its first await and completion.
        // Re-entering there would tear down the browser it is still building.
        private bool _browserInitializing;

        // True between "CreateBrowserAsync handed back a control" and BrowserReady/BrowserInitFailed,
        // i.e. while CoreWebView2 is still coming up in WebView_Loaded. During that window the
        // browser legitimately fails the readiness check without being wedged — tearing it down
        // there would kill an initialization that is still in flight.
        private bool _browserCorePending;
        private int _browserRequestGeneration;
        private bool _browserStoppedDuringInit;

        private async System.Threading.Tasks.Task InitializeBrowserAsync(string? overrideStartUrl = null)
        {
            // Anything that brings the browser up wants it on screen, so a folded card opens here
            // once rather than at each of the six callers.
            RevealDashboardBrowser("browser-init");

            if (_browserInitialized || _browserInitializing) return;

            // A browser whose CoreWebView2 never came up leaves the flag cleared but the dead
            // control still parented (embedded container or pop-out). Drop it before building a
            // replacement, otherwise two WebView2s stack up and the visible one is the dead one.
            if (_browser != null) TearDownBrowserForReinit("stale browser before re-init");

            _browserInitializing = true;
            try
            {
                SettingsTab.TxtBrowserStatus.Text = Loc.Get("label_loading");
                SettingsTab.TxtBrowserStatus.Foreground = FindResource("PinkBrush") as SolidColorBrush;
                SettingsTab.BrowserLoadingText.Text = Loc.Get("label_initializing_webview2");

                // If a previous BrowserService was disposed but the bridge
                // survived, it's still subscribed to the dead service's events
                // and pointing at a dead WebView. Drop it so the BrowserReady
                // handler below re-creates a bridge wired to the new service.
                if (App.BrowserEnhanceBridge != null)
                {
                    try { App.BrowserEnhanceBridge.MatchChanged -= OnBrowserEnhanceMatchChanged; } catch { }
                    try { App.BrowserEnhanceBridge.Dispose(); } catch { }
                    App.BrowserEnhanceBridge = null;
                }

                _browser = new BrowserService();

                // Arm the audio-sync vibe track if the device is connected AFTER the user
                // is already sitting on a HypnoTube page (the natural "open video, then turn
                // the toy on" order). Nav-time injection only fires when already connected, so
                // without this the track would silently never start for that ordering.
                HookHapticAudioSyncRearm();

                _browser.BrowserReady += (s, e) =>
                {
                    Dispatcher.Invoke(() =>
                    {
                        _browserCorePending = false;
                        if (_browserStoppedDuringInit)
                        {
                            _browserStoppedDuringInit = false;
                            NavigateBrowserToCurrentSiteHome();
                            RevealBrowserForRemoteVideo(false);
                        }
                        SettingsTab.TxtBrowserStatus.Text = Loc.Get("label_connected_2");
                        SettingsTab.TxtBrowserStatus.Foreground = new SolidColorBrush(Color.FromRgb(0, 230, 118)); // Green

                        // Now that CoreWebView2 is ready, attach message handler for video end notifications
                        if (_browser?.WebView?.CoreWebView2 != null)
                        {
                            _browser.WebView.CoreWebView2.WebMessageReceived += OnBrowserWebMessageReceived;
                            // Same handler for subframe messages — iframe-hosted players post to
                            // the frame's event, not the top-level one.
                            _browser.FrameWebMessageReceived += OnBrowserWebMessageReceived;
                            App.Logger?.Information("Browser WebMessageReceived handler attached (top-level + frames)");
                        }

                        // Phase 9: wire Deeper auto-discovery onto the WebView.
                        // Discovery is a separate listener so it doesn't interfere
                        // with audio-sync injection above. Bound/Unbound events
                        // drive the inline badge in the browser status row.
                        if (_browser?.WebView != null)
                        {
                            App.DeeperBrowserDiscovery?.Attach(_browser.WebView);
                            if (App.DeeperBrowserDiscovery != null)
                            {
                                // The service outlives the BrowserService, so a re-init would
                                // stack a second copy of these handlers on the same instance.
                                App.DeeperBrowserDiscovery.Bound -= OnDeeperBrowserBound;
                                App.DeeperBrowserDiscovery.Unbound -= OnDeeperBrowserUnbound;
                                App.DeeperBrowserDiscovery.Bound += OnDeeperBrowserBound;
                                App.DeeperBrowserDiscovery.Unbound += OnDeeperBrowserUnbound;
                            }
                        }

                        // Browser Enhancement Bridge: when the user navigates to
                        // a URL we have a saved enhancement for, drive effects on
                        // top of the browser. Toggle ON/OFF via the toolbar.
                        if (_browser?.WebView != null && App.BrowserEnhanceBridge == null)
                        {
                            App.BrowserEnhanceBridge = new Services.Deeper.BrowserEnhancementBridge(_browser.WebView, _browser);
                            App.BrowserEnhanceBridge.MatchChanged += OnBrowserEnhanceMatchChanged;
                        }
                    });
                };
                
                _browser.NavigationCompleted += (s, url) =>
                {
                    Dispatcher.Invoke(async () =>
                    {
                        SettingsTab.TxtBrowserStatus.Text = Loc.Get("label_connected_2");
                        SettingsTab.TxtBrowserStatus.Foreground = new SolidColorBrush(Color.FromRgb(0, 230, 118)); // Green

                        // Inject audio sync script when navigating to video sites
                        var audioSyncEnabled = App.Settings.Current.Haptics.AudioSync.Enabled;
                        var hapticsConnected = App.Haptics?.IsConnected == true;
                        var isHypnotube = url.Contains("hypnotube", StringComparison.OrdinalIgnoreCase);

                        App.Logger?.Information("AudioSync check: Enabled={Enabled}, HapticsConnected={Connected}, IsHypnotube={IsHT}, Host={Host}",
                            audioSyncEnabled, hapticsConnected, isHypnotube, UrlLog.Host(url));

                        if (audioSyncEnabled && hapticsConnected && isHypnotube)
                        {
                            App.Logger?.Information("AudioSync: Injecting script for HypnoTube page");
                            await _browser.InjectAudioSyncScriptAsync();
                        }

                        // W3 Piece 1 — fire a catalogue lookup for HT video URLs.
                        // Fully async, fire-and-forget; doesn't block navigation
                        // or anything else. Eligibility is re-checked inside the
                        // service so a non-HT URL just returns InvalidUrl
                        // without hitting the network.
                        TriggerCatalogueLookupForNavigation(url);
                    });
                };

                // Never switch inside the WebView2 callback itself (#1565 #1596): record the wish
                // and let the dispatcher apply it once the event has returned.
                _browser.FullscreenChanged += (s, isFullscreen) => RequestBrowserFullscreen(isFullscreen);

                // Chromium render/browser process crash. Tear down so the next
                // BrowserSiteToggle click lazy-reinits instead of throwing
                // InvalidOperationException at the user.
                _browser.BrowserProcessFailed += (s, e) =>
                {
                    Dispatcher.Invoke(() =>
                    {
                        try
                        {
                            var dead = _browser?.WebView;
                            if (dead != null) SettingsTab.BrowserContainer.Children.Remove(dead);
                            try { (_browser as IDisposable)?.Dispose(); } catch { }
                        }
                        catch (Exception ex) { App.Logger?.Debug("Browser teardown after ProcessFailed: {Error}", ex.Message); }
                        _browser = null;
                        _browserInitialized = false;
                        _browserCorePending = false;
                        SettingsTab.BrowserLoadingText.Visibility = Visibility.Visible;
                        SettingsTab.BrowserLoadingText.Text = "Browser crashed - click a site to restart";
                        SettingsTab.TxtBrowserStatus.Text = "Disconnected";
                        SettingsTab.TxtBrowserStatus.Foreground = new SolidColorBrush(Color.FromRgb(230, 80, 80));
                    });
                };

                // CoreWebView2 never came up. _browserInitialized is set the moment
                // CreateBrowserAsync hands back the control — i.e. before this can fire — so
                // without clearing it here the flag latches true over a dead browser and every
                // later Navigate is silently dropped for the process lifetime (#760).
                _browser.BrowserInitFailed += (s, reason) =>
                {
                    Dispatcher.Invoke(() =>
                    {
                        App.Logger?.Warning("Browser init failed ({Reason}) - marking browser not ready", reason);
                        _browserInitialized = false;
                        _browserCorePending = false;
                        SettingsTab.BrowserLoadingText.Visibility = Visibility.Visible;
                        SettingsTab.BrowserLoadingText.Text = "Browser failed to start - click a site to retry";
                        SettingsTab.TxtBrowserStatus.Text = Loc.Get("label_error_2");
                        SettingsTab.TxtBrowserStatus.Foreground = new SolidColorBrush(Color.FromRgb(255, 107, 107));
                    });
                };

                SettingsTab.BrowserLoadingText.Text = Loc.Get("label_creating_browser");

                // Navigate directly to the requested URL when lazy-init was triggered by
                // a speech-bubble link click. Otherwise fall back to the mod-appropriate
                // default site. The WebView2's _pendingUrl is the FIRST page Chromium
                // navigates to once CoreWebView2 finishes initializing — if we don't pass
                // the user's URL here, a subsequent Navigate would race the default-URL
                // load and get silently dropped.
                var startUrl = overrideStartUrl ?? App.Mods?.GetDefaultBrowserUrl() ?? "https://bambicloud.com/";
                var webView = await _browser.CreateBrowserAsync(startUrl);

                if (webView != null)
                {
                    SettingsTab.BrowserLoadingText.Visibility = Visibility.Collapsed;
                    SettingsTab.BrowserContainer.Children.Add(webView);
                    _browserInitialized = true;
                    _browserCorePending = true;   // cleared by BrowserReady / BrowserInitFailed
                    SyncBrowserMuteIcon();

                    // Note: WebMessageReceived handler is attached in BrowserReady event
                    // because CoreWebView2 isn't ready until then

                    App.Logger?.Information("Browser initialized - {Site} loaded", startUrl);
                }
                else
                {
                    var errorMsg = Loc.Get("msg_webview2_returned_null");
                    SettingsTab.BrowserLoadingText.Text = Loc.GetF("label_0_n_ninstall_webview2_runtime_ngo_microsoft_c", errorMsg);
                    SettingsTab.TxtBrowserStatus.Text = Loc.Get("label_error_2");
                    SettingsTab.TxtBrowserStatus.Foreground = new SolidColorBrush(Color.FromRgb(255, 107, 107));
                    MessageBox.Show(errorMsg, Loc.Get("title_browser_error"), MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            catch (InvalidOperationException invEx)
            {
                SettingsTab.BrowserLoadingText.Text = $"❌ {invEx.Message}";
                SettingsTab.TxtBrowserStatus.Text = Loc.Get("label_not_installed");
                SettingsTab.TxtBrowserStatus.Foreground = new SolidColorBrush(Color.FromRgb(255, 107, 107));
                MessageBox.Show(invEx.Message, Loc.Get("title_webview2_not_installed"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (System.Runtime.InteropServices.COMException comEx)
            {
                var errorMsg = Loc.GetF("msg_webview2_com_error_0_1", comEx.Message, comEx.HResult);
                SettingsTab.BrowserLoadingText.Text = Loc.Get("label_com_error_install_webview2");
                SettingsTab.TxtBrowserStatus.Text = Loc.Get("label_com_error");
                SettingsTab.TxtBrowserStatus.Foreground = new SolidColorBrush(Color.FromRgb(255, 107, 107));
                MessageBox.Show(errorMsg, Loc.Get("title_webview2_error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch (System.DllNotFoundException dllEx)
            {
                var errorMsg = Loc.GetF("msg_webview2_dll_not_found_0", dllEx.Message);
                SettingsTab.BrowserLoadingText.Text = Loc.Get("label_missing_dll_install_webview2");
                SettingsTab.TxtBrowserStatus.Text = Loc.Get("label_missing_dll");
                SettingsTab.TxtBrowserStatus.Foreground = new SolidColorBrush(Color.FromRgb(255, 107, 107));
                MessageBox.Show(errorMsg, Loc.Get("title_missing_dll"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch (Exception ex)
            {
                var stack = ex.StackTrace;
                var errorMsg = $"Browser Error:\n\nType: {ex.GetType().Name}\n\nMessage: {ex.Message}\n\nStack: {(stack != null ? stack.Substring(0, Math.Min(500, stack.Length)) : "(none)")}";
                SettingsTab.BrowserLoadingText.Text = $"❌ {ex.GetType().Name}\n{ex.Message}";
                SettingsTab.TxtBrowserStatus.Text = Loc.Get("label_error_2");
                SettingsTab.TxtBrowserStatus.Foreground = new SolidColorBrush(Color.FromRgb(255, 107, 107));
                MessageBox.Show(errorMsg, Loc.Get("title_browser_error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _browserInitializing = false;
            }
        }

        internal async void BrowserLoadingText_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            await InitializeBrowserAsync();
        }

        /// <summary>
        /// Drops a browser that can no longer navigate (CoreWebView2 never came up, or died)
        /// so the next lazy-init builds a fresh one. Mirrors the BrowserProcessFailed teardown.
        /// </summary>
        private void TearDownBrowserForReinit(string reason)
        {
            App.Logger?.Warning("Tearing down browser for re-init: {Reason}", reason);

            var dead = _browser;
            var deadView = _browser?.WebView;

            // Clear the fields FIRST: closing the pop-out below runs its Closed handler, which
            // re-parents _browser.WebView back into the embedded container if it still sees one.
            _browser = null;
            _browserInitialized = false;
            _browserCorePending = false;

            try
            {
                if (deadView != null && SettingsTab.BrowserContainer.Children.Contains(deadView))
                    SettingsTab.BrowserContainer.Children.Remove(deadView);

                if (_browserPopoutWindow != null)
                {
                    _browserPopoutWindow.Content = null;
                    _browserPopoutWindow.Close();
                }
            }
            catch (Exception ex) { App.Logger?.Debug("Browser teardown before re-init: {Error}", ex.Message); }

            try { (dead as IDisposable)?.Dispose(); } catch { }
        }

        /// <summary>
        /// Brings whichever surface actually hosts the WebView to the front. When the browser is
        /// popped out, activating MainWindow buries the pop-out the page loads into behind it,
        /// which looks exactly like "the link did nothing" (#760).
        /// </summary>
        private void FocusBrowserSurface()
        {
            if (_browserPopoutWindow != null)
            {
                try
                {
                    if (_browserPopoutWindow.WindowState == WindowState.Minimized)
                        _browserPopoutWindow.WindowState = WindowState.Normal;
                    _browserPopoutWindow.Activate();
                    _browserPopoutWindow.Focus();
                }
                catch (Exception ex) { App.Logger?.Debug("Failed to focus browser pop-out: {Error}", ex.Message); }
                return;
            }

            // MainWindow itself may be away: TRAY-HIDDEN (Window.Hide(), via MinimizeToTrayForChaos
            // when an Arcademy class or a DtRH descent takes the screen) or minimized (Graded
            // Intake's duck). Activate()/Focus() are no-ops on both, so without this the page loads
            // into a surface the user can never see and the navigation reads as "nothing happened"
            // (ccp-bugs#1138).
            RestoreWindowForBrowserSurface();
            ShowTab("settings");
            // The card may be folded shut (AppSettings.DashboardBrowserCollapsed, on by default).
            // Bringing the surface forward and leaving the page behind a closed card is the same
            // "nothing happened" this method exists to prevent, so the fold opens too. A reveal
            // never writes the preference - see MainWindow.DashboardFold.cs.
            RevealDashboardBrowser("focus-surface");
            Activate();
            Focus();
        }

        /// <summary>
        /// Brings the control panel itself back before we try to focus the embedded browser.
        /// Tray-tucked (Hide()) and minimized are both states in which Activate() does nothing at
        /// all, so a navigation into the embedded browser would stay invisible for as long as the
        /// window stayed away - which for a remote-control command means "until someone happens to
        /// restore the window", i.e. long after the controller has given up.
        /// </summary>
        private void RestoreWindowForBrowserSurface()
        {
            try
            {
                if (!IsVisible)
                {
                    App.Logger?.Information("Browser surface requested while the control panel was tray-hidden - restoring it");
                    RestoreFromTrayForRemote();   // TrayIconService.ShowWindow(): Show + Normal + on-screen repair
                    return;
                }
                if (WindowState == WindowState.Minimized)
                {
                    App.Logger?.Information("Browser surface requested while the control panel was minimized - restoring it");
                    WindowState = WindowState.Normal;
                }
            }
            catch (Exception ex) { App.Logger?.Debug("RestoreWindowForBrowserSurface failed: {Error}", ex.Message); }
        }

        private async System.Threading.Tasks.Task InitAndNavigateAsync(string url, bool autoPlayFullscreen)
        {
            var request = _browserRequestGeneration;
            // Pass the user's URL as the WebView2 start URL so initialization navigates
            // directly to it. Calling _browser.Navigate(url) right after init silently
            // dropped the call — BrowserService's _isInitialized only flips true inside
            // WebView_Loaded (which runs after we'd return), so the request never reached
            // CoreWebView2 and the start-URL load (BambiCloud) stuck.
            await InitializeBrowserAsync(url);
            if (request != _browserRequestGeneration) return;
            if (!_browserInitialized || _browser == null)
            {
                // Init failed, and the synchronous caller already returned true — nothing else
                // will retry, so hand the link to the system browser rather than eat it (#760).
                OpenUrlExternallyAfterBrowserFailure(url);
                return;
            }

            // Sync the radio button to the URL we just initialized to so the toggle UI
            // matches the page. No suppression flag needed since #867: the toggle handler
            // runs on Click, so moving the selection in code navigates nothing.
            var lowerUrl = url.ToLowerInvariant();
            if (lowerUrl.Contains("bambicloud.com"))
            {
                SettingsTab.RbBambiCloud.IsChecked = true;
            }
            else if (lowerUrl.Contains("hypnotube.com"))
            {
                SettingsTab.RbHypnoTube.IsChecked = true;
            }
            else
            {
                // External URL — neither site is current, so show neither as selected.
                SettingsTab.RbBambiCloud.IsChecked = false;
                SettingsTab.RbHypnoTube.IsChecked = false;
            }

            _browser.ZoomFactor = 0.5;

            // Wire one-shot autoplay handler. BrowserService raises NavigationCompleted
            // for the start-URL load, so this catches it without us having to issue a
            // second Navigate. BambiCloud playlists need a different injection (audio,
            // no <video> element) — mirror the branch in NavigateToUrlInBrowser so the
            // first-ever click on a playlist link auto-plays just like subsequent ones.
            if (autoPlayFullscreen)
            {
                if (lowerUrl.Contains("bambicloud.com/playlist/"))
                {
                    void OnNavCompleted(object? s, string completedUrl)
                    {
                        _browser.NavigationCompleted -= OnNavCompleted;
                        if (request == _browserRequestGeneration) _ = AutoPlayBambiCloudPlaylistAsync(request);
                    }
                    _browser.NavigationCompleted += OnNavCompleted;
                }
                else
                {
                    ArmVideoAutoPlay();
                }
            }

            // Bring the surface hosting the browser forward (embedded tab or pop-out window)
            FocusBrowserSurface();
        }

        /// <summary>
        /// Defers a navigation until an in-flight CoreWebView2 bring-up finishes. Bounded: a
        /// bring-up that never completes falls through to the external browser rather than
        /// swallowing the click. Continuations resume on the dispatcher (UI thread).
        /// </summary>
        private async System.Threading.Tasks.Task NavigateWhenBrowserReadyAsync(string url, bool autoPlayFullscreen, bool userInitiated)
        {
            var request = _browserRequestGeneration;
            // Surface the browser while it finishes coming up, exactly as the ready path does —
            // otherwise the click looks ignored for as long as the bring-up takes.
            FocusBrowserSurface();

            for (int i = 0; i < 60 && _browserCorePending; i++)
            {
                await Task.Delay(250);
                if (request != _browserRequestGeneration) return;
            }

            if (_browser?.IsInitialized == true && _browser.WebView?.CoreWebView2 != null)
            {
                // Carry userInitiated across the wait: offline mode can be switched on during the
                // bring-up, and the re-entry decides the toast all over again.
                NavigateToUrlInBrowser(url, autoPlayFullscreen, userInitiated);
                return;
            }

            App.Logger?.Warning("Browser never finished initializing - opening externally: {Host}", UrlLog.Host(url));
            OpenUrlExternallyAfterBrowserFailure(url);
        }

        /// <summary>
        /// Last-resort escape hatch when the embedded browser cannot be brought up: open the
        /// link in the system browser (HTTPS only) so the click isn't silently swallowed.
        /// </summary>
        private void OpenUrlExternallyAfterBrowserFailure(string url)
        {
            try
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return;
                App.Logger?.Warning("Embedded browser init failed, opening externally: {Host}", UrlLog.Host(url));
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                App.Logger?.Warning(ex, "Failed to open URL externally: {Host}", UrlLog.Host(url));
            }
        }

        /// <summary>
        /// #867 — offline mode used to swallow every browser action without a word, so the site
        /// buttons, Pop Out and Reload all read as broken. Say what happened instead. Warning,
        /// not Error: the user asked for offline mode, this is the setting doing its job.
        /// </summary>
        private void NotifyBrowserBlockedOffline()
        {
            App.Logger?.Debug("Browser action blocked by offline mode");
            App.Notifications?.Show(Loc.Get("browser_toast_offline_blocked"),
                NotificationType.Warning, TimeSpan.FromSeconds(6));
        }

        /// <summary>
        /// True when the embedded browser is live and actually sitting on BambiCloud or HypnoTube.
        /// That is the state in which the site radios are a READOUT of the page rather than a
        /// preference, so moving them behind the user's back would make the UI lie.
        /// </summary>
        private bool IsBrowserShowingKnownSite()
        {
            try
            {
                if (!_browserInitialized || _browser == null) return false;
                var current = _browser.GetCurrentUrl();
                if (string.IsNullOrEmpty(current)) return false;
                return current.Contains("bambicloud.com", StringComparison.OrdinalIgnoreCase)
                    || current.Contains("hypnotube.com", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                // Touching a crashed WebView2 throws. Unknown page = safe to sync.
                return false;
            }
        }

        /// <summary>
        /// #867 — points the site radios at the active mod's own site. A mod switch could leave
        /// the selection on a site the new mod does not even show, or (after an external link
        /// deselected both) on nothing at all, and the radios are the browser's only site UI.
        /// </summary>
        /// <param name="navigateIfChanged">
        /// False (the default) keeps this selection-only, for callers that issue their own
        /// navigation right after — a mod switch loads the mod's default URL itself, and a second
        /// navigate from here would race it. True is for the caller that has no navigation of its
        /// own (the "show BambiCloud everywhere" override being switched off while BambiCloud is
        /// the page on screen): without it the radio says HypnoTube over a live BambiCloud page.
        /// </param>
        internal void SyncSiteRadiosToActiveMod(bool navigateIfChanged = false)
        {
            try
            {
                if (SettingsTab?.RbBambiCloud == null || SettingsTab.RbHypnoTube == null) return;

                // ShowBambiCloudOption only says whether the button is OFFERED; the mod's own
                // default URL says which site it uses. A mod that does not use BambiCloud must
                // land on HypnoTube even when the "show everywhere" override reveals the button.
                var modWantsBambiCloud = App.Mods?.ShowBambiCloudOption() ?? true;

                // Never re-point the radios away from a page that is already on screen. Once the
                // browser is on one of the two sites the radios report WHERE YOU ARE - both the
                // user and RefreshBrowserLoadingText read them that way - so syncing a mod switch
                // onto them would claim BambiCloud over a live HypnoTube page. The single
                // exception is this sync's original purpose: a mod that HIDES BambiCloud may not
                // be left sitting on it, and those callers navigate away immediately.
                if (modWantsBambiCloud && IsBrowserShowingKnownSite()) return;

                var defaultUrl = App.Mods?.GetDefaultBrowserUrl() ?? "https://bambicloud.com/";
                var onBambiCloud = modWantsBambiCloud
                    && defaultUrl.Contains("bambicloud.com", StringComparison.OrdinalIgnoreCase);

                var target = onBambiCloud ? SettingsTab.RbBambiCloud : SettingsTab.RbHypnoTube;
                var moved = target.IsChecked != true; // also true when an external link left both off
                target.IsChecked = true;

                // Offline mode is deliberately excluded: the browser has been parked on a blank
                // page, and navigating it back to a site here would walk straight through the
                // setting the user turned on.
                if (moved && navigateIfChanged && App.Settings?.Current?.OfflineMode != true)
                    NavigateBrowserToCurrentSiteHome();
            }
            catch (Exception ex) { App.Logger?.Debug("SyncSiteRadiosToActiveMod: {Error}", ex.Message); }
        }

        /// <summary>
        /// #867 — the site radios' one entry point. Wired to Click rather than Checked so a
        /// second click on the site you are already on still takes you back to its homepage,
        /// and so code that moves the selection (mod switch, external-link sync) does not
        /// navigate behind the user's back.
        /// </summary>
        internal async void BrowserSiteToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_isLoading) return; // Don't auto-load browser during XAML init

            // Offline mode is checked FIRST. It used to sit below the lazy-init branch, so the
            // very first click in offline mode still built a WebView2 and loaded the homepage -
            // the one case the block exists to prevent. Say so instead of dying quietly (#867).
            if (App.Settings?.Current?.OfflineMode == true)
            {
                NotifyBrowserBlockedOffline();
                return;
            }

            // Lazy-load browser on first toggle interaction. Pass the URL
            // matching the radio button the user just clicked — without an
            // override, InitializeBrowserAsync defaults to BambiCloud and the
            // first HT click would land on BC, forcing the user to bounce
            // BC→HT to actually get to HT.
            if (!_browserInitialized)
            {
                var initialUrl = SettingsTab.RbHypnoTube?.IsChecked == true
                    ? "https://hypnotube.com/"
                    : "https://bambicloud.com/";
                await InitializeBrowserAsync(initialUrl);
                return;
            }
            if (_browser == null) return;

            RevealDashboardBrowser("site-toggle");

            var isBambiCloud = SettingsTab.RbBambiCloud.IsChecked == true;
            var url = isBambiCloud
                ? "https://bambicloud.com/"
                : "https://hypnotube.com/";

            // Any property/method touching the WebView2 throws InvalidOperationException
            // if the underlying browser process has crashed. Tear down and lazy-reinit
            // on the next toggle rather than propagating the crash.
            try
            {
                _browser.ZoomFactor = 0.5;
                _browser.Navigate(url);
                App.Logger?.Information("Browser navigated to {Site} (zoom: 50%)",
                    isBambiCloud ? "BambiCloud" : "HypnoTube");
            }
            catch (InvalidOperationException ex)
            {
                App.Logger?.Warning(ex, "WebView2 unusable (browser process likely crashed) - resetting for next toggle");
                try { (_browser as IDisposable)?.Dispose(); } catch { }
                _browser = null;
                _browserInitialized = false;
            }
        }

        /// <summary>
        /// Navigates to a URL in the embedded browser, automatically selecting the correct tab.
        /// Called by speech bubble links in AvatarTubeWindow.
        /// </summary>
        /// <param name="url">The URL to navigate to</param>
        /// <param name="autoPlayFullscreen">If true, auto-plays video and requests fullscreen on the video element</param>
        /// <param name="userInitiated">
        /// True when the navigation traces back to something the user just clicked (a speech-bubble
        /// link, a companion link, a remote controller's explicit command) - those deserve the
        /// offline toast, because otherwise the click reads as broken. False for navigation the app
        /// decides on its own (Autonomy's fullscreen web video, a Chaos effect payload): the user
        /// did not ask, so a toast there is just offline mode nagging in the background.
        /// </param>
        /// <returns>True if navigation was initiated, false if browser unavailable</returns>
        public bool NavigateToUrlInBrowser(string url, bool autoPlayFullscreen = false, bool userInitiated = true)
        {
            var request = ++_browserRequestGeneration;
            _browserStoppedDuringInit = false;
            // Block navigation in offline mode.
            if (App.Settings?.Current?.OfflineMode == true)
            {
                App.Logger?.Debug("Browser navigation blocked in offline mode: {Host}", UrlLog.Host(url));
                if (userInitiated) NotifyBrowserBlockedOffline();
                return false;
            }

            // Lazy-load browser if it isn't REALLY ready. _browserInitialized only means
            // CreateBrowserAsync handed back a control — it is set before CoreWebView2 exists, so
            // it stays true over a browser whose init failed and every Navigate is then dropped in
            // silence for the process lifetime (#760). Consult the service's own state too and
            // re-init on mismatch so a wedged browser self-heals on the next click.
            var browserReady = _browserInitialized && _browser != null
                && _browser.IsInitialized && _browser.WebView?.CoreWebView2 != null;

            if (!browserReady)
            {
                if (_browserInitialized && _browserCorePending && _browser != null)
                {
                    // Not wedged - CoreWebView2 is simply still coming up (_browserInitialized is
                    // set the moment CreateBrowserAsync returns, BrowserReady only fires once
                    // WebView_Loaded finishes). Re-initializing here would tear down an init that
                    // is still in flight, so wait it out and navigate when it lands.
                    _ = NavigateWhenBrowserReadyAsync(url, autoPlayFullscreen, userInitiated);
                    return true;
                }
                if (_browserInitialized)
                {
                    App.Logger?.Warning("Browser flagged ready but is not usable (service init={Init}, core={HasCore}) - re-initializing for {Host}",
                        _browser?.IsInitialized == true, _browser?.WebView?.CoreWebView2 != null, UrlLog.Host(url));
                    _browserInitialized = false; // let InitializeBrowserAsync tear down and rebuild
                }
                _ = InitAndNavigateAsync(url, autoPlayFullscreen);
                return true; // Navigation will happen after init completes
            }

            if (_browser == null)
            {
                App.Logger?.Warning("Browser not available for navigation: {Host}", UrlLog.Host(url));
                return false;
            }

            try
            {
                // Bring the surface hosting the browser forward (embedded tab or pop-out window)
                FocusBrowserSurface();

                var lowerUrl = url.ToLowerInvariant();

                // Switch to correct site tab based on URL. Since #867 the toggle handler runs on
                // Click, so setting the selection here cannot kick off a second navigation and
                // needs no suppression flag.
                if (lowerUrl.Contains("bambicloud.com") && SettingsTab.RbBambiCloud.IsChecked != true)
                {
                    SettingsTab.RbBambiCloud.IsChecked = true;
                }
                else if (lowerUrl.Contains("hypnotube.com") && SettingsTab.RbHypnoTube.IsChecked != true)
                {
                    SettingsTab.RbHypnoTube.IsChecked = true;
                }
                else if (!lowerUrl.Contains("bambicloud.com") && !lowerUrl.Contains("hypnotube.com"))
                {
                    // External URL — neither site is current, so deselect both. Clicking either
                    // one afterwards navigates back to it.
                    SettingsTab.RbBambiCloud.IsChecked = false;
                    SettingsTab.RbHypnoTube.IsChecked = false;
                }

                _browser.ZoomFactor = 0.5;

                // If auto-play fullscreen requested, set up handler for when navigation completes.
                // BambiCloud playlists are audio (no <video> element, no fullscreen) — they need a
                // different injection that clicks the playlist's main play button.
                EventHandler<Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs>? navCompletedHandler = null;
                Action? disarmVideoAutoPlay = null;
                if (autoPlayFullscreen && _browser.WebView?.CoreWebView2 != null)
                {
                    if (lowerUrl.Contains("bambicloud.com/playlist/"))
                    {
                        void OnNavigationCompleted(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs e)
                        {
                            _browser.WebView.CoreWebView2.NavigationCompleted -= OnNavigationCompleted;
                            if (e.IsSuccess && request == _browserRequestGeneration)
                                _ = AutoPlayBambiCloudPlaylistAsync(request);
                        }

                        navCompletedHandler = OnNavigationCompleted;
                        _browser.WebView.CoreWebView2.NavigationCompleted += navCompletedHandler;
                    }
                    else
                    {
                        disarmVideoAutoPlay = ArmVideoAutoPlay();
                    }
                }
                else if (autoPlayFullscreen)
                {
                    App.Logger?.Warning("Auto-play/fullscreen requested but CoreWebView2 is null - takeover skipped: {Host}", UrlLog.Host(url));
                }

                // Navigate. A dropped Navigate must surface as failure: reporting success here is
                // what skipped the caller's external-browser fallback and made the click look
                // like it did nothing at all (#760).
                if (!_browser.Navigate(url))
                {
                    if (navCompletedHandler != null && _browser.WebView?.CoreWebView2 != null)
                        _browser.WebView.CoreWebView2.NavigationCompleted -= navCompletedHandler;
                    disarmVideoAutoPlay?.Invoke();

                    App.Logger?.Warning("Speech link navigation dropped by browser service: {Host}", UrlLog.Host(url));
                    return false;
                }

                App.Logger?.Information("Speech link navigated to {Host} (Site: {Site}, AutoPlay: {AutoPlay})",
                    UrlLog.Host(url), lowerUrl.Contains("bambicloud") ? "BambiCloud" : "HypnoTube", autoPlayFullscreen);

                return true;
            }
            catch (Exception ex)
            {
                App.Logger?.Error(ex, "Browser navigation failed for host: {Host}", UrlLog.Host(url));
                return false;
            }
        }

        /// <summary>
        /// Runs the video takeover once, as soon as the page's HTML is parsed. It used to wait for
        /// NavigationCompleted, which waits for every ad and tracker on the page: on the first
        /// HypnoTube visit after launch (cold cache) that came 41 s after the click. Completion
        /// stays as the fallback; whichever event comes first wins. Returns a disarm for a
        /// navigation that never starts.
        /// </summary>
        private Action ArmVideoAutoPlay()
        {
            var request = _browserRequestGeneration;
            var browser = _browser;
            if (browser == null) return () => { };

            var fired = false;
            void Disarm()
            {
                browser.DomContentLoaded -= Fire;
                browser.NavigationCompleted -= Fire;
            }
            void Fire(object? sender, string url)
            {
                Disarm();
                if (fired || request != _browserRequestGeneration) return;
                fired = true;
                _ = AutoPlayAndFullscreenVideoAsync(request);
            }

            browser.DomContentLoaded += Fire;
            browser.NavigationCompleted += Fire;
            return Disarm;
        }

        /// <summary>
        /// Injects JavaScript to find the video element, play it, and request fullscreen.
        /// Also adds handlers for: video ended (exit fullscreen), double-click (exit fullscreen).
        /// Notifies AutonomyService when video playback ends.
        /// </summary>
        private async Task AutoPlayAndFullscreenVideoAsync(int request)
        {
            if (_browser?.WebView?.CoreWebView2 == null) return;

            try
            {
                // Inject audio sync script if enabled
                if (App.Settings.Current.Haptics.AudioSync.Enabled && App.Haptics?.IsConnected == true)
                {
                    await _browser.InjectAudioSyncScriptAsync();
                }

                // Wait a moment for the page to fully render
                await Task.Delay(1500);
                if (request != _browserRequestGeneration) return;

                // JavaScript to find video, play it, request fullscreen, and add event handlers
                // Posts message back to C# when video ends or fullscreen exits
                // Retries up to 20 times (10s total) if video element isn't in the DOM yet: this runs
                // as soon as the HTML is parsed, so the site's player script may still be building it
                var script = @"
                    (async function() {
                        window._ccpTakeoverStopped = false;
                        let video = document.querySelector('video');
                        if (!video) {
                            for (let i = 0; i < 20; i++) {
                                await new Promise(r => setTimeout(r, 500));
                                if (window._ccpTakeoverStopped) return;
                                video = document.querySelector('video');
                                if (video) break;
                            }
                        }
                        if (video) {
                            // The host owns eligibility and the random draw; metadata is needed
                            // before it can choose a start that leaves the entire cut available.
                            window.__ccpSetCutStart = seconds => {
                                try { if (seconds > 0) video.currentTime = seconds; } catch (_) {}
                            };
                            const reportMetadata = () => {
                                if (Number.isFinite(video.duration) && video.duration > 0)
                                    window.chrome.webview.postMessage(JSON.stringify({
                                        type: 'ccpMedia', state: 'metadata', dur: video.duration }));
                            };
                            video.addEventListener('loadedmetadata', reportMetadata, { once: true });
                            if (video.readyState >= 1) reportMetadata();
                            // NOTE: playback lifecycle (started / duration / ended) is NOT reported
                            // here any more — the always-on reporter injected by BrowserService owns
                            // it, so user-started videos are tracked too. This script is now only
                            // responsible for the fullscreen takeover itself.

                            const exitFullscreen = () => {
                                if (document.exitFullscreen) {
                                    document.exitFullscreen();
                                } else if (document.webkitExitFullscreen) {
                                    document.webkitExitFullscreen();
                                } else if (document.msExitFullscreen) {
                                    document.msExitFullscreen();
                                }
                            };

                            let fsNotified = false;
                            const notifyFsExit = () => {
                                if (fsNotified) return;
                                fsNotified = true;
                                window.chrome.webview.postMessage({ type: 'fsExit' });
                            };
                            // The host's re-check (#1649) puts the page back into fullscreen after
                            // a held exit; the next real exit must still be reported.
                            window.__ccpTakeoverFsRearm = () => { fsNotified = false; };

                            // When the clip ends, drop out of fullscreen. Whether the SESSION ended
                            // is the reporter's call — sites auto-advance, and the user may keep
                            // watching.
                            video.addEventListener('ended', () => { exitFullscreen(); notifyFsExit(); }, { once: true });

                            video.addEventListener('dblclick', (e) => {
                                if (document.fullscreenElement || document.webkitFullscreenElement) {
                                    exitFullscreen();
                                    notifyFsExit();
                                    e.preventDefault();
                                    e.stopPropagation();
                                }
                            });

                            // Track fullscreen exit properly. The old handler used { once: true }
                            // and was registered BEFORE requestFullscreen() — so ENTERING fullscreen
                            // fired it, the body no-opped (fullscreenElement was set) and the
                            // listener was consumed, meaning the real exit was never reported.
                            // Now: persistent listener, and we only arm the exit once we have
                            // actually observed fullscreen being entered.
                            let enteredFs = false;
                            document.addEventListener('fullscreenchange', () => {
                                const inFs = !!(document.fullscreenElement || document.webkitFullscreenElement);
                                if (inFs) { enteredFs = true; return; }
                                if (enteredFs) notifyFsExit();
                            });

                            video.muted = false;
                            // ccp-bugs #1492: a refused request used to vanish without a trace.
                            // Report why, so the next log says which condition the page failed.
                            const reportFsDenied = (err) => {
                                try {
                                    window.chrome.webview.postMessage(JSON.stringify({
                                        type: 'fsDenied',
                                        // Name AND message: Chromium says 'Permissions check failed'
                                        // for no activation and 'not granted' for a browser refusal.
                                        reason: String((err && ((err.name || '') + ': ' + (err.message || ''))) || err).slice(0, 90),
                                        connected: video.isConnected,
                                        visibility: document.visibilityState,
                                        activation: !!(navigator.userActivation && navigator.userActivation.isActive) }));
                                } catch (_) {}
                            };
                            const goFullscreen = () => {
                                if (window._ccpTakeoverStopped) return;
                                // Tell the host this ask is the takeover's, however late it
                                // comes (a player started by hand has no deadline).
                                try { window.chrome.webview.postMessage(JSON.stringify({ type: 'fsAsk' })); } catch (_) {}
                                if (video.requestFullscreen) {
                                    const req = video.requestFullscreen();
                                    if (req && req.catch) req.catch(reportFsDenied);
                                } else if (video.webkitRequestFullscreen) {
                                    video.webkitRequestFullscreen();
                                } else if (video.msRequestFullscreen) {
                                    video.msRequestFullscreen();
                                }
                            };
                            video.play().then(goFullscreen).catch(e => {
                                console.log('Autoplay blocked:', e);
                                // Retry the fullscreen request when the user unblocks playback —
                                // previously fullscreen was simply never requested on this path,
                                // so the takeover silently degraded to a windowed video.
                                video.addEventListener('playing', goFullscreen, { once: true });
                            });
                        } else {
                            console.log('No video element found after retries');
                            // Only the takeover failed to find a player. Do NOT report the media
                            // session as stopped — the page may still play, and the C# heartbeat
                            // will retire the session if it genuinely never starts.
                            window.chrome.webview.postMessage({ type: 'fsExit' });
                        }
                    })();
                ";

                // The fullscreen this script asks for is app-started: its page exits are held
                // while the host is built (#1649).
                _browserFsGate.ArmTakeover(Environment.TickCount64);
                await _browser.WebView.CoreWebView2.ExecuteScriptAsync(script);
                App.Logger?.Debug("Auto-play and fullscreen script injected with exit handlers");
            }
            catch (Exception ex)
            {
                App.Logger?.Warning(ex, "Failed to auto-play/fullscreen video");
            }
        }

        /// <summary>
        /// Force-ends a web-video takeover: pauses any playing media in the browser and
        /// exits both page and forced fullscreen. Called by AutonomyService when playback
        /// runs past the video's reported length (#484) — typically because the site
        /// auto-advanced to the next clip after our once-only 'ended' handlers fired.
        /// </summary>
        internal void EndWebVideoTakeover()
        {
            ++_browserRequestGeneration;
            _browserStoppedDuringInit = _browserInitializing || _browserCorePending;
            bool remote = _remoteBrowserVideoActive;
            _remoteBrowserVideoActive = false;
            try
            {
                _ = _browser?.WebView?.CoreWebView2?.ExecuteScriptAsync(
                    "window._ccpForcedFs = false; window._ccpTakeoverStopped = true;" +
                    "document.querySelectorAll('video,audio').forEach(v => { try { v.pause(); } catch (e) {} });" +
                    "if (document.fullscreenElement && document.exitFullscreen) document.exitFullscreen().catch(() => {});");
            }
            catch (Exception ex)
            {
                App.Logger?.Debug("EndWebVideoTakeover script failed: {Error}", ex.Message);
            }
            try { ExitBrowserFullscreen(); } catch { }
            try
            {
                if (remote)
                {
                    // A user popout may have survived fullscreen exit. Return it to the hidden
                    // embedded host before giving the remote card its airspace back.
                    if (Services.Browser.RemoteBrowserStopRule.HideBrowser(
                        RemoteControlOverlay.Visibility == Visibility.Visible, remoteVideoActive: false))
                        _browserPopoutWindow?.Close();
                    NavigateBrowserToCurrentSiteHome();
                }
            }
            finally
            {
                if (remote) RevealBrowserForRemoteVideo(false);
                _browser?.ClearFullscreenRegistration();
                App.Overlay?.NotifyTopWindowClosed();
            }
        }

        /// <summary>
        /// BambiCloud playlists are audio (no &lt;video&gt; element). The page renders a single
        /// .play-action button that starts the whole playlist; we click it once it hydrates,
        /// then post videoStarted/videoEnded messages so AutonomyService treats the playlist
        /// like a fullscreen video for blocking purposes.
        /// </summary>
        private async Task AutoPlayBambiCloudPlaylistAsync(int request)
        {
            if (_browser?.WebView?.CoreWebView2 == null) return;

            try
            {
                // Wait for React hydration before looking for the button.
                await Task.Delay(1500);
                if (request != _browserRequestGeneration) return;

                var script = @"
                    (async function() {
                        // Poll for the .play-action button - SPA hydration can take a few seconds.
                        let btn = document.querySelector('button.play-action');
                        for (let i = 0; i < 20 && !btn; i++) {
                            await new Promise(r => setTimeout(r, 250));
                            btn = document.querySelector('button.play-action');
                        }
                        if (!btn) {
                            window.chrome.webview.postMessage({ type: 'videoEnded', reason: 'noPlayButton' });
                            return;
                        }

                        let notified = false;
                        const notifyStarted = () => {
                            if (!notified) {
                                notified = true;
                                window.chrome.webview.postMessage({ type: 'videoStarted' });
                            }
                        };
                        const notifyEnded = (reason) => {
                            window.chrome.webview.postMessage({ type: 'videoEnded', reason: reason });
                        };

                        // Bind to any current/future <audio> element so we know when the
                        // playlist actually plays and when the last track ends.
                        const bindAudio = (audio) => {
                            if (!audio || audio.__bcBound) return;
                            audio.__bcBound = true;
                            audio.addEventListener('playing', notifyStarted);
                            audio.addEventListener('ended', () => notifyEnded('ended'));
                        };
                        document.querySelectorAll('audio').forEach(bindAudio);

                        // Also watch for audio elements added later (each track may swap one in).
                        const obs = new MutationObserver(() => {
                            document.querySelectorAll('audio').forEach(bindAudio);
                        });
                        obs.observe(document.body, { childList: true, subtree: true });

                        // Click the play button. Browser autoplay policies usually allow this
                        // because navigation-from-app counts as a user gesture in WebView2.
                        btn.click();

                        // Fallback: if no <audio> 'playing' fires within 3s, assume click took
                        // effect anyway and notify, so the autonomy watchdog doesn't fire.
                        setTimeout(notifyStarted, 3000);
                    })();
                ";

                await _browser.WebView.CoreWebView2.ExecuteScriptAsync(script);
                App.Logger?.Debug("BambiCloud playlist auto-play script injected");
            }
            catch (Exception ex)
            {
                App.Logger?.Warning(ex, "Failed to auto-play BambiCloud playlist");
            }
        }

        /// <summary>
        /// Handles messages from JavaScript in the browser (video ended, fullscreen exit, etc.)
        /// </summary>
        private void OnBrowserWebMessageReceived(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                // Use TryGetWebMessageAsString to get the raw JSON (not double-encoded). It THROWS
                // (ArgumentException) when the page posted an object rather than a string, which
                // is how fsExit, videoStarted and videoEnded are posted: every one of them was
                // dropped into the catch below. Objects come through WebMessageAsJson.
                string? message = null;
                try { message = e.TryGetWebMessageAsString(); }
                catch (ArgumentException) { }
                if (string.IsNullOrEmpty(message))
                {
                    // Fallback to WebMessageAsJson if string is not available
                    message = e.WebMessageAsJson;
                }

                // Log audio sync messages at Information level for debugging
                if (message.Contains("audioSync"))
                {
                    // Page messages carry the page title and video URL. Shape only.
                    App.Logger?.Information("AudioSync message received ({Bytes} bytes)", message?.Length ?? 0);
                }
                else
                {
                    App.Logger?.Debug("Browser web message received ({Bytes} bytes)", message?.Length ?? 0);
                }

                // Force-exit our WPF "forced fullscreen" surface — sent by the
                // dblclick / click-pair / fullscreenchange handlers injected
                // into every CCP WebView. Fires the same path Esc/F11 do.
                if (message == "ccp_exit_fullscreen")
                {
                    App.Logger?.Information("MainWindow: ccp_exit_fullscreen received (forced FS active = {Active})", _isBrowserFullscreen);
                    if (_isBrowserFullscreen) RequestBrowserFullscreen(false);
                    return;
                }

                // Always-on media reporter (BrowserService document-created script). Fires for
                // user-started playback as well as app-started, which is what makes browser
                // videos visible to the rest of the app at all.
                if (message.Contains("\"type\":\"ccpMedia\""))
                {
                    HandleBrowserMediaMessage(message);
                    return;
                }

                // Legacy one-shot takeover messages. The media lifecycle now comes from the
                // always-on reporter above; these remain for the BambiCloud playlist injection
                // (audio player with a bespoke play-button click) and are idempotent against it.
                if (message.Contains("\"type\":\"videoStarted\""))
                {
                    App.Logger?.Information("Web video playback started (takeover injection)");
                    App.BrowserMedia?.OnMediaPlaying(0);
                }
                else if (message.Contains("\"type\":\"videoEnded\""))
                {
                    App.Logger?.Information("Web video playback ended (takeover injection)");
                    App.BrowserMedia?.OnMediaStopped("takeover-injection");
                    _browserFsGate.Clear(); // a real end is never a reparent blip (#1649 hold)
                    RequestBrowserFullscreen(false);
                }
                else if (message.Contains("\"type\":\"videoDuration\""))
                {
                    var secMatch = System.Text.RegularExpressions.Regex.Match(message, "\"seconds\":([0-9.]+)");
                    if (secMatch.Success && double.TryParse(secMatch.Groups[1].Value,
                            System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out var seconds))
                    {
                        App.BrowserMedia?.OnMediaPlaying(seconds);
                    }
                }
                // ccp-bugs #1492: the page refused the takeover's fullscreen request. The payload
                // is page state only (error name, connected, visibility, activation).
                else if (message.Contains("\"type\":\"fsAsk\""))
                {
                    // The takeover script is asking for fullscreen now: its enter is app-started
                    // even when playback began long after the script went in (#1649).
                    var live = _browserFsGate.NoteTakeoverAsk(Environment.TickCount64);
                    _takeoverFsGestureRetried = false;
                    App.Logger?.Information("Web takeover asks for fullscreen (armed = {Armed})", live);
                }
                else if (message.Contains("\"type\":\"fsDenied\""))
                {
                    App.Logger?.Warning("Web takeover fullscreen refused by the page: {Detail}",
                        message.Length > 200 ? message[..200] : message);
                    if (Services.Browser.TakeoverFullscreenRetry.ShouldRetryWithGesture(message, _takeoverFsGestureRetried))
                    {
                        _takeoverFsGestureRetried = true;
                        RetryTakeoverFullscreenWithGesture();
                    }
                }
                // The user left fullscreen but the page may still be playing. This ends the
                // TAKEOVER only — conflating it with "media stopped" is what let a stray
                // fullscreenchange free the app to interrupt a video the user was still watching.
                else if (message.Contains("\"type\":\"fsExit\""))
                {
                    // Held during a takeover's enter (#1649): the reparent knocked the page out,
                    // the user did not leave, so the takeover is not released either.
                    if (!_browserFsGate.HoldsExit(Environment.TickCount64))
                        App.BrowserMedia?.OnFullscreenExited();
                    RequestBrowserFullscreen(false);
                }
                // Audio sync messages. Only the sites the sync script is injected on may send
                // them: any other page or iframe could otherwise make the app download a URL of
                // its choosing and drive the toy (AudioSyncUrlRules).
                else if (message.Contains("\"type\":\"audioSync")
                         && !Services.Haptics.AudioSyncUrlRules.IsAllowedSender(e.Source))
                {
                    App.Logger?.Warning("AudioSync: Ignored message from {Host}", UrlLog.Host(e.Source));
                    if (message.Contains("\"type\":\"audioSyncVideoDetected\""))
                        _ = _browser?.SignalHapticReadyAsync();
                }
                else if (message.Contains("\"type\":\"audioSyncVideoDetected\""))
                {
                    App.Logger?.Information("AudioSync: Video detected message received");
                    HandleAudioSyncVideoDetected(message);
                }
                else if (message.Contains("\"type\":\"audioSyncState\""))
                {
                    HandleAudioSyncState(message);
                }
                else if (message.Contains("\"type\":\"audioSyncSeek\""))
                {
                    App.Logger?.Information("AudioSync: Seek message received");
                    HandleAudioSyncSeek(message);
                }
                else if (message.Contains("\"type\":\"audioSyncEnded\""))
                {
                    App.Logger?.Information("AudioSync: Video ended message received");
                    HandleAudioSyncEnded();
                }
            }
            catch (Exception ex)
            {
                App.Logger?.Warning(ex, "Failed to process browser web message");
            }
        }

        /// <summary>
        /// Routes a 'ccpMedia' report from the always-on media reporter into
        /// <see cref="Services.Browser.BrowserMediaService"/>. Shape:
        /// <c>{type:'ccpMedia', state:'playing'|'progress'|'stopped', pos, dur, reason}</c>.
        /// </summary>
        private void HandleBrowserMediaMessage(string message)
        {
            if (App.BrowserMedia == null) return;

            try
            {
                var o = Newtonsoft.Json.Linq.JObject.Parse(message);
                var state = (string?)o["state"];
                var pos = (double?)o["pos"] ?? 0;
                var dur = (double?)o["dur"] ?? 0;

                switch (state)
                {
                    case "metadata":
                        if (App.BrowserMedia.TakeoverStartOffsetMs(dur) is long offsetMs)
                            _ = _browser?.ExecuteScriptAsync("window.__ccpSetCutStart?.("
                                + (offsetMs / 1000d).ToString(System.Globalization.CultureInfo.InvariantCulture) + ");");
                        break;
                    case "playing":
                        App.BrowserMedia.OnMediaPlaying(dur);
                        break;
                    case "progress":
                        App.BrowserMedia.OnMediaProgress(pos, dur, (double?)o["played"] ?? 0);
                        break;
                    case "stopped":
                        App.BrowserMedia.OnMediaStopped((string?)o["reason"] ?? "page");
                        break;
                }
            }
            catch (Exception ex)
            {
                App.Logger?.Debug("Failed to parse ccpMedia message: {Error}", ex.Message);
            }
        }

        private void HandleAudioSyncVideoDetected(string message)
        {
            if (App.AudioSync == null)
            {
                App.Logger?.Warning("AudioSync: Service is null, cannot process video");
                // Signal ready anyway so video plays (without haptics)
                _ = _browser?.SignalHapticReadyAsync();
                return;
            }

            try
            {
                // Extract URL from message
                var urlMatch = System.Text.RegularExpressions.Regex.Match(message, "\"url\":\"([^\"]+)\"");
                if (urlMatch.Success)
                {
                    var videoUrl = urlMatch.Groups[1].Value;
                    var videoDuration = Services.AudioSyncService.ParseReportedDuration(message);
                    App.Logger?.Information("AudioSync: Starting processing for video on {Host}", UrlLog.Host(videoUrl));

                    // Wire up progress events
                    void OnProgress(object? sender, Services.Audio.ChunkProgressEventArgs e)
                    {
                        Dispatcher.BeginInvoke(async () =>
                        {
                            if (_browser != null)
                            {
                                await _browser.UpdateHapticProgressAsync(e.PercentComplete, e.Status);
                            }
                        });
                    }

                    void OnCompleted(object? sender, EventArgs e)
                    {
                        // Unsubscribe
                        App.AudioSync!.ProcessingProgress -= OnProgress;
                        App.AudioSync.ProcessingCompleted -= OnCompleted;

                        Dispatcher.BeginInvoke(async () =>
                        {
                            App.Logger?.Information("AudioSync: Processing completed, signaling browser");
                            if (_browser != null)
                            {
                                await _browser.SignalHapticReadyAsync();
                            }
                        });
                    }

                    // Wire up chunk loading events (for seek to unloaded sections)
                    void OnChunkLoadingRequired(object? sender, int chunkIndex)
                    {
                        Dispatcher.BeginInvoke(async () =>
                        {
                            App.Logger?.Information("AudioSync: Chunk {Index} loading required, showing overlay", chunkIndex);
                            if (_browser != null)
                            {
                                await _browser.ShowChunkLoadingOverlayAsync(chunkIndex);
                            }
                        });
                    }

                    void OnChunkLoadingCompleted(object? sender, EventArgs e)
                    {
                        Dispatcher.BeginInvoke(async () =>
                        {
                            App.Logger?.Information("AudioSync: Chunk loading completed, hiding overlay");
                            if (_browser != null)
                            {
                                await _browser.HideChunkLoadingOverlayAsync();
                            }
                        });
                    }

                    App.AudioSync.ProcessingProgress += OnProgress;
                    App.AudioSync.ProcessingCompleted += OnCompleted;
                    App.AudioSync.ChunkLoadingRequired += OnChunkLoadingRequired;
                    App.AudioSync.ChunkLoadingCompleted += OnChunkLoadingCompleted;

                    // Start processing in background
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await App.AudioSync.OnVideoDetectedAsync(videoUrl, videoDuration);
                        }
                        catch (Exception ex)
                        {
                            App.Logger?.Error(ex, "AudioSync: Processing failed");
                            // Signal ready anyway so video plays (without haptics)
                            await Dispatcher.InvokeAsync(async () =>
                            {
                                if (_browser != null)
                                {
                                    await _browser.SignalHapticReadyAsync();
                                }
                            });
                        }
                    });
                }
                else
                {
                    // No URL found, signal ready so video plays
                    App.Logger?.Warning("AudioSync: No URL found in message");
                    _ = _browser?.SignalHapticReadyAsync();
                }
            }
            catch (Exception ex)
            {
                App.Logger?.Warning(ex, "Failed to handle audio sync video detected");
                // Signal ready anyway so video plays (without haptics)
                _ = _browser?.SignalHapticReadyAsync();
            }
        }

        private void HandleAudioSyncState(string message)
        {
            if (App.AudioSync == null) return;

            try
            {
                // Extract currentTime and paused from message
                var timeMatch = System.Text.RegularExpressions.Regex.Match(message, "\"currentTime\":([\\d.]+)");
                var pausedMatch = System.Text.RegularExpressions.Regex.Match(message, "\"paused\":(true|false)");

                if (timeMatch.Success)
                {
                    var currentTime = double.Parse(timeMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                    var paused = pausedMatch.Success && pausedMatch.Groups[1].Value == "true";

                    App.AudioSync.OnPlaybackStateUpdate(currentTime, paused);
                }
            }
            catch (Exception ex)
            {
                App.Logger?.Debug("Failed to handle audio sync state: {Error}", ex.Message);
            }
        }

        private void HandleAudioSyncSeek(string message)
        {
            if (App.AudioSync == null) return;

            try
            {
                var timeMatch = System.Text.RegularExpressions.Regex.Match(message, "\"currentTime\":([\\d.]+)");
                if (timeMatch.Success)
                {
                    var newTime = double.Parse(timeMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                    App.AudioSync.OnVideoSeek(newTime);
                }
            }
            catch (Exception ex)
            {
                App.Logger?.Debug("Failed to handle audio sync seek: {Error}", ex.Message);
            }
        }

        private void HandleAudioSyncEnded()
        {
            App.AudioSync?.OnVideoEnded();
        }

        // Subscribed once to App.Haptics.ConnectionChanged so a late device connection can
        // arm the vibe track on a page that's already open. The browser can be torn down and
        // re-created (process-failure recovery), so the handler always uses the live _browser.
        private bool _hapticAudioSyncConnHooked;

        private void HookHapticAudioSyncRearm()
        {
            if (_hapticAudioSyncConnHooked || App.Haptics == null) return;
            _hapticAudioSyncConnHooked = true;
            App.Haptics.ConnectionChanged += OnHapticConnectionChangedForAudioSync;
        }

        private void OnHapticConnectionChangedForAudioSync(object? sender, bool connected)
        {
            if (!connected) return;

            // Device just connected. If the user is already on a HypnoTube page with audio-sync
            // enabled, inject (idempotent) and re-arm so the currently-loaded/playing video gets
            // synced now — instead of forcing a re-navigation. Marshalled to the UI thread because
            // ConnectionChanged fires from the provider's thread and GetCurrentUrl touches the WebView.
            Dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    if (!App.Settings.Current.Haptics.AudioSync.Enabled) return;
                    var url = _browser?.GetCurrentUrl();
                    if (string.IsNullOrEmpty(url) ||
                        !url.Contains("hypnotube", StringComparison.OrdinalIgnoreCase))
                        return;

                    App.Logger?.Information("AudioSync: Haptics connected on HypnoTube page — arming vibe track for the current video");
                    await _browser!.InjectAudioSyncScriptAsync();
                    await _browser.RearmAudioSyncAsync();
                }
                catch (Exception ex)
                {
                    App.Logger?.Debug("AudioSync rearm-on-connect failed: {Error}", ex.Message);
                }
            });
        }

        private void BtnDiscordTab_Click(object sender, RoutedEventArgs e)
        {
            ShowTab("discord");
        }

        internal async void BtnDiscordTabLogin_Click(object sender, RoutedEventArgs e)
        {
            if (App.Discord == null) return;

            if (App.Discord.IsAuthenticated)
            {
                App.Discord.Logout();
                if (App.Patreon?.IsAuthenticated != true)
                {
                    // No provider left — full logout
                    ClearAccountData();
                }
                else
                {
                    // Patreon still active — just update Discord UI
                    UpdateDiscordTabUI();
                    UpdateDiscordUI();
                }
            }
            else
            {
                // Check if user is already logged in with another provider
                var hasUnifiedId = !string.IsNullOrEmpty(App.Settings?.Current?.UnifiedId);

                if (hasUnifiedId)
                {
                    // Link Discord to existing account
                    DiscordTab.BtnDiscordTabLogin.IsEnabled = false;
                    DiscordTab.BtnDiscordTabLogin.Content = Loc.Get("login_connecting");

                    try
                    {
                        await App.Discord.StartOAuthFlowAsync();
                        var success = await AccountService.LinkProviderV2Async(this, "discord");

                        if (success)
                        {
                            UpdateQuickDiscordUI();
                            UpdateDiscordUI();
                            UpdateDiscordTabUI();
                            UpdatePatreonUI();
                            UpdateAccountLinkingUI();
                            UpdateBannerWelcomeMessage();
                            OfferAchievementSharingAfterDiscordLink();
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        // User cancelled
                    }
                    catch (Exception ex)
                    {
                        App.Logger?.Error(ex, "Failed to link Discord");
                        MessageBox.Show($"Failed to link Discord account.\n\n{ex.Message}",
                            "Link Failed", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                    finally
                    {
                        DiscordTab.BtnDiscordTabLogin.IsEnabled = true;
                        UpdateDiscordTabUI();
                    }
                }
                else
                {
                    // No account yet - open unified login dialog
                    OpenUnifiedLoginDialog();
                }
            }
        }

        private void UpdateDiscordTabUI()
        {
            if (App.Discord == null) return;

            var isLoggedIn = App.Discord.IsAuthenticated;
            var s = App.Settings?.Current;
            RefreshProfileLinkDiscord();

            // Update login status in Community Settings section
            if (DiscordTab.TxtDiscordTabStatus != null && DiscordTab.TxtDiscordTabInfo != null && DiscordTab.BtnDiscordTabLogin != null)
            {
                if (isLoggedIn)
                {
                    DiscordTab.TxtDiscordTabStatus.Text = Loc.GetF("label_connected_as_0", App.Discord.Username);
                    DiscordTab.TxtDiscordTabInfo.Text = Loc.Get("label_discord_account_linked");
                    DiscordTab.BtnDiscordTabLogin.Content = Loc.Get("btn_logout");
                }
                else
                {
                    // Check if user is logged in with another provider (has unified_id)
                    var hasUnifiedId = !string.IsNullOrEmpty(App.Settings?.Current?.UnifiedId);

                    DiscordTab.TxtDiscordTabStatus.Text = Loc.Get("label_not_connected");
                    DiscordTab.TxtDiscordTabInfo.Text = Loc.Get("label_link_discord_for_community_features");

                    // Show "Link Discord" if logged in via Patreon, otherwise "Login"
                    DiscordTab.BtnDiscordTabLogin.Content = hasUnifiedId ? Loc.Get("btn_link_discord_2") : Loc.Get("btn_login");
                }
            }

            // The tab's own link prompt. The Privacy panel's "Not Connected" line above is inside
            // the Privacy dialog, so this is the only place a logged-out user is actually told
            // why the card is empty and what to do about it.
            if (DiscordTab.ProfileLinkNotice != null)
            {
                DiscordTab.ProfileLinkNotice.Visibility =
                    App.Settings?.Current?.HasLinkedDiscord == true ? Visibility.Collapsed : Visibility.Visible;
            }

            // The hero's Share Profile CTA is gated on having an account at all, and this method
            // is what every login/link/logout flow calls when it lands.
            RefreshProfileShareButton();

            // Sync checkbox states.
            //
            // Under _isLoading, because these are REPAINTS of stored settings, not user intent.
            // Without the guard the very first paint of the tab raises Checked on every switch
            // whose stored value is true, and the handlers treat that as a click:
            // ChkDiscordRichPresence_Changed answers an unlinked account with a "Discord Rich
            // Presence requires a linked Discord account" modal, so merely OPENING the Profile
            // tab while logged out threw an error at the user about a toggle they never touched
            // (logout clears HasLinkedDiscord but leaves DiscordRichPresenceEnabled standing).
            // The previous value is saved rather than assumed false because this method is also
            // called from inside login/link flows that are already loading.
            var wasLoading = _isLoading;
            _isLoading = true;
            try
            {
                if (s != null)
                {
                    if (DiscordTab.ChkDiscordTabRichPresence != null) DiscordTab.ChkDiscordTabRichPresence.IsChecked = s.DiscordRichPresenceEnabled;
                    if (DiscordTab.ChkDiscordTabShowLevel != null) DiscordTab.ChkDiscordTabShowLevel.IsChecked = s.DiscordShowLevelInPresence;
                    if (DiscordTab.ChkDiscordTabShareAchievements != null) DiscordTab.ChkDiscordTabShareAchievements.IsChecked = s.DiscordShareAchievements;
                    if (DiscordTab.ChkDiscordTabShareLevelUps != null) DiscordTab.ChkDiscordTabShareLevelUps.IsChecked = s.DiscordShareLevelUps;
                    if (DiscordTab.ChkDiscordTabAllowDm != null) DiscordTab.ChkDiscordTabAllowDm.IsChecked = s.AllowDiscordDm;
                    if (DiscordTab.ChkDiscordTabSharePfp != null) DiscordTab.ChkDiscordTabSharePfp.IsChecked = s.ShareProfilePicture;
                    // Public web profile card consent (default off). Its handler no-ops on an
                    // unchanged value, so this assignment never triggers a sync push.
                    if (DiscordTab.ChkPublicShareRealAvatar != null) DiscordTab.ChkPublicShareRealAvatar.IsChecked = s.PublicShareRealAvatar;
                    if (DiscordTab.ChkDiscordTabShowOnline != null) DiscordTab.ChkDiscordTabShowOnline.IsChecked = s.ShowOnlineStatus;
                    // Goon Game sharing (all default off). The handlers no-op when the value is
                    // unchanged, so these programmatic assignments never trigger a sync push.
                    if (DiscordTab.ChkGoonShareAvatar != null) DiscordTab.ChkGoonShareAvatar.IsChecked = s.GoonShareAvatar;
                    if (DiscordTab.ChkGoonShareDiscordDm != null) DiscordTab.ChkGoonShareDiscordDm.IsChecked = s.GoonShareDiscordDm;
                    if (DiscordTab.ChkGoonRichPresence != null) DiscordTab.ChkGoonRichPresence.IsChecked = s.GoonRichPresence;
                }
            }
            finally
            {
                _isLoading = wasLoading;
            }

            // Pre-fill search bar with user's unified display name (V2 auth) or fallback
            var displayName = App.Settings?.Current?.UserDisplayName
                ?? App.Discord?.CustomDisplayName ?? App.Discord?.DisplayName ?? App.Patreon?.DisplayName;
            if (DiscordTab.TxtProfileSearch != null && !string.IsNullOrEmpty(displayName))
            {
                DiscordTab.TxtProfileSearch.Text = displayName;
            }

            // Auto-display own profile when Discord tab is opened
            DisplayOwnProfile();
        }

        #region Profile Viewer

        internal void TxtProfileSearch_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                SearchAndDisplayProfile(DiscordTab.TxtProfileSearch?.Text);
            }
        }

        internal void BtnProfileSearch_Click(object sender, RoutedEventArgs e)
        {
            SearchAndDisplayProfile(DiscordTab.TxtProfileSearch?.Text);
        }

        internal void BtnViewMyProfile_Click(object sender, RoutedEventArgs e)
        {
            // Find current user in leaderboard by their unified display name (V2 auth) or fallback
            var displayName = App.Settings?.Current?.UserDisplayName
                ?? App.Discord?.CustomDisplayName ?? App.Discord?.DisplayName ?? App.Patreon?.DisplayName;
            if (string.IsNullOrEmpty(displayName))
            {
                // Not logged in - show own local stats
                DisplayOwnProfile();
                return;
            }

            // Try leaderboard search first, fall back to local profile if not found
            if (!SearchAndDisplayProfile(displayName))
            {
                DisplayOwnProfile();
            }
        }

        internal void BtnClearProfile_Click(object sender, RoutedEventArgs e)
        {
            if (DiscordTab.TxtProfileSearch != null) DiscordTab.TxtProfileSearch.Text = "";
            ClearProfileViewer();
        }

        private void ClearProfileViewer()
        {
            if (DiscordTab.ProfileCardWrapper != null) DiscordTab.ProfileCardWrapper.Visibility = Visibility.Collapsed;
            if (DiscordTab.NoProfileSelected != null) DiscordTab.NoProfileSelected.Visibility = Visibility.Visible;
            if (DiscordTab.ProfileAchievementGrid != null) DiscordTab.ProfileAchievementGrid.ItemsSource = null;
            // Hide OG border and stop animation
            if (DiscordTab.OgBorderContainer != null)
            {
                DiscordTab.OgBorderContainer.Visibility = Visibility.Collapsed;
                if (DiscordTab.OgBorderContainer.Resources["OgBorderAnimation"] is System.Windows.Media.Animation.Storyboard storyboard)
                {
                    storyboard.Stop(DiscordTab.OgBorderContainer);
                }
            }
            // Hide OG banner badge
            if (DiscordTab.OgBannerBadge != null)
            {
                DiscordTab.OgBannerBadge.Visibility = Visibility.Collapsed;
            }
            // Hide Patreon tier badge
            if (DiscordTab.ProfilePatreonTierBadge != null)
            {
                DiscordTab.ProfilePatreonTierBadge.Visibility = Visibility.Collapsed;
            }
            // Nothing on screen belongs to anyone else any more, so the "back to me" chip retires.
            SetProfileViewingSelf(true);
        }

        private void ProfileDiscordHandle_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            var discordId = DiscordTab.TxtProfileDiscordId?.Text;
            if (!string.IsNullOrEmpty(discordId))
            {
                try
                {
                    System.Windows.Clipboard.SetText(discordId);
                    // Show brief feedback
                    var originalText = DiscordTab.TxtProfileDiscordId.Text;
                    DiscordTab.TxtProfileDiscordId.Text = Loc.Get("btn_copied");
                    Task.Delay(1000).ContinueWith(_ =>
                    {
                        if (Application.Current?.Dispatcher?.HasShutdownStarted == true) return;
                        Dispatcher.Invoke(() =>
                        {
                            if (DiscordTab.TxtProfileDiscordId != null)
                                DiscordTab.TxtProfileDiscordId.Text = originalText;
                        });
                    });
                }
                catch (Exception ex)
                {
                    App.Logger?.Warning(ex, "Failed to copy Discord ID to clipboard");
                }
            }
        }

        internal void BtnProfileDiscord_Click(object sender, RoutedEventArgs e)
        {
            // Get Discord ID from button's Tag
            var button = sender as Button;
            var discordId = button?.Tag as string;

            if (string.IsNullOrEmpty(discordId))
            {
                discordId = DiscordTab.TxtProfileDiscordId?.Text;
            }

            if (!string.IsNullOrEmpty(discordId))
            {
                try
                {
                    // Open Discord profile in browser using rundll32 to force browser
                    var profileUrl = $"https://discord.com/users/{discordId}";
                    var startInfo = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "rundll32.exe",
                        Arguments = $"url.dll,FileProtocolHandler {profileUrl}",
                        UseShellExecute = false
                    };
                    System.Diagnostics.Process.Start(startInfo);
                    App.Logger?.Information("Opened Discord profile for a leaderboard entry");
                }
                catch (Exception ex)
                {
                    App.Logger?.Warning(ex, "Failed to open Discord profile");
                    // Fallback: copy to clipboard
                    try
                    {
                        System.Windows.Clipboard.SetText(discordId);
                        if (DiscordTab.TxtProfileDiscordId != null)
                        {
                            var originalText = DiscordTab.TxtProfileDiscordId.Text;
                            DiscordTab.TxtProfileDiscordId.Text = Loc.Get("label_id_copied");
                            Task.Delay(1500).ContinueWith(_ =>
                            {
                                if (Application.Current?.Dispatcher?.HasShutdownStarted == true) return;
                                Dispatcher.Invoke(() =>
                                {
                                    if (DiscordTab.TxtProfileDiscordId != null)
                                        DiscordTab.TxtProfileDiscordId.Text = originalText;
                                });
                            });
                        }
                    }
                    catch { }
                }
            }
        }

        internal async void BtnChangeDisplayName_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var currentName = App.Settings?.Current?.UserDisplayName ?? "";
                var dialog = new DisplayNameDialog(isChangeName: true, currentName: currentName);
                dialog.Owner = this;
                if (dialog.ShowDialog() != true) return;

                var newName = dialog.DisplayName;
                if (string.Equals(newName, currentName, StringComparison.Ordinal)) return;

                if (App.ProfileSync == null) return;

                // Disable button during request
                if (DiscordTab.BtnChangeDisplayName != null) DiscordTab.BtnChangeDisplayName.IsEnabled = false;

                var (success, error, resultName) = await App.ProfileSync.ChangeDisplayNameAsync(newName);

                if (success && resultName != null)
                {
                    if (App.Settings?.Current != null)
                    {
                        App.Settings.Current.UserDisplayName = resultName;
                        App.Settings.Save();
                    }
                    if (DiscordTab.TxtProfileViewerName != null)
                        DiscordTab.TxtProfileViewerName.Text = resultName;
                    UpdateQuickLoginUI();
                }
                else
                {
                    MessageBox.Show(
                        error ?? Loc.Get("msg_failed_to_change_display_name"),
                        Loc.Get("title_name_change_failed"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                App.Logger?.Warning(ex, "Error changing display name");
                MessageBox.Show(
                    Loc.Get("msg_error_changing_name"),
                    Loc.Get("label_error"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                if (DiscordTab.BtnChangeDisplayName != null) DiscordTab.BtnChangeDisplayName.IsEnabled = true;
            }
        }

        internal async void BtnDeleteProfile_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var dialog = new DisplayNameDialog("delete");
                dialog.Owner = this;
                if (dialog.ShowDialog() != true) return;

                if (App.ProfileSync == null) return;

                // Disable both doors (Profile bin, Settings > Data) during request
                if (DiscordTab.BtnDeleteProfile != null) DiscordTab.BtnDeleteProfile.IsEnabled = false;
                if (AppSettingsTab?.SectionData != null) AppSettingsTab.SectionData.BtnDeleteAccount.IsEnabled = false;

                var (success, error) = await App.ProfileSync.DeleteAccountAsync();

                if (success)
                {
                    App.ProfileSync?.StopHeartbeat();
                    App.Patreon?.Logout();
                    App.Discord?.Logout();

                    // Account DELETION really deletes: unlike a logout, the local quest file
                    // must not outlive the account it belonged to.
                    ClearAccountData(wipeQuestProgress: true);

                    MessageBox.Show(
                        Loc.Get("msg_profile_deleted"),
                        Loc.Get("title_profile_deleted"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                else
                {
                    MessageBox.Show(
                        error ?? Loc.Get("msg_failed_to_delete_profile"),
                        Loc.Get("title_deletion_failed"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                App.Logger?.Warning(ex, "Error deleting profile");
                MessageBox.Show(
                    Loc.Get("msg_error_deleting_profile"),
                    Loc.Get("label_error"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                if (DiscordTab.BtnDeleteProfile != null) DiscordTab.BtnDeleteProfile.IsEnabled = true;
                if (AppSettingsTab?.SectionData != null) AppSettingsTab.SectionData.BtnDeleteAccount.IsEnabled = true;
            }
        }

        /// <summary>
        /// Search leaderboard for a profile by display name and show it.
        /// Returns true if a match was found and displayed, false otherwise.
        /// </summary>
        private bool SearchAndDisplayProfile(string? searchName)
        {
            if (string.IsNullOrWhiteSpace(searchName))
            {
                return false;
            }

            App.Logger?.Information("SearchAndDisplayProfile: Searching for '{SearchName}'", searchName);

            // Search in leaderboard entries
            var entries = App.Leaderboard?.Entries;
            if (entries == null || entries.Count == 0)
            {
                App.Logger?.Information("SearchAndDisplayProfile: No entries, refreshing leaderboard...");
                // Try to refresh leaderboard first
                _ = RefreshAndSearchAsync(searchName);
                return false;
            }

            App.Logger?.Information("SearchAndDisplayProfile: Searching {Count} entries", entries.Count);

            // Find matching entry (case-insensitive)
            var entry = entries.FirstOrDefault(e =>
                e.DisplayName?.Equals(searchName, StringComparison.OrdinalIgnoreCase) == true);

            if (entry != null)
            {
                App.Logger?.Information("SearchAndDisplayProfile: Found exact match '{Name}'", entry.DisplayName);
                DisplayProfileEntry(entry);
                return true;
            }

            // No exact match - try partial match
            entry = entries.FirstOrDefault(e =>
                e.DisplayName?.Contains(searchName, StringComparison.OrdinalIgnoreCase) == true);

            if (entry != null)
            {
                App.Logger?.Information("SearchAndDisplayProfile: Found partial match '{Name}'", entry.DisplayName);
                DisplayProfileEntry(entry);
                return true;
            }

            App.Logger?.Information("SearchAndDisplayProfile: No match found for '{SearchName}'", searchName);
            // Show not found message
            if (DiscordTab.NoProfileSelected != null)
            {
                DiscordTab.NoProfileSelected.Visibility = Visibility.Visible;
            }
            if (DiscordTab.ProfileCardWrapper != null)
            {
                DiscordTab.ProfileCardWrapper.Visibility = Visibility.Collapsed;
            }
            return false;
        }

        private async Task RefreshAndSearchAsync(string searchName)
        {
            if (App.Leaderboard != null)
            {
                await App.Leaderboard.RefreshAsync();

                // After refresh, try to find the profile but don't recurse if still empty
                var entries = App.Leaderboard?.Entries;
                if (entries != null && entries.Count > 0)
                {
                    var entry = entries.FirstOrDefault(e =>
                        e.DisplayName?.Equals(searchName, StringComparison.OrdinalIgnoreCase) == true);

                    if (entry == null)
                    {
                        entry = entries.FirstOrDefault(e =>
                            e.DisplayName?.Contains(searchName, StringComparison.OrdinalIgnoreCase) == true);
                    }

                    if (entry != null)
                    {
                        DisplayProfileEntry(entry);
                        return;
                    }
                }

                // Show not found message
                if (DiscordTab.NoProfileSelected != null)
                {
                    DiscordTab.NoProfileSelected.Visibility = Visibility.Visible;
                }
                if (DiscordTab.ProfileCardWrapper != null)
                {
                    DiscordTab.ProfileCardWrapper.Visibility = Visibility.Collapsed;
                }
            }
        }

        private void DisplayOwnProfile()
        {
            // Display local profile when not on leaderboard
            if (DiscordTab.ProfileCardWrapper != null) DiscordTab.ProfileCardWrapper.Visibility = Visibility.Visible;
            if (DiscordTab.NoProfileSelected != null) DiscordTab.NoProfileSelected.Visibility = Visibility.Collapsed;

            // OG user animated border for own profile
            var isOg = App.Settings?.Current?.IsSeason0Og == true;
            if (DiscordTab.OgBorderContainer != null)
            {
                DiscordTab.OgBorderContainer.Visibility = isOg ? Visibility.Visible : Visibility.Collapsed;
                // See the sibling site above: ApplyOgBorderLoop owns the clock (PR-5).
                ApplyOgBorderLoop();
            }
            // OG GOOD GIRL banner badge for own profile
            if (DiscordTab.OgBannerBadge != null)
            {
                DiscordTab.OgBannerBadge.Visibility = isOg ? Visibility.Visible : Visibility.Collapsed;
            }

            // Staff + whitelist badges for own profile. Whitelist aggregates on PatreonService
            // (Discord-only and SubscribeStar whitelists both fold in via SetWhitelistStatus).
            ApplyProfileIdentityBadges(App.Discord?.IsStaff == true, App.Discord?.StaffRole, App.Patreon?.IsWhitelisted == true);

            // Avatar - load from Discord only if ShareProfilePicture is enabled
            if (DiscordTab.ProfileViewerAvatar != null)
            {
                string? avatarUrl = null;
                // Only show avatar if user has ShareProfilePicture enabled
                if (App.Settings?.Current?.ShareProfilePicture == true && App.Discord?.IsAuthenticated == true)
                {
                    avatarUrl = App.Discord.GetAvatarUrl(256);
                }

                if (!string.IsNullOrEmpty(avatarUrl))
                {
                    try
                    {
                        var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                        bitmap.BeginInit();
                        bitmap.UriSource = new Uri(avatarUrl);
                        bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                        bitmap.EndInit();
                        DiscordTab.ProfileViewerAvatar.ImageSource = bitmap;
                        SetProfilePictureLoad(ProfilePictureLoad.Loaded);
                    }
                    catch (Exception ex)
                    {
                        App.Logger?.Warning(ex, "Failed to load profile avatar");
                        DiscordTab.ProfileViewerAvatar.ImageSource = null;
                        SetProfilePictureLoad(ProfilePictureLoad.None);
                    }
                }
                else
                {
                    // Nothing to show (not logged in, or ShareProfilePicture off). This path is
                    // fully synchronous, so the empty slot is final - the preset avatar may take
                    // it, and with no preset equipped the card keeps its blank circle.
                    DiscordTab.ProfileViewerAvatar.ImageSource = null;
                    SetProfilePictureLoad(ProfilePictureLoad.None);
                }
            }

            // Name - use V2 unified display name (leaderboard name), never raw provider names
            if (DiscordTab.TxtProfileViewerName != null)
                DiscordTab.TxtProfileViewerName.Text = NeedsDisplayNameRule.FirstName(
                        App.Settings?.Current?.UserDisplayName, App.Discord?.CustomDisplayName, App.Patreon?.DisplayName)
                    ?? (string.IsNullOrEmpty(App.Settings?.Current?.UnifiedId) ? "You" : Loc.Get("account_name_not_set"));

            // Show edit name button for own profile (only if logged in with unified ID)
            if (DiscordTab.BtnChangeDisplayName != null)
                DiscordTab.BtnChangeDisplayName.Visibility = !string.IsNullOrEmpty(App.Settings?.Current?.UnifiedId)
                    ? Visibility.Visible : Visibility.Collapsed;

            // Show delete profile button for own profile (only if logged in with unified ID)
            if (DiscordTab.BtnDeleteProfile != null)
                DiscordTab.BtnDeleteProfile.Visibility = !string.IsNullOrEmpty(App.Settings?.Current?.UnifiedId)
                    ? Visibility.Visible : Visibility.Collapsed;

            // Online status
            if (DiscordTab.TxtProfileViewerOnline != null)
            {
                DiscordTab.TxtProfileViewerOnline.Text = Loc.Get("label_online");
                DiscordTab.TxtProfileViewerOnline.Foreground = new System.Windows.Media.SolidColorBrush(
                    (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#43B581"));
            }
            if (DiscordTab.ProfileOnlineIndicator != null)
                DiscordTab.ProfileOnlineIndicator.Fill = new System.Windows.Media.SolidColorBrush(
                    (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#43B581"));

            // Discord button
            if (DiscordTab.BtnProfileDiscord != null && DiscordTab.TxtProfileDiscordId != null)
            {
                if (App.Settings?.Current?.AllowDiscordDm == true && !string.IsNullOrEmpty(App.Discord?.UserId))
                {
                    DiscordTab.BtnProfileDiscord.Visibility = Visibility.Visible;
                    // Use V2 unified name for consistency, fall back to Discord display
                    DiscordTab.TxtProfileDiscordId.Text = App.Settings?.Current?.UserDisplayName
                        ?? App.Discord.CustomDisplayName ?? App.Discord.UserId;
                    DiscordTab.BtnProfileDiscord.Tag = App.Discord.UserId; // Store ID for click handler
                }
                else
                {
                    DiscordTab.BtnProfileDiscord.Visibility = Visibility.Collapsed;
                }
            }

            // Stats from local data
            var level = App.Settings?.Current?.PlayerLevel ?? 1;
            var localXp = App.Settings?.Current?.PlayerXP ?? 0;
            var xp = App.Progression?.GetTotalXP(level, localXp) ?? localXp;
            var progress = App.Achievements?.Progress;

            if (DiscordTab.TxtProfileViewerLevel != null) DiscordTab.TxtProfileViewerLevel.Text = level.ToString();

            // Rank (own rank from leaderboard, if available)
            if (DiscordTab.TxtProfileViewerRank != null)
            {
                // Prefer server-provided rank (works even beyond top 200)
                var serverRank = App.Leaderboard?.YourRank;
                if (serverRank.HasValue && serverRank.Value > 0)
                {
                    DiscordTab.TxtProfileViewerRank.Text = $"#{serverRank.Value}";
                }
                else
                {
                    // Fallback: scan local entries by unified_id or display name
                    var unifiedId = App.UnifiedUserId;
                    var displayName = App.Settings?.Current?.UserDisplayName;

                    var ownEntry = !string.IsNullOrEmpty(unifiedId)
                        ? App.Leaderboard?.Entries?.FirstOrDefault(e =>
                            e.UnifiedId == unifiedId)
                        : null;

                    ownEntry ??= !string.IsNullOrEmpty(displayName)
                        ? App.Leaderboard?.Entries?.FirstOrDefault(e =>
                            e.DisplayName?.Equals(displayName, StringComparison.OrdinalIgnoreCase) == true)
                        : null;

                    DiscordTab.TxtProfileViewerRank.Text = ownEntry?.Rank > 0 ? $"#{ownEntry.Rank}" : "#-";
                }
            }
            if (DiscordTab.TxtProfileViewerXp != null) DiscordTab.TxtProfileViewerXp.Text = FormatNumber(xp);
            if (DiscordTab.TxtProfileViewerBubbles != null) DiscordTab.TxtProfileViewerBubbles.Text = FormatNumber(progress?.TotalBubblesPopped ?? 0);
            if (DiscordTab.TxtProfileViewerVideos != null)
            {
                var minutes = progress?.TotalVideoMinutes ?? 0;
                DiscordTab.TxtProfileViewerVideos.Text = minutes >= 60 ? $"{minutes / 60:F1}h" : $"{minutes:F0}m";
            }
            if (DiscordTab.TxtProfileViewerGifs != null) DiscordTab.TxtProfileViewerGifs.Text = FormatNumber(progress?.TotalFlashImages ?? 0);
            if (DiscordTab.TxtProfileViewerLockCards != null) DiscordTab.TxtProfileViewerLockCards.Text = FormatNumber(progress?.TotalLockCardsCompleted ?? 0);
            // Free-only count so the patron-exclusive set is never folded into this number.
            // The service also drops a still-locked premium-program badge for a user with no
            // premium access; the no-service fallback matches it (nothing is unlocked without
            // a service to have unlocked it) so the two paths can never print different totals.
            var unlockedCount = App.Achievements?.GetUnlockedCount(exclusive: false) ?? 0;
            var totalCount = App.Achievements?.GetTotalCount(exclusive: false)
                        ?? System.Linq.Enumerable.Count(Models.Achievement.All.Values,
                               a => !a.IsExclusive && !a.IsHidden
                                    && !(a.IsPremiumFeature && App.Patreon?.HasPremiumAccess != true));
            if (DiscordTab.TxtProfileViewerAchievements != null)
            {
                DiscordTab.TxtProfileViewerAchievements.Text = $"{unlockedCount} / {totalCount}";
            }

            // Trainer Card surfaces (redesign Phase 1): hero XP meter, Showcase progress and the
            // "back to me" chip. PlayerXP is progress inside the level; `xp` above is lifetime.
            SetProfileViewingSelf(true);
            UpdateProfileXpMeter(level, localXp);
            UpdateProfileShowcase(unlockedCount, totalCount, progress?.UnlockedAchievements);
            // Phase 2 cosmetics. Applied AFTER UpdateProfileShowcase because both touch the empty
            // pin placeholders and this one is the authority on whether anything is pinned.
            ApplyOwnProfileCosmetics();

            // Patreon badge - use settings tier (works for Discord-only login with linked Patreon)
            var patreonTier = App.Settings?.Current?.PatreonTier ?? (int)(App.Patreon?.CurrentTier ?? 0);
            var hasPatreon = patreonTier >= 1 || App.Patreon?.IsWhitelisted == true;

            if (DiscordTab.ProfilePatreonBadge != null)
            {
                if (patreonTier > 0)
                {
                    DiscordTab.ProfilePatreonBadge.Visibility = Visibility.Visible;
                    DiscordTab.ProfilePatreonBadge.Source = LoadPatreonBadgeImage(patreonTier);
                }
                else
                {
                    DiscordTab.ProfilePatreonBadge.Visibility = Visibility.Collapsed;
                }
            }

            // Patreon tier badge next to Discord button (same as leaderboard)
            if (DiscordTab.ProfilePatreonTierBadge != null)
            {
                if (hasPatreon)
                {
                    DiscordTab.ProfilePatreonTierBadge.Visibility = Visibility.Visible;
                    // Use tier 1 as fallback for whitelisted users with tier 0
                    DiscordTab.ProfilePatreonTierBadge.Source = LoadPatreonBadgeImage(patreonTier > 0 ? patreonTier : 1);
                }
                else
                {
                    DiscordTab.ProfilePatreonTierBadge.Visibility = Visibility.Collapsed;
                }
            }

            // Patreon tier banner (Pink filter / Prime subject images)
            // Shows for tier 1+, tier 2+, tier 3, OR whitelisted users
            if (DiscordTab.ProfilePatreonTierBanner != null && DiscordTab.ImgPatreonTierBanner != null)
            {
                if (hasPatreon)
                {
                    DiscordTab.ProfilePatreonTierBanner.Visibility = Visibility.Visible;
                    try
                    {
                        // Tier 3 = Prime subject, everyone else = Pink filter
                        var bannerImage = patreonTier >= 3 ? "prime subject.webp" : "Pink filter.webp";
                        DiscordTab.ImgPatreonTierBanner.Source = new System.Windows.Media.Imaging.BitmapImage(
                            new Uri($"pack://application:,,,/Resources/{bannerImage}", UriKind.Absolute));
                    }
                    catch (Exception ex)
                    {
                        App.Logger?.Warning(ex, "Failed to load Patreon tier banner image");
                        DiscordTab.ProfilePatreonTierBanner.Visibility = Visibility.Collapsed;
                    }
                }
                else
                {
                    DiscordTab.ProfilePatreonTierBanner.Visibility = Visibility.Collapsed;
                }
            }

            // Load achievement images for own profile
            if (progress?.UnlockedAchievements != null && progress.UnlockedAchievements.Count > 0)
            {
                LoadProfileAchievementImages(progress.UnlockedAchievements);
            }
            else
            {
                if (DiscordTab.ProfileAchievementGrid != null) DiscordTab.ProfileAchievementGrid.ItemsSource = null;
                if (DiscordTab.TxtNoAchievements != null)
                {
                    DiscordTab.TxtNoAchievements.Text = Loc.Get("label_no_achievements_yet");
                    DiscordTab.TxtNoAchievements.Visibility = Visibility.Visible;
                }
            }
        }

        private void DisplayProfileEntry(Services.LeaderboardEntry entry)
        {
            try
            {
            if (DiscordTab.ProfileCardWrapper != null) DiscordTab.ProfileCardWrapper.Visibility = Visibility.Visible;
            if (DiscordTab.NoProfileSelected != null) DiscordTab.NoProfileSelected.Visibility = Visibility.Collapsed;

            // OG user animated border
            if (DiscordTab.OgBorderContainer != null)
            {
                DiscordTab.OgBorderContainer.Visibility = entry.IsSeason0Og
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                // Starting/stopping the rotation is ApplyOgBorderLoop's job (PR-5): it also
                // parks the loop when the tab is hidden, the window is inactive or the user
                // turned motion down. See MainWindow.ProfileFx.cs.
                ApplyOgBorderLoop();
            }
            // OG GOOD GIRL banner badge next to name
            if (DiscordTab.OgBannerBadge != null)
            {
                DiscordTab.OgBannerBadge.Visibility = entry.IsSeason0Og ? Visibility.Visible : Visibility.Collapsed;
            }

            // Staff/whitelist pills: the leaderboard entry doesn't carry these, so clear the
            // previous card's pills now; the /user/lookup round-trip below repaints them
            // (own card gets local values immediately in the isOwnProfile branch further down).
            ApplyProfileIdentityBadges(false, null, false);

            // Avatar - clear previous, will be loaded async by the /user/lookup round-trip below.
            // The slot is marked PENDING for exactly that window: cosmetics are applied
            // synchronously at the bottom of this method, and an empty bubble that a load is still
            // on its way to fill is NOT free for the preset avatar to claim (#847). When there is
            // no name to look up nothing is coming, so the empty slot is final instead.
            var avatarLookupPending = !string.IsNullOrEmpty(entry.DisplayName);
            if (DiscordTab.ProfileViewerAvatar != null)
            {
                DiscordTab.ProfileViewerAvatar.ImageSource = null;
            }
            SetProfilePictureLoad(avatarLookupPending ? ProfilePictureLoad.Pending : ProfilePictureLoad.None);

            // Name
            if (DiscordTab.TxtProfileViewerName != null)
                DiscordTab.TxtProfileViewerName.Text = entry.DisplayName ?? "Unknown";

            // Online status (from cached data initially)
            if (DiscordTab.TxtProfileViewerOnline != null)
            {
                DiscordTab.TxtProfileViewerOnline.Text = entry.IsOnline ? "Online" : "Offline";
                DiscordTab.TxtProfileViewerOnline.Foreground = new System.Windows.Media.SolidColorBrush(
                    (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(
                        entry.IsOnline ? "#43B581" : "#747F8D"));
            }
            if (DiscordTab.ProfileOnlineIndicator != null)
                DiscordTab.ProfileOnlineIndicator.Fill = new System.Windows.Media.SolidColorBrush(
                    (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(
                        entry.IsOnline ? "#43B581" : "#747F8D"));

            // Trigger async lookup to get fresh online status and avatar
            if (avatarLookupPending)
            {
                _ = RefreshProfileViewerAsync(entry.DisplayName!);
            }

            // Discord button (only if they have it and allow DMs)
            if (DiscordTab.BtnProfileDiscord != null && DiscordTab.TxtProfileDiscordId != null)
            {
                if (entry.HasDiscord && !string.IsNullOrEmpty(entry.DiscordId))
                {
                    DiscordTab.BtnProfileDiscord.Visibility = Visibility.Visible;
                    DiscordTab.TxtProfileDiscordId.Text = entry.DisplayName ?? "Message on Discord";
                    DiscordTab.BtnProfileDiscord.Tag = entry.DiscordId; // Store ID for click handler
                }
                else
                {
                    DiscordTab.BtnProfileDiscord.Visibility = Visibility.Collapsed;
                }
            }

            // Stats
            if (DiscordTab.TxtProfileViewerLevel != null) DiscordTab.TxtProfileViewerLevel.Text = entry.Level.ToString();

            // Rank
            if (DiscordTab.TxtProfileViewerRank != null)
            {
                DiscordTab.TxtProfileViewerRank.Text = entry.Rank > 0 ? $"#{entry.Rank}" : "#-";
            }
            if (DiscordTab.TxtProfileViewerXp != null) DiscordTab.TxtProfileViewerXp.Text = entry.XpDisplay;
            if (DiscordTab.TxtProfileViewerBubbles != null) DiscordTab.TxtProfileViewerBubbles.Text = entry.BubblesPoppedDisplay;
            if (DiscordTab.TxtProfileViewerVideos != null)
            {
                var hours = entry.VideoMinutes / 60.0;
                DiscordTab.TxtProfileViewerVideos.Text = hours >= 1 ? $"{hours:F1}h" : $"{entry.VideoMinutes:F0}m";
            }
            if (DiscordTab.TxtProfileViewerGifs != null) DiscordTab.TxtProfileViewerGifs.Text = entry.GifsSpawnedDisplay;
            if (DiscordTab.TxtProfileViewerLockCards != null) DiscordTab.TxtProfileViewerLockCards.Text = entry.LockCardsCompleted.ToString();
            if (DiscordTab.TxtProfileViewerAchievements != null) DiscordTab.TxtProfileViewerAchievements.Text = entry.AchievementsDisplay;

            // Check if this is the current user's profile - if so, use local Patreon data
            // which is more accurate than leaderboard cache
            var isOwnProfile = entry.DisplayName?.Equals(
                App.Settings?.Current?.UserDisplayName, StringComparison.OrdinalIgnoreCase) == true;

            // Edit name button - only visible on own profile
            if (DiscordTab.BtnChangeDisplayName != null)
                DiscordTab.BtnChangeDisplayName.Visibility = isOwnProfile && !string.IsNullOrEmpty(App.Settings?.Current?.UnifiedId)
                    ? Visibility.Visible : Visibility.Collapsed;

            // Delete profile button - only visible on own profile
            if (DiscordTab.BtnDeleteProfile != null)
                DiscordTab.BtnDeleteProfile.Visibility = isOwnProfile && !string.IsNullOrEmpty(App.Settings?.Current?.UnifiedId)
                    ? Visibility.Visible : Visibility.Collapsed;

            int tierToUse;
            bool hasPatreonAccess;

            if (isOwnProfile)
            {
                // Use local Patreon data for own profile
                tierToUse = App.Settings?.Current?.PatreonTier ?? (int)(App.Patreon?.CurrentTier ?? 0);
                hasPatreonAccess = tierToUse >= 1 || App.Patreon?.IsWhitelisted == true;
                ApplyProfileIdentityBadges(App.Discord?.IsStaff == true, App.Discord?.StaffRole, App.Patreon?.IsWhitelisted == true);
            }
            else
            {
                // Use leaderboard entry data for other users
                tierToUse = entry.PatreonTier;
                hasPatreonAccess = entry.IsPatreon && entry.PatreonTier >= 1;
            }

            // Patreon badge (next to Level/Rank)
            if (DiscordTab.ProfilePatreonBadge != null)
            {
                if (hasPatreonAccess && tierToUse > 0)
                {
                    DiscordTab.ProfilePatreonBadge.Visibility = Visibility.Visible;
                    DiscordTab.ProfilePatreonBadge.Source = LoadPatreonBadgeImage(tierToUse);
                }
                else
                {
                    DiscordTab.ProfilePatreonBadge.Visibility = Visibility.Collapsed;
                }
            }

            // Patreon tier badge next to Discord button (same as leaderboard)
            if (DiscordTab.ProfilePatreonTierBadge != null)
            {
                if (hasPatreonAccess)
                {
                    DiscordTab.ProfilePatreonTierBadge.Visibility = Visibility.Visible;
                    // Use tier 1 as fallback for whitelisted users with tier 0
                    DiscordTab.ProfilePatreonTierBadge.Source = LoadPatreonBadgeImage(tierToUse > 0 ? tierToUse : 1);
                }
                else
                {
                    DiscordTab.ProfilePatreonTierBadge.Visibility = Visibility.Collapsed;
                }
            }

            // Patreon tier banner (Pink filter / Prime subject images)
            // Shows for any Patreon supporter (tier 1+)
            if (DiscordTab.ProfilePatreonTierBanner != null && DiscordTab.ImgPatreonTierBanner != null)
            {
                if (hasPatreonAccess)
                {
                    DiscordTab.ProfilePatreonTierBanner.Visibility = Visibility.Visible;
                    try
                    {
                        // Tier 3 = Prime subject, everyone else = Pink filter
                        var bannerImage = tierToUse >= 3 ? "prime subject.webp" : "Pink filter.webp";
                        DiscordTab.ImgPatreonTierBanner.Source = new System.Windows.Media.Imaging.BitmapImage(
                            new Uri($"pack://application:,,,/Resources/{bannerImage}", UriKind.Absolute));
                    }
                    catch
                    {
                        DiscordTab.ProfilePatreonTierBanner.Visibility = Visibility.Collapsed;
                    }
                }
                else
                {
                    DiscordTab.ProfilePatreonTierBanner.Visibility = Visibility.Collapsed;
                }
            }

            // We don't have detailed achievement list from leaderboard, just the count
            // So hide the achievement grid for other users or show placeholder
            if (DiscordTab.ProfileAchievementGrid != null)
            {
                DiscordTab.ProfileAchievementGrid.ItemsSource = null;
            }
            if (DiscordTab.TxtNoAchievements != null)
            {
                DiscordTab.TxtNoAchievements.Text = $"{entry.AchievementsCount} achievements unlocked";
                DiscordTab.TxtNoAchievements.Visibility = Visibility.Visible;
            }

            // Trainer Card surfaces (redesign Phase 1). The leaderboard hands out a count, not the
            // unlocked ids, so the Showcase's "next up" line stays hidden for other people's cards.
            //
            // entry.Xp is LIFETIME xp — it is exactly what the client uploads via
            // ProgressionService.GetTotalXP, and it is what the ledger's "XP" row shows. The hero
            // meter wants progress INSIDE the current level, so run it back through the documented
            // inverse; feeding it the lifetime value pins every searched card's bar at 100%.
            SetProfileViewingSelf(isOwnProfile);
            UpdateProfileXpMeter(
                entry.Level,
                App.Progression?.GetCurrentLevelXP(entry.Level, entry.Xp) ?? 0);
            UpdateProfileShowcase(
                entry.AchievementsCount,
                App.Achievements?.GetTotalCount(exclusive: false)
                    ?? System.Linq.Enumerable.Count(Models.Achievement.All.Values,
                           a => !a.IsExclusive && !a.IsHidden
                                && !(a.IsPremiumFeature && App.Patreon?.HasPremiumAccess != true)),
                isOwnProfile ? App.Achievements?.Progress?.UnlockedAchievements : null);

            // Phase 2 cosmetics. The leaderboard entry carries none, so someone else's card starts
            // bare and is dressed by the /user/lookup round-trip already in flight above; your own
            // card is dressed from settings immediately and never waits on the network.
            if (isOwnProfile) ApplyOwnProfileCosmetics();
            else ApplyViewedProfileCosmetics(null);
            }
            catch (Exception ex)
            {
                App.Logger?.Error(ex, "DisplayProfileEntry failed for {Name}", entry?.DisplayName);
            }
        }

        /// <summary>
        /// Toggle the STAFF and WHITELISTED identity pills on the hero card. The staff pill's
        /// border (and label tint) encodes the tier: owner = purple, admin = crimson,
        /// support = blue. A server too old to send staff_role but flagging is_staff falls
        /// back to the admin look.
        /// </summary>
        private void ApplyProfileIdentityBadges(bool isStaff, string? staffRole, bool isWhitelisted)
        {
            if (DiscordTab.StaffBadge != null)
            {
                var visible = isStaff || !string.IsNullOrEmpty(staffRole);
                DiscordTab.StaffBadge.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                if (visible)
                {
                    var (from, to, text) = (staffRole ?? "admin") switch
                    {
                        "owner" => ("#8A2BE2", "#C77DFF", "#D9B8FF"),
                        "support" => ("#2F86FF", "#6FC3FF", "#B8D9FF"),
                        _ => ("#DC143C", "#FF6B85", "#FFB3C2"),
                    };
                    var brush = new System.Windows.Media.LinearGradientBrush(
                        (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(from),
                        (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(to),
                        new Point(0, 0), new Point(1, 1));
                    brush.Freeze();
                    DiscordTab.StaffBadge.BorderBrush = brush;
                    if (DiscordTab.StaffBadgeLabel != null)
                    {
                        var fg = new System.Windows.Media.SolidColorBrush(
                            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(text));
                        fg.Freeze();
                        DiscordTab.StaffBadgeLabel.Foreground = fg;
                    }
                }
            }
            if (DiscordTab.WhitelistBadge != null)
                DiscordTab.WhitelistBadge.Visibility = isWhitelisted ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// Refresh profile viewer with fresh data from server (online status, avatar)
        /// </summary>
        private async Task RefreshProfileViewerAsync(string displayName)
        {
            try
            {
                var lookup = await App.Leaderboard?.LookupUserAsync(displayName);
                if (lookup == null)
                {
                    await Dispatcher.InvokeAsync(() => ResolveProfilePictureUnavailable(displayName));
                    return;
                }

                // Update on UI thread
                await Dispatcher.InvokeAsync(() =>
                {
                    // Verify we're still showing this user (user may have clicked away)
                    if (DiscordTab.TxtProfileViewerName?.Text != displayName) return;

                    // Update online status
                    if (DiscordTab.TxtProfileViewerOnline != null)
                    {
                        DiscordTab.TxtProfileViewerOnline.Text = lookup.IsOnline ? "Online" : "Offline";
                        DiscordTab.TxtProfileViewerOnline.Foreground = new System.Windows.Media.SolidColorBrush(
                            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(
                                lookup.IsOnline ? "#43B581" : "#747F8D"));
                    }
                    if (DiscordTab.ProfileOnlineIndicator != null)
                    {
                        DiscordTab.ProfileOnlineIndicator.Fill = new System.Windows.Media.SolidColorBrush(
                            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(
                                lookup.IsOnline ? "#43B581" : "#747F8D"));
                    }

                    // Load avatar if available
                    if (DiscordTab.ProfileViewerAvatar != null)
                    {
                        string? avatarUrl = lookup.AvatarUrl;

                        // Fallback: if viewing own profile and server didn't return avatar, use local Discord avatar
                        // BUT only if user has ShareProfilePicture enabled (respect their privacy setting)
                        if (string.IsNullOrEmpty(avatarUrl) && App.Settings?.Current?.ShareProfilePicture == true)
                        {
                            var ownDisplayName = App.Settings?.Current?.UserDisplayName
                                               ?? App.Discord?.CustomDisplayName
                                               ?? App.Discord?.DisplayName
                                               ?? App.Patreon?.DisplayName;
                            if (displayName.Equals(ownDisplayName, StringComparison.OrdinalIgnoreCase) && App.Discord?.IsAuthenticated == true)
                            {
                                avatarUrl = App.Discord.GetAvatarUrl(256);
                            }
                        }

                        if (!string.IsNullOrEmpty(avatarUrl))
                        {
                            try
                            {
                                var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                                bitmap.BeginInit();
                                bitmap.UriSource = new Uri(avatarUrl);
                                bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                                bitmap.EndInit();
                                DiscordTab.ProfileViewerAvatar.ImageSource = bitmap;
                                // The picture landed: it evicts any preset painted while the slot
                                // was still empty, and the cosmetics re-applied below leave it be.
                                SetProfilePictureLoad(ProfilePictureLoad.Loaded);
                            }
                            catch (Exception ex)
                            {
                                App.Logger?.Warning(ex, "Failed to load profile avatar from {Host}", UrlLog.Host(avatarUrl));
                                DiscordTab.ProfileViewerAvatar.ImageSource = null;
                                SetProfilePictureLoad(ProfilePictureLoad.None);
                            }
                        }
                        else
                        {
                            // No avatar URL - clear any previous image. The lookup is back, so this
                            // is a definitive "no picture" and the preset avatar may take the slot.
                            DiscordTab.ProfileViewerAvatar.ImageSource = null;
                            SetProfilePictureLoad(ProfilePictureLoad.None);
                        }
                    }

                    // Trainer Card cosmetics (Phase 2). Your own card is dressed from settings
                    // instead: the local copy is what you just picked in the Customize dialog and
                    // the server echo may still be a sync behind it.
                    var ownName = App.Settings?.Current?.UserDisplayName
                                  ?? App.Discord?.CustomDisplayName
                                  ?? App.Discord?.DisplayName
                                  ?? App.Patreon?.DisplayName;
                    if (!string.IsNullOrEmpty(ownName) &&
                        displayName.Equals(ownName, StringComparison.OrdinalIgnoreCase))
                    {
                        ApplyOwnProfileCosmetics();
                        ApplyProfileIdentityBadges(App.Discord?.IsStaff == true, App.Discord?.StaffRole, App.Patreon?.IsWhitelisted == true);
                    }
                    else
                    {
                        ApplyViewedProfileCosmetics(lookup.Cosmetics);
                        ApplyProfileIdentityBadges(lookup.IsStaff, lookup.StaffRole, lookup.IsWhitelisted);
                    }

                    // Load achievements from lookup result (for other users)
                    if (lookup.Achievements != null && lookup.Achievements.Count > 0)
                    {
                        var achievementSet = new HashSet<string>(lookup.Achievements);
                        LoadProfileAchievementImages(achievementSet);
                    }
                    else if (lookup.AchievementsCount > 0)
                    {
                        // Fallback: server returned count but no list (shouldn't happen with updated server)
                        if (DiscordTab.TxtNoAchievements != null)
                        {
                            DiscordTab.TxtNoAchievements.Text = $"{lookup.AchievementsCount} achievements unlocked";
                            DiscordTab.TxtNoAchievements.Visibility = Visibility.Visible;
                        }
                        if (DiscordTab.ProfileAchievementGrid != null)
                        {
                            DiscordTab.ProfileAchievementGrid.ItemsSource = null;
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                App.Logger?.Warning(ex, "Failed to refresh profile viewer for {Name}", displayName);
                try
                {
                    await Dispatcher.InvokeAsync(() => ResolveProfilePictureUnavailable(displayName));
                }
                catch { /* shutting down - nothing left to repaint */ }
            }
        }

        /// <summary>
        /// Closes out a picture load that came back with nothing - a lookup that returned null or
        /// threw. Without it the slot would sit <see cref="ProfilePictureLoad.Pending"/> forever and
        /// the preset avatar (or the blank circle) could never take it, so a user whose lookup fails
        /// would be stuck with whatever the previous card left behind.
        ///
        /// Guarded by the same "are we still showing this user" check as the success path: a card
        /// the viewer has already navigated away from owns nothing on screen.
        /// </summary>
        private void ResolveProfilePictureUnavailable(string displayName)
        {
            try
            {
                if (DiscordTab?.TxtProfileViewerName?.Text != displayName) return;

                if (DiscordTab.ProfileViewerAvatar != null)
                    DiscordTab.ProfileViewerAvatar.ImageSource = null;
                SetProfilePictureLoad(ProfilePictureLoad.None);

                // Repaint so the now-free slot gets what it should have had all along.
                if (_profileViewingSelf) ApplyOwnProfileCosmetics();
                else ApplyViewedProfileCosmetics(null);
            }
            catch (Exception ex) { App.Logger?.Debug("ResolveProfilePictureUnavailable: {E}", ex.Message); }
        }

        private System.Windows.Media.Imaging.BitmapImage? LoadPatreonBadgeImage(int tier)
        {
            try
            {
                var imageName = tier switch
                {
                    1 => "Patreon tier1.png",
                    2 => "Patreon tier2.png",
                    3 => "Patreon tier3.png",
                    _ => "Patreon tier1.png"
                };
                return new System.Windows.Media.Imaging.BitmapImage(
                    new Uri($"pack://application:,,,/Resources/{imageName}", UriKind.Absolute));
            }
            catch
            {
                return null;
            }
        }

        private void LoadProfileAchievementImages(HashSet<string>? unlockedAchievements)
        {
            if (DiscordTab.ProfileAchievementGrid == null) return;

            if (unlockedAchievements == null || unlockedAchievements.Count == 0)
            {
                DiscordTab.ProfileAchievementGrid.ItemsSource = null;
                if (DiscordTab.TxtNoAchievements != null) DiscordTab.TxtNoAchievements.Visibility = Visibility.Visible;
                return;
            }

            if (DiscordTab.TxtNoAchievements != null) DiscordTab.TxtNoAchievements.Visibility = Visibility.Collapsed;

            var achievementItems = new List<object>();
            foreach (var achievementId in unlockedAchievements)
            {
                var achievement = Models.Achievement.All.Values.FirstOrDefault(a => a.Id == achievementId);
                if (achievement != null)
                {
                    var image = LoadAchievementImage(achievement.ImageName);
                    if (image != null)
                    {
                        achievementItems.Add(new ProfileAchievementTile
                        {
                            Id = achievement.Id,
                            Name = App.Mods?.MakeModAware(achievement.Name) ?? achievement.Name,
                            Image = image
                        });
                    }
                }
            }

            DiscordTab.ProfileAchievementGrid.ItemsSource = achievementItems;
        }

        private string FormatNumber(double number)
        {
            if (number >= 1_000_000) return $"{number / 1_000_000:F1}M";
            if (number >= 1_000) return $"{number / 1_000:F1}k";
            return number.ToString("N0");
        }

        #endregion

        /// <summary>
        /// Toggles the integrated browser's audio (BambiCloud / HypnoTube video).
        /// Persists to <see cref="AppSettings.BrowserVideoMuted"/> and applies live via
        /// CoreWebView2.IsMuted (the BrowserService re-applies it on init too).
        /// </summary>
        internal void BtnMuteBrowser_Click(object sender, RoutedEventArgs e)
        {
            var muted = !(App.Settings?.Current?.BrowserVideoMuted ?? false);
            if (App.Settings?.Current != null) App.Settings.Current.BrowserVideoMuted = muted;
            if (_browser != null) _browser.IsAudioMuted = muted;
            App.Settings?.Save();
            SyncBrowserMuteIcon();
        }

        /// <summary>Updates the header mute glyph to match the saved preference.</summary>
        internal void SyncBrowserMuteIcon()
        {
            if (SettingsTab?.TxtBrowserMute == null) return;
            SettingsTab.TxtBrowserMute.Text = App.Settings?.Current?.BrowserVideoMuted == true ? "🔇" : "🔊";
        }

        internal async void BtnPopOutBrowser_Click(object sender, RoutedEventArgs e)
        {
            // Block in offline mode (#867: with a toast - this used to be a dead button)
            if (App.Settings?.Current?.OfflineMode == true)
            {
                NotifyBrowserBlockedOffline();
                return;
            }

            // Lazy-load browser on first pop-out
            if (!_browserInitialized)
            {
                await InitializeBrowserAsync();
            }

            if (_browser?.WebView == null) return;

            // If already popped out, bring the window to front
            if (_browserPopoutWindow != null)
            {
                _browserPopoutWindow.Activate();
                return;
            }

            try
            {
                // Remove WebView from embedded container
                if (SettingsTab.BrowserContainer.Children.Contains(_browser.WebView))
                {
                    SettingsTab.BrowserContainer.Children.Remove(_browser.WebView);
                }

                // Show placeholder in the embedded container
                SettingsTab.BrowserLoadingText.Text = Loc.Get("label_browser_popped_out_nclick_to_focus_window");
                SettingsTab.BrowserLoadingText.Visibility = Visibility.Visible;

                // Create popup window
                _browserPopoutWindow = new Window
                {
                    Title = Loc.Get("title_browser_window"),
                    Width = 1024,
                    Height = 768,
                    MinWidth = 400,
                    MinHeight = 300,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1A, 0x1A, 0x2E)),
                    Content = _browser.WebView
                };
                // Maximize / fullscreen must not ask the render thread for video memory (#1504).
                Services.Browser.BrowserHostSurface.UseSoftwareTarget(_browserPopoutWindow);

                // Handle window CLOSING (before close) - detach WebView to prevent parent/child errors
                _browserPopoutWindow.Closing += (s, args) =>
                {
                    // Exit browser fullscreen first if the popout is being closed while fullscreen
                    if (_isBrowserFullscreen && _browserFullscreenWasPopout)
                    {
                        _isBrowserFullscreen = false;
                        _browserFullscreenWasPopout = false;
                        if (_browser != null)
                            _browser.ZoomFactor = _browserPreFullscreenZoom;
                    }

                    if (_browserPopoutWindow != null)
                    {
                        // CRITICAL: Remove WebView from window content BEFORE closing
                        // This prevents "window is a parent/child of another" errors
                        _browserPopoutWindow.Content = null;
                    }
                };

                // Handle window CLOSED (after close) - return browser to embedded container
                _browserPopoutWindow.Closed += (s, args) =>
                {
                    if (_browser?.WebView != null)
                    {
                        // Add back to embedded container
                        if (!SettingsTab.BrowserContainer.Children.Contains(_browser.WebView))
                        {
                            SettingsTab.BrowserContainer.Children.Add(_browser.WebView);
                        }
                        SettingsTab.BrowserLoadingText.Visibility = Visibility.Collapsed;
                        // The page is back in the card, so the card cannot stay shut over it.
                        RevealDashboardBrowser("popout-closed");
                    }
                    _browserPopoutWindow = null;
                    SettingsTab.BtnPopOutBrowser.Content = Loc.Get("btn_pop_out");
                    SettingsTab.BtnPopOutBrowser.ToolTip = Loc.Get("tooltip_pop_out_browser_to_resizable_window");
                };

                // Update button to show it's popped out
                SettingsTab.BtnPopOutBrowser.Content = Loc.Get("btn_focus");
                SettingsTab.BtnPopOutBrowser.ToolTip = Loc.Get("tooltip_browser_is_popped_out_click_to_focus");

                _browserPopoutWindow.Show();
                App.Logger?.Information("Browser popped out to separate window");
            }
            catch (Exception ex)
            {
                App.Logger?.Error(ex, "Failed to pop out browser");
                // Try to restore browser to container
                if (_browser?.WebView != null && !SettingsTab.BrowserContainer.Children.Contains(_browser.WebView))
                {
                    SettingsTab.BrowserContainer.Children.Add(_browser.WebView);
                    SettingsTab.BrowserLoadingText.Visibility = Visibility.Collapsed;
                }
                _browserPopoutWindow = null;
            }
        }

        private readonly Services.Browser.BrowserFullscreenGate _browserFsGate = new();

        /// <summary>
        /// The ONLY way a WebView2 event asks for a fullscreen change (#1565 #1570 #1585 #1589 #1596).
        /// It records the wish and posts one drain at Normal priority, so the reparent, the Show and
        /// the resize renders run after the WebView2 callback has returned, never nested inside it.
        /// </summary>
        private void RequestBrowserFullscreen(bool isFullscreen)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => RequestBrowserFullscreen(isFullscreen)));
                return;
            }
            var now = Environment.TickCount64;
            if (isFullscreen)
            {
                _browserFsGate.NoteEnterWish(now);
            }
            else if (_browserFsGate.HoldsExit(now))
            {
                // ccp-bugs #1649: the reparent into the host dropped the takeover page's fullscreen
                // for a moment. Keep the host; the takeover re-check asks the page back in.
                App.Logger?.Information("Web takeover fullscreen: page exit held during the enter");
                return;
            }
            if (!_browserFsGate.Request(isFullscreen)) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(DrainBrowserFullscreenRequest));
        }

        /// <summary>
        /// Asks a takeover page back into HTML5 fullscreen if the reparent knocked it out (#1649).
        /// Runs a short while after the enter and again once the hold is over; it does nothing when
        /// the page is already fullscreen, the takeover was stopped, the video ended, or a newer
        /// enter or exit started. A refused request is logged like the takeover's own.
        /// </summary>
        private void ReassertTakeoverFullscreenLater(int transition)
        {
            foreach (var delayMs in new[] { 700L, Services.Browser.BrowserFullscreenGate.TakeoverHoldMs + 200 })
            {
                var timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
                {
                    Interval = TimeSpan.FromMilliseconds(delayMs),
                };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    if (!_browserFsGate.IsCurrent(transition) || !_isBrowserFullscreen) return;
                    try { _ = _browser?.WebView?.CoreWebView2?.ExecuteScriptAsync(TakeoverFullscreenReassertScript); }
                    catch (Exception ex) { App.Logger?.Debug("Takeover fullscreen re-check failed: {Error}", ex.Message); }
                };
                timer.Start();
            }
        }

        private bool _takeoverFsGestureRetried;

        /// <summary>
        /// BUG-HG326JRX2V (7.3.2): a takeover the AI starts carries no user gesture, so a page like
        /// Hypnotube refuses <c>requestFullscreen</c> ("TypeError", activation false). Ask once more
        /// through the DevTools protocol with <c>userGesture</c>, which runs the same re-check script
        /// as if the player had clicked. The re-check gives up on its own when the takeover was
        /// stopped or the clip ended, and a second refusal is logged as "recheck" and never retried.
        /// ccp-bugs #1699 #1710: the gesture alone was still refused. Chromium also refuses HTML
        /// fullscreen from a view without keyboard focus (SuppressFullscreenFromUnfocusedView), and
        /// an app-started takeover plays while the player is in another window. So the retry first
        /// brings the panel forward (only when it is on screen and not minimised) and focuses the
        /// WebView, the same foreground the takeover takes anyway once fullscreen is granted.
        /// </summary>
        private async void RetryTakeoverFullscreenWithGesture()
        {
            try
            {
                if (!_browserFsGate.TakeoverArmed(Environment.TickCount64)) return;
                var web = _browser?.WebView;
                if (web?.CoreWebView2 == null) return;
                var host = Window.GetWindow(web);
                bool raised = host != null && Services.Browser.TakeoverFullscreenRetry.ShouldRaiseHost(
                    host.IsVisible, host.WindowState == WindowState.Minimized, host.IsActive);
                if (raised) TakeForegroundForTakeover(host!);
                try { web.Focus(); } catch (Exception ex) { App.Logger?.Debug("Takeover WebView focus failed: {Error}", ex.Message); }
                App.Logger?.Information(
                    "Web takeover fullscreen: one retry as a user gesture (raised = {Raised}, active = {Active}, focused = {Focused})",
                    raised, host?.IsActive, web.IsKeyboardFocusWithin);
                // Focus reaches the browser process asynchronously; the gesture is made after it.
                await System.Threading.Tasks.Task.Delay(Services.Browser.TakeoverFullscreenRetry.FocusSettleMs);
                if (!_browserFsGate.TakeoverArmed(Environment.TickCount64)) return;
                var core = _browser?.WebView?.CoreWebView2;
                if (core == null) return;
                await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                    Services.Browser.TakeoverFullscreenRetry.EvaluateParams(TakeoverFullscreenReassertScript));
            }
            catch (Exception ex) { App.Logger?.Debug("Takeover fullscreen gesture retry failed: {Error}", ex.Message); }
        }

        [DllImport("user32.dll", EntryPoint = "AttachThreadInput")]
        private static extern bool AttachThreadInputForTakeover(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("kernel32.dll", EntryPoint = "GetCurrentThreadId")]
        private static extern uint CurrentThreadIdForTakeover();

        /// <summary>
        /// Brings the window hosting the takeover's WebView to the foreground, borrowing the current
        /// foreground thread's input state for one call when Windows' foreground lock refuses
        /// (same move as <c>ChaosWebViewHost.BringToFront</c>). Never changes a Topmost claim.
        /// </summary>
        private static void TakeForegroundForTakeover(Window host)
        {
            try
            {
                var hwnd = new WindowInteropHelper(host).Handle;
                if (hwnd == IntPtr.Zero) { host.Activate(); return; }
                if (!SetForegroundWindow(hwnd) && GetForegroundWindow() != hwnd)
                {
                    uint fgThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
                    uint ourThread = CurrentThreadIdForTakeover();
                    if (fgThread != 0 && fgThread != ourThread && AttachThreadInputForTakeover(ourThread, fgThread, true))
                    {
                        try { SetForegroundWindow(hwnd); }
                        finally { AttachThreadInputForTakeover(ourThread, fgThread, false); }
                    }
                }
                host.Activate();
            }
            catch (Exception ex) { App.Logger?.Debug("Takeover foreground failed: {Error}", ex.Message); }
        }

        private const string TakeoverFullscreenReassertScript = @"
            (function() {
                if (window._ccpTakeoverStopped || document.fullscreenElement || document.webkitFullscreenElement) return;
                var v = document.querySelector('video');
                if (!v || v.ended || !v.requestFullscreen) return;
                try { if (window.__ccpTakeoverFsRearm) window.__ccpTakeoverFsRearm(); } catch (_) {}
                try {
                    var p = v.requestFullscreen();
                    if (p && p.catch) p.catch(function(err) {
                        try {
                            window.chrome.webview.postMessage(JSON.stringify({
                                type: 'fsDenied',
                                reason: 'recheck ' + String((err && ((err.name || '') + ': ' + (err.message || ''))) || err).slice(0, 80),
                                activation: !!(navigator.userActivation && navigator.userActivation.isActive),
                                focus: document.hasFocus() }));
                        } catch (_) {}
                    });
                } catch (_) {}
            })();";

        private void DrainBrowserFullscreenRequest()
        {
            var wish = _browserFsGate.Take();
            if (!Services.Browser.BrowserFullscreenGate.ShouldApply(wish, _isBrowserFullscreen)) return;
            try { HandleBrowserFullscreenChanged(wish!.Value); }
            catch (Exception ex) { App.Logger?.Error(ex, "Browser fullscreen change failed"); }
        }

        private void HandleBrowserFullscreenChanged(bool isFullscreen)
        {
            if (_browser?.WebView == null) return;

            // A late fullscreen event from the stopped page must not reopen a topmost host.
            if (isFullscreen && Services.Browser.RemoteBrowserStopRule.RefuseFullscreen(
                RemoteControlOverlay.Visibility == Visibility.Visible, _remoteBrowserVideoActive,
                _browserFsGate.TakeoverArmed(Environment.TickCount64)))
            {
                App.Logger?.Information("Browser fullscreen refused under the remote card (no takeover armed)");
                _ = _browser.ExitFullscreenAsync();
                _browser.ClearFullscreenRegistration();
                return;
            }

            if (isFullscreen)
            {
                // No display CLONE here any more (#1565 #1570 #1585). Flipping the Windows display
                // topology (SetDisplayConfig) on every fullscreen reset every monitor and GPU device
                // while this window was being shown and maximized; WPF's render thread died
                // (UCEERR_RENDERTHREADFAILURE) or stopped answering, and a session that died in clone
                // mode left the player's monitors cloned at the smallest resolution. The video now
                // fills the monitor the app is on.
                //
                // Always reparent - single-monitor users still need real full-monitor fullscreen,
                // otherwise HT's HTML5 fullscreen just renders inside the dashboard cell. The
                // dblclick exit works via the JS click-pair detector + ccp_exit_fullscreen
                // WebMessage path (window._ccpForcedFs flag covers the case where the page lost
                // HTML5 fullscreen during reparent).
                EnterBrowserFullscreen();
            }
            else
            {
                ExitBrowserFullscreen();
            }
        }

        /// <summary>
        /// Maximizes the fullscreen host one dispatcher turn after it was shown or restyled, in place
        /// of the old nested <c>Dispatcher.Invoke(() =&gt; { }, Render)</c> pump. That pump ran every
        /// queued Normal job (a chat scroll calling UpdateLayout, a SizeToContent window resizing)
        /// in the middle of the switch, which is where every hang report stops. A newer enter or
        /// exit, or a closed window, makes the step stand down.
        /// </summary>
        private void MaximizeBrowserFullscreenHostLater(Window host, int transition)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                if (!_browserFsGate.IsCurrent(transition) || !_isBrowserFullscreen
                    || !ReferenceEquals(host, _browserPopoutWindow) || new System.Windows.Interop.WindowInteropHelper(host).Handle == IntPtr.Zero) return;
                try { host.WindowState = WindowState.Maximized; }
                catch (Exception ex) { App.Logger?.Debug("Browser fullscreen maximize failed: {Error}", ex.Message); }
            }));
        }

        /// <summary>The live copies of the fullscreen video on the other content screens (#1639).</summary>
        private Services.Browser.BrowserFullscreenMirrors? _browserFsMirrors;

        /// <summary>
        /// With more than one "Show content on" screen, every other one gets a live copy of the
        /// fullscreen host (ccp-bugs #1639), as the display clone gave up to 7.2.3, but without
        /// touching the display topology (#1565) and without a second player (sound stays on the
        /// host). Queued at Background, after the maximize step, never inside the switch itself;
        /// a newer enter or exit, or a closed host, makes it stand down.
        /// </summary>
        private void ShowBrowserFullscreenMirrorsLater(Window host, int transition)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (!_browserFsGate.IsCurrent(transition) || !_isBrowserFullscreen
                    || !ReferenceEquals(host, _browserPopoutWindow)) return;
                var hwnd = new WindowInteropHelper(host).Handle;
                if (hwnd == IntPtr.Zero) return;
                CloseBrowserFullscreenMirrors();
                try
                {
                    var content = App.GetGlobalScreens();
                    var extra = Services.Browser.BrowserFullscreenMirrorRule.ExtraScreens(
                        System.Windows.Forms.Screen.FromHandle(hwnd).DeviceName, content.Select(s => s.DeviceName));
                    if (extra.Count == 0) return;
                    var mirrors = new Services.Browser.BrowserFullscreenMirrors(hwnd,
                        focusHost: () => { try { if (_isBrowserFullscreen) host.Activate(); } catch { } },
                        // A turn later: the copy that was double-clicked is closed by the exit.
                        exitFullscreen: () => Dispatcher.BeginInvoke(new Action(() =>
                        {
                            try { if (_isBrowserFullscreen && ReferenceEquals(host, _browserPopoutWindow)) ExitBrowserFullscreen(); }
                            catch { }
                        })));
                    _browserFsMirrors = mirrors;
                    mirrors.Show(content.Where(s => extra.Contains(s.DeviceName, StringComparer.OrdinalIgnoreCase)), host.Topmost);
                    App.Logger?.Information("Browser fullscreen copied to {Count} of {Asked} more screen(s): {Diag}",
                        mirrors.Count, extra.Count, mirrors.Diag);
                }
                catch (Exception ex)
                {
                    App.Logger?.Warning("Browser fullscreen copies failed: {Error}", ex.Message);
                    CloseBrowserFullscreenMirrors();
                }
            }));
        }

        private void CloseBrowserFullscreenMirrors()
        {
            var mirrors = _browserFsMirrors;
            _browserFsMirrors = null;
            try { mirrors?.Close(); }
            catch (Exception ex) { App.Logger?.Debug("Browser fullscreen copies close failed: {Error}", ex.Message); }
        }

        // ---- rented Topmost + escape hatch for the fullscreen browser (#952) -------------------

        /// <summary>Handlers armed on whichever window is carrying the fullscreen browser, so
        /// <see cref="DisarmFullscreenEscapes"/> can take them off the SAME window later - the
        /// popout branch reuses a window the user owns and must be left exactly as it was found.</summary>
        private Window? _browserFsEscapeTarget;
        private EventHandler? _browserFsActivated;
        private EventHandler? _browserFsDeactivated;
        private System.Windows.Input.KeyEventHandler? _browserFsKeyDown;

        /// <summary>
        /// TOPMOST IS RENTED, NOT OWNED (#905), and Esc/F11 always gets out (#952).
        ///
        /// A fullscreen browser has to sit over the taskbar and over the app, so the window is
        /// Topmost - but it kept that claim after another window took focus, which is how a
        /// session's end-of-run dialog ended up alive and modal BEHIND a fullscreen HypnoTube:
        /// invisible, holding the input queue, with the browser itself unreachable because the
        /// page had HTML5 fullscreen and no chrome. The reporter of #952 rebooted the machine.
        /// Dropping the claim on deactivation lets any dialog surface, and taking it back on
        /// activation restores the fullscreen look the moment the user comes back.
        ///
        /// The key handler is the second half: the window is ShowInTaskbar=false and
        /// WindowStyle.None, so if the page swallows the double-click that normally exits, there
        /// was no way out at all. This one is on the WINDOW, not the page, so nothing the site
        /// does can eat it.
        /// </summary>
        private void ArmFullscreenEscapes(Window window)
        {
            DisarmFullscreenEscapes();

            _browserFsEscapeTarget = window;
            _browserFsDeactivated = (_, _) =>
            {
                try { if (_browserFsEscapeTarget != null) _browserFsEscapeTarget.Topmost = false; } catch { }
            };
            _browserFsActivated = (_, _) =>
            {
                // Only re-take the claim while we are still the fullscreen owner - an Activated
                // that arrives during teardown must not put the claim back on a window we have
                // just handed to the user.
                try { if (_isBrowserFullscreen && _browserFsEscapeTarget != null) _browserFsEscapeTarget.Topmost = true; } catch { }
            };
            _browserFsKeyDown = (_, args) =>
            {
                if (args.Key != System.Windows.Input.Key.Escape && args.Key != System.Windows.Input.Key.F11) return;
                args.Handled = true;
                try { ExitBrowserFullscreen(); } catch { }
            };

            window.Deactivated += _browserFsDeactivated;
            window.Activated += _browserFsActivated;
            window.KeyDown += _browserFsKeyDown;
        }

        private void DisarmFullscreenEscapes()
        {
            var window = _browserFsEscapeTarget;
            _browserFsEscapeTarget = null;
            if (window == null) return;

            try { if (_browserFsDeactivated != null) window.Deactivated -= _browserFsDeactivated; } catch { }
            try { if (_browserFsActivated != null) window.Activated -= _browserFsActivated; } catch { }
            try { if (_browserFsKeyDown != null) window.KeyDown -= _browserFsKeyDown; } catch { }

            _browserFsDeactivated = null;
            _browserFsActivated = null;
            _browserFsKeyDown = null;
        }

        /// <summary>
        /// Session/panic teardown hook (#952). The session ending while a video is fullscreen is
        /// the exact shape of the trap: StopEngineCore force-closes lock cards, quizzes and the
        /// ceremony windows, but the browser tube was not on that list, so the completion dialog
        /// opened behind it. Safe to call unconditionally - it early-outs unless fullscreen is
        /// actually up.
        /// </summary>
        internal void ExitBrowserFullscreenForTeardown()
        {
            if (!_isBrowserFullscreen) return;
            try
            {
                ExitBrowserFullscreen();
                App.Logger?.Information("Browser fullscreen closed by session teardown (#952)");
            }
            catch (Exception ex)
            {
                App.Logger?.Debug("ExitBrowserFullscreenForTeardown failed: {Error}", ex.Message);
            }
        }

        public void EnterBrowserFullscreen()
        {
            if (_browser?.WebView == null || _isBrowserFullscreen) return;

            try
            {
                // Save avatar attached state before entering fullscreen
                _avatarWasAttachedBeforeBrowserFullscreen = _avatarTubeWindow != null && !_avatarTubeWindow.IsDetached;
                _browserPreFullscreenZoom = _browser.ZoomFactor;
                _browser.ZoomFactor = 1.0;
                _isBrowserFullscreen = true;
                var transition = _browserFsGate.BeginTransition();
                // An app-started takeover holds the page's exits while the host is built (#1649).
                var takeover = _browserFsGate.NoteEnterApplied(Environment.TickCount64);

                if (_browserPopoutWindow != null)
                {
                    // === POPOUT MODE: user already had browser popped out ===
                    _browserFullscreenWasPopout = true;

                    // Save popout window state for restore
                    _popoutPreFsStyle = _browserPopoutWindow.WindowStyle;
                    _popoutPreFsResize = _browserPopoutWindow.ResizeMode;
                    _popoutPreFsState = _browserPopoutWindow.WindowState;
                    _popoutPreFsLeft = _browserPopoutWindow.Left;
                    _popoutPreFsTop = _browserPopoutWindow.Top;
                    _popoutPreFsWidth = _browserPopoutWindow.Width;
                    _popoutPreFsHeight = _browserPopoutWindow.Height;
                    _popoutPreFsTopmost = _browserPopoutWindow.Topmost;

                    // Go fullscreen in-place
                    if (_browserPopoutWindow.WindowState == WindowState.Maximized)
                        _browserPopoutWindow.WindowState = WindowState.Normal;

                    _browserPopoutWindow.WindowStyle = WindowStyle.None;
                    _browserPopoutWindow.ResizeMode = ResizeMode.NoResize;
                    _browserPopoutWindow.Topmost = true;
                    MaximizeBrowserFullscreenHostLater(_browserPopoutWindow, transition);
                    ArmFullscreenEscapes(_browserPopoutWindow);
                }
                else
                {
                    // === EMBEDDED MODE: create fullscreen window directly ===
                    // Same approach as the mandatory video windows which work correctly:
                    // Create Window with WindowStyle.None from the start, Show, then Maximize.
                    _browserFullscreenWasPopout = false;

                    // Remove WebView from embedded container
                    if (SettingsTab.BrowserContainer.Children.Contains(_browser.WebView))
                    {
                        SettingsTab.BrowserContainer.Children.Remove(_browser.WebView);
                    }
                    SettingsTab.BrowserLoadingText.Text = "\ud83c\udf10 Browser in fullscreen";
                    SettingsTab.BrowserLoadingText.Visibility = Visibility.Visible;

                    // A takeover goes where the app's content goes ("Show content on", the screen
                    // the main video copy uses), not wherever the panel happens to sit (#1649).
                    // One host only: no display clone (#1565); the other content screens get live
                    // copies of it (#1639, ShowBrowserFullscreenMirrorsLater). A video the user maximized goes
                    // there too (owner 2026-11-22, ccp-bugs #1720): the effects follow the content
                    // screen, so a hand fullscreen on the panel's screen left them drawing elsewhere.
                    // When the panel's screen already shows content (e.g. "all monitors") it stays
                    // there, where the player is looking.
                    var panelScreen = System.Windows.Forms.Screen.FromHandle(
                        new System.Windows.Interop.WindowInteropHelper(this).Handle);
                    var screen = (!takeover && Services.Browser.BrowserFullscreenScreen.PanelShowsContent(
                                        panelScreen.DeviceName, App.GetGlobalScreens().Select(s => s.DeviceName)))
                        ? panelScreen
                        : App.GetPrimaryContentScreen() ?? panelScreen;
                    // Screen bounds are pixels, Left/Top are DIPs (same as the video windows).
                    var hostDpi = BubbleCountWindow.GetDpiForScreen(screen);
                    if (!(hostDpi > 0)) hostDpi = 1.0;

                    // Create window with fullscreen properties from the start (like video windows)
                    _browserPopoutWindow = new Window
                    {
                        WindowStyle = WindowStyle.None,
                        ResizeMode = ResizeMode.NoResize,
                        ShowInTaskbar = false,
                        Topmost = true,
                        Background = System.Windows.Media.Brushes.Black,
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = (screen.Bounds.X + 100) / hostDpi,
                        Top = (screen.Bounds.Y + 100) / hostDpi,
                        Width = 400,
                        Height = 300,
                        Content = _browser.WebView
                    };
                    // A monitor-sized hardware target here killed the render thread (#1504/#1510/#1513).
                    Services.Browser.BrowserHostSurface.UseSoftwareTarget(_browserPopoutWindow);

                    _browserPopoutWindow.Closing += (s, args) =>
                    {
                        if (_isBrowserFullscreen)
                        {
                            _isBrowserFullscreen = false;
                            if (_browser != null)
                                _browser.ZoomFactor = _browserPreFullscreenZoom;
                        }
                        if (_browserPopoutWindow != null)
                            _browserPopoutWindow.Content = null;
                    };

                    _browserPopoutWindow.Closed += (s, args) =>
                    {
                        CloseBrowserFullscreenMirrors();
                        if (_browser?.WebView != null && !SettingsTab.BrowserContainer.Children.Contains(_browser.WebView))
                        {
                            SettingsTab.BrowserContainer.Children.Add(_browser.WebView);
                            SettingsTab.BrowserLoadingText.Visibility = Visibility.Collapsed;
                        }
                        _browserPopoutWindow = null;
                    };

                    // Show small first, then maximize on the next dispatcher turn. No nested pump
                    // in between (#1565 #1596): see MaximizeBrowserFullscreenHostLater.
                    _browserPopoutWindow.Show();
                    MaximizeBrowserFullscreenHostLater(_browserPopoutWindow, transition);
                    ArmFullscreenEscapes(_browserPopoutWindow);
                }

                // The other content screens get a live copy, after the maximize (#1639).
                ShowBrowserFullscreenMirrorsLater(_browserPopoutWindow, transition);

                // (Removed: ReRequestVideoFullscreenAsync.) That stacked a
                // second HTML5 fullscreen entry on top of HT's wrapper-level
                // one, and document.exitFullscreen() only pops one stack
                // entry per call — so HT's minimize button and dblclick
                // appeared to do nothing. Letting HT's original wrapper
                // fullscreen ride through the transition gives a single-layer
                // exit that pops cleanly on one exitFullscreen call.

                // Flag the page so the JS click-pair / dblclick handlers
                // (injected in BrowserService) fire even if the page lost
                // HTML5 fullscreen state during the reparent. The user can
                // always exit our WPF "forced fullscreen" by double-clicking
                // the video — same as Esc.
                try { _ = _browser.WebView.CoreWebView2.ExecuteScriptAsync("window._ccpForcedFs = true;"); }
                catch { }

                if (takeover) ReassertTakeoverFullscreenLater(transition);

                App.Logger?.Information("Browser entered fullscreen (takeover = {Takeover})", takeover);
            }
            catch (Exception ex)
            {
                App.Logger?.Error(ex, "Failed to enter browser fullscreen");
                ExitBrowserFullscreen();
            }
        }

        private void ExitBrowserFullscreen()
        {
            // A queued enter from the page dies with any exit (panic, teardown, Esc), and a pending
            // maximize of the host stands down.
            _browserFsGate.Clear();
            // The copies on the other screens go first, before the host they show (#1639).
            CloseBrowserFullscreenMirrors();
            if (!_isBrowserFullscreen) return;
            _browserFsGate.BeginTransition();

            // Off FIRST, and off the same window they went on (#952). The popout branch below
            // hands a window the user owns back to them, and a surviving Activated handler would
            // keep re-claiming Topmost on it for the rest of the session.
            DisarmFullscreenEscapes();

            try
            {
                // Clear the JS flag and best-effort exit any lingering HTML5
                // fullscreen on the page side before we restore window state.
                try
                {
                    if (_browser?.WebView?.CoreWebView2 != null)
                    {
                        _ = _browser.WebView.CoreWebView2.ExecuteScriptAsync(
                            "window._ccpForcedFs = false; try { if (document.exitFullscreen && document.fullscreenElement) document.exitFullscreen(); } catch (_) {}");
                    }
                }
                catch { }

                if (_browserPopoutWindow != null)
                {
                    if (_browserFullscreenWasPopout)
                    {
                        // === Was already popped out by user — restore popout window state ===
                        _browserPopoutWindow.WindowStyle = _popoutPreFsStyle;
                        _browserPopoutWindow.ResizeMode = _popoutPreFsResize;
                        _browserPopoutWindow.Topmost = _popoutPreFsTopmost;
                        _browserPopoutWindow.Left = _popoutPreFsLeft;
                        _browserPopoutWindow.Top = _popoutPreFsTop;
                        _browserPopoutWindow.Width = _popoutPreFsWidth;
                        _browserPopoutWindow.Height = _popoutPreFsHeight;
                        _browserPopoutWindow.WindowState = _popoutPreFsState;
                    }
                    else
                    {
                        // === Was embedded — close the auto-popout to return to embedded ===
                        _browserPopoutWindow.Close();
                        // The Closed handler returns the WebView to SettingsTab.BrowserContainer
                    }
                }

                // Restore zoom
                if (_browser != null)
                    _browser.ZoomFactor = _browserPreFullscreenZoom;

                _isBrowserFullscreen = false;
                _avatarWasAttachedBeforeBrowserFullscreen = false;

                App.Logger?.Information("Browser exited fullscreen");
            }
            catch (Exception ex)
            {
                App.Logger?.Error(ex, "Failed to exit browser fullscreen");
            }
        }

        // True while a remote controller's "play_hypnotube" video is showing in the embedded
        // browser. Gates StopBrowserVideoFromRemote so panic/session-end only touches the
        // browser when the controller actually started a video here — never the page the user
        // was browsing themselves.
        private bool _remoteBrowserVideoActive;
        /// <summary>A controller's HypnoTube video is up in the embedded browser (v2 preview).</summary>
        internal bool IsRemoteBrowserVideoActive => _remoteBrowserVideoActive;

        /// <summary>
        /// Names the screen-owning WebView2 host sitting ABOVE the control panel right now, or null
        /// when nothing is. These windows are natively owned by MainWindow
        /// (<c>ChaosWebViewHost.OwnedByMainWindow</c> glue), which is a rule about the future:
        /// Windows will never let the owner - and therefore the browser embedded inside it - be
        /// placed above them. A remote video routed into the embedded browser while one of these is
        /// up therefore plays somewhere nobody can look at, no matter how hard we focus it.
        /// </summary>
        private static string? ScreenOwningWebHostName()
        {
            try
            {
                if (Services.Arcademy.ArcademyHostService.IsActive)
                    return Services.Arcademy.ArcademyHostService.ProductName;
                if (Services.Chaos.DtrhHostService.IsActive)
                    return "Down the Rabbit Hole";
                if (Services.Quiz.IntakeHostService.IsActive)
                    return Services.Quiz.IntakeHostService.ProductName;
            }
            catch { /* a gate must never be the thing that throws */ }
            return null;
        }

        /// <summary>
        /// Play a controller-supplied HypnoTube URL in the embedded browser (remote-control
        /// "play_hypnotube" command). Marks the browser video as remote-active so a later panic
        /// / session-end can stop it. The URL has already been allowlist-validated by
        /// RemoteControlService (HtUrlHelper.IsEligibleHtUrl).
        /// </summary>
        /// <returns>
        /// null when the video was handed to the browser, otherwise a short reason the caller
        /// reports back to the controller. Silence was the whole bug in ccp-bugs#1138: the command
        /// was accepted, nothing appeared, and the controller kept pressing.
        /// </returns>
        public string? PlayHypnotubeFromRemote(string url)
        {
            // Refuse, loudly, rather than navigate into a window that cannot be raised. The class
            // / descent / intake stays where the subject put it - a controller command is not
            // authority to close someone's game - but the controller is told why nothing happened
            // instead of watching three commands vanish.
            var ownedBy = ScreenOwningWebHostName();
            if (ownedBy != null) return ownedBy + " is on screen";

            _remoteBrowserVideoActive = true;
            // The remote-control overlay blindfolds the embedded browser for the WHOLE controller
            // session (WebView2 airspace would otherwise paint over the WPF overlay). A video the
            // controller just asked for is the one thing that has to win that contest, so lift the
            // blindfold for as long as the remote video is up.
            RevealBrowserForRemoteVideo(true);
            // A controller command is an explicit instruction from another person, so it takes
            // precedence over an in-flight video rather than being refused — but it must hand the
            // session over cleanly instead of navigating out from under the previous claim and
            // leaving it stranded.
            App.BrowserMedia?.ReplaceSession(
                Services.Browser.BrowserMediaService.MediaOwner.Remote, takeover: true);
            if (!NavigateToUrlInBrowser(url, autoPlayFullscreen: true))
            {
                // Nothing is playing here, so don't leave the claim standing until the heartbeat
                // retires it — panic/session-end would otherwise act on a video that never loaded.
                _remoteBrowserVideoActive = false;
                RevealBrowserForRemoteVideo(false);
                App.BrowserMedia?.OnMediaStopped("remote-browser-unavailable");
                return "the browser could not open it";
            }
            return null;
        }

        /// <summary>
        /// Stop a video a remote controller started in the embedded browser (panic /
        /// session-end / controller-disconnect path). Exits forced fullscreen and navigates
        /// back to the currently-selected site's homepage — this tears down the playing
        /// &lt;video&gt; (halting playback) while leaving the browser on a usable page, rather
        /// than a dead-end about:blank. No-op unless a remote video was actually playing.
        /// </summary>
        public void StopBrowserVideoFromRemote()
        {
            if (!_remoteBrowserVideoActive) return;
            // Teardown first, then release the media flag and queue slot, just like a hard stop.
            if (App.BrowserMedia != null) App.BrowserMedia.ForceEndCore("remote-stop");
            else EndWebVideoTakeover();
        }

        /// <summary>
        /// Navigate the embedded browser to the homepage of whichever site (HypnoTube /
        /// BambiCloud) is currently selected in the toggle. Shared by the remote video-stop
        /// path and the toolbar Reload button — re-selecting an already-checked site radio
        /// won't fire its Checked handler, so this gives a reliable way back to a live page.
        /// </summary>
        private void NavigateBrowserToCurrentSiteHome()
        {
            if (_browser?.WebView?.CoreWebView2 == null) return;
            RevealDashboardBrowser("reload");
            try
            {
                var isBambiCloud = SettingsTab.RbBambiCloud?.IsChecked == true;
                var url = isBambiCloud ? "https://bambicloud.com/" : "https://hypnotube.com/";
                _browser.Navigate(url);
                App.Logger?.Information("Browser navigated to current site home: {Host}", UrlLog.Host(url));
            }
            catch (Exception ex)
            {
                App.Logger?.Debug("NavigateBrowserToCurrentSiteHome failed: {Error}", ex.Message);
            }
        }

        /// <summary>
        /// Toolbar Reload button: reload the browser onto the currently-selected site's
        /// homepage (or lazy-init the browser if it was never opened). Gives the user a way
        /// out of a stuck/blank page — e.g. after a remote video was stopped.
        /// </summary>
        internal void BtnReloadBrowser_Click(object sender, RoutedEventArgs e)
        {
            // Offline first (#867): below the lazy-init branch this check was unreachable on the
            // first click, which both leaked past offline mode and made the button look dead.
            if (App.Settings?.Current?.OfflineMode == true)
            {
                NotifyBrowserBlockedOffline();
                return;
            }
            if (!_browserInitialized)
            {
                var initialUrl = SettingsTab.RbHypnoTube?.IsChecked == true
                    ? "https://hypnotube.com/"
                    : "https://bambicloud.com/";
                _ = InitializeBrowserAsync(initialUrl);
                return;
            }
            NavigateBrowserToCurrentSiteHome();
        }

        /// <summary>
        /// Toolbar + / - (ccp-bugs #1694): 10% page zoom a press, the Deeper player's steps
        /// (<see cref="Services.Browser.BrowserZoomStep"/>). Same zoom as Ctrl + scroll on the
        /// page; a site switch still resets it to 50%. Silent while the browser is not up.
        /// </summary>
        internal void AdjustBrowserZoom(int direction)
        {
            try
            {
                if (_browser?.WebView?.CoreWebView2 == null) return;
                _browser.ZoomFactor = Services.Browser.BrowserZoomStep.Next(_browser.ZoomFactor, direction);
            }
            catch (Exception ex)
            {
                // A crashed browser process throws from any WebView2 property.
                App.Logger?.Debug("Browser zoom adjust failed: {Error}", ex.Message);
            }
        }

        #endregion
    }
}
