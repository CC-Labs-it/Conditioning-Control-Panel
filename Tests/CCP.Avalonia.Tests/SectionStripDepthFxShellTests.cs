using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.UI;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Nav polish waves 3/7/10 on the section strip, through the shell (twin of WPF
/// NavStripPolishGlyphTests / SectionTabStripFxTests / PageDepthTests): the leading glyph, the
/// sunken tray and pill drop bands, the pressed-in lit pill, the hover lift, the choose burst and
/// the idle sheen clock (motion-gated, stopped when hidden or detached).
/// </summary>
public sealed class SectionStripDepthFxShellTests
{
    private static Color Solid(IBrush? b) => Assert.IsAssignableFrom<ISolidColorBrush>(b).Color;

    private static (MainShellWindow W, SectionTabStrip Strip) Open(string tab)
    {
        if (!System.OperatingSystem.IsWindows()) AmbientBeatLoopsTests.Setup();
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var w = new MainShellWindow();
        var strip = w.Named<SectionTabStrip>("SectionStrip")!;
        // Park the automatic nine-second sweep before attachment. Each test opts in below.
        strip.AmbientTierOverride = false;
        w.Show();
        w.ShowTab(tab);
        Dispatcher.UIThread.RunJobs();
        HeadlessFrame.Publish(w);
        return (w, w.Named<SectionTabStrip>("SectionStrip")!);
    }

    [Fact]
    public async Task PillsWearTheirFluentGlyphInTheTabTintAndTheTrayIsSunken()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            CoreSettings.Current.MotionLevel = MotionLevel.Off;   // restored by the isolation hook
            MainShellWindow? w = null;
            try
            {
                (w, var strip) = Open("quests");
                var hue = NavStripRules.Accent(NavSections.SectionForTab("quests"));

                // Glyph (wave 3): every pill IconMap knows wears its Fluent icon, rest in its tint.
                foreach (var key in strip.PillKeys)
                {
                    var p = strip.Part(key)!;
                    var icon = IconMap.ForTab(key);
                    if (icon == null) { Assert.Null(p.Glyph); continue; }
                    Assert.Equal(icon.Value.Kind, p.Glyph!.Kind);
                    Assert.Equal(NavStripRules.GlyphSize, p.Glyph.Size);
                }
                var studio = strip.Part("achievements")!;
                var presets = strip.Part("quests")!;
                Assert.Equal(NavStripRules.RestGlyphOn(hue, studio.Tint), Solid(studio.Glyph!.Foreground));
                Assert.Equal(NavStripRules.ActiveGlyphOn(hue, presets.Tint), Solid(presets.Glyph!.Foreground));

                // Depth (wave 10): the sunken tray's floor and its 9 px absolute top band.
                Assert.Equal(Color.Parse("#FF120D20"), Solid(strip.TrayFloorBrush));
                var top = Assert.IsType<LinearGradientBrush>(strip.TrayWellTopBrush);
                Assert.Equal(RelativeUnit.Absolute, top.EndPoint.Unit);
                Assert.Equal(DepthLaw.WellPx, top.EndPoint.Point.Y);
                Assert.Equal(Color.Parse("#A6000000"), top.GradientStops[0].Color);

                // Declutter wave 1: a rest pill has no face, so no drop band either; the pointer
                // raises it on a hue-tinted drop (0x9E = ShadowAlpha).
                Assert.Equal(0, strip.PillFaceTravel("achievements"));
                Assert.Equal(0, strip.PillDropLength("achievements"));
                strip.FxHoverForTests("achievements", true);
                Assert.Equal(DepthLaw.RaisedPx + DepthLaw.HoverLiftPx, strip.PillDropLength("achievements"));
                strip.FxHoverForTests("achievements", false);
                Assert.Equal(0, strip.PillDropLength("achievements"));
                var drop = Assert.IsType<LinearGradientBrush>(strip.PillDropBrush("achievements"));
                Assert.Equal(0x9E, drop.GradientStops[0].Color.A);
                Assert.Equal(NavStripPaint.Mix(DepthLaw.NeutralShadowInk, hue.ToUInt32(), DepthLaw.ShadowHuePull) & 0xFFFFFF,
                    drop.GradientStops[0].Color.ToUInt32() & 0xFFFFFF);

                // The lit pill is pressed in: face sunk, no drop, the fill sunk with the pressed bevel.
                Assert.Equal(DepthLaw.ActiveSinkPx, strip.PillFaceTravel("quests"));
                Assert.Equal(0, strip.PillDropLength("quests"));
                Assert.Equal(DepthLaw.ActiveSinkPx, strip.ActiveFillSink);
                Assert.IsType<LinearGradientBrush>(strip.ActivePressLayer.BorderBrush);

                // Pressing a rest pill drops it PressTravelPx and takes its drop band away.
                strip.DepthPressForTests("achievements", true);
                Assert.Equal(DepthLaw.PressTravelPx, strip.PillFaceTravel("achievements"));
                Assert.Equal(0, strip.PillDropLength("achievements"));
                strip.DepthPressForTests("achievements", false);
                Assert.Equal(0, strip.PillFaceTravel("achievements"));

                // Choosing moves the glyph colours and the sink with the lit pill.
                studio.Pill.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(NavStripRules.ActiveGlyphOn(hue, studio.Tint), Solid(studio.Glyph!.Foreground));
                Assert.Equal(NavStripRules.RestGlyphOn(hue, presets.Tint), Solid(presets.Glyph!.Foreground));
                Assert.Equal(DepthLaw.ActiveSinkPx, strip.PillFaceTravel("achievements"));
                Assert.Equal(0, strip.PillDropLength("quests"));   // dark again: no face, no drop
            }
            finally { w?.Close(); }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task HoverLiftsByMotionLevelChooseBurstsAndTheSheenClockFollowsVisibility()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            var sheenTime = new ConditioningControlPanel.Avalonia.Platform.StartupLadder.TestClock();
            SectionTabStrip.SheenTime = sheenTime;
            CoreSettings.Current.MotionLevel = MotionLevel.Full;   // restored by the isolation hook
            MainShellWindow? w = null;
            try
            {
                (w, var strip) = Open("quests");
                // Keep the real nine-second timer parked until its lifecycle is tested below.
                strip.AmbientTierOverride = false;
                strip.UpdateSheenClock();

                // The real pointer path (P04): moving onto a rest pill lifts it, pressing drops
                // its face, releasing springs it back and chooses it.
                HeadlessInput.RenderLiveTree(w);
                var ramp0 = strip.Part("enhancements")!.Pill;
                var at = ramp0.TranslatePoint(new Point(ramp0.Bounds.Width / 2, ramp0.Bounds.Height / 2), w)!.Value;
                w.MouseMove(at);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(-NavStripMotion.HoverLiftPx, strip.PillHover("enhancements").Lift);
                w.MouseMove(new Point(1, 1));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(0, strip.PillHover("enhancements").Lift);
                w.MouseMove(at);
                Dispatcher.UIThread.RunJobs();
                w.MouseDown(at, MouseButton.Left);
                Assert.Equal(DepthLaw.PressTravelPx, strip.PillFaceTravel("enhancements"));
                w.MouseUp(at, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("enhancements", strip.ActivePillKey);
                Assert.Equal(DepthLaw.ActiveSinkPx, strip.PillFaceTravel("enhancements"));
                w.MouseMove(new Point(1, 1));
                Dispatcher.UIThread.RunJobs();
                strip.Part("quests")!.Pill.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                strip.FxHoverForTests("quests", false);
                w.UpdateLayout();

                // Hover (wave 7): Full lifts and grows, Reduced lifts only, Off never moves; the
                // lit pill rides the fill and keeps still. Hover lengthens the drop band.
                strip.FxHoverForTests("achievements", true);
                Assert.Equal((-NavStripMotion.HoverLiftPx, NavStripMotion.HoverScale), strip.PillHover("achievements"));
                Assert.Equal(DepthLaw.RaisedPx + DepthLaw.HoverLiftPx, strip.PillDropLength("achievements"));
                strip.FxHoverForTests("achievements", false);
                Assert.Equal((0d, 1d), strip.PillHover("achievements"));
                strip.FxHoverForTests("quests", true);
                Assert.Equal((0d, 1d), strip.PillHover("quests"));
                CoreSettings.Current.MotionLevel = MotionLevel.Reduced;
                strip.FxHoverForTests("enhancements", true);
                Assert.Equal((-NavStripMotion.HoverLiftPx, 1d), strip.PillHover("enhancements"));
                CoreSettings.Current.MotionLevel = MotionLevel.Off;
                strip.FxHoverForTests("programs", true);
                Assert.Equal((0d, 1d), strip.PillHover("programs"));

                // Choose (wave 7): a burst in the hue at Full, none at Off.
                int bursts = strip.BurstsFired;   // the pointer path above chose two pills at Full
                Assert.Equal(2, bursts);
                strip.Part("enhancements")!.Pill.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(bursts, strip.BurstsFired);
                CoreSettings.Current.MotionLevel = MotionLevel.Full;
                w.UpdateLayout();
                strip.Part("achievements")!.Pill.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(bursts + 1, strip.BurstsFired);

                // Sheen (wave 7): one sweep across the lit pill; the clock runs only on Full with
                // an ambient tier while shown and attached (P01/P65).
                w.UpdateLayout();
                Assert.False(strip.SheenClockRunning);
                Assert.Equal(0, strip.SheensRun);
                Assert.True(strip.SweepSheen());
                Assert.Equal(1, strip.SheensRun);
                strip.AmbientTierOverride = true;
                strip.UpdateSheenClock();
                Assert.True(strip.SheenClockRunning);
                sheenTime.Advance(System.TimeSpan.FromMilliseconds(NavStripMotion.SheenEveryMs));
                Assert.Equal(2, strip.SheensRun);
                strip.IsVisible = false;
                Assert.False(strip.SheenClockRunning);
                sheenTime.Advance(System.TimeSpan.FromMilliseconds(NavStripMotion.SheenEveryMs));
                Assert.Equal(2, strip.SheensRun);
                strip.IsVisible = true;
                Assert.True(strip.SheenClockRunning);
                strip.AmbientTierOverride = false;
                strip.UpdateSheenClock();
                Assert.False(strip.SheenClockRunning);
                strip.AmbientTierOverride = true;
                strip.UpdateSheenClock();
                w.Close();
                Dispatcher.UIThread.RunJobs();
                Assert.False(strip.SheenClockRunning);
                w = null;
            }
            finally { w?.Close(); }
            return Task.CompletedTask;
        });
    }
}
