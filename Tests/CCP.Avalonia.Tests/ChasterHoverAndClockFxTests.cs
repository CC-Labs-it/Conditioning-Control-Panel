using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaster;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Chaster hover lift, hero clock glow and count-up, StatRun pop, and CapBloom
/// (WPF ChasterTabView.Fx.cs:80-89, :161-182, :899-911, ChasterTabView.xaml.cs:331-399, :869-902).</summary>
public sealed class ChasterHoverAndClockFxTests
{
    private sealed class FakeChaster : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(r.RequestUri!.AbsolutePath == "/locks"
                ? "[{\"_id\":\"l1\",\"title\":\"Test Cage\",\"status\":\"locked\",\"role\":\"wearer\",\"endDate\":\"" + DateTime.UtcNow.AddDays(12).AddHours(4).ToString("o") + "\"}]" : "{}") });
    }

    private sealed class SteppedClock : TimeProvider
    {
        private long _ticks = TimeSpan.FromSeconds(10).Ticks;
        public override long GetTimestamp() => _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public void Step(double s) { _ticks += (long)Math.Round(s * TimeSpan.TicksPerSecond); BeatLoop.StepAll(); }
    }

    private static double ScaleOf(Control c) => c.RenderTransform is ScaleTransform s ? s.ScaleX
        : c.RenderTransform is TransformGroup g ? g.Children.OfType<ScaleTransform>().FirstOrDefault()?.ScaleX ?? 1.0 : 1.0;
    private static Point CenterIn(Window w, Control c) => c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), w)!.Value;
    private static void Settle() => Dispatcher.UIThread.RunJobs();

    private static Task Run(Action<ChasterTabView, Window, ChasterService, SteppedClock, AppSettings> body) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            var settingsService = new SettingsService(); CoreSettings.ServiceProvider = () => settingsService;
            var s = CoreSettings.Current;
            var old = (s.MotionLevel, s.GentleVisuals, s.PerformanceMode, s.AutoPerformanceMode, s.ChasterLockId, s.ChasterTabEnabled, s.ChasterConsentSeen, s.ChasterPrices);
            var (oldProbe, oldTime, clock) = (UiMotionPreference.OsProbe, BeatLoop.Time, new SteppedClock());
            (s.MotionLevel, s.GentleVisuals, s.PerformanceMode, s.AutoPerformanceMode, s.ChasterLockId, s.ChasterTabEnabled, s.ChasterConsentSeen) = (MotionLevel.Full, false, false, false, "l1", false, false);
            (UiMotionPreference.OsProbe, UiMotionPreference.CacheStamp, BeatLoop.Time) = (() => true, long.MinValue, clock);
            var (dir, oldSandbox) = (Directory.CreateTempSubdirectory("ccp-chaster-fx-").FullName, Environment.GetEnvironmentVariable("CCP_USERDATA_DIR"));
            Environment.SetEnvironmentVariable("CCP_USERDATA_DIR", dir); SecretStore.Seed();
            var tokens = new SecretChasterTokenStore(); tokens.Write(new ChasterStoredTokens("acc", "ref", DateTime.UtcNow.AddHours(1)));
            var chaster = new ChasterService(new ChasterClient(new FakeChaster()), tokens, Path.Combine(dir, "chaster_tab.json"),
                () => new ChasterOptions(s.ChasterTabEnabled, s.ChasterLockId, new HashSet<string>(s.ChasterPrices ?? new List<string>())));
            ChasterHead.Service = chaster; await chaster.RefreshLockAsync();
            var tab = new ChasterTabView(); var w = new Window { Width = 1100, Height = 1100, Content = tab };
            try { w.Show(); Settle(); body(tab, w, chaster, clock, s); }
            finally
            {
                w.Close(); Settle(); chaster.CancelLink(); ChasterHead.Service = null; chaster.Dispose(); tokens.Clear();
                (BeatLoop.Time, UiMotionPreference.OsProbe, UiMotionPreference.CacheStamp) = (oldTime, oldProbe, long.MinValue);
                (s.MotionLevel, s.GentleVisuals, s.PerformanceMode, s.AutoPerformanceMode, s.ChasterLockId, s.ChasterTabEnabled, s.ChasterConsentSeen, s.ChasterPrices) = old;
                Environment.SetEnvironmentVariable("CCP_USERDATA_DIR", oldSandbox); AmbientFxCanvas.Env.RaiseMotionGateChanged();
                try { Directory.Delete(dir, true); } catch { }
            }
        });

    [Fact]
    public Task StatAndPresetCards_HoverLift_ObeysMotionGates_AndRechecksOnHide() => Run((tab, w, _, clock, s) =>
    {
        var (statTab, statToday) = (tab.FindControl<Border>("StatTab")!, tab.FindControl<Border>("StatToday")!);
        var (presetGentle, presetStrict) = (tab.FindControl<ToggleButton>("BtnPresetGentle")!, tab.FindControl<ToggleButton>("BtnPresetStrict")!);
        w.MouseMove(CenterIn(w, statTab)); Settle();
        clock.Step(0.075); Assert.InRange(ScaleOf(statTab), 1.005, 1.019);
        clock.Step(0.1); Assert.Equal(1.02, ScaleOf(statTab), 3);
        w.MouseMove(new Point(4, 4)); Settle();
        clock.Step(0.075); Assert.InRange(ScaleOf(statTab), 1.001, 1.015);
        clock.Step(0.1); Assert.Equal(1.0, ScaleOf(statTab), 3);
        w.MouseMove(CenterIn(w, presetGentle)); Settle(); clock.Step(0.16); Assert.Equal(1.02, ScaleOf(presetGentle), 3);
        w.MouseMove(new Point(4, 4)); Settle(); clock.Step(0.16); Assert.Equal(1.0, ScaleOf(presetGentle), 3);
        // Gentle visuals (Reduced motion, AllowTransitions still true): animates smoothly.
        s.GentleVisuals = true; AmbientFxCanvas.Env.RaiseMotionGateChanged();
        w.MouseMove(CenterIn(w, presetStrict)); Settle();
        clock.Step(0.075); Assert.InRange(ScaleOf(presetStrict), 1.005, 1.019);
        clock.Step(0.1); Assert.Equal(1.02, ScaleOf(presetStrict), 3);
        w.MouseMove(new Point(4, 4)); Settle(); clock.Step(0.16); Assert.Equal(1.0, ScaleOf(presetStrict), 3);
        // Off: snaps immediately with no running BeatLoop on the tab.
        (s.GentleVisuals, s.MotionLevel) = (false, MotionLevel.Off); AmbientFxCanvas.Env.RaiseMotionGateChanged();
        int runningBefore = BeatLoop.Running.Count(b => ReferenceEquals(b.Owner, tab));
        w.MouseMove(CenterIn(w, statToday)); Settle();
        Assert.Equal(1.02, ScaleOf(statToday), 3);
        Assert.Equal(runningBefore, BeatLoop.Running.Count(b => ReferenceEquals(b.Owner, tab)));
        w.MouseMove(new Point(4, 4)); Settle(); Assert.Equal(1.0, ScaleOf(statToday), 3);
        // Recheck after hide without mouse leave: scale resets cleanly to 1.0.
        s.MotionLevel = MotionLevel.Full; AmbientFxCanvas.Env.RaiseMotionGateChanged();
        w.MouseMove(CenterIn(w, statTab)); Settle(); clock.Step(0.16); Assert.Equal(1.02, ScaleOf(statTab), 3);
        tab.FindControl<StackPanel>("NumbersPanel")!.IsVisible = false; Settle();
        clock.Step(0.2); Assert.Equal(1.0, ScaleOf(statTab), 3);
    });

    [Fact]
    public Task HeroClock_GlowDigits_FollowsPerformanceTierAndGlowColor() => Run((tab, _, _, _, s) =>
    {
        var heroClock = tab.FindControl<StackPanel>("HeroClock")!;
        tab.OnTabShown(); Settle();
        var glow = Assert.IsType<DropShadowEffect>(heroClock.Effect);
        Assert.Equal(0.45, glow.Opacity, 3);
        Assert.Equal(Math.Min(22, AmbientFxCanvas.Env.MaxGlowBlurRadius(AmbientFxCanvas.Env.CurrentTier)), glow.BlurRadius, 3);
        Assert.Equal(AmbientFxCanvas.Env.GlowColor, glow.Color);
        s.PerformanceMode = true; AmbientFxCanvas.Env.RaiseMotionGateChanged(); Settle(); Assert.Null(heroClock.Effect);
        s.PerformanceMode = false; AmbientFxCanvas.Env.RaiseMotionGateChanged(); Settle(); Assert.IsType<DropShadowEffect>(heroClock.Effect);
    });

    [Fact]
    public Task HeroClock_CountUp_AnimatesLeadDigitOnShow_HoldsAgainstTick_AndSnapsUnderOffOrHide() => Run((tab, _, _, clock, s) =>
    {
        var heroClock = tab.FindControl<StackPanel>("HeroClock")!;
        var lead = heroClock.Children.OfType<TextBlock>().First();
        Assert.Equal("12", lead.Text);
        tab.OnTabShown(); Assert.Equal("0", lead.Text);
        clock.Step(0.45); Assert.Equal("9", lead.Text);
        tab.PaintHeroClock(); Assert.Equal("9", lead.Text);
        clock.Step(0.5); Assert.Equal("12", lead.Text);
        Assert.DoesNotContain(BeatLoop.Running, b => ReferenceEquals(b.Owner, heroClock));
        tab.OnTabShown(); clock.Step(0.2); Assert.NotEqual("12", lead.Text);
        PanicSurfaces.All.Single(x => x.Id == "chaster-trailer").Stop(null); Assert.Equal("12", lead.Text);
        tab.OnTabShown(); clock.Step(0.2); Assert.NotEqual("12", lead.Text);
        tab.IsVisible = false; Settle(); Assert.Equal("12", lead.Text);
        Assert.DoesNotContain(BeatLoop.Running, b => ReferenceEquals(b.Owner, heroClock));
        tab.IsVisible = true; Settle();
        s.MotionLevel = MotionLevel.Off; AmbientFxCanvas.Env.RaiseMotionGateChanged();
        tab.OnTabShown(); Assert.Equal("12", lead.Text);
        Assert.DoesNotContain(BeatLoop.Running, b => ReferenceEquals(b.Owner, heroClock));
    });

    [Fact]
    public Task StatRunPop_And_CapBloom_AnimateUnderFull_AndSkipUnderOff() => Run((tab, w, chaster, clock, s) =>
    {
        var statRun = tab.FindControl<Border>("StatRun")!;
        var bloom = Assert.IsType<Border>(tab.FindControl<Border>("CapBloom"));
        tab.FindControl<Panel>("CapTrack")!.Width = 200; Settle();
        var p = CenterIn(w, statRun);
        w.MouseMove(p); Settle(); w.MouseDown(p, MouseButton.Left); w.MouseUp(p, MouseButton.Left); Settle();
        clock.Step(0.133); Assert.True(ScaleOf(statRun) > 1.03, $"Expected StatRun pop above 1.03, got {ScaleOf(statRun)}");
        w.MouseMove(new Point(4, 4)); Settle(); clock.Step(0.35); Assert.Equal(1.0, ScaleOf(statRun), 3);
        s.ChasterTabEnabled = true; s.ChasterPrices = new List<string> { "attention" };
        Assert.True(chaster.Note("attention").Booked);
        tab.RefreshNumbers();
        Assert.True(bloom.Width > 0); Assert.Equal(0, bloom.Opacity, 3);
        clock.Step(0.40); Assert.Equal(0, bloom.Opacity, 3);
        clock.Step(0.20); Assert.Equal(1.0, bloom.Opacity, 2);
        clock.Step(0.50); Assert.Equal(0, bloom.Opacity, 3);
        s.MotionLevel = MotionLevel.Off; AmbientFxCanvas.Env.RaiseMotionGateChanged();
        Assert.True(chaster.Note("attention").Booked);
        tab.RefreshNumbers(); clock.Step(0.60); Assert.Equal(0, bloom.Opacity, 3);
    });
    /// <summary>WPF ChasterTabView.xaml:449: the tag's press is StatRun_Click (xaml.cs:894-902), so the run card
    /// pops with it, as when the run card itself is pressed.</summary>
    [Fact]
    public Task PaperTagPressPopsTheRunCardAsWpf() => Run((tab, _, _, clock, _) =>
    {
        var tag = tab.FindControl<Button>("PaperTag")!;
        var statRun = tab.FindControl<Border>("StatRun")!;
        tag.IsVisible = true;
        Assert.False(tag.Focusable);   // WPF's tag is a Grid: no keyboard stop
        tag.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        clock.Step(0.133);
        Assert.True(ScaleOf(statRun) > 1.03, $"Expected StatRun pop above 1.03, got {ScaleOf(statRun)}");
    });

    [Fact]
    public Task PaperTagPopAndTug_StopOnPanic() => Run((tab, _, _, clock, _) =>
    {
        var tag = tab.FindControl<Button>("PaperTag")!;
        tag.IsVisible = true;
        tag.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        clock.Step(0.102);
        Assert.True(ScaleOf(tag) > 1.01);
        Assert.Equal(new RelativePoint(0.5, 0, RelativeUnit.Relative), tag.RenderTransformOrigin);
        Assert.True(tab.TagDrop > 0);
        PanicSurfaces.All.Single(x => x.Id == "chaster-trailer").Stop(null);
        Assert.Equal(1, ScaleOf(tag), 3);
        Assert.Equal(0, tab.TagDrop, 3);
        clock.Step(0.1);
        Assert.Equal(0, tab.TagDrop, 3);
    });

}
