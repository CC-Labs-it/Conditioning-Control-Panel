using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Safety;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>shell-awareness: an observed window change makes the tube say the preset line
/// (WPF AvatarTubeWindow.Reactions.cs OnActivityChanged, AI off), and the cooldown holds the next.</summary>
public sealed class AwarenessTubeReactionTests
{
    [Fact]
    public Task FlashClickSpeaksAndPanicClearsTheBubble() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        PanicAftermath.EndQuiet();
        CoreSettings.Current.AvatarEnabled = true;
        CoreSettings.Current.CustomCompanionPhrases.Add(new CustomCompanionPhrase { Id = "test-click", Category = "FlashClicked", Text = "Click" });
        var tube = new AvatarTubeWindow(null);
        try
        {
            tube.Show();
            AvatarTubeWindow.TestLive = tube;
            tube.ReactToFlashClick(1);
            Assert.False(tube.HasBubbleUp);
            tube.ReactToFlashClick(0);
            Assert.True(tube.HasBubbleUp);
            ConditioningControlPanel.Avalonia.Views.Windows.PanicSurfaces.StopAll("test");
            Assert.False(tube.HasBubbleUp);
            tube.ReactToFlashClick(0);
            Assert.False(tube.HasBubbleUp);
        }
        finally
        {
            AvatarTubeWindow.TestLive = null;
            tube.Close();
            PanicAftermath.EndQuiet();
            CoreSettings.ServiceProvider = null;
        }
        return Task.CompletedTask;
    });

    private static Task WithFlashPreTube(bool flashAudio, Func<AvatarTubeWindow, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        PanicAftermath.EndQuiet();
        CoreSettings.Current.AvatarEnabled = true;
        CoreSettings.Current.FlashAudioEnabled = flashAudio;
        CoreSettings.Current.CustomCompanionPhrases.Add(new CustomCompanionPhrase { Id = "test-pre", Category = "FlashPre", Text = "Incoming" });
        var tube = new AvatarTubeWindow(null);
        try { tube.Show(); AvatarTubeWindow.TestLive = tube; await body(tube); }
        finally { AvatarTubeWindow.TestLive = null; tube.Close(); PanicAftermath.EndQuiet(); CoreSettings.ServiceProvider = null; }
    });

    [Fact]
    public Task FlashBurstAnnouncesThroughAvatarAndPanicDropsPendingSpeech() => WithFlashPreTube(false, async tube =>
    {
        var root = Directory.CreateTempSubdirectory("ccp-flash-announce-panic-").FullName;
        var images = Directory.CreateDirectory(Path.Combine(root, "images")).FullName;
        using (var pic = new Bitmap(AssetLoader.Open(new Uri("avares://CCP.Avalonia/Resources/features/flash.png"))))
            pic.Save(Path.Combine(images, "picture.png"));
        var saved = (FlashOverlay.OverlaysAvailable, FlashOverlay.After, FlashOverlay.VoiceLead, FlashOverlay.Present,
            CorePaths.EffectiveAssetsProvider, ScreenList.QueryOverride, ConditioningControlPanel.Avalonia.Platform.PopupSwitches.RemoteMediaOffer);
        CoreSettings.Current.MediaSource = "local";
        var lead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scheduled = new List<Action>();
        var pending = new List<(Action Fire, Func<bool> Cancelled)>();
        var host = new Window();
        tube.SpeechDelayScheduler = (_, fire) => { bool cancelled = false; pending.Add((fire, () => cancelled)); return () => cancelled = true; };
        try
        {
            FlashOverlay.OverlaysAvailable = () => true; FlashOverlay.Present = (_, _, _) => true;
            FlashOverlay.After = (action, _) => scheduled.Add(action); FlashOverlay.VoiceLead = () => lead.Task;
            CorePaths.EffectiveAssetsProvider = () => root; ScreenList.QueryOverride = _ => host.Screens.All.ToArray();
            ConditioningControlPanel.Avalonia.Platform.PopupSwitches.RemoteMediaOffer = false;
            host.Show();
            tube.Giggle("Earlier line");
            tube.EndSpeechBubble();
            FlashOverlay.TriggerOnce(host, amount: 1);
            for (var i = 0; i < 100 && pending.Count == 0 && FlashOverlay.IsBusy; i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
            Assert.Single(pending);
            Assert.False(tube.FindControl<Border>("SpeechBubble")!.IsVisible);
            ConditioningControlPanel.Avalonia.Views.Windows.PanicSurfaces.StopAll("test");
            Assert.True(pending[0].Cancelled());
            pending[0].Fire(); // already-dispatched delay callback stays dead after panic
            Assert.False(tube.HasBubbleUp);
            lead.TrySetResult();
            await Task.Delay(40);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(scheduled);
            Assert.Empty(FlashOverlay.Active);
        }
        finally
        {
            lead.TrySetResult(); FlashOverlay.CloseAll(final: false); host.Close();
            (FlashOverlay.OverlaysAvailable, FlashOverlay.After, FlashOverlay.VoiceLead, FlashOverlay.Present,
                CorePaths.EffectiveAssetsProvider, ScreenList.QueryOverride, ConditioningControlPanel.Avalonia.Platform.PopupSwitches.RemoteMediaOffer) = saved;
            Directory.Delete(root, recursive: true);
        }
    });

    [Fact]
    public Task FlashPreAnnouncesAndPanicCancels() => WithFlashPreTube(true, tube =>
    {
        var generation = FlashOverlay.Generation;
        Assert.True(FlashOverlay.Announce(generation));
        Assert.False(tube.HasBubbleUp);
        Assert.Equal(1, tube._flashCounter);
        CoreSettings.Current.FlashAudioEnabled = false;
        for (var i = 0; i < 3; i++) Assert.True(FlashOverlay.Announce(generation));
        Assert.False(tube.HasBubbleUp);
        Assert.True(FlashOverlay.Announce(generation));
        Assert.True(tube.HasBubbleUp);
        Assert.Equal(5, tube._flashCounter);
        ConditioningControlPanel.Avalonia.Views.Windows.PanicSurfaces.StopAll("test");
        Assert.False(tube.HasBubbleUp);
        Assert.False(FlashOverlay.Announce(generation));
        Assert.Equal(5, tube._flashCounter);
        return Task.CompletedTask;
    });

    [Fact]
    public Task FlashStopCutsAnActivePrePhrase() => WithFlashPreTube(false, tube =>
    {
        Assert.True(FlashOverlay.Announce(FlashOverlay.Generation));
        Assert.True(tube.HasBubbleUp);
        FlashOverlay.CloseAll(final: false);
        Assert.False(tube.HasBubbleUp);
        return Task.CompletedTask;
    });

    [Fact]
    public Task FlashStopKeepsQueuedLineThroughGapWhenGiggleArrives() => WithFlashPreTube(false, tube =>
    {
        var pending = new List<(Action Fire, Func<bool> Cancelled)>();
        tube.SpeechDelayScheduler = (_, fire) => { bool cancelled = false; pending.Add((fire, () => cancelled)); return () => cancelled = true; };
        Assert.True(FlashOverlay.Announce(FlashOverlay.Generation));
        tube.Giggle("X");
        FlashOverlay.CloseAll(final: false);
        Assert.Single(pending);
        tube.Giggle("Y"); // WPF Speech.cs:625-635: the gap still counts as busy, so Y queues behind X
        foreach (var (fire, cancelled) in pending.ToList()) if (!cancelled()) fire();
        Assert.True(tube.FindControl<Border>("SpeechBubble")!.IsVisible); // X is typing (TypeBubble), so its text is not yet set
        Assert.Equal(1, tube.QueuedSpeechCount); // Y still waits behind X
        return Task.CompletedTask;
    });

    [Fact]
    public Task FlashStopCancelsDelayedPrePhraseAndPreservesFollowingSpeech() => WithFlashPreTube(false, tube =>
    {
        var pending = new List<(Action Fire, Func<bool> Cancelled)>();
        tube.SpeechDelayScheduler = (_, fire) => { bool cancelled = false; pending.Add((fire, () => cancelled)); return () => cancelled = true; };
        tube.Giggle("Earlier line");
        tube.EndSpeechBubble();
        Assert.True(FlashOverlay.Announce(FlashOverlay.Generation));
        Assert.Single(pending);
        tube.Giggle("Next unrelated line");
        FlashOverlay.CloseAll(final: false);
        Assert.True(pending[0].Cancelled());
        Assert.Equal(2, pending.Count);
        pending[0].Fire(); // stale callback stays dead via _speechDelayGeneration
        Assert.False(tube.FindControl<Border>("SpeechBubble")!.IsVisible);
        pending[1].Fire();
        Assert.True(tube.FindControl<Border>("SpeechBubble")!.IsVisible);
        return Task.CompletedTask;
    });

    [Fact]
    public Task FlashStopPreservesUnrelatedLineAfterPanic() => WithFlashPreTube(false, tube =>
    {
        Assert.True(FlashOverlay.Announce(FlashOverlay.Generation));
        Assert.True(tube.HasBubbleUp);
        tube.PanicSilence();
        tube.Giggle("Other speech");
        Assert.True(tube.IsSpeaking);
        FlashOverlay.CloseAll(final: false);
        Assert.True(tube.IsSpeaking);
        return Task.CompletedTask;
    });

    [Fact]
    public Task FlashStopRemovesQueuedPrePhraseWithoutStoppingOtherSpeech() => WithFlashPreTube(false, tube =>
    {
        tube.Giggle("Other speech");
        Assert.True(tube.HasBubbleUp);
        Assert.True(FlashOverlay.Announce(FlashOverlay.Generation));
        Assert.Equal(1, tube.QueuedSpeechCount);
        FlashOverlay.CloseAll(final: false);
        Assert.True(tube.HasBubbleUp);
        Assert.Equal(0, tube.QueuedSpeechCount);
        return Task.CompletedTask;
    });

    [Fact]
    public Task AWindowChangeSpeaksOnceThenTheCooldownHolds() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        CoreSettings.Current.AwarenessReactionCooldownSeconds = 600;
        var tube = new AvatarTubeWindow(null);
        try
        {
            tube.Show();
            // App.WindowAwareness is process-global: Show starts it polling the REAL desktop (any focus
            // change - another gate's app - reacts and arms the cooldown), and an earlier test may have
            // armed it already. Only this test's events may drive the tube.
            var awareness = global::ConditioningControlPanel.Avalonia.App.WindowAwareness;
            awareness.Stop();
            typeof(WindowAwarenessService).GetField("_lastReactionTime", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .SetValue(awareness, DateTime.MinValue);
            Dispatcher.UIThread.RunJobs();
            tube._startupTime = DateTime.MinValue;   // past WPF's 3 s startup quiet
            var bubble = tube.FindControl<Border>("SpeechBubble")!;
            var text = tube.FindControl<TextBlock>("TxtSpeech")!;
            bubble.IsVisible = false;
            text.Text = "";

            tube.OnActivityChanged(null, new ActivityChangedEventArgs(
                ActivityCategory.Gaming, ActivityCategory.Unknown, "Steam", "Steam"));
            Dispatcher.UIThread.RunJobs();
            Assert.True(bubble.IsVisible);
            while (tube.TypewriterFrame is { } frame) frame();
            Assert.False(string.IsNullOrWhiteSpace(text.Text));

            bubble.IsVisible = false;
            text.Text = "";
            tube.OnActivityChanged(null, new ActivityChangedEventArgs(
                ActivityCategory.Media, ActivityCategory.Gaming, "YouTube", "YouTube"));
            Dispatcher.UIThread.RunJobs();
            Assert.False(bubble.IsVisible);          // MarkReaction armed the 600 s cooldown
            Assert.Equal("", text.Text);
        }
        finally
        {
            tube.Close();
            Dispatcher.UIThread.RunJobs();
            service.SaveImmediate(); CoreSettings.ServiceProvider = null;
        }
        return Task.CompletedTask;
    });
}
