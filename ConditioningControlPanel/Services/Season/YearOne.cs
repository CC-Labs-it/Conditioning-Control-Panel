using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Threading;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Prizes;
using ConditioningControlPanel.Services.Startup.Conversion;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>
    /// Opens the Year One card when one is owed and no holiday card on screen has already turned into it: after a
    /// claim from the title bar present, or when the status says so at launch (claimed on the website, or the set
    /// earned by a later subscription). It goes through the startup ladder like the holiday card, so it waits
    /// while a session or the engine runs and never stacks on another card.
    /// </summary>
    internal static class YearOneCard
    {
        private static MainWindow? _panel;
        private static YearOnePresent? _offeredFor;

        /// <summary>Call once from the panel.</summary>
        public static void Watch(MainWindow panel)
        {
            try
            {
                _panel = panel;
                WinterGiftService.Changed += Queue;
                panel.IsVisibleChanged += (_, _) => Queue();
                panel.StateChanged += (_, _) => Queue();
                // the present starts the service too; this covers a title bar without one
                WinterGiftService.Start();
            }
            catch (Exception ex) { App.Logger?.Debug("Year One card watch: {E}", ex.Message); }
        }

        /// <summary>After every other listener of the same change: an open holiday card turns itself over first,
        /// and then nothing is owed any more.</summary>
        private static void Queue()
        {
            try { _panel?.Dispatcher.BeginInvoke(new Action(Offer), DispatcherPriority.Background); }
            catch (Exception ex) { App.Logger?.Debug("Year One card queue: {E}", ex.Message); }
        }

        private static void Offer()
        {
            try
            {
                var panel = _panel;
                if (panel == null || !WinterGiftService.YearOneCardOwed || WinterGiftService.YearOne is not { } present) return;
                if (ReferenceEquals(_offeredFor, present)) return;
                if (!panel.IsVisible || panel.BuildingHiddenForBoot || panel.WindowState == WindowState.Minimized) return;
                _offeredFor = present;
                var item = new Startup.InboxItem
                {
                    Key = YearOneRules.StampKey,
                    Glyph = "🎁",
                    Title = Loc.Get("year_one_card_title"),
                    Summary = Loc.Get("year_one_card_summary"),
                    Open = Show,
                    Dismiss = WinterGiftService.YearOneShown,
                };
                var startup = App.StartupLadder;
                if (startup != null) startup.PresentOrInbox(item);
                else item.Open();
            }
            catch (Exception ex) { App.Logger?.Debug("Year One card offer: {E}", ex.Message); }
        }

        private static void Show()
        {
            try { PromoCardWindow.ShowHoliday(HolidayCardModel.Live(startOnPresent: true)); }
            catch (Exception ex) { App.Logger?.Warning("Year One card failed to open: {Error}", ex.Message); }
        }
    }

    /// <summary>
    /// "Wear them": the frame goes on the profile card (the Prize Counter's own Wear, settings first, the push
    /// behind) and the band on the Deck cards (the look wardrobe). Both ask the account's grants, and the grants of
    /// a gift opened a moment ago may still be on their way, so a refusal waits for them once and tries again.
    /// </summary>
    internal static class YearOneWear
    {
        internal static Func<string, bool> WearFrame { get; set; } = id => OwnProfileLook.RealWear(id);
        internal static Func<bool> WearBand { get; set; } = () => LookWardrobe.Wear(WornLooks.Card, YearOneRules.Band);
        internal static Action AskForGrants { get; set; } = () => PrizeCounter.PrizeCounterHostService.RefreshWalletInBackground(force: true);

        private static bool _waiting;

        public static void Wear()
        {
            if (TryBoth()) return;
            if (_waiting) return;
            _waiting = true;
            void Again()
            {
                PrizeGrants.GrantsChanged -= Again;
                _waiting = false;
                TryBoth();
            }
            PrizeGrants.GrantsChanged += Again;
            try { AskForGrants(); } catch (Exception ex) { App.Logger?.Debug("Year One wear: grants not asked: {E}", ex.Message); }
        }

        private static bool TryBoth()
        {
            bool frame = false, band = false;
            try { frame = WearFrame(YearOneRules.Frame); } catch (Exception ex) { App.Logger?.Debug("Year One wear: frame: {E}", ex.Message); }
            try { band = WearBand(); } catch (Exception ex) { App.Logger?.Debug("Year One wear: band: {E}", ex.Message); }
            return frame && band;
        }
    }
}
