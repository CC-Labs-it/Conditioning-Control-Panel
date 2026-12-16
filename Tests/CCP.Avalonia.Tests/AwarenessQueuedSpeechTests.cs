using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Awareness;
using ConditioningControlPanel.Services.Bark;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>Panic-safe queued avatar speech delivery for Awareness v2.</summary>
public sealed class AwarenessQueuedSpeechTests
{
    private static void EnsureHeadlessApp()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private static void QueueOffUiThread(Action work)
    {
        using var posted = new ManualResetEventSlim();
        Exception? err = null;
        ThreadPool.QueueUserWorkItem(_ => { try { work(); } catch (Exception ex) { err = ex; } finally { posted.Set(); } });
        Assert.True(posted.Wait(TimeSpan.FromSeconds(5)));
        if (err != null) throw new AggregateException(err);
    }

    [Fact]
    public Task QueuedAvatarSpeechIsDroppedWhenPanicOrStopRunsBeforeDelivery() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureHeadlessApp();
        using var scope = new TestSettingsScope();
        (CoreSettings.Current.AvatarEnabled, CoreSettings.Current.AvatarMuted) = (true, false);
        var tube = new AvatarTubeWindow(null) { SpeechAudioPlayer = (_, _, _, done) => done?.Invoke() };
        try
        {
            tube.Show();
            Dispatcher.UIThread.RunJobs();
            var text = tube.FindControl<TextBlock>("TxtSpeech")!;
            var bubble = tube.FindControl<Border>("SpeechBubble")!;

            QueueOffUiThread(() => tube.SpeakAwarenessLine("should not speak after panic", doubleBounce: true));
            tube.PanicSilence();
            Dispatcher.UIThread.RunJobs();
            Assert.False(tube.HasBubbleUp); Assert.False(bubble.IsVisible); Assert.NotEqual("should not speak after panic", text.Text);

            QueueOffUiThread(() => tube.SpeakAwarenessLine("should not speak after observer stop", doubleBounce: false));
            AvApp.StopAwarenessObserverForPanic();
            Dispatcher.UIThread.RunJobs();
            Assert.False(tube.HasBubbleUp); Assert.False(bubble.IsVisible); Assert.NotEqual("should not speak after observer stop", text.Text);

            QueueOffUiThread(() => tube.GigglePriority("queued bark after panic", aiGenerated: false, unprompted: true));
            tube.PanicSilence();
            Dispatcher.UIThread.RunJobs();
            Assert.False(tube.HasBubbleUp); Assert.False(bubble.IsVisible); Assert.NotEqual("queued bark after panic", text.Text);
        }
        finally { tube.Close(); Dispatcher.UIThread.RunJobs(); }
        return Task.CompletedTask;
    });
}
