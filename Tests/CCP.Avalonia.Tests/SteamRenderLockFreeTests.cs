using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services.Super;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class SteamRenderLockFreeTests
{
    private static void EnsureApp()
    {
        if (Application.Current is not null) return;
        global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
    }

    [Fact]
    public void SteamAndAfterglowDrawsDoNotBlockWhileUiHoldsSteamOverlayGate()
    {
        EnsureApp();
        SteamOverlay.Seed();
        SuperStageHost.Stage.SteamOn = true;

        var steam = new SteamCanvas();
        var afterglow = new AfterglowLineCanvas();
        using var surface = SKSurface.Create(new SKImageInfo(1280, 720));

        // Publish one UI tick snapshot so the triple buffer owns a complete frame.
        steam.PublishFromUiTick();

        using var gateEntered = new ManualResetEventSlim(false);
        using var releaseGate = new ManualResetEventSlim(false);
        var holder = Task.Run(() =>
        {
            Monitor.Enter(SteamOverlay.Gate);
            try
            {
                gateEntered.Set();
                releaseGate.Wait(TimeSpan.FromSeconds(10));
            }
            finally
            {
                Monitor.Exit(SteamOverlay.Gate);
            }
        }, TestContext.Current.CancellationToken);

        try
        {
            Assert.True(gateEntered.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));

            var renderTask = Task.Run(() =>
            {
                steam.Draw(surface.Canvas);
                afterglow.Draw(surface.Canvas);
            }, TestContext.Current.CancellationToken);

            Assert.True(renderTask.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken),
                "Render draws blocked waiting on SteamOverlay.Gate");
        }
        finally
        {
            releaseGate.Set();
            holder.Wait(TimeSpan.FromSeconds(5));
            SuperStageHost.Stop();
        }
    }
}
