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
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaster;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Chaster slice 2: unlink, the switch + consent, pause, the rail chip's peek and glow,
/// and the hooks - all against a fake Chaster.</summary>
public sealed class ChasterTab2Tests
{
    private sealed class FakeChaster : HttpMessageHandler
    {
        public readonly List<string> Paths = new();
        /// <summary>Extra JSON members on the lock (e.g. its permissions).</summary>
        public string LockExtra = "";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            lock (Paths) Paths.Add(r.RequestUri!.AbsolutePath);
            var ends = DateTime.UtcNow.AddDays(12).AddHours(4).ToString("o");
            var body = r.RequestUri!.AbsolutePath == "/locks"
                ? "[{\"_id\":\"l1\",\"title\":\"Test Cage\",\"status\":\"locked\",\"role\":\"wearer\",\"endDate\":\"" + ends + "\"" + LockExtra + "}]"
                : "{}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    /// <summary>WPF 2b7d742d0: a pick on the page while the demo service runs never reaches the
    /// real settings (the demo picks its fake lock for itself); a real service saves it.</summary>
    [Fact]
    public Task DemoPickNeverSavesTheLockId() => AvaloniaTestDispatcher.RunAsync(() => Run((real, fake, s) =>
    {
        var dir = Directory.CreateTempSubdirectory("ccp-chaster-demo-").FullName;
        var demo = new ChasterService(new ChasterClient(fake), new SecretChasterTokenStore(), Path.Combine(dir, "chaster_tab.json"),
            () => ChasterOptions.Off) { IsDemo = true };
        var tab = new ChasterTabView();
        try
        {
            ChasterHead.Service = demo;
            tab.PickLock("demo1");
            Assert.Equal("l1", s.ChasterLockId);
            ChasterHead.Service = real;
            tab.PickLock("l2");
            Assert.Equal("l2", s.ChasterLockId);
        }
        finally
        {
            ChasterHead.Service = real;
            demo.Dispose();
            try { Directory.Delete(dir, true); } catch { }
        }
        return Task.CompletedTask;
    }));

    /// <summary>WPF RefreshSetupHint/RefreshPills after 61a331c1d and c8dead5b3: a tab that is on
    /// with no row switched on says nothing can count; once a row is on, a lock whose keyholder
    /// switched adding off says so on the line and with an "adds off" pill.</summary>
    [Fact]
    public Task SetupLineSaysNothingCountsThenAddsBlocked() => AvaloniaTestDispatcher.RunAsync(() => Run(async (chaster, fake, s) =>
    {
        s.ChasterTabEnabled = true;
        s.ChasterPrices = new List<string>();
        fake.LockExtra = ",\"permissions\":{\"grants\":[{\"resource\":\"lock.time.add\",\"subjects\":{\"wearer\":[]}}]}";
        var tab = new ChasterTabView();
        var w = new Window { Width = 1200, Height = 800, Content = tab };
        w.Show();
        try
        {
            await chaster.RefreshLockAsync();
            Dispatcher.UIThread.RunJobs();
            tab.Refresh();
            var hint = tab.FindControl<TextBlock>("SetupHint")!;
            Assert.True(hint.IsVisible);
            Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("chaster_setup_nothing"), hint.Text);

            s.ChasterPrices = new List<string> { TabPrices.All.First(p => !TabPrices.NeverPriced.Contains(p.Id)).Id };
            tab.Refresh();
            Assert.True(chaster.AddsBlocked);
            Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("chaster_state_keyholder_blocked"), hint.Text);
            Assert.Contains(ConditioningControlPanel.Localization.Loc.Get("chaster_pill_blocked"), tab.PillTexts);
        }
        finally { w.Close(); }
    }));

    /// <summary>A linked service whose options read CoreSettings, as ChasterHead's do.</summary>
    private static async Task Run(Func<ChasterService, FakeChaster, ConditioningControlPanel.Models.AppSettings, Task> body)
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = CoreSettings.Current;
        s.ChasterLockId = "l1";
        s.ChasterTabEnabled = false;
        s.ChasterConsentSeen = false;
        s.ChasterPaused = false;
        var dir = Directory.CreateTempSubdirectory("ccp-chaster2-").FullName;
        SecretStore.Seed();
        new SecretChasterTokenStore().Write(new ChasterStoredTokens("acc", "ref", DateTime.UtcNow.AddHours(1)));
        var fake = new FakeChaster();
        var chaster = new ChasterService(new ChasterClient(fake), new SecretChasterTokenStore(), Path.Combine(dir, "chaster_tab.json"),
            () => new ChasterOptions(CoreSettings.Current.ChasterTabEnabled, CoreSettings.Current.ChasterLockId,
                new HashSet<string>(CoreSettings.Current.ChasterPrices ?? new List<string>()), Paused: CoreSettings.Current.ChasterPaused));
        ChasterHead.Service = chaster;
        try { await body(chaster, fake, s); }
        finally
        {
            ChasterHead.Service = null;
            chaster.Dispose();
            new SecretChasterTokenStore().Clear();
            try { Directory.Delete(dir, true); } catch { }
            service.SaveImmediate(); CoreSettings.ServiceProvider = null;
        }
    }


    private static void Click(Window w, Control c)
    {
        c.BringIntoView();   // the consent card sits below the fold (WPF ChasterTabView.xaml:870), the switch above it
        Dispatcher.UIThread.RunJobs();
        var p = c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), w)!.Value;
        w.MouseDown(p, MouseButton.Left);
        w.MouseUp(p, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public Task EndsTooltipNamesChastersEndAndPendingAdd() => AvaloniaTestDispatcher.RunAsync(() => Run((_, _, _) =>
    {
        var tab = new ChasterTabView();
        var end = DateTime.UtcNow.AddDays(2);
        var snapshot = new LockSnapshot("l1", "Cage", end, false, false, false, end);
        var line = tab.FindControl<TextBlock>("TxtHeroEnds")!;
        tab.PaintHeroEnds(snapshot, 3600);
        Assert.Equal(ConditioningControlPanel.Localization.Loc.GetF("chaster_hero_ends_tip",
            end.ToLocalTime().ToString("ddd d MMM HH:mm"), CircesTab.Format(3600)), ToolTip.GetTip(line));
        tab.PaintHeroEnds(snapshot, 0);
        Assert.Null(ToolTip.GetTip(line));
        tab.PaintHeroEnds(null, 3600);
        Assert.Null(ToolTip.GetTip(line));
        return Task.CompletedTask;
    }));

    /// <summary>WPF ChasterTabView.xaml.cs:96-97: the one-second clock tick rewrites the hero's digits only; the
    /// account chip repaints in RefreshHero (:251), on the page tick and the service's events.</summary>
    [Fact]
    public Task TheSecondTickLeavesTheAccountChipToThePageTick() => AvaloniaTestDispatcher.RunAsync(() => Run((_, _, _) =>
    {
        var tab = new ChasterTabView();
        var w = new Window { Width = 1200, Height = 800, Content = tab };
        w.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var chip = tab.FindControl<TextBlock>("TxtAccountLock")!;
            chip.Text = "sentinel";
            var clockTick = (DispatcherTimer)typeof(ChasterTabView).GetField("_tick",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(tab)!;
            var raise = (EventHandler?)typeof(DispatcherTimer).GetField("Tick",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(clockTick);
            Assert.NotNull(raise);
            raise!(clockTick, EventArgs.Empty);
            Assert.Equal("sentinel", chip.Text);
            tab.PageTick();
            Assert.NotEqual("sentinel", chip.Text);
        }
        finally { w.Close(); }
        return Task.CompletedTask;
    }));

    // WPF ChasterTabView.xaml:518-560: the punched hole and the pin are children of the rotated sheet Grid, so they
    // tilt with the paper and ride its swing; beside it they stood still while the paper moved under them.
    [Fact]
    public Task ThePinSitsInsideTheRotatedSheet() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var tab = new ChasterTabView();
        var sheet = tab.FindControl<Control>("Sheet")!;
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } evidence)
        {
            // the sheet with a week on it, every ancestor shown, drawn at 2x with its tilt
            var w = new Window { Width = 1200, Height = 800, Content = tab };
            w.Show();
            try
            {
                tab.BuildCalendar((DateTime.Today.AddDays(-3), DateTime.Today.AddDays(4)), DateTime.Today);
                for (Visual? v = tab.FindControl<Control>("CalendarRow"); v != null && v != tab; v = global::Avalonia.VisualTree.VisualExtensions.GetVisualParent(v)) v.IsVisible = true;
                Dispatcher.UIThread.RunJobs();
                var row = tab.FindControl<Control>("CalendarRow")!;
                var px = new PixelSize((int)Math.Ceiling(row.Bounds.Width * 2) + 8, (int)Math.Ceiling(row.Bounds.Height * 2) + 8);
                using var rtb = new global::Avalonia.Media.Imaging.RenderTargetBitmap(px, new Vector(192, 192));
                rtb.Render(row);
                Directory.CreateDirectory(evidence);
                rtb.Save(Path.Combine(evidence, "chaster-sheet-pin.png"));
            }
            finally { w.Content = null; w.Close(); }
        }
        foreach (var name in new[] { "SheetHole", "SheetPin" })
        {
            var pin = tab.FindControl<global::Avalonia.Controls.Shapes.Ellipse>(name);
            Assert.NotNull(pin);
            Assert.Same(sheet, pin!.Parent);
        }
        Assert.Same(sheet, tab.FindControl<Control>("SheetBody")!.Parent);
        return Task.CompletedTask;
    });

    // WPF ChasterTabView.xaml.cs:99: the ticks run only while the page is on screen.
    [Fact]
    public Task HidingTheTabStopsBothTicksAndShowingResumesThem() => AvaloniaTestDispatcher.RunAsync(() => Run((_, _, _) =>
    {
        var tab = new ChasterTabView();
        var w = new Window { Width = 1200, Height = 800, Content = tab };
        w.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.True(tab.ClockTicking && tab.SlowTick.IsEnabled);
            tab.IsVisible = false;
            Assert.False(tab.ClockTicking);
            Assert.False(tab.SlowTick.IsEnabled);
            tab.IsVisible = true;
            Assert.True(tab.ClockTicking && tab.SlowTick.IsEnabled);
        }
        finally { w.Close(); }
        Assert.False(tab.ClockTicking || tab.SlowTick.IsEnabled);
        return Task.CompletedTask;
    }));

    [Fact]
    public Task SlowTickRefreshesTheHero() => AvaloniaTestDispatcher.RunAsync(() => Run(async (_, _, _) =>
    {
        var tab = new ChasterTabView();
        var w = new Window { Width = 1200, Height = 800, Content = tab };
        w.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(TimeSpan.FromSeconds(30), tab.SlowTick.Interval);
            var title = tab.FindControl<Control>("HeroTitle")!;
            Assert.True(title.IsVisible);
            title.IsVisible = false; // RefreshHero repaints it for a linked account
            tab.SlowTick.Interval = TimeSpan.FromMilliseconds(20);
            for (var i = 0; i < 60 && !title.IsVisible; i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
            Assert.True(title.IsVisible);
        }
        finally { w.Close(); }
    }));

    [Fact]
    public Task PanicHoldRefreshesThePageEverySecond() => AvaloniaTestDispatcher.RunAsync(() => Run(async (chaster, _, _) =>
    {
        var tab = new ChasterTabView();
        var w = new Window { Width = 1200, Height = 800, Content = tab };
        var previous = ConditioningControlPanel.Services.Safety.PanicChasterHold.Service;
        ConditioningControlPanel.Services.Safety.PanicChasterHold.Service = () => chaster;
        w.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            ConditioningControlPanel.Avalonia.Views.Windows.PanicSurfaces.All.Single(x => x.Id == "chaster-hold").Stop(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(TimeSpan.FromSeconds(1), tab.SlowTick.Interval);
            var today = tab.FindControl<TextBlock>("TxtToday")!;
            today.Text = "stale";
            for (var i = 0; i < 100 && today.Text == "stale"; i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
            Assert.NotEqual("stale", today.Text);
            Assert.Contains(tab.PillTexts, text => text.StartsWith(ConditioningControlPanel.Localization.Loc.Get("chaster_stat_hold") + " "));
        }
        finally { w.Close(); ConditioningControlPanel.Services.Safety.PanicChasterHold.Service = previous; }
    }));

    [Fact]
    public Task UnlinkAsksThenRevokesAndClearsTheToken() => AvaloniaTestDispatcher.RunAsync(() => Run(async (chaster, fake, _) =>
    {
        var tab = new ChasterTabView();
        var w = new Window { Width = 1200, Height = 800, Content = tab };
        w.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.True(tab.FindControl<Border>("AccountStrip")!.IsVisible);

            Assert.False(await ChasterTabView.ConfirmAndUnlinkAsync(w, (_, _, _) => Task.FromResult(false)));
            Assert.True(chaster.IsLinked);
            Assert.DoesNotContain("/chaster/revoke", fake.Paths);

            string? asked = null;
            Assert.True(await ChasterTabView.ConfirmAndUnlinkAsync(w, (_, title, _) => { asked = title; return Task.FromResult(true); }));
            Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("chaster_unlink_confirm_title"), asked);
            Assert.False(chaster.IsLinked);
            Assert.Null(new SecretChasterTokenStore().Read());
            Assert.Contains("/chaster/revoke", fake.Paths);
            Dispatcher.UIThread.RunJobs();
            Assert.True(tab.FindControl<StackPanel>("UnlinkedPanel")!.IsVisible);
            Assert.False(tab.FindControl<Border>("AccountStrip")!.IsVisible);
            Assert.False(tab.FindControl<Border>("SwitchPill")!.IsVisible);
        }
        finally { w.Close(); }
    }));

    [Fact]
    public Task SwitchAsksConsentOnceAndPauseToggles() => AvaloniaTestDispatcher.RunAsync(() => Run(async (chaster, _, v) =>
    {
        var tab = new ChasterTabView();
        var w = new Window { Width = 1400, Height = 900, Content = tab };
        w.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var chk = tab.FindControl<CheckBox>("ChkTab")!;
            var consent = tab.FindControl<Border>("ConsentCard")!;
            Click(w, chk);
            Assert.True(consent.IsVisible);           // the facts first
            Assert.False(chk.IsChecked == true);
            Assert.False(v.ChasterTabEnabled);

            // WPF ChasterTabView.xaml:871: the card sits under the lock rows (Row 5), below a 900 px window's
            // fold, so a player scrolls to it; the test scrolls to each control before pressing it.
            void Press(Control c) { c.BringIntoView(); Dispatcher.UIThread.RunJobs(); w.UpdateLayout(); Click(w, c); }
            Press(tab.FindControl<Button>("BtnConsentOk")!);
            Assert.False(consent.IsVisible);
            Assert.True(v.ChasterTabEnabled && v.ChasterConsentSeen);
            Assert.True(chk.IsChecked == true);

            Press(chk);                               // off, no consent again
            Assert.False(v.ChasterTabEnabled);
            Press(chk);
            Assert.True(v.ChasterTabEnabled);
            Assert.False(consent.IsVisible);

            var txt = tab.FindControl<TextBlock>("TxtPause")!;
            Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("chaster_pause"), txt.Text);
            Press(tab.FindControl<Button>("BtnPause")!);
            Assert.True(v.ChasterPaused && chaster.IsPaused);
            Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("chaster_paused"), txt.Text);
            var glyph = tab.FindControl<IconGlyph>("PauseGlyph")!;
            Assert.Equal(FluentIcons.Common.Symbol.Play, glyph.Kind);    // WPF PlayArrow while paused
            Press(tab.FindControl<Button>("BtnPause")!);
            Assert.False(v.ChasterPaused);
            Assert.Equal(FluentIcons.Common.Symbol.Pause, glyph.Kind);
            await Task.CompletedTask;
        }
        finally { w.Close(); }
    }));

    [Fact]
    public Task ChipPeeksOnHoverAndItsGlowFollowsTheRing() => AvaloniaTestDispatcher.RunAsync(() => Run(async (chaster, _, v) =>
    {
        var chip = new ChasterRailChip { Width = 72 };
        var w = new Window { Width = 400, Height = 300, Content = new StackPanel { Children = { chip } } };
        w.Show();
        try
        {
            await chaster.RefreshLockAsync();
            Dispatcher.UIThread.RunJobs();
            chip.Apply();
            Assert.Equal(Color.FromRgb(0xFF, 0x69, 0xB4), chip.GlowColour);

            w.MouseMove(chip.TranslatePoint(new Point(36, 20), w)!.Value);
            Dispatcher.UIThread.RunJobs();
            Assert.True(chip.Peek.IsOpen);
            Assert.StartsWith("Test Cage|12|", chip.PeekText);

            v.ChasterPaused = true;
            chip.Apply();
            Assert.Equal(Color.FromRgb(0x9A, 0xA0, 0xB8), chip.GlowColour);
            Assert.EndsWith(ConditioningControlPanel.Localization.Loc.Get("chaster_chip_paused_tip"), chip.PeekText);

            w.MouseMove(new Point(390, 290));
            Dispatcher.UIThread.RunJobs();
            Assert.False(chip.Peek.IsOpen);
        }
        finally { w.Close(); }
    }));

    [Fact]
    public Task HooksBookALevelUp() => AvaloniaTestDispatcher.RunAsync(() => Run(async (chaster, _, v) =>
    {
        var s = v;
        s.ChasterTabEnabled = true;
        s.ChasterPrices = new List<string> { "levelup", "attention" };
        s.OfflineMode = true;
        s.OfflineUsername = "chaster-test";
        s.PlayerLevel = 3;
        Assert.True(chaster.Note("attention").Booked);   // something owed, so the earn has room
        var booked = new List<string>();
        chaster.Booked += (id, _) => booked.Add(id);
        var detach = ChasterHead.Attach(chaster, null);
        try
        {
            // attach-once (WPF's _attached guard): a second call adds no handler
            var levelUpHandlers = typeof(ProgressionBank).GetField("LevelUp", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            int Count() => ((Delegate?)levelUpHandlers.GetValue(null))?.GetInvocationList().Length ?? 0;
            var before = Count();
            ChasterHead.Attach(chaster, null);
            Assert.Equal(before, Count());
            ProgressionBank.Add(XpCurve.GetXPForLevel(3, XpCurve.EpochOf(s)), "Quest");
            Assert.Equal(4, s.PlayerLevel);
            Assert.Contains("levelup", booked);
        }
        finally { detach(); }
        await Task.CompletedTask;
    }));

    private sealed class RemoteNoteRelay : System.Net.Http.HttpMessageHandler
    {
        internal string Poll = "{}";
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, System.Threading.CancellationToken ct)
        {
            var body = request.RequestUri!.AbsolutePath.EndsWith("/start") ? "{\"code\":\"ABC123\"}" : Poll;
            Poll = "{}";
            return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.StringContent(body) });
        }
    }

    [Fact]
    public Task RemoteCommandsBookOnlyLandedMedia() => AvaloniaTestDispatcher.RunAsync(() => Run(async (chaster, _, s) =>
    {
        s.ChasterTabEnabled = true;
        s.ChasterPrices = new List<string> { "remote_media", "remote_video" };
        var booked = new List<string>();
        chaster.Booked += (id, _) => booked.Add(id);
        using var server = new RemoteNoteRelay();
        using var relay = ChasterHead.WireRemoteNotes(new RemoteRelay(() => "token", () => "subject", "test",
            (action, _) => action == "show_spiral" ? "refused" : null, _ => { }, server) { AutoPoll = false });
        Assert.Equal("ABC123", await relay.StartAsync("light"));
        server.Poll = "{\"controller_connected\":true,\"commands\":[{\"id\":\"1\",\"action\":\"trigger_flash\"},{\"id\":\"2\",\"action\":\"trigger_video\"},{\"id\":\"3\",\"action\":\"show_spiral\"}]}";
        await relay.PollOnceAsync();
        Assert.Equal(new[] { "remote_media", "remote_video" }, booked);
    }));

    private sealed class RemoteVideoHost : IMandatoryVideoHost
    {
        public int FloatingLimit => 1; public int FloatingUp => 0;
        public void Show(string path, bool strict) { }
        public double CloseAll() => 0;
        public void ShowMessage(AttentionVerdict verdict, int ms, Action then) => then();
    }

    [Fact]
    public Task OverlappingRemoteVideoBooksEvenWhenPlaybackRefusesIt() => AvaloniaTestDispatcher.RunAsync(() => Run(async (chaster, _, s) =>
    {
        s.ChasterTabEnabled = true;
        s.ChasterPrices = new List<string> { "remote_video" };
        var booked = new List<string>();
        chaster.Booked += (id, _) => booked.Add(id);
        var previous = CoreEngine.Video;
        using var video = new MandatoryVideoScheduler(new RemoteVideoHost());
        using var server = new RemoteNoteRelay();
        using var relay = ChasterHead.WireRemoteNotes(new RemoteRelay(() => "token", () => "subject", "test",
            ChasterHead.ExecuteRemote, _ => { }, server) { AutoPoll = false });
        try
        {
            CoreEngine.Video = video;
            Assert.True(video.Trigger(path: "test.mp4"));
            Assert.Equal("ABC123", await relay.StartAsync("light"));
            server.Poll = "{\"controller_connected\":true,\"commands\":[{\"id\":\"1\",\"action\":\"trigger_video\"}]}";
            await relay.PollOnceAsync();
            Assert.Equal(new[] { "remote_video" }, booked);
            CoreEngine.Video = null;
            server.Poll = "{\"controller_connected\":true,\"commands\":[{\"id\":\"2\",\"action\":\"trigger_video\"}]}";
            await relay.PollOnceAsync();
            Assert.Single(booked);
        }
        finally { video.ForceCleanup(); CoreEngine.Video = previous; }
    }));

    /// <summary>WPF ChasterHooks.cs:65-69: a program day completed books program_done, a missed one program_skipped.</summary>
    [Theory]
    [InlineData("DayMissed", "program_skipped")]
    [InlineData("DayCompleted", "program_done")]
    public Task ProgramDaysBookDoneAndSkipped(string eventName, string expectedRow) => AvaloniaTestDispatcher.RunAsync(() => Run(async (chaster, _, s) =>
    {
        s.ChasterTabEnabled = true;
        s.ChasterPrices = new List<string> { "program_done", "program_skipped", "attention" };
        Assert.True(chaster.Note("attention").Booked);   // something owed, so the earn has room
        var booked = new List<string>();
        chaster.Booked += (id, _) => booked.Add(id);
        var dir = Directory.CreateTempSubdirectory("ccp-chaster-prog-").FullName;
        var programs = new ConditioningControlPanel.Services.Program.ProgramService(Path.Combine(dir, "programs.json"), readOnly: true);
        var detach = ChasterHead.AttachPrograms(programs);
        void Raise(string evt) =>
            ((Delegate?)typeof(ConditioningControlPanel.Services.Program.ProgramService)
                .GetField(evt, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(programs))
                ?.DynamicInvoke(programs, null);
        try
        {
            Raise(eventName);
            Assert.Equal(new[] { expectedRow }, booked);
        }
        finally { detach(); programs.Dispose(); try { Directory.Delete(dir, true); } catch { } }
        await Task.CompletedTask;
    }));

    /// <summary>WPF ChasterServiceApp.cs:25: RemoteOpen is RemoteCounts(relay active, relay LastEndedUtc, now),
    /// read by the options the head builds.</summary>
    [Fact]
    public Task RemoteOpenFollowsTheRelayAndItsGrace() => AvaloniaTestDispatcher.RunAsync(() => Run(async (_, _, _) =>
    {
        var saved = ChasterHead.RemoteState;
        var built = ChasterHead.Create("sandbox", null);
        bool Open() => ((Func<ChasterOptions>)typeof(ChasterService)
            .GetField("_options", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(built)!)().RemoteOpen;
        try
        {
            ChasterHead.RemoteState = () => (true, null);
            Assert.True(Open());
            ChasterHead.RemoteState = () => (false, DateTime.UtcNow.AddSeconds(-30));
            Assert.True(Open());   // inside ChasterService.RemoteGrace
            ChasterHead.RemoteState = () => (false, DateTime.UtcNow - ChasterService.RemoteGrace - TimeSpan.FromSeconds(5));
            Assert.False(Open());
            ChasterHead.RemoteState = () => (false, null);
            Assert.False(Open());
            ChasterHead.RemoteState = () => throw new InvalidOperationException("relay gone");
            Assert.False(Open());   // a broken relay never blocks a booking
        }
        finally { ChasterHead.RemoteState = saved; built.Dispose(); }
        await Task.CompletedTask;
    }));
}
