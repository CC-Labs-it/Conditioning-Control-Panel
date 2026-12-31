using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using Newtonsoft.Json.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Localization;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Settings · Log in -> "Sign in via Web": Core V2DeviceCodeService over a stubbed server, polled on a stepped clock.</summary>
public sealed class LoginDeviceCodeTests
{
    [Fact]
    public void DevicePanelUsesLocalizedCopy() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var dialog = new LoginDialog();
        try
        {
            var panel = dialog.FindControl<StackPanel>("DeviceCodePanel")!;
            var texts = panel.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            foreach (var key in new[] { "login_device_title", "login_device_body", "login_device_your_code",
                "login_device_open_manually", "login_device_copy_code", "login_device_open_again",
                "login_device_waiting", "btn_cancel" })
                Assert.Contains(Loc.Get(key), texts);
        }
        finally { dialog.Close(); }
    });

    [Theory]
    [InlineData("Sign-in is temporarily paused.", "Sign-in is temporarily paused.")]
    [InlineData("Redis ECONNREFUSED", "Server error. Please try again later.")]
    public Task FailedInitiationShowsTheSanitizedServerError(string serverError, string expected) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var (oldCodes, oldTell) = (LoginDialog.DeviceCodes, LoginDialog.Tell);
            using var wire = new FailedInitiationWire(serverError);
            string? displayed = null;
            LoginDialog.DeviceCodes = () => new V2DeviceCodeService(wire);
            LoginDialog.Tell = (_, _, message) => { displayed = message; return Task.CompletedTask; };
            var dialog = new LoginDialog();
            try
            {
                Click(dialog.FindControl<Button>("BtnLoginDeviceCode")!);
                await Until(() => displayed != null);
                Assert.Equal(expected, displayed);
                Assert.True(dialog.FindControl<StackPanel>("ProviderPanel")!.IsVisible);
                Assert.False(dialog.FindControl<StackPanel>("DeviceCodePanel")!.IsVisible);
                Assert.Null(dialog.Result);
            }
            finally
            {
                dialog.Close();
                (LoginDialog.DeviceCodes, LoginDialog.Tell) = (oldCodes, oldTell);
            }
        });

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public Task ThrowingDeviceCodeStartShowsWpfLoginFailure(string language) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var (oldCodes, oldTell) = (LoginDialog.DeviceCodes, LoginDialog.Tell);
            var loc = LocalizationManager.Instance;
            var oldLanguage = loc.CurrentLanguage;
            string? displayed = null;
            LoginDialog.DeviceCodes = () => throw new InvalidOperationException("Device-code start failed");
            LoginDialog.Tell = (_, _, message) => { displayed = message; return Task.CompletedTask; };
            var dialog = new LoginDialog();
            try
            {
                loc.SetLanguage(language);
                Click(dialog.FindControl<Button>("BtnLoginDeviceCode")!);
                await Until(() => displayed != null);
                Assert.Equal(Loc.Get("login_failed_please_try_again"), displayed);
                Assert.True(dialog.FindControl<StackPanel>("ProviderPanel")!.IsVisible);
                Assert.False(dialog.FindControl<StackPanel>("DeviceCodePanel")!.IsVisible);
                Assert.Null(dialog.Result);
            }
            finally
            {
                dialog.Close();
                (LoginDialog.DeviceCodes, LoginDialog.Tell) = (oldCodes, oldTell);
                loc.SetLanguage(oldLanguage);
            }
        });

    private sealed class FailedInitiationWire(string error) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("/v2/auth/device/initiate", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { error }))
            });
        }
    }

    private static readonly DateTimeOffset T0 = new(2026, 10, 9, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Stepped clock whose timers fire only on <see cref="Advance"/> (Task.Delay(TimeSpan, TimeProvider)).</summary>
    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = T0;
        private readonly List<T> _timers = new();
        public override DateTimeOffset GetUtcNow() => _now;
        public override ITimer CreateTimer(TimerCallback cb, object? state, TimeSpan due, TimeSpan period)
        {
            var t = new T(this, () => cb(state));
            _timers.Add(t);
            t.Change(due, period);
            return t;
        }
        public void Advance(TimeSpan by)
        {
            var end = _now + by;
            for (T? next; (next = _timers.Find(t => t.Due <= end)) != null;)
            {
                _now = next.Due!.Value;
                next.Due = null;
                next.Fire();
            }
            _now = end;
        }
        private sealed class T(Clock clock, Action fire) : ITimer
        {
            public DateTimeOffset? Due;
            public void Fire() => fire();
            public bool Change(TimeSpan due, TimeSpan period) { Due = due == Timeout.InfiniteTimeSpan ? null : clock._now + due; return true; }
            public void Dispose() => Due = null;
            public ValueTask DisposeAsync() { Dispose(); return default; }
        }
    }

    /// <summary>The proxy: initiate hands out ABCDEF, each poll answers the next queued (status, body).</summary>
    private sealed class Wire(DateTimeOffset expires, params (HttpStatusCode, string)[] polls) : HttpMessageHandler
    {
        public int Polls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var path = r.RequestUri!.AbsolutePath;
            if (path == "/v2/auth/device/initiate")
                return Reply(HttpStatusCode.OK, $$"""{"code":"ABCDEF","session_id":"sess-1234567","expires_at":"{{expires:O}}"}""");
            if (path == "/v2/auth/device/poll")
            {
                var (status, body) = polls[Math.Min(Polls++, polls.Length - 1)];
                return Reply(status, body);
            }
            return Reply(HttpStatusCode.NotFound, "{}"); // the post-login profile read: nothing to adopt
        }
        private static Task<HttpResponseMessage> Reply(HttpStatusCode s, string body) =>
            Task.FromResult(new HttpResponseMessage(s) { Content = new StringContent(body) });
    }

    /// <summary>Runs dispatcher work until <paramref name="done"/>; bounded, no wall-clock waits.</summary>
    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Yield();
        }
        Assert.True(done());
    }

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task Run(Wire wire, Func<LoginDialog, Clock, AppSettings, Task> body)
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().WithInterFont()
                .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register).UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var (oldGet, oldSet) = (CoreSecrets.RetrieveProvider, CoreSecrets.StoreProvider);
        var secrets = new Dictionary<string, string?>(); // memory only: never the keyring
        (CoreSecrets.RetrieveProvider, CoreSecrets.StoreProvider) = (n => secrets.GetValueOrDefault(n), (n, v) => secrets[n] = v);
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = CoreSettings.Current;
        (s.UnifiedId, s.OfflineMode, s.OfflineUsername) = (null, false, "Bambi");
        var (oldCodes, oldClock, oldV2, oldShell, oldUid, oldSync) =
            (LoginDialog.DeviceCodes, LoginDialog.Clock, AccountSeed.NewV2, ExternalOpener.Shell, CoreAccount.UnifiedUserId, AccountSeed.Sync);
        var clock = new Clock();
        LoginDialog.DeviceCodes = () => new V2DeviceCodeService(wire);
        LoginDialog.Clock = clock;
        AccountSeed.NewV2 = () => new V2AuthService(() => s, wire);
        AccountSeed.Sync = null;
        ExternalOpener.Shell = _ => true; // never a real browser
        var language = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("de"); // prove status/error text is localized, not English literals
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            shell.ShowTab("appsettings");
            Dispatcher.UIThread.RunJobs();
            Click(shell.Named<SettingsTabView>("SettingsTab")!.FindControl<Button>("BtnUnifiedLogin")!);
            Dispatcher.UIThread.RunJobs();
            var dialog = shell.OwnedWindows.OfType<LoginDialog>().Single();
            Click(dialog.FindControl<Button>("BtnLoginDeviceCode")!);
            await Until(() => dialog.FindControl<StackPanel>("DeviceCodePanel")!.IsVisible);
            Assert.Equal("ABC-DEF", dialog.FindControl<TextBlock>("TxtDeviceCode")!.Text);
            Assert.Equal(V2DeviceCodeService.VerificationUrl, dialog.FindControl<TextBox>("TxtVerificationUrl")!.Text);
            Assert.Equal(Loc.Get("login_device_waiting"), dialog.FindControl<TextBlock>("TxtDeviceStatus")!.Text);
            await body(dialog, clock, s);
        }
        finally
        {
            LocalizationManager.Instance.SetLanguage(language);
            foreach (var w in shell.OwnedWindows.ToList()) w.Close();
            shell.Close();
            CoreSettings.ServiceProvider = null;
            (CoreSecrets.RetrieveProvider, CoreSecrets.StoreProvider) = (oldGet, oldSet);
            (LoginDialog.DeviceCodes, LoginDialog.Clock, AccountSeed.NewV2, ExternalOpener.Shell, CoreAccount.UnifiedUserId, AccountSeed.Sync) =
                (oldCodes, oldClock, oldV2, oldShell, oldUid, oldSync);
        }
    }

    [Theory]
    [InlineData(false, null, null)]
    [InlineData(true, true, null)]
    [InlineData(true, false, null)]
    [InlineData(false, true, null)]
    [InlineData(false, false, null)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public Task TheBrowserConfirmationSignsInAfterPollingEveryThreeSeconds(bool bare, bool? needsName, bool? nestedName)
    {
        var confirmed = JObject.Parse(bare
            ? """{"auth_token":"tok-dev","unified_id":"u_dev"}"""
            : """{"auth_token":"tok-dev","unified_id":"u_dev","user":{"unified_id":"u_dev","display_name":"Bambi Dev"}}""");
        if (needsName is bool needed) confirmed["needs_display_name"] = needed;
        if (confirmed["user"] is JObject user)
        {
            user["display_name"] = needsName == true ? "Old name" : needsName == false ? null : "Bambi Dev";
            if (nestedName is bool nested) user["needs_display_name"] = nested;
        }
        var wire = new Wire(T0.AddMinutes(10),
            (HttpStatusCode.Accepted, "{}"),
            (HttpStatusCode.OK, confirmed.ToString()));
        return AvaloniaTestDispatcher.RunAsync(() => Run(wire, async (dialog, clock, s) =>
            {
                var shell = Assert.IsType<MainShellWindow>(dialog.Owner);
                // Oppose the server flag: its answer must win for either local name state.
                s.UserDisplayName = needsName == true ? "Old name" : null;
                clock.Advance(TimeSpan.FromSeconds(2.9));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(0, wire.Polls); // WPF waits 3 s before the first poll

                clock.Advance(TimeSpan.FromSeconds(0.1));
                await Until(() => wire.Polls == 1);
                Dispatcher.UIThread.RunJobs();
                Assert.True(dialog.IsVisible); // 202: still waiting

                clock.Advance(TimeSpan.FromSeconds(3));
                await Until(() => !dialog.IsVisible);
                await dialog.DevicePoll;
                Assert.Equal(2, wire.Polls);
                Assert.Equal("device_code", dialog.Result?.Provider);
                Assert.Equal(needsName, dialog.Result?.ServerNeedsDisplayName);
                if (needsName == true) await Until(() => shell.OwnedWindows.OfType<DisplayNameDialog>().Any());
                else { Dispatcher.UIThread.RunJobs(); Assert.Empty(shell.OwnedWindows.OfType<DisplayNameDialog>()); }
                Assert.Equal("u_dev", s.UnifiedId);
                Assert.Equal("tok-dev", s.AuthToken);
                Assert.Equal("u_dev", CoreAccount.UnifiedUserId);
                await dialog.ProfileLoad;
            }));
    }

    [Fact]
    public Task AnExpiredCodeSaysSoAndReturnsToTheProviders()
    {
        var wire = new Wire(T0.AddSeconds(5), (HttpStatusCode.Accepted, "{}"));
        return AvaloniaTestDispatcher.RunAsync(() => Run(wire, async (dialog, clock, s) =>
            {
                clock.Advance(TimeSpan.FromSeconds(3));
                await Until(() => wire.Polls == 1);
                Dispatcher.UIThread.RunJobs();
                clock.Advance(TimeSpan.FromSeconds(3)); // past the server's expires_at: no second poll
                await Until(() => dialog.OwnedWindows.OfType<MessageDialog>().Any());
                var box = dialog.OwnedWindows.OfType<MessageDialog>().Single();
                Assert.Equal(Loc.Get("login_device_expired"), box.FindControl<TextBlock>("TxtMessage")!.Text);
                box.Close();
                await dialog.DevicePoll;
                Assert.Equal(1, wire.Polls);
                Assert.True(dialog.FindControl<StackPanel>("ProviderPanel")!.IsVisible);
                Assert.False(dialog.FindControl<StackPanel>("DeviceCodePanel")!.IsVisible);
                Assert.Null(s.UnifiedId);

                clock.Advance(TimeSpan.FromMinutes(1));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(1, wire.Polls); // the loop is over
            }));
    }

    /// <summary>WPF MainWindow.Login.cs:209: the server's needs_display_name (device-code reply) beats a
    /// non-blank local name, and the shell asks right after sign-in.</summary>
    [Fact]
    public Task AServerThatNeedsADisplayNameMakesTheShellAskAfterDeviceSignIn()
    {
        var wire = new Wire(T0.AddMinutes(10),
            (HttpStatusCode.OK, """{"auth_token":"tok-dev","unified_id":"u_dev","needs_display_name":true,"user":{"unified_id":"u_dev","display_name":"Bambi Dev"}}"""));
        return AvaloniaTestDispatcher.RunAsync(() => Run(wire, async (dialog, clock, s) =>
            {
                var shell = (Window)dialog.Owner!;
                clock.Advance(TimeSpan.FromSeconds(3));
                await Until(() => !dialog.IsVisible);
                await dialog.DevicePoll;
                Assert.True(dialog.Result!.ServerNeedsDisplayName);
                await Until(() => shell.OwnedWindows.OfType<DisplayNameDialog>().Any());
            }));
    }

    [Fact]
    public Task CopyUsesRawCodeAndLocalizedFeedback() => AvaloniaTestDispatcher.RunAsync(() =>
        Run(new Wire(T0.AddMinutes(1)), async (dialog, clock, settings) =>
        {
            Click(dialog.FindControl<Button>("BtnDeviceCodeCopy")!);
            await Until(() => dialog.FindControl<TextBlock>("TxtDeviceStatus")!.Text == Loc.Get("login_device_copied"));
            Assert.Equal("ABCDEF", await dialog.Clipboard!.TryGetTextAsync());
        }));

    /// <summary>WPF BrowserLauncher.OpenUrlOrPrompt: a sign-in link no browser takes is copied and the user told so.</summary>
    [Fact]
    public Task AnUnopenableSignInLinkIsCopiedAndExplained() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().WithInterFont()
                .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register).UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var old = (ExternalOpener.Shell, ExternalOpener.IsWindows, ExternalOpener.StartBrowserFallback);
        var attempts = new List<string>();
        var dialog = new LoginDialog();
        try
        {
            ExternalOpener.Shell = _ => false;
            ExternalOpener.IsWindows = () => true;
            ExternalOpener.StartBrowserFallback = info => { attempts.Add(info.FileName); return false; };
            dialog.Show();
            const string url = "http://127.0.0.1:9/oauth"; // loopback: the only kind a sandboxed test may open
            var open = dialog.OpenBrowserAsync(url, "sign in with Patreon");
            await Until(() => dialog.OwnedWindows.OfType<MessageDialog>().Any());
            var box = dialog.OwnedWindows.OfType<MessageDialog>().Single();
            Assert.Equal(new[] { "explorer.exe", "cmd.exe", "rundll32.exe" },
                attempts.Select(path => path.Split('\\').Last()));
            Assert.All(attempts, path => Assert.Contains(@"\", path));
            Assert.Equal(Loc.Get("title_open_link_in_browser"), box.FindControl<TextBlock>("TxtTitle")!.Text);
            Assert.Equal(Loc.GetF("msg_browser_no_default_for", "sign in with Patreon") + Loc.GetF("msg_browser_link_copied", url),
                box.FindControl<TextBlock>("TxtMessage")!.Text);
            box.Close();
            await open;
        }
        finally
        {
            dialog.Close();
            (ExternalOpener.Shell, ExternalOpener.IsWindows, ExternalOpener.StartBrowserFallback) = old;
        }
    });
}
