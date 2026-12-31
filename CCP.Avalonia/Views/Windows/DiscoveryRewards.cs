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

    /// <summary>Signed out, but the server pays whoever signs in.</summary>
    internal static bool PaysAtSignIn(DiscoveryBook book) => SignedOut && book.Paying && !CoreSettings.Current.OfflineMode;

    /// <summary>What finishing this step pays now. 0 where nothing can be paid, so no number is shown.</summary>
    internal static int Pending(DiscoveryBook book, int slot)
    {
        if (Offline) return Available(CoreSettings.Current,slot,true);
        if (slot is <0 or >=30 || RenderProof.Rendering || !book.Paying || book.IsClaimed(slot) || book.IsOwed(slot)) return 0;
        if (SignedOut) return PaysAtSignIn(book) ? Amount(slot) : 0;
        // Without a usable sign-in (offline mode, a token that ran out) the step waits, and nothing is promised.
        return Api.Account == CoreAccount.UnifiedUserId ? Math.Clamp(SparklePoints.Cap - CoreSettings.Current.SkillPoints,0,Amount(slot)) : 0;
    }

    /// <summary>This step has brought its Sparkles, or they wait for the sign-in.</summary>
    internal static bool Paid(DiscoveryBook book, int slot) => Offline
        ? (CoreSettings.Current.SandboxDiscoveryClaims & (1 << slot)) != 0
        : book.Paying && (book.IsClaimed(slot) || book.IsOwed(slot));

    /// <summary>The number a step wears on the map: what it brought or still brings, 0 where nothing is paid. While the
    /// server does not pay the tour no step wears one, also not a finished step that is kept for later.</summary>
    internal static int Worth(DiscoveryBook book, int slot) =>
        Paid(book,slot) ? Amount(slot) : Pending(book,slot);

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
        return book.IsOwed(slot) ? (await SettleAsync(book,account,slot)).Arrived : 0;
    }

    /// <summary>Sends what is owed and takes over what the server has paid. With nothing owed it only reads; signed out
    /// it only asks whether the server pays. Answered is false when it is worth asking again soon.</summary>
    internal static async Task<(int Arrived, bool Answered)> SettleAsync(DiscoveryBook book, string account, int slot = -1)
    {
        if (Offline || RenderProof.Rendering) return (0,true);
        await OneClaim.WaitAsync();
        try
        {
            var api = Api;
            if (account.Length == 0)
            {
                if (!SignedOut) return (0,false);
                if (await Task.Run(() => api.OpenAsync()) is not { } open) return (0,false);
                // Signed in meanwhile: this copy of the book is old, and saving it would bring back what was handed over.
                if (!SignedOut) return (0,false);
                book.SetPaying(open);
                return (0,true);
            }
            if (api.Account != account) return (0,false);
            // A call that was already on its way took this step along.
            if (book.IsClaimed(slot)) return (Amount(slot),true);
            var owed = book.Owed;
            var reply = await Task.Run(() => api.ClaimAsync(account,owed));
            // Somebody else may be signed in by the time the answer lands.
            if (api.Account != account) return (0,false);
            if (!reply.Ok)
            {
                if (reply.Reason == "disabled") book.SetPaying(false);
                Serilog.Log.Debug("Discovery claim refused: {Reason}",reply.Reason);
                return (0,reply.Reason is "disabled" or "bad_slots" or "signin");
            }
            var profile = CoreSettings.Current;
            int before = profile.SkillPoints, credited = reply.Credits.Values.Sum(), next = before;
            // Only ever upward: a sync may have brought the same payment already.
            if (V2WalletAdoption.Decide(true,false,reply.Sparkles!.Value,before,out int balance))
            {
                next = balance;
                // Only what the steps brought is news. The rest is a balance this PC did not know yet.
                int known = Math.Max(before,next-credited);
                if (known > before) SparklesLedger.Write(profile,known,SparkleSource.Synced);
                if (next > known) SparklesLedger.Write(profile,next,SparkleSource.Discovery);
                CoreSettings.Save();
                if (next > known) SparklePointRewards.PublishCredit(known,next,SparklePointSource.Discovery);
            }
            book.Settle(reply.Claimed);
            if (reply.Credits.TryGetValue(slot,out int arrived)) return (arrived,true);
            // Paid by the first try, whose answer was lost.
            return (book.IsClaimed(slot) ? Math.Min(Amount(slot),next-before) : 0,true);
        }
        catch (Exception ex) { Serilog.Log.Warning(ex,"Could not settle the discovery Sparkles"); return (0,false); }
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
