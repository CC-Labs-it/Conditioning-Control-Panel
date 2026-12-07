using System;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.EmiDesk;
using ConditioningControlPanel.Services.Season;
using ConditioningControlPanel.Services.Startup;
using ConditioningControlPanel.Services.Startup.Conversion;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>What the holiday card needs from the outside (WPF Services/Season/HolidayCard.cs HolidayCardModel); the
/// defaults are the live app, a test swaps them.</summary>
internal sealed class HolidayCardModel
{
    public Func<DateTime> Today { get; init; } = () => DateTime.Now;
    public Func<WinterGiftStatus?> Status { get; init; } = () => WinterGiftHead.Status;
    public Action Claim { get; init; } = WinterGiftHead.Claim;
    /// <summary>Where EMI's shipped body sprite is (null: the card stands without her).</summary>
    public Func<string?> Body { get; init; } = () => EmiChains.BodyPath("idle");
    /// <summary>Lay the winter snow layer over the card (the cap on its top edge). Off in render tests.</summary>
    public bool Snow { get; init; } = true;
}

/// <summary>
/// WPF Services/Season/HolidayCard.cs HolidayCard: offers the holiday card once per winter, the first time the panel
/// is really on screen while the winter look is on. It goes through the startup ladder, so it waits as an Inbox row
/// while a session or the engine runs and never stacks on another card. Panic files a pending offer as an Inbox row
/// (as <see cref="StartupLadder.CancelDeferred"/>), so that offer shows no card by itself later this session, and holds new arms
/// off for <see cref="PanicHold"/> (the engine-stop season change a panic itself raises would arm it at once).
/// DEBUG: env <c>CCP_HOLIDAY_CARD=1</c> shows it on every launch.
/// </summary>
internal static class HolidayCardHead
{
    /// <summary>How long after the panel is on screen the card is offered (a test shortens it).</summary>
    internal static TimeSpan Delay = TimeSpan.FromSeconds(2.5);
    /// <summary>How long a panic holds the offer off (<see cref="WinterGiftButton.PanicHold"/>; a test shortens it).</summary>
    internal static TimeSpan PanicHold = WinterGiftButton.PanicHold;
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
        var hold = new DispatcherTimer(DispatcherPriority.Normal);
        timer.Tick += (_, _) => { timer.Stop(); if (!hold.IsEnabled) Offer(panel); };
        hold.Tick += (_, _) => hold.Stop();   // only swallows the panic's own season change, never re-arms
        void Arm() { if (!_offered && !Disabled && !hold.IsEnabled && panel.IsVisible) { timer.Stop(); timer.Interval = Delay; timer.Start(); } }
        void Hold()
        {
            if (timer.IsEnabled) { timer.Stop(); FileForPanic(); }
            hold.Stop(); hold.Interval = PanicHold; hold.Start();
        }
        void OnSeason() => Dispatcher.UIThread.Post(Arm);
        void OnPanic() { if (Dispatcher.UIThread.CheckAccess()) Hold(); else Dispatcher.UIThread.Post(Hold, DispatcherPriority.Send); }
        panel.PropertyChanged += (_, e) => { if (e.Property == global::Avalonia.Visual.IsVisibleProperty) Arm(); };
        panel.Opened += (_, _) => Arm();
        WinterSeason.Changed += OnSeason;
        WinterSeason.Panic += OnPanic;
        panel.Closed += (_, _) => { timer.Stop(); hold.Stop(); WinterSeason.Changed -= OnSeason; WinterSeason.Panic -= OnPanic; };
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

    /// <summary>Panic with the offer timer running: the row the offer would present goes to the Inbox, never on screen.</summary>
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
            PromoCardWindow.ShowHoliday(new HolidayCardModel());
        }
        catch (Exception ex) { Serilog.Log.Warning("Holiday card failed to open: {Error}", ex.Message); }
    }

    internal static void ResetForTests() => _offered = false;
}
