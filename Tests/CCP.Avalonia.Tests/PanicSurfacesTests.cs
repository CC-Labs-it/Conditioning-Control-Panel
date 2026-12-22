using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>P06 made structural: every panic route stops the same registry, and every type that starts a
/// capture, a player or a host is in that registry (or allowlisted with the reason it needs no entry).</summary>
public sealed class PanicSurfacesTests
{
    internal sealed class CountHost : ConditioningControlPanel.Services.IBubbleCountHost
    {
        public Action<bool>? Done;
        public double LastVideoDurationSeconds => 60;
        public void Show(string path, int difficulty, bool strict, Action<bool> done) => Done = done;
        public void ShowMessage(string text, int ms, Action then) { }
        public void CloseAll() { }
    }

    [Fact]
    public void EnginePanicSuppressesLateBubbleCountResults() => AvaloniaTestDispatcher.Run(() =>
    {
        var clock = new BubbleCountQueueTests.Clock(); var host = new CountHost();
        var previous = CoreEngine.BubbleCount;
        using var game = new ConditioningControlPanel.Services.BubbleCountScheduler(host, clock, () => new[] { "/test.mp4" });
        int events = 0; game.GameCompleted += () => events++; game.GameFailed += () => events++;
        CoreEngine.BubbleCount = game;
        try
        {
            game.Trigger(true); clock.Advance(ConditioningControlPanel.Services.BubbleCountScheduler.LeadIn);
            Assert.NotNull(host.Done);
            PanicSurfaces.All.Single(s => s.Id == "engine").Stop(null!);
            host.Done!(true); host.Done!(false);
            Assert.False(game.IsBusy); Assert.Equal(0, events);
        }
        finally { game.ForceCleanup(); CoreEngine.BubbleCount = previous; }
    });

    [Fact]
    public void Remote_haptics_panic_surface_invalidates_pending_remote_commands()
    {
        var generation = ConditioningControlPanel.Services.RemoteCommands.PanicGeneration;
        PanicSurfaces.All.Single(s => s.Id == "remote-haptics").Stop(null);
        Assert.NotEqual(generation, ConditioningControlPanel.Services.RemoteCommands.PanicGeneration);
    }

    [Fact]
    public void Bubble_surface_clears_variant_bubbles_on_panic() => AvaloniaTestDispatcher.Run(() =>
    {
        var overlay = typeof(ConditioningControlPanel.Avalonia.Views.Overlays.BubbleOverlay);
        var field = ConditioningControlPanel.Avalonia.Views.Overlays.BubbleOverlay.Field;
        var faces = ConditioningControlPanel.Avalonia.Views.Overlays.BubbleOverlay.TeaseFaces;
        // Stop on an idle overlay only clears these; a live overlay belongs to another test.
        Assert.Equal(0, ConditioningControlPanel.Avalonia.Views.Overlays.BubbleOverlay.WindowCount);
        var lists = new[] { "ChaosRipples", "ChaosResidues" }
            .Select(n => (System.Collections.IList)overlay.GetField(n, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!)
            .Select(l => (List: l, Items: l.Cast<object>().ToArray())).ToArray();
        var (savedBubbles, savedFaces) = (field.Bubbles.ToArray(), faces.ToArray());
        faces.Clear();   // held aside so Stop's prune cannot dispose their frames
        field.Bubbles.Clear();
        field.Bubbles.Add(new ConditioningControlPanel.Services.AmbientBubble
        {
            Spec = new ConditioningControlPanel.Services.Chaos.EffectBubbleSpec { VariantId = "pink" }
        });
        try
        {
            PanicSurfaces.All.Single(s => s.Id == "bubble-host").Stop(null!);
            Assert.Empty(field.Bubbles);
        }
        finally
        {
            field.Bubbles.Clear();
            field.Bubbles.AddRange(savedBubbles);
            foreach (var (key, value) in savedFaces) faces[key] = value;
            foreach (var (list, items) in lists) { list.Clear(); foreach (var item in items) list.Add(item); }
        }
    });

    /// <summary>Every Lights Down dim window is gone before the engine stops (folded from #5343): the dim
    /// never outlives the video it sits under on a panic.</summary>
    [Fact]
    public void StopAllClosesEveryLightsDownWindowBeforeEngine() => AvaloniaTestDispatcher.Run(() =>
    {
        var video = new global::Avalonia.Controls.Window();
        var prev = PanicSurfaces.All;
        var lights = prev.Single(s => s.Id == "lights-down");
        var engine = prev.Single(s => s.Id == "engine");
        try
        {
            Assert.Contains("lights-down", engine.After!);
            for (var i = 0; i < 2; i++)
                Assert.True(ConditioningControlPanel.Avalonia.Views.Overlays.LightsDownOverlay.TryOpen(video,
                    new PixelRect(0, 0, 100, 100), 1, _ => true, _ => true, _ => true, (_, _) => true));
            var countAtEngine = -1;
            PanicSurfaces.All = new[] { lights, new PanicSurfaces.Surface("engine", _ =>
                countAtEngine = ConditioningControlPanel.Avalonia.Views.Overlays.LightsDownOverlay.Count) };
            PanicSurfaces.StopAll("test", aftermathArmed: true);
            Assert.Equal(0, countAtEngine);
            Assert.Equal(0, ConditioningControlPanel.Avalonia.Views.Overlays.LightsDownOverlay.Count);
        }
        finally
        {
            PanicSurfaces.All = prev;
            ConditioningControlPanel.Avalonia.Views.Overlays.LightsDownOverlay.CloseAll();
            video.Close();
        }
    });

    [Fact]
    public void EachPanicRouteCallsStopAllExactlyOnce() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        var s = CoreSettings.Current;
        var (enabled, key) = (s.PanicKeyEnabled, s.PanicKey);
        (s.PanicKeyEnabled, s.PanicKey) = (true, "F8");
        var prev = PanicSurfaces.All;
        var seen = new List<MainShellWindow?>();
        PanicSurfaces.All = new[] { new PanicSurfaces.Surface("probe", sh => seen.Add(sh)) };
        var shell = new MainShellWindow();
        shell.Show();
        try
        {
            foreach (var (name, panic, owner) in new (string, Action, MainShellWindow?)[]
            {
                ("panic key", () => shell.HandlePanicKeyPress(new DateTime(2026, 1, 1)), shell),
                ("tray", MainShellWindow.StopEverything, MainShellWindow.Current),
                ("voice", shell.VoicePanic, shell),
            })
            {
                seen.Clear();
                panic();
                Assert.True(seen.Count == 1, $"{name} called StopAll {seen.Count} times");
                Assert.Same(owner, seen[0]);
            }
        }
        finally
        {
            PanicSurfaces.All = prev;
            shell.Close();
            (s.PanicKeyEnabled, s.PanicKey) = (enabled, key);
        }
    });

    internal static void EnsureApp()
    {
        if (Application.Current is null)
            // Use the shipped bootstrap, including Inter and AppFonts: the first app setup
            // decides process-wide fonts, including the subliminal card closed by panic.
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .With(new global::Avalonia.Media.FontManagerOptions {
                    DefaultFamilyName = global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Inter,
                    FontFamilyMappings = new System.Collections.Generic.Dictionary<string, global::Avalonia.Media.FontFamily> {
                        ["Segoe UI"] = new(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Inter),
                        ["Segoe UI Black"] = new(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Inter) } })
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    /// <summary>Hard rule 6 with the owner call 2026-10-10 (restack fixkwstop): every "stop everything" route,
    /// the hands-free ones included, switches keyword triggers off through the one <c>keyword-triggers</c> row,
    /// as the panic key's full press does. The 6-blink stop is a recalibration subset otherwise (decision
    /// 2026-10-12). The key's pause, lock-card, palette and grace rungs are partial by design and not listed.</summary>
    [Fact]
    public void EveryStopEverythingRouteReachesTheKeywordTriggerRow() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        var s = CoreSettings.Current;
        var old = (s.PanicKeyEnabled, s.PanicKey, s.BlinkRecalibrateShortcutEnabled, s.StrictLockEnabled);
        (s.PanicKeyEnabled, s.PanicKey, s.BlinkRecalibrateShortcutEnabled, s.StrictLockEnabled) = (true, "F8", true, false);
        var prev = PanicSurfaces.All;
        var stopped = new List<string>();
        PanicSurfaces.All = prev.Select(x => new PanicSurfaces.Surface(x.Id, _ => stopped.Add(x.Id))).ToArray();
        var shell = new MainShellWindow { BlinkRecalOfferForTests = () => System.Threading.Tasks.Task.CompletedTask };
        shell.Show();
        try
        {
            var t = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            foreach (var (name, stop) in new (string, Action)[]
            {
                ("panic key", () => shell.HandlePanicKeyPress(new DateTime(2026, 1, 1))),
                ("tray", MainShellWindow.StopEverything),
                ("voice", shell.VoicePanic),
                ("6-blink", () => { for (var i = 0; i < MainShellWindow.RapidBlinkRecalCount; i++) shell.OnRapidBlink(t = t.AddMilliseconds(500)); }),
            })
            {
                stopped.Clear();
                stop();
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.True(stopped.Contains("keyword-triggers"), $"{name} left keyword triggers on ({stopped.Count} rows stopped)");
            }
        }
        finally
        {
            PanicSurfaces.All = prev;
            shell.Close();
            (s.PanicKeyEnabled, s.PanicKey, s.BlinkRecalibrateShortcutEnabled, s.StrictLockEnabled) = old;
        }
    });

    /// <summary>WPF StopAllRemoteEffects (RemoteControlService.cs:969) calls App.KillAllAudio, which raises
    /// WinterSeason panic and so RadioService.Panic: a remote stop silences the radio.</summary>
    [Fact]
    public Task RemoteStopPassStopsTheRadio() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var prev = PanicSurfaces.All;
        var stopped = new List<string>();
        PanicSurfaces.All = new PanicSurfaces.Surface[] { new("radio", _ => stopped.Add("radio")) };
        try
        {
            var dispatched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ConditioningControlPanel.Avalonia.Platform.RemoteStopPass.Post();
            global::Avalonia.Threading.Dispatcher.UIThread.Post(() => dispatched.SetResult());
            await dispatched.Task;
            Assert.Equal(new[] { "radio" }, stopped);
        }
        finally { PanicSurfaces.All = prev; }
    });

    [Fact]
    public void PanicClosesPinnedHelpAndContinuesAfterHelpFailure() => AvaloniaTestDispatcher.Run(() =>
    {
        var button = new global::Avalonia.Controls.Button { Content = "?", Width = 44, Height = 44 };
        var host = new global::Avalonia.Controls.Window { Width = 200, Height = 200, Content = button };
        var previous = PanicSurfaces.All;
        try
        {
            ConditioningControlPanel.Avalonia.Controls.HelpPopover.Attach(button,
                ConditioningControlPanel.Services.HelpContentService.GetContent("Scheduler"));
            host.Show();
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), host)!.Value;
            host.MouseDown(point, global::Avalonia.Input.MouseButton.Left, global::Avalonia.Input.RawInputModifiers.None);
            host.MouseUp(point, global::Avalonia.Input.MouseButton.Left, global::Avalonia.Input.RawInputModifiers.None);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(ConditioningControlPanel.Avalonia.Controls.HelpPopover.IsOpen(button));
            var help = previous.Single(s => s.Id == "help-popover");
            var later = false;
            PanicSurfaces.All = new[] { help, new PanicSurfaces.Surface("later", _ => later = true) };
            PanicSurfaces.StopAll("test", aftermathArmed: true);
            Assert.False(ConditioningControlPanel.Avalonia.Controls.HelpPopover.IsOpen(button));
            Assert.True(later);
            later = false;
            PanicSurfaces.All = new[] { help with { Stop = _ => throw new InvalidOperationException() },
                new PanicSurfaces.Surface("later", _ => later = true) };
            PanicSurfaces.StopAll("test", aftermathArmed: true);
            Assert.True(later);
        }
        finally
        {
            PanicSurfaces.All = previous;
            ConditioningControlPanel.Avalonia.Controls.HelpPopover.Clear(button);
            host.Close();
        }
    });

    [Fact]
    public void OneFailingStopNeverSkipsTheRest()
    {
        var prev = PanicSurfaces.All;
        var order = new List<string>();
        PanicSurfaces.All = new PanicSurfaces.Surface[]
        {
            new("a", _ => order.Add("a")),
            new("boom", _ => throw new InvalidOperationException()),
            new("b", _ => order.Add("b"), () => throw new InvalidOperationException()),
            new("game", _ => order.Add("game"), () => true),
        };
        try
        {
            Assert.True(PanicSurfaces.AnyOwnsTheScreen());
            PanicSurfaces.StopAll("test");
            Assert.Equal(new[] { "a", "b", "game" }, order);
        }
        finally { PanicSurfaces.All = prev; }
    }

    /// <summary>Surfaces a panic must never lose: the record independent of the registry, so deleting a
    /// registry line fails here. One id per line in the established stop order. Registry <c>After</c> rules and the independent
    /// ordering pairs below retain both lanes' safety contracts.</summary>
    private static readonly string[] SafetyCritical =
    {
        "foreground-grab",
        "vr",   // WPF GameSurfaces "vr": panic stops the headset (lane zvr)
        "scrolller-credit",
        "lights-down",
        "winter",
        "emergency-exit",
        "wake-calibration",
        "announcement",
        "promo-card",
        "dares-cards",
        "dares",
        "companion-audio",
        "audio-playlist",
        "radio",
        "emi-ring",
        "launcher-update-press",
        "launcher-notes",
        "launcher-friends",
        "shell-friends",
        "launcher-lobby-claim",
        "event-fx",
        "perfect-week-bonus",
        "brain-drain-audio",
        "undertow",
        "roster-personality",
        "intake",
        "leash-task",
        "personality-studio",
        "deeper-editor-error",
        "deeper-tutorial",
        "workshop-trigger-editor",
        "awareness-companion",
        "awareness-observer",
        "tour",
        "games",
        "goon-toys",
        "dressing-room",
        "look-bake",
        "rain-wardrobe",
        "upgrade-intro",
        "home-profile-notice",
        "ollama-notice",
        "first-show", "quest-stamps", "quest-voice",
        "voice-capture",
        "companion-conversation",
        "mantra-chant",
        "ai-followups",
        "local-ai",
        "local-ai-stress",
        "blink-trainer",
        "shell-hero",
        "camera",
        "help-popover",
        "notification-history",
        "help-tooltips",
        "chaster-hold",
        "chaos",
        "chaos-hub-music",
        "chaos-flash",
        "backroom-overlays",
        "gif-cascade",
        "chaos-announcer",
        "chaos-dvd",
        "chaos-cursor-glow",
        "chaos-vibe-trail",
        "chaos-estim",
        "chaos-field-fx",
        "chaos-skia-fx",
        "chaos-intro",
        "scrolller-web",
        "settings-palette",
        "perfect-week-bonus",
        "keyword-triggers",
        "keyword-highlights",
        "audio-sync",
        "haptics",
        "help-video",
        "intake",
        "friend-notices", "knock-cards",
        "leash-task",
        "workshop-trigger-editor",
        "lock-cards",
        "companion-audio",
        "mantra",
        "quiz",
        // Quiet is armed before this registry; PanicAftermathPortTests pins its single arm.
        "pink-rush",
        "possession",
        "programs-fx",
        "program-moments",
        "program-session",
        "remote-haptics",
        "wallpaper",
        "takeover",
        "program-session",
        "mandatory-video",
        "browser-media",
        "deeper-player",
        "scheduler",
        "engine",
        "bubble-host",
        "super-stage",
        "brain-drain",
        "flash",
        "pink-rush",
        "corner-gif",
        "emi-desk-feedback",
        "tube-speech",
        "lock-cards",
        "speak-cue",
        "companion-knowledge-editor",
        "companion-community",
        "companion-transcript",
        "possession",
        "video-test-error",
        "chaster-booked-pop",
        "attention-test",
        "inbox-notice",
        "audio-duck",
        "descent-fuse",
        "deeper-player-fullscreen",
        "deeper-editor-audio",
        "discord-share-prompt",
        "friend-notices", "knock-cards",
        "gaze-debug-cursor",
        "gaze-refine",
        "quick-recal",
        "mod-creator-preview",
        "asset-preview",
        "dare-meter",
        "camera",
    };

    /// <summary>The order that is contract: (stops first, stops later). WPF refs are
    /// ConditioningControlPanel/MainWindow/MainWindow.xaml.cs unless named otherwise. Only surfaces that
    /// carry an ordering constraint belong here; register anything else with one line in PanicSurfaces.</summary>
    private static readonly (string First, string Then, string Why)[] Before =
    {
        ("companion-audio", "engine", "App.xaml.cs:1839 stops the Audio action before engine teardown"),
        // WPF KillAllAudio (App.xaml.cs:1853) stops the audio player with a playlist; the panic tail runs it before StopEngine.
        ("audio-playlist", "engine", "the player's own files stop before the engine teardown"),
        // Avalonia decision (PanicSurfaces.cs "intake" comment): say-it loops end before the capture abort reads as silence.
        ("intake", "voice-capture", "intake loops end before the mic abort"),
        // decisions "Panic <-> mic": capture and the command chain end before anything can react to them.
        ("voice-capture", "ai-followups", "mic first"),
        // WPF :1553 FirstShowService.Stop() runs before CancelPendingAi and the rest of HandlePanicKeyPress.
        ("first-show", "ai-followups", "the welcome show ends first"),
        // WPF :1543 CancelPendingAi() is the first stop in HandlePanicKeyPress, long before the tail's StopEngine (:1827).
        ("ai-followups", "engine", "AI cancel early"),
        // WPF :1714-1721 game surfaces + Lab minigames close BEFORE RunPanicStopTail (:1722); the engine stop never reaches them.
        ("blink-trainer", "engine", "Lab minigames before the engine"),
        ("gaze-minigame", "engine", "Lab minigames before the engine"),
        ("chaos", "engine", "WPF GameSurfaces.cs:50 'chaos' closes before the tail"),
        // WPF :1808 KillAllAudio (App.xaml.cs:1780 Mantra.Dispose) runs before StopEngine (:1827).
        ("mantra", "engine", "audio killed before the engine stop"),
        // Cancel pending audio-sync preparation before the hardware panic stop.
        ("audio-sync", "haptics", "audio-sync work ends before toys are zeroed"),
        // WPF KillAllAudio (App.xaml.cs:1310): stop Goon toy cues before hardware panic stop.
        ("goon-toys", "haptics", "Goon toy cues stop before toys are zeroed"),
        // WPF :1786 remote haptics and :1992 haptics PanicStop come before StopEngine (:1827).
        ("haptics", "engine", "toys to zero before the engine stop"),
        ("remote-haptics", "engine", "toys to zero before the engine stop"),
        // WPF :1811 Autonomy.CancelActivePulses before StopEngine (:1827).
        ("takeover", "engine", "takeover pulses cancelled before the engine stop"),
        // WPF :2045-2046 "web video" / "Deeper player" in the media block, before the tail's StopEngine (b9368d963).
        ("browser-media", "engine", "page media paused before the engine stop"),
        ("deeper-player", "engine", "Deeper player paused before the engine stop"),
        // WPF StopEngine -> MainWindow.StartStop.cs:505 App.SkillTree?.Stop(): the 3x ends with/after the engine.
        ("engine", "pink-rush", "pink rush ends after the engine"),
        // WPF :1963-1967: session corner GIF (engine-owned) first, standalone slots LAST as the final word.
        ("engine", "corner-gif", "standalone corner slots after the session's"),
        // WPF :1977-1981: the tube is silenced after the corner GIFs.
        ("corner-gif", "tube-speech", "tube after corner GIFs"),
        // WPF :2030 StopAdHocEffects closes lock cards after the media stops; engine before lock cards.
        ("engine", "lock-cards", "engine before lock cards"),
        // WPF MainWindow.Leash.cs LeashOnPanicPress is the first thing a panic press does: the task parks before
        // the tail's StopEngine and lock-card close, so nothing it drives comes back by itself.
        ("leash-task", "engine", "leash task parks before the engine stop"),
        ("leash-task", "lock-cards", "leash task parks before its lock card closes"),
        // gaze minigame ends before the camera it reads (PanicSurfaces.cs comment).
        ("gaze-minigame", "camera", "gaze ends before the camera stops"),
    };

    [Fact]
    public void EveryIdIsUniqueAndEverySafetyCriticalIdIsRegistered()
    {
        var ids = PanicSurfaces.All.Select(x => x.Id).ToList();
        var dupes = ids.GroupBy(x => x).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.True(dupes.Count == 0, "Duplicate panic surface ids: " + string.Join(", ", dupes));
        var missing = SafetyCritical.Except(ids).ToList();
        Assert.True(missing.Count == 0, "Safety-critical surfaces missing: " + string.Join(", ", missing));
    }

    /// <summary>Reordering two constrained lines fails here. Intake first and camera last (decision C:
    /// fire-and-forget, nothing after it may wait on it) are exact; every <c>After</c> rule on an entry
    /// (WPF cite beside it in PanicSurfaces.cs) must name a registered surface that stops earlier.</summary>
    [Fact]
    public void TheOrderingConstraintsHold()
    {
        var ids = PanicSurfaces.All.Select(x => x.Id).ToList();
        Assert.Equal("intake", ids[0]);
        Assert.Equal("camera", ids[^1]);
        var broken = PanicSurfaces.All.SelectMany((s, i) => (s.After ?? Array.Empty<string>())
                .Where(f => !(ids.IndexOf(f) is >= 0 and var a && a < i))
                .Select(f => $"{f} before {s.Id}")).ToList();
        Assert.True(broken.Count == 0, "Panic order broken: " + string.Join("; ", broken));
        var independentBroken = Before.Where(c => !(ids.IndexOf(c.First) is >= 0 and var a && ids.IndexOf(c.Then) is var b && a < b))
            .Select(c => $"{c.First} before {c.Then} ({c.Why})").ToList();
        Assert.True(independentBroken.Count == 0, "Independent panic order broken: " + string.Join("; ", independentBroken));
    }

    /// <summary>"first>then" WPF/decision ordering pairs that must stay declared on the registry (cites beside
    /// each <c>After</c> in PanicSurfaces.cs): the record independent of the registry, so retargeting or deleting a
    /// rule fails here. One pair per line, sorted; new rules on entries need no edit here.</summary>
    private static readonly string[] PinnedOrder =
    {
        "ai-followups>engine",
        "blink-trainer>engine",
        "browser-media>engine",
        "chaos>engine",
        "corner-gif>tube-speech",
        "deeper-player>engine",
        "engine>audio-duck",
        "engine>corner-gif",
        "engine>interaction-queue",
        "engine>lock-cards",
        "engine>pink-rush",
        "first-show>ai-followups",
        "gaze-minigame>camera",
        "gaze-minigame>engine",
        "haptics>engine",
        "intake>voice-capture",
        "leash-task>engine",
        "leash-task>lock-cards",
        "lights-down>engine",
        "local-ai>local-ai-stress",
        "lock-cards>interaction-queue",
        "mandatory-video>engine",
        "mantra>engine",
        "remote-haptics>engine",
        "scheduler>engine",
        "takeover>engine",
        "voice-capture>ai-followups",
    };

    [Fact]
    public void TheWpfOrderingRulesStayDeclared()
    {
        var rules = PanicSurfaces.All.SelectMany(s => (s.After ?? Array.Empty<string>()).Select(f => $"{f}>{s.Id}")).ToHashSet();
        var lost = PinnedOrder.Where(p => !rules.Contains(p)).ToList();
        Assert.True(lost.Count == 0, "Ordering rules no longer declared on PanicSurfaces.All: " + string.Join(", ", lost));
    }

    /// <summary>P23: comments and string literals never count as code.</summary>
    private static string Code(string src) => Regex.Replace(src,
        @"//[^\n]*|/\*.*?\*/|@""(?:[^""]|"""")*""|""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])'", " ", RegexOptions.Singleline);

    /// <summary>What "starts something a panic must stop" looks like in source.</summary>
    private static readonly Regex Starts = new(
        @"\.Recognize\w*Async\(|[Tt]racker\.StartAsync\(|WebcamTracker\.Instance\.StartAsync\(|new MediaPlayer\(" +
        @"|new X11\w*(Overlay|Window)\w*\(|\bclass \w+(Host|HostService)\b", RegexOptions.Compiled);

    /// <summary>Types that start something but need no entry of their own, and why.</summary>
    private static readonly Dictionary<string, string> Allowed = new()
    {
        ["CompanionPageHost"] = "not a host of anything that runs: it re-parents the collapsed room's zones into the Companion pages",
        ["LockCardWindow"] = "phrase mic + cards: the 'lock-cards' surface (StopLockCards) closes every card",
        ["DevicesSettingsSection"] = "camera preview/calibration: the 'camera' surface stops WebcamTracker",
        ["SettingsTabView"] = "the Home browser card's webcam pill: the 'camera' surface stops WebcamTracker",
        ["PlayTabView"] = "Focus Gaze switch's camera pre-warm: the 'camera' surface stops WebcamTracker, and GazeFocus follows it down",
        ["BlinkTrainerTabView"] = "camera: the 'camera' and 'blink-trainer' surfaces",
        ["LibVlcTranscoder"] = "WPF parity: the Goon Assets cache's file-to-file transcode (stream output, no sound or window); WPF's engine, the WinRT MediaTranscoder, is not on WPF's panic either, and the compression service's pause and cancel own it",
        ["VideoThumbnail"] ="WPF MainWindow.Assets.cs:799-807,910-948: off-screen poster extraction, no sound or window; 5 s deadline, joined Stop and disposal (VideoThumbnailTests pins silence, no opened windows and cleanup)",
        ["LibVlcAudio"] = "the CoreAudio sink: Core services stop their clips on the 'engine' surface",
        ["FlashClipPlayer"] = "owned by flash windows: the 'flash' surface closes them and releases leases, verified by FlashClipPlayerTests.CloseAllAndStopReleaseLeases",
        ["SharedOverlayHost"] = "subliminal leases: engine StopDesktopOverlays calls SubliminalOverlay.CloseAll; tested by SubliminalSolidHostTests",
        ["MandatoryVideoOverlay"] = "Core video sink: the 'engine' surface (CoreEngine.Stop) closes it",
        ["BubbleCountWindow"] = "Core bubble-count sink: the 'engine' surface closes it",
        ["BubbleCountHost"] = "Core bubble-count sink: the 'engine' surface closes it",
        ["PopQuizHost"] = "OnEngineStopped closes it after the 'engine' surface",
        ["Program"] = "--speech-check CLI diagnostic: no window, exits when done",
        ["WebHost"] = "a control, not a surface: the window hosting it registers",
        ["TcExpoVirtualHost"] = "starts nothing: one folder mapping on the T&C window's own web core (WPF TcHostService.Expo MapExpo); the 'games' surface closes that window",
        ["LayeredAudio"] = "WPF parity (#668: only stopped when the master switch is off)",
        ["VlcPlaylistAudio"] = "the Deeper tab's audio player: the 'audio-playlist' surface (App.StopAudioPlaylist -> AudioPlaylistService.StopEmergency) mutes and stops it",
        ["DeeperLocalAudio"] = "the Deeper editor's transport: the 'deeper-editor-audio' surface pauses every open editor",
        ["BillboardCardHost"] = "the Home Tonight Board deck: no audio (WPF c0c67ff47), no window; its hold stops off screen",
        ["ScrolllerAwayHost"] = "no media, no visible window: OS lock / sleep hooks that only set ScrolllerPolicy.Away (WPF ScrolllerAwayWatcher)",
        ["ClipArtView"] = "WPF parity: the showcase card's muted, no-audio loop on Home (holds off screen, freed on shell close); WPF panic leaves the board alone",
        ["InlineLoopVideo"] = "muted help poster detaches on card close; gaze panes detach and free players when the 'gaze-minigame' surface closes the game",
        ["RaceTrackPlayer"] = "the race window owns it: the 'games' surface closes GameWindow, whose teardown disposes it (Race_TrackPick_ChartsPlaysAndPanicStops)",
        ["SpiralOverlay"] = "spiral images and videos: the 'engine' surface (OnEngineStopped -> StopDesktopOverlays -> SpiralOverlay.CloseAll) releases the decoder; SpiralFinishTests asserts it",
        ["SpiralRailHost"] = "a rail chip, not a surface: no audio, window or device; it only draws the shared glyph (WPF parity)",
        ["MediaHistoryWindow"] = "WPF parity: the Media Log's muted preview of a user-picked row; WPF panic leaves that window alone",
        ["HelpVideoWindow"] = "WPF parity: the help window's muted tutorial clip (freed on close); WPF panic leaves that window alone",
        ["LinuxRaceHost"] = "owned by its GameWindow (GameWindow.FirstRace.cs:119 disposes it on Closed); panic closes it through the 'games' surface (GameWindow.CloseAllForPanic), see GameWindowTests.LinuxShell_PanicAfterWatchdogKillIsAFullPanicNotAPause",
        ["LocalEngineProcessHost"] = "the local AI engine: the 'local-ai' surface (LocalAiManager.Panic) stops it, see LocalAiManagerTests.PanicStopsADownloadAndTheEngineUntilTheUserActs",
        ["SpeakPromptRuntime"] = "the Deeper player's speak sessions (cue timer, mic capture): the 'deeper-player' surface (EnhancementPlayerWindow.PanicPauseAll -> StopDeeper) cancels them, see SpeakPlayerTests.PlayerDispatchesSpeakAndStopsOnBandExitOrPanic",
    };

    [Fact]
    public void EveryStarterIsRegisteredOrAllowlisted()
    {
        var root = RepoRoot();
        var registry = Code(File.ReadAllText(Path.Combine(root, "CCP.Avalonia/Views/Windows/PanicSurfaces.cs")));
        var starters = new HashSet<string>();
        var missing = new List<string>();
        foreach (var f in Directory.EnumerateFiles(Path.Combine(root, "CCP.Avalonia"), "*.cs", SearchOption.AllDirectories))
        {
            if (f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                || f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                || f.EndsWith("PanicSurfaces.cs")) continue;
            var src = Code(File.ReadAllText(f));
            if (!Starts.IsMatch(src)) continue;
            // Every class the file declares, not only the first: the starter may be any of them.
            var types = Regex.Matches(src, @"\bclass (\w+)").Select(m => m.Groups[1].Value).ToList();
            starters.UnionWith(types);
            if (!types.Any(t => Allowed.ContainsKey(t) || Regex.IsMatch(registry, $@"\b{t}\b")))
                missing.Add($"{Path.GetFileName(f)} ({string.Join("/", types)})");
        }
        Assert.True(missing.Count == 0, "Not in PanicSurfaces.All and not allowlisted: " + string.Join(", ", missing));
        var stale = Allowed.Keys.Where(t => !starters.Contains(t)).ToList();
        Assert.True(stale.Count == 0, "Stale allowlist entries: " + string.Join(", ", stale));
    }

    /// <summary>Owner rule (Linux beta 1) and WPF agree: panic never cancels an in-flight Sparkles place claim.
    /// The claim settles on its own (same claimId, the server replays one receipt), so a panic on a finish screen
    /// never drops a payout. Guards the "sparkles-claims" stop #3853 proposed (Nov 4 review).</summary>
    [Fact]
    public void PanicNeverCancelsSparklesPlaceClaims()
    {
        Assert.DoesNotContain(PanicSurfaces.All, s => s.Id.Contains("sparkles", StringComparison.OrdinalIgnoreCase));
        var registry = Code(File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia/Views/Windows/PanicSurfaces.cs")));
        Assert.DoesNotContain("Sparkles", registry);
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
