using ConditioningControlPanel;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Core.Tests;

// WPF MainWindow.StartEngine / StopEngine arming matrix for the Core-driven features, and the
// card rule: a toggle only saves while stopped and applies live while running.
[Collection(SessionStatics.Name)]
public sealed class CoreEngineTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]   // #668 audio-only: flags On, nothing visual starts
    public void Start_arms_by_saved_flags_and_Stop_disarms_without_touching_them(bool flags, bool audioOnly)
    {
        var s = CoreSettings.Current;
        s.AudioOnlySession = audioOnly;
        var on = flags && !audioOnly;
        s.FlashEnabled = s.SubliminalEnabled = s.LockCardEnabled = s.BouncingTextEnabled = flags;
        int btStart = 0, btStop = 0, hook = 0;
        CoreBouncingText.StartAction = () => btStart++;
        CoreBouncingText.StopAction = () => btStop++;
        CoreEngine.StoppedHook = () => hook++;
        var sessions = s.TotalSessions;
        try
        {
            CoreEngine.Start();
            Assert.True(CoreEngine.IsRunning);
            Assert.Equal(!audioOnly, CoreFlash.IsRunning);   // started unless audio-only; it gates on FlashEnabled itself
            Assert.Equal(on, CoreSubliminal.IsRunning);
            Assert.Equal(on, LockCardScheduler.Instance.IsRunning);
            Assert.Equal((on ? 1 : 0, on ? 0 : 1), (btStart, btStop));
            Assert.Equal(sessions + 1, s.TotalSessions);

            var stopsBefore = btStop;
            CoreEngine.Stop();
            Assert.False(CoreEngine.IsRunning || CoreFlash.IsRunning || CoreSubliminal.IsRunning || LockCardScheduler.Instance.IsRunning);
            Assert.Equal(1, hook);
            Assert.Equal(stopsBefore + 1, btStop);
            Assert.Equal(flags, s.FlashEnabled && s.SubliminalEnabled && s.LockCardEnabled && s.BouncingTextEnabled);
        }
        finally { s.AudioOnlySession = false; CoreEngine.Stop(); CoreEngine.StoppedHook = null; CoreBouncingText.StartAction = CoreBouncingText.StopAction = null; }
    }

    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(false, true, 0)]
    [InlineData(true, false, 0)]
    [InlineData(true, true, 0)]
    public void Start_counts_only_new_user_sessions(bool systemInitiated, bool resumingSession, int increment)
    {
        var s = CoreSettings.Current;
        var before = s.TotalSessions;
        try
        {
            CoreEngine.Start(resumingSession: resumingSession, systemInitiated: systemInitiated);
            Assert.Equal(before + increment, s.TotalSessions);
        }
        finally { CoreEngine.Stop(); s.TotalSessions = before; }
    }

    [Fact]
    public void Toggles_do_nothing_while_stopped_and_apply_live_while_running()
    {
        var s = CoreSettings.Current;
        s.FlashEnabled = s.SubliminalEnabled = s.LockCardEnabled = s.BouncingTextEnabled = false;
        int btStart = 0;
        CoreBouncingText.StartAction = () => btStart++;
        CoreSession.IsEngineRunningProvider = () => CoreEngine.IsRunning;
        try
        {
            // Stopped: flags save, nothing arms.
            s.FlashEnabled = s.LockCardEnabled = s.BouncingTextEnabled = true;
            foreach (var k in new[] { "flash", "lockcard", "bouncingtext" }) CoreEngine.ApplyLive(k, true);
            CoreSubliminal.SetEnabled(true);
            Assert.False(CoreFlash.IsRunning || CoreSubliminal.IsRunning || LockCardScheduler.Instance.IsRunning);
            Assert.Equal(0, btStart);
            Assert.True(s.SubliminalEnabled);

            // Running: the same toggles off then on apply at once.
            CoreEngine.Start();
            CoreSubliminal.SetEnabled(false);
            CoreEngine.ApplyLive("flash", false);
            CoreEngine.ApplyLive("lockcard", false);
            Assert.False(CoreFlash.IsRunning || CoreSubliminal.IsRunning || LockCardScheduler.Instance.IsRunning);
            CoreSubliminal.SetEnabled(true);
            CoreEngine.ApplyLive("flash", true);
            CoreEngine.ApplyLive("lockcard", true);
            Assert.True(CoreFlash.IsRunning && CoreSubliminal.IsRunning && LockCardScheduler.Instance.IsRunning);
        }
        finally
        {
            CoreEngine.Stop();
            CoreSession.IsEngineRunningProvider = null;
            CoreBouncingText.StartAction = null;
        }
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public void Reconcile_preserves_shared_bubbles_only_during_chaos(bool chaosRunning, int expectedStops)
    {
        var s = CoreSettings.Current;
        var oldEnabled = s.BubblesEnabled;
        var oldProvider = CoreEngine.IsChaosRunningProvider;
        var oldStop = CoreBubbles.StopAction;
        int stops = 0;
        try
        {
            s.BubblesEnabled = false;
            CoreEngine.IsChaosRunningProvider = () => chaosRunning;
            CoreBubbles.StopAction = () => stops++;
            CoreEngine.Start(systemInitiated: true);
            CoreEngine.Reconcile();
            Assert.Equal(expectedStops, stops);
        }
        finally
        {
            CoreEngine.Stop();
            CoreBubbles.StopAction = oldStop;
            CoreEngine.IsChaosRunningProvider = oldProvider;
            s.BubblesEnabled = oldEnabled;
        }
    }

    // #872: a preset load stops what it switched off and never starts what it switched on.
    [Fact]
    public void Reconcile_stops_cleared_features_and_starts_nothing()
    {
        var s = CoreSettings.Current;
        s.FlashEnabled = s.LockCardEnabled = true;
        s.SubliminalEnabled = s.BouncingTextEnabled = false;
        try
        {
            CoreEngine.Start();
            Assert.True(CoreFlash.IsRunning && LockCardScheduler.Instance.IsRunning);
            s.FlashEnabled = false;          // the preset cleared flash...
            s.SubliminalEnabled = true;      // ...and set subliminal
            CoreEngine.Reconcile();
            Assert.False(CoreFlash.IsRunning);
            Assert.True(LockCardScheduler.Instance.IsRunning);
            Assert.False(CoreSubliminal.IsRunning);
        }
        finally { CoreEngine.Stop(); }
    }

    // Audit e4 item 3: the Remember recall (WPF Remember.cs:87 only repaints) may stop what the recalled setup
    // switched off but never starts a feature, Mind Wipe and its loop included; a preset load still follows
    // the Mind Wipe run rule (WPF Presets.cs:2265).
    [Fact]
    public void ReconcileStopOnly_stops_cleared_features_and_never_starts_mind_wipe()
    {
        var s = CoreSettings.Current;
        var old = (s.FlashEnabled, s.SubliminalEnabled, s.LockCardEnabled, s.BouncingTextEnabled, s.MindWipeEnabled, s.MindWipeLoop);
        var oldEngine = CoreSession.IsEngineRunningProvider;
        var oldSession = CoreSession.IsSessionRunningProvider;
        int mwStart = 0, mwLoopStart = 0;
        CoreMindWipe.StartProvider = (_, _) => mwStart++;
        CoreMindWipe.StartLoopProvider = _ => mwLoopStart++;
        CoreMindWipe.IsRunningProvider = () => false;
        CoreMindWipe.IsLoopingProvider = () => false;
        CoreSession.IsEngineRunningProvider = () => CoreEngine.IsRunning;
        CoreSession.IsSessionRunningProvider = () => false;
        try
        {
            s.FlashEnabled = s.LockCardEnabled = true;
            s.SubliminalEnabled = s.BouncingTextEnabled = s.MindWipeEnabled = false;
            CoreEngine.Start(systemInitiated: true);
            Assert.Equal(0, mwStart);

            // The recalled setup clears flash and switches subliminal and Mind Wipe (with its loop) on.
            s.FlashEnabled = false;
            s.SubliminalEnabled = s.MindWipeEnabled = s.MindWipeLoop = true;
            CoreEngine.ReconcileStopOnly();
            Assert.False(CoreFlash.IsRunning);
            Assert.True(LockCardScheduler.Instance.IsRunning);
            Assert.False(CoreSubliminal.IsRunning);
            Assert.Equal((0, 0), (mwStart, mwLoopStart));

            CoreEngine.Reconcile();   // the preset load's reconcile keeps WPF's run rule
            Assert.Equal((1, 1), (mwStart, mwLoopStart));
        }
        finally
        {
            CoreEngine.Stop();
            CoreMindWipe.StartProvider = null;
            CoreMindWipe.StartLoopProvider = null;
            CoreMindWipe.IsRunningProvider = null;
            CoreMindWipe.IsLoopingProvider = null;
            CoreSession.IsEngineRunningProvider = oldEngine;
            CoreSession.IsSessionRunningProvider = oldSession;
            (s.FlashEnabled, s.SubliminalEnabled, s.LockCardEnabled, s.BouncingTextEnabled, s.MindWipeEnabled, s.MindWipeLoop) = old;
        }
    }
}
