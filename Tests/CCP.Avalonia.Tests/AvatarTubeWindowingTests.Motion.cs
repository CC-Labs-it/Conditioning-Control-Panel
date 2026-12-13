using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using ConditioningControlPanel;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Lane j9: the tube's own motion on WPF 7.4.5's numbers.</summary>
public sealed partial class AvatarTubeWindowingTests
{
    private static DoubleTransition OpacityTransition(Animatable target) =>
        Assert.Single(target.Transitions!.OfType<DoubleTransition>(), t => t.Property == Visual.OpacityProperty);

    [Fact]
    public void SpeechFadeIs160Ms()
    {
        Assert.Equal(160, AvatarTubeWindow.SpeechFadeInMs);
    }

    [Fact]
    public Task SpeechBubbleFadesInEachTimeItAppears() => Run(detached: false, (main, tube) =>
    {
        CoreSettings.Current.MotionLevel = MotionLevel.Full;
        tube.GigglePriority("I'm right here, sweetie.", playSound: false, aiGenerated: false);
        Dispatcher.UIThread.RunJobs();
        var root = (Control)tube.BubbleWindow!.Content!;
        Assert.True(tube.BubbleWindow.IsVisible);
        var fade = OpacityTransition(root);
        Assert.Equal(TimeSpan.FromMilliseconds(160), fade.Duration);
        Assert.IsType<CubicEaseOut>(fade.Easing);

        tube.EndSpeechBubble();
        Dispatcher.UIThread.RunJobs();
        root.Transitions = null;
        tube.GigglePriority("And again.", playSound: false, aiGenerated: false);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(TimeSpan.FromMilliseconds(160), OpacityTransition(root).Duration);   // every appearance, not the first only
    });

    [Fact]
    public void PossessionNoteFadesAre260InAnd200Out()
    {
        Assert.Equal(260, AvatarTubeWindow.PossessionNoteInMs);
        Assert.Equal(200, AvatarTubeWindow.PossessionNoteOutMs);
    }

    [Fact]
    public Task PossessionNoteFadesInAndOutThenCollapses() => RunAwait(async tube =>
    {
        var card = tube.FindControl<Border>("PossessionNoteCard")!;
        tube.ShowPossessionNote("Borrowed for a while.");
        Dispatcher.UIThread.RunJobs();
        Assert.True(card.IsVisible);
        var fadeIn = OpacityTransition(card);
        Assert.Equal(TimeSpan.FromMilliseconds(260), fadeIn.Duration);
        Assert.IsType<CubicEaseOut>(fadeIn.Easing);

        tube.HidePossessionNote();
        Dispatcher.UIThread.RunJobs();
        Assert.True(card.IsVisible);                      // still fading
        var fadeOut = OpacityTransition(card);
        Assert.Equal(TimeSpan.FromMilliseconds(200), fadeOut.Duration);
        Assert.IsType<CubicEaseIn>(fadeOut.Easing);

        await PossessionWardenTests.NoteGoneAsync(card);

        // A show inside the fade-out wins.
        tube.ShowPossessionNote("Back.");
        Dispatcher.UIThread.RunJobs();
        tube.HidePossessionNote();
        tube.ShowPossessionNote("Still here.");
        Dispatcher.UIThread.RunJobs();
        await Task.Delay(400);
        Dispatcher.UIThread.RunJobs();
        Assert.True(card.IsVisible);
    });

    /// <summary><see cref="Run"/>'s tube rig for a body that waits on real time (the note's collapse timer runs on the
    /// dispatcher, so the body awaits instead of sleeping the UI thread).</summary>
    private static Task RunAwait(Func<AvatarTubeWindow, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().WithInterFont()
                .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var settingsDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ccp-tube-motion-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(settingsDir);
        var service = new ConditioningControlPanel.Services.SettingsService(System.IO.Path.Combine(settingsDir, "settings.json"));
        CoreSettings.ServiceProvider = () => service;
        CoreSettings.Current.AvatarTubeDetached = false;
        var main = new Window { Width = 1000, Height = 700, Position = new PixelPoint(2000, 200) };
        AvatarTubeWindow? tube = null;
        try
        {
            main.Show();
            tube = new AvatarTubeWindow(main);
            tube.Show();
            Dispatcher.UIThread.RunJobs();
            await body(tube);
        }
        finally
        {
            tube?.Close();
            main.Close();
            Dispatcher.UIThread.RunJobs();
            CoreSettings.ServiceProvider = null;
            try { System.IO.Directory.Delete(settingsDir, recursive: true); } catch { }
        }
    });

    [Fact]
    public Task SpeechBubbleSnapsWhenTransitionsAreOff() => Run(detached: false, (main, tube) =>
    {
        CoreSettings.Current.MotionLevel = MotionLevel.Off;
        tube.GigglePriority("No fade.", playSound: false, aiGenerated: false);
        Dispatcher.UIThread.RunJobs();
        var root = (Control)tube.BubbleWindow!.Content!;
        Assert.Null(root.Transitions);
        Assert.Equal(1, root.Opacity);
    });
}
