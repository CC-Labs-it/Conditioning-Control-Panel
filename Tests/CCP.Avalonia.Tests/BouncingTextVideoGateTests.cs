using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF BouncingTextService against a mandatory video: Animate re-checks every frame and hides the words at once
/// while a video plays with Show Over Videos off (:345-352), and Refresh resumes or pauses the loop at once when the
/// switch is toggled mid-video (:528-535), whichever host carries the words.</summary>
public class BouncingTextVideoGateTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ShowOverVideosToggledMidVideoActsAtOnce(bool unifiedHost) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var provider = CoreSettings.ServiceProvider;
        var dir = Directory.CreateTempSubdirectory("ccp-bt-video-");
        var settings = new ConditioningControlPanel.Services.SettingsService(Path.Combine(dir.FullName, "settings.json"));
        CoreSettings.ServiceProvider = () => settings;
        var (skip, manual, query, playing) = (BouncingTextOverlay.SkipPlatformChecksForTests, BouncingTextOverlay.ManualFramesForTests,
            ScreenList.QueryOverride, BouncingTextOverlay.VideoPlaying);
        var host = new Window();
        var bounds = new PixelRect(0, 0, 800, 600);
        bool video = false;
        try
        {
            settings.Current.UnifiedOverlayHost = unifiedHost;
            settings.Current.BouncingTextAlwaysOnTop = false;
            BouncingTextOverlay.SkipPlatformChecksForTests = true;
            BouncingTextOverlay.ManualFramesForTests = true;
            BouncingTextOverlay.VideoPlaying = () => video;
            ScreenList.QueryOverride = _ => new[] { MultiMonitorResultTests.MakeScreen(1, bounds, bounds, true) };
            host.Show();
            BouncingTextOverlay.Start(host);
            Assert.True(BouncingTextOverlay.IsRunning);
            Assert.False(BouncingTextOverlay.VideoGate());   // no video: the frame runs

            // A video that started without its pause reaching us (WPF hides on the next frame regardless).
            video = true;
            Assert.True(BouncingTextOverlay.VideoGate());
            Assert.True(BouncingTextOverlay.IsPaused);

            settings.Current.BouncingTextAlwaysOnTop = true;   // Show Over Videos on mid-video: resume at once
            BouncingTextOverlay.Refresh();
            Assert.True(BouncingTextOverlay.IsRunning);
            Assert.False(BouncingTextOverlay.IsPaused);
            Assert.False(BouncingTextOverlay.VideoGate());

            settings.Current.BouncingTextAlwaysOnTop = false;  // and off again: pause at once
            BouncingTextOverlay.Refresh();
            Assert.True(BouncingTextOverlay.IsPaused);

            video = false;                                      // a refresh with no video leaves the pause to the video's end
            BouncingTextOverlay.Refresh();
            Assert.True(BouncingTextOverlay.IsPaused);
            BouncingTextOverlay.PauseForVideo(false);
            Assert.False(BouncingTextOverlay.IsPaused);
        }
        finally
        {
            BouncingTextOverlay.Stop(); host.Close();
            (BouncingTextOverlay.SkipPlatformChecksForTests, BouncingTextOverlay.ManualFramesForTests, ScreenList.QueryOverride, BouncingTextOverlay.VideoPlaying)
                = (skip, manual, query, playing);
            CoreSettings.ServiceProvider = provider;
            try { dir.Delete(true); } catch { }
        }
        return Task.CompletedTask;
    });
}
