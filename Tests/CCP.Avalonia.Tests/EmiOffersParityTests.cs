using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.EmiDesk;
using ConditioningControlPanel.Services.Safety;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class EmiOffersParityTests
{
    private sealed class RefusedOpenSink : ILogEventSink
    {
        public readonly List<string> Hosts = new();
        public void Emit(LogEvent logEvent)
        {
            if (logEvent.MessageTemplate.Text.Contains("Sandbox: refused to open", StringComparison.Ordinal)
                && logEvent.Properties.TryGetValue("Host", out var prop)
                && prop is ScalarValue { Value: string host })
                Hosts.Add(host);
        }
    }

    private static (string Dir, SettingsService Settings) IsolatedSettings()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ccp-emi-offers-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var settings = new SettingsService(Path.Combine(dir, "settings.json"));
        settings.Current.HasAcceptedAgeVerification = true;
        settings.Current.MotionLevel = MotionLevel.Off;
        settings.Current.SeenFeatureIntros.AddRange(FeatureIntros.All.Keys);
        return (dir, settings);
    }

    private static void CleanupDir(string dir)
    {
        SettingsService.DisarmAllPendingSaves();
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (IOException) { }
    }

    [Fact]
    public Task BookOfferOpensBookWindowFiresEffectFiredAndBlocksDuplicates() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        AmbientBeatLoopsTests.Setup();
        using var emi = new EmiTestScope();
        var (dir, settings) = IsolatedSettings();
        var oldSettings = CoreSettings.ServiceProvider;
        var oldFire = EmiOffers.FireMoment;
        var oldHasContent = EmiOffers.BookHasContent;
        var moments = new List<(string Id, object? Context)>();
        var desk = EmiDeskService.Instance;
        try
        {
            CoreSettings.ServiceProvider = () => settings;
            EmiOffers.FireMoment = (id, ctx) => moments.Add((id, ctx));

            var win = desk.BeginPresentation()!;
            Assert.False(EmiOffers.EffectFeasible("book:other"));
            Assert.True(EmiOffers.EffectFeasible("book:open"));
            Assert.True(EmiOffers.EffectFeasible("BOOK:OPEN"));

            EmiOffers.BookHasContent = () => false;
            Assert.False(EmiOffers.EffectFeasible("book:open"));
            EmiOffers.Run("book:open", true);
            Assert.Null(win.Book);
            Assert.Empty(moments);

            EmiOffers.BookHasContent = oldHasContent;
            EmiOffers.Run("book:open", true);
            Assert.NotNull(win.Book);
            Assert.True(win.Book!.IsVisible);
            Assert.Equal(1, EmiState.Current.CodexOpens);
            var fired = Assert.Single(moments);
            Assert.Equal("effectFired", fired.Id);
            Assert.Equal("book", fired.Context!.GetType().GetProperty("channel")!.GetValue(fired.Context));
            Assert.Equal(true, fired.Context.GetType().GetProperty("fromAsk")!.GetValue(fired.Context));
            Assert.False(EmiOffers.EffectFeasible("book:open"));

            win.CloseBook();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(win.Book);
            Assert.True(EmiOffers.EffectFeasible("book:open"));

            // Closed/detached desk window: Run is a safe no-op and fires nothing.
            moments.Clear();
            win.ShutDown();
            Dispatcher.UIThread.RunJobs();
            EmiOffers.Run("book:open", true);
            Assert.Null(desk.Window);
            Assert.Empty(moments);
        }
        finally
        {
            desk.Window?.ShutDown();
            Dispatcher.UIThread.RunJobs();
            EmiOffers.FireMoment = oldFire;
            EmiOffers.BookHasContent = oldHasContent;
            CoreSettings.ServiceProvider = oldSettings;
            CleanupDir(dir);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task BookOfferMomentDrawsBookOpenAskAndOpensBookWindow() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        AmbientBeatLoopsTests.Setup();
        using var emi = new EmiTestScope();
        var (dir, settings) = IsolatedSettings();
        var oldSettings = CoreSettings.ServiceProvider;
        var oldAskSit = EmiLineEngine.AskSituationProbe;
        var desk = EmiDeskService.Instance;
        try
        {
            CoreSettings.ServiceProvider = () => settings;
            settings.Current.EmiDeskEnabled = true;
            settings.Current.EmiDeskOffers = true;
            settings.Current.EmiDeskMuteAvatar = false;
            // bookOffer is not marked scripted in desk-lines.json, so AskGatesPass requires SummonCount >= 3.
            EmiState.NoteSummon();
            EmiState.NoteSummon();
            await desk.Summon("test");
            Assert.True(desk.IsOut);
            Assert.NotNull(desk.Window);

            EmiLineEngine.AskSituationProbe = () => true;
            var engine = EmiLineEngine.Instance;
            Assert.True(engine.Ready);
            var ctx = EmiLineEngine.ToCtx(new { why = "tourFinished" });
            engine.Draw("bookOffer", ctx);
            var ask = engine.DrawAsk("bookOffer", ctx);
            Assert.NotNull(ask);
            Assert.Equal("book:open", ask!.Effect);

            EmiOffers.Run(ask.Effect, fromAsk: true);
            Assert.NotNull(desk.Window!.Book);
            Assert.True(desk.Window.Book!.IsVisible);
            Assert.False(EmiOffers.EffectFeasible("book:open"));
        }
        finally
        {
            EmiBookOffer.Stop();
            EmiLineEngine.AskSituationProbe = oldAskSit;
            desk.Window?.ShutDown();
            Dispatcher.UIThread.RunJobs();
            CoreSettings.ServiceProvider = oldSettings;
            CleanupDir(dir);
        }
    });

    [Fact]
    public Task PacksOfferRoutesCatalogueThroughExternalOpenerAndRespectsSandbox() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        AmbientBeatLoopsTests.Setup();
        var (dir, settings) = IsolatedSettings();
        var oldSettings = CoreSettings.ServiceProvider;
        var oldOpen = EmiOffers.OpenExternalUrl;
        var oldShell = ExternalOpener.Shell;
        var oldFire = EmiOffers.FireMoment;
        var oldLockdown = LockdownService.Current;
        using var ld = new LockdownService();
        var moments = new List<string>();
        var openedUrls = new List<string>();
        try
        {
            CoreSettings.ServiceProvider = () => settings;
            LockdownService.Current = ld;
            EmiOffers.FireMoment = (id, _) => moments.Add(id);

            Assert.True(EmiOffers.EffectFeasible("packs"));
            settings.Current.OfflineMode = true;
            Assert.True(EmiOffers.EffectFeasible("packs"));
            ld.Activate(TimeSpan.FromMinutes(15));
            Assert.True(EmiOffers.EffectFeasible("packs"));

            EmiOffers.OpenExternalUrl = url => openedUrls.Add(url);
            EmiOffers.Run("packs", true);
            Assert.Equal(new[] { DiscordLinks.PackCatalogue }, openedUrls);
            Assert.Empty(moments);

            // Default opener uses ExternalOpener, which the test sandbox blocks without launching a browser.
            EmiOffers.OpenExternalUrl = oldOpen;
            string? shellTarget = null;
            ExternalOpener.Shell = target => { shellTarget = target; return true; };
            var sink = new RefusedOpenSink();
            var previousLog = Serilog.Log.Logger;
            using (var logger = new Serilog.LoggerConfiguration().WriteTo.Sink(sink).CreateLogger())
            {
                try
                {
                    Serilog.Log.Logger = logger;
                    EmiOffers.Run("packs", true);
                }
                finally { Serilog.Log.Logger = previousLog; }
            }
            Assert.Equal(new[] { new Uri(DiscordLinks.PackCatalogue).Host }, sink.Hosts);
            Assert.Null(shellTarget);
        }
        finally
        {
            if (ld.IsActive) ld.Deactivate();
            LockdownService.Current = oldLockdown;
            EmiOffers.OpenExternalUrl = oldOpen;
            ExternalOpener.Shell = oldShell;
            EmiOffers.FireMoment = oldFire;
            Dispatcher.UIThread.RunJobs();
            CoreSettings.ServiceProvider = oldSettings;
            CleanupDir(dir);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task AssetsOfferChecksRemoteMediaAndLiveShellAndNavigatesToAssetsTab() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        AmbientBeatLoopsTests.Setup();
        var (dir, settings) = IsolatedSettings();
        var oldSettings = CoreSettings.ServiceProvider;
        var oldShellProvider = EmiTargets.ShellProvider;
        var oldLockdown = LockdownService.Current;
        using var ld = new LockdownService();
        MainShellWindow? shell = null;
        try
        {
            CoreSettings.ServiceProvider = () => settings;
            LockdownService.Current = ld;
            settings.Current.MediaSource = "local";
            settings.Current.RemoteMediaConsented = false;

            // Detached: no shell means infeasible and Run is a safe no-op.
            EmiTargets.ShellProvider = () => null;
            Assert.False(EmiOffers.EffectFeasible("assets"));
            EmiOffers.Run("assets", true);

            shell = new MainShellWindow();
            shell.Show();
            EmiTargets.ShellProvider = () => shell;
            Assert.Equal("settings", shell.CurrentTab);

            // Fresh "mixed" without consent still uses local media only, so the offer is feasible.
            settings.Current.MediaSource = "mixed";
            settings.Current.RemoteMediaConsented = false;
            Assert.True(EmiOffers.EffectFeasible("assets"));

            // Consented remote media makes the offer infeasible.
            settings.Current.RemoteMediaConsented = true;
            Assert.False(EmiOffers.EffectFeasible("assets"));

            // Local media makes it feasible and Run opens the Assets tab without mutating settings.
            settings.Current.MediaSource = "local";
            settings.Current.RemoteMediaConsented = false;
            Assert.True(EmiOffers.EffectFeasible("assets"));
            EmiOffers.Run("assets", true);
            Assert.Equal("assets", shell.CurrentTab);
            Assert.Equal("local", settings.Current.MediaSource);
            Assert.False(settings.Current.RemoteMediaConsented);

            // Lockdown + OfflineMode: still navigates cleanly without throwing.
            shell.ShowTab("settings");
            settings.Current.OfflineMode = true;
            ld.Activate(TimeSpan.FromMinutes(15));
            Assert.True(EmiOffers.EffectFeasible("assets"));
            EmiOffers.Run("assets", true);
            Assert.Equal("assets", shell.CurrentTab);
            ld.Deactivate();

            // Closed shell (PlatformImpl == null) is infeasible and Run is a safe no-op.
            shell.ShowTab("settings");
            shell.MarkExitRequestedForTest();
            shell.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(shell.PlatformImpl);
            Assert.False(EmiOffers.EffectFeasible("assets"));
            EmiOffers.Run("assets", true);
            Assert.Equal("settings", shell.CurrentTab);
        }
        finally
        {
            if (ld.IsActive) ld.Deactivate();
            LockdownService.Current = oldLockdown;
            EmiTargets.ShellProvider = oldShellProvider;
            if (shell != null)
            {
                shell.MarkExitRequestedForTest();
                try { shell.Close(); } catch { }
            }
            FeatureIntroPopup.ResetForTests();
            Dispatcher.UIThread.RunJobs();
            CoreSettings.ServiceProvider = oldSettings;
            CleanupDir(dir);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task PanicSilencesBookAndNoMediaOffersAndClosedDeskCannotOpenBook() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        AmbientBeatLoopsTests.Setup();
        using var emi = new EmiTestScope();
        var (dir, settings) = IsolatedSettings();
        var oldSettings = CoreSettings.ServiceProvider;
        var oldAskSit = EmiLineEngine.AskSituationProbe;
        var oldShellProvider = EmiTargets.ShellProvider;
        var oldOpen = EmiOffers.OpenExternalUrl;
        var desk = EmiDeskService.Instance;
        try
        {
            CoreSettings.ServiceProvider = () => settings;
            settings.Current.EmiDeskEnabled = true;
            settings.Current.EmiDeskOffers = true;
            settings.Current.EmiDeskMuteAvatar = false;
            EmiState.NoteSummon();
            EmiState.NoteSummon();
            await desk.Summon("test");
            var win = desk.Window!;
            Assert.True(EmiState.Current.SummonCount >= 3);

            // Panic arms the engine hold and silences both bookOffer and noMediaYet asks.
            EmiLineEngine.AskSituationProbe = () => true;
            PanicAftermath.ArmQuiet();
            desk.PanicSilence();
            var engine = EmiLineEngine.Instance;
            Assert.True(engine.HoldActive);
            var bookCtx = EmiLineEngine.ToCtx(new { why = "tourFinished" });
            Assert.Null(engine.Draw("bookOffer", bookCtx));
            Assert.Null(engine.DrawAsk("bookOffer", bookCtx));
            Assert.False(engine.EverSpent("bookOffer"));
            Assert.Null(engine.Draw("noMediaYet", null));
            Assert.Null(engine.DrawAsk("noMediaYet", null));

            // Direct OpenBook on a closed EmiDeskWindow is a safe no-op.
            win.ShutDown();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(win.PlatformImpl);
            win.OpenBook();
            Assert.Null(win.Book);

            // Running all three offers with no desk and no shell never throws.
            EmiTargets.ShellProvider = () => null;
            var opened = new List<string>();
            EmiOffers.OpenExternalUrl = url => opened.Add(url);
            EmiOffers.Run("book:open", true);
            EmiOffers.Run("packs", true);
            EmiOffers.Run("assets", true);
            Assert.Equal(new[] { DiscordLinks.PackCatalogue }, opened);
        }
        finally
        {
            EmiBookOffer.Stop();
            PanicAftermath.EndQuiet();
            EmiLineEngine.AskSituationProbe = oldAskSit;
            EmiTargets.ShellProvider = oldShellProvider;
            EmiOffers.OpenExternalUrl = oldOpen;
            desk.Window?.ShutDown();
            Dispatcher.UIThread.RunJobs();
            CoreSettings.ServiceProvider = oldSettings;
            CleanupDir(dir);
        }
    });
}
