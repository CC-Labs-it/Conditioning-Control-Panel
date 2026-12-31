using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.EmiDesk;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>Runs alone: the card is measured against the shell after RunJobs, and a test body another class queued on the
/// shared UI thread can switch the shell tab in that gap (CI: TranslatePoint returned null, the card left the tree).</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class QuestSfxTests
{
    [Fact]
    public void LevelFollowsMasterVolumeAndHalvesDuringSession()
    {
        Assert.Equal(0f, QuestSfx.Level(0, sessionRunning: false));
        Assert.Equal(0f, QuestSfx.Level(-5, sessionRunning: false));
        Assert.Equal(QuestSfx.OpenScale, QuestSfx.Level(100, sessionRunning: false), 4);
        Assert.Equal(QuestSfx.OpenScale * 0.5f, QuestSfx.Level(50, sessionRunning: false), 4);
        Assert.Equal(QuestSfx.OpenScale * 0.5f, QuestSfx.Level(100, sessionRunning: true), 4);
        Assert.Equal(QuestSfx.OpenScale, QuestSfx.Level(250, sessionRunning: false), 4);
        // Quieter than the launcher click (0.16) and the friends drawer click (0.12).
        Assert.True(QuestSfx.OpenScale <= 0.12f);
    }

    [Fact]
    public void OpenCueResolvesShippedAsset()
    {
        var path = ContentLocator.Resolve(Path.Combine("Resources", "sounds",
            QuestSfx.OpenCue.Replace('/', Path.DirectorySeparatorChar)));
        Assert.True(File.Exists(path), $"{QuestSfx.OpenCue} missing at {path}");
    }

    [Theory]
    [InlineData("suppressed")]
    [InlineData("video")]
    [InlineData("hold")]
    [InlineData("muted")]
    [InlineData("missing")]
    public void OpenRespectsAudioGatesAndSessionDucking(string condition)
    {
        var (audio, art, suppressed, session, video, volume) = (
            CoreAudio.PlayOneShotProvider, CoreModArt.AudioOverridePathProvider,
            CoreAudio.IsOutputSuppressedProvider, CoreSession.IsSessionRunningProvider,
            CoreEngine.Video, CoreSettings.ServiceProvider);
        var settingsDir = Directory.CreateTempSubdirectory("ccp-quest-sfx-gate-").FullName;
        var settings = new SettingsService(Path.Combine(settingsDir, "settings.json"));
        var engine = EmiLineEngine.Instance;
        var heldBy = typeof(EmiLineEngine).GetField("_heldBy", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var holdUntil = typeof(EmiLineEngine).GetField("_holdUntilUtc", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var (oldHeldBy, oldHoldUntil) = (heldBy.GetValue(engine), holdUntil.GetValue(engine));
        var scheduler = new MandatoryVideoScheduler(new SilentHost());
        var playing = typeof(MandatoryVideoScheduler).GetField("_playing", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var path = Path.GetTempFileName();
        var missingPath = path + ".missing";
        var played = new List<(string Path, float Volume, string Tag)>();
        bool blocked = true;
        bool running = false;

        void ApplyState()
        {
            settings.Current.MasterVolume = blocked && condition == "muted" ? 0 : 50;
            playing.SetValue(scheduler, blocked && condition == "video");
            heldBy.SetValue(engine, blocked && condition == "hold" ? "quest-sfx-test" : null);
            holdUntil.SetValue(engine, DateTime.MinValue);
            CoreModArt.AudioOverridePathProvider = _ => blocked && condition == "missing" ? missingPath : path;
        }

        try
        {
            CoreAudio.PlayOneShotProvider = (p, vol, tag, _, _) => played.Add((p, vol, tag));
            CoreAudio.IsOutputSuppressedProvider = () => blocked && condition == "suppressed";
            CoreSession.IsSessionRunningProvider = () => running;
            CoreEngine.Video = scheduler;
            CoreSettings.ServiceProvider = () => settings;

            ApplyState();
            QuestSfx.Open();
            Assert.Empty(played);

            blocked = false;
            ApplyState();
            QuestSfx.Open();
            var shot = Assert.Single(played);
            Assert.Equal(path, shot.Path);
            Assert.Equal("quest-open", shot.Tag);
            Assert.Equal(QuestSfx.Level(50, sessionRunning: false), shot.Volume, 4);

            played.Clear();
            running = true;
            QuestSfx.Open();
            var sessionShot = Assert.Single(played);
            Assert.Equal("quest-open", sessionShot.Tag);
            Assert.Equal(QuestSfx.Level(50, sessionRunning: true), sessionShot.Volume, 4);
        }
        finally
        {
            (CoreAudio.PlayOneShotProvider, CoreModArt.AudioOverridePathProvider,
                CoreAudio.IsOutputSuppressedProvider, CoreSession.IsSessionRunningProvider,
                CoreEngine.Video, CoreSettings.ServiceProvider) = (audio, art, suppressed, session, video, volume);
            heldBy.SetValue(engine, oldHeldBy);
            holdUntil.SetValue(engine, oldHoldUntil);
            File.Delete(path);
            try { Directory.Delete(settingsDir, true); } catch { }
        }
    }

    [Fact]
    public void DailyAndWeeklyCardsClickBeforeNavigating() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();

        var (oldSettings, oldQuests, oldAudio, oldArt, oldSuppressed, oldSession, oldVideo) = (
            CoreSettings.ServiceProvider, AvApp.Quests, CoreAudio.PlayOneShotProvider,
            CoreModArt.AudioOverridePathProvider, CoreAudio.IsOutputSuppressedProvider,
            CoreSession.IsSessionRunningProvider, CoreEngine.Video);
        var dir = Directory.CreateTempSubdirectory("ccp-quest-sfx-").FullName;
        var settings = new SettingsService(Path.Combine(dir, "settings.json"));
        CoreSettings.ServiceProvider = () => settings;
        (settings.Current.Welcomed, settings.Current.HasAcceptedAgeVerification, settings.Current.WhatMovedCardShown,
            settings.Current.AvatarEnabled, settings.Current.MasterVolume) = (true, true, 1, false, 80);
        // An empty library on a calm launch opens the assets nudge (WPF 7.4.5), whose cards walk the panel to Assets.
        settings.Current.AssetsNudgeShown = settings.Current.FirstRunAssetsPromptShown = true;

        var soundFile = Path.Combine(dir, "click.mp3");
        File.WriteAllBytes(soundFile, new byte[] { 0x00 });
        using var quests = new QuestService(null, dir);
        quests.Progress.DailyQuests = new List<ActiveQuest> { new("pop_parade_d") };
        quests.Progress.WeeklyQuest = new ActiveQuest("weekly_devotion_w");
        AvApp.Quests = quests;

        var clicks = new List<(string Tag, float Volume, string TabAtClick)>();
        var shell = new MainShellWindow { Width = 1600, Height = 1400 };
        try
        {
            CoreAudio.PlayOneShotProvider = (_, vol, tag, _, _) => clicks.Add((tag, vol, shell.CurrentTab));
            CoreModArt.AudioOverridePathProvider = _ => soundFile;
            CoreAudio.IsOutputSuppressedProvider = () => false;
            CoreSession.IsSessionRunningProvider = () => false;
            CoreEngine.Video = null;

            shell.Show(); shell.Activate(); shell.ShowTab("quests");
            Dispatcher.UIThread.RunJobs(); shell.CompleteTabTransition(); shell.UpdateLayout();
            var view = shell.Named<QuestsTabView>("QuestsTab")!;
            view.RefreshQuestUI();
            view.FindControl<Border>("QuestsLoginOverlay")!.IsVisible = false;
            shell.UpdateLayout(); HeadlessRendering.RenderLiveTree(shell);

            var daily = view.FindControl<Control>("DailyCard0")!;
            var dailyAt = daily.TranslatePoint(new Point(daily.Bounds.Width / 2, 30), shell)!.Value;
            var outside = new Point(5, 5);
            // Drag-in from outside must not click or navigate.
            shell.MouseMove(outside); shell.MouseDown(outside, MouseButton.Left);
            shell.MouseMove(dailyAt); shell.MouseUp(dailyAt, MouseButton.Left);
            Assert.Empty(clicks);
            Assert.Equal("quests", shell.CurrentTab);

            // Daily card click sounds before switching away from quests.
            shell.MouseMove(dailyAt); shell.MouseDown(dailyAt, MouseButton.Left); shell.MouseUp(dailyAt, MouseButton.Left);
            var dailyClick = Assert.Single(clicks);
            Assert.Equal("quest-open", dailyClick.Tag);
            Assert.Equal("quests", dailyClick.TabAtClick);
            Assert.Equal(QuestSfx.Level(80, sessionRunning: false), dailyClick.Volume, 4);
            Assert.Equal("studio", shell.CurrentTab);

            // Return to quests and click the weekly card.
            clicks.Clear();
            shell.ShowTab("quests");
            Dispatcher.UIThread.RunJobs(); shell.CompleteTabTransition(); shell.UpdateLayout();
            HeadlessRendering.RenderLiveTree(shell);
            var weekly = view.FindControl<Control>("WeeklyQuestCard")!;
            var weeklyAt = weekly.TranslatePoint(new Point(weekly.Bounds.Width / 2, 30), shell)!.Value;
            Assert.Contains(shell.GetVisualsAt(weeklyAt), v => v == weekly || weekly.IsVisualAncestorOf(v));
            shell.MouseMove(weeklyAt); shell.MouseDown(weeklyAt, MouseButton.Left); shell.MouseUp(weeklyAt, MouseButton.Left);
            var weeklyClick = Assert.Single(clicks);
            Assert.Equal("quest-open", weeklyClick.Tag);
            Assert.Equal("quests", weeklyClick.TabAtClick);
            Assert.Equal("presets", shell.CurrentTab);
        }
        finally
        {
            shell.Close(); Dispatcher.UIThread.RunJobs();
            (CoreSettings.ServiceProvider, AvApp.Quests, CoreAudio.PlayOneShotProvider,
                CoreModArt.AudioOverridePathProvider, CoreAudio.IsOutputSuppressedProvider,
                CoreSession.IsSessionRunningProvider, CoreEngine.Video) =
                (oldSettings, oldQuests, oldAudio, oldArt, oldSuppressed, oldSession, oldVideo);
            try { Directory.Delete(dir, true); } catch { }
        }
    });

    private sealed class SilentHost : IMandatoryVideoHost
    {
        public int FloatingLimit => 1;
        public int FloatingUp => 0;
        public void Show(string path, bool strict) { }
        public double CloseAll() => 0;
        public void ShowMessage(AttentionVerdict verdict, int ms, Action then) => then();
    }
}
