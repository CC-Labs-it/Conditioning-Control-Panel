using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Prizes;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Row ctrl-sparkle-flight (WPF SparkleFlightDirector, SparkleFlightLayer, LauncherWindow.SparkleFly.cs,
/// MainWindow.SparkleFly.cs): a credit flies stars from the spot to the wallet of the window in front, the number held
/// and counting as they land; a spend sends them out of the wallet; a credit with no wallet window in front is owed
/// and flies on return; Motion Off flies nothing; panic stops it all. Silent: the audio seams are stubbed and record.</summary>
public sealed partial class GameWindowTests
{
    private static void RunFlight(Action<MainShellWindow, LauncherWindow, List<string>> body) => Run((shell, launcher) =>
    {
        var s = CoreSettings.Current;
        var (oldIn, oldStop, oldMotion, oldSound, oldVol, oldSp) = (CoreAccount.IsLoggedInProvider, CoreAudio.PlayStoppableProvider, s.MotionLevel, s.LauncherSoundEnabled, s.MasterVolume, s.SkillPoints);
        var sounds = new List<string>();
        try
        {
            CoreAccount.IsLoggedInProvider = () => true;
            // Nothing reaches a device: both audio seams are stubs that only record the cue.
            CoreAudio.PlayStoppableProvider = (_, _, tag, _, done) => { sounds.Add(tag); done?.Invoke(); return () => { }; };
            (s.MotionLevel, s.LauncherSoundEnabled, s.MasterVolume, s.SkillPoints) = (MotionLevel.Full, true, 50, 100);
            launcher.RefreshAccount();
            launcher.Activate();
            Dispatcher.UIThread.RunJobs();
            launcher.StepFx(1);   // the chip's own count-up lands before a flight starts
            body(shell, launcher, sounds);
        }
        finally
        {
            SparkleFlightDirector.Stop();
            Dispatcher.UIThread.RunJobs();
            (CoreAccount.IsLoggedInProvider, CoreAudio.PlayStoppableProvider) = (oldIn, oldStop);
            (s.MotionLevel, s.LauncherSoundEnabled, s.MasterVolume, s.SkillPoints) = (oldMotion, oldSound, oldVol, oldSp);
        }
    });

    private static string Readout(LauncherWindow l) => l.FindControl<TextBlock>("SpReadout")!.Text!;

    [Fact]
    public void SparkleFlight_AGainFliesToTheLauncherChip_TheNumberCountsAsTheyLand() => RunFlight((shell, launcher, sounds) =>
    {
        var chip = launcher.FindControl<Button>("SpChip")!;
        Assert.NotNull(SparkleStar.FindStar(chip));   // the one star picture, never the old diamond
        Assert.NotNull(SparkleStar.Shared);
        Assert.True(SparklesLedger.Write(CoreSettings.Current, 150, SparkleSource.Place));
        Dispatcher.UIThread.RunJobs();
        var layer = SparkleFlightDirector.LayerOf(launcher)!;
        Assert.Equal(SparkleFlightPlan.StarCount(50, MotionLevel.Full), layer.StarsInAir);
        Assert.Equal("100", Readout(launcher));   // held at the old number while they fly
        Assert.True(SparkleFlightDirector.Covers(150));
        layer.FrameAt(700);
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 })
            CounterSheetViewTests.ShootIf(launcher, "star-flight-launcher.png");
        layer.FrameAt(SparkleFlightPlan.WatchdogMs);
        Assert.Equal(0, layer.StarsInAir);
        launcher.StepFx(0.2);   // WPF SparkleFly.cs:54: each landing reaches the number on a 0.12 s odometer
        Assert.Equal("150", Readout(launcher));
        Assert.False(SparkleFlightDirector.Covers(150));
        Assert.Contains("sparkle-air", sounds);
        Assert.Contains("sparkle-chord", sounds);
        Assert.All(sounds, t => Assert.StartsWith("sparkle-", t));

        // A spend: the number heads down at once (the launcher's odometer) and the stars leave the wallet.
        sounds.Clear();
        SparklesLedger.Write(CoreSettings.Current, 50, SparkleSource.CounterBuy);
        Dispatcher.UIThread.RunJobs();
        Assert.True(layer.StarsInAir > 0);
        Assert.Equal("sparkle-air", sounds[0]);

        // Panic: the stars go now and the number stays on the truth.
        SparkleFlightDirector.Stop();
        Assert.Equal(0, layer.StarsInAir);
        Assert.Equal("50", Readout(launcher));
    });

    [Fact]
    public void SparkleFlight_MotionOffFliesNothing_ACreditWithNoWalletInFrontIsOwedUntilReturn() => RunFlight((shell, launcher, sounds) =>
    {
        CoreSettings.Current.MotionLevel = MotionLevel.Off;
        SparklesLedger.Write(CoreSettings.Current, 130, SparkleSource.Place);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, SparkleFlightDirector.LayerOf(launcher)?.StarsInAir ?? 0);
        Assert.Equal(new[] { "sparkle-bell" }, sounds);   // one bell and the number
        Assert.Equal("130", Readout(launcher));
        // A first fill of an empty wallet, and a sign-out reset, never fly.
        Assert.False(SparkleFlightDirector.ShouldFly(new SparkleChange(10, 0, 10, SparkleSource.Synced)));
        Assert.False(SparkleFlightDirector.ShouldFly(new SparkleChange(-10, 10, 0, SparkleSource.Reset)));

        CoreSettings.Current.MotionLevel = MotionLevel.Full;
        launcher.Hide();
        shell.Hide();
        Dispatcher.UIThread.RunJobs();
        SparklesLedger.Write(CoreSettings.Current, 170, SparkleSource.Place);
        Dispatcher.UIThread.RunJobs();
        Assert.True(SparkleFlightDirector.Covers(170));   // owed: the panel's "+N" badge stays quiet
        launcher.Show();
        launcher.Activate();
        Dispatcher.UIThread.RunJobs();
        // WPF Choreo.cs:633: the show's count-up stops where the owed stars start (170 less the 40 owed), never
        // running past it to the balance and back.
        double most = 0;
        for (int i = 0; i < 20; i++)
        {
            launcher.StepFx(0.1);
            most = Math.Max(most, double.Parse(Readout(launcher), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.CurrentCulture));
        }
        Assert.Equal(130, most);
        Assert.Equal("130", Readout(launcher));   // held where the owed stars start
        SparkleFlightDirector.FlyOwed();
        var layer = SparkleFlightDirector.LayerOf(launcher)!;
        Assert.True(layer.StarsInAir > 0);
        layer.FrameAt(SparkleFlightPlan.WatchdogMs);
        launcher.StepFx(1);
        Assert.Equal("170", Readout(launcher));
        Assert.False(SparkleFlightDirector.Covers(170));
    });
}
