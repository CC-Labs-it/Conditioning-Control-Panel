// Ported from ConditioningControlPanel/MainWindow/MainWindow.UiUpdates.cs (SetOfflineDisabled,
// UpdateOfflineModeUI, DisconnectNetworkServices) and MainWindow.xaml.cs SyncOfflineModeState,
// Discord Rich Presence included (App.DiscordRpc, CCP.Core DiscordRichPresenceService).

using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Media;
using ConditioningControlPanel.Localization;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        /// <summary>WPF LoadSettings (MainWindow.Settings.cs:122): a saved offline mode greys the
        /// online controls from the first frame.</summary>
        private void InitializeOfflineModeUI()
        {
            if (CoreSettings.Current.OfflineMode) UpdateOfflineModeUI(true);
            // A language change re-localises the offline greying and the banner slot, but a live announcement (the
            // restart notice the change itself raised, a server line) stays up, as the Marquee hook keeps it.
            void onLanguage(object? _, EventArgs __) { if (CoreSettings.Current.OfflineMode) UpdateOfflineModeUI(true, keepAnnouncement: true); }
            LocalizationManager.Instance.LanguageChanged += onLanguage;
            Closed += (_, _) => LocalizationManager.Instance.LanguageChanged -= onLanguage;
        }

        /// <summary>WPF SyncOfflineModeState / the tail of ChkOfflineMode_Changed: offline stops
        /// the network services, and either way the UI follows the saved flag.</summary>
        internal void SyncOfflineModeState()
        {
            var isOffline = CoreSettings.Current.OfflineMode;
            if (isOffline) DisconnectNetworkServices();
            SyncLobbyBadgeLease();
            SyncFeaturedPoll();
            _billboardHost?.MarkDirty();
            if (isOffline && _billboardHost is { Deck.IsDirty: true, CurrentCard.Spec.Kind: Services.Billboard.BillboardCardKind.Live })
                _billboardHost.Advance();
            UpdateOfflineModeUI(isOffline);
            if (!isOffline) RecheckJustDropDoor();
        }

        /// <summary>Row B67: the Just Drop door's one server question is skipped while Offline Mode is on
        /// (<c>JustDropService.RefreshAvailabilityAsync</c>), so a run launched offline never showed the door after Offline
        /// Mode was switched off. Going online asks again, off the UI thread, when the door is not already open.</summary>
        private static void RecheckJustDropDoor()
        {
            if (Services.JustDrop.JustDropService.DoorAvailable || JustDropAvailabilityCheck is not { } check) return;
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                try { await check().ConfigureAwait(false); }
                catch (Exception ex) { Log.Debug("JustDrop: availability re-check failed: {E}", ex.Message); }
            });
        }

        /// <summary>WPF DisconnectNetworkServices: the profile-sync heartbeat stops (server pings).</summary>
        private static void DisconnectNetworkServices()
        {
            try
            {
                Platform.AccountSeed.Sync?.StopHeartbeat();
                // WPF MainWindow.UiUpdates.cs:2818: drop the Discord RPC IPC connection.
                if (App.DiscordRpc?.IsEnabled == true) App.DiscordRpc.IsEnabled = false;
                Log.Debug("Network services disconnected for offline mode");
            }
            catch (Exception ex) { Log.Warning(ex, "Error disconnecting network services"); }
        }

        /// <summary>Any named control under this window, across the tab/section name scopes.</summary>
        private T? Deep<T>(string name) where T : Control =>
            this.GetLogicalDescendants().OfType<T>().FirstOrDefault(c => c.Name == name);

        /// <summary>WPF SetOfflineDisabled: greyed, and the tooltip says why (shown while disabled).</summary>
        internal static void SetOfflineDisabled(Control? element, bool isOffline)
        {
            if (element == null) return;
            element.IsEnabled = !isOffline;
            element.Opacity = isOffline ? 0.5 : 1.0;
            ToolTip.SetShowOnDisabled(element, true);
            Features.SessionLock.ApplyLockToolTip(
                element, isOffline, isOffline ? Loc.Get("tooltip_disabled_in_offline_mode") : null);
        }

        private void UpdateOfflineModeUI(bool isOffline, bool keepAnnouncement = false)
        {
            try
            {
                // Login buttons: Settings · Account, the Home account strip and the Profile tab's privacy panel.
                SetOfflineDisabled(SettingsPage?.FindControl<Button>("BtnUnifiedLogin"), isOffline);
                SetOfflineDisabled(Deep<Button>("BtnPatreonLogin"), isOffline);
                SetOfflineDisabled(Deep<Button>("BtnDiscordLogin"), isOffline);
                SetOfflineDisabled(Deep<Button>("BtnDiscordTabLogin"), isOffline);

                // Browser card.
                var page = BrowserPage;
                // WPF UiUpdates.cs:2701: Home's unified login button greys too.
                SetOfflineDisabled(page?.FindControl<Button>("BtnUnifiedLogin"), isOffline);
                SetOfflineDisabled(page?.FindControl<RadioButton>("RbBambiCloud"), isOffline);
                SetOfflineDisabled(page?.FindControl<RadioButton>("RbHypnoTube"), isOffline);
                SetOfflineDisabled(page?.FindControl<Button>("BtnPopOutBrowser"), isOffline);
                if (page?.FindControl<TextBlock>("TxtBrowserStatus") is { } status)
                {
                    status.Bind(TextBlock.TextProperty, new global::Avalonia.Data.Binding(
                        isOffline ? "[lb_tooltip_offline]" : "[modpicker_status_done]")
                    {
                        Source = LocalizationManager.Instance,
                        Mode = global::Avalonia.Data.BindingMode.OneWay,
                        StringFormat = "● {0}",
                    });
                    if (isOffline) status.Foreground = new SolidColorBrush(Color.FromRgb(128, 128, 128));
                    else status.Bind(TextBlock.ForegroundProperty, status.GetResourceObservable("PinkBrush"));
                }

                var container = page?.FindControl<Grid>("BrowserContainer");
                var host = BrowserView;
                if (isOffline)
                {
                    host?.SetStartupWatchOffline(true);
                    // Stop whatever was loading, as WPF navigates to about:blank.
                    if (host?.Source != null) host.Navigate(new Uri("about:blank"));
                    if (container != null) container.Opacity = 0.3;
                }
                else
                {
                    if (container != null) container.Opacity = 1.0;
                    // WPF reloads the selected site only when the browser was already up.
                    if (host?.Source != null) NavigateBrowser(SiteHomeUrl());
                    host?.SetStartupWatchOffline(false);
                }

                // WPF UiUpdates.cs:2582-2622 switches the offline placeholder. Reuse the card's
                // bare live binding and restore its lazy-load prompt when no page has loaded yet.
                page?.SyncBrowserPrompt();
                if (keepAnnouncement) RelocaliseBannerSlot();
                else UpdateBannerWelcomeMessage();
                Log.Debug("Offline mode UI updated: {State}", isOffline ? "disabled" : "enabled");
            }
            catch (Exception ex) { Log.Warning(ex, "Error updating offline mode UI"); }
        }
    }
}
