using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Leash;
using Xunit;
using AvApp = global::ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>Lane z16 (audit e1 part A): what a session start does beside the session, as WPF 7.4.5 does it.
/// The empty-library notice and the intensity ramp come only from StartEngine (StartStop.cs:319, :406), which
/// a remote or leash start reaches with the engine off even while a controller is connected
/// (RemoteControl.cs:1316-1319); a leash start is a remote start (AppLeashTaskHost.cs:124); and a locked
/// control gets its own bound tip back (SessionLock.cs:131, 149-150).</summary>
public sealed class SessionStartPathsZ16Tests
{
    private static void EnsureApp()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private static void QuietEffects(AppSettings s)
    {
        s.FlashEnabled = s.SubliminalEnabled = s.BubblesEnabled = s.BouncingTextEnabled = false;
        s.LockCardEnabled = s.PopQuizEnabled = s.MindWipeEnabled = s.MandatoryVideosEnabled = s.BubbleCountEnabled = false;
        s.SpiralEnabled = s.PinkFilterEnabled = s.IntensityRampEnabled = false;
        s.PanicKeyEnabled = false;
        s.SkipMandatoryVideoEnhanceNudge = true;
    }

    private sealed class RefusingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private static void Teardown(MainShellWindow shell, SessionRunner runner)
    {
        foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
        runner.Stop();
        CoreEngine.StoppedHook = null;
        CoreEngine.Stop();
        AvApp.Sessions = null;
        CoreSession.IsSessionRunningProvider = null;
        shell.Close();
        Dispatcher.UIThread.RunJobs();
    }

    private static void RetireToasts(Panel host)
    {
        foreach (var toast in host.Children.OfType<Border>()) (toast.Tag as DispatcherTimer)?.Stop();
        host.Children.Clear();
    }

    [Fact]
    public Task ARemoteStartWithTheEngineOffWarnsOfAnEmptyLibraryEvenWithAControllerOn() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var oldSettings = CoreSettings.ServiceProvider;
        var oldAssets = CorePaths.EffectiveAssetsProvider;
        var oldRelay = RemoteControlTabView.Relay;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = service.Current;
        QuietEffects(s);
        s.MediaSource = "local";
        var root = Path.Combine(CorePaths.UserData, "z16-empty-" + Guid.NewGuid().ToString("N"));
        CorePaths.EffectiveAssetsProvider = () => root;
        var drain = new StackPanel();
        AvApp.Notifications.AttachHost(drain);
        RetireToasts(drain);
        var host = new StackPanel();
        AvApp.Notifications.AttachHost(host);
        using var relay = new RemoteRelay(() => null, () => "test-user", "test", (_, _) => null, _ => { }, new RefusingHandler());
        var shell = new MainShellWindow();
        var runner = AvApp.Sessions = new SessionRunner(new SessionLogService());
        try
        {
            RemoteControlTabView.Relay = new Lazy<RemoteRelay>(() => relay);
            _ = RemoteControlTabView.Relay.Value;
            typeof(RemoteRelay).GetProperty(nameof(RemoteRelay.ControllerConnected))!.SetValue(relay, true);
            shell.Show();
            CoreEngine.StoppedHook = shell.OnEngineStopped;
            // The session itself shows no flashes: the notice reads the player's own switch, as StartEngine does
            // before the session's overrides.
            s.FlashEnabled = true;
            var session = new Session { Id = "remote_session", Name = "Remote Session", DurationMinutes = 30 };
            shell.StartSession(session, remote: true);
            Dispatcher.UIThread.RunJobs();
            Assert.True(runner.IsRunning);
            Assert.Single(host.Children);

            // The list's own start with a controller connected goes through BtnStart_Click, which returns at once.
            Assert.False(MainShellWindow.SessionStartReachesStartEngine(engineRunning: false, remote: false, program: false, controllerConnected: true));
            Assert.True(MainShellWindow.SessionStartReachesStartEngine(engineRunning: false, remote: false, program: true, controllerConnected: true));
            Assert.False(MainShellWindow.SessionStartReachesStartEngine(engineRunning: true, remote: true, program: false, controllerConnected: false));
        }
        finally
        {
            RetireToasts(host);
            typeof(RemoteRelay).GetProperty(nameof(RemoteRelay.ControllerConnected))!.SetValue(relay, false);
            RemoteControlTabView.Relay = oldRelay;
            Teardown(shell, runner);
            CoreSettings.ServiceProvider = oldSettings;
            CorePaths.EffectiveAssetsProvider = oldAssets;
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ASessionStartedOverARunningEngineDoesNotStartTheRamp() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var oldSettings = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = service.Current;
        QuietEffects(s);
        var shell = new MainShellWindow();
        var runner = AvApp.Sessions = new SessionRunner(new SessionLogService());
        try
        {
            shell.Show();
            CoreEngine.StoppedHook = shell.OnEngineStopped;
            CoreEngine.Start(systemInitiated: true);   // the engine runs with the ramp off
            Assert.False(shell.Ramp.IsActive);
            s.IntensityRampEnabled = true;             // switched on mid-run: WPF starts it only at the next StartEngine
            shell.StartSession(new Session { Id = "over_engine", Name = "Over the engine", DurationMinutes = 30 });
            Dispatcher.UIThread.RunJobs();
            Assert.True(runner.IsRunning);
            Assert.False(shell.Ramp.IsActive);
        }
        finally
        {
            shell.StopEngineRamp();
            Teardown(shell, runner);
            CoreSettings.ServiceProvider = oldSettings;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ALeashSessionStartsAsARemoteStartDoes() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var oldSettings = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        QuietEffects(service.Current);
        var oldShell = LeashTaskHost.Shell;
        var shell = new MainShellWindow();
        var runner = AvApp.Sessions = new SessionRunner(new SessionLogService());
        var host = new LeashTaskHost();
        try
        {
            shell.Show();
            CoreEngine.StoppedHook = shell.OnEngineStopped;
            LeashTaskHost.Shell = () => shell;
            Assert.True(host.StartSession(PunishKind.Pink, 5));
            Dispatcher.UIThread.RunJobs();
            Assert.True(runner.IsRunning);
            Assert.Equal("leash_pink", runner.CurrentSession?.Id);
            // WPF StartSessionFromRemote marks the run controller-owned (RemoteControl.cs:1328).
            Assert.True(shell.IsSessionRemoteStarted);
            // A second start is refused while one runs (AppLeashTaskHost.cs:121).
            Assert.False(host.StartSession(PunishKind.Detention, 5));
            Assert.Equal("leash_pink", runner.CurrentSession?.Id);
        }
        finally
        {
            LeashTaskHost.Shell = oldShell;
            (host as IDisposable)?.Dispose();
            Teardown(shell, runner);
            CoreSettings.ServiceProvider = oldSettings;
        }
        return Task.CompletedTask;
    });

    private sealed class TipSource : System.ComponentModel.INotifyPropertyChanged
    {
        private string _text = "first";
        public string Text { get => _text; set { _text = value; PropertyChanged?.Invoke(this, new(nameof(Text))); } }
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    }

    [Fact]
    public void ALockedControlGetsItsBoundTipBack() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        var source = new TipSource();
        var bound = new Button();
        bound.Bind(ToolTip.TipProperty, new Binding(nameof(TipSource.Text)) { Source = source });
        var plain = new Button();
        ToolTip.SetTip(plain, "plain");
        var none = new Button();

        foreach (var b in new[] { bound, plain, none }) SessionLock.ApplyLockToolTip(b, true, "held by the session");
        foreach (var b in new[] { bound, plain, none }) Assert.Equal("held by the session", ToolTip.GetTip(b));
        SessionLock.ApplyLockToolTip(bound, true, "still held");   // a repaint while locked
        Assert.Equal("still held", ToolTip.GetTip(bound));
        foreach (var b in new[] { bound, plain, none }) SessionLock.ApplyLockToolTip(b, false, null);

        Assert.Equal("first", ToolTip.GetTip(bound));
        source.Text = "second";   // a language switch after the session: the binding is live again
        Assert.Equal("second", ToolTip.GetTip(bound));
        Assert.Equal("plain", ToolTip.GetTip(plain));
        Assert.Null(ToolTip.GetTip(none));
        Assert.False(SessionLock.HoldsToolTip(bound));
    });
}
