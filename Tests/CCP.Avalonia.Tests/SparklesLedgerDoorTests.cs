using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.Prizes;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>THE ONE DOOR to the Sparkles balance on this head, as WPF: a stake settles through
/// SparklesLedger.Write(SparkleSource.Stake) (WPF StakeAppHooks.cs:43-55), so the flight director hears it,
/// and no head or Core file assigns SkillPoints outside the ledger.</summary>
public sealed class SparklesLedgerDoorTests
{
    [Fact]
    public void AWonAndALostStakeEachRaiseChangedOnceWithSourceStake() => AvaloniaTestDispatcher.Run(() =>
    {
        var s = CoreSettings.Current;
        var (oldOffline, oldId, oldSp, oldSecret) = (s.OfflineMode, s.UnifiedId, s.SkillPoints, CoreSecrets.RetrieveProvider);
        var changes = new List<SparkleChange>();
        EventHandler<SparkleChange> seen = (_, c) => changes.Add(c);
        SparklesLedger.Changed += seen;
        try
        {
            CoreSecrets.RetrieveProvider = n => n == CoreSecrets.AuthToken ? "tok" : null;
            (s.OfflineMode, s.UnifiedId, s.SkillPoints) = (false, "u-stake", 30);

            StakeHead.AdoptSp("u-stake", true, 40);   // won: the settled receipt raises the wallet
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { new SparkleChange(10, 30, 40, SparkleSource.Stake) }, changes);

            StakeHead.AdoptSp("u-stake", true, 25);   // lost: the settled receipt lowers it
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, changes.Count);
            Assert.Equal(new SparkleChange(-15, 40, 25, SparkleSource.Stake), changes[1]);
            Assert.Equal(25, s.SkillPoints);

            StakeHead.AdoptSp("u-stake", false, 10);  // a stale read never lowers, and raises nothing
            StakeHead.AdoptSp("someone-else", true, 999);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, changes.Count);
        }
        finally
        {
            SparklesLedger.Changed -= seen;
            (s.OfflineMode, s.UnifiedId, s.SkillPoints, CoreSecrets.RetrieveProvider) = (oldOffline, oldId, oldSp, oldSecret);
        }
    });

    // The only places allowed to assign AppSettings.SkillPoints: the ledger itself, the cloud-backup restore that
    // keeps the CURRENT balance (never a backup's), and the sync body that only reads it into the request.
    private static readonly string[] Allowed =
    {
        "CCP.Core/Services/Prizes/SparklesLedger.cs",
        "CCP.Core/Services/Settings/CloudSettingsBackup.cs",
        "CCP.Core/Services/Account/SyncPush.cs",
    };

    [Fact]
    public void NoFileOnThisHeadWritesSkillPointsOutsideTheLedger()
    {
        var root = RepoRoot();
        var write = new Regex(@"(?<![\w.])(?:\w+\??\.)*SkillPoints\s*(?:=(?!=)|\+=|-=|\+\+|--)|(?:\+\+|--)\s*(?:\w+\??\.)*SkillPoints\b");
        var offenders = new List<string>();
        foreach (var dir in new[] { "CCP.Core", "CCP.Avalonia" })
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, dir), "*.cs", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (rel.Contains("/bin/") || rel.Contains("/obj/") || Allowed.Contains(rel)) continue;
                var src = Regex.Replace(File.ReadAllText(file), @"//[^\n]*|/\*.*?\*/|@?""(?:[^""\\]|\\.)*""", " ", RegexOptions.Singleline);
                foreach (Match m in write.Matches(src))
                {
                    // Object initialisers of the sync wire enum (SyncBody.Field.SkillPoints = 1L << 6) are not the wallet.
                    if (rel.EndsWith("Services/Account/SyncBody.cs", StringComparison.Ordinal)) continue;
                    offenders.Add(rel + ": " + m.Value);
                }
            }
        Assert.Empty(offenders);
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
