using System;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Remote;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Review finding HB1 (row B41): a preset saved (or "Remember" pressed) during a Lockdown, or while a
/// remote controller holds Strict Lock, records the member's own panic key and Strict Lock, never the borrowed ones.
/// Both save doors (Presets page, Remember) go through <see cref="Preset.FromSettings"/>.</summary>
[Collection(SessionStatics.Name)]
public sealed class PresetOwnSafetyValuesTests
{
    private static T WithSettings<T>(Func<AppSettings, LockdownService, T> body)
    {
        var (oldProvider, oldLockdown) = (CoreSettings.ServiceProvider, LockdownService.Current);
        // Row C29: a settings file of this test's own, never the shared sandbox file (it left Strict Lock on there).
        using var kit = new RecoveryRuleKit("ccp-preset-own-");
        var service = kit.Service;
        CoreSettings.ServiceProvider = () => service;
        var ld = LockdownService.Current = new LockdownService();
        try { return body(service.Current, ld); }
        finally
        {
            ld.Dispose();
            RemoteWearer.Drop();
            (CoreSettings.ServiceProvider, LockdownService.Current) = (oldProvider, oldLockdown);
        }
    }

    [Fact]
    public void DuringALockdownThePresetRecordsTheMembersOwnValues()
    {
        var preset = WithSettings((s, ld) =>
        {
            (s.StrictLockEnabled, s.PanicKeyEnabled, s.LockdownForceStrictLock, s.LockdownDisablePanicKey) = (false, true, true, true);
            ld.Activate(TimeSpan.FromMinutes(30));
            Assert.True(s.StrictLockEnabled);
            Assert.False(s.PanicKeyEnabled);
            return Preset.FromSettings(s, "Saved mid-Lockdown");
        });
        Assert.True(preset.PanicKeyEnabled);
        Assert.False(preset.StrictLockEnabled);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void WithNoLockdownAndNoControllerThePresetRecordsTheSettingsAsTheyStand(bool strict, bool panic)
    {
        var preset = WithSettings((s, _) =>
        {
            (s.StrictLockEnabled, s.PanicKeyEnabled) = (strict, panic);
            return Preset.FromSettings(s, "Plain");
        });
        Assert.Equal(strict, preset.StrictLockEnabled);
        Assert.Equal(panic, preset.PanicKeyEnabled);
    }

    [Fact]
    public void WhileAControllerHoldsStrictLockThePresetRecordsTheWearersOwn()
    {
        var preset = WithSettings((s, _) =>
        {
            (s.StrictLockEnabled, s.PanicKeyEnabled) = (false, true);
            RemoteWearer.Take();
            RemoteWearer.NoteWrite(RemoteHeld.StrictLock, 1);
            s.StrictLockEnabled = true;   // the controller's write lands
            return Preset.FromSettings(s, "Saved under a controller");
        });
        Assert.False(preset.StrictLockEnabled);
        Assert.True(preset.PanicKeyEnabled);
    }
}
