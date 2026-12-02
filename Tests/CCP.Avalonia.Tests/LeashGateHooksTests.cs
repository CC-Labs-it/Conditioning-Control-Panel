using System;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF MainWindow/MainWindow.Leash.cs:176-179 ReadLeashWorld: the gate stands back while the launcher
/// holds the panel, and a panic snooze outlasts the hold's release.</summary>
public sealed class LeashGateHooksTests
{
    [Fact]
    public void LauncherHoldDefersGateAndPanicKeepsItSnoozed() => LeashGateCardTests.Run(punished: true, (shell, _, _) =>
    {
        var oldSurfaces = PanicSurfaces.All;
        PanicSurfaces.All = Array.Empty<PanicSurfaces.Surface>();
        StartupLadder.Hold();
        try
        {
            shell.PresentLeashGate();
            Assert.False(shell.LeashGate!.IsUp);
            StartupLadder.Release();
            shell.CheckLeashGate();
            Assert.True(shell.LeashGate.IsUp);

            StartupLadder.Hold();
            LeashGateCardTests.Click(LeashGateCardTests.Find(shell, "leash-gate-panic"));
            Assert.False(shell.LeashGate.IsUp);
            StartupLadder.Release();
            shell.CheckLeashGate();                     // the hold is gone, the panic snooze is not
            Assert.False(shell.LeashGate.IsUp);
        }
        finally { StartupLadder.Release(); PanicSurfaces.All = oldSurfaces; }
    });
}
