using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Services.PrizeCounter;

namespace ConditioningControlPanel.Services.Prizes;

/// <summary>One look on a Studio "Look" row: the shop's row id, its price, and whether this account owns and wears it.</summary>
public sealed record LookChoice(string Id, string Slot, int Price, bool Owned, bool Worn, bool Gift = false)
{
    /// <summary>The shop's own name key (<c>shop_item_fx_bubble_heart_name</c>).</summary>
    public string NameKey => "shop_item_" + Id.Replace('.', '_').Replace('-', '_') + "_name";
    /// <summary>The shop's one-line explanation (<c>shop_sheet_tip_fx_bubble_heart</c>).</summary>
    public string TipKey => "shop_sheet_tip_" + Id.Replace('.', '_').Replace('-', '_');
}

/// <summary>Who answers "owned, worn, wear it" for the wardrobe. One per build mode (see <see cref="LookWardrobe"/>).</summary>
internal interface ILookStore
{
    bool Owns(string itemId);
    /// <summary>The row worn in a slot, or null for its free default. <c>mix</c>: the Two-tone id while on.</summary>
    string? Worn(string slot);
    /// <summary>Wear (or with null take off) in a slot; false = refused. Raises <see cref="WornLooks.Changed"/> on a change.</summary>
    bool Equip(string slot, string? itemId);
}

/// <summary>
/// Free only: only the free row of each slot is owned and worn, everything else is locked, and nothing is ever sent
/// anywhere. The real account equip is <see cref="AccountLookStore"/>, which answers this way by itself while nobody
/// is signed in or the server has no looks yet; this class stays for tests.
/// </summary>
internal sealed class FreeOnlyLookStore : ILookStore
{
    public bool Owns(string itemId) => LookWardrobe.Catalogue.Any(e => e.Id == itemId && e.Price == 0);
    public string? Worn(string slot) => null;
    public bool Equip(string slot, string? itemId) => itemId == null || itemId == WornLooks.DefaultOf(slot);
}

#if DEBUG
/// <summary>The DEBUG shop preview: the SAME state file and rules the shop page uses, so a look worn here shows as
/// worn in the shop on its next open, and the other way round.</summary>
internal sealed class PreviewLookStore : ILookStore
{
    private readonly ShopPreviewBackend _backend;
    public PreviewLookStore(ShopPreviewBackend backend) { _backend = backend; }
    public bool Owns(string itemId) => _backend.Owns(itemId);
    public string? Worn(string slot) => _backend.Worn(slot);
    public bool Equip(string slot, string? itemId)
        => _backend.Handle(ShopPreviewBackend.OpEquip, new Newtonsoft.Json.Linq.JObject { ["slot"] = slot, ["itemId"] = itemId }, null)["ok"]?.ToObject<bool>() == true;
}
#endif

/// <summary>
/// THE LOOK WARDROBE: the one seam the Studio "Look" rows talk to (and nothing else does). What this account owns
/// and wears per slot, wear one, Two-tone's switch and second colour, and a <see cref="Changed"/> event on the UI
/// thread. What the EFFECTS read stays <see cref="WornLooks"/>; a wear here lands there at once (new bubbles, the
/// next card, the next word, the fog's next frame).
/// <para>A look is not a session value: sessions and presets never write it.</para>
/// </summary>
public static class LookWardrobe
{
    /// <summary>The desktop's catalogue of looks, in shelf order (prices as the shop's). "Not out yet" rows are left out.</summary>
    internal static IEnumerable<PreviewEffect> Catalogue => ShopPreviewRules.Effects.Where(e => !e.Todo);

    /// <summary>
    /// Baubles (owner 2026-12-01): a free bubble skin for everyone, offered on the Bubbles page beside Soap. It is no
    /// shop row and never reaches the server: the pick lives in <see cref="Models.AppSettings.BubbleBaubles"/> on this PC
    /// and shows only while the account's worn bubble is the free Soap, so wearing any other skin takes it off.
    /// </summary>
    public const string FreeBaubles = "fx.bubble.baubles";

    internal static Func<bool>? BaublesSource { get; set; }
    internal static Action<bool>? BaublesSink { get; set; }

    private static bool BaublesPicked
    {
        get
        {
            try { return BaublesSource != null ? BaublesSource() : App.Settings?.Current?.BubbleBaubles == true; }
            catch { return false; }
        }
    }

    private static void SetBaubles(bool on)
    {
        try
        {
            if (BaublesSink != null) { BaublesSink(on); return; }
            var s = App.Settings?.Current;
            if (s == null || s.BubbleBaubles == on) return;
            s.BubbleBaubles = on;
            App.Settings?.Save();
        }
        catch { }
    }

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
        // The real account equip: owned = the grants, worn = /v2/equip family looks, cached on this PC.
        return AccountLookStore.Shared;
    }

    /// <summary>The looks of a slot for a Studio row: the free row first, owned and worn marked. Fog has none (Two-tone is its own block).</summary>
    public static IReadOnlyList<LookChoice> Choices(string slot)
    {
        var worn = Worn(slot);
        var list = Catalogue.Where(e => e.Slot == slot && !e.Special)
            .Select(e => new LookChoice(e.Id, slot, e.Price, Owned(e.Id), e.Id == worn))
            .ToList();
        if (slot == WornLooks.Bubble)
            list.Insert(Math.Min(1, list.Count), new LookChoice(FreeBaubles, slot, 0, true, worn == FreeBaubles));
        // a gift look is never listed locked: only an account that owns it sees it, after the sold ones
        list.AddRange(ShopPreviewRules.Gifts.Where(e => e.Slot == slot && Owned(e.Id))
            .Select(e => new LookChoice(e.Id, slot, 0, true, e.Id == worn, Gift: true)));
        return list;
    }

    /// <summary>The free row of a slot is always owned.</summary>
    public static bool Owned(string itemId)
    {
        if (itemId == FreeBaubles) return true;
        if (Catalogue.Any(e => e.Id == itemId && e.Price == 0)) return true;
        try { return Store.Owns(itemId); } catch { return false; }
    }

    /// <summary>The row worn in a slot; its free row when nothing (or something no longer owned) is worn.</summary>
    public static string Worn(string slot)
    {
        string? id = null;
        try { id = Store.Worn(slot); } catch { }
        var worn = id != null && Owned(id) ? id : WornLooks.DefaultOf(slot) ?? "";
        return slot == WornLooks.Bubble && worn == WornLooks.DefaultOf(slot) && BaublesPicked ? FreeBaubles : worn;
    }

    /// <summary>Wear a look. Refused (false) for an unowned or unknown id, or one of another slot.</summary>
    public static bool Wear(string slot, string itemId)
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

    public static bool TwoToneOwned => Owned(SuperCore.FogLooks.Twotone);

    /// <summary>Two-tone's switch. Setting it is refused while Two-tone is not owned.</summary>
    public static bool TwoToneOn
    {
        get { try { return TwoToneOwned && Store.Worn(WornLooks.Mix) != null; } catch { return false; } }
        set { if (TwoToneOwned && value != TwoToneOn) { try { Store.Equip(WornLooks.Mix, value ? SuperCore.FogLooks.Twotone : null); } catch { } } }
    }

    /// <summary>Two-tone's second colour (a <c>FogLooks.Palette</c> row). Setting it is refused while Two-tone is not owned or for a non-palette id.</summary>
    public static string SecondFogColour
    {
        get { string? id = null; try { id = Store.Worn(WornLooks.Fog2); } catch { } return SuperCore.FogLooks.IsPalette(id) ? id! : SuperCore.FogLooks.DefaultSecond; }
        set { if (TwoToneOwned && SuperCore.FogLooks.IsPalette(value) && value != SecondFogColour) { try { Store.Equip(WornLooks.Fog2, value); } catch { } } }
    }

    /// <summary>The price of a row (0 when unknown).</summary>
    public static int PriceOf(string itemId) => Catalogue.FirstOrDefault(e => e.Id == itemId)?.Price ?? 0;

    private static event Action<string>? _changed;
    private static bool _hooked;

    /// <summary>A slot was put on or taken off (here, in the shop, anywhere). Always raised on the UI thread.</summary>
    public static event Action<string> Changed
    {
        add { Hook(); _changed += value; }
        remove { _changed -= value; }
    }

    private static void Hook()
    {
        if (_hooked) return;
        _hooked = true;
        WornLooks.Changed += slot =>
        {
            var d = System.Windows.Application.Current?.Dispatcher;
            if (d == null || d.CheckAccess()) _changed?.Invoke(slot);
            else d.BeginInvoke(new Action(() => _changed?.Invoke(slot)));
        };
    }
}
