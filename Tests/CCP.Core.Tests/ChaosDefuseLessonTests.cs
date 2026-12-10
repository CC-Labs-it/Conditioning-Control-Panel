using ConditioningControlPanel;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Core.Tests;

public class ChaosDefuseLessonTests
{
    // WPF ChaosLessonHooks :150/:196: high water is per loop; brink is channel-only.
    [Fact]
    public void Snaps_judge_channel_brink_and_reset_loop_and_run_tallies()
    {
        int slot = CoreSettings.Current.ChaosActiveSlot;
        try
        {
            ChaosMetaStore.Save(new ChaosMetaState(), 2);
            ChaosMeta.SwitchSlot(2);
            ChaosRunLessons.OnRunStarted();
            ChaosRunLessons.OnDefuseCompleted(0.8, false);
            ChaosRunLessons.OnDefuseCompleted(0.801, true);
            Assert.Equal(0, ChaosLessons.Progress("last_breath"));
            ChaosRunLessons.OnDefuseCompleted(0.8, true);
            Assert.Equal(1, ChaosLessons.Progress("last_breath"));
            Assert.Equal(3, ChaosLessons.Progress("snap_field"));
            ChaosRunLessons.OnLoopCompleted();
            ChaosRunLessons.OnDefuseCompleted(2, false);
            Assert.Equal(3, ChaosLessons.Progress("snap_field"));
            ChaosRunLessons.OnRunStarted();
            ChaosRunLessons.OnDefuseCompleted(2, false);
            ChaosRunLessons.OnDefuseCompleted(2, false);
            ChaosRunLessons.OnDefuseCompleted(2, false);
            Assert.Equal(3, ChaosLessons.Progress("snap_field"));
        }
        finally
        {
            ChaosRunLessons.OnRunStarted();
            ChaosMetaStore.Delete(2);
            CoreSettings.Current.ChaosActiveSlot = slot;
            ChaosMeta.Init();
        }
    }
    // WPF ChaosLessonHooks.cs:266-276: the run-loop sample reads the cursor only while the_pull is unlearned and swallows a failing read.
    [Fact]
    public void Cursor_sample_skips_the_read_once_learned_and_swallows_a_failing_read()
    {
        int slot = CoreSettings.Current.ChaosActiveSlot;
        try
        {
            ChaosMetaStore.Save(new ChaosMetaState(), 2);
            ChaosMeta.SwitchSlot(2);
            int reads = 0;
            var now = System.DateTime.UnixEpoch;
            ChaosRunLessons.SampleCursor(now, () => { reads++; throw new System.InvalidOperationException("X11 gone"); });
            ChaosRunLessons.OnTreatPopped(now, 0, 0, () => { reads++; throw new System.InvalidOperationException("X11 gone"); });
            Assert.Equal(2, reads);
            (ChaosMeta.State.LessonsComplete ??= new()).Add("the_pull");
            ChaosRunLessons.SampleCursor(now, () => { reads++; return (1, 1); });
            ChaosRunLessons.OnTreatPopped(now, 0, 0, () => { reads++; return (1, 1); });
            Assert.Equal(2, reads);
        }
        finally
        {
            ChaosRunLessons.OnRunStarted();
            ChaosMetaStore.Delete(2);
            CoreSettings.Current.ChaosActiveSlot = slot;
            ChaosMeta.Init();
        }
    }
    [Fact]
    public void Channels_bank_fractional_seconds_on_snap_and_break()
    {
        int slot = CoreSettings.Current.ChaosActiveSlot;
        try
        {
            ChaosMetaStore.Save(new ChaosMetaState(), 2);
            ChaosMeta.SwitchSlot(2);
            ChaosRunLessons.OnRunStarted();
            var now = System.DateTime.UnixEpoch;
            ChaosRunLessons.OnChannelEnded(now); // no approved press
            ChaosRunLessons.OnChannelStarted(now);
            ChaosRunLessons.OnChannelEnded(now.AddMilliseconds(600));
            Assert.Equal(0, ChaosLessons.Progress("slow_fuses"));
            ChaosRunLessons.OnChannelStarted(now);
            ChaosRunLessons.OnChannelEnded(now.AddMilliseconds(600));
            Assert.Equal(1, ChaosLessons.Progress("slow_fuses"));
            Assert.Equal(1.2, ChaosMeta.State.TotalChannelSeconds, 6);
            ChaosRunLessons.OnChannelEnded(now.AddSeconds(3)); // no double credit
            Assert.Equal(1.2, ChaosMeta.State.TotalChannelSeconds, 6);
            ChaosRunLessons.OnChannelStarted(now);
            ChaosRunLessons.OnChannelEnded(now.AddSeconds(30)); // stale channel clamp
            Assert.Equal(2.45, ChaosMeta.State.TotalChannelSeconds, 6);
            Assert.Equal(2, ChaosLessons.Progress("slow_fuses"));
        }
        finally
        {
            ChaosRunLessons.OnRunStarted();
            ChaosMetaStore.Delete(2);
            CoreSettings.Current.ChaosActiveSlot = slot;
            ChaosMeta.Init();
        }
    }

    // WPF ChaosLessonHooks.cs:40-48, :163, :239-265: per-kind screen-busy windows, longest window
    // wins, Audio is non-visual, OnRunStarted resets, and completed blindfold short-circuits.
    [Fact]
    public void Screen_busy_windows_match_wpf_and_reset_on_new_run()
    {
        int slot = CoreSettings.Current.ChaosActiveSlot;
        try
        {
            ChaosMetaStore.Save(new ChaosMetaState(), 2);
            ChaosMeta.SwitchSlot(2);
            ChaosRunLessons.OnRunStarted();
            var now = new System.DateTime(2026, 12, 8, 12, 0, 0, System.DateTimeKind.Utc);

            Assert.False(ChaosRunLessons.IsScreenBusy(now));
            ChaosRunLessons.OnDefuseWhileBusy(now, heavyLive: false);
            Assert.Equal(0, ChaosLessons.Progress("blindfold"));

            foreach (var (kind, sec) in new[]
            {
                (EffectBubblePayloadKind.Flash, 1.5),
                (EffectBubblePayloadKind.Subliminal, 1.2),
                (EffectBubblePayloadKind.Overlay, 3.0),
                (EffectBubblePayloadKind.BambiFreeze, 3.0),
                (EffectBubblePayloadKind.BouncingText, 3.0),
                (EffectBubblePayloadKind.Video, 15.0),
                (EffectBubblePayloadKind.GifCascade, 8.0),
                (EffectBubblePayloadKind.HtLink, 8.0),
            })
            {
                ChaosRunLessons.OnPayloadFired(kind, now);
                now = now.AddSeconds(sec - 0.01);
                Assert.True(ChaosRunLessons.IsScreenBusy(now));
                now = now.AddSeconds(0.02);
                Assert.False(ChaosRunLessons.IsScreenBusy(now));
            }

            // Audio is not a visual screen effect.
            ChaosRunLessons.OnPayloadFired(EffectBubblePayloadKind.Audio, now);
            Assert.False(ChaosRunLessons.IsScreenBusy(now));

            // A shorter payload fired inside a longer window never shrinks the deadline.
            ChaosRunLessons.OnPayloadFired(EffectBubblePayloadKind.Video, now);
            ChaosRunLessons.OnPayloadFired(EffectBubblePayloadKind.Flash, now);
            now = now.AddSeconds(10.0);
            Assert.True(ChaosRunLessons.IsScreenBusy(now));
            ChaosRunLessons.OnDefuseWhileBusy(now, heavyLive: false);
            Assert.Equal(1, ChaosLessons.Progress("blindfold"));

            // New run clears any open window; heavyLive still counts on its own.
            ChaosRunLessons.OnRunStarted();
            Assert.False(ChaosRunLessons.IsScreenBusy(now));
            ChaosRunLessons.OnDefuseWhileBusy(now, heavyLive: false);
            Assert.Equal(1, ChaosLessons.Progress("blindfold"));
            ChaosRunLessons.OnDefuseWhileBusy(now, heavyLive: true);
            Assert.Equal(2, ChaosLessons.Progress("blindfold"));

            // Near DateTime.MaxValue, the window clamps to DateTime.MaxValue.Ticks instead of overflowing.
            var nearMax = System.DateTime.MaxValue.AddSeconds(-0.5);
            ChaosRunLessons.OnPayloadFired(EffectBubblePayloadKind.Video, nearMax);
            Assert.True(ChaosRunLessons.IsScreenBusy(nearMax));
            ChaosRunLessons.OnPayloadFired(EffectBubblePayloadKind.Video, System.DateTime.MaxValue);
            Assert.False(ChaosRunLessons.IsScreenBusy(System.DateTime.MaxValue));

            // Once blindfold is complete, OnPayloadFired does not arm a new window.
            (ChaosMeta.State.LessonsComplete ??= new()).Add("blindfold");
            ChaosRunLessons.OnRunStarted();
            ChaosRunLessons.OnPayloadFired(EffectBubblePayloadKind.Video, now);
            Assert.False(ChaosRunLessons.IsScreenBusy(now));
        }
        finally
        {
            ChaosRunLessons.OnRunStarted();
            ChaosMetaStore.Delete(2);
            CoreSettings.Current.ChaosActiveSlot = slot;
            ChaosMeta.Init();
        }
    }

}
