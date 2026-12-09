using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Run cues and the Free Desktop soften that WPF 7.4.5 ChaosModeService has and the walk found missing.</summary>
public sealed class ChaosRunCueParityTests
{
    private static void Setup()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static ChaosRunConfig Cfg() => new() { DurationSec = 60, WaveCount = 3, BoonDraftEnabled = false };

    private static void WithCues(Action<List<(string Key, float Volume)>> body)
    {
        var saved = ChaosRunHost.RunCue;
        var cues = new List<(string, float)>();
        ChaosRunHost.RunCue = (k, v) => cues.Add((k, v));
        try { body(cues); }
        finally { ChaosRunHost.ForceShutdown(); ChaosRunHost.RunCue = saved; ChaosRunHost.StoryModeEnabled = false; }
    }

    // WPF ChaosModeService.cs:324-326 and :345.
    [Fact]
    public async Task Start_plays_the_fall_in_once_and_free_desktop_softens() => await AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        WithCues(cues =>
        {
            ChaosRunHost.StartRun(Cfg());
            Assert.Contains(("fall_in", 0.28f), cues);
            Assert.Equal(ChaosPlayMode.FreeDesktop, ChaosRunHost.State!.Config.PlayMode);
            Assert.True(ChaosRunHost.State.Config.AmbientMode);
            ChaosRunHost.ForceShutdown();
            cues.Clear();
            ChaosRunHost.StartRun(Cfg(), isRestart: true);
            Assert.DoesNotContain(cues, c => c.Key == "fall_in");
            ChaosRunHost.ForceShutdown();
            // Story (off in 7.4.5, tests only) keeps whatever the config said.
            ChaosRunHost.StoryModeEnabled = true;
            ChaosRunHost.SelectedPlayMode = ChaosPlayMode.Story;
            ChaosRunHost.StartRun(Cfg());
            Assert.False(ChaosRunHost.State!.Config.AmbientMode);
            ChaosRunHost.SelectedPlayMode = ChaosPlayMode.FreeDesktop;
        });
        return Task.CompletedTask;
    });

    // WPF ChaosModeService.cs:1080-1088: the Relapse loop lands with the sin cue.
    [Fact]
    public async Task Relapse_plays_the_sin_cue() => await AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        WithCues(cues =>
        {
            ChaosRunHost.StartRun(Cfg());
            ChaosRunHost.Overlay!.FinishCountdown();
            ChaosRunHost.StopTimerForTests();
            ChaosRunHost.State!.RelapseLoopArmed = true;
            ChaosRunHost.State.ElapsedSec = ChaosRunHost.State.RunDurationSec;
            cues.Clear();
            ChaosRunHost.Tick();
            Assert.Contains(("sin_accept", 0.6f), cues);
        });
        return Task.CompletedTask;
    });

    // WPF ChaosModeService.cs:2321-2334: one stinger per payload family, after the heavy gate.
    [Theory]
    [InlineData("braindrain", "fx_drain")]
    [InlineData("bambifreeze", "fx_freeze")]
    [InlineData("htlink", "fx_rain_start")]
    [InlineData("flash", "")]
    [InlineData("video", "")]
    public void Stinger_follows_the_variant(string variant, string cue) => Assert.Equal(cue, ChaosRunHost.StingerForVariant(variant));

    [Fact]
    public async Task Brain_drain_detonation_plays_its_stinger() => await AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var firer = EffectPayload.Firer;
        WithCues(cues =>
        {
            try
            {
                EffectPayload.Firer = _ => { };
                ChaosRunHost.StartRun(Cfg());
                ChaosRunHost.Overlay!.FinishCountdown();
                ChaosRunHost.StopTimerForTests();
                cues.Clear();
                ChaosRunHost.FirePayloadForDetonation(new EffectBubbleSpec { VariantId = "braindrain", Payload = new BrainDrainMeltPayload() });
                Assert.Contains(("fx_drain", 0.45f), cues);
            }
            finally { EffectPayload.Firer = firer; }
        });
        return Task.CompletedTask;
    });

    // WPF ChaosModeService.cs:2438-2456: the maxed Blindfold beats once the nearest fuse is under 4 s, quicker as it closes.
    [Fact]
    public async Task Maxed_blindfold_heartbeat_tracks_the_nearest_fuse() => await AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var saved = ChaosRunHost.HeartbeatCue;
        var beats = new List<(string, float)>();
        WithCues(_ =>
        {
            try
            {
                ChaosRunHost.HeartbeatCue = (n, v) => beats.Add((n, v));
                ChaosRunHost.StartRun(Cfg());
                ChaosRunHost.Overlay!.FinishCountdown();
                ChaosRunHost.StopTimerForTests();
                var b = BubbleOverlay.SpawnChaos(new EffectBubbleSpec { IsLive = true, FuseMs = 10000, SizePx = 200, Payload = new FlashPayload() });
                ChaosRunHost.TickBlindfoldHeartbeat(0.25);
                Assert.Empty(beats);   // not maxed
                ChaosRunHost.State!.MaxedBoons.Add("blindfold");
                ChaosRunHost.TickBlindfoldHeartbeat(0.25);
                Assert.Empty(beats);   // 10 s out
                Assert.Equal(10.0, ChaosRunHost.MinChaosFuseSec()!.Value, 3);
                b.FuseRemainingMs = 2000;
                ChaosRunHost.TickBlindfoldHeartbeat(0.25);
                Assert.Equal(("heartbeat", 0.5f), Assert.Single(beats));
                ChaosRunHost.TickBlindfoldHeartbeat(0.25);   // 2 s out waits 0.5 s
                Assert.Single(beats);
                ChaosRunHost.TickBlindfoldHeartbeat(0.25);
                Assert.Equal(2, beats.Count);
            }
            finally { ChaosRunHost.HeartbeatCue = saved; }
        });
        return Task.CompletedTask;
    });
}
