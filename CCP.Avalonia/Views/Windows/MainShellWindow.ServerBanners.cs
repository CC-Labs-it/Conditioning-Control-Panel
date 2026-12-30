// PORTED from ConditioningControlPanel/MainWindow/MainWindow.Marquee.cs: InitializeMarqueeBanner's migration and
// server timers (:649-735), RefreshMarqueeFromSettings (:740-774), CheckServerUpdateBanner (:799-826); and the
// URL-first half of BtnUpdateAvailable_Click (MainWindow.AccountShell.cs:482-505), wired in MainShellWindow.AccountShell.cs.
// Timings are WPF's: the marquee 3 s after the window opens and then every 5 minutes, the update banner at 5 s.
// The feed is the Core V2AuthService the announcement already rides (AnnouncementClient, Announcement.cs), so a
// test shell that does not seed it makes no request. Every failure is silent (Core logs at Debug).
// IMPORTED-AND-ADAPTED from trunk cab1eb98f / d30fcf576 (the fetches moved into Core instead of a head HttpClient).

using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        /// <summary>The server banner's download page, when it sent one (WPF _serverUpdateUrl).</summary>
        internal string? ServerUpdateUrl { get; set; }

        private bool _serverBannersArmed;
        private IDisposable? _marqueeStartupTimer;
        private IDisposable? _updateBannerStartupTimer;
        private DispatcherTimer? _marqueeRefreshTimer;

        private void InitializeServerBanners()
        {
            MigrateMarqueeMessage();
            Closed += (_, _) =>
            {
                _marqueeStartupTimer?.Dispose();
                _marqueeStartupTimer = null;
                _updateBannerStartupTimer?.Dispose();
                _updateBannerStartupTimer = null;
                _marqueeRefreshTimer?.Stop();
                _marqueeRefreshTimer = null;
            };
            Opened += (_, _) =>
            {
                if (_windowClosed || _serverBannersArmed || AnnouncementClient == null) return;
                _serverBannersArmed = true;
                _marqueeStartupTimer = ScheduleOnce(() =>
                {
                    _marqueeStartupTimer = null;
                    if (!_windowClosed) _ = RefreshMarqueeFromServerAsync();
                }, TimeSpan.FromSeconds(3));
                _updateBannerStartupTimer = ScheduleOnce(() =>
                {
                    _updateBannerStartupTimer = null;
                    if (!_windowClosed) _ = CheckServerUpdateBannerAsync();
                }, TimeSpan.FromSeconds(5));
                var refresh = _marqueeRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
                refresh.Tick += (_, _) => { if (!_windowClosed) _ = RefreshMarqueeFromServerAsync(); };
                refresh.Start();
            };
        }

        /// <summary>WPF InitializeMarqueeBanner :656-667: the one-shot neutral-default migration, then a banner nobody
        /// wrote (blank, or one of the two retired defaults) takes the active mod's line.</summary>
        private static void MigrateMarqueeMessage()
        {
            try
            {
                var s = CoreSettings.Current;
                s.MigrateMarqueeMessage(App.Mods?.ActiveModId);
                var saved = s.MarqueeMessage;
                if (string.IsNullOrWhiteSpace(saved) || saved.Contains("WELCOME TO YOUR CONDITIONING") || saved.Contains("RELAX AND SUBMIT"))
                    s.MarqueeMessage = Tabs.MarqueeScroller.ResolveDefaultMarqueeMessage();
            }
            catch (Exception ex) { Log.Warning("Failed to initialize marquee banner: {Error}", ex.Message); }
        }

        /// <summary>WPF RefreshMarqueeFromSettings: a new, non-blank server line replaces the saved one and the
        /// Home strip restarts. Compared against the RAW saved value (WPF :757-763: an upper-cased copy never
        /// matched a mixed-case message, so the strip restarted on every poll).</summary>
        internal async Task RefreshMarqueeFromServerAsync()
        {
            if (_windowClosed) return;
            var make = AnnouncementClient;
            if (make == null) return;
            var message = await make().GetMarqueeMessageAsync(ConditioningControlPanel.Avalonia.BillboardServices.BoardService.Shared.OnMarquee);
            if (_windowClosed || message == null || message == CoreSettings.Current.MarqueeMessage) return;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_windowClosed || message == CoreSettings.Current.MarqueeMessage) return;
                Log.Information("Marquee message updated from server");
                CoreSettings.Current.MarqueeMessage = message;
                Named<Tabs.SettingsTabView>("SettingsTab")?.StartMarqueeAnimation();
            });
        }

        internal static Version CurrentAppVersion() =>
            Version.TryParse(CoreReleaseContent.AppVersion, out var v) ? v : new Version(1, 0, 0);

        /// <summary>WPF CheckServerUpdateBanner: when the server names a newer build, the pill turns urgent.</summary>
        internal async Task CheckServerUpdateBannerAsync()
        {
            if (_windowClosed) return;
            var make = AnnouncementClient;
            if (make == null) return;
            var banner = await make().GetUpdateBannerAsync(CurrentAppVersion());
            if (_windowClosed || banner == null) return;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_windowClosed) return;
                Log.Information("Server update banner enabled: version={Version}", banner.Version);
                ApplyServerUpdateBanner(banner.Version!, banner.Url);
            });
        }

        /// <summary>https, on cclabs.app (or below it) or on our own GitHub repository. A file, a share, a program or a
        /// look-alike host is refused.</summary>
        internal static bool IsOurUpdatePage(string? url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps
                || u.UserInfo.Length != 0 || !u.IsDefaultPort) return false;
            var host = u.IdnHost.ToLowerInvariant();
            return host == "cclabs.app" || host.EndsWith(".cclabs.app", StringComparison.Ordinal)
                || (host == "github.com" && u.AbsolutePath.StartsWith("/CC-Labs-it/Conditioning-Control-Panel/", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>WPF Marquee.cs:816-826: Tag "UrgentUpdate", "Update to v{0}", and the download tooltip when the
        /// banner carries a URL (the pill then opens it), else the install one.</summary>
        internal void ApplyServerUpdateBanner(string version, string? url)
        {
            if (_windowClosed) return;
            // Row B128: the pill hands this address to the system, so only a page of ours counts; any other runs the updater.
            if (!string.IsNullOrEmpty(url) && !IsOurUpdatePage(url))
            {
                Log.Warning("Server update banner: the address is not one of ours, the updater runs instead");
                url = null;
            }
            ServerUpdateUrl = url;
            if (Named<Button>("BtnUpdateAvailable") is not { } b) return;
            b.Tag = "UrgentUpdate";
            b.Bind(ContentControl.ContentProperty, LocF("btn_update_to_version", version));
            b.Bind(ToolTip.TipProperty, LocF(!string.IsNullOrEmpty(url)
                ? "tooltip_update_to_version_download" : "tooltip_update_to_version_install", version));
        }
    }
}
