using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Descent;
using Xunit;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using Newtonsoft.Json.Linq;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class ProfileSpiralTests
{
    private static void Run(Action<MainShellWindow, DescentService, SettingsService> body) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current == null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        settings.Current.DescentMigrationCompleted = false;
        settings.Current.DescentMigrationOffered = false;
        settings.Current.PendingDescentMigrationChoice = null;
        settings.Current.DescentSpiralRailEnabled = false;
        var service = new DescentService();
        AvApp.Descent = service;
        var shell = new MainShellWindow();
        try { shell.Show(); shell.ShowTab("discord"); Dispatcher.UIThread.RunJobs(); body(shell, service, settings); }
        finally { shell.Close(); }
    });

    private static void Block(DescentService service, int? day)
    {
        // Accepted server state without a network request. Notify through the real service event.
        typeof(DescentService).GetProperty(nameof(DescentService.Current))!.SetValue(service,
            day == null ? null : DescentReader.ParseWire("{\"descent\":{\"devotion_days\":" + day + ",\"stage\":{\"n\":2,\"next_at\":30}}}") is { } wire
                ? DescentReader.ParseFromUserNode(wire) : null);
        ((EventHandler?)typeof(DescentService).GetField("BlockChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(service))?.Invoke(service, EventArgs.Empty);
        Dispatcher.UIThread.RunJobs();
    }

    private static Border Plate(MainShellWindow s) => s.ProfilePage!.FindControl<Border>("ProfileSpiralPlate")!;
    private static Button Row(MainShellWindow s) => s.FindControl<Button>("ProfileMenuSpiralRow")!;

    [Fact]
    public void ServerBlockShowsBothDoorsWithoutRailFlagAndWithdrawalHidesThem() => Run((s, service, _) =>
    {
        Assert.False(Plate(s).IsVisible); Assert.False(Row(s).IsVisible);
        Block(service, 12);
        Assert.True(Plate(s).IsVisible); Assert.True(Row(s).IsVisible);
        Assert.Equal(string.Format(Loc.Get("programs_card_day"), 12) + " · " + DescentStageCopy.Name(2),
            s.FindControl<TextBlock>("ProfileMenuSpiralSummary")!.Text);
        Assert.Equal("II", typeof(SpiralGlyph).GetField("_numeral", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(s.ProfilePage!.FindControl<SpiralGlyph>("ProfileSpiralGlyph")) is TextBlock numeral ? numeral.Text : null);
        Block(service, null);
        Assert.False(Plate(s).IsVisible); Assert.False(Row(s).IsVisible);
    });

    [Fact]
    public void SearchedCardNeverShowsOurSpiralButHeaderRemainsOurs() => Run((s, service, _) =>
    {
        Block(service, 12); s.SetProfileViewingSelf(false);
        Assert.False(Plate(s).IsVisible); Assert.True(Row(s).IsVisible);
        s.SetProfileViewingSelf(true); Assert.True(Plate(s).IsVisible);
    });

    [Fact]
    public void OfferWithholdsUntilValidChoiceAndCloudRestoreRebinds() => Run((s, service, settings) =>
    {
        Block(service, 12);
        settings.Current.DescentMigrationOffered = true; Dispatcher.UIThread.RunJobs();
        Assert.False(Plate(s).IsVisible); Assert.False(Row(s).IsVisible);
        settings.Current.PendingDescentMigrationChoice = "invalid"; Dispatcher.UIThread.RunJobs();
        Assert.False(Row(s).IsVisible);
        settings.Current.PendingDescentMigrationChoice = DescentMigrationChoices.Restore; Dispatcher.UIThread.RunJobs();
        Assert.True(Row(s).IsVisible); Assert.True(Plate(s).IsVisible);
        settings.RestoreFrom(new AppSettings { DescentMigrationOffered = true }); Dispatcher.UIThread.RunJobs();
        Assert.False(Row(s).IsVisible);
        settings.Current.DescentMigrationCompleted = true; Dispatcher.UIThread.RunJobs();
        Assert.True(Row(s).IsVisible);
    });

    [Fact]
    public void MenuClosesAndBothDoorsEnterRoomEvenAfterStaleBlock() => Run((s, service, _) =>
    {
        Block(service, 12); s.OpenProfileBubbleMenu();
        Row(s).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
        Assert.Equal("spiral", s.CurrentTab);
        // The menu fades out over WPF's 150 ms (FadePopup; WPF MainWindow.xaml:1656 PopupAnimation="Fade"), during which WPF's IsOpen already
        // reads false: that is FadePopup.IsUp. When the fade ends the popup is closed outright.
        var menu = s.FindControl<Popup>("ProfileBubblePopup")!;
        Assert.False(global::ConditioningControlPanel.Avalonia.Controls.FadePopup.IsUp(menu));
        global::ConditioningControlPanel.Avalonia.Controls.FadePopup.SettleAll();
        Dispatcher.UIThread.RunJobs();
        Assert.False(menu.IsOpen);
        s.ShowTab("discord"); Block(service, null);
        Plate(s).RaiseEvent(new PointerReleasedEventArgs(Plate(s),
            new global::Avalonia.Input.Pointer(1, PointerType.Mouse, true), Plate(s), default, 0, default, KeyModifiers.None, MouseButton.Left));
        Dispatcher.UIThread.RunJobs(); Assert.Equal("spiral", s.CurrentTab);
    });

    [Theory]
    [InlineData(MouseButton.Right)]
    [InlineData(MouseButton.Middle)]
    public void OtherMouseButtonsDoNotOpenTheRoom(MouseButton button) => Run((s, service, _) =>
    {
        Block(service, 12);
        Plate(s).RaiseEvent(new PointerReleasedEventArgs(Plate(s),
            new global::Avalonia.Input.Pointer(1, PointerType.Mouse, true), Plate(s), default, 0, default, KeyModifiers.None, button));
        Dispatcher.UIThread.RunJobs(); Assert.Equal("discord", s.CurrentTab);
    });

    [Fact]
    public void BothDoorsReadServerBlockAndRoomTracksUpdatesAndUnsubscribes() => Run((s, service, _) =>
    {
        var oldEngine = SpiralTabView.EngineAvailable; var oldStart = SpiralTabView.StartEmbed;
        SpiralTabView.EngineAvailable = () => true; SpiralTabView.StartEmbed = _ => { };
        try
        {
            Block(service, 12); Row(s).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
            var room = s.Named<SpiralTabView>("SpiralTab")!;
            Assert.Equal(SpiralRoomState.Spiral, room.RoomState);
            var embed = Assert.IsType<SpiralEmbedView>(Assert.Single(room.FindControl<Grid>("EmbedHost")!.Children));
            string? sent = null; embed.SendJson = json => { sent = json; return Task.CompletedTask; };
            embed.Receive("{\"type\":\"spiral:ready\"}");
            Assert.Equal(12, JObject.Parse(sent!).Value<int>("devotion_days"));
            Block(service, 13); Assert.Equal(13, JObject.Parse(sent!).Value<int>("devotion_days"));
            Block(service, null); Assert.Equal(SpiralRoomState.Waiting, room.RoomState);
            Block(service, 14); Assert.Equal(SpiralRoomState.Spiral, room.RoomState);
            s.ShowTab("discord"); Block(service, null);
            var handlers = (EventHandler?)typeof(DescentService).GetField("BlockChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(service);
            Assert.DoesNotContain(handlers?.GetInvocationList() ?? Array.Empty<Delegate>(), h => ReferenceEquals(h.Target, room));
            Block(service, 15);
            Plate(s).RaiseEvent(new PointerReleasedEventArgs(Plate(s),
                new global::Avalonia.Input.Pointer(1, PointerType.Mouse, true), Plate(s), default, 0, default, KeyModifiers.None, MouseButton.Left));
            Dispatcher.UIThread.RunJobs(); Assert.Equal(SpiralRoomState.Spiral, room.RoomState);
        }
        finally { SpiralTabView.EngineAvailable = oldEngine; SpiralTabView.StartEmbed = oldStart; }
    });

    [Fact]
    public void MotionChangeStopsBothGlyphBreaths() => Run((s, service, settings) =>
    {
        Block(service, 12);
        settings.Current.MotionLevel = MotionLevel.Full;
        settings.Current.GentleVisuals = false;
        settings.Current.PerformanceMode = false;
        s.OpenProfileBubbleMenu(); Dispatcher.UIThread.RunJobs();
        var field = typeof(SpiralGlyph).GetField("_breathing", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var plate = s.ProfilePage!.FindControl<SpiralGlyph>("ProfileSpiralGlyph")!;
        var menu = s.FindControl<SpiralGlyph>("ProfileMenuSpiralGlyph")!;
        // Simulate active breaths so the test also works when the OS caps motion on Linux.
        field.SetValue(plate, true); field.SetValue(menu, true);
        settings.Current.MotionLevel = MotionLevel.Off;
        AmbientFxCanvas.Env.RaiseMotionGateChanged();
        Assert.False((bool)field.GetValue(plate)!); Assert.False((bool)field.GetValue(menu)!);
    });

    [Fact]
    public void CloseDropsServiceAndSettingsCallbacks() => Run((s, service, settings) =>
    {
        Block(service, 12); s.Close();
        var handlers = (EventHandler?)typeof(DescentService).GetField("BlockChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(service);
        Assert.DoesNotContain(handlers?.GetInvocationList() ?? Array.Empty<Delegate>(), h => ReferenceEquals(h.Target, s));
        Block(service, null);
        settings.Current.DescentMigrationOffered = true; Dispatcher.UIThread.RunJobs();
        Assert.True(Row(s).IsVisible);
    });

    private static Task RunWithOfferSync(string futureIso, Func<MainShellWindow, DescentService, SettingsService, DescentCountdownService, SyncPush, StaticReplyHandler, Task> body, bool armInitial = true)
        => AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current == null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            var dir = Path.Combine(Path.GetTempPath(), "ccp-profile-spiral-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var old = (CoreSettings.ServiceProvider, CoreAccount.IsLoggedInProvider, CoreAccount.UnifiedUserId, AccountSeed.Sync, AvApp.Descent, AvApp.DescentCountdown, CoreDispatch.PostProvider);
            var settings = new SettingsService(Path.Combine(dir, "settings.json"));
            (CoreSettings.ServiceProvider, CoreAccount.IsLoggedInProvider, CoreAccount.UnifiedUserId) = (() => settings, () => true, "spiral-offer");
            var s = settings.Current;
            (s.UnifiedId, s.AuthToken, s.OfflineMode, s.PlayerLevel, s.PlayerXP) = ("spiral-offer", "tok", true, 40, 250);
            (s.DescentMigrationCompleted, s.DescentMigrationOffered, s.PendingDescentMigrationChoice, s.DescentSpiralRailEnabled, s.DescentCeremonyAtUtc) = (false, false, null, false, armInitial ? futureIso : null);
            var service = new DescentService(_ => Task.FromResult<JObject?>(null));
            using var fuse = new DescentCountdownService();
            (AvApp.Descent, AvApp.DescentCountdown) = (service, fuse);
            var handler = new StaticReplyHandler("{\"success\":true,\"descent_countdown\":{\"ceremony_at\":\"" + futureIso + "\"},\"descent_migration\":{\"required\":true,\"total_xp_earned\":16343,\"restore_basis_xp\":70343,\"devotion_days\":180}}");
            var sync = AccountSeed.Sync = AccountSeed.NewSync(() => Array.Empty<string>(), () => false, handler);
            fuse.Start(); s.OfflineMode = false;
            var shell = new MainShellWindow();
            try { shell.Show(); shell.ShowTab("discord"); Dispatcher.UIThread.RunJobs(); await body(shell, service, settings, fuse, sync, handler); }
            finally
            {
                shell.Close(); sync.Reset();
                (CoreSettings.ServiceProvider, CoreAccount.IsLoggedInProvider, CoreAccount.UnifiedUserId, AccountSeed.Sync, AvApp.Descent, AvApp.DescentCountdown, CoreDispatch.PostProvider) = old;
                try { Directory.Delete(dir, true); } catch { }
            }
        });

    private static void PumpUi() { Dispatcher.UIThread.RunJobs(); Dispatcher.UIThread.RunJobs(); }

    [Fact]
    public Task HeldLiveMigrationOfferWithholdsBothDoorsUntilFuseReachesZero()
    {
        var futureIso = DateTime.UtcNow.AddHours(2).ToString("yyyy-MM-ddTHH:mm:ssZ");
        return RunWithOfferSync(futureIso, async (shell, service, settings, fuse, sync, _) =>
        {
            Block(service, 12);
            Assert.True(Plate(shell).IsVisible); Assert.True(Row(shell).IsVisible);
            sync.MarkLoaded(Array.Empty<string>());
            Assert.True(await sync.PushAsync("pre-zero-offer")); PumpUi();
            Assert.Null(settings.Current.PendingDescentMigrationChoice);
            Assert.False(settings.Current.DescentMigrationOffered);
            Assert.False(Plate(shell).IsVisible); Assert.False(Row(shell).IsVisible);
            // Account scope: other account is not withheld; restoring offered account withholds again.
            settings.RestoreFrom(new AppSettings { UnifiedId = "other-user", AuthToken = "tok", OfflineMode = false, DescentCeremonyAtUtc = futureIso }); PumpUi();
            Assert.True(Plate(shell).IsVisible); Assert.True(Row(shell).IsVisible);
            settings.RestoreFrom(new AppSettings { UnifiedId = "spiral-offer", AuthToken = "tok", OfflineMode = false, DescentCeremonyAtUtc = futureIso }); PumpUi();
            Assert.False(Plate(shell).IsVisible); Assert.False(Row(shell).IsVisible);
            // Zero releases the hold, applies restore, and opens both doors.
            settings.Current.DescentCeremonyAtUtc = DateTime.UtcNow.AddSeconds(-1).ToString("o");
            fuse.OnTimerTick(); PumpUi();
            Assert.Equal(DescentMigrationChoices.Restore, settings.Current.PendingDescentMigrationChoice);
            Assert.Equal(70343, ProfileAdopt.TotalXp(settings.Current), 5);
            Assert.True(Plate(shell).IsVisible); Assert.True(Row(shell).IsVisible);
        });
    }

    [Fact]
    public Task HeldLiveMigrationOfferHonorsAnsweredWinsKillSwitchAndLogout()
    {
        var futureIso = DateTime.UtcNow.AddHours(2).ToString("yyyy-MM-ddTHH:mm:ssZ");
        return RunWithOfferSync(futureIso, async (shell, service, settings, fuse, sync, _) =>
        {
            Block(service, 12); sync.MarkLoaded(Array.Empty<string>());
            Assert.True(await sync.PushAsync("pre-zero-offer")); PumpUi();
            Assert.False(Plate(shell).IsVisible); Assert.False(Row(shell).IsVisible);
            // Answered wins even while the live offer is still held.
            settings.Current.DescentMigrationCompleted = true; PumpUi();
            Assert.True(Plate(shell).IsVisible); Assert.True(Row(shell).IsVisible);
            settings.Current.DescentMigrationCompleted = false; PumpUi();
            Assert.False(Plate(shell).IsVisible); Assert.False(Row(shell).IsVisible);
            // Fuse kill switch releases the hold and opens both doors.
            fuse.ApplyCeremonyAt(null); PumpUi();
            Assert.Equal(DescentMigrationChoices.Restore, settings.Current.PendingDescentMigrationChoice);
            Assert.True(Plate(shell).IsVisible); Assert.True(Row(shell).IsVisible);
            // Re-arming pre-zero and logging out drops any held offer.
            (settings.Current.PendingDescentMigrationChoice, settings.Current.DescentMigrationCompleted) = (null, false);
            fuse.ApplyCeremonyAt(futureIso); sync.UtcNow = () => DateTime.UtcNow.AddMinutes(5);
            Assert.True(await sync.PushAsync("second-pre-zero-offer")); PumpUi();
            Assert.False(Plate(shell).IsVisible); Assert.False(Row(shell).IsVisible);
            sync.Reset(); Block(service, 12); PumpUi();
            Assert.True(Plate(shell).IsVisible); Assert.True(Row(shell).IsVisible);
        });
    }

    [Fact]
    public Task BackgroundSyncNewlyArmedFuseHoldsOfferAndResetDropsStaleSession()
    {
        var futureIso = DateTime.UtcNow.AddHours(2).ToString("yyyy-MM-ddTHH:mm:ssZ");
        return RunWithOfferSync(futureIso, async (shell, service, settings, fuse, sync, handler) =>
        {
            CoreDispatch.PostProvider = a => Dispatcher.UIThread.Post(a);
            Block(service, 12);
            // Background sync with dark fuse while unloaded: reply arms future ceremony_at and offers migration.
            Assert.True(await Task.Run(() => sync.PushAfterFailedReadAsync())); PumpUi();
            Assert.Null(settings.Current.PendingDescentMigrationChoice);
            Assert.False(Plate(shell).IsVisible); Assert.False(Row(shell).IsVisible);
            // Reaching zero releases even while unloaded and opens both doors.
            settings.Current.DescentCeremonyAtUtc = DateTime.UtcNow.AddSeconds(-1).ToString("o");
            fuse.OnTimerTick(); PumpUi();
            Assert.Equal(DescentMigrationChoices.Restore, settings.Current.PendingDescentMigrationChoice);
            Assert.True(Plate(shell).IsVisible); Assert.True(Row(shell).IsVisible);
            // A Reset while a sync is in flight invalidates the stale session so its offer cannot stick.
            settings.Current.PendingDescentMigrationChoice = null;
            (handler.Seen, handler.Gate) = (new(TaskCreationOptions.RunContinuationsAsynchronously), new(TaskCreationOptions.RunContinuationsAsynchronously));
            sync.UtcNow = () => DateTime.UtcNow.AddMinutes(5);
            var inflight = Task.Run(() => sync.PushAfterFailedReadAsync());
            await handler.Seen.Task; sync.Reset(); handler.Gate.SetResult(); await inflight;
            Block(service, 12); PumpUi();
            Assert.False(sync.HasLiveMigrationOffer(settings.Current));
            Assert.True(Plate(shell).IsVisible); Assert.True(Row(shell).IsVisible);
        }, armInitial: false);
    }

    [Fact]
    public Task BackgroundSyncApplyAndHeldReleaseAtZeroRewriteTheLedgerOnce()
    {
        var futureIso = DateTime.UtcNow.AddHours(2).ToString("yyyy-MM-ddTHH:mm:ssZ");
        return RunWithOfferSync(futureIso, async (shell, service, settings, fuse, sync, handler) =>
        {
            CoreDispatch.PostProvider = a => Dispatcher.UIThread.Post(a);
            Block(service, 12); sync.MarkLoaded(Array.Empty<string>());
            Assert.True(await sync.PushAsync("pre-zero-offer")); PumpUi();
            Assert.True(sync.HasLiveMigrationOffer(settings.Current));
            // The next reply is past zero, so the sync thread applies it while the UI releases the held offer.
            var pastIso = DateTime.UtcNow.AddSeconds(-1).ToString("yyyy-MM-ddTHH:mm:ssZ");
            handler.Body = handler.Body.Replace(futureIso, pastIso);
            var s = settings.Current;
            var inApply = new ManualResetEventSlim();
            var uiThread = Environment.CurrentManagedThreadId;
            CoreSettings.ServiceProvider = () =>
            {
                // Park the sync thread between the ledger rewrite and its pending choice.
                if (Environment.CurrentManagedThreadId != uiThread && s.DescentEpoch == DescentEpochs.AccountDescent
                    && s.PendingDescentMigrationChoice == null && !inApply.IsSet) { inApply.Set(); Thread.Sleep(500); }
                return settings;
            };
            sync.UtcNow = () => DateTime.UtcNow.AddMinutes(5);
            var inflight = Task.Run(() => sync.PushAsync("post-zero-offer"));
            Assert.True(await Task.Run(() => inApply.Wait(TimeSpan.FromSeconds(10))));
            s.DescentCeremonyAtUtc = pastIso;
            fuse.OnTimerTick();
            Assert.True(await inflight); PumpUi();
            Assert.Equal(DescentMigrationChoices.Restore, s.PendingDescentMigrationChoice);
            Assert.Equal(40, s.DescentPreMigrationLevel);
            Assert.False(sync.HasLiveMigrationOffer(s));
        });
    }

    private sealed class StaticReplyHandler(string body) : HttpMessageHandler
    {
        internal TaskCompletionSource? Seen, Gate;
        internal string Body = body;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        { Seen?.TrySetResult(); if (Gate != null) await Gate.Task; return new(HttpStatusCode.OK) { Content = new StringContent(Body) }; }
    }
}
