using System;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF MainWindow/MainWindow.Leash.cs:176-179 ReadLeashWorld: the gate stands back while the launcher
/// holds the panel, and a panic snooze outlasts the hold's release.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class LeashGateHooksTests
{
    [Fact]
    public void LauncherHoldDefersGateAndPanicKeepsItSnoozed() => LeashGateCardTests.Run(punished: true, (shell, launcher, _) =>
    {
        var oldSurfaces = PanicSurfaces.All;
        PanicSurfaces.All = Array.Empty<PanicSurfaces.Surface>();
        try
        {
            LeashGateCardTests.PressTile(launcher);    // the panel is up with the gate on it
            Assert.True(shell.LeashGate!.IsUp);
            StartupLadder.Hold();
            shell.CheckLeashGate();
            Assert.False(shell.LeashGate.IsUp);
            StartupLadder.Release();
            shell.CheckLeashGate();
            Assert.True(shell.LeashGate.IsUp);

            LeashGateCardTests.Click(LeashGateCardTests.Find(shell, "leash-gate-panic"));
            Assert.False(shell.LeashGate.IsUp);
            shell.CheckLeashGate();                     // the 2 s check: the panic snooze holds
            Assert.False(shell.LeashGate.IsUp);
        }
        finally { StartupLadder.Release(); PanicSurfaces.All = oldSurfaces; }
    });
}
