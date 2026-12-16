using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Services.Arcademy;
using Newtonsoft.Json.Linq;
using Xunit;
namespace CCP.Avalonia.Tests;
public sealed partial class GameWindowTests
{
    [Fact]
    public void Arcademy_BootPanicCannotBeLost() => Run((_, _) =>
    {
        var w = new GameWindow(GameWindow.ArcademySpec);
        try { w.Show(); Assert.False(w.IsReady); Assert.True(GameWindow.HandleArcademyPanic(DateTime.Now)); Assert.Null(GameWindow.OpenForTests("arcademy")); }
        finally { w.Close(); }
    });
    [Fact]
    public void Arcademy_OtherWindowCloseKeepsBothSyncStores() => Run((_, _) =>
    {
        var w = new GameWindow(GameWindow.ArcademySpec); var other = new GameWindow(GameWindow.Games["breakoutdemo"]);
        var cards = typeof(ArcademySyncService).GetField("_store", BindingFlags.NonPublic | BindingFlags.Static)!;
        var wallet = typeof(ArcademyWalletSyncService).GetField("_store", BindingFlags.NonPublic | BindingFlags.Static)!;
        try
        {
            w.Show(); other.Show(); var expected = cards.GetValue(null);
            Assert.NotNull(expected); Assert.Same(expected, wallet.GetValue(null));
            other.Close(); Assert.Same(expected, cards.GetValue(null)); Assert.Same(expected, wallet.GetValue(null));
        }
        finally { other.Close(); w.Close(); }
    });
    [Fact]
    public void Arcademy_CounterClosesBeforePanicHandoff() => Run((shell, launcher) =>
    {
        var s = CoreSettings.Current; var old = (s.PanicKey, s.PanicKeyEnabled, s.PanicOverridesAll);
        var w = new GameWindow(GameWindow.ArcademySpec); string? reason = null;
        try
        {
            (s.PanicKey, s.PanicKeyEnabled, s.PanicOverridesAll) = ("F8", true, false);
            launcher.Hide(); w.Show(); w.HandleMessage("{\"type\":\"ready\"}");
            var counter = GameWindow.LaunchPrizeCounter(onClosed: r => reason = r);
            Assert.NotNull(counter); shell.HandlePanicKeyPress(DateTime.Now);
            Assert.Null(GameWindow.OpenForTests(GameWindow.PrizeCounterId));
            Assert.Equal("panic", reason); Assert.Same(w, GameWindow.OpenForTests("arcademy"));
        }
        finally { w.Close(); (s.PanicKey, s.PanicKeyEnabled, s.PanicOverridesAll) = old; }
    });
    [Theory]
    [InlineData("samples")]
    [InlineData("settings")]
    [InlineData("browser")]
    public void Arcademy_ExternalSettingsAndBrowserPlaybackAreProjected(string focus) => Run((_, _) =>
    {
        var s = CoreSettings.Current; var old = (s.MasterVolume, s.ArcademyMasterIntensity, s.AudioOnlySession, s.ProtectBrowserVideoPlayback,
            SettingsTabView.InterruptingBrowserMedia, SettingsTabView.RemixMediaTick);
        var w = new GameWindow(GameWindow.ArcademySpec); var frames = new List<JObject>();
        w.Posted += json => frames.Add(JObject.Parse(json));
        try
        {
            s.AudioOnlySession = false; s.ProtectBrowserVideoPlayback = true;
            SettingsTabView.InterruptingBrowserMedia = true; SettingsTabView.RemixMediaTick = System.Diagnostics.Stopwatch.GetTimestamp();
            w.Show(); w.HandleMessage("{\"type\":\"ready\"}");
            if (focus == "samples")
            {
                var init = frames.Single(f => (string?)f["type"] == "init"); Assert.Contains("bell", ((JArray)init["sfxSamples"]!).Values<string>()); return;
            }
            if (focus == "settings")
            {
                s.MasterVolume = 73; s.ArcademyMasterIntensity = .4; Dispatcher.UIThread.RunJobs();
                Assert.Contains(frames, f => (string?)f["key"] == "masterVolume" && (double?)f["value"] == .73);
                Assert.Contains(frames, f => (string?)f["key"] == "masterIntensity" && (double?)f["value"] == .4);
                frames.Clear(); CoreSettings.Service!.RestoreFrom(new ConditioningControlPanel.Models.AppSettings { MasterVolume = 52 }); Dispatcher.UIThread.RunJobs();
                Assert.Contains(frames, f => (string?)f["key"] == "masterVolume" && (double?)f["value"] == .52);
                frames.Clear(); CoreSettings.Current.MasterVolume = 61; Dispatcher.UIThread.RunJobs();
                Assert.Contains(frames, f => (string?)f["key"] == "masterVolume" && (double?)f["value"] == .61); return;
            }
            Assert.Contains(frames, f => (string?)f["type"] == "suspend" && (bool?)f["on"] == true && (string?)f["reason"] == "video");
            Assert.True(w.ArcademyWatchRunning);
            SettingsTabView.InterruptingBrowserMedia = false; w.ArcademyPushSuspension();
            Assert.Contains(frames, f => (string?)f["type"] == "suspend" && (bool?)f["on"] == false);
            SettingsTabView.InterruptingBrowserMedia = true; SettingsTabView.RemixMediaTick = System.Diagnostics.Stopwatch.GetTimestamp(); w.ArcademyPushSuspension();
            Assert.True(frames.Count(f => (string?)f["type"] == "suspend" && (bool?)f["on"] == true) >= 2);
            frames.Clear(); Assert.True(GameWindow.HandleArcademyPanic(DateTime.Now)); w.HandleMessage("{\"type\":\"resume-request\",\"reason\":\"panic\"}"); Assert.DoesNotContain(frames, f => (string?)f["type"] == "suspend" && (bool?)f["on"] == false);
            SettingsTabView.InterruptingBrowserMedia = false; w.HandleMessage("{\"type\":\"resume-request\",\"reason\":\"panic\"}"); Assert.Contains(frames, f => (string?)f["type"] == "suspend" && (bool?)f["on"] == false);
            frames.Clear(); SettingsTabView.InterruptingBrowserMedia = true; w.ArcademyPushSuspension(); Assert.Contains(frames, f => (string?)f["type"] == "suspend" && (bool?)f["on"] == true);
            frames.Clear(); s.AudioOnlySession = true; SettingsTabView.InterruptingBrowserMedia = false; Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(frames, f => (string?)f["type"] == "suspend" && (bool?)f["on"] == false);
            s.AudioOnlySession = false; Dispatcher.UIThread.RunJobs(); Assert.Contains(frames, f => (string?)f["type"] == "suspend" && (bool?)f["on"] == false);
        }
        finally { w.Close(); (s.MasterVolume, s.ArcademyMasterIntensity, s.AudioOnlySession, s.ProtectBrowserVideoPlayback,
            SettingsTabView.InterruptingBrowserMedia, SettingsTabView.RemixMediaTick) = old; }
    });
}
