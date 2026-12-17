using System;
using System.IO;
using ConditioningControlPanel.Helpers;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Remote;
using Xunit;

namespace CCP.Core.Tests;

public sealed class EngineRampRulesTests
{
    private static readonly DateTime Monday = new(2026, 10, 19, 17, 0, 0);

    [Theory]
    [InlineData(10, true)]
    [InlineData(10.001, false)]
    [InlineData(-1, true)] // WPF uses wall time and only an upper bound.
    public void RelapseUsesWpfBoundaryAndPersists(double seconds, bool expected)
    {
        var dir = Directory.CreateTempSubdirectory("ccp-relapse-");
        try
        {
            var store = new AchievementStore(Path.Combine(dir.FullName, "achievements.json"));
            var engine = new AchievementEngine(store);
            engine.CheckRelapse(Monday);
            Assert.False(engine.Progress.IsUnlocked("relapse"));
            engine.TrackPanicPressed(Monday);
            Assert.True(engine.IsDirty);
            engine.CheckRelapse(Monday.AddSeconds(seconds));
            Assert.Equal(expected, engine.Progress.IsUnlocked("relapse"));
            Assert.Equal(expected, store.Load().IsUnlocked("relapse"));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void RampUsesCapturedBasesCapsAndRestoresAllSixValues()
    {
        var s = new AppSettings
        {
            FlashOpacity = 80, SpiralOpacity = 60, PinkFilterOpacity = 40,
            MasterVolume = 70, SubAudioVolume = 30, BrainDrainBlurStrength = 50,
            RampLinkFlashOpacity = true, RampLinkSpiralOpacity = true, RampLinkPinkFilterOpacity = true,
            RampLinkMasterAudio = true, RampLinkSubliminalAudio = true, RampLinkBrainDrain = true,
            SchedulerMultiplier = 3, RampDurationMinutes = 10, EndSessionOnRampComplete = true
        };
        var run = new IntensityRampRun(); run.Start(s, Monday);
        Assert.False(run.Tick(s, Monday.AddMinutes(5), false));
        Assert.Equal((100, 100, 50, 100, 60, 100), Values(s));
        Assert.True(run.Tick(s, Monday.AddMinutes(10), false));
        Assert.Equal(90, s.SubAudioVolume);
        run.Stop(s);
        Assert.Equal((80, 60, 40, 70, 30, 50), Values(s)); Assert.False(run.IsActive);
    }

    [Fact]
    public void PresetOwnsVisualRampsAndCompletionButAudioStillRamps()
    {
        var s = new AppSettings { RampLinkFlashOpacity = true, RampLinkMasterAudio = true,
            FlashOpacity = 40, MasterVolume = 30, SchedulerMultiplier = 2,
            RampDurationMinutes = 10, EndSessionOnRampComplete = true };
        var run = new IntensityRampRun(); run.Start(s, Monday);
        Assert.False(run.Tick(s, Monday.AddMinutes(10), true));
        Assert.Equal(40, s.FlashOpacity); Assert.Equal(60, s.MasterVolume);
        s.RampMode = RampMode.Range; s.RampStartPercent = 100; s.RampEndPercent = 0;
        Assert.True(run.Tick(s, Monday.AddMinutes(10), false));
        Assert.Equal(10, s.FlashOpacity); Assert.Equal(0, s.MasterVolume); // Flash setter has a 10% floor, also in WPF.
        run.Stop(s); Assert.Equal(30, s.MasterVolume);
    }

    private static (int, int, int, int, int, int) Values(AppSettings s) =>
        (s.FlashOpacity, s.SpiralOpacity, s.PinkFilterOpacity, s.MasterVolume, s.SubAudioVolume, s.BrainDrainBlurStrength);

    // Row B66: the ramp started while a remote controller held spiral and pink filter opacity. Once the controller has
    // gone (handed back while the ramp ran), the ramp's stop puts back the wearer's own values, not the controller's.
    [Theory]
    [InlineData(true)]    // the ramp moved both values, so the hand-back found them changed and left them
    [InlineData(false)]   // the ramp left them alone, the hand-back put the wearer's own back
    public void A_ramp_started_under_a_controller_restores_the_wearers_own_opacity(bool linked)
    {
        var s = new AppSettings { SpiralOpacity = 30, PinkFilterOpacity = 10, MasterVolume = 50,
            RampLinkSpiralOpacity = linked, RampLinkPinkFilterOpacity = linked, RampLinkMasterAudio = true,
            SchedulerMultiplier = 2, RampDurationMinutes = 10 };
        var h = RemoteHoldings.Take(f => RemoteHoldings.Read(s, f), 1);
        Write(h, s, RemoteHeld.SpiralOpacity, 90);
        Write(h, s, RemoteHeld.PinkOpacity, 45);
        var run = new IntensityRampRun();
        run.Start(s, Monday, h.OwnFor);
        Assert.Equal(30d, run.RestoreValues["SpiralOpacity"]);
        Assert.Equal(10d, run.RestoreValues["PinkFilterOpacity"]);
        Assert.Equal(50d, run.RestoreValues["MasterVolume"]);
        run.Tick(s, Monday.AddMinutes(5), false);
        // The controller leaves mid-ramp: the hand-back runs on what stands now.
        foreach (var f in new[] { RemoteHeld.SpiralOpacity, RemoteHeld.PinkOpacity })
            if (h.HandBack(f, RemoteHoldings.Read(s, f)) is { } back) RemoteHoldings.Write(s, f, back);
        run.Stop(s);
        Assert.Equal(30, s.SpiralOpacity);
        Assert.Equal(10, s.PinkFilterOpacity);
        Assert.Equal(50, s.MasterVolume);
    }

    // While the controller still holds them, the stop puts the controller's values back and the later hand-back
    // returns the wearer's own: the controller's session is not changed under it.
    [Fact]
    public void A_ramp_stopped_while_the_controller_holds_puts_the_controllers_value_back_for_the_hand_back()
    {
        var s = new AppSettings { SpiralOpacity = 30, RampLinkSpiralOpacity = true, SchedulerMultiplier = 2, RampDurationMinutes = 10 };
        var h = RemoteHoldings.Take(f => RemoteHoldings.Read(s, f), 1);
        Write(h, s, RemoteHeld.SpiralOpacity, 90);
        var run = new IntensityRampRun();
        run.Start(s, Monday, h.OwnFor);
        run.Tick(s, Monday.AddMinutes(5), false);
        run.Stop(s);
        Assert.Equal(90, s.SpiralOpacity);
        Assert.Equal(30, h.HandBack(RemoteHeld.SpiralOpacity, s.SpiralOpacity));
    }

    private static void Write(RemoteHoldings h, AppSettings s, RemoteHeld f, int v)
    {
        h.NoteWrite(f, RemoteHoldings.Read(s, f), v);
        RemoteHoldings.Write(s, f, v);
    }
}
