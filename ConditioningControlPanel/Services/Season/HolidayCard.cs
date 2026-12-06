using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Startup.Conversion;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>Which holiday card a day gets: the one with today's gift on it, or the one that only says thanks.</summary>
    public enum HolidayCardKind { Gift, Thanks }

    /// <summary>
    /// The rules of the holiday card (owner 2026-12-01, "go with the paper card, build it"): once per player and
    /// winter, the first time the panel opens while the winter look is on. Pure, so the tests pin them.
    /// </summary>
    public static class HolidayCardRules
    {
        /// <summary>The key in <c>AppSettings.InboxStamps</c> (machine-local, never synced).</summary>
        public const string StampKey = "holiday_card";

        /// <summary>The winter a day belongs to, named by its December: 6 January 2027 is still winter 2026.</summary>
        public static string SeasonKey(DateTime local) =>
            (local.Month == 1 ? local.Year - 1 : local.Year).ToString(CultureInfo.InvariantCulture);

        /// <summary>EMI wraps one gift a day until the 31st (owner 2026-12-01, was the 24th): from 1 January the
        /// card only says thanks. Inside December the server's status decides which days really hold a gift.</summary>
        public static bool GiftDays(DateTime local) => local.Month == 12;

        /// <summary>The gift card needs a gift that can be opened right now. Anything else (the server switch off,
        /// today's already opened, signed out, offline, after the 31st) is the thanks card, never an error.</summary>
        public static HolidayCardKind Kind(DateTime local, WinterGiftStatus? status) =>
            GiftDays(local) && status is { On: true, Open: true } ? HolidayCardKind.Gift : HolidayCardKind.Thanks;

        /// <summary>Is the card owed? Only while the winter look is on, and once per winter on this PC.</summary>
        public static bool Owed(bool seasonOn, IReadOnlyDictionary<string, string>? stamps, DateTime local, bool forced = false) =>
            forced || (seasonOn && ConversionRules.Owed(stamps, StampKey, SeasonKey(local)));
    }

    /// <summary>What the anniversary gift held (owner 2026-12-02), for the card's Year One face: the Sparkles booked
    /// in all, the day a gifted Prime pass runs to (null: none, the account already pays for Prime), whether the account owns
    /// the Year One set, and the last day a free account can still earn it by subscribing.</summary>
    public sealed record YearOnePresent(int Sparkles, DateTime? PrimeUntil, bool Set, DateTime SetBy);

    /// <summary>What the card window needs from the outside; the defaults are the live app, a test swaps them.</summary>
    internal sealed class HolidayCardModel
    {
        /// <summary>The anniversary gift just opened, or null on every ordinary day (the card then shows its plain
        /// "opened" line). The live source is the claim's own answer (<see cref="WinterGiftService.YearOne"/>).</summary>
        public Func<YearOnePresent?> Present { get; init; } = () => null;
        /// <summary>Open straight on the Year One face when a present is held: the card owed from a claim made on the
        /// title bar present or elsewhere (<see cref="YearOneCard"/>).</summary>
        public bool StartOnPresent { get; init; }
        /// <summary>Called once, when the Year One face is really on screen.</summary>
        public Action? PresentShown { get; init; }
        /// <summary>The avatar as a picture already in memory (the panel's own); wins over <see cref="Avatar"/>.</summary>
        public Func<System.Windows.Media.ImageSource?> AvatarImage { get; init; } = () => null;
        /// <summary>The player's avatar picture for the frame preview (null: a plain disc).</summary>
        public Func<string?> Avatar { get; init; } = () => null;
        /// <summary>A picture for the Deck card preview (null: the plain pink card), and whether it is Scrolller's.</summary>
        public Func<string?> DeckFace { get; init; } = () => null;
        public bool DeckFaceCredit { get; init; }
        /// <summary>Puts the set on (null: the card offers no Wear button).</summary>
        public Action? Wear { get; init; }
        public Func<DateTime> Today { get; init; } = () => DateTime.Now;
        public Func<WinterGiftStatus?> Status { get; init; } = () => WinterGiftService.Status;
        public Action Claim { get; init; } = WinterGiftService.Claim;
        /// <summary>Where EMI's shipped body sprite is (null: the card stands without her).</summary>
        public Func<string?> Body { get; init; } = () => EmiDesk.EmiChains.BodyPath("idle");
        /// <summary>Lay the winter snow layer over the card (the cap on its top edge). Off in render tests.</summary>
        public bool Snow { get; init; } = true;

        /// <summary>The live app's card: the gift service's present, the player's own avatar, and a Wear that puts the
        /// set on. The Deck preview keeps its plain card (previews never show the player's media).</summary>
        public static HolidayCardModel Live(bool startOnPresent = false) => new()
        {
            Present = () => WinterGiftService.YearOne,
            PresentShown = WinterGiftService.YearOneShown,
            AvatarImage = () => App.MainWindowRef?.OwnAvatarImage,
            Wear = YearOneWear.Wear,
            StartOnPresent = startOnPresent,
        };
    }

    /// <summary>
    /// Offers the holiday card. It goes through the startup ladder like every other startup card, so it waits
    /// while a session or the engine runs and never stacks on another card. DEBUG: env <c>CCP_HOLIDAY_CARD=1</c>
    /// shows it on every launch, whatever was seen.
    /// </summary>
    internal static class HolidayCard
    {
        private static DispatcherTimer? _timer;
        private static bool _offered;

        private static bool Forced
        {
            get
            {
#if DEBUG
                try { return Environment.GetEnvironmentVariable("CCP_HOLIDAY_CARD") == "1"; } catch { }
#endif
                return false;
            }
        }

        /// <summary>Call once from the panel. The card is offered a moment after the panel is really on screen.</summary>
        public static void Watch(MainWindow panel)
        {
            try
            {
                _timer = new DispatcherTimer(DispatcherPriority.Normal, panel.Dispatcher) { Interval = TimeSpan.FromSeconds(2.5) };
                _timer.Tick += (_, _) => { _timer?.Stop(); Offer(panel); };
                void Arm() { if (!_offered && panel.IsVisible) { _timer.Stop(); _timer.Start(); } }
                panel.IsVisibleChanged += (_, _) => Arm();
                panel.Loaded += (_, _) => Arm();
                WinterSeason.Changed += () => panel.Dispatcher.BeginInvoke(new Action(Arm));
                if (panel.IsLoaded) Arm();
            }
            catch (Exception ex) { App.Logger?.Debug("Holiday card watch: {E}", ex.Message); }
        }

        private static void Offer(MainWindow panel)
        {
            try
            {
                if (_offered) return;
                // the panel is built hidden behind the launcher: that is not "the panel opened"
                if (!panel.IsVisible || panel.BuildingHiddenForBoot || panel.WindowState == WindowState.Minimized) return;
                var settings = App.Settings?.Current;
                bool forced = Forced;
                if (!HolidayCardRules.Owed(WinterSeason.IsOn, settings?.InboxStamps, DateTime.Now, forced)) return;
                _offered = true;

                var item = new Services.Startup.InboxItem
                {
                    Key = HolidayCardRules.StampKey,
                    Glyph = "🎄",
                    Title = Loc.Get("holiday_card_title"),
                    Summary = Loc.Get("holiday_card_summary"),
                    Open = () => { MarkSeen(); Show(); },
                    Dismiss = MarkSeen,
                };
                var startup = App.StartupLadder;
                if (startup != null) startup.PresentOrInbox(item);
                else item.Open();
            }
            catch (Exception ex) { App.Logger?.Debug("Holiday card offer: {E}", ex.Message); }
        }

        /// <summary>Seen is written when the card is shown (or its inbox row waved away), never when it is only parked.</summary>
        private static void MarkSeen()
        {
            try
            {
                if (App.Settings?.Current is not { } s) return;
                var stamps = s.InboxStamps;
                if (ConversionRules.Stamp(stamps, HolidayCardRules.StampKey, HolidayCardRules.SeasonKey(DateTime.Now)))
                {
                    s.InboxStamps = stamps;
                    App.Settings.Save();
                }
            }
            catch (Exception ex) { App.Logger?.Debug("Holiday card stamp: {E}", ex.Message); }
        }

        private static void Show()
        {
            try
            {
                // the season ended, or the look was switched off, while the row waited: nothing to show
                if (!WinterSeason.IsOn && !Forced) return;
                PromoCardWindow.ShowHoliday(HolidayCardModel.Live());
            }
            catch (Exception ex) { App.Logger?.Warning("Holiday card failed to open: {Error}", ex.Message); }
        }
    }
}
