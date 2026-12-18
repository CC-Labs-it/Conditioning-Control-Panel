using System;
using Avalonia;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Games;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Row B48 (review finding BR3): on Linux every frame of a page can call the host, so a host whose page is
/// a remote site asks for the top frame only (<c>WebHost.TrustTopFrameOnly</c>). The cloud audio window is one.</summary>
public sealed class TopFrameHostTests
{
    [Fact]
    public void TheCloudAudioWindowTrustsTheTopFrameOnly() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        using var cloud = new RaceCloudWindow(new Uri("https://bambicloud.com/"), _ => true);
        Assert.True(cloud.Web.TrustTopFrameOnly);
    });
}
