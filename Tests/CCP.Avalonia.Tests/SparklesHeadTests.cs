using System;
using System.Collections.Generic;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Prizes;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public class SparklesHeadTests
{
    [Fact]
    public void SandboxNeedsLoopbackAndCreditsRecheckAccountAndOnlyRaise()
    {
        Assert.Null(SparklesHead.Create("sandbox", null));
        using var http = new System.Net.Http.HttpClient();
        Assert.NotNull(SparklesHead.Create("sandbox", "http://127.0.0.1:9", http));
        var s = CoreSettings.Current;
        var prevOffline = s.OfflineMode;
        var prevUid = s.UnifiedId;
        var prevSp = s.SkillPoints;
        var prevSecrets = CoreSecrets.RetrieveProvider;
        s.OfflineMode = false;
        s.UnifiedId = "u_me";
        CoreSecrets.RetrieveProvider = key => key == CoreSecrets.AuthToken ? "test-token" : null;
        s.SkillPoints = 5000;
        SparklePointAward? award = null;
        void OnAward(object? sender, SparklePointAward a) => award = a;
        SparklePointRewards.Awarded += OnAward;
        try
        {
            SparklesHead.AdoptSp("u_other", 6000);
            SparklesHead.AdoptSp("u_me", 4310);
            Assert.Equal(5000, s.SkillPoints);
            Assert.Null(award);
            SparklesHead.AdoptSp("u_me", 5100);
            Assert.Equal(5100, s.SkillPoints);
            Assert.Equal(new SparklePointAward(100, 5100, SparklePointSource.Place), award);
        }
        finally
        {
            SparklePointRewards.Awarded -= OnAward;
            CoreSecrets.RetrieveProvider = prevSecrets;
            s.OfflineMode = prevOffline;
            s.UnifiedId = prevUid;
            s.SkillPoints = prevSp;
        }
    }

    [Fact]
    public void AdoptSpWritesThroughSparklesLedgerAsPlace()
    {
        var s = CoreSettings.Current;
        var prevOffline = s.OfflineMode;
        var prevUid = s.UnifiedId;
        var prevSp = s.SkillPoints;
        var prevSecrets = CoreSecrets.RetrieveProvider;
        var changes = new List<(object? Sender, SparkleChange Change)>();
        void OnChanged(object? sender, SparkleChange change) => changes.Add((sender, change));

        s.OfflineMode = false;
        s.UnifiedId = "u_me";
        s.SkillPoints = 5000;
        CoreSecrets.RetrieveProvider = key => key == CoreSecrets.AuthToken ? "test-token" : null;
        SparklesLedger.Changed += OnChanged;
        try
        {
            SparklesHead.AdoptSp("u_other", 6000);
            SparklesHead.AdoptSp("u_me", 4310);
            SparklesHead.AdoptSp("u_me", 5000);
            Assert.Empty(changes);

            SparklesHead.AdoptSp("u_me", 5100);
            Assert.Equal(5100, s.SkillPoints);
            var entry = Assert.Single(changes);
            Assert.Same(s, entry.Sender);
            Assert.Equal(new SparkleChange(100, 5000, 5100, SparkleSource.Place), entry.Change);
        }
        finally
        {
            SparklesLedger.Changed -= OnChanged;
            CoreSecrets.RetrieveProvider = prevSecrets;
            s.OfflineMode = prevOffline;
            s.UnifiedId = prevUid;
            s.SkillPoints = prevSp;
        }
    }
}
