// PORTED from WPF 7.1.5, the Home browser card. IMPORTED-AND-ADAPTED from trunk e3109afdf / 376305e62:
//   BtnMuteBrowser_Click + SyncBrowserMuteIcon     MainWindow.Browser.cs:2603, :2613
//   BtnWebcamTracking_Click + RefreshBrowserWebcamButton   MainWindow.DeeperTab.cs:245, :228
//   ChkForceShowBambiCloud_Changed                 MainWindow.DeeperTab.cs:505
//   BrowserLoadingText_Click                       MainWindow.Browser.cs:280
// Mute rides the WebHost script channel (Views/Controls/WebHostMedia.cs) and is re-applied after every navigation,
// since a new document has no flag. The load prompt: WPF builds the WebView2 on that click; here the engine exists
// from the start but loads nothing until asked, so the prompt stands in the slot until the first page.
// Pop out preserves the native adapter with BeginReparenting.

using System;
using Avalonia.Controls;
using Avalonia.Data;
using ConditioningControlPanel.Avalonia.Localization;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Tabs
{
    public partial class SettingsTabView
    {
        private bool _browserCardSyncing;
        /// <summary>The mod the card last followed: WPF only re-syncs the site on a real switch (ApplyActiveModChange),
        /// while this head's ModChanged also fires on a same-mod asset refresh (#4330).</summary>
        private string? _browserCardModId;

        internal static volatile bool RemixBrowserMediaBusy, InterruptingBrowserMedia;
        // A dead page reporter must not suppress scheduled videos forever (WPF BrowserMediaService heartbeat).
        internal static bool BrowserMediaRecent => System.Diagnostics.Stopwatch.GetElapsedTime(
            System.Threading.Interlocked.Read(ref RemixMediaTick)).TotalSeconds < 60;
        internal static bool InterruptingBrowserMediaBusy => InterruptingBrowserMedia && BrowserMediaRecent;
        private static volatile bool _remixWatchActive;
        internal static long RemixMediaTick;
        internal static bool RemixBrowserVideoBusy => RemixBrowserMediaBusy || (_remixWatchActive
            && System.Diagnostics.Stopwatch.GetElapsedTime(System.Threading.Interlocked.Read(ref RemixMediaTick)).TotalSeconds > 3);
        private string? _remixMediaId;
        private readonly System.Collections.Generic.Dictionary<string, (bool Active, long Tick)> _frameMedia = new();
        private bool _topMediaActive, _topMediaInterrupting;

        // Installed at document start in every frame. A cross-origin child cannot be read by
        // its parent, but can send its own playback state to the top document.
        internal const string FrameMediaScript = """
            (() => {
              if (window === window.top) return;
              const frame = Math.random().toString(36).slice(2) + Date.now().toString(36);
              let last = 0;
              const report = event => {
                let active = false;
                try { active = [...document.querySelectorAll('video,audio')].some(m =>
                  !m.paused && !m.ended && !m.muted && (m.tagName === 'AUDIO' || m.offsetWidth >= 200)); } catch (_) {}
                if (active) last = Date.now();
                else if (event?.type === 'ended') last = 0;
                else active = last > 0 && Date.now() - last < 2000;
                window.top.postMessage({ type: 'ccpFrameMedia', frame, active }, '*');
              };
              for (const event of ['playing', 'pause', 'ended', 'volumechange']) document.addEventListener(event, report, true);
              setInterval(report, 500); report();
            })();
            """;
        internal long RemixAudioTick, InterruptionAudioTick;

        // WPF BrowserService.cs:337: watch user-started media, not only takeover playback.
        // Cross-origin frames report themselves; engine audio is an additional fallback.
        internal const string RemixMediaScript = """
            (() => {
              const id = __CCP_TOKEN__;
              clearInterval(window.__ccpRemixWatch); window.__ccpRemixAbort?.abort();
              const controller = window.__ccpRemixAbort = new AbortController();
              let lastPlaying = 0, lastInterrupt = 0, unknown = false, interrupting = false;
              const busy = d => {
                const media = [...d.querySelectorAll('video,audio')];
                let active = media.some(m => !m.paused && !m.ended && (m.tagName === 'AUDIO' ? !m.muted : m.offsetWidth >= 200));
                interrupting = interrupting || media.some(m => !m.paused && !m.ended && !m.muted && (m.tagName === 'AUDIO' || m.offsetWidth >= 200));
                for (const f of d.querySelectorAll('iframe')) {
                  if (f.offsetWidth < 200) continue;
                  let inner = null; try { inner = f.contentDocument; } catch (_) {}
                  if (inner) active = busy(inner) || active; else unknown = true;
                }
                return active;
              };
              const send = data => {
                const msg = JSON.stringify(data);
                if (typeof window.invokeCSharpAction === 'function') window.invokeCSharpAction(msg);
                else if (window.chrome?.webview) window.chrome.webview.postMessage(msg);
              };
              window.addEventListener('message', event => {
                const d = event.data;
                if (event.source !== window && d?.type === 'ccpFrameMedia' && typeof d.frame === 'string' && typeof d.active === 'boolean')
                  send({ type: 'ccpRemixMedia', id, frame: d.frame, active: d.active });
              }, { signal: controller.signal });
              const report = event => {
                let active = true; unknown = false; interrupting = false;
                try { active = busy(document); } catch (_) { interrupting = true; }
                if (active) lastPlaying = Date.now();
                else active = lastPlaying > 0 && Date.now() - lastPlaying < 2000;
                if (interrupting) lastInterrupt = Date.now();
                else if (event?.type === 'ended') lastInterrupt = 0;
                else interrupting = lastInterrupt > 0 && Date.now() - lastInterrupt < 2000;
                send({ type: 'ccpRemixMedia', id, active, unknown, interrupting });
              };
              for (const event of ['playing', 'pause', 'ended', 'volumechange']) document.addEventListener(event, report, { capture: true, signal: controller.signal });
              window.__ccpRemixWatch = setInterval(report, 500);
              report();
            })();
            """;

        private void BeginRemixMediaWatch()
        {
            _remixMediaId = null;
            NoteBrowserAudible(false);   // the next report says otherwise
            _frameMedia.Clear(); _topMediaActive = _topMediaInterrupting = false;
            InterruptionAudioTick = 0;
            var hasEngine = BrowserWebHost.HasEngine;
            RemixBrowserMediaBusy = InterruptingBrowserMedia = hasEngine;
            System.Threading.Interlocked.Exchange(ref RemixMediaTick, System.Diagnostics.Stopwatch.GetTimestamp());
            _remixWatchActive = hasEngine;
        }

        private int _volumeStartLevel, _volumeNavigation;
        private bool _volumeMoved;   // a page may remember an older level, so back at the start level counts as moved too

        /// <summary>The page start script carries the level from when the browser was built. After a slider move the new
        /// page is told while it loads, since a video can start before the load is over.</summary>
        private async System.Threading.Tasks.Task FollowVolumeWhileLoadingAsync()
        {
            var navigation = ++_volumeNavigation;
            _volumeMoved |= WebHostMedia.VideoLevel != _volumeStartLevel;
            if (!_volumeMoved) return;
            for (var i = 0; i < 80 && navigation == _volumeNavigation; i++)
            {
                await System.Threading.Tasks.Task.Delay(250);
                if (navigation == _volumeNavigation) await BrowserWebHost.FollowVideoVolumeAsync();
            }
        }

        private void InstallRemixMediaWatch(Uri uri, bool success)
        {
            Views.Windows.LockCardWindow.CompleteWebVideoNavigation(success);
            if (!BrowserWebHost.HasEngine) { Views.Windows.LockCardWindow.EndWebVideo(); _remixWatchActive = false; RemixBrowserMediaBusy = InterruptingBrowserMedia = false; return; }
            BeginRemixMediaWatch();
            if (!success) { InterruptingBrowserMedia = false; return; } // No loaded page can interrupt scheduled video.
            _remixMediaId = Guid.NewGuid().ToString("N");
            _ = BrowserWebHost.InvokeScriptAsync(RemixMediaScript.Replace("__CCP_TOKEN__", System.Text.Json.JsonSerializer.Serialize(_remixMediaId)));
        }

        private void OnRemixMediaMessage(string body)
        {
            try
            {
                using var outer = System.Text.Json.JsonDocument.Parse(body);
                using var json = System.Text.Json.JsonDocument.Parse(outer.RootElement.ValueKind == System.Text.Json.JsonValueKind.String ? outer.RootElement.GetString()! : body);
                var root = json.RootElement;
                if (_remixMediaId == null || root.GetProperty("type").GetString() != "ccpRemixMedia" || root.GetProperty("id").GetString() != _remixMediaId) return;
                var active = root.GetProperty("active").GetBoolean();
                var frame = root.TryGetProperty("frame", out var frameValue) ? frameValue.GetString() : null;
                if (frame != null)
                {
                    _frameMedia[frame] = (active, System.Diagnostics.Stopwatch.GetTimestamp());
                    active = _topMediaActive;
                }
                var interrupting = frame != null ? _topMediaInterrupting : root.TryGetProperty("interrupting", out var report) ? report.GetBoolean() : active;
                // An unreadable frame is idle only while the engine reports no audio, held two seconds like WPF's pause debounce.
                if (root.TryGetProperty("unknown", out var unknown) && unknown.ValueKind == System.Text.Json.JsonValueKind.True)
                {
                    var audio = BrowserWebHost.IsPlayingAudio();
                    if (audio != false) RemixAudioTick = System.Diagnostics.Stopwatch.GetTimestamp();
                    if (audio == true) InterruptionAudioTick = System.Diagnostics.Stopwatch.GetTimestamp();
                    active |= RemixAudioTick != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(RemixAudioTick).TotalSeconds < 2;
                    interrupting |= InterruptionAudioTick != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(InterruptionAudioTick).TotalSeconds < 2;
                }
                if (frame == null) { _topMediaActive = active; _topMediaInterrupting = interrupting; }
                foreach (var (key, state) in _frameMedia)
                {
                    if (System.Diagnostics.Stopwatch.GetElapsedTime(state.Tick).TotalSeconds >= 3) { _frameMedia.Remove(key); continue; }
                    if (state.Active) active = interrupting = true;
                }
                Views.Windows.LockCardWindow.NoteWebVideo(interrupting);
                InterruptingBrowserMedia = interrupting;
                NoteBrowserAudible(interrupting);
                if (active) RemixBrowserMediaBusy = true;
                System.Threading.Interlocked.Exchange(ref RemixMediaTick, System.Diagnostics.Stopwatch.GetTimestamp());
                if (!active) RemixBrowserMediaBusy = false;
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or System.Collections.Generic.KeyNotFoundException) { }
        }

        /// <summary>Tests: how many times the mute script was sent to the page.</summary>
        internal int BrowserMuteApplies { get; private set; }

        private void HookBrowserCard()
        {
            BrowserWebHost.AllFramesDocumentStartScript = FrameMediaScript + "\n" + Windows.MainShellWindow.BrowserMediaReporterScript
                + "\n" + WebHostMedia.VolumeStartScript(_volumeStartLevel = WebHostMedia.VideoLevel);
            BrowserWebHost.ConfigureNative = Platform.HomeBrowserWebView2Settings.Attach;
            BrowserWebHost.RouteBrowserPopups = true; // WPF BrowserService.cs:538-562
            // WPF BrowserService.cs:182-187 (#449/#439: black video, audio plays). Own folder: WebView2 refuses a
            // profile reopened with other arguments (GameWindow.cs:248-255).
            BrowserWebHost.WindowsBrowserArguments = "--autoplay-policy=no-user-gesture-required --disable-direct-composition-video-overlays";
            BrowserWebHost.WindowsUserDataFolder = System.IO.Path.Combine(CorePaths.UserData, Platform.WebViewProfile.HomeFolderName);
            BrowserWebHost.TrustTopFrameOnly = true; // WPF BrowserService.cs:479-488
            _ = BrowserWebHost.SetMutedAsync(CoreSettings.Current.BrowserVideoMuted); // seed before adapter creation
            BrowserWebHost.BrowserProcessFailed += OnBrowserCrash;
            BrowserWebHost.BrowserStartupFailed += OnBrowserStartupFailed;
            BrowserWebHost.NavigationCompleted += _ => ApplyBrowserMute();
            BrowserWebHost.NavigationBeginning += () => { Views.Windows.LockCardWindow.NavigateWebVideo(); BeginRemixMediaWatch(); };
            BrowserWebHost.NavigationFinished += InstallRemixMediaWatch;
            BrowserWebHost.NavigationFinished += (_, ok) => { ++_volumeNavigation; if (ok) BrowserWebHost.FollowVideoVolumeAsync(); };
            BrowserWebHost.NavigationBeginning += () => _ = FollowVolumeWhileLoadingAsync();
            BrowserWebHost.WebMessage += OnRemixMediaMessage;
            BrowserWebHost.AttachedToVisualTree += (_, _) =>
            {
                if (BrowserWebHost.IsVisible) RepairBrowserRender();
                if (BrowserWebHost.CurrentUrl is { } current) InstallRemixMediaWatch(current, true);
                else if (BrowserWebHost.Source != null) BeginRemixMediaWatch();
            };
            BrowserWebHost.DetachedFromVisualTree += (_, _) =>
            {
                // The post can run after this window closed; it must not end a claim a later owner made.
                var claim = Views.Windows.LockCardWindow.WebVideoClaimGeneration;
                Dispatcher.UIThread.Post(() =>
                {
                    if (!BrowserWebHost.IsAttachedToVisualTree()) { Views.Windows.LockCardWindow.EndWebVideo(claim); _remixMediaId = null; _remixWatchActive = false; RemixBrowserMediaBusy = InterruptingBrowserMedia = false; NoteBrowserAudible(false); }
                });
            };
            BrowserWebHost.NavigationFinished += (url, success) =>
                _ = Browser.BrowserAdCss.ApplyAsync(url, success, BrowserWebHost.InvokeScriptAsync);
            BrowserWebHost.PropertyChanged += (_, e) => { if (e.Property == WebHost.SourceProperty) SyncBrowserPrompt(); };
            AttachedToVisualTree += (_, _) =>
            {
                Platform.WebcamTracker.Instance.StateChanged -= OnBrowserCardTrackerChanged;
                Platform.WebcamTracker.Instance.StateChanged += OnBrowserCardTrackerChanged;
                _browserCardModId = App.Mods?.ActiveModId;
                CoreMods.ModChanged -= OnBrowserCardModChanged;
                CoreMods.ModChanged += OnBrowserCardModChanged;
                SyncBrowserCard();
            };
            DetachedFromVisualTree += (_, _) =>
            {
                Platform.WebcamTracker.Instance.StateChanged -= OnBrowserCardTrackerChanged;
                CoreMods.ModChanged -= OnBrowserCardModChanged;
            };
            HookBrowserEnhance();
            SyncBrowserCard();
        }

        private void OnBrowserCardTrackerChanged() => Dispatcher.UIThread.Post(RefreshBrowserWebcamButton);
        private void OnBrowserCardModChanged(object? sender, ModPackage? mod) => Dispatcher.UIThread.Post(() =>
        {
            var active = App.Mods?.ActiveModId;
            var switched = !string.Equals(_browserCardModId, active, StringComparison.OrdinalIgnoreCase);
            _browserCardModId = active;
            // A same-mod asset refresh does not own the page or the radios: the user keeps what is open.
            if (switched) OnBrowserModSwitched();
        });

        /// <summary>WPF MainWindow/MainWindow.xaml.cs:3244-3262: the radios follow the new mod, and a mod that does not offer
        /// BambiCloud also sends an open page to its own default, even when the override reveals the radio. Only a
        /// page that was ever loaded moves (WPF: _browserInitialized), and never offline (#867).</summary>
        internal void OnBrowserModSwitched()
        {
            SyncBrowserCard();
            if (App.Mods is { } mods && !mods.ShowBambiCloudOption() && BrowserWebHost.Source != null
                && !CoreSettings.Current.OfflineMode)
                BrowserWebHost.Navigate(new Uri(mods.GetDefaultBrowserUrl()));
        }

        /// <summary>The saved state into the row: the mute glyph, the webcam pill, the BambiCloud override and the prompt.</summary>
        internal void SyncBrowserCard()
        {
            _browserCardSyncing = true;
            try { ChkForceShowBambiCloud.IsChecked = CoreSettings.Current.ForceShowBambiCloud; ToggleEnhanceIfPossible.IsChecked = CoreSettings.Current.BrowserEnhanceIfPossible; }
            finally { _browserCardSyncing = false; }
            SyncBrowserMuteIcon();
            RefreshBrowserWebcamButton();
            ApplyBambiCloudVisibility(navigateIfHidden: false);
            SyncBrowserPrompt();
        }

        // ------------------------------------------------------------------ mute

        /// <summary>WPF BtnMuteBrowser_Click: flip the saved flag, apply it live, save, repaint the glyph.</summary>
        private void BtnMuteBrowser_Click(object? sender, RoutedEventArgs e)
        {
            var s = CoreSettings.Current;
            s.BrowserVideoMuted = !s.BrowserVideoMuted;
            _browserMuteHeld = _browserFolded;   // on a folded card the same button must undo it
            ApplyBrowserMute();
            CoreSettings.Save();
            SyncBrowserMuteIcon();
        }

        /// <summary>Sends the saved mute state to the live page (WPF: BrowserService re-applies IsAudioMuted on init).</summary>
        internal void ApplyBrowserMute()
        {
            BrowserMuteApplies++;
            // While the Workshop pause holds, a new page stays muted whatever the saved preference.
            _ = BrowserWebHost.SetMutedAsync(BrowserWebHost.MediaPaused || CoreSettings.Current.BrowserVideoMuted);
        }

        /// <summary>WPF SyncBrowserMuteIcon: the header glyph matches the saved preference.</summary>
        internal void SyncBrowserMuteIcon()
        {
            TxtBrowserMute.Kind = CoreSettings.Current.BrowserVideoMuted ? IconKind.SpeakerMute : IconKind.Speaker2;
            SyncBrowserHeader();
        }

        // ------------------------------------------------------------------ webcam

        /// <summary>WPF BtnWebcamTracking_Click: stop if running; else the consent gate (declined = nothing), the
        /// calibration warning when there is none, a start off the UI thread, then calibration on the live stream
        /// (cancelled = the camera stops again).</summary>
        internal async void BtnWebcamTracking_Click(object? sender, RoutedEventArgs e)
        {
            try
            {
                try { CoreBark.NotifyUiAction("webcam_tracking"); } catch (Exception ex) { Log.Debug("webcam bark: {E}", ex.Message); }
                var tracker = Platform.WebcamTracker.Instance;
                if (tracker.IsRunning)
                {
                    await tracker.StopAsync();
                    RefreshBrowserWebcamButton();
                    return;
                }
                if (TopLevel.GetTopLevel(this) is not Window owner) return;
                if (!Services.Webcam.WebcamConsent.IsCurrent(CoreSettings.Current))
                {
                    await new Dialogs.WebcamConsentDialog().ShowDialogSafe(owner);
                    if (!Services.Webcam.WebcamConsent.IsCurrent(CoreSettings.Current)) return;
                }
                bool needsCalibration = tracker.Calibration == null;
                if (needsCalibration && !await Dialogs.MessageDialog.ConfirmAsync(owner,
                        Loc.Get("browser_webcam_calibrate_prompt_title"), Loc.Get("browser_webcam_calibrate_prompt_body"), icon: Dialogs.MessageIcon.Information))   // WPF MainWindow.DeeperTab.cs:276 OKCancel + Information
                    return;

                bool started = await tracker.StartAsync();
                RefreshBrowserWebcamButton();
                if (!started) { Log.Warning("Browser webcam toggle: start failed ({E})", tracker.LastError); return; }
                if (needsCalibration && await Windows.WebcamCalibrationWindow.ShowDialogWithRecalibrate(owner) != true)
                {
                    await tracker.StopAsync();
                    RefreshBrowserWebcamButton();
                }
            }
            catch (Exception ex) { Log.Warning(ex, "Browser webcam button failed"); }
        }

        /// <summary>WPF RefreshBrowserWebcamButton: the pill's words and tooltip follow the tracker.</summary>
        internal void RefreshBrowserWebcamButton()
        {
            bool on = Platform.WebcamTracker.Instance.IsRunning;
            TxtWebcamTracking.Key = on ? "btn_browser_webcam_tracking_on" : "btn_browser_webcam_tracking_off";
            BtnWebcamTracking.Bind(ToolTip.TipProperty, LocBinding(on ? "tooltip_browser_webcam_tracking_on" : "tooltip_browser_webcam_tracking_off"));
            SyncBrowserHeader();
        }

        // ------------------------------------------------------------------ BambiCloud override

        /// <summary>WPF ChkForceShowBambiCloud_Changed (#596): reveal the BambiCloud toggle on mods that hide it.</summary>
        private void ChkForceShowBambiCloud_Changed(object? sender, RoutedEventArgs e)
        {
            if (_browserCardSyncing) return;
            CoreSettings.Current.ForceShowBambiCloud = ChkForceShowBambiCloud.IsChecked == true;
            CoreSettings.Save();
            ApplyBambiCloudVisibility(navigateIfHidden: true);
        }

        /// <summary>The radio shows when the mod wants it OR the user forces it. Hidden while selected, the dot moves to
        /// HypnoTube and, on a user change, the page follows (WPF SyncSiteRadiosToActiveMod(navigateIfChanged: true)).</summary>
        private void ApplyBambiCloudVisibility(bool navigateIfHidden)
        {
            var modWants = App.Mods?.ShowBambiCloudOption() ?? true;
            RbBambiCloud.IsVisible = modWants || CoreSettings.Current.ForceShowBambiCloud;
            SyncBrowserSite(modWants, App.Mods?.GetDefaultBrowserUrl() ?? "https://bambicloud.com/", navigateIfHidden);
        }

        // WPF MainWindow/MainWindow.Browser.cs:547-580, SyncSiteRadiosToActiveMod: visibility is not the site's default. In particular,
        // revealing BambiCloud with the override must not change a HypnoTube mod's default.
        internal void SyncBrowserSite(bool modWantsBambiCloud, string defaultUrl, bool navigateIfChanged)
        {
            var current = BrowserWebHost.CurrentUrl?.AbsoluteUri;
            var known = current != null && (current.Contains("bambicloud.com", StringComparison.OrdinalIgnoreCase)
                || current.Contains("hypnotube.com", StringComparison.OrdinalIgnoreCase));
            if (modWantsBambiCloud && known) return;
            var onBambi = modWantsBambiCloud && defaultUrl.Contains("bambicloud.com", StringComparison.OrdinalIgnoreCase);
            var target = onBambi ? RbBambiCloud : RbHypnoTube;
            var moved = target.IsChecked != true;
            target.IsChecked = true;
            if (moved && navigateIfChanged && !CoreSettings.Current.OfflineMode)
                Shell?.BrowserSiteToggle_Click(target, new RoutedEventArgs());
        }

        // ------------------------------------------------------------------ the load prompt

        /// <summary>The prompt stands in the slot while an engine is there and nothing was ever loaded. With no engine
        /// the host's own panel says why, so the prompt stays out of its way.</summary>
        internal static bool BrowserPromptShown(bool hasEngine, bool loaded) => hasEngine && !loaded;

        /// <summary>WPF RefreshBrowserLoadingText: the selected radio, not only the mod's preference (the override can
        /// show BambiCloud without selecting it); else the mod's site name, else HypnoTube.</summary>
        internal string BrowserPromptSiteName() => RbBambiCloud.IsChecked == true
            ? "BambiCloud"
            : (App.Mods?.ActiveMod?.Manifest?.Browser?.SiteName ?? "HypnoTube");

        /// <summary>"Click to connect to {site}" (WPF's literal is this key's English), bare like the other prompts and
        /// re-read on a language change.</summary>
        internal static Binding ConnectPromptBinding(string site) => new("[label_click_to_connect_to_0]")
        {
            Source = LocalizationManager.Instance,
            Mode = BindingMode.OneWay,
            Converter = new global::Avalonia.Data.Converters.FuncValueConverter<string?, string>(
                v =>
                {
                    try { return IconText.Bare(string.Format(System.Globalization.CultureInfo.CurrentCulture, v ?? "{0}", site)); }
                    catch (FormatException) { return IconText.Bare(v); }
                }),
        };

        internal void SyncBrowserPrompt()
        {
            bool popped = Shell?.IsBrowserPoppedOut == true;
            bool fullscreen = Shell?.BrowserTakeoverWindow != null;   // WPF MainWindow.Browser.cs:3005
            bool offline = CoreSettings.Current.OfflineMode;
            bool prompt = _browserCrashed || popped || fullscreen || offline || BrowserPromptShown(BrowserWebHost.HasEngine, BrowserWebHost.Source != null);
            BrowserLoadingText.IsVisible = prompt;
            // WPF RefreshBrowserLoadingText (MainWindow.xaml.cs:2813-2823), run from InitializeModSelector in the
            // constructor and on every mod switch, so the XAML's "Click to load browser" never reaches a player:
            // the resting prompt names the site the radios point at.
            if (!_browserCrashed && !offline && !fullscreen && !popped)
                BrowserLoadingText.Bind(TextBlock.TextProperty, ConnectPromptBinding(BrowserPromptSiteName()));
            else
                BrowserLoadingText.Bind(TextBlock.TextProperty, (Binding)new StrBareExtension(_browserCrashed
                    ? (_browserStartupFailed ? "label_browser_start_failed_retry" : "label_browser_crashed_restart") : offline
                    ? "label_browser_disabled_in_offline_mode" : fullscreen
                    ? "label_browser_in_fullscreen"   // WPF MainWindow.Browser.cs:2737
                    : "label_browser_popped_out_nclick_to_focus_window").ProvideValue(null!));
            // A native web view draws over anything laid on it, so the prompt only shows with the host hidden.
            // The placeholder belongs to the card; the popped-out host stays visible in its window.
            var show = !_browserCrashed && (popped || fullscreen || !prompt);
            if (show && !BrowserWebHost.IsVisible) RepairBrowserRender();
            BrowserWebHost.IsVisible = show;
            // Replace only a stuck Loading: Offline/Ready (UpdateOfflineModeUI, whose about:blank park and reload
            // land here too) own the line, as WPF writes them whether or not the engine is up.
            if (!BrowserWebHost.HasEngine && BrowserStatusLoading()) SetBrowserFailure(BrowserWebHost.FailureStatusKey);
        }

        // A re-shown WebView2 controller can stay hidden (WPF ChaosWebViewHost.cs:1110-1117 KickRenderVisibility):
        // repair it after Avalonia's own show, for the prompt click, a tab switch and a pop-out return.
        // WPF :1169: a host hidden by the time the queued repair runs is not ours to show.
        private void RepairBrowserRender() => Dispatcher.UIThread.Post(() =>
        {
            if (BrowserWebHost.IsEffectivelyVisible) BrowserWebHost.RepairWindowsRenderVisibility();
        }, DispatcherPriority.Background);

        private bool BrowserStatusLoading() => string.Equals(IconText.Bare(TxtBrowserStatus.Text).Trim(),
            IconText.BareLoc("label_loading").Trim(), StringComparison.OrdinalIgnoreCase);

        internal static readonly global::Avalonia.Media.Color FailureRed = global::Avalonia.Media.Color.FromRgb(255, 107, 107), CrashRed = global::Avalonia.Media.Color.FromRgb(230, 80, 80);

        private void SetBrowserFailure(string key, global::Avalonia.Media.Color? color = null)
        {
            TxtBrowserStatus.Bind(TextBlock.TextProperty, LocBinding(key));
            TxtBrowserStatus.Foreground = new global::Avalonia.Media.Immutable.ImmutableSolidColorBrush(color ?? FailureRed);
        }

        /// <summary>WPF BrowserLoadingText_Click: initially load the mod's default. Subsequent Reload uses the selected
        /// site's home, behind the offline gate (WPF #867). While the page lives in the pop-out or the fullscreen
        /// window the prompt only names where it went: WPF's click lands in InitializeBrowserAsync, which returns at
        /// once for a running browser (MainWindow.Browser.cs:280-290 and its _browserInitialized guard), and the
        /// copy sends the player to the ⧉ button instead.</summary>
        internal void OnBrowserPromptClick()
        {
            if (Shell?.IsBrowserPoppedOut == true || Shell?.BrowserTakeoverWindow != null) return;
            if (BrowserWebHost.Source == null) Shell?.LoadInitialBrowserHome();
            else Shell?.BtnReloadBrowser_Click(this, new RoutedEventArgs());
        }

        internal void SyncBrowserPopout()
        {
            // WPF MainWindow.Browser.cs:2790-2800: label and tooltip follow the hosting window.
            bool popped = Shell?.IsBrowserPoppedOut == true;
            // WPF prefixes both labels with a glyph: drawn as a FluentIcon, so the label stays bare (#3940).
            PopOutBrowserIcon.Kind = popped ? IconKind.Window : IconKind.Open;
            TxtPopOutBrowser.Bind(TextBlock.TextProperty, (Binding)new StrBareExtension(
                popped ? "btn_focus" : "btn_pop_out").ProvideValue(null!));
            BtnPopOutBrowser.Bind(ToolTip.TipProperty, LocBinding(popped
                ? "tooltip_browser_is_popped_out_click_to_focus" : "tooltip_pop_out_browser_to_resizable_window"));
            SyncBrowserHeader();
            SyncBrowserPrompt();
        }

        private void BtnPopOutBrowser_Click(object? sender, RoutedEventArgs e) => Shell?.BtnPopOutBrowser_Click(sender, e);
    }
}
