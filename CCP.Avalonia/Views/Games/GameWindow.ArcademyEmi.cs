// EMI's outfit and her closing moment, the Arcademy's two doors onto the desk widget.
// WPF ArcademyHostService.cs:592-602 (meta-command), :950-1027 (EquippedEmiOutfit, PushEmiOutfitToDesk), :6029-6043 (DisposeAll).
using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Services.EmiDesk;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games;

internal sealed partial class GameWindow
{
    /// <summary>WPF EmiOutfitKey (:954): the meta key the Locker arms her outfit in.</summary>
    internal const string ArcademyEmiOutfitKey = "lockerOutfit";

    /// <summary>WPF EmiOutfitSku (:957): each garment's prize, the same gate locker.js applies.</summary>
    private static readonly IReadOnlyDictionary<string, string> ArcademyEmiOutfitSku = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["varsity"] = "emi_varsity", ["labcoat"] = "emi_labcoat", ["cheer"] = "emi_cheer", ["swim"] = "emi_swim",
    };

    private static readonly EmiOutfitLocker ArcademyOutfitLocker = new();
    private DateTime _arcademyEmiOpenedUtc;

    /// <summary>Tests only: where the desk is told to re-dress (WPF App.EmiDesk.Window.RefreshOutfit).</summary>
    internal static Action ArcademyRefreshDeskOutfit = () => Windows.EmiDesk.EmiDeskService.Instance.Window?.RefreshOutfit();

    /// <summary>
    /// WPF EquippedEmiOutfit (:987): the live store of an open Arcademy first (a pick made seconds ago lives only
    /// there), the saved blob otherwise; a garment the wallet does not hold is the standard art. Never throws.
    /// </summary>
    internal static string? ArcademyEquippedEmiOutfit()
    {
        try
        {
            ConditioningControlPanel.Services.Arcademy.ArcademyMetaStore? live;
            lock (Open) live = Open.FirstOrDefault(w => w.Spec.Id == "arcademy" && !w._closing)?._arcademyMeta;
            if (live == null) return ArcademyOutfitLocker.Read(System.IO.Path.Combine(CorePaths.UserData, "arcademy_meta.json"));
            var name = EmiChains.OutfitName((string?)live.Get(ArcademyEmiOutfitKey));
            if (name == null || !ArcademyEmiOutfitSku.TryGetValue(name, out var sku)) return null;
            return live.WalletOwns(sku) ? name : null;
        }
        catch (Exception ex)
        {
            Log.Debug("[Arcademy] equipped outfit: {E}", ex.Message);
            return null;
        }
    }

    /// <summary>
    /// WPF WalletOwnsSku (ArcademyHostService.cs:882): the live wallet of an open Arcademy first (a prize bought
    /// seconds ago sits there until the debounced save), the saved blob otherwise. Never throws; unreadable is "no".
    /// </summary>
    internal static bool ArcademyWalletOwnsSku(string sku)
    {
        if (string.IsNullOrWhiteSpace(sku)) return false;
        try
        {
            ConditioningControlPanel.Services.Arcademy.ArcademyMetaStore? live;
            lock (Open) live = Open.FirstOrDefault(w => w.Spec.Id == "arcademy" && !w._closing)?._arcademyMeta;
            return live != null
                ? live.WalletOwns(sku)
                : ConditioningControlPanel.Services.Arcademy.ArcademyMetaStore.WalletOwnsOnDisk(sku);
        }
        catch (Exception ex)
        {
            Log.Debug("[Arcademy] wallet owns {Sku}: {E}", sku, ex.Message);
            return false;
        }
    }

    /// <summary>Tests only: the open window's live store.</summary>
    internal ConditioningControlPanel.Services.Arcademy.ArcademyMetaStore? ArcademyMetaForTests => _arcademyMeta;

    /// <summary>WPF PushEmiOutfitToDesk (:1023): a no-op until she has been summoned.</summary>
    private static void ArcademyPushEmiOutfit()
    {
        try { ArcademyRefreshDeskOutfit(); }
        catch (Exception ex) { Log.Debug("[Arcademy] push outfit: {E}", ex.Message); }
    }

    /// <summary>WPF DisposeAll (:6029-6043): `arcademyClosed {minutes}` once per open, then she comes home in what
    /// the Locker put her in (the backstop for a session whose meta-command never arrived).</summary>
    private void ArcademyEmiClosed()
    {
        if (_arcademyEmiOpenedUtc == default) return;
        int minutes = Math.Max(0, (int)(DateTime.UtcNow - _arcademyEmiOpenedUtc).TotalMinutes);
        _arcademyEmiOpenedUtc = default;
        try { Windows.EmiDesk.EmiDeskService.Instance.Fire("arcademyClosed", new { minutes }); }
        catch (Exception ex) { Log.Debug("[Arcademy] emi closed: {E}", ex.Message); }
        ArcademyPushEmiOutfit();
    }
}
