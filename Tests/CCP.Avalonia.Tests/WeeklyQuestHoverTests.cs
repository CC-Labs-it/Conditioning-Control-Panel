using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>WPF weekly quest card hover cue (QuestsTabView.xaml:380-387,454-456;
/// QuestsTabView.xaml.cs:37-38,64-108; MainWindow.QuestsTab.cs:322).</summary>
public sealed class WeeklyQuestHoverTests
{
    private sealed class Clock : TimeProvider
    {
        public long Now = 1_000_000;
        public override long GetTimestamp() => Now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public void StepMs(double ms) { Now += TimeSpan.FromMilliseconds(ms).Ticks; BeatLoop.StepAll(); }
    }

    private static void Run(Action<QuestsTabView, Window, QuestService, Clock> test) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var (oldSettings, oldQuests, oldTime) = (CoreSettings.ServiceProvider, AvApp.Quests, BeatLoop.Time);
        var dir = Directory.CreateTempSubdirectory("ccp-weekly-hover-").FullName;
        var settings = new SettingsService(Path.Combine(dir, "settings.json"));
        Window? w = null;
        try
        {
            CoreSettings.ServiceProvider = () => settings;
            (settings.Current.MotionLevel, settings.Current.GentleVisuals) = (MotionLevel.Full, false);
            var clock = new Clock();
            BeatLoop.Time = clock;
            using var quests = new QuestService(null, dir);
            quests.Progress.WeeklyQuest = new ActiveQuest("flash_monsoon_w");
            AvApp.Quests = quests;
            var view = new QuestsTabView();
            w = new Window { Content = view, Width = 1400, Height = 1000 };
            w.Show(); Dispatcher.UIThread.RunJobs(); w.UpdateLayout();
            view.FindControl<Border>("QuestsLoginOverlay")!.IsVisible = false;
            view.RefreshQuestUI(); w.UpdateLayout();
            test(view, w, quests, clock);
        }
        finally
        {
            w?.Close(); Dispatcher.UIThread.RunJobs();
            (BeatLoop.Time, AvApp.Quests, CoreSettings.ServiceProvider) = (oldTime, oldQuests, oldSettings);
            try { Directory.Delete(dir, true); } catch { }
        }
    });

    private static (Border card, Border rim, Border hint, ScaleTransform scale, TranslateTransform slide, Point center) Parts(QuestsTabView v, Window w)
    {
        var card = Assert.IsType<Border>(v.FindControl<Border>("WeeklyQuestCard"));
        var rim = Assert.IsType<Border>(v.FindControl<Border>("WeeklyHoverRim"));
        var hint = Assert.IsType<Border>(v.FindControl<Border>("WeeklyGoHint"));
        var center = card.TranslatePoint(new Point(card.Bounds.Width / 2, card.Bounds.Height / 2), w)!.Value;
        return (card, rim, hint, Assert.IsType<ScaleTransform>(card.RenderTransform), Assert.IsType<TranslateTransform>(hint.RenderTransform), center);
    }

    private static void Move(Window w, Point p) { w.MouseMove(p); Dispatcher.UIThread.RunJobs(); }

    [Fact]
    public void NavigableWeeklyCardLiftsShowsRimAndSlidesGoHintOnHover() => Run((v, w, _, clock) =>
    {
        var (card, rim, hint, scale, slide, onCard) = Parts(v, w);
        Assert.False(rim.IsHitTestVisible); Assert.False(hint.IsHitTestVisible);
        Assert.Equal(0, rim.Opacity); Assert.False(hint.IsVisible);
        Assert.DoesNotContain(BeatLoop.Running, l => l.Owner == card);

        Move(w, onCard);
        Assert.True(hint.IsVisible); Assert.Equal(-4.0, slide.X, 3);
        Assert.Contains(BeatLoop.Running, l => l.Owner == card);

        clock.StepMs(70);
        Assert.Equal(0.5, rim.Opacity, 3); Assert.Equal(0.875, hint.Opacity, 3);
        Assert.Equal(-0.5, slide.X, 3); Assert.InRange(scale.ScaleX, 1.01, 1.019);

        clock.StepMs(80);
        Assert.Equal(1.02, scale.ScaleX, 3); Assert.Equal(1.02, scale.ScaleY, 3);
        Assert.Equal(1.0, rim.Opacity, 3); Assert.Equal(1.0, hint.Opacity, 3); Assert.Equal(0.0, slide.X, 3);
        Assert.DoesNotContain(BeatLoop.Running, l => l.Owner == card);

        // Repeated RefreshQuestUI while hovered must not restart or twitch the go hint.
        v.RefreshQuestUI();
        Assert.Equal(0.0, slide.X, 3);
        Assert.DoesNotContain(BeatLoop.Running, l => l.Owner == card);

        Move(w, new Point(5, 5));
        clock.StepMs(60);
        Assert.True(hint.IsVisible); Assert.Equal(0.5, rim.Opacity, 3);
        Assert.Equal(0.5, hint.Opacity, 3); Assert.Equal(2.0, slide.X, 3);

        clock.StepMs(90);
        Assert.Equal(1.0, scale.ScaleX, 3); Assert.Equal(0.0, rim.Opacity, 3);
        Assert.Equal(0.0, hint.Opacity, 3); Assert.False(hint.IsVisible);
        Assert.DoesNotContain(BeatLoop.Running, l => l.Owner == card);
    });

    [Fact]
    public void MotionOffSnapsAndGentleVisualsLengthensRiseFloor() => Run((v, w, _, clock) =>
    {
        var (card, rim, hint, scale, slide, onCard) = Parts(v, w);
        CoreSettings.Current.MotionLevel = MotionLevel.Off;
        Move(w, onCard);
        Assert.Equal(1.02, scale.ScaleX, 3); Assert.Equal(1.0, rim.Opacity, 3);
        Assert.True(hint.IsVisible); Assert.Equal(1.0, hint.Opacity, 3); Assert.Equal(0.0, slide.X, 3);
        Assert.DoesNotContain(BeatLoop.Running, l => l.Owner == card);

        Move(w, new Point(5, 5));
        Assert.Equal(1.0, scale.ScaleX, 3); Assert.Equal(0.0, rim.Opacity, 3); Assert.False(hint.IsVisible);

        (CoreSettings.Current.MotionLevel, CoreSettings.Current.GentleVisuals) = (MotionLevel.Full, true);
        Move(w, onCard);
        clock.StepMs(150);
        Assert.Equal(0.5, rim.Opacity, 3); Assert.Equal(0.875, hint.Opacity, 3);
        Assert.Contains(BeatLoop.Running, l => l.Owner == card);
        clock.StepMs(150);
        Assert.Equal(1.0, rim.Opacity, 3); Assert.Equal(1.0, hint.Opacity, 3);
        Assert.DoesNotContain(BeatLoop.Running, l => l.Owner == card);
    });

    [Fact]
    public void NonNavigableOrCompletedWeeklySuppressesHoverAndClearsActiveHover() => Run((v, w, quests, _) =>
    {
        var (card, rim, hint, scale, _, onCard) = Parts(v, w);
        quests.Progress.WeeklyQuest = new ActiveQuest("streak_keeper_w");
        v.RefreshQuestUI(); Move(w, onCard);
        Assert.Equal(1.0, scale.ScaleX, 3); Assert.Equal(0.0, rim.Opacity, 3); Assert.False(hint.IsVisible);

        CoreSettings.Current.MotionLevel = MotionLevel.Off;
        quests.Progress.WeeklyQuest = new ActiveQuest("flash_monsoon_w");
        v.RefreshQuestUI();
        Assert.Equal(1.02, scale.ScaleX, 3); Assert.Equal(1.0, rim.Opacity, 3); Assert.True(hint.IsVisible);

        quests.Progress.WeeklyQuest.IsCompleted = true;
        v.RefreshQuestUI();
        Assert.Equal(1.0, scale.ScaleX, 3); Assert.Equal(0.0, rim.Opacity, 3); Assert.False(hint.IsVisible);

        CoreSettings.Current.MotionLevel = MotionLevel.Full;
        quests.Progress.WeeklyQuest = new ActiveQuest("flash_monsoon_w");
        v.RefreshQuestUI();
        Assert.Contains(BeatLoop.Running, l => l.Owner == card);
        w.Content = null; Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(BeatLoop.Running, l => l.Owner == card);
    });
}
