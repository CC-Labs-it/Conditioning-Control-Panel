using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.Safety;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class AvatarTubeWindowingTests
{
    private sealed class StubVoice : LibVlcAudio.IPreparedVoice
    {
        public double Volume { set { } }
        public bool Play() => true;
        public void Dispose() { }
    }

    private sealed class StepClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        public void Advance(TimeSpan by) => _now += by;
        public override DateTimeOffset GetUtcNow() => _now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private static string FinishLine(AvatarTubeWindow tube)
    {
        while (tube.TypewriterFrame is { } tick) tick();
        return tube.FindControl<TextBlock>("TxtSpeech")!.Text ?? "";
    }

    private static AmbientBubble MakeAmbientBubble(double y = 0)
    {
        var b = AmbientBubble.Spawn(new Random(1), 0, 0, 0, 1000, 1000, 1.0, CoreSettings.Current, null, true, MotionLevel.Full);
        b.Y = y;
        return b;
    }

    private static Task RunServiceReactionTest(Action<MainShellWindow, AvatarTubeWindow, StepClock, MindWipePlayer, string> body) =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().WithInterFont()
                    .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();

            var prev = (CoreSettings.ServiceProvider, CoreMods.ActiveModIdProvider, CoreMods.ActiveModPackageProvider, CoreAudio.PlayStoppableProvider);
            var dir = Directory.CreateTempSubdirectory("ccp-tube-sr-");
            var clip = Path.Combine(dir.FullName, "wipe.mp3"); File.WriteAllText(clip, "audio");
            var eventAudioDir = Path.Combine(dir.FullName, "resources", "sounds", "event_audio");
            Directory.CreateDirectory(eventAudioDir);
            var subAudio = Path.Combine(eventAudioDir, "subliminal ack custom.mp3"); File.WriteAllText(subAudio, "audio");

            var settings = new SettingsService(Path.Combine(dir.FullName, "settings.json"));
            CoreSettings.ServiceProvider = () => settings;
            CoreMods.ActiveModIdProvider = () => "sr-test";
            CoreMods.ActiveModPackageProvider = () => new ModPackage(new ModManifest { Id = "sr-test" }, dir.FullName, false);
            var s = CoreSettings.Current;
            (s.AvatarEnabled, s.AvatarMuted, s.MasterVolume, s.BubbleDurationSeconds, s.CompanionVoiceLinesMuted, s.MindWipeAudioPath) = (true, false, 80, 10, false, clip);
            s.DisabledPhraseIds = new HashSet<string>();
            foreach (var cat in new[] { "SubliminalAck", "BubblePop", "BubbleMissed", "MindWipe", "EngineStop" })
                for (var i = 0; i < (CoreMods.GetPhrases(cat)?.Length ?? 0); i++) s.DisabledPhraseIds.Add($"{cat}:{i}");
            s.CustomCompanionPhrases = new List<CustomCompanionPhrase>
            {
                new() { Id = "c-sub", Category = "SubliminalAck", Text = "subliminal ack custom", Enabled = true },
                new() { Id = "c-pop", Category = "BubblePop", Text = "bubble pop custom", Enabled = true },
                new() { Id = "c-miss", Category = "BubbleMissed", Text = "bubble missed custom", Enabled = true },
                new() { Id = "c-wipe", Category = "MindWipe", Text = "mindwipe custom", Enabled = true },
                new() { Id = "c-stop", Category = "EngineStop", Text = "engine stop custom", Enabled = true },
            };

            PanicAftermath.EndQuiet(); BubbleOverlay.Field.Bubbles.Clear();
            var player = new MindWipePlayer((_, _, _, _) => new StubVoice(), (_, _) => new StubVoice());
            var clock = new StepClock();
            var shell = new MainShellWindow();
            try
            {
                shell.Show(); Dispatcher.UIThread.RunJobs();
                var tube = shell.Tube!; Assert.NotNull(tube);
                tube.SpeechClock = clock; tube.TriggerLoopScheduler = static (_, _) => static () => { };
                body(shell, tube, clock, player, subAudio);
            }
            finally
            {
                player.Stop(); BubbleOverlay.Field.Bubbles.Clear(); shell.Close(); Dispatcher.UIThread.RunJobs(); PanicAftermath.EndQuiet();
                (CoreSettings.ServiceProvider, CoreMods.ActiveModIdProvider, CoreMods.ActiveModPackageProvider, CoreAudio.PlayStoppableProvider) = prev;
                try { dir.Delete(recursive: true); } catch { }
            }
            return Task.CompletedTask;
        });

    [Fact]
    public Task AmbientServiceReactionsSpeakAtWpfCadencesAndDetachOnClose() =>
        RunServiceReactionTest((shell, tube, clock, player, _) =>
        {
            void Reset() { tube.EndSpeechBubble(); Dispatcher.UIThread.RunJobs(); clock.Advance(TimeSpan.FromSeconds(10)); }
            tube.SpeechAudioPlayer = (_, _, _, done) => done?.Invoke();

            for (var i = 0; i < 9; i++) SubliminalOverlay.Rested();
            Assert.False(tube.HasBubbleUp);
            SubliminalOverlay.Rested();
            Assert.True(tube.HasBubbleUp); Assert.Equal("subliminal ack custom", FinishLine(tube)); Reset();

            for (var i = 0; i < 4; i++) BubbleOverlay.Pop(MakeAmbientBubble());
            Assert.False(tube.HasBubbleUp);
            BubbleOverlay.Pop(MakeAmbientBubble());
            Assert.True(tube.HasBubbleUp); Assert.Equal("bubble pop custom", FinishLine(tube)); Reset();

            // WPF BubbleService.cs:4454: non-ambient Spec != null bubbles (e.g. dodged Brittle) never raise Missed.
            int specMissed = 0; Action onMissed = () => specMissed++; BubbleOverlay.Missed += onMissed;
            try
            {
                var brittle = AmbientBubble.SpawnChaos(new Random(1), 0, 0, 0, 1000, 1000, 1.0,
                    new EffectBubbleSpec { VariantId = "brittle", IsBrittle = true, SizePx = 150 });
                brittle.Y = -500; BubbleOverlay.Field.Bubbles.Add(brittle); BubbleOverlay.StepChaosField();
            }
            finally { BubbleOverlay.Missed -= onMissed; }
            Assert.Equal(0, specMissed); Assert.False(tube.HasBubbleUp);

            for (var i = 0; i < 40 && !tube.HasBubbleUp; i++) { BubbleOverlay.Field.Bubbles.Add(MakeAmbientBubble(y: -500)); BubbleOverlay.StepChaosField(); }
            Assert.True(tube.HasBubbleUp); Assert.Equal("bubble missed custom", FinishLine(tube)); Reset();

            for (var i = 0; i < 6; i++) { player.StartLoop(0.5); player.StopLoop(); }
            Assert.False(tube.HasBubbleUp);
            for (var i = 0; i < 5; i++) player.TriggerOnce();
            Assert.False(tube.HasBubbleUp);
            player.TriggerOnce();
            Assert.True(tube.HasBubbleUp); Assert.Equal("mindwipe custom", FinishLine(tube)); Reset();

            shell.OnEngineStopped();
            Assert.True(tube.HasBubbleUp); Assert.Equal("engine stop custom", FinishLine(tube)); Reset();

            tube.Close(); Dispatcher.UIThread.RunJobs();
            for (var i = 0; i < 10; i++) SubliminalOverlay.Rested();
            for (var i = 0; i < 5; i++) BubbleOverlay.Pop(MakeAmbientBubble());
            for (var i = 0; i < 6; i++) player.TriggerOnce();
            shell.OnEngineStopped(); Dispatcher.UIThread.RunJobs();
            Assert.False(tube.HasBubbleUp);
        });

    [Fact]
    public Task EngineStopSilencesReactionsAndStopWinsOverQueuedStart() =>
        RunServiceReactionTest((shell, tube, clock, player, subAudio) =>
        {
            int audioStarts = 0; bool audioStopped = false;
            CoreAudio.PlayStoppableProvider = (path, _, _, _, finished) =>
            {
                if (path == subAudio) { audioStarts++; return () => { audioStopped = true; finished?.Invoke(); }; }
                finished?.Invoke(); return static () => { };
            };

            for (var i = 0; i < 10; i++) SubliminalOverlay.Rested();
            Assert.True(tube.HasBubbleUp); Assert.Equal(1, audioStarts); Assert.False(audioStopped);

            for (var i = 0; i < 5; i++) BubbleOverlay.Pop(MakeAmbientBubble());
            Assert.Equal(1, tube.QueuedSpeechCount);

            for (var i = 0; i < 5; i++) player.TriggerOnce();
            Task.Run(() => player.TriggerOnce()).GetAwaiter().GetResult();

            PanicSurfaces.StopAll("panic-engine-stop-test", shell); Dispatcher.UIThread.RunJobs();
            Assert.True(audioStopped); Assert.False(tube.HasBubbleUp); Assert.Equal(0, tube.QueuedSpeechCount); Assert.Equal(1, audioStarts);

            shell.OnEngineStopped(); Dispatcher.UIThread.RunJobs();
            Assert.False(tube.HasBubbleUp); Assert.Equal(1, audioStarts);

            PanicAftermath.EndQuiet(); clock.Advance(TimeSpan.FromSeconds(10));
            for (var i = 0; i < 9; i++) SubliminalOverlay.Rested();
            Task.Run(() => SubliminalOverlay.Rested()).GetAwaiter().GetResult();
            shell.OnEngineStopped(); Dispatcher.UIThread.RunJobs();
            Assert.True(tube.HasBubbleUp); Assert.Equal("engine stop custom", FinishLine(tube)); Assert.Equal(0, tube.QueuedSpeechCount);
        });
}
