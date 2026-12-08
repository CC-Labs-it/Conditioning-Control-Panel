using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF ChaosLessonHooks.cs:40-48, :86, :163, :239-265, ChaosModeService.cs:2274:
/// treat, prism and detonation payloads keep the screen busy for their estimated life, and a snap
/// inside that window (or while video, GIF rain or DVD logos are up) teaches blindfold.</summary>
public class ChaosBlindfoldLessonTests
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

    private static long Progress() => ChaosLessons.Progress("blindfold");

    [Fact]
    public async Task Snaps_inside_a_payload_busy_window_teach_blindfold()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            Setup();
            FreshMeta();
            var oldFirer = EffectPayload.Firer;
            var oldClock = BubbleOverlay.Field.Clock;
            var oldCursor = ChaosRunHost.ReadCursor;
            var now = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);
            try
            {
                ChaosRunHost.ReadCursor = () => null;
                ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3, BoonDraftEnabled = false, EnabledVariants = new() { "flash" } });
                ChaosRunHost.Overlay!.FinishCountdown();
                ChaosRunHost.StopTimerForTests();
                BubbleOverlay.Field.Bubbles.Clear();
                EffectPayload.Firer = _ => { };
                BubbleOverlay.Field.Clock = () => now;
                void Snap() => ChaosRunHost.OnDefused(new AmbientBubble { Spec = new EffectBubbleSpec { IsLive = true, FuseMs = 5000, Payload = new FlashPayload() } });

                Snap();
                Assert.Equal(0L, Progress());   // a quiet screen teaches nothing

                // Treat pop: a flash keeps the screen busy for 1.5 s (WPF OnTreatPopped :86).
                ChaosRunHost.OnBubblePopped(new AmbientBubble { Spec = new EffectBubbleSpec { SizePx = 100, Payload = new FlashPayload() } });
                now = now.AddSeconds(1.4);
                Snap();
                Assert.Equal(1L, Progress());
                now = now.AddSeconds(0.2);
                Snap();
                Assert.Equal(1L, Progress());   // window lapsed

                // Prism pop fires through FireScaledPayload: a video holds 15 s (WPF :2274).
                ChaosRunHost.OnBubblePopped(new AmbientBubble { Spec = new EffectBubbleSpec { IsPrism = true, SizePx = 100, Payload = new VideoPayload() } });
                now = now.AddSeconds(14.9);
                Snap();
                Assert.Equal(2L, Progress());
                now = now.AddSeconds(0.2);
                Snap();
                Assert.Equal(2L, Progress());

                // Detonation fires through FirePayloadForDetonation -> FireScaledPayload: GifCascade holds 8 s.
                ChaosRunHost.FirePayloadForDetonation(new EffectBubbleSpec { VariantId = "gifcascade", IsLive = true, Payload = new GifCascadePayload() });
                now = now.AddSeconds(7.9);
                Snap();
                Assert.Equal(3L, Progress());
                now = now.AddSeconds(0.2);
                Snap();
                Assert.Equal(3L, Progress());

                // Audio is not a screen effect; panic (ForceShutdown) clears an open window.
                ChaosRunHost.OnBubblePopped(new AmbientBubble { Spec = new EffectBubbleSpec { SizePx = 100, Payload = new AudioPayload() } });
                Snap();
                Assert.Equal(3L, Progress());

                ChaosRunLessons.OnPayloadFired(EffectBubblePayloadKind.Overlay, now);
                Assert.True(ChaosRunHost.LessonScreenBusy());
                ChaosRunHost.ForceShutdown();
                Assert.False(ChaosRunHost.LessonScreenBusy());
                ChaosRunLessons.OnDefuseWhileBusy(now, heavyLive: false);
                Assert.Equal(3L, Progress());
                ChaosRunLessons.OnDefuseWhileBusy(now, heavyLive: true);
                Assert.Equal(4L, Progress());
            }
            finally
            {
                ChaosRunHost.ForceShutdown();
                ChaosRunHost.ReadCursor = oldCursor;
                EffectPayload.Firer = oldFirer;
                BubbleOverlay.Field.Clock = oldClock;
                FreshMeta();
            }
            return Task.CompletedTask;
        });
    }
}
