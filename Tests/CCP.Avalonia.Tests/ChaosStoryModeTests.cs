using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>DtRH Story mode on this head, as WPF 7.4.5 wires it (App.xaml.cs:509-513, ChaosModeService.cs:316-318, :516,
/// :527, :1569, :1626, :2051, :2135, :3120, ChaosHubWindow.xaml.cs:87-106, ChaosStoryCards.cs). The master switch ships
/// off on both heads, so a run is Free Desktop and the Madam stays silent; with it on every run moment reaches the
/// director, the opening descents stay quiet, and a story card holds the field until it closes. These tests never build
/// the hub window (it starts the menu music).</summary>
public sealed class ChaosStoryModeTests
{
    private static void Setup()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static void FreshMeta()
    {
        for (int s = 1; s <= 3; s++) ChaosMetaStore.Delete(s);
        ChaosMeta.Init();
    }

    /// <summary>One interrupting line per trigger, so the 3.5 s narrator gap never hides a moment.</summary>
    private static readonly string[] Triggers = { "run_start", "zone_border", "first_bare_deto", "brink_defuse", "sin_accepted" };
    /// <summary>The overlay's tween clock is a DispatcherTimer that never ticks under the headless test
    /// dispatcher, so a test steps the card's fade itself.</summary>
    private static void StepTweens(ChaosOverlayWindow w, double ms) =>
        typeof(ChaosOverlayWindow).GetMethod("StepTweens", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(w, new object[] { ms });

    private static IReadOnlyList<ChaosNarrativeCue> EveryMoment() => Triggers.Select(t => new ChaosNarrativeCue
    {
        Id = "test." + t, Trigger = t, Band = ChaosBand.Story, Mode = ChaosLineMode.Pooled,
        Register = t == "zone_border" ? ChaosRegister.DescentHigh : ChaosRegister.DescentHigh, AudioKey = "", Text = t,
    }).ToList();

    private sealed record Heard(List<string> Spoken, List<ChaosConversation> Cards);

    private static Task WithStory(bool storyOn, int runsCompleted, Action<Heard> body, bool drafts = false, int waves = 3) =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            Setup(); FreshMeta();
            var s = CoreSettings.Current;
            var saved = (s.NarrativeModeEnabled, s.BackdropEnabled, ChaosRunHost.StoryModeEnabled, ChaosRunHost.SelectedPlayMode,
                ChaosNarrativeDirector.CatalogOverride, EffectPayload.Firer);
            var heard = new Heard(new(), new());
            try
            {
                ChaosStoryCards.WireDirector();
                ChaosNarrativeDirector.OnSpeak = (cue, _) => heard.Spoken.Add(cue.Trigger);
                ChaosNarrativeDirector.OnPlayConversation = c => heard.Cards.Add(c);
                ChaosNarrativeDirector.CatalogOverride = EveryMoment();
                ChaosNarrativeDirector.Reset();
                EffectPayload.Firer = null;
                (s.NarrativeModeEnabled, s.BackdropEnabled) = (true, false);
                ChaosRunHost.StoryModeEnabled = storyOn;
                ChaosRunHost.SelectedPlayMode = ChaosPlayMode.Story;
                ChaosMeta.State.RunsCompleted = runsCompleted;
                ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = waves, BoonDraftEnabled = drafts, PlayMode = ChaosPlayMode.Story });
                ChaosRunHost.Overlay!.FinishCountdown();
                ChaosRunHost.StopTimerForTests();
                body(heard);
            }
            finally
            {
                ChaosRunHost.ForceShutdown();
                (s.NarrativeModeEnabled, s.BackdropEnabled, ChaosRunHost.StoryModeEnabled, ChaosRunHost.SelectedPlayMode,
                    ChaosNarrativeDirector.CatalogOverride, EffectPayload.Firer) = saved;
                ChaosStoryCards.WireDirector();
                ChaosNarrativeDirector.Reset();
                BubbleOverlay.Field.Clock = () => DateTime.UtcNow;
                FreshMeta();
            }
            return Task.CompletedTask;
        });

    private static AmbientBubble Live() => new()
        { Spec = new EffectBubbleSpec { VariantId = "pink", IsLive = true, FuseMs = 5000, SizePx = 200, Payload = new FlashPayload() } };

    [Fact]
    public Task Story_ships_off_as_in_wpf_745_so_a_run_is_free_desktop_and_the_madam_is_silent() => WithStory(false, 10, heard =>
    {
        Assert.Equal(ChaosPlayMode.FreeDesktop, ChaosRunHost.ActiveMode);   // the hub's Story tag never wins
        Assert.Equal(ChaosPlayMode.FreeDesktop, ChaosRunHost.State!.Config.PlayMode);
        var state = ChaosRunHost.State!;
        state.Shields = 0; state.CollarSaves = 0;
        ChaosRunHost.OnDetonated(Live());
        Assert.Empty(heard.Spoken);
        Assert.Empty(heard.Cards);
    });

    [Fact]
    public Task With_story_on_the_run_start_brink_and_first_bare_detonation_reach_the_madam() => WithStory(true, 4, heard =>
    {
        Assert.Equal(ChaosPlayMode.Story, ChaosRunHost.ActiveMode);
        Assert.Equal(new[] { "run_start" }, heard.Spoken);
        heard.Spoken.Clear();

        var calm = Live(); calm.FuseRemainingMs = 3000;
        ChaosRunHost.OnDefused(calm);
        Assert.Empty(heard.Spoken);   // 3 s of fuse is no brink
        var brink = Live(); brink.FuseRemainingMs = 500;
        ChaosRunHost.OnDefused(brink);
        Assert.Equal(new[] { "brink_defuse" }, heard.Spoken);
        heard.Spoken.Clear();

        var state = ChaosRunHost.State!;
        state.Shields = 1; state.CollarSaves = 0;
        ChaosRunHost.OnDetonated(Live());   // absorbed by a shield: not bare
        Assert.Empty(heard.Spoken);
        ChaosRunHost.OnDetonated(Live());
        ChaosRunHost.OnDetonated(Live());   // only the first bare one of the run
        Assert.Equal(new[] { "first_bare_deto" }, heard.Spoken);
    });

    [Fact]
    public Task The_opening_four_descents_keep_the_madam_quiet() => WithStory(true, 3, heard =>
    {
        Assert.True(ChaosRunHost.IsScripting);
        var state = ChaosRunHost.State!;
        state.Shields = 0; state.CollarSaves = 0;
        ChaosRunHost.OnDetonated(Live());
        Assert.Empty(heard.Spoken);
    });

    [Fact]
    public Task An_accepted_sin_at_the_draft_reaches_the_madam() => WithStory(true, 4, heard =>
    {
        heard.Spoken.Clear();
        for (int i = 0; i < 80 && ChaosRunHost.IsDescending && !heard.Spoken.Any(); i++) ChaosRunHost.Tick();
        var sin = ChaosBoonPool.All.First(b => b.IsCurse);
        ChaosRunHost.ChooseBoon(sin);
        Assert.Contains("sin_accepted", heard.Spoken);
        Assert.Contains(sin.Id, ChaosRunHost.State!.ActiveCurses.Select(b => b.Id));
    }, drafts: true);

    [Fact]
    public Task A_wave_that_crosses_into_depth_two_marks_the_zone_border() => WithStory(true, 4, heard =>
    {
        heard.Spoken.Clear();
        for (int i = 0; i < 400 && ChaosRunHost.State!.ActIndex < 2; i++) ChaosRunHost.Tick();
        Assert.Equal(2, ChaosRunHost.State!.ActIndex);
        Assert.Contains("zone_border", heard.Spoken);
    }, waves: ChaosRunEngine.WAVES_PER_ACT + 1);

    [Fact]
    public Task A_story_card_in_a_run_holds_the_field_until_it_closes() => WithStory(true, 4, _ =>
    {
        ChaosRunHost.PlayStoryCard(new ChaosConversation
        {
            Id = "test.card",
            Lines = { new ChaosConversationLine { Text = "There's no floor here." } },
        });
        Assert.True(ChaosRunHost.IsCardPaused);
        var overlay = ChaosRunHost.Overlay!;
        Assert.Equal("There's no floor here.", overlay.FindControl<TextBlock>("StoryText")!.Text);
        typeof(ChaosOverlayWindow).GetMethod("AdvanceStory", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(overlay, null);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (ChaosRunHost.IsCardPaused && DateTime.UtcNow < deadline) { StepTweens(overlay, 50); Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Assert.False(ChaosRunHost.IsCardPaused);   // the fade finished and the field resumed
    });

    [Fact]
    public Task A_card_over_a_held_field_leaves_the_hold_to_its_owner() => WithStory(true, 4, _ =>
    {
        ChaosRunHost.ToggleManualPause();
        Assert.True(ChaosRunHost.IsManuallyPaused);
        ChaosRunHost.PlayStoryCard(new ChaosConversation { Id = "test.card", Lines = { new ChaosConversationLine { Text = "x" } } });
        Assert.False(ChaosRunHost.IsCardPaused);
        Assert.True(ChaosRunHost.IsManuallyPaused);
    });

    [Fact]
    public Task The_director_routes_cards_to_the_live_run_and_the_voice_to_the_recorded_narrator() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        ChaosStoryCards.WireDirector();
        Assert.Equal(ChaosNarrator.Speak, ChaosNarrativeDirector.OnSpeak);
        Assert.Equal(ChaosStoryCards.Play, ChaosNarrativeDirector.OnPlayConversation);
        Assert.Equal(ChaosNarrator.Reset, ChaosNarrativeHooks.OnResetNarrator);
        ChaosRunHost.ActiveMode = ChaosPlayMode.FreeDesktop;
        try { Assert.Equal(ChaosPlayMode.FreeDesktop, ChaosNarrativeDirector.ActiveMode!()); }
        finally { ChaosRunHost.ActiveMode = ChaosPlayMode.Story; }
        // A line with no recorded clip resolves to nothing, so it stays silent (text only).
        Assert.Null(ChaosNarrator.ResolveAudio("madam_no_such_clip"));
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_hub_card_without_a_run_opens_its_own_overlay_and_closes_it_when_done() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        Assert.False(ChaosRunHost.IsActive);
        ChaosStoryCards.Play(new ChaosConversation { Id = "test.hub", Lines = { new ChaosConversationLine { Text = "You always do." } } });
        Dispatcher.UIThread.RunJobs();
        var win = ChaosStoryCards.Standalone;
        Assert.NotNull(win);
        try
        {
            Assert.True(win!.IsVisible);
            Assert.Equal("You always do.", win.FindControl<TextBlock>("StoryText")!.Text);
            typeof(ChaosOverlayWindow).GetMethod("AdvanceStory", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(win, null);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (ChaosStoryCards.Standalone != null && DateTime.UtcNow < deadline) { StepTweens(win, 50); Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
            Assert.Null(ChaosStoryCards.Standalone);
            Assert.False(win.IsVisible);
        }
        finally { win?.Close(); }
        return Task.CompletedTask;
    });
}
