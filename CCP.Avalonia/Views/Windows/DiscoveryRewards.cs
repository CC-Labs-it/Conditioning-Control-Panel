using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Prizes;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

// A real account is paid by the server, once per step, and the wallet only ever takes the balance it answers
// (handoff-1223/752/DISCOVERY-SPARKLES-CONTRACT.md). Only the isolated, offline preview settles these locally.
// Signed out, finished steps are kept and paid to the first account that signs in. UI thread.
internal static class DiscoveryRewards
{
    /// <summary>The isolated preview without a network. Tests run in one and ask for the real path by name.</summary>
    internal static bool Offline => !LiveForTests && SandboxNet.Active;
    internal static bool LiveForTests { get; set; }
    internal static DiscoveryClaimApi Api { get; set; } = new();
    private static readonly SemaphoreSlim OneClaim = new(1,1);

    internal static int Amount(int slot) => 30 + 20 * (slot / 6);
    internal static bool SignedOut => !Offline && string.IsNullOrEmpty(CoreAccount.UnifiedUserId);

    /// <summary>What finishing this step pays now. 0 where nothing can be paid, so no number is shown.</summary>
    internal static int Pending(DiscoveryBook book, int slot)
    {
        if (Offline) return Available(CoreSettings.Current,slot,true);
        if (slot is <0 or >=30 || RenderProof.Rendering || book.IsClaimed(slot) || book.IsOwed(slot)) return 0;
        if (SignedOut) return Amount(slot);
        return book.Paying ? Math.Clamp(SparklePoints.Cap - CoreSettings.Current.SkillPoints,0,Amount(slot)) : 0;
    }

    /// <summary>The number beside the star: the wallet, or what waits for the sign-in.</summary>
    internal static int Balance(DiscoveryBook book) => SignedOut ? book.Owed.Sum(Amount) : CoreSettings.Current.SkillPoints;

    /// <summary>Pays a step that was just done. Answers what arrived; 0 when it has to wait.</summary>
    internal static async Task<int> EarnAsync(DiscoveryBook book, string account, int slot)
    {
        if (Offline) return Earn(slot);
        if (RenderProof.Rendering || slot is <0 or >=30) return 0;
        int promised = Pending(book,slot);
        book.Owe(slot);
        if (SignedOut) return promised;
        return book.IsOwed(slot) ? await SettleAsync(book,account,slot) : 0;
    }

    /// <summary>Sends what is owed and takes over what the server has paid. With nothing owed it only reads.</summary>
    internal static async Task<int> SettleAsync(DiscoveryBook book, string account, int slot = -1)
    {
        if (Offline || RenderProof.Rendering || account.Length == 0) return 0;
        await OneClaim.WaitAsync();
        try
        {
            var api = Api;
            if (api.Account != account) return 0;
            var owed = book.Owed;
            var reply = await Task.Run(() => api.ClaimAsync(account,owed));
            // Somebody else may be signed in by the time the answer lands.
            if (api.Account != account) return 0;
            if (!reply.Ok)
            {
                if (reply.Reason == "disabled") book.StopPaying();
                Serilog.Log.Debug("Discovery claim refused: {Reason}",reply.Reason);
                return 0;
            }
            var profile = CoreSettings.Current;
            int before = profile.SkillPoints;
            // Only ever upward: a sync may have brought the same payment already.
            if (V2WalletAdoption.Decide(true,false,reply.Sparkles!.Value,before,out int next))
            {
                SparklesLedger.Write(profile,next,slot >= 0 ? SparkleSource.Discovery : SparkleSource.Synced);
                CoreSettings.Save();
                SparklePointRewards.PublishCredit(before,next,SparklePointSource.Discovery);
            }
            book.Settle(reply.Claimed);
            return reply.Credits.TryGetValue(slot,out int arrived) ? arrived : 0;
        }
        catch (Exception ex) { Serilog.Log.Warning(ex,"Could not settle the discovery Sparkles"); return 0; }
        finally { OneClaim.Release(); }
    }

    internal static int Available(AppSettings profile, int slot, bool sandbox)
    {
        if (!sandbox || slot is <0 or >=30 || (profile.SandboxDiscoveryClaims & (1 << slot)) != 0)
            return 0;
        return Math.Min(Amount(slot), SparklePoints.Cap - profile.SkillPoints);
    }

    internal static int Earn(int slot)
    {
        if (!Offline || RenderProof.Rendering) return 0;
        var profile = CoreSettings.Current;
        int before = profile.SkillPoints;
        int amount = Credit(profile,slot,Offline);
        if (amount > 0)
        {
            CoreSettings.Save(suppressCloudBackup:true);
            SparklePointRewards.PublishCredit(before,before+amount,SparklePointSource.Discovery);
        }
        return amount;
    }

    internal static int Credit(AppSettings profile, int slot, bool sandbox)
    {
        lock (profile)
        {
            int amount = Available(profile,slot,sandbox);
            if (amount == 0) return 0;
            profile.SandboxDiscoveryClaims |= 1 << slot;
            SparklesLedger.Write(profile,profile.SkillPoints+amount,SparkleSource.Discovery);
            return amount;
        }
    }
}
