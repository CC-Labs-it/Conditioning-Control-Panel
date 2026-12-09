using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.PrizeCounter;
using ConditioningControlPanel.Services.Prizes;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>One look on a Studio "Look" row (WPF Services/Prizes/LookWardrobe.cs LookChoice).</summary>
internal sealed record LookChoice(string Id, string Slot, bool Worn, bool Gift = false)
{
    /// <summary>The shop's own name key (<c>shop_item_fx_bubble_heart_name</c>).</summary>
    public string NameKey => "shop_item_" + Id.Replace('.', '_').Replace('-', '_') + "_name";
    /// <summary>The shop's one-line explanation (<c>shop_sheet_tip_fx_bubble_heart</c>).</summary>
    public string TipKey => "shop_sheet_tip_" + Id.Replace('.', '_').Replace('-', '_');
}

/// <summary>
/// WPF Services/Prizes/LookWardrobe.cs: what a Studio "Look" row lists and wears. Baubles (owner 2026-12-01) is a free
/// bubble skin for everyone, offered on the Bubbles page beside Soap. It is no shop row and never reaches the server: the
/// pick lives in <see cref="AppSettings.BubbleBaubles"/> on this PC and shows only while the account's worn bubble is the
/// free Soap. What the effects read stays <see cref="WornLooks"/>; <see cref="Wire"/> puts the pick there.
/// <para>A slot lists the shop's rows in shelf order (WPF <c>Catalogue</c>), the free row first, then the rows this
/// account owns (grants <c>cos.&lt;id&gt;</c>), then any gift it owns (the Year One band). A wear goes to the server's
/// equip (<c>/v2/shop/equip</c>, the call the shop sheet's Wear makes), whose answer settles the account look store and
/// so <see cref="WornLooks"/>.</para>
/// shortcut: unowned rows are left out (WPF shows them locked with their price and a door to the shop on that item), and
/// a wear lands when the server answers rather than at once (WPF's AccountLookStore keeps an owed local wear); port both
/// with the shop on this head.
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

    /// <summary>Does the account own <paramref name="itemId"/>? The free row of a slot and Baubles always (tests swap it).</summary>
    internal static Func<string, bool> Owns = id => PrizeOwnership.IsGranted("cos." + id);

    /// <summary>WPF Owned: the free rows, Baubles, and what the account's grants hold.</summary>
    internal static bool Owned(string itemId)
    {
        if (itemId == FreeBaubles) return true;
        if (ShopPreviewRules.Effects.Any(e => e.Id == itemId && e.Price == 0)) return true;
        try { return Owns(itemId); } catch { return false; }
    }

    /// <summary>WPF Choices: a slot's free row first, Baubles beside Soap, the owned shelf rows in shelf order, then any
    /// owned gift. Fog has none (Two-tone is its own block).</summary>
    internal static IReadOnlyList<LookChoice> Choices(string slot)
    {
        if (WornLooks.DefaultOf(slot) is null || slot is WornLooks.Fog or WornLooks.Fog2 or WornLooks.Mix) return Array.Empty<LookChoice>();
        var worn = WornLooks.Get(slot);
        var list = ShopPreviewRules.Effects.Where(e => e.Slot == slot && !e.Todo && !e.Special && Owned(e.Id))
            .Select(e => new LookChoice(e.Id, slot, e.Id == worn)).ToList();
        if (slot == WornLooks.Bubble)
            list.Insert(Math.Min(1, list.Count), new LookChoice(FreeBaubles, slot, worn == FreeBaubles));
        list.AddRange(ShopPreviewRules.Gifts.Where(e => e.Slot == slot && Owned(e.Id))
            .Select(e => new LookChoice(e.Id, slot, e.Id == worn, Gift: true)));
        return list;
    }

    /// <summary>Sends one wear to the server (slot, row id or null for the free row); tests swap it.</summary>
    internal static Func<string, string?, Task<bool>> Equip = SendEquip;

    private static async Task<bool> SendEquip(string slot, string? itemId)
    {
        try
        {
            var identity = FriendsHead.Identity();
            var url = GameWindow.CounterServerBase();
            if (identity == null || CoreSettings.Current.OfflineMode || url == null) return false;
            var account = identity.Value.UnifiedId;
            var relay = new PrizeCounterRelay(GameWindow.CounterHttp(),
                () => FriendsHead.Identity() is { } id && id.UnifiedId == account ? id : null,
                () => CoreSettings.Current.OfflineMode,
                (acc, _, sp) => global::Avalonia.Threading.Dispatcher.UIThread.Post(() => V2PurchaseHead.AdoptSp(acc, false, sp)),
                PrizeOwnership.ApplySnapshot, url);
            var body = new JObject { ["slot"] = slot, ["itemId"] = itemId == null ? JValue.CreateNull() : itemId };
            var reply = await relay.RelayAsync(PrizeCounterRelay.OpEquip, body, null).ConfigureAwait(false);
            return reply["ok"] is JValue { Type: JTokenType.Boolean } ok && ok.Value<bool>();
        }
        catch (Exception ex) { Log.Debug("LookWardrobe equip {Slot} failed: {E}", slot, ex.Message); return false; }
    }

    /// <summary>WPF Wear: Baubles sets the pick (and takes a bought skin off), a free row takes the slot's look off, an
    /// owned row is worn. Refused (false) for an unowned or unknown id, or one of another slot.</summary>
    internal static bool Wear(string slot, string itemId)
    {
        if (itemId == FreeBaubles)
        {
            if (slot != WornLooks.Bubble) return false;
            if (WornLooks.Get(slot) is { } on && on != FreeBaubles && on != WornLooks.DefaultOf(slot)) _ = Equip(slot, null);
            return SetBaubles(true, slot);
        }
        var e = ShopPreviewRules.Look(itemId);
        if (e == null || e.Slot != slot || e.Special || e.Todo || !Owned(itemId)) return false;
        bool free = e.Price == 0 && !e.Gift;
        if (slot == WornLooks.Bubble && BaublesPicked && !SetBaubles(false, slot)) return false;
        var worn = WornLooks.Get(slot);
        if (worn == itemId || (free && worn == WornLooks.DefaultOf(slot))) return true;
        _ = Equip(slot, free ? null : itemId);
        return true;
    }

    private static bool SetBaubles(bool on, string slot)
    {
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

    /// <summary>WPF TwoToneOwned / TwoToneOn / SecondFogColour: Two-tone's switch and second colour, refused while
    /// Two-tone is not owned.</summary>
    internal static bool TwoToneOwned => Owned(ConditioningControlPanel.SuperCore.FogLooks.Twotone);

    internal static bool TwoToneOn
    {
        get => TwoToneOwned && WornLooks.Get(WornLooks.Mix) != null;
        set { if (TwoToneOwned && value != TwoToneOn) _ = Equip(WornLooks.Mix, value ? ConditioningControlPanel.SuperCore.FogLooks.Twotone : null); }
    }

    internal static string SecondFogColour
    {
        get
        {
            var id = WornLooks.Get(WornLooks.Fog2);
            return ConditioningControlPanel.SuperCore.FogLooks.IsPalette(id) ? id! : ConditioningControlPanel.SuperCore.FogLooks.DefaultSecond;
        }
        set
        {
            if (TwoToneOwned && ConditioningControlPanel.SuperCore.FogLooks.IsPalette(value) && value != SecondFogColour)
                _ = Equip(WornLooks.Fog2, value);
        }
    }

    /// <summary>The price of a row (0 when unknown).</summary>
    internal static int PriceOf(string itemId) => ShopPreviewRules.Effects.FirstOrDefault(e => e.Id == itemId)?.Price ?? 0;
}
