using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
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

/// <summary>Chaster FxBooked, FxLinking and FxLinked bursts plus panic and close stop paths
/// (WPF ChasterTabView.xaml.cs:163, 169, 912 and ChasterTabView.Fx.cs:662, 756, 769).</summary>
public sealed class ChasterBurstEventsTests
{
    private static readonly Color CostColour = Color.FromRgb(0xFF, 0x6B, 0x8A), EarnColour = Color.FromRgb(0x5F, 0xFF, 0xD0), JackpotColour = Color.FromRgb(0xE0, 0xB0, 0x52);

    private sealed class FakeChaster : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                r.RequestUri!.AbsolutePath.EndsWith("/chaster/token", StringComparison.Ordinal)
                    ? "{\"access_token\":\"acc\",\"refresh_token\":\"ref\",\"expires_in\":3600,\"refresh_expires_in\":0}"
                    : r.RequestUri.AbsolutePath == "/locks"
                        ? "[{\"_id\":\"l1\",\"title\":\"Test Cage\",\"status\":\"locked\",\"role\":\"wearer\",\"startDate\":\""
                          + DateTime.UtcNow.AddDays(-2).ToString("o") + "\",\"endDate\":\"" + DateTime.UtcNow.AddDays(5).ToString("o") + "\"}]"
                        : "{}") });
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
    private static PerimeterCometAdorner? Comet(Control c) => AdornerLayer.GetAdornerLayer(c)?.Children
        .OfType<PerimeterCometAdorner>().SingleOrDefault(a => AdornerLayer.GetAdornedElement(a) == c);
    private static Color RingColour(Canvas rings) => ((ISolidColorBrush)rings.Children.OfType<Ellipse>().First().Stroke!).Color;
    private static void StopPanic() => PanicSurfaces.All.Single(x => x.Id == "chaster-trailer").Stop(null);

    private static Task Run(bool linked, Func<ChasterTabView, Window, ChasterService, SteppedClock, Task> body) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            var (settingsService, oldSettings) = (new SettingsService(), CoreSettings.ServiceProvider);
            var (oldProbe, oldTime, clock) = (UiMotionPreference.OsProbe, BeatLoop.Time, new SteppedClock());
            var (oldShell, oldApi) = (ExternalOpener.Shell, Environment.GetEnvironmentVariable(ChasterHead.EnvVar));
            var (dir, oldSandbox) = (Directory.CreateTempSubdirectory("ccp-chaster-bursts-").FullName, Environment.GetEnvironmentVariable("CCP_USERDATA_DIR"));
            var (oldService, oldShow, oldLockdown) = (ChasterHead.Service, AmbientFxCanvas.Env.ShowRunning, AmbientFxCanvas.Env.LockdownRunning);
            var s = settingsService.Current;
            var old = (s.MotionLevel, s.GentleVisuals, s.PerformanceMode, s.AutoPerformanceMode, s.ChasterLockId, s.ChasterTabEnabled, s.ChasterPrices);
            SecretChasterTokenStore? tokens = null;
            ChasterService? chaster = null;
            Window? w = null;
            try
            {
                CoreSettings.ServiceProvider = () => settingsService;
                (s.MotionLevel, s.GentleVisuals, s.PerformanceMode, s.AutoPerformanceMode) = (MotionLevel.Full, false, false, false);
                (s.ChasterLockId, s.ChasterTabEnabled, s.ChasterPrices) = ("l1", true, new List<string> { "attention", "session" });
                (UiMotionPreference.OsProbe, UiMotionPreference.CacheStamp, BeatLoop.Time) = (() => true, long.MinValue, clock);
                AmbientFxCanvas.Env.SetShowRunning(false);
                AmbientFxCanvas.Env.SetLockdownRunning(false);
                Dispatcher.UIThread.RunJobs();
                Environment.SetEnvironmentVariable("CCP_USERDATA_DIR", dir);
                Environment.SetEnvironmentVariable(ChasterHead.EnvVar, "http://127.0.0.1:47899");
                SecretStore.Seed();
                tokens = new SecretChasterTokenStore();
                if (linked) tokens.Write(new ChasterStoredTokens("acc", "ref", DateTime.UtcNow.AddHours(1)));
                chaster = new ChasterService(new ChasterClient(new FakeChaster()), tokens, System.IO.Path.Combine(dir, "chaster_tab.json"),
                    () => new ChasterOptions(s.ChasterTabEnabled, s.ChasterLockId, new HashSet<string>(s.ChasterPrices ?? new List<string>())));
                ChasterHead.Service = chaster;
                if (linked) await chaster.RefreshLockAsync();
                var tab = new ChasterTabView();
                w = new Window { Width = 1100, Height = 1100, Content = tab };
                w.Show(); Dispatcher.UIThread.RunJobs();
                await body(tab, w, chaster, clock);
            }
            finally
            {
                w?.Close(); Dispatcher.UIThread.RunJobs();
                chaster?.CancelLink(); ChasterHead.Service = oldService; chaster?.Dispose(); tokens?.Clear();
                ExternalOpener.Shell = oldShell;
                (BeatLoop.Time, UiMotionPreference.OsProbe, UiMotionPreference.CacheStamp) = (oldTime, oldProbe, long.MinValue);
                AmbientFxCanvas.Env.SetShowRunning(oldShow);
                AmbientFxCanvas.Env.SetLockdownRunning(oldLockdown);
                (s.MotionLevel, s.GentleVisuals, s.PerformanceMode, s.AutoPerformanceMode, s.ChasterLockId, s.ChasterTabEnabled, s.ChasterPrices) = old;
                CoreSettings.ServiceProvider = oldSettings;
                Environment.SetEnvironmentVariable("CCP_USERDATA_DIR", oldSandbox);
                Environment.SetEnvironmentVariable(ChasterHead.EnvVar, oldApi);
                AmbientFxCanvas.Env.RaiseMotionGateChanged();
                Dispatcher.UIThread.RunJobs();
                try { Directory.Delete(dir, true); } catch { }
            }
        });

    [Fact]
    public Task Booking_FiresFxBooked_WithBookingColour_PopsAndSparks() => Run(linked: true, async (tab, _, chaster, clock) =>
    {
        var (sparks, rings, title) = (tab.FindControl<AmbientFxCanvas>("BurstLayer")!, tab.FindControl<Canvas>("ShockwaveCanvas")!, tab.FindControl<LockTitle>("HeroTitle")!);
        var (balance, paperTag, tagAmount, calTag) = (tab.FindControl<TextBlock>("TxtBalance")!, tab.FindControl<Button>("PaperTag")!, tab.FindControl<TextBlock>("TxtTagAmount")!, tab.FindControl<Border>("CalendarTag")!);
        var tonightRing = tab.FindControl<Panel>("Calendar")!.Children.OfType<Border>().Select(b => b.Child).OfType<Panel>()
            .SelectMany(p => p.Children.OfType<Ellipse>()).Single(e => Equals(e.Tag, "tonight-ring"));

        Assert.True(chaster.Note("attention").Booked);
        Dispatcher.UIThread.RunJobs();
        clock.Step(0.133);
        Assert.True(sparks.BurstCount > 0);
        Assert.Equal(2, rings.Children.Count);
        Assert.Equal(CostColour, RingColour(rings));
        Assert.True(ScaleOf(balance) > 1.05 && ScaleOf(paperTag) > 1.01 && ScaleOf(tagAmount) > 1.04);
        Assert.True(calTag.IsVisible && ScaleOf(calTag) > 1.05 && ScaleOf(tonightRing) > 1.05);
        Assert.True(tab.CalendarSheetAngle < -1.5);
        Assert.True(title.IsTicking);

        StopPanic();
        Assert.True(chaster.Note("session").Booked);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((2, EarnColour), (rings.Children.Count, RingColour(rings)));

        StopPanic();
        Assert.True(chaster.Note("attention").Booked); Dispatcher.UIThread.RunJobs(); StopPanic();
        Assert.True(chaster.Wipe().Booked); Dispatcher.UIThread.RunJobs();
        Assert.Equal((2, JackpotColour), (rings.Children.Count, RingColour(rings)));

        StopPanic();
        Assert.False(chaster.Note("typo").Booked); Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, sparks.BurstCount);
        Assert.Empty(rings.Children);
        await Task.CompletedTask;
    });

    [Fact]
    public Task LinkStartAndSuccess_FireFxLinkingCometAndFxLinkedShower() => Run(linked: false, async (tab, _, chaster, _) =>
    {
        var (hero, sparks, rings) = (tab.FindControl<Border>("HeroCard")!, tab.FindControl<AmbientFxCanvas>("BurstLayer")!, tab.FindControl<Canvas>("ShockwaveCanvas")!);
        var opened = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var linked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnLinked() => linked.TrySetResult();
        ExternalOpener.Shell = url => { opened.TrySetResult(url); return true; };
        chaster.LinkChanged += OnLinked;
        try
        {
            tab.FindControl<Button>("BtnLink")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            var comet = Assert.IsType<PerimeterCometAdorner>(Comet(hero));
            Assert.True(comet.IsLapping);

            var query = new Uri(await opened.Task.WaitAsync(TimeSpan.FromSeconds(5))).Query.TrimStart('?').Split('&')
                .Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
            using var http = new HttpClient();
            using var resp = await http.GetAsync($"http://localhost:{ChasterService.LoopbackPort}/callback?code=ok&state={Uri.EscapeDataString(query["state"])}");
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            await linked.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var linkingRow = tab.FindControl<Control>("LinkingRow")!;
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while ((chaster.IsLinking || linkingRow.IsVisible) && DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); await Task.Delay(5); }
            Dispatcher.UIThread.RunJobs();

            Assert.True(chaster.IsLinked);
            Assert.Null(Comet(hero));
            Assert.False(comet.IsTicking);
            Assert.True(sparks.BurstCount >= 70);
            Assert.Equal((2, JackpotColour), (rings.Children.Count, RingColour(rings)));
        }
        finally { chaster.LinkChanged -= OnLinked; }
    });

    [Fact]
    public Task MotionGentleAndPanelQuietGates_BlockAndStopBurstsAndComet() => Run(linked: true, async (tab, _, chaster, clock) =>
    {
        var (hero, sparks, rings, balance, title) = (tab.FindControl<Border>("HeroCard")!, tab.FindControl<AmbientFxCanvas>("BurstLayer")!, tab.FindControl<Canvas>("ShockwaveCanvas")!, tab.FindControl<TextBlock>("TxtBalance")!, tab.FindControl<LockTitle>("HeroTitle")!);
        var showLinking = typeof(ChasterTabView).GetMethod("ShowLinking", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var s = CoreSettings.Current;

        // Dropping below MotionLevel.Full during PlayEntry() stops the title entry clock immediately.
        title.PlayEntry();
        Assert.True(title.IsTicking);

        // MotionLevel.Reduced: no sparks, no linking comet, no sheet nudge, no jolt; transitions (rings + pops) still run.
        s.MotionLevel = MotionLevel.Reduced; AmbientFxCanvas.Env.RaiseMotionGateChanged();
        Assert.False(title.IsTicking);
        showLinking.Invoke(tab, new object[] { true });
        Assert.Null(Comet(hero));
        Assert.True(chaster.Note("attention").Booked); Dispatcher.UIThread.RunJobs(); clock.Step(0.133);
        Assert.Equal(0, sparks.BurstCount);
        Assert.Equal(2, rings.Children.Count);
        Assert.True(ScaleOf(balance) > 1.05);
        Assert.Equal(-1.5, tab.CalendarSheetAngle, 3);
        Assert.False(title.IsTicking);

        // Switching to MotionLevel.Off stops active rings and pops immediately and blocks new transitions.
        s.MotionLevel = MotionLevel.Off; AmbientFxCanvas.Env.RaiseMotionGateChanged();
        Assert.Empty(rings.Children);
        Assert.DoesNotContain(BeatLoop.Running, b => b.Owner == rings);
        Assert.Equal(1.0, ScaleOf(balance), 3);
        Assert.True(chaster.Note("session").Booked); Dispatcher.UIThread.RunJobs(); clock.Step(0.133);
        Assert.Equal(0, sparks.BurstCount); Assert.Empty(rings.Children); Assert.Equal(1.0, ScaleOf(balance), 3);

        // GentleVisuals caps to Reduced: stops active sparks, jolt and linking comet cleanly.
        s.MotionLevel = MotionLevel.Full; AmbientFxCanvas.Env.RaiseMotionGateChanged();
        Assert.NotNull(Comet(hero));
        Assert.True(chaster.Note("attention").Booked); Dispatcher.UIThread.RunJobs(); clock.Step(0.133);
        Assert.True(sparks.BurstCount > 0 && title.IsTicking);
        s.GentleVisuals = true; AmbientFxCanvas.Env.RaiseMotionGateChanged();
        Assert.Null(Comet(hero));
        Assert.Equal(0, sparks.BurstCount);
        Assert.False(sparks.IsRunning);
        Assert.False(title.IsTicking);
        s.GentleVisuals = false; AmbientFxCanvas.Env.RaiseMotionGateChanged();

        // PanelQuiet (engine or Lockdown running): stops and blocks linking comet and BurstAt sparks.
        Assert.NotNull(Comet(hero));
        Assert.True(chaster.Note("attention").Booked); Dispatcher.UIThread.RunJobs();
        Assert.True(sparks.BurstCount > 0);
        AmbientFxCanvas.Env.SetShowRunning(true); Dispatcher.UIThread.RunJobs();
        Assert.Null(Comet(hero));
        Assert.Equal(0, sparks.BurstCount);
        Assert.False(sparks.IsRunning);
        StopPanic();
        Assert.True(chaster.Note("session").Booked); Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, sparks.BurstCount);
        Assert.Equal(2, rings.Children.Count);

        // Panic while PanelQuiet stops a calendar sheet swing's BeatLoop immediately too.
        Assert.Contains(BeatLoop.Running, b => b.Owner == tab.FindControl<Panel>("CalendarRow"));
        StopPanic();
        Assert.DoesNotContain(BeatLoop.Running, b => b.Owner == tab.FindControl<Panel>("CalendarRow"));
        Assert.Equal(-1.5, tab.CalendarSheetAngle, 3);

        showLinking.Invoke(tab, new object[] { false });
        AmbientFxCanvas.Env.SetShowRunning(false); Dispatcher.UIThread.RunJobs();
        await Task.CompletedTask;
    });

    [Fact]
    public Task PanicAndClose_StopActiveBurstsAndComet_AndBeatQueuedStarts() => Run(linked: true, async (tab, w, chaster, clock) =>
    {
        var (hero, sparks, rings, balance, title) = (tab.FindControl<Border>("HeroCard")!, tab.FindControl<AmbientFxCanvas>("BurstLayer")!, tab.FindControl<Canvas>("ShockwaveCanvas")!, tab.FindControl<TextBlock>("TxtBalance")!, tab.FindControl<LockTitle>("HeroTitle")!);
        var showLinking = typeof(ChasterTabView).GetMethod("ShowLinking", BindingFlags.NonPublic | BindingFlags.Instance)!;

        // Active FxLinking comet stops on panic, and neither a queued comet post nor a post-panic MotionGateChanged revives it.
        showLinking.Invoke(tab, new object[] { true });
        var comet = Assert.IsType<PerimeterCometAdorner>(Comet(hero));
        Assert.True(comet.IsLapping);
        AmbientFxCanvas.Env.SetShowRunning(true); // simulates engine stopping during panic -> queues MotionGateChanged
        StopPanic();
        AmbientFxCanvas.Env.SetShowRunning(false);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(Comet(hero));
        Assert.False(comet.IsTicking);

        tab.IsVisible = false; tab.IsVisible = true; StopPanic(); Dispatcher.UIThread.RunJobs();
        Assert.Null(Comet(hero));
        showLinking.Invoke(tab, new object[] { false });

        // Active FxBooked (sparks, rings, pops, jolt) stops on panic, and queued booking refreshes text without firing bursts.
        Assert.True(chaster.Note("attention").Booked); Dispatcher.UIThread.RunJobs(); clock.Step(0.133);
        Assert.True(sparks.BurstCount > 0 && rings.Children.Count == 2 && ScaleOf(balance) > 1.05 && title.IsTicking);
        StopPanic();
        Assert.Equal(0, sparks.BurstCount); Assert.False(sparks.IsRunning); Assert.Empty(rings.Children); Assert.Equal(1.0, ScaleOf(balance), 3); Assert.False(title.IsTicking);
        Assert.DoesNotContain(BeatLoop.Running, b => b.Owner == rings);

        // Direct panic during PlayEntry() stops the title entry clock immediately.
        title.PlayEntry();
        Assert.True(title.IsTicking);
        StopPanic();
        Assert.False(title.IsTicking);

        var before = balance.Text;
        Assert.True(chaster.Note("attention").Booked); StopPanic(); Dispatcher.UIThread.RunJobs(); clock.Step(0.133);
        Assert.NotEqual(before, balance.Text);
        Assert.Equal(0, sparks.BurstCount); Assert.Empty(rings.Children); Assert.Equal(1.0, ScaleOf(balance), 3); Assert.False(title.IsTicking);

        // Stale OnLinkChanged across an unlinked-to-linked transition must not leave PlayEntry ticking after panic.
        title.Text = "";
        typeof(ChasterTabView).GetMethod("OnLinkChanged", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(tab, null);
        StopPanic(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, sparks.BurstCount); Assert.Empty(rings.Children); Assert.False(title.IsTicking);

        // Clearing the calendar drops the detached tonight ring cleanly before close.
        tab.BuildCalendar(null);
        Assert.True(chaster.Note("attention").Booked); Dispatcher.UIThread.RunJobs(); clock.Step(0.133);
        StopPanic();

        // Queued booking before window close must not fire bursts or leave timers/subscriptions behind.
        Assert.True(chaster.Note("attention").Booked); w.Close(); Dispatcher.UIThread.RunJobs(); clock.Step(0.133);
        Assert.Equal(0, sparks.BurstCount); Assert.False(sparks.IsRunning); Assert.Empty(rings.Children); Assert.Equal(1.0, ScaleOf(balance), 3); Assert.False(title.IsTicking);
        Assert.DoesNotContain(BeatLoop.Running, b => b.Owner == rings || b.Owner == tab || b.Owner == tab.FindControl<Panel>("CalendarRow"));
        Assert.True(chaster.Note("session").Booked); AmbientFxCanvas.Env.RaiseMotionGateChanged(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, sparks.BurstCount); Assert.Empty(rings.Children); Assert.Null(Comet(hero));
        await Task.CompletedTask;
    });
}
