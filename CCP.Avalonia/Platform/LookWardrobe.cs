using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.PrizeCounter;
using ConditioningControlPanel.Services.Prizes;
using ConditioningControlPanel.Services.Prizes.AccountLooks;
using FogLooks = ConditioningControlPanel.SuperCore.FogLooks;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>One look on a Studio "Look" row: the shop's row id, its price, and whether this account owns and wears it
/// (WPF Services/Prizes/LookWardrobe.cs LookChoice).</summary>
internal sealed record LookChoice(string Id, string Slot, int Price, bool Owned, bool Worn, bool Gift = false)
{
    /// <summary>The shop's own name key (<c>shop_item_fx_bubble_heart_name</c>).</summary>
    public string NameKey => "shop_item_" + Id.Replace('.', '_').Replace('-', '_') + "_name";
    /// <summary>The shop's one-line explanation (<c>shop_sheet_tip_fx_bubble_heart</c>).</summary>
    public string TipKey => "shop_sheet_tip_" + Id.Replace('.', '_').Replace('-', '_');
}

/// <summary>Free only (WPF FreeOnlyLookStore): only the free row of each slot is owned and worn, everything else is
/// locked, and nothing is ever sent anywhere. The store before startup wired the account one, and in tests.</summary>
internal sealed class FreeOnlyLookStore : ILookStore
{
    public bool Owns(string itemId) => LookWardrobe.Catalogue.Any(e => e.Id == itemId && e.Price == 0);
    public string? Worn(string slot) => null;
    public bool Equip(string slot, string? itemId) => itemId == null || itemId == WornLooks.DefaultOf(slot);
}

#if DEBUG
/// <summary>The DEBUG shop preview (WPF PreviewLookStore): the SAME state file and rules the shop page uses, so a look
/// worn here shows as worn in the shop on its next open, and the other way round.</summary>
internal sealed class PreviewLookStore : ILookStore
{
    private readonly ShopPreviewBackend _backend;
    public PreviewLookStore(ShopPreviewBackend backend) { _backend = backend; }
    public bool Owns(string itemId) => _backend.Owns(itemId);
    public string? Worn(string slot) => _backend.Worn(slot);
    public bool Equip(string slot, string? itemId)   // the backend raises the slots it changed
        => _backend.Handle(ShopPreviewBackend.OpEquip, new Newtonsoft.Json.Linq.JObject { ["slot"] = slot, ["itemId"] = itemId }, null)["ok"]?.ToObject<bool>() == true;
}
#endif

/// <summary>
/// THE LOOK WARDROBE (WPF Services/Prizes/LookWardrobe.cs): the one seam the Studio "Look" rows talk to. What this
/// account owns and wears per slot, wear one, Two-tone's switch and second colour. What the EFFECTS read stays
/// <see cref="WornLooks"/>; a wear here lands there at once (the account store keeps it owed until <c>/v2/equip</c>
/// takes it), so new bubbles, the next card, the next word and the fog's next frame follow before the server answers.
/// <para>Baubles (owner 2026-12-01) is a free bubble skin for everyone, offered beside Soap. It is no shop row and never
/// reaches the server: the pick lives in <see cref="AppSettings.BubbleBaubles"/> on this PC and shows only while the
/// account's worn bubble is the free Soap, so wearing any other skin takes it off.</para>
/// <para>A look is not a session value: sessions and presets never write it.</para>
/// </summary>
internal static class LookWardrobe
{
    public const string FreeBaubles = "fx.bubble.baubles";

    /// <summary>The desktop's catalogue of looks, in shelf order (prices as the shop's). "Not out yet" rows are left out.</summary>
    internal static IEnumerable<PreviewEffect> Catalogue => ShopPreviewRules.Effects.Where(e => !e.Todo);

    /// <summary>The settings the Baubles pick lives in, and their save (tests swap both).</summary>
    internal static Func<AppSettings?> Settings = () => App.Settings?.Current;
    internal static Action Save = () => App.Settings?.Save();

    private static bool BaublesPicked
    {
        get { try { return Settings()?.BubbleBaubles == true; } catch { return false; } }
    }

    private static void SetBaubles(bool on)
    {
        try
        {
            var s = Settings();
            if (s == null || s.BubbleBaubles == on) return;
            s.BubbleBaubles = on;
            Save();
        }
        catch { }
    }

    /// <summary>The account store startup handed over (null before, and on the render path).</summary>
    internal static AccountLookStore? Account { get; private set; }

    private static ILookStore? _store;
    internal static ILookStore Store
    {
        get => _store ??= DefaultStore();
        set => _store = value;
    }

    private static ILookStore DefaultStore()
    {
#if DEBUG
        if (ShopPreviewBackend.Enabled) return new PreviewLookStore(ShopPreviewBackend.Shared);
#endif
        return Account ?? (ILookStore)new FreeOnlyLookStore();
    }

    /// <summary>Startup, after the account store wired itself (WPF AccountLookStore.Wire): outside the preview the
    /// effects read the wardrobe, which asks the account store and adds the free Baubles pick.</summary>
    internal static void Wire(AccountLookStore? account = null)
    {
        if (account != null) { Account = account; _store = null; }
#if DEBUG
        if (ShopPreviewBackend.Enabled) return;
#endif
        WornLooks.Source = ReadWorn;
    }

    /// <summary>The account store's once-per-launch read of <c>/v2/equip</c> family looks (WPF
    /// MainWindow.ProfileCosmetics OnProfileEquipProfileLoaded). No store, or the preview: nothing.</summary>
    internal static System.Threading.Tasks.Task PullOnceAsync()
    {
#if DEBUG
        if (ShopPreviewBackend.Enabled) return System.Threading.Tasks.Task.CompletedTask;
#endif
        return Account?.PullOnceAsync() ?? System.Threading.Tasks.Task.CompletedTask;
    }

    /// <summary>The effects' question through the wardrobe (WPF AccountLookStore.ReadWorn; owned checked here).</summary>
    internal static string? ReadWorn(string slot) => slot switch
    {
        WornLooks.Mix => TwoToneOn ? FogLooks.Twotone : null,
        WornLooks.Fog2 => TwoToneOn ? SecondFogColour : null,
        WornLooks.Fog => null,
        _ => Worn(slot),
    };

    /// <summary>The looks of a slot for a Studio row: the shelf in order (the free row first, owned and worn marked,
    /// the rest locked with their price), Baubles beside Soap, then a gift this account owns. A gift look is never
    /// listed locked. Fog has none (Two-tone is its own block).</summary>
    internal static IReadOnlyList<LookChoice> Choices(string slot)
    {
        var worn = Worn(slot);
        var list = Catalogue.Where(e => e.Slot == slot && !e.Special)
            .Select(e => new LookChoice(e.Id, slot, e.Price, Owned(e.Id), e.Id == worn))
            .ToList();
        if (slot == WornLooks.Bubble)
            list.Insert(Math.Min(1, list.Count), new LookChoice(FreeBaubles, slot, 0, true, worn == FreeBaubles));
        list.AddRange(ShopPreviewRules.Gifts.Where(e => e.Slot == slot && Owned(e.Id))
            .Select(e => new LookChoice(e.Id, slot, 0, true, e.Id == worn, Gift: true)));
        return list;
    }

    /// <summary>The free row of a slot and Baubles are always owned; the rest asks the store.</summary>
    internal static bool Owned(string itemId)
    {
        if (itemId == FreeBaubles) return true;
        if (Catalogue.Any(e => e.Id == itemId && e.Price == 0)) return true;
        try { return Store.Owns(itemId); } catch { return false; }
    }

    /// <summary>The row worn in a slot; its free row when nothing (or something no longer owned) is worn.</summary>
    internal static string Worn(string slot)
    {
        string? id = null;
        try { id = Store.Worn(slot); } catch { }
        var worn = id != null && Owned(id) ? id : WornLooks.DefaultOf(slot) ?? "";
        return slot == WornLooks.Bubble && worn == WornLooks.DefaultOf(slot) && BaublesPicked ? FreeBaubles : worn;
    }

    /// <summary>Wear a look: it lands at once (the chip presses in, the effects follow) and the account store pushes it.
    /// Refused (false) for an unowned or unknown id, or one of another slot.</summary>
    internal static bool Wear(string slot, string itemId)
    {
        if (itemId == FreeBaubles)
        {
            if (slot != WornLooks.Bubble) return false;
            if (Worn(slot) == FreeBaubles) return true;
            try { Store.Equip(slot, null); } catch { }   // a bought skin comes off, so the free one shows
            SetBaubles(true);
            WornLooks.Raise(slot);
            return true;
        }
        var e = Catalogue.FirstOrDefault(x => x.Id == itemId) ?? ShopPreviewRules.Gifts.FirstOrDefault(x => x.Id == itemId);
        if (e == null || e.Slot != slot || e.Special || !Owned(itemId)) return false;
        if (Worn(slot) == itemId) return true;
        bool hadBaubles = slot == WornLooks.Bubble && BaublesPicked;
        if (hadBaubles) SetBaubles(false);
        bool ok;
        try { ok = Store.Equip(slot, e.Price == 0 && !e.Gift ? null : itemId); } catch { ok = false; }
        if (hadBaubles) WornLooks.Raise(slot);
        return ok;
    }

    internal static bool TwoToneOwned => Owned(FogLooks.Twotone);

    /// <summary>Two-tone's switch. Setting it is refused while Two-tone is not owned.</summary>
    internal static bool TwoToneOn
    {
        get { try { return TwoToneOwned && Store.Worn(WornLooks.Mix) != null; } catch { return false; } }
        set { if (TwoToneOwned && value != TwoToneOn) { try { Store.Equip(WornLooks.Mix, value ? FogLooks.Twotone : null); } catch { } } }
    }

    /// <summary>Two-tone's second colour (a <c>FogLooks.Palette</c> row). Setting it is refused while Two-tone is not
    /// owned or for a non-palette id.</summary>
    internal static string SecondFogColour
    {
        get { string? id = null; try { id = Store.Worn(WornLooks.Fog2); } catch { } return FogLooks.IsPalette(id) ? id! : FogLooks.DefaultSecond; }
        set { if (TwoToneOwned && FogLooks.IsPalette(value) && value != SecondFogColour) { try { Store.Equip(WornLooks.Fog2, value); } catch { } } }
    }

    /// <summary>The price of a row (0 when unknown).</summary>
    internal static int PriceOf(string itemId) => Catalogue.FirstOrDefault(e => e.Id == itemId)?.Price ?? 0;
}
