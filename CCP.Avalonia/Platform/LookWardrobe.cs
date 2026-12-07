using System;
using System.Collections.Generic;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Prizes;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>One look on a Studio "Look" row (WPF Services/Prizes/LookWardrobe.cs LookChoice).</summary>
internal sealed record LookChoice(string Id, string Slot, bool Worn)
{
    /// <summary>The shop's own name key (<c>shop_item_fx_bubble_heart_name</c>).</summary>
    public string NameKey => "shop_item_" + Id.Replace('.', '_').Replace('-', '_') + "_name";
    /// <summary>The shop's one-line explanation (<c>shop_sheet_tip_fx_bubble_heart</c>).</summary>
    public string TipKey => "shop_sheet_tip_" + Id.Replace('.', '_').Replace('-', '_');
}

/// <summary>
/// WPF Services/Prizes/LookWardrobe.cs, the free rows of the bubble slot. Baubles (owner 2026-12-01) is a free bubble
/// skin for everyone, offered on the Bubbles page beside Soap. It is no shop row and never reaches the server: the pick
/// lives in <see cref="AppSettings.BubbleBaubles"/> on this PC and shows only while the account's worn bubble is the free
/// Soap. What the effects read stays <see cref="WornLooks"/>; <see cref="Wire"/> puts the pick there.
/// shortcut: no shop catalogue and no /v2/equip on this head yet, so the row lists only Soap and Baubles and a bought
/// skin is not taken off when Baubles is picked; port WPF's catalogue chips and AccountLookStore.Equip with the shop.
/// </summary>
internal static class LookWardrobe
{
    public const string FreeBaubles = "fx.bubble.baubles";

    /// <summary>The settings the pick lives in, and their save (tests swap both).</summary>
    internal static Func<AppSettings?> Settings = () => App.Settings?.Current;
    internal static Action Save = () => App.Settings?.Save();

    private static bool BaublesPicked
    {
        get { try { return Settings()?.BubbleBaubles == true; } catch { return false; } }
    }

    /// <summary>WPF Worn: the account's row; on the bubble slot Baubles while the free Soap is worn and Baubles is picked.</summary>
    internal static string? Worn(string slot, string? account)
    {
        var free = WornLooks.DefaultOf(slot);
        return slot == WornLooks.Bubble && (account == null || account == free) && BaublesPicked ? FreeBaubles : account;
    }

    /// <summary>Startup, after the account store wired <see cref="WornLooks"/>: the Baubles pick rides on its answers.</summary>
    internal static void Wire()
    {
        var account = WornLooks.Source;
        WornLooks.Source = slot =>
        {
            string? id = null;
            try { id = account?.Invoke(slot); } catch { }
            return Worn(slot, id);
        };
    }

    /// <summary>The bubble row's choices: the free Soap first, then Baubles (WPF Choices inserts it at index 1).</summary>
    internal static IReadOnlyList<LookChoice> Choices(string slot)
    {
        if (slot != WornLooks.Bubble || WornLooks.DefaultOf(slot) is not { } soap) return Array.Empty<LookChoice>();
        var worn = WornLooks.Get(slot);
        return new[] { new LookChoice(soap, slot, worn == soap), new LookChoice(FreeBaubles, slot, worn == FreeBaubles) };
    }

    /// <summary>WPF Wear for the free rows: Baubles sets the pick, Soap clears it. Refused (false) for anything else.</summary>
    internal static bool Wear(string slot, string itemId)
    {
        if (slot != WornLooks.Bubble || (itemId != FreeBaubles && itemId != WornLooks.DefaultOf(slot))) return false;
        bool on = itemId == FreeBaubles;
        try
        {
            var s = Settings();
            if (s == null) return false;
            if (s.BubbleBaubles == on) return true;
            s.BubbleBaubles = on;
            Save();
        }
        catch { return false; }
        WornLooks.Raise(slot);
        return true;
    }
}
