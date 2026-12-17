using System;
using System.IO;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Review finding HB3 (row B43): the launch heal saves the healed values at once. Row B144 (replacing the
/// timer of row C11): the journal goes only with a save issued after the heal that reached disk; while no save
/// reaches disk it stays for the next launch, which heals again. Every test ends on a RELOAD from disk.</summary>
[Collection(SessionStatics.Name)]
public sealed class SessionJournalHealOrderTests
{
    [Fact]
    public void ALockedJournalSurvivesUntilTheNextLaunch()
    {
        using var kit = new RecoveryRuleKit("ccp-journal-locked-");
        var path = kit.PathOf(SessionSettingsJournal.FileName);
        SessionSettingsJournal.Write(kit.Dir, SessionSettingsJournal.Build(new AppSettings { FlashFrequency = 20 }, null, null, null, null));
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.False(SessionSettingsJournal.HealOnLaunch(kit.Dir, kit.Service));
        Assert.True(File.Exists(path));
        Assert.True(SessionSettingsJournal.HealOnLaunch(kit.Dir, kit.Service));
        Assert.Equal(20, kit.Service.Current.FlashFrequency);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheJournalGoesOnlyWithASaveThatReachedDisk(bool saveFails)
    {
        using var kit = new RecoveryRuleKit("ccp-journal-order-");
        var path = kit.PathOf(SessionSettingsJournal.FileName);
        kit.Service.Current.FlashFrequency = 77;   // the session's value, on disk
        Assert.True(kit.Service.TrySaveImmediate());
        SessionSettingsJournal.Write(kit.Dir, SessionSettingsJournal.Build(new AppSettings { FlashFrequency = 20 }, null, null, null, null));

        kit.FailSaves = saveFails;
        Assert.True(SessionSettingsJournal.HealOnLaunch(kit.Dir, kit.Service));
        Assert.Equal(20, kit.Service.Current.FlashFrequency);   // live in memory at once, either way
        Assert.Equal(saveFails, File.Exists(path));
        Assert.Equal(saveFails ? 77 : 20, kit.Reload().FlashFrequency);

        // A crash here: the next launch heals the kept journal again and, with a working disk, lets it go.
        kit.FailSaves = false;
        kit.Relaunch();
        if (saveFails) Assert.True(SessionSettingsJournal.HealOnLaunch(kit.Dir, kit.Service));
        Assert.False(File.Exists(path));
        Assert.Equal(20, kit.Reload().FlashFrequency);
    }

    // Row B144: a failed heal save keeps the journal; the first later save that reaches disk removes it.
    [Fact]
    public void ALaterSaveThatReachesDiskRemovesTheKeptJournal()
    {
        using var kit = new RecoveryRuleKit("ccp-journal-order-");
        var path = kit.PathOf(SessionSettingsJournal.RampFileName);
        kit.Service.Current.SpiralOpacity = 90;
        Assert.True(kit.Service.TrySaveImmediate());
        SessionSettingsJournal.WriteRamp(kit.Dir, "{\"at\":1,\"fields\":{\"SpiralOpacity\":30}}");

        kit.FailSaves = true;
        Assert.True(SessionSettingsJournal.HealOnLaunch(kit.Dir, kit.Service));
        Assert.True(File.Exists(path));
        Assert.Equal(90, kit.Reload().SpiralOpacity);

        kit.FailSaves = false;
        Assert.True(kit.Service.TrySaveImmediate());   // any ordinary save later in the run
        Assert.False(File.Exists(path));
        Assert.Equal(30, kit.Reload().SpiralOpacity);
    }

    [Fact]
    public void NothingToHealDeletesTheJournalWithoutASave()
    {
        using var kit = new RecoveryRuleKit("ccp-journal-order-");
        var path = kit.PathOf(SessionSettingsJournal.FileName);
        SessionSettingsJournal.Write(kit.Dir, "{\"at\":1}");   // a journal with no fields
        Assert.False(SessionSettingsJournal.HealOnLaunch(kit.Dir, kit.Service));
        Assert.Equal(0, kit.Service.LastWrittenSaveSequence);
        Assert.False(File.Exists(path));
        Assert.False(File.Exists(kit.SettingsPath));
    }

    // Point 8 of the third read: an unreadable journal is still deleted at once, as before.
    [Fact]
    public void AnUnreadableJournalIsStillDeletedAtOnce()
    {
        using var kit = new RecoveryRuleKit("ccp-journal-order-");
        var path = kit.PathOf(SessionSettingsJournal.FileName);
        File.WriteAllText(path, "{not json");
        Assert.False(SessionSettingsJournal.HealOnLaunch(kit.Dir, kit.Service));
        Assert.False(File.Exists(path));
    }
}
