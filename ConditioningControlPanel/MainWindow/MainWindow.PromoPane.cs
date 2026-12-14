using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Billboard;
using ConditioningControlPanel.Services.Billboard.Promo;

namespace ConditioningControlPanel
{
    /// <summary>
    /// The first launch after an update may open Home on the partner offer, once per version
    /// (staff request, 2026-12-10). <see cref="PromoPaneRule"/> decides; this file waits for a
    /// quiet screen and turns the board to the card. It opens no window.
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>The browser card is folded for this run so the board shows. Never saved: like a
        /// reveal, it is not a preference, and the chevron or anything calling the browser ends it.</summary>
        private bool _promoFold;

        /// <summary>
        /// Call BEFORE What's New, which stamps <c>LastSeenVersion</c>. Spends this version's one
        /// chance right away, whatever comes of it.
        /// </summary>
        private void QueuePromoPane()
        {
            try
            {
                var settings = App.Settings?.Current;
                if (settings == null) return;
                var version = UpdateService.AppVersion;
                bool due = PromoPaneRule.IsDue(settings.PromoPaneAfterUpdate, settings.LastSeenVersion, settings.PromoPaneVersion, version);
                if (settings.PromoPaneVersion != version)
                {
                    settings.PromoPaneVersion = version;
                    App.Settings?.Save();
                }
                if (due) Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(async () => await OpenPromoPaneWhenQuietAsync()));
            }
            catch (Exception ex) { App.Logger?.Warning(ex, "Promo pane: launch check failed"); }
        }

        private async Task OpenPromoPaneWhenQuietAsync()
        {
            try
            {
                BillboardWiring.Start();
                var provider = BillboardWiring.Providers.OfType<PromoSpotProvider>().FirstOrDefault();
                if (provider == null) return;
                await provider.RefreshAsync();
                if (provider.LiveCard(DateTime.UtcNow) == null) return;

                // What's New, the update dialog and the launcher go first. Two quiet looks in a row,
                // because the tour What's New offers starts just after its dialog closes.
                int quiet = 0;
                for (int i = 0; i < 600 && quiet < 2; i++)
                {
                    await Task.Delay(500);
                    bool busy = !IsLoaded || !IsVisible || App.IsUpdateDialogActive || IsStartupDialogShowing
                                || App.StartupLadder?.IsLadderIdle == false;
                    quiet = busy ? 0 : quiet + 1;
                }
                if (quiet < 2) return;

                // Someone already doing something keeps their screen.
                if (App.Tutorial?.IsActive == true || _isRunning || _sessionEngine?.IsRunning == true || _browserRevealed) return;

                var card = provider.LiveCard(DateTime.UtcNow);
                var snoozes = App.Settings?.Current?.BillboardSnoozedUntil ?? new Dictionary<string, DateTime>();
                if (card == null || DashboardBillboard.IsSnoozed(card, snoozes, DateTime.UtcNow)) return;

                ShowTab("settings"); // the dashboard
                _promoFold = true;
                ApplyBrowserFold(animate: false);
                bool shown = _billboardHost?.ShowCard(card.Id) == true;
                App.Logger?.Information("Promo pane: first launch of this version, shown={Shown}", shown);
            }
            catch (Exception ex) { App.Logger?.Warning(ex, "Promo pane: could not open"); }
        }
    }
}
