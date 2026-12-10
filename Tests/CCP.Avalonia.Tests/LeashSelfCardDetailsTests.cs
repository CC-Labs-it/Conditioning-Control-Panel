using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.Leash;
using ConditioningControlPanel.Controls.Leash;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Leash;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class LeashSelfCardDetailsTests
{
    private sealed class Runner : ILeashTaskRunner
    {
        public bool IsRunning { get; private set; }
        public string? RunningPid => IsRunning ? "p1" : null;
        public bool Start(Punishment punishment) => IsRunning = true;
        public void Cancel() => IsRunning = false;
        public event Action<string, int, int>? Progress { add { } remove { } }
        public event Action<string>? Completed { add { } remove { } }
    }

    private sealed class Targets : LeashCutSafety.ITargets
    {
        public bool LockdownActive { get; private set; } = true;
        public bool PanicEnabled { get; private set; }
        public void EndLockdown() => LockdownActive = false;
        public void DiscardLockdownRecovery() { }
        public bool RemoteActive => false;
        public void EndRemote() { }
        public bool StrictVideoRunning => false;
        public void StopVideo() { }
        public void ReleaseSafetySettings() => PanicEnabled = true;
        public bool DropUnpushedLeashBookings() => false;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CutStopsRunningTaskRestoresPanicAndShowsSparks(bool effectFails) => LeashGateCardTests.Run(true, (shell, launcher, svc) =>
    {
        var oldRunner = LeashTaskHost.Runner;
        var (oldTargets, oldUi) = (LeashCutSafety.LiveTargets, LeashCutSafety.RunOnUi);
        var settings = CoreSettings.Current;
        var (oldMotion, oldGentle) = (settings.MotionLevel, settings.GentleVisuals);
        var runner = new Runner();
        var targets = new Targets();
        try
        {
            settings.MotionLevel = MotionLevel.Full;
            settings.GentleVisuals = false;
            LeashTaskHost.Runner = runner;
            (LeashCutSafety.LiveTargets, LeashCutSafety.RunOnUi) = (targets, a => a());
            Assert.True(runner.Start(svc.GateDue!));
            var card = new LeashSelfCard(svc.Snapshot.Me!, () => svc);
            if (effectFails) card.SparkOverride = () => throw new InvalidOperationException("spark failure");
            card.CutAsync().GetAwaiter().GetResult();
            Assert.False(runner.IsRunning);
            Assert.False(targets.LockdownActive);
            Assert.True(targets.PanicEnabled);
            Assert.Null(svc.Snapshot.Me);
            var sparks = card.GetLogicalDescendants().OfType<Canvas>().Single(c => (string?)c.Tag == "leash-self-sparks");
            if (effectFails) Assert.Empty(sparks.Children);
            else Assert.NotEmpty(sparks.Children);
        }
        finally
        {
            LeashTaskHost.Runner = oldRunner;
            (LeashCutSafety.LiveTargets, LeashCutSafety.RunOnUi) = (oldTargets, oldUi);
            (settings.MotionLevel, settings.GentleVisuals) = (oldMotion, oldGentle);
        }
    });
}
