using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF ChaosModeService.cs:353-361: a Rabbit Hole run that cannot open tears down and shows the
/// title_rabbit_hole warning with msg_rabbit_hole_open_failed and the exception, never a silent no.</summary>
public sealed class ChaosRunStartFailedTests
{
    [Fact]
    public Task A_run_that_cannot_open_says_so() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var (oldOverlay, oldShow) = (ChaosRunHost.NewRunOverlay, ChaosRunHost.ShowStartFailed);
        var shown = new List<(string Title, string Body)>();
        ChaosRunHost.NewRunOverlay = () => throw new InvalidOperationException("overlay refused");
        ChaosRunHost.ShowStartFailed = (t, b) => shown.Add((t, b));
        try
        {
            ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3, BoonDraftEnabled = false, PlayMode = ChaosPlayMode.FreeDesktop });
            Assert.False(ChaosRunHost.IsActive);
            Assert.Null(ChaosRunHost.Hud);
            var (title, body) = Assert.Single(shown);
            Assert.Equal(Loc.Get("title_rabbit_hole"), title);
            Assert.StartsWith(Loc.Get("msg_rabbit_hole_open_failed"), body);
            Assert.Contains("overlay refused", body);

            // A healthy start shows nothing.
            ChaosRunHost.NewRunOverlay = oldOverlay;
            ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3, BoonDraftEnabled = false, PlayMode = ChaosPlayMode.FreeDesktop });
            Assert.True(ChaosRunHost.IsActive);
            Assert.Single(shown);
        }
        finally
        {
            ChaosRunHost.ForceShutdown();
            (ChaosRunHost.NewRunOverlay, ChaosRunHost.ShowStartFailed) = (oldOverlay, oldShow);
        }
        return Task.CompletedTask;
    });
}
