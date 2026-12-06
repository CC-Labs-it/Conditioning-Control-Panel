using System;
using System.Collections.Generic;
using ConditioningControlPanel.BubbleCore;
using ConditioningControlPanel.Looks;
using ConditioningControlPanel.Services.PrizeCounter;
using ConditioningControlPanel.SuperCore;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Services.Prizes.AccountLooks;

internal sealed record LookSet(string? Bubble, string? Card, string? Behind, string? Word, bool Mix, string? Fog2)
{
    internal static readonly LookSet Default = new(null, null, null, null, false, null);

    private static readonly string[] Slots =
        { WornLooks.Bubble, WornLooks.Card, WornLooks.Behind, WornLooks.Word, WornLooks.Mix, WornLooks.Fog2 };

    // Null leaves the free row to WornLooks.
    internal string? Get(string slot) => slot switch
    {
        WornLooks.Bubble => Bubble,
        WornLooks.Card => Card,
        WornLooks.Behind => Behind,
        WornLooks.Word => Word,
        WornLooks.Mix => Mix ? FogLooks.Twotone : null,
        WornLooks.Fog2 => Mix ? Fog2 ?? FogLooks.DefaultSecond : null,
        _ => null,
    };

    internal static IEnumerable<string> Diff(LookSet before, LookSet after)
    {
        foreach (var slot in Slots)
            if (before.Get(slot) != after.Get(slot)) yield return slot;
    }
}

internal static class LookEquipRules
{
    internal static LookSet? Read(JToken? equip)
    {
        if (equip is not JObject slots) return null;

        string? ReadRow(string slot) =>
            slots[slot] is JValue { Type: JTokenType.String } row ? (string?)row : null;

        var bubble = ReadRow(WornLooks.Bubble);
        var card = ReadRow(WornLooks.Card);
        var behind = ReadRow(WornLooks.Behind);
        var word = ReadRow(WornLooks.Word);
        var mix = slots[WornLooks.Mix] is JValue { Type: JTokenType.Boolean } flag && (bool)flag;
        var fog2 = ReadRow(WornLooks.Fog2);

        return new LookSet(
            BubbleSkinIds.IsDrawn(WornLooks.SkinOf(bubble)) ? bubble : null,
            DeckLooks.BackOf(card) != DeckBack.Plain ? card : null,
            DeckWhisper.On(behind) ? behind : null,
            WordStyles.Of(word) != WordStyle.Classic ? word : null,
            mix,
            mix && FogLooks.IsPalette(fog2) ? fog2 : null);
    }
}

/// <summary>In-memory worn looks settled from authenticated Prize Counter replies.</summary>
internal sealed class AccountLookStore(Func<string?> currentAccount, Func<string, bool>? granted = null) : IShopLookSink
{
    private static readonly string[] AllSlots =
        { WornLooks.Bubble, WornLooks.Card, WornLooks.Behind, WornLooks.Word, WornLooks.Fog, WornLooks.Mix, WornLooks.Fog2 };

    private readonly object _gate = new();
    private readonly Func<string, bool> _granted = granted ?? PrizeGrants.IsGranted;
    private string? _settledFor;
    private LookSet _worn = LookSet.Default;

    internal void Wire()
    {
        // The DEBUG shop preview answers WornLooks from its own file and wins over the account (#5986, WPF
        // App.xaml.cs wires the preview last); off, the account's worn looks feed every effect.
#if DEBUG
        if (!ShopPreviewBackend.Enabled)
#endif
            WornLooks.Source = ReadWorn;
        PrizeCounterRelay.LooksProvider = () => this;
        PrizeGrants.GrantsChanged += OnGrantsChanged;
    }

    internal void Unwire() => PrizeGrants.GrantsChanged -= OnGrantsChanged;

    // WPF AccountLookStore.OnGrantsChanged: repaint what reads the looks.
    private void OnGrantsChanged()
    {
        lock (_gate)
            if (_settledFor == null) return;
        foreach (var slot in AllSlots) WornLooks.Raise(slot);
    }

    private string? ReadWorn(string slot)
    {
        string? id;
        lock (_gate)
            id = _settledFor != null && _settledFor == currentAccount() ? _worn.Get(slot) : null;
        // WPF LookWardrobe.Worn/TwoToneOn: a look no longer owned reads as the free row.
        var owner = slot == WornLooks.Fog2 ? FogLooks.Twotone : id;
        return id == null || id == WornLooks.DefaultOf(slot) || Owns(owner!) ? id : null;
    }

    private bool Owns(string id)
    {
        try { return _granted("cos." + id); } catch { return false; }
    }

    void IShopLookSink.FromCounter(string account, JObject body, string? wroteSlot)
    {
        if (LookEquipRules.Read(body["equip"]) is not { } next) return;

        LookSet before;
        lock (_gate)
        {
            if (currentAccount() != account) return;
            // What was on screen: the last settled set, even another account's (A to B with free slots must still
            // repaint A's looks away; review P2 on #6312), or the free rows before the first reply.
            before = _settledFor != null ? _worn : LookSet.Default;
            _settledFor = account;
            _worn = next;
        }

        foreach (var slot in LookSet.Diff(before, next))
            WornLooks.Raise(slot);
    }

    // Only successful counter replies carry new worn looks.
    void IShopLookSink.CounterRefused(string op, string? reason) { }
}
