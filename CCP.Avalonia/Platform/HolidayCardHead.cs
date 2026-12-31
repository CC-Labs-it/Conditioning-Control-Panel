using System;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Prizes;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.EmiDesk;
using ConditioningControlPanel.Services.Season;
using ConditioningControlPanel.Services.Startup;
using ConditioningControlPanel.Services.Startup.Conversion;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>What the holiday card needs from the outside (WPF Services/Season/HolidayCard.cs HolidayCardModel); the
/// defaults are the live app, a test swaps them.</summary>
internal sealed class HolidayCardModel
{
    public Func<YearOnePresent?> Present { get; init; } = () => null;
    public bool StartOnPresent { get; init; }
    public Action? PresentShown { get; init; }
    /// <summary>The avatar as a picture already in memory (the panel's own); wins over <see cref="Avatar"/>.</summary>
    public Func<IImageBrushSource?> AvatarImage { get; init; } = () => null;
    /// <summary>The player's avatar picture file for the frame preview (WPF HolidayCardModel.Avatar; null: a plain disc). The live
    /// card leaves it unset, as WPF's does; a render or test hands one in.</summary>
    public Func<string?> Avatar { get; init; } = () => null;
    /// <summary>A picture for the Year One Deck preview (WPF HolidayCardModel.DeckFace); the live card keeps its plain card,
    /// as WPF's does (previews never show the player's media), a render or test hands one in.</summary>
    public Func<string?> DeckFace { get; init; } = () => null;
    /// <summary>The preview's picture came from Scrolller: draw the Deck's own "via Scrolller" mark inside the band.</summary>
    public bool DeckFaceCredit { get; init; }
    public Func<DateTime> Today { get; init; } = () => DateTime.Now;
    public Func<WinterGiftStatus?> Status { get; init; } = () => WinterGiftHead.Status;
    public Action Claim { get; init; } = WinterGiftHead.Claim;
    /// <summary>Puts the Year One set on (null: the card offers no Wear button; WPF HolidayCardModel.Wear).</summary>
    public Action? Wear { get; init; }
    /// <summary>Where EMI's shipped body sprite is (null: the card stands without her).</summary>
    public Func<string?> Body { get; init; } = () => EmiChains.BodyPath("idle");
    /// <summary>Lay the winter snow layer over the card (the cap on its top edge). Off in render tests.</summary>
    public bool Snow { get; init; } = true;

    public static HolidayCardModel Live(bool startOnPresent = false) => new() { Present = () => WinterGiftHead.YearOne, PresentShown = WinterGiftHead.YearOneShown, AvatarImage = () => MainShellWindow.Current?.OwnAvatarImage, StartOnPresent = startOnPresent, Wear = YearOneWear.Wear };
}

/// <summary>
/// WPF Services/Season/HolidayCard.cs HolidayCard: offers the holiday card once per winter, the first time the panel
/// is really on screen while the winter look is on. It goes through the startup ladder, so it waits as an Inbox row
/// while a session or the engine runs and never stacks on another card. Panic is read from the app-wide
/// <see cref="PanicAftermath"/> every panic route arms: a panic after the arm files the pending offer as an Inbox row
/// (as <see cref="StartupLadder.CancelDeferred"/>), so that offer shows no card by itself later this session, and nothing
/// arms during the panic quiet (the user's START ends it).
/// DEBUG: env <c>CCP_HOLIDAY_CARD=1</c> shows it on every launch.
/// </summary>
internal static class HolidayCardHead
{
    /// <summary>How long after the panel is on screen the card is offered (a test shortens it).</summary>
    internal static TimeSpan Delay = TimeSpan.FromSeconds(2.5);
    private static bool _offered;

    internal static bool Offered => _offered;

    /// <summary>Tests: no shell a test shows offers the card (set by the test module initializer).</summary>
    internal static bool Disabled;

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

    /// <summary>WPF Watch: called once per shell. The card is offered a moment after the panel is really on screen.</summary>
    internal static void Watch(Window panel)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Normal);
        long panics = 0;
        int generation = 0;
        // Any panic since the arm (every route bumps PanicCount), its quiet, or a game-pause press (CancelDeferred only):
        // the offer goes to the Inbox, never on screen.
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (PanicAftermath.PanicCount != panics || PanicAftermath.TriggersSilenced() || StartupLadder.PresentationGeneration != generation) FileForPanic();
            else Offer(panel);
        };
        // During the panic quiet nothing arms: the offer waits for the user's START, as EMI's offers do.
        void Arm()
        {
            if (_offered || Disabled || !panel.IsVisible || PanicAftermath.TriggersSilenced()) return;
            panics = PanicAftermath.PanicCount;
            generation = StartupLadder.PresentationGeneration;
            timer.Stop(); timer.Interval = Delay; timer.Start();
        }
        void OnSeason() => Dispatcher.UIThread.Post(Arm);
        panel.PropertyChanged += (_, e) => { if (e.Property == global::Avalonia.Visual.IsVisibleProperty) Arm(); };
        panel.Opened += (_, _) => Arm();
        WinterSeason.Changed += OnSeason;
        panel.Closed += (_, _) => { timer.Stop(); WinterSeason.Changed -= OnSeason; };
    }

    private static void Offer(Window panel)
    {
        try
        {
            if (_offered || Disabled) return;
            // the panel built hidden behind the launcher is not "the panel opened"
            if (!panel.IsVisible || panel is MainShellWindow { BuildingHiddenForBoot: true } || panel.WindowState == WindowState.Minimized) return;
            if (!HolidayCardRules.Owed(WinterSeason.IsOn, CoreSettings.Current.InboxStamps, DateTime.Now, Forced)) return;
            _offered = true;
            StartupLadder.PresentOrInbox(Item());
        }
        catch (Exception ex) { Serilog.Log.Debug("Holiday card offer: {E}", ex.Message); }
    }

    /// <summary>Panic since the offer was armed: the row the offer would present goes to the Inbox, never on screen.</summary>
    private static void FileForPanic()
    {
        try
        {
            if (_offered || Disabled) return;
            if (!HolidayCardRules.Owed(WinterSeason.IsOn, CoreSettings.Current.InboxStamps, DateTime.Now, Forced)) return;
            _offered = true;
            StartupLadder.Inbox.File(Item());
        }
        catch (Exception ex) { Serilog.Log.Debug("Holiday card panic file: {E}", ex.Message); }
    }

    private static InboxItem Item() => new()
    {
        Key = HolidayCardRules.StampKey,
        IconKey = "Gift", // WPF used a tree emoji glyph; Inbox rows here draw IconGlyph kinds
        Title = Loc.Get("holiday_card_title"),
        Summary = Loc.Get("holiday_card_summary"),
        Open = () => { MarkSeen(); Show(); },
        Dismiss = MarkSeen,
    };

    /// <summary>Seen is written when the card is shown (or its Inbox row waved away), never when it is only parked.</summary>
    private static void MarkSeen()
    {
        try
        {
            var s = CoreSettings.Current;
            var stamps = s.InboxStamps;
            if (!ConversionRules.Stamp(stamps, HolidayCardRules.StampKey, HolidayCardRules.SeasonKey(DateTime.Now))) return;
            s.InboxStamps = stamps;
            CoreSettings.Save();
        }
        catch (Exception ex) { Serilog.Log.Debug("Holiday card stamp: {E}", ex.Message); }
    }

    private static void Show()
    {
        try
        {
            // the season ended, or the look was switched off, while the row waited: nothing to show
            if (!WinterSeason.IsOn && !Forced) return;
            PromoCardWindow.ShowHoliday(HolidayCardModel.Live());
        }
        catch (Exception ex) { Serilog.Log.Warning("Holiday card failed to open: {Error}", ex.Message); }
    }

    internal static void ResetForTests() => _offered = false;
}

/// <summary>WPF Services/Season/YearOne.cs YearOneCard: offers the Year One card through StartupLadder when owed,
/// and files pending offers to the Inbox on panic (PanicAftermath / StartupLadder.CancelDeferred).</summary>
internal static class YearOneCardHead
{
    private static Window? _panel;
    private static Action? _unwatch;
    private static YearOnePresent? _offeredFor;
    internal static bool Disabled;

    internal static void Watch(Window panel)
    {
        try
        {
            _unwatch?.Invoke();
            _panel = panel;
            void Queue() { if (Disabled) return; var (panics, gen) = (PanicAftermath.PanicCount, StartupLadder.PresentationGeneration); Dispatcher.UIThread.Post(() => Offer(panel, panics, gen), DispatcherPriority.Background); }
            void OnProp(object? _, global::Avalonia.AvaloniaPropertyChangedEventArgs e) { if (e.Property == global::Avalonia.Visual.IsVisibleProperty || e.Property == Window.WindowStateProperty) Queue(); }
            Action detach = null!;
            void OnOpened(object? _, EventArgs __) => Queue();
            void OnClosed(object? _, EventArgs __) => detach();
            detach = () =>
            {
                WinterGiftHead.Changed -= Queue;
                panel.PropertyChanged -= OnProp;
                panel.Opened -= OnOpened;
                panel.Closed -= OnClosed;
                if (ReferenceEquals(_panel, panel)) _panel = null;
                if (ReferenceEquals(_unwatch, detach)) _unwatch = null;
            };
            _unwatch = detach;
            WinterGiftHead.Changed += Queue;
            panel.PropertyChanged += OnProp;
            panel.Opened += OnOpened;
            panel.Closed += OnClosed;
            if (!Disabled) WinterGiftHead.Start();
        }
        catch (Exception ex) { Serilog.Log.Debug("Year One card watch: {E}", ex.Message); }
    }

    private static void Offer(Window panel, long panics, int gen)
    {
        try
        {
            if (Disabled || !ReferenceEquals(_panel, panel) || !WinterGiftHead.YearOneCardOwed || WinterGiftHead.YearOne is not { } present || Equals(_offeredFor, present) || StartupLadder.Inbox.Contains(YearOneRules.StampKey)) return;
            if (!panel.IsVisible || panel is MainShellWindow { BuildingHiddenForBoot: true } || panel.WindowState == WindowState.Minimized) return;
            _offeredFor = present;
            var item = new InboxItem { Key = YearOneRules.StampKey, IconKey = "Gift", Title = Loc.Get("year_one_card_title"), Summary = Loc.Get("year_one_card_summary"), Open = Show, Dismiss = WinterGiftHead.YearOneShown };
            if (PanicAftermath.PanicCount != panics || PanicAftermath.TriggersSilenced() || StartupLadder.PresentationGeneration != gen) StartupLadder.Inbox.File(item);
            else StartupLadder.PresentOrInbox(item);
        }
        catch (Exception ex) { Serilog.Log.Debug("Year One card offer: {E}", ex.Message); }
    }

    private static void Show()
    {
        try
        {
            // already shown on an open holiday card, or signed out while the Inbox row waited: nothing to show
            if (!WinterGiftHead.YearOneCardOwed || WinterGiftHead.YearOne == null) return;
            PromoCardWindow.ShowHoliday(HolidayCardModel.Live(startOnPresent: true));
        }
        catch (Exception ex) { Serilog.Log.Warning("Year One card failed to open: {Error}", ex.Message); }
    }

    internal static void ResetForTests() { _unwatch?.Invoke(); _unwatch = null; _offeredFor = null; _panel = null; }
}

/// <summary>
/// WPF Services/Season/YearOne.cs YearOneWear, "Wear them": the frame goes on the profile card (the Prize Counter's
/// own Wear, settings first, the push behind) and the band on the Deck cards (the look wardrobe). Both ask the
/// account's grants, and the grants of a gift opened a moment ago may still be on their way, so a refusal waits for
/// them once and tries again. The set stays dormant until the server sends year_one (no present, no button). The band
/// lands on this PC at once and goes up through the account look store's <c>/v2/equip</c> family looks push, as on WPF.
/// </summary>
internal static class YearOneWear
{
    internal static Func<string, bool> WearFrame { get; set; } = id => MainShellWindow.Current?.WearProfileItemFromCounter(id) == true;
    internal static Func<bool> WearBand { get; set; } = () => LookWardrobe.Wear(WornLooks.Card, YearOneRules.Band);
    internal static Action AskForGrants { get; set; } = () => SparkleWalletBootRead.Refresh(force: true);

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
        try { AskForGrants(); } catch (Exception ex) { Serilog.Log.Debug("Year One wear: grants not asked: {E}", ex.Message); }
    }

    internal static void ResetForTests() => _waiting = false;

    private static bool TryBoth()
    {
        bool frame = false, band = false;
        try { frame = WearFrame(YearOneRules.Frame); } catch (Exception ex) { Serilog.Log.Debug("Year One wear: frame: {E}", ex.Message); }
        try { band = WearBand(); } catch (Exception ex) { Serilog.Log.Debug("Year One wear: band: {E}", ex.Message); }
        return frame && band;
    }
}
