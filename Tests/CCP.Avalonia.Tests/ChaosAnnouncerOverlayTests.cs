using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Bark;
using ConditioningControlPanel.Services.Chaos;
using Xunit;
using IconKind = FluentIcons.Common.Symbol;
using IconVariant = FluentIcons.Common.IconVariant;

namespace CCP.Avalonia.Tests;

/// <summary>WPF ChaosAnnouncerOverlay on a stepped clock: lines queue and play in order through the
/// Core envelope, the window idles hidden, a run's T-10 s beat announces, and panic drops it all.</summary>
public sealed class ChaosAnnouncerOverlayTests
{
    private sealed class SteppedClock : TimeProvider
    {
        private readonly List<(long due, Action cb)> _timers = new();
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public long Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Ticks;
        public override DateTimeOffset GetUtcNow() => _now;
        public override ITimer CreateTimer(TimerCallback cb, object? s, TimeSpan due, TimeSpan p)
        {
            var e = (Ticks + due.Ticks, (Action)(() => cb(s)));
            if (due != Timeout.InfiniteTimeSpan) _timers.Add(e);
            return new Handle(() => _timers.Remove(e));
        }
        public void Advance(int ms)
        {
            Ticks += TimeSpan.FromMilliseconds(ms).Ticks; _now = _now.AddMilliseconds(ms);
            foreach (var t in _timers.Where(x => x.due <= Ticks).ToList()) { _timers.Remove(t); t.cb(); }
        }
        private sealed class Handle(Action d) : ITimer { public bool Change(TimeSpan a, TimeSpan b) => true; public void Dispose() => d(); public ValueTask DisposeAsync() { d(); return ValueTask.CompletedTask; } }
    }

    private static void Setup()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().WithInterFont()
                .With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options(systemEmoji: false))
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static async Task Run(Action<SteppedClock> body)
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            Setup();
            var s = CoreSettings.Current;
            bool was = s.ChaosAnnouncerEnabled;
            var clock = new SteppedClock();
            ChaosAnnouncerOverlay.Clock = clock;
            s.ChaosAnnouncerEnabled = true;
            try { body(clock); }
            finally
            {
                ChaosRunHost.ForceShutdown();
                ChaosAnnouncerOverlay.CloseActive();
                ChaosAnnouncerOverlay.Clock = TimeProvider.System;
                s.ChaosAnnouncerEnabled = was;
            }
            return Task.CompletedTask;
        });
    }

    private static void Step(SteppedClock c, int ms) { c.Advance(ms); ChaosAnnouncerOverlay.Active?.Step(); }

    [Fact]
    public async Task Lines_queue_and_play_in_order_then_the_window_idles_hidden()
    {
        await Run(clock =>
        {
            ChaosAnnouncerOverlay.Announce("first", ChaosAnnounceKind.Mantra);
            ChaosAnnouncerOverlay.Announce("second", ChaosAnnounceKind.Item, holdMs: ChaosAnnounceTiming.TeachHoldMs);
            var w = ChaosAnnouncerOverlay.Active!;
            Assert.True(w.IsVisible);
            Assert.Equal("first", w.Current!.Text);
            Assert.Equal(1, ChaosAnnouncerOverlay.QueuedCount);
            Assert.Equal(0.85, w.ContentScale, 3);

            Step(clock, 55);
            Assert.Equal(0.5, w.ContentOpacity, 2);
            Step(clock, 944);   // 999 ms: still fading out
            Assert.Equal("first", w.Current!.Text);
            Step(clock, 1);     // 1000 ms = IN + HOLD + OUT: the next line takes over the same window
            Assert.Same(w, ChaosAnnouncerOverlay.Active);
            Assert.Equal("second", w.Current!.Text);
            Assert.True(w.IsVisible);

            Step(clock, ChaosAnnounceTiming.TotalMs(ChaosAnnounceTiming.TeachHoldMs));
            Assert.Null(w.Current);
            Assert.False(w.IsVisible);   // idle: hidden, kept alive
            Assert.False(ChaosAnnouncerOverlay.IsShowing);
            Assert.Same(w, ChaosAnnouncerOverlay.Active);
        });
    }

    [Fact]
    public async Task Disabled_or_blank_announces_nothing()
    {
        await Run(_ =>
        {
            ChaosAnnouncerOverlay.Announce("  ", ChaosAnnounceKind.Depth);
            CoreSettings.Current.ChaosAnnouncerEnabled = false;
            ChaosAnnouncerOverlay.Announce("hello", ChaosAnnounceKind.Depth);
            Assert.Null(ChaosAnnouncerOverlay.Active);
            Assert.False(ChaosAnnouncerOverlay.IsShowing);
        });
    }

    [Fact]
    public async Task Panic_drops_the_queue_and_closes_the_window()
    {
        await Run(_ =>
        {
            ChaosAnnouncerOverlay.Announce("one", ChaosAnnounceKind.Streak);
            ChaosAnnouncerOverlay.Announce("two", ChaosAnnounceKind.Streak);
            var w = ChaosAnnouncerOverlay.Active!;
            PanicSurfaces.All.Single(x => x.Id == "chaos-announcer").Stop(null);
            Assert.Null(ChaosAnnouncerOverlay.Active);
            Assert.Equal(0, ChaosAnnouncerOverlay.QueuedCount);
            Assert.False(ChaosAnnouncerOverlay.IsShowing);
            Assert.False(w.IsVisible);
        });
    }

    [Fact]
    public async Task A_run_announces_its_last_ten_seconds_once_and_teardown_closes_it()
    {
        await Run(clock =>
        {
            // A run also shows the profile's one-time banners: the behavioural bubbles' debuts, which spawn at random (an
            // Echo debut landed inside the 49 s on Windows CI run 49105447693), and the defuse teach, which a profile
            // that no earlier test ran a chaos run on shows at the first tick. Whether they show depended on test order
            // and chance, and they are not what this test is about, so every one-time flag counts as seen here.
            var meta = ChaosMeta.State;
            var flags = typeof(ChaosMetaState).GetProperties()
                .Where(p => p.PropertyType == typeof(bool) && p.Name.StartsWith("Seen", StringComparison.Ordinal) && p.CanWrite)
                .ToArray();
            var seen = flags.Select(p => (bool)p.GetValue(meta)!).ToArray();
            foreach (var p in flags) p.SetValue(meta, true);
            try { LastTenSecondsOnce(clock); }
            finally { for (int f = 0; f < flags.Length; f++) flags[f].SetValue(meta, seen[f]); }
        });
    }

    private static void LastTenSecondsOnce(SteppedClock clock)
    {
            ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3, BoonDraftEnabled = false });
            ChaosRunHost.Overlay!.FinishCountdown();
            for (int i = 0; i < 4 * 49; i++)   // 49 s
            {
                ChaosRunHost.Tick();
                // The last loop (40 s) has its own banner (WPF ChaosModeService.cs:1460, #3541), and a fresh profile's
                // ready Ripple offers its teach past 6 s (WPF ChaosModeService.cs:993-999): let them play out.
                while (ChaosAnnouncerOverlay.IsShowing)
                {
                    Assert.Contains(ChaosAnnouncerOverlay.Active!.Current!.ArtKey, new[] { "final_loop", "ripple_teach" });
                    Step(clock, 10000);
                }
            }
            Assert.False(ChaosAnnouncerOverlay.IsShowing);
            for (int i = 0; i < 8; i++) ChaosRunHost.Tick();         // 51 s: inside T-10 s
            var w = ChaosAnnouncerOverlay.Active!;
            Assert.Equal("the hole is closing…", w.Current!.Text);
            Assert.Equal(ChaosAnnounceKind.Depth, w.Current.Kind);
            Assert.Equal(0, ChaosAnnouncerOverlay.QueuedCount);       // once per run, not every tick

            ChaosRunHost.ForceShutdown();
            Assert.Null(ChaosAnnouncerOverlay.Active);
            Assert.False(w.IsVisible);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Banner_replaces_text_and_renders_only_nonblank_uppercase_suffix(bool suffix)
    {
        await Run(_ =>
        {
            var key = "announcer-test-" + Guid.NewGuid().ToString("N");
            var path = Path.Combine(CorePaths.UserData, "assets", "assets", "Chaos", "announce", key + ".png");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var bitmap = new WriteableBitmap(new PixelSize(2, 2), new Vector(96, 96)))
                bitmap.Save(path);
            try
            {
                ChaosAnnouncerOverlay.Announce("fallback", ChaosAnnounceKind.Item, key, suffix ? "ten seconds" : " ");
                var host = Assert.IsType<Grid>(ChaosAnnouncerOverlay.Active!.Content);
                var anchor = Assert.IsType<Grid>(Assert.Single(host.Children));
                var panel = Assert.IsType<StackPanel>(Assert.Single(anchor.Children));
                var image = Assert.IsType<Image>(panel.Children[0]);
                Assert.NotNull(image.Source);
                Assert.Equal(120, image.Height);
                Assert.Equal(Stretch.Uniform, image.Stretch);
                Assert.Equal(suffix ? 2 : 1, panel.Children.Count);
                if (suffix)
                {
                    var label = Assert.IsType<OutlinedTextBlock>(panel.Children[1]);
                    Assert.Equal("TEN SECONDS", label.Text);
                    Assert.Equal(26, label.FontSize);
                    Assert.Equal(2.2, label.StrokeThickness);
                }
            }
            finally { File.Delete(path); }
        });
    }

    // The live art keys (ChaosRunHost T-10 s / relapse, ChaosOverlayWindow "it noticed.") resolve from the
    // shipped build output, not only from a user-data drop: CCP.Avalonia.csproj links WPF's announce PNGs.
    [Theory]
    [InlineData("ending_soon")]
    [InlineData("relapse")]
    [InlineData("it_noticed")]
    public async Task Live_art_keys_ship_with_the_head(string key)
    {
        await Run(_ =>
        {
            Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, "assets", "Chaos", "announce", key + ".png")));
            Assert.NotNull(ChaosEffectBannerOverlay.ResolveArt(key));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Missing_or_unreadable_art_uses_uppercase_text_without_suffix(bool corrupt)
    {
        await Run(_ =>
        {
            var key = "announcer-missing-" + Guid.NewGuid().ToString("N");
            var path = Path.Combine(CorePaths.UserData, "assets", "assets", "Chaos", "announce", key + ".png");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (corrupt) File.WriteAllText(path, "invalid image");
            try
            {
                ChaosAnnouncerOverlay.Announce("fallback", ChaosAnnounceKind.Item, key, "ignored");
                var host = Assert.IsType<Grid>(ChaosAnnouncerOverlay.Active!.Content);
                var anchor = Assert.IsType<Grid>(Assert.Single(host.Children));
                var label = Assert.IsType<OutlinedTextBlock>(Assert.Single(anchor.Children));
                Assert.Equal("FALLBACK", label.Text);
                Assert.Equal(60, label.FontSize);
            }
            finally { File.Delete(path); }
        });
    }

    [Fact]
    public async Task Chaperone_text_fallback_renders_a_heart_icon()
    {
        await Run(_ =>
        {
            var missingArt = "chaperone-missing-" + Guid.NewGuid().ToString("N");
            Assert.Null(ChaosEffectBannerOverlay.ResolveArt(missingArt));
            ChaosAnnouncerOverlay.Announce($"{IconMap.Chaperone} THE CHAPERONE: its little escort first",
                ChaosAnnounceKind.Item, missingArt, "its little escort first");
            var host = Assert.IsType<Grid>(ChaosAnnouncerOverlay.Active!.Content);
            var anchor = Assert.IsType<Grid>(Assert.Single(host.Children));
            var panel = Assert.IsType<StackPanel>(Assert.Single(anchor.Children));
            var icon = Assert.IsType<IconGlyph>(panel.Children[0]);
            Assert.Equal(IconKind.Heart, icon.Kind);
            Assert.Equal(IconVariant.Filled, icon.Variant);
            var label = Assert.IsType<OutlinedTextBlock>(panel.Children[1]);
            Assert.Equal("THE CHAPERONE: ITS LITTLE ESCORT FIRST", label.Text);
        });
    }

    // WPF ChaosModeService.cs:434 prefixes a mantra with a diamond; without art the head draws it as a
    // Fluent icon beside the outlined name (#3528). Art replaces the whole line, as WPF's image does.
    [Fact]
    public async Task Mantra_text_fallback_renders_a_diamond_icon()
    {
        await Run(_ =>
        {
            var missingArt = "mantra-missing-" + Guid.NewGuid().ToString("N");
            Assert.Null(ChaosEffectBannerOverlay.ResolveArt(missingArt));
            ChaosAnnouncerOverlay.Announce("Soft Focus", ChaosAnnounceKind.Mantra, missingArt);
            var host = Assert.IsType<Grid>(ChaosAnnouncerOverlay.Active!.Content);
            var anchor = Assert.IsType<Grid>(Assert.Single(host.Children));
            var panel = Assert.IsType<StackPanel>(Assert.Single(anchor.Children));
            var icon = Assert.IsType<IconGlyph>(panel.Children[0]);
            Assert.Equal(IconKind.Diamond, icon.Kind);
            Assert.Equal(IconVariant.Filled, icon.Variant);
            Assert.False(icon.IsFallback);
            Assert.Equal("SOFT FOCUS", Assert.IsType<OutlinedTextBlock>(panel.Children[1]).Text);
        });
    }

    [Fact]
    public void Line_is_anchored_to_the_work_area_including_a_left_docked_panel()
    {
        // 1.5x screen, 96 px panel docked left, 48 px top bar (WPF adds wa.Left, ChaosAnnouncerOverlay.cs:244).
        var (left, top, width) = ChaosAnnouncerOverlay.WorkAreaAnchor(
            new PixelRect(0, 0, 1920, 1080), new PixelRect(96, 48, 1824, 1032), 1.5);
        Assert.Equal(64, left);
        Assert.Equal(32, top);
        Assert.Equal(1216, width);
    }

    private sealed class AudioProbe : IDisposable
    {
        private readonly (Func<string, float, string, Action<TimeSpan>?, Action?, Action?>?, Action<int>?, Action<long>?, Func<long>?) _old =
            (CoreAudio.PlayStoppableProvider, CoreAudio.DuckProvider, CoreAudio.UnduckProvider, CoreAudio.DuckGenerationProvider);
        public readonly List<(string path, float vol, string tag)> Played = new();
        public readonly List<int> Ducks = new();
        public readonly List<long> Unducks = new();
        public int Stops;
        public Action<TimeSpan>? LastOnStarted;
        public Action? BeforePlayReturn;
        public AudioProbe()
        {
            CoreAudio.PlayStoppableProvider = (p, v, t, s, _) => { Played.Add((p, v, t)); LastOnStarted = s; BeforePlayReturn?.Invoke(); return () => Stops++; };
            (CoreAudio.DuckProvider, CoreAudio.UnduckProvider, CoreAudio.DuckGenerationProvider) = (Ducks.Add, Unducks.Add, () => 7);
        }
        public void Dispose() => (CoreAudio.PlayStoppableProvider, CoreAudio.DuckProvider, CoreAudio.UnduckProvider, CoreAudio.DuckGenerationProvider) = _old;
    }

    private static void WithNarrator(SteppedClock clock, string clipKey, Action<AudioProbe, string, BarkEngine, List<BarkSpeech>> body)
    {
        var s = CoreSettings.Current;
        var saved = (s.NarrativeModeEnabled, s.MasterVolume, s.AvatarEnabled, s.BarkChatSuppressionMs, ChaosRunHost.ActiveMode);
        var root = Path.Combine(Path.GetTempPath(), "ccp-narrator-" + Guid.NewGuid().ToString("N"));
        var clip = Path.Combine(root, "narrator", clipKey + ".mp3");
        Directory.CreateDirectory(Path.GetDirectoryName(clip)!); File.WriteAllBytes(clip, new byte[] { 1, 2, 3 });
        ChaosArt.RootsOverride = () => new[] { root }; ChaosNarrator.Clock = clock;
        var said = new List<BarkSpeech>();
        var barks = new BarkEngine(() => new BarkRuleSet(new[] { new BarkRule { Id = "r-" + Guid.NewGuid().ToString("N"), Trigger = "AttentionCheckFail", VariantPool = new() { new BarkVariant("eyes") } } }), new Random(1)) { Clock = clock };
        BarkHead.Seed(barks); barks.Speak = said.Add; barks.Start();
        using var audio = new AudioProbe();
        try { (s.NarrativeModeEnabled, s.MasterVolume, s.AvatarEnabled, s.BarkChatSuppressionMs, ChaosRunHost.ActiveMode) = (true, 80, true, 0, ChaosPlayMode.Story); body(audio, clip, barks, said); }
        finally { ChaosNarrator.Reset(); ChaosNarrator.Clock = TimeProvider.System; ChaosArt.ResetForTest(); (s.NarrativeModeEnabled, s.MasterVolume, s.AvatarEnabled, s.BarkChatSuppressionMs, ChaosRunHost.ActiveMode) = saved; try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public async Task Narrator_speak_plays_audio_ducks_announces_and_holds_barks_until_done() => await Run(clock => WithNarrator(clock, "line1", (audio, clip, barks, said) =>
    {
        CoreSettings.Current.ChaosAnnouncerEnabled = false; ChaosRunHost.ActiveMode = ChaosPlayMode.FreeDesktop;
        ChaosAnnouncerOverlay.AnnounceNarrator("silent", (int)ChaosBand.Reactive, false, 2400);
        Assert.Null(ChaosAnnouncerOverlay.Active);
        ChaosRunHost.ActiveMode = ChaosPlayMode.Story;
        ChaosNarrator.Speak(new ChaosNarrativeCue { Text = "good girl.", AudioKey = "line1", Band = ChaosBand.Reactive }, interrupt: false);
        Assert.True(ChaosNarrator.IsPlaying);
        Assert.Equal(new[] { ChaosNarrator.DuckStrength }, audio.Ducks);
        Assert.Equal((clip, 0.8f, "chaos-narrator"), Assert.Single(audio.Played));
        Assert.Equal(("good girl.", ChaosAnnounceKind.Narrator), (ChaosAnnouncerOverlay.Active!.Current!.Text, ChaosAnnouncerOverlay.Active.Current.Kind));
        Assert.False(barks.Raise("AttentionCheckFail"));
        clock.Advance(2620);   // 2400 ms min dwell + 220 ms tail
        Assert.False(ChaosNarrator.IsPlaying);
        Assert.Equal(new[] { 7L }, audio.Unducks);
        Assert.True(barks.Raise("AttentionCheckFail"));
        Assert.Single(said);
    }));

    /// <summary>WPF ChaosNarrator.EstimateDurationMs (:149-164): with a clip the line lasts the clip's length + 250 ms
    /// (2.4 s to 7 s), which times the bark hold, the unduck and a conversation card's advance; the text estimate is
    /// only the fallback for a line without a readable clip.</summary>
    [Fact]
    public async Task Narrator_line_lasts_its_clip_length_as_wpf() => await Run(clock => WithNarrator(clock, "line1", (audio, clip, _, _) =>
    {
        var old = ChaosNarrator.ClipLengthMs;
        try
        {
            ChaosNarrator.ClipLengthMs = path => path == clip ? 5000 : 0;
            Assert.Equal(5250, ChaosNarrator.EstimateDurationMs("hi", clip));
            Assert.Equal(2400, ChaosNarrator.EstimateDurationMs("hi", null));
            ChaosNarrator.Speak(new ChaosNarrativeCue { Text = "hi", AudioKey = "line1", Band = ChaosBand.Reactive }, interrupt: false);
            clock.Advance(2620);   // the text estimate alone would have ended here
            Assert.True(ChaosNarrator.IsPlaying);
            Assert.Empty(audio.Unducks);
            clock.Advance(5250 + 220 - 2620);
            Assert.False(ChaosNarrator.IsPlaying);
            Assert.Single(audio.Unducks);
            Assert.Equal(5250, ChaosNarrator.PlayCardLine("line1", "two"));
        }
        finally { ChaosNarrator.ClipLengthMs = old; }
    }));

    [Fact]
    public async Task Story_narrator_interrupt_cuts_current_announcement_short() => await Run(clock => WithNarrator(clock, "cut", (_, _, _, _) =>
    {
        ChaosAnnouncerOverlay.Announce("long teach line", ChaosAnnounceKind.Item, holdMs: ChaosAnnounceTiming.TeachHoldMs);
        ChaosAnnouncerOverlay.Announce("later gameplay", ChaosAnnounceKind.Streak);
        ChaosAnnouncerOverlay.AnnounceNarrator("story beat", (int)ChaosBand.Story, interrupt: true, holdMs: 2400);
        Step(clock, ChaosAnnounceTiming.OutMs);
        Assert.Equal(("story beat", ChaosAnnounceKind.Narrator), (ChaosAnnouncerOverlay.Active!.Current!.Text, ChaosAnnouncerOverlay.Active.Current.Kind));
    }));

    [Fact]   // WPF ChaosNarrator.cs:131 ducks once per window; ResolveAudio never leaves assets/Chaos/narrator.
    public async Task Narrator_ducks_once_per_speaking_window_and_rejects_escaping_keys() => await Run(clock => WithNarrator(clock, "line1", (audio, _, _, _) =>
    {
        ChaosNarrator.Speak(new ChaosNarrativeCue { Text = "one", AudioKey = "line1", Band = ChaosBand.Reactive }, interrupt: false);
        ChaosNarrator.PlayCardLine("line1", "two");
        Assert.Equal((1, 2, 1), (audio.Ducks.Count, audio.Played.Count, audio.Stops));
        Assert.Null(ChaosNarrator.ResolveAudio("../narrator/line1"));
        Assert.Null(ChaosNarrator.ResolveAudio(Path.GetFullPath("line1")));
    }));

    [Fact]   // WPF announces with a blocking Invoke, so nothing lands after CloseActive (panic, run end).
    public async Task Close_drops_announcements_posted_from_another_thread() => await Run(clock => WithNarrator(clock, "cut", (_, _, _, _) =>
    {
        Task.Run(() => ChaosAnnouncerOverlay.Announce("late", ChaosAnnounceKind.Item)).Wait();
        Task.Run(() => ChaosAnnouncerOverlay.AnnounceNarrator("late madam", (int)ChaosBand.Story, true, 2400)).Wait();
        ChaosAnnouncerOverlay.CloseActive();
        Dispatcher.UIThread.RunJobs();
        Assert.Null(ChaosAnnouncerOverlay.Active);
    }));

    [Fact]   // WPF CutShort only restarts the hold timer; a line already fading keeps its fade.
    public async Task Story_interrupt_during_fade_out_does_not_restart_the_fade() => await Run(clock => WithNarrator(clock, "cut", (_, _, _, _) =>
    {
        ChaosAnnouncerOverlay.Announce("fading", ChaosAnnounceKind.Item);
        Step(clock, ChaosAnnounceTiming.LifeMs(ChaosAnnounceTiming.HoldMs) + 100);
        ChaosAnnouncerOverlay.AnnounceNarrator("story beat", (int)ChaosBand.Story, interrupt: true, holdMs: 2400);
        Step(clock, ChaosAnnounceTiming.OutMs - 100);
        Assert.Equal("story beat", ChaosAnnouncerOverlay.Active!.Current!.Text);
    }));

    [Fact]
    public async Task Safety_panic_and_run_end_cut_narrator_release_duck_and_bark_hold() => await Run(clock => WithNarrator(clock, "cut", (audio, _, barks, _) =>
    {
        ChaosNarrator.Speak(new ChaosNarrativeCue { Text = "panic test", AudioKey = "cut", Band = ChaosBand.Story }, interrupt: true);
        Assert.False(barks.Raise("AttentionCheckFail"));
        PanicSurfaces.All.Single(x => x.Id == "chaos").Stop(null);
        Assert.Equal((1, false, 1, (ChaosAnnouncerOverlay?)null), (audio.Stops, ChaosNarrator.IsPlaying, audio.Unducks.Count, ChaosAnnouncerOverlay.Active));
        Assert.True(barks.Raise("AttentionCheckFail"));

        ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3, BoonDraftEnabled = false, PlayMode = ChaosPlayMode.Story });
        ChaosRunHost.Overlay!.FinishCountdown();
        ChaosNarrator.Speak(new ChaosNarrativeCue { Text = "run end test", AudioKey = "cut", Band = ChaosBand.Reactive }, interrupt: false);
        Assert.False(barks.Raise("AttentionCheckFail"));
        ChaosRunHost.RequestStop();
        Assert.Equal((2, false, 2, (ChaosAnnouncerOverlay?)null), (audio.Stops, ChaosNarrator.IsPlaying, audio.Unducks.Count, ChaosAnnouncerOverlay.Active));
        Assert.True(barks.Raise("AttentionCheckFail"));

        audio.BeforePlayReturn = ChaosNarrator.Reset;   // stop wins over an in-flight start
        ChaosNarrator.Speak(new ChaosNarrativeCue { Text = "race", AudioKey = "cut", Band = ChaosBand.Story }, interrupt: true);
        Assert.Equal((3, false, 3), (audio.Stops, ChaosNarrator.IsPlaying, audio.Unducks.Count));
        audio.LastOnStarted?.Invoke(TimeSpan.FromSeconds(5));
        Assert.False(ChaosNarrator.IsPlaying);
        Assert.Equal(3, audio.Ducks.Count);
    }));
}
