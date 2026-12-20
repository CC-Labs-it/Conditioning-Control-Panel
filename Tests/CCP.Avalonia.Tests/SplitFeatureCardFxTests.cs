using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>Split dashboard tile (WPF Features/SplitFeatureCard.xaml.cs): the breath, glow and seam sweep follow
/// MotionFx/PerformanceProfile (:433-441, :656-698), off halves dim (:713-718) and each half carries its "?" (:403-430).
/// Driven from the shell's dashboard with real pointer input.</summary>
public sealed class SplitFeatureCardFxTests
{
    private static T F<T>(object o, string name) =>
        (T)o.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(o)!;

    [Fact]
    public Task MotionAndTierGateTheBreathSweepAndHalves() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var s = CoreSettings.Current;
        var (motion, perf, auto, wipe, drain) = (s.MotionLevel, s.PerformanceMode, s.AutoPerformanceMode, s.MindWipeEnabled, s.BrainDrainEnabled);
        // Drive the explicit tier independently of live overlay counts.
        s.AutoPerformanceMode = false;
        var previousTime = global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.Time;
        var time = new SteppedTime();
        global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.Time = time;
        var shell = new MainShellWindow();
        shell.Show();
        try
        {
            var dash = shell.SettingsPage!;
            var card = dash.ComboMindDrain;
            void Reshow() { dash.IsVisible = false; dash.IsVisible = true; Dispatcher.UIThread.RunJobs(); }
            s.MotionLevel = MotionLevel.Full;
            s.PerformanceMode = false;
            s.BrainDrainEnabled = false;
            s.MindWipeEnabled = true;
            Dispatcher.UIThread.RunJobs();
            Reshow();

            Assert.True(card.IsActiveA);
            Assert.NotNull(F<object?>(card, "_breath"));
            // The breath rides the 30 fps beat (no infinite Animation, P82): WPF 3.5 s SineEase AutoReverse
            // (SplitFeatureCard.xaml.cs:795) - min at 0, peak at 3.5 s; the glow is a sibling layer, not an Effect.
            var glowLayer = F<Border>(card, "_activeGlow");
            Assert.Null(F<Border>(card, "_rootBorder").Effect);
            Assert.Equal(0.50, glowLayer.Opacity, 3);
            time.Advance(System.TimeSpan.FromSeconds(3.5));
            global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.StepAll();
            Assert.Equal(0.90, glowLayer.Opacity, 3);
            Assert.Equal(1.00, F<global::Avalonia.Controls.Shapes.Path>(card, "_activeRingA").Opacity, 3);
            Assert.NotEqual(default, glowLayer.BoxShadow);
            Assert.Equal(1.0, F<Border>(card, "_halfHostA").Opacity);
            Assert.Equal(0.62, F<Border>(card, "_halfHostB").Opacity);           // the off half rests dim
            Assert.True(F<Button>(card, "_btnHelpA").IsVisible, "MindWipe has help content");
            Assert.True(F<Button>(card, "_btnHelpB").IsVisible, "BrainDrain has help content");

            shell.WindowState = WindowState.Minimized;
            Dispatcher.UIThread.RunJobs();
            Assert.False(card.IsBreathing);
            shell.WindowState = WindowState.Normal;
            Dispatcher.UIThread.RunJobs();
            Assert.True(card.IsBreathing);

            typeof(WindowBase).GetMethod("HandleDeactivated", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(shell,null);
            Assert.False(card.IsBreathing);
            typeof(WindowBase).GetMethod("HandleActivated", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(shell,null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(card.IsBreathing);

            // Reduced: no ambient loop, glow parked at its peak.
            s.MotionLevel = MotionLevel.Reduced;
            Reshow();
            Assert.Null(F<object?>(card, "_breath"));
            Assert.Equal(0.90, F<Border>(card, "_activeGlow").Opacity, 3);

            // Performance tier: no glow at all.
            s.MotionLevel = MotionLevel.Full;
            s.PerformanceMode = true;
            Reshow();
            Assert.Null(F<object?>(card, "_breath"));
            Assert.Equal(0, F<Border>(card, "_activeGlow").Opacity);

            // Sweep gated off: hovering the OFF half B lands the seam on its end state at once, A's "?" steps aside.
            HeadlessFrame.Publish(shell);
            // Headless runs no transitions, so the gate is observed as the transition being detached (Snap).
            int snaps = 0;
            card.PropertyChanged += (_, e) => { if (e.Property == global::Avalonia.Animation.Animatable.TransitionsProperty) snaps++; };
            var inB = card.TranslatePoint(new Point(card.Bounds.Width - 12, card.Bounds.Height - 12), shell)!.Value;
            shell.MouseMove(inB);
            Dispatcher.UIThread.RunJobs();
            var progress = typeof(SplitFeatureCard).GetField("SplitProgressProperty", BindingFlags.NonPublic | BindingFlags.Static)!
                .GetValue(null) as StyledProperty<double>;
            Assert.Equal(0.26, card.GetValue(progress!), 3);
            Assert.True(snaps > 0, "gated: the seam lands with the transition detached");
            Assert.Equal(0, F<RotateTransform[]>(card, "_tilt")[1].Angle);
            Assert.Equal(0, F<Button>(card, "_btnHelpA").Opacity);
            Assert.Equal(0.62, F<Border>(card, "_halfHostB").Opacity);           // dashboard: hover does not undim

            // Full motion: the sweep animates instead of snapping.
            shell.MouseMove(card.TranslatePoint(new Point(-20, -20), shell)!.Value);
            Assert.Null(F<bool?>(card, "_halfHover"));
            Dispatcher.UIThread.RunJobs();
            s.PerformanceMode = false;
            int snapped = snaps;
            shell.MouseMove(inB);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(snapped, snaps);                                     // the sweep keeps its transition
            Assert.InRange(F<RotateTransform[]>(card, "_tilt")[1].Angle, -1.2, -0.00001);
        }
        finally
        {
            shell.Close();
            global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.Time = previousTime;
            (s.MotionLevel, s.PerformanceMode, s.AutoPerformanceMode, s.MindWipeEnabled, s.BrainDrainEnabled) = (motion, perf, auto, wipe, drain);
        }
        return Task.CompletedTask;
    });
}
