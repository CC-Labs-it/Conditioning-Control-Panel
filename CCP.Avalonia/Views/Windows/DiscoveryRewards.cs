using System;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Prizes;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

// Live purchases use the server balance. Only the isolated, offline preview can settle these
// locally, and a replay can earn an older checkmark's missing receipt exactly once.
internal static class DiscoveryRewards
{
    internal static int Pending(int slot) => Available(CoreSettings.Current,slot,SandboxNet.Active);

    internal static int Available(AppSettings profile, int slot, bool sandbox)
    {
        if (!sandbox || slot is <0 or >=30 || (profile.SandboxDiscoveryClaims & (1 << slot)) != 0)
            return 0;
        return Math.Min(30 + 20 * (slot / 6), SparklePoints.Cap - profile.SkillPoints);
    }

    internal static int Earn(int slot)
    {
        if (!SandboxNet.Active || RenderProof.Rendering) return 0;
        var profile = CoreSettings.Current;
        int before = profile.SkillPoints;
        int amount = Credit(profile,slot,SandboxNet.Active);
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
