using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.UI;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF EffectPayloadFiring.cs:71-102: popping the Brain Drain bubble shows a timed drain,
/// one at a time, never over the user's own drain, and not with the blur dial at 0. These cases pin the veil a
/// desktop with no drain of its own falls back to; <c>BrainDrainMeltWiringTests</c> pins the real drain.</summary>
public sealed class BubbleBrainDrainMeltTests
{
    [Fact]
    public void MeltPopShowsTimedVeilWithWpfGatesAndPanicClearsIt() => AvaloniaTestDispatcher.Run(() =>
    {
        BubbleMotionPickerTests.Setup();
        var s = CoreSettings.Current;
        var (strength, userUp, skip) = (s.BrainDrainBlurStrength, BubblePayloadHost.UserDrainUp, BubblePayloadHost.SkipPlatformChecksForTests);
        var host = new Window();
        var oldBlur = BubblePayloadHost.DrainBlur;
        try
        {
            BubblePayloadHost.DrainBlur = () => false;   // a desktop with no drain of its own: the veil
            BubblePayloadHost.SkipPlatformChecksForTests = true;
            host.Show();
            BubblePayloadHost.UserDrainUp = () => false;

            s.BrainDrainBlurStrength = 0;   // dial at 0 pays XP only
            BubblePayloadHost.BrainDrainMelt(host);
            Assert.False(BubblePayloadHost.MeltActive);

            BubblePayloadHost.UserDrainUp = () => true;   // the user's own drain wins
            s.BrainDrainBlurStrength = 70;
            BubblePayloadHost.BrainDrainMelt(host);
            Assert.False(BubblePayloadHost.MeltActive);

            BubblePayloadHost.UserDrainUp = () => false;
            BubblePayloadHost.BrainDrainMelt(host);
            Assert.True(BubblePayloadHost.MeltActive);
            var count = BubblePayloadHost.Melt.Count;
            Assert.True(count > 0);
            var fill = (SolidColorBrush)((Border)BubblePayloadHost.Melt[0].Content!).Background!;
            Assert.Equal((byte)(BrainDrainBubble.OverlayOpacity(70) * 0.4 * 255), fill.Color.A);

            BubblePayloadHost.BrainDrainMelt(host);   // one at a time
            Assert.Equal(count, BubblePayloadHost.Melt.Count);

            PanicSurfaces.All.Single(x => x.Id == "bubble-host").Stop(null!);
            Assert.False(BubblePayloadHost.MeltActive);
            Assert.Empty(BubblePayloadHost.Melt);
        }
        finally
        {
            BubblePayloadHost.DrainBlur = oldBlur;
            BubblePayloadHost.Stop();
            (s.BrainDrainBlurStrength, BubblePayloadHost.UserDrainUp, BubblePayloadHost.SkipPlatformChecksForTests) = (strength, userUp, skip);
            host.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });

    /// <summary>WPF RealActionDispatcher.cs:226-273 + OverlayService.cs:1009-1010,1101-1106,1213-1251,1291-1296,1340-1346:
    /// a browser enhancement's braindrain / braindrain_melt band shows the drain veil (timed, held, ramped, released),
    /// stops on reset and panic, and is refused where the veil cannot run.</summary>
    [Fact]
    public void BrowserEnhancementDrainBandsHoldRampReleaseAndStopOnPanic() => AvaloniaTestDispatcher.Run(() =>
    {
        BubbleMotionPickerTests.Setup();
        var lifetimeField = typeof(global::Avalonia.Application).GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            .Single(f => typeof(global::Avalonia.Controls.ApplicationLifetimes.IApplicationLifetime).IsAssignableFrom(f.FieldType));
        var oldLifetime = global::Avalonia.Application.Current!.ApplicationLifetime;
        using var lifetime = new global::Avalonia.Controls.ApplicationLifetimes.ClassicDesktopStyleApplicationLifetime { ShutdownMode = global::Avalonia.Controls.ShutdownMode.OnExplicitShutdown };
        var old = (BubblePayloadHost.UserDrainUp, BubblePayloadHost.SkipPlatformChecksForTests, BubblePayloadHost.DrainVeilPlatform);
        var host = new Window();
        var oldBlur = BubblePayloadHost.DrainBlur;
        try
        {
            BubblePayloadHost.DrainBlur = () => false;   // a desktop with no drain of its own: the veil
            lifetimeField.SetValue(global::Avalonia.Application.Current, lifetime);
            lifetime.MainWindow = host;
            host.Show();
            BubblePayloadHost.UserDrainUp = () => false;
            static ConditioningControlPanel.Models.Deeper.Enhancement With(string kind)
            {
                var e = new ConditioningControlPanel.Models.Deeper.Enhancement();
                e.Rules.Add(new ConditioningControlPanel.Models.Deeper.EnhancementRule { Trigger = new ConditioningControlPanel.Models.Deeper.TimeReachedTrigger { Time = 1 },
                    Action = new ConditioningControlPanel.Models.Deeper.TriggerEffectAction { EffectType = ConditioningControlPanel.Models.Deeper.EffectTypes.Overlay, OverlayKind = kind } });
                return e;
            }
            const string drain = ConditioningControlPanel.Models.Deeper.OverlayKinds.BrainDrain, melt = ConditioningControlPanel.Models.Deeper.OverlayKinds.BrainDrainMelt;
            BubblePayloadHost.DrainVeilPlatform = () => false;   // Linux without a display: refused as before
            Assert.False(ConditioningControlPanel.Avalonia.Platform.Deeper.BrowserEnhancementDispatcher.Supports(With(melt)));
            Assert.False(ConditioningControlPanel.Avalonia.Platform.Deeper.BrowserEnhancementDispatcher.Supports(With(drain)));
            BubblePayloadHost.DrainVeilPlatform = () => true;
            Assert.True(ConditioningControlPanel.Avalonia.Platform.Deeper.BrowserEnhancementDispatcher.Supports(With(melt)));
            Assert.True(ConditioningControlPanel.Avalonia.Platform.Deeper.BrowserEnhancementDispatcher.Supports(With(drain)));
            BubblePayloadHost.SkipPlatformChecksForTests = true;

            using var source = new ConditioningControlPanel.Avalonia.Platform.Deeper.WebHostVideoTimeSource(new ConditioningControlPanel.Avalonia.Views.Controls.WebHost());
            var ctx = new ConditioningControlPanel.Services.Deeper.EnhancementDispatchContext(new ConditioningControlPanel.Models.Deeper.Enhancement(), source, 0, null);
            var dispatcher = new ConditioningControlPanel.Avalonia.Platform.Deeper.BrowserEnhancementDispatcher();
            void Send(string kind, ConditioningControlPanel.Models.Deeper.EffectPhase phase, double opacity, string id = "band", int ms = 60_000) =>
                dispatcher.DispatchAsync(new ConditioningControlPanel.Models.Deeper.TriggerEffectAction
                { EffectType = ConditioningControlPanel.Models.Deeper.EffectTypes.Overlay, OverlayKind = kind, Phase = phase, Opacity = opacity, EffectId = id, DurationMs = ms }, ctx).GetAwaiter().GetResult();
            byte Alpha() => ((SolidColorBrush)((Border)BubblePayloadHost.Melt[0].Content!).Background!).Color.A;

            Send(melt, ConditioningControlPanel.Models.Deeper.EffectPhase.Start, 0.5);
            Assert.True(BubblePayloadHost.MeltActive && BubblePayloadHost.DrainSustained);
            Assert.Equal((byte)(0.5 * 0.4 * 255), Alpha());
            Send(melt, ConditioningControlPanel.Models.Deeper.EffectPhase.Update, 1.0);
            Assert.Equal((byte)(0.4 * 255), Alpha());
            Send(drain, ConditioningControlPanel.Models.Deeper.EffectPhase.OneShot, 0.5, "shot");   // a timed hold rides the band
            Send(drain, ConditioningControlPanel.Models.Deeper.EffectPhase.Stop, 0);   // remembered kind, same drain
            Assert.True(BubblePayloadHost.MeltActive);   // the timed hold still has time left
            Assert.False(BubblePayloadHost.DrainSustained);
            Send(drain, ConditioningControlPanel.Models.Deeper.EffectPhase.Update, 0.2);   // a ramp never reopens a released hold
            Assert.False(BubblePayloadHost.DrainSustained);
            PanicSurfaces.All.Single(x => x.Id == "bubble-host").Stop(null!);
            Assert.False(BubblePayloadHost.MeltActive);
            Assert.Empty(BubblePayloadHost.Melt);

            Send(drain, ConditioningControlPanel.Models.Deeper.EffectPhase.Start, 0.6, "late");
            Assert.True(BubblePayloadHost.MeltActive);
            dispatcher.ResetOverlayBands();   // unbind or panic through the engine releases the band
            Dispatcher.UIThread.RunJobs();
            Assert.False(BubblePayloadHost.MeltActive);
            Send(drain, ConditioningControlPanel.Models.Deeper.EffectPhase.Start, 0.6, "retired");
            Assert.False(BubblePayloadHost.MeltActive);   // a retired run shows nothing

            var live = new ConditioningControlPanel.Avalonia.Platform.Deeper.BrowserEnhancementDispatcher();
            BubblePayloadHost.UserDrainUp = () => true;   // the user's own drain wins (StartBrainDrainBlur early-returns)
            live.DispatchAsync(new ConditioningControlPanel.Models.Deeper.TriggerEffectAction
                { EffectType = ConditioningControlPanel.Models.Deeper.EffectTypes.Overlay, OverlayKind = drain, Phase = ConditioningControlPanel.Models.Deeper.EffectPhase.OneShot, Opacity = 0.5, DurationMs = 5000 }, ctx).GetAwaiter().GetResult();
            Assert.False(BubblePayloadHost.MeltActive);
            live.ResetOverlayBands();
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            BubblePayloadHost.DrainBlur = oldBlur;
            BubblePayloadHost.Stop();
            (BubblePayloadHost.UserDrainUp, BubblePayloadHost.SkipPlatformChecksForTests, BubblePayloadHost.DrainVeilPlatform) = old;
            ConditioningControlPanel.Avalonia.Views.Overlays.SharedOverlayHost.ResetDeeperOverlayBands();
            lifetimeField.SetValue(global::Avalonia.Application.Current, oldLifetime);
            host.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });

    /// <summary>WPF Compositor/BrainDrainLayer.cs:397-403: the drain covers only the "Show content on" screens.</summary>
    [Fact]
    public void MeltFollowsTheGlobalShowContentOnPicker() => AvaloniaTestDispatcher.Run(() =>
    {
        BubbleMotionPickerTests.Setup();
        var s = CoreSettings.Current;
        var old = (s.BrainDrainBlurStrength, s.DualMonitorEnabled, s.GlobalTargetMonitor, BubblePayloadHost.UserDrainUp, BubblePayloadHost.SkipPlatformChecksForTests, ScreenList.QueryOverride);
        var host = new Window();
        var oldBlur = BubblePayloadHost.DrainBlur;
        try
        {
            BubblePayloadHost.DrainBlur = () => false;   // a desktop with no drain of its own: the veil
            var screens = new[] { EnhancementScreenMirrorTests.MakeScreen(0, false), EnhancementScreenMirrorTests.MakeScreen(1920, true) };
            ScreenList.QueryOverride = _ => screens;
            BubblePayloadHost.SkipPlatformChecksForTests = true;
            BubblePayloadHost.UserDrainUp = () => false;
            (s.BrainDrainBlurStrength, s.DualMonitorEnabled, s.GlobalTargetMonitor) = (70, false, MonitorTarget.FollowGlobal);
            host.Show();

            BubblePayloadHost.BrainDrainMelt(host);   // primary only
            Assert.Equal(1920, Assert.Single(BubblePayloadHost.Melt).Position.X);

            BubblePayloadHost.Stop();
            s.DualMonitorEnabled = true;   // every screen
            BubblePayloadHost.BrainDrainMelt(host);
            Assert.Equal(2, BubblePayloadHost.Melt.Count);
        }
        finally
        {
            BubblePayloadHost.DrainBlur = oldBlur;
            BubblePayloadHost.Stop();
            (s.BrainDrainBlurStrength, s.DualMonitorEnabled, s.GlobalTargetMonitor, BubblePayloadHost.UserDrainUp, BubblePayloadHost.SkipPlatformChecksForTests, ScreenList.QueryOverride) = old;
            host.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });
}
