using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Controls.Leash;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class LeashExplainArtTests
{
    private sealed class StepClock : TimeProvider
    {
        private long _ticks;
        public override long GetTimestamp() => _ticks;
        public void AdvanceMs(double ms) => _ticks += (long)(ms * TimestampFrequency / 1000.0);
    }

    private static void Run(Action<StepClock> body) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null) AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var s = CoreSettings.Current; var saved = (s.MotionLevel, s.PerformanceMode, s.AutoPerformanceMode, s.GentleVisuals);
        var oldClock = BeatLoop.Time; var clock = new StepClock();
        try { BeatLoop.Time = clock; s.PerformanceMode = false; s.AutoPerformanceMode = false; s.GentleVisuals = false; body(clock); }
        finally { BeatLoop.Time = oldClock; (s.MotionLevel, s.PerformanceMode, s.AutoPerformanceMode, s.GentleVisuals) = saved; }
    });

    private static T Tagged<T>(Control root, string tag) where T : Control => root.GetLogicalDescendants().OfType<T>().Single(c => c.Tag as string == tag);
    private static Border[] Panels(Control root) => root.GetLogicalDescendants().OfType<Border>().Where(b => (b.Tag as string)?.StartsWith("leash-explain-panel:") == true).ToArray();
    private static Ellipse[] Bits(Control root) => root.GetLogicalDescendants().OfType<Ellipse>().Where(e => e.Tag as string == "leash-explain-burst").ToArray();
    private static bool HasLoop(Control root) => BeatLoop.Running.Any(l => ReferenceEquals(l.Owner, Tagged<Control>(root, "leash-explain-card:leashed")));

    [Fact]
    public void AskCardAndHelpWindowRenderDrawnExplainArtInsteadOfStaticIcons() => Run(_ =>
    {
        CoreSettings.Current.MotionLevel = MotionLevel.Off;
        var ask = new LeashAskCard(); var help = new LeashExplainWindow();
        try
        {
            void Check(Control surface, int cols, int rows)
            {
                var card = Tagged<Control>(surface, "leash-explain-card:leashed");
                var grid = card.GetLogicalDescendants().OfType<UniformGrid>().Single(); Assert.Equal((cols, rows), (grid.Columns, grid.Rows));
                var panels = Panels(card); Assert.Equal(4, panels.Length);
                Assert.All(panels, p => Assert.Empty(p.GetLogicalDescendants().OfType<IconGlyph>()));
                foreach (var artTag in new[] { "offer", "puton", "see", "cut" }) { var c = Tagged<Canvas>(card, "leash-explain-art:" + artTag); Assert.Equal((120.0, 80.0), (c.Width, c.Height)); Assert.IsType<Viewbox>(c.Parent); }
                Assert.Equal(2, card.GetLogicalDescendants().OfType<Rectangle>().Count(r => r.Tag as string == "bar"));
                Assert.Single(card.GetLogicalDescendants().OfType<Rectangle>(), r => r.Tag as string == "bar-picked");
                var chips = card.GetLogicalDescendants().OfType<Canvas>().Where(c => c.Tag as string == "leash-explain-chip").ToArray();
                Assert.Equal(new object?[] { Loc.Get("leash_explain_task"), Loc.Get("leash_explain_reward"), Loc.Get("leash_explain_punish") }, chips.Select(ToolTip.GetTip).ToArray());
                var bits = Bits(card); Assert.Equal(6, bits.Length); Assert.All(bits, b => Assert.False(b.IsVisible));
            }
            Check(ask, 2, 2); Check(help, 4, 1);
        }
        finally { help.Close(); }
    });

    [Fact]
    public void EntranceMotionPlaysAllPhasesAndSettlesWithoutLeaking() => Run(clock =>
    {
        CoreSettings.Current.MotionLevel = MotionLevel.Full; var help = new LeashExplainWindow();
        try
        {
            help.Show(); Dispatcher.UIThread.RunJobs(); Assert.True(HasLoop(help));
            var panels = Panels(help); var bits = Bits(help);
            var bar0 = (ScaleTransform)help.GetLogicalDescendants().OfType<Rectangle>().First(r => r.Tag as string == "bar").RenderTransform!;
            var eye = (ScaleTransform)Tagged<Canvas>(help, "leash-explain-eye").RenderTransform!;
            var bladeA = (RotateTransform)Tagged<Canvas>(help, "leash-blade-a").RenderTransform!;
            var bladeB = (RotateTransform)Tagged<Canvas>(help, "leash-blade-b").RenderTransform!;
            var left = (TranslateTransform)Tagged<Canvas>(help, "leash-cut-left").RenderTransform!;
            var right = (TranslateTransform)Tagged<Canvas>(help, "leash-cut-right").RenderTransform!;
            var thud = ((TransformGroup)panels[3].RenderTransform!).Children.OfType<ScaleTransform>().Single();
            clock.AdvanceMs(80); BeatLoop.StepAll(); Assert.True(panels[0].Opacity > panels[3].Opacity);
            clock.AdvanceMs(180); BeatLoop.StepAll(); Assert.Equal(0.2, bar0.ScaleY, 3);
            clock.AdvanceMs(210); BeatLoop.StepAll(); Assert.True(bar0.ScaleY > 1.05, $"bar0 should overshoot like WPF BackEase, was {bar0.ScaleY}");
            clock.AdvanceMs(160); BeatLoop.StepAll(); Assert.Equal(0.1, eye.ScaleY, 3);
            clock.AdvanceMs(290); BeatLoop.StepAll(); Assert.Equal((-18.0, 18.0), (Math.Round(bladeA.Angle, 3), Math.Round(bladeB.Angle, 3))); Assert.Equal((5.0, -5.0), (Math.Round(left.X, 3), Math.Round(right.X, 3)));
            clock.AdvanceMs(140); BeatLoop.StepAll(); Assert.Equal((0.0, 0.0), (Math.Round(bladeA.Angle, 3), Math.Round(bladeB.Angle, 3))); Assert.Equal((1.05, 1.05), (Math.Round(thud.ScaleX, 3), Math.Round(thud.ScaleY, 3)));
            Assert.All(bits, b => Assert.Equal(AmbientFxCanvas.Env.AllowParticles, b.IsVisible));
            clock.AdvanceMs(100); BeatLoop.StepAll(); Assert.True(left.X < 5 && right.X > -5);
            clock.AdvanceMs(450); BeatLoop.StepAll(); Assert.False(HasLoop(help));
            Assert.All(panels, p => Assert.Equal(1, p.Opacity)); Assert.Equal((1.0, 1.0, 0.0, 0.0, 1.0), (Math.Round(bar0.ScaleY, 3), Math.Round(eye.ScaleY, 3), Math.Round(left.X, 3), Math.Round(right.X, 3), Math.Round(thud.ScaleX, 3)));
            Assert.All(bits, b => Assert.False(b.IsVisible));
        }
        finally { help.Close(); }
    });

    [Fact]
    public void MotionOffSnapsCleanlyAndDetachOrCloseStopsRunningLoop() => Run(clock =>
    {
        CoreSettings.Current.MotionLevel = MotionLevel.Off; var offWin = new Window { Content = new LeashAskCard() };
        try { offWin.Show(); Dispatcher.UIThread.RunJobs(); Assert.False(HasLoop(offWin)); Assert.All(Panels(offWin), p => Assert.Equal(1, p.Opacity)); } finally { offWin.Close(); }
        CoreSettings.Current.MotionLevel = MotionLevel.Full; var ask = new LeashAskCard(); var host = new Window { Content = ask };
        try { host.Show(); Dispatcher.UIThread.RunJobs(); Assert.True(HasLoop(ask)); clock.AdvanceMs(260); BeatLoop.StepAll(); host.Content = null; Dispatcher.UIThread.RunJobs(); Assert.False(HasLoop(ask)); Assert.All(Panels(ask), p => Assert.Equal(1, p.Opacity)); } finally { host.Close(); }
        var help = new LeashExplainWindow();
        try { help.Show(); Dispatcher.UIThread.RunJobs(); Assert.True(HasLoop(help)); clock.AdvanceMs(300); BeatLoop.StepAll(); CoreSettings.Current.MotionLevel = MotionLevel.Off; AmbientFxCanvas.Env.RaiseMotionGateChanged(); Assert.False(HasLoop(help)); Assert.All(Panels(help), p => Assert.Equal(1, p.Opacity)); } finally { help.Close(); }
        CoreSettings.Current.MotionLevel = MotionLevel.Reduced; var reduced = new LeashExplainWindow();
        try { reduced.Show(); Dispatcher.UIThread.RunJobs(); Assert.True(HasLoop(reduced)); clock.AdvanceMs(1060); BeatLoop.StepAll(); Assert.All(Bits(reduced), b => Assert.False(b.IsVisible)); reduced.Close(); Assert.False(HasLoop(reduced)); } finally { reduced.Close(); }
    });
}
