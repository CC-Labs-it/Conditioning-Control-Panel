using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Announcements;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>
    /// WPF MainWindow.Marquee.cs CheckServerAnnouncement (:881): 7 s after the shell opens, ask the server for
    /// its one live announcement and hand it to the startup Inbox - shown at once when nothing is quiet,
    /// otherwise a "📣" row. Dismissing the row does both halves of the popup's own bookkeeping (local slot and
    /// the per-account record), so news waved away unread never returns on this PC or the next.
    /// </summary>
    public partial class MainShellWindow
    {
        /// <summary>The Core client; seeded by the app at startup only. Unseeded (every test that does not set it) = no check.</summary>
        internal static Func<V2AuthService>? AnnouncementClient;

        private bool _announcementArmed, _announcementClosed;
        private ITimer? _announcementTimer;
        private string? _presentedAnnouncementId;

        private void InitializeServerAnnouncement()
        {
            Opened += (_, _) =>
            {
                if (_announcementArmed || AnnouncementClient == null) return;
                _announcementArmed = true;
                var generation = Platform.StartupLadder.PresentationGeneration;
                // WPF MainWindow.Marquee.cs:712: one startup check after 7 s. Own its lifetime.
                _announcementTimer = Platform.StartupLadder.Time.CreateTimer(state =>
                    Dispatcher.UIThread.Post(() => { if (_announcementTimer != null) _ = CheckServerAnnouncementAsync(generation); }), null,
                    TimeSpan.FromSeconds(7), Timeout.InfiniteTimeSpan);
            };
            Closed += (_, _) =>
            {
                _announcementClosed = true;
                _announcementTimer?.Dispose();
                _announcementTimer = null;
            };
        }

        /// <summary>One check: fetch, skip the dismissed id, route through the startup ladder.</summary>
        internal Task CheckServerAnnouncementAsync() => CheckServerAnnouncementAsync(Platform.StartupLadder.PresentationGeneration);

        private async Task CheckServerAnnouncementAsync(int generation)
        {
            try
            {
                // An explicit check consumes the scheduled check too, so it cannot re-file an opened row.
                _announcementTimer?.Dispose();
                _announcementTimer = null;
                var make = AnnouncementClient;
                if (_announcementClosed || make == null) return;
                var a = await make().GetAnnouncementAsync(CoreSettings.Current.UnifiedId);
                if (_announcementClosed || a == null || a.Id == CoreSettings.Current.DismissedAnnouncementId
                    || a.Id == _presentedAnnouncementId) return;
                _presentedAnnouncementId = a.Id;
                Log.Information("Server announcement received: id={Id}, title={Title}", a.Id, a.Title);

                _serverAnnouncementShownThisLaunch = true; // WPF Marquee.cs:913: claim even when parked.
                string id = a.Id!, title = a.Title!, message = a.Message ?? "";
                // WPF Marquee.cs:944-946: read once so a bad promo is logged once; re-checked at open.
                var promo = PromoCardRules.TryRead(a.Promo, ServerClock.UtcNow, a.ExpiresAt);
                if (a.Promo is { ValueKind: System.Text.Json.JsonValueKind.Object } && promo == null)
                    Log.Information("Announcement {Id}: promo dropped (failed a limit), old popup", id);
                var item = new Services.Startup.InboxItem
                {
                    Key = "announcement:" + id,
                    Glyph = "📣",
                    Title = title,
                    Summary = Summarise(message),
                    Open = () =>
                    {
                        // WPF Marquee.cs:963-967: a promo that still holds gets the paper card; anything else the popup.
                        var live = promo != null && !promo.HasEnded(ServerClock.UtcNow) ? promo : null;
                        if (live != null && TryShowPromoCard(id, title, message, live)) return;
                        new AnnouncementPopup(id, title, message, a.ImageUrl, a.LinkUrl, a.Theme).Show();
                    },
                    Dismiss = () =>
                    {
                        CoreSettings.Current.DismissedAnnouncementId = id;
                        CoreSettings.Save();
                        RecordAnnouncementDismissal(id);
                    },
                };
                if (generation == Platform.StartupLadder.PresentationGeneration) Platform.StartupLadder.PresentOrInbox(item);
                else Platform.StartupLadder.Inbox.File(item);
            }
            catch (Exception ex) { Log.Debug("Failed to check server announcement: {Error}", ex.Message); }
        }

        /// <summary>WPF Marquee.cs TryShowPromoCard (:988): false means the caller shows the old popup.</summary>
        private static bool TryShowPromoCard(string id, string title, string message, PromoCard promo)
        {
            try
            {
                PromoCardWindow.ShowFor(id, title, message, promo);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warning("Announcement {Id}: promo card failed, old popup: {Error}", id, ex.Message);
                return false;
            }
        }

        /// <summary>WPF AnnouncementPopup.RecordServerDismissal: the account half; fire-and-forget, never throws.</summary>
        internal static void RecordAnnouncementDismissal(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrEmpty(CoreSettings.Current.UnifiedId)) return;
            try { _ = AnnouncementClient?.Invoke().DismissAnnouncementAsync(id); }
            catch (Exception ex) { Log.Debug("Could not record announcement dismissal: {Error}", ex.Message); }
        }
    }
}
