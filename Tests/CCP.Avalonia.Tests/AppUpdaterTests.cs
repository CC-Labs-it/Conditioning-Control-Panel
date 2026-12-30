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
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Media;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The updater on Linux: sandbox stays offline, WPF's pending outcome is consumed, the pill
/// names the fake newer version and clicking it opens the releases page without downloading.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class AppUpdaterTests
{
    private sealed class FakeFeed : HttpMessageHandler
    {
        public readonly List<string> Requests = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!.AbsolutePath);
            const string latest = """
                {"tag_name":"v99.1.0","body":"notes","assets":[{"name":"ConditioningControlPanel-99.1.0-Setup.exe","size":1234,
                 "browser_download_url":"http://127.0.0.1:9/dl/ConditioningControlPanel-99.1.0-Setup.exe"}]}
                """;
            // ccp-bugs #1627: Latest (99.2.0) is Windows-only; the Linux head must offer the 99.1.0 beta instead.
            const string list = """
                [{"tag_name":"v99.2.0","draft":false,"prerelease":false,"body":"win","html_url":"https://github.com/CC-Labs-it/Conditioning-Control-Panel/releases/tag/v99.2.0",
                  "assets":[{"name":"ConditioningControlPanel-99.2.0-Setup.exe","size":1,"browser_download_url":"http://127.0.0.1:9/dl/a"}]},
                 {"tag_name":"v99.1.0-linux-beta1","draft":false,"prerelease":true,"body":"notes","html_url":"https://github.com/CC-Labs-it/Conditioning-Control-Panel/releases/tag/v99.1.0-linux-beta1",
                  "assets":[{"name":"ConditioningControlPanel-99.1.0-linux-x64.tar.gz","size":1234,"browser_download_url":"http://127.0.0.1:9/dl/b"}]}]
                """;
            var json = request.RequestUri.AbsolutePath.EndsWith("/releases", StringComparison.Ordinal) ? list : latest;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }

    [Theory]
    [InlineData("http://127.0.0.1:9/api", true)]
    [InlineData("http://[::1]:9/api", true)]
    [InlineData("http://localhost:9/api", true)]
    [InlineData("http://loopback:9/", false)]
    [InlineData("http://u:p@127.0.0.1/", false)]
    [InlineData("ftp://127.0.0.1/", false)]
    [InlineData("https://api.github.com/x", false)]
    public void OnlyLiteralLoopbackOverridesAreHonoured(string url, bool honoured)
    {
        // One Core rule for CCP_UPDATE_API_URL and CCP_CONTENT_BASE_URL.
        Assert.Equal(honoured, LoopbackUrl.IsHonoured(url, out _));
        try
        {
            Environment.SetEnvironmentVariable("CCP_UPDATE_API_URL", url);
            Assert.Equal(honoured, AppUpdater.ApiBase() != null);   // sandboxed: refused = no network
        }
        finally { Environment.SetEnvironmentVariable("CCP_UPDATE_API_URL", null); }
    }

    [Fact]
    public async Task LinuxPillShowsVersionOpensPageAndNeverDownloads()
    {
        // Windows CI is not an Inno install (no unins000/registry key), so CheckAsync stays quiet there.
        if (OperatingSystem.IsWindows()) Assert.Skip("Linux notify path; the Windows install path needs an Inno install.");
        var feed = new FakeFeed();
        var oldVersion = CoreReleaseContent.AppVersionProvider;
        var oldOpen = AppUpdater.OpenUrl;
        var oldBeta = AppUpdater.BetaInstall;
        var oldAccepted = CoreSettings.Current.HasAcceptedAgeVerification;
        string? opened = null;
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            try
            {
                if (Application.Current is null)
                    AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                        .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();

                // A sandbox with no loopback feed never reaches GitHub.
                Environment.SetEnvironmentVariable("CCP_UPDATE_API_URL", null);
                Assert.Null(AppUpdater.ApiBase());
                Environment.SetEnvironmentVariable("CCP_UPDATE_API_URL", "https://api.github.com/x");
                Assert.Null(AppUpdater.ApiBase());
                Environment.SetEnvironmentVariable("CCP_UPDATE_API_URL", "http://127.0.0.1:9/api");
                Assert.Equal("http://127.0.0.1:9/api", AppUpdater.ApiBase());

                AppUpdater.Handler = feed;
                AppUpdater.BetaInstall = () => true;
                AppUpdater.OpenUrl = (_, url) => { opened = url; return Task.CompletedTask; };
                CoreReleaseContent.AppVersionProvider = () => "6.11.3";

                // WPF's marker from a run that installed fine: consumed silently on first run.
                File.WriteAllText(ReleaseFeed.AttemptFilePath(CorePaths.UserData), "6.11.3");
                File.WriteAllText(ReleaseFeed.AttemptResultFilePath(CorePaths.UserData), "0");

                CoreSettings.Current.HasAcceptedAgeVerification = false;
                ReleaseFeed.ClearSkippedUpdateVersion(CorePaths.UserData);
                var shell = new MainShellWindow();
                StartupLadder.ModalWindowReady = () => shell.IsVisible;
                shell.Show();
                var prior = new TaskCompletionSource();
                StartupLadder.EnqueueModal("prior", 20, () => prior.Task);
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                ((StartupLadder.TestClock)StartupLadder.Time).Advance(StartupLadder.ModalSettle);
                for (var i = 0; i < 5; i++) await Task.Yield();
                var startup = AppUpdater.StartupAsync(shell);
                await Task.Delay(1500);
                Assert.Null(AppUpdater.OpenDialog);   // waits behind the age gate
                Assert.Empty(feed.Requests);
                CoreSettings.Current.HasAcceptedAgeVerification = true;
                await startup;
                Assert.True(MainShellWindow.IsStartupDialogShowing);
                Assert.Null(AppUpdater.OpenDialog);
                prior.SetResult();
                for (var i = 0; i < 5; i++) await Task.Yield();
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                ((StartupLadder.TestClock)StartupLadder.Time).Advance(StartupLadder.ModalSettle);
                for (var i = 0; i < 100 && AppUpdater.OpenDialog is null; i++) await Task.Delay(50);
                var dialog = AppUpdater.OpenDialog;
                Assert.NotNull(dialog);   // offered once at startup, as WPF App.xaml.cs:4903
                Assert.Equal(Loc.Get("btn_download_installer_manually"),
                    ((TextBlock)dialog!.FindControl<Button>("BtnInstall")!.Content!).Text);   // Linux: notify variant

                Assert.False(File.Exists(ReleaseFeed.AttemptFilePath(CorePaths.UserData)));
                Assert.False(File.Exists(ReleaseFeed.AttemptResultFilePath(CorePaths.UserData)));
                var pill = shell.Named<Button>("BtnUpdateAvailable")!;
                Assert.Equal(Loc.Get("btn_update_now"), pill.Content);   // WPF App.xaml.cs:5608 "UPDATE"
                Assert.Equal(Loc.GetF("tooltip_update_to_version_download", "99.1.0"), ToolTip.GetTip(pill));

                await AppUpdater.PillClickedAsync(shell);
                // The Linux beta's own page, never /releases/latest (Windows-only 99.2.0, ccp-bugs #1627).
                Assert.Equal("https://github.com/CC-Labs-it/Conditioning-Control-Panel/releases/tag/v99.1.0-linux-beta1", opened);
                // Only the release list was read: no releases/latest, no releases/tags lookup, no asset GET.
                Assert.Equal(new[] { "/api/releases" }, feed.Requests);

                // "Later": the version is skipped for 24h, so the next startup neither lights nor asks.
                dialog.FindControl<Button>("BtnLater")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                for (var i = 0; i < 100 && ReleaseFeed.GetSkippedUpdateVersion(CorePaths.UserData) != "99.1.0"; i++) await Task.Delay(50);
                Assert.Equal("99.1.0", ReleaseFeed.GetSkippedUpdateVersion(CorePaths.UserData));
                var shell2 = new MainShellWindow();
                shell2.Show();
                await AppUpdater.StartupAsync(shell2);
                Assert.Null(AppUpdater.OpenDialog);
                Assert.NotEqual("UpdateAvailable", shell2.Named<Button>("BtnUpdateAvailable")!.Tag);
                shell2.Close();
                shell.Close();
            }
            finally
            {
                AppUpdater.Handler = null;
                AppUpdater.BetaInstall = oldBeta;
                AppUpdater.OpenUrl = oldOpen;
                CoreReleaseContent.AppVersionProvider = oldVersion;
                CoreSettings.Current.HasAcceptedAgeVerification = oldAccepted;
                ReleaseFeed.ClearSkippedUpdateVersion(CorePaths.UserData);
                Environment.SetEnvironmentVariable("CCP_UPDATE_API_URL", null);
            }
        });
    }

    [Theory, InlineData(false), InlineData(true)]
    public Task FailedUpdateReportWaitsForTheEarlierModal(bool tray) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var version = CoreReleaseContent.AppVersionProvider;
        var accepted = CoreSettings.Current.HasAcceptedAgeVerification;
        MainShellWindow? shell = null;
        try
        {
            CoreReleaseContent.AppVersionProvider = () => "99.1.0";
            CoreSettings.Current.HasAcceptedAgeVerification = true;
            Environment.SetEnvironmentVariable("CCP_UPDATE_API_URL", "http://127.0.0.1:9/api");
            AppUpdater.Handler = new FakeFeed();
            ReleaseFeed.SetPendingUpdateAttempt(CorePaths.UserData, "99.2.0");
            shell = new MainShellWindow();
            var ready = true;   // tray: the ladder never sees a ready panel and abandons the report
            StartupLadder.ModalWindowReady = () => ready && shell.IsVisible;
            shell.Show();
            var prior = new TaskCompletionSource();
            StartupLadder.EnqueueModal("prior", 5, () => prior.Task);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            ((StartupLadder.TestClock)StartupLadder.Time).Advance(StartupLadder.ModalSettle);
            for (var i = 0; i < 5; i++) await Task.Yield();
            await AppUpdater.StartupAsync(shell);
            Assert.Empty(shell.OwnedWindows.OfType<ConditioningControlPanel.Avalonia.Views.Dialogs.UpdateFailedDialog>());
            ready = !tray;
            prior.SetResult();
            for (var i = 0; i < 5; i++) await Task.Yield();
            ((StartupLadder.TestClock)StartupLadder.Time).Advance(StartupLadder.ModalSettle);
            for (var i = 0; tray && i <= (int)(StartupLadder.ModalMaxWait / StartupLadder.ModalPoll); i++)
            { ((StartupLadder.TestClock)StartupLadder.Time).Advance(StartupLadder.ModalPoll); for (var j = 0; j < 5; j++) await Task.Yield(); }
            for (var i = 0; i < 100 && !shell.OwnedWindows.OfType<ConditioningControlPanel.Avalonia.Views.Dialogs.UpdateFailedDialog>().Any(); i++) await Task.Delay(20);
            Assert.Single(shell.OwnedWindows.OfType<ConditioningControlPanel.Avalonia.Views.Dialogs.UpdateFailedDialog>()).Close();
        }
        finally
        {
            shell?.Close();
            AppUpdater.Handler = null;
            CoreReleaseContent.AppVersionProvider = version;
            CoreSettings.Current.HasAcceptedAgeVerification = accepted;
            ReleaseFeed.ClearSkippedUpdateVersion(CorePaths.UserData);
            Environment.SetEnvironmentVariable("CCP_UPDATE_API_URL", null);
        }
    });

    [Fact]
    public async Task LauncherChipOffersOnceBeforeStartupAndFollowsLockdown()
    {
        var (installed, offered, latest, beta) = (AppUpdater.Installed, AppUpdater._offered, AppUpdater.Latest, AppUpdater.BetaInstall);
        var (offline, motion, accepted, version, lockdown) = (CoreSettings.Current.OfflineMode, CoreSettings.Current.MotionLevel,
            CoreSettings.Current.HasAcceptedAgeVerification, CoreReleaseContent.AppVersionProvider, LockdownService.Current);
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            StartupLadder.ResetForTests();
            AppUpdater.Installed = () => true;
            AppUpdater.BetaInstall = () => true;
            AppUpdater._offered = false;
            CoreSettings.Current.OfflineMode = false;
            AppUpdater.Latest = null;
            var feed = new FakeFeed();
            AppUpdater.Handler = feed;
            Environment.SetEnvironmentVariable("CCP_UPDATE_API_URL", "http://127.0.0.1:9/api");
            CoreReleaseContent.AppVersionProvider = () => "6.11.3";
            CoreSettings.Current.MotionLevel = ConditioningControlPanel.Models.MotionLevel.Off;
            CoreSettings.Current.HasAcceptedAgeVerification = false;
            ReleaseFeed.ClearSkippedUpdateVersion(CorePaths.UserData);
            var ld = LockdownService.Current = new LockdownService();
            var shell = new MainShellWindow();
            var launcher = new LauncherWindow();
            try
            {
                shell.Show();
                launcher.Show();
                var chip = launcher.FindControl<Button>("UpdateChip")!;
                Assert.False(chip.IsVisible);
                StartupLadder.ModalWindowReady = () => shell.IsVisible;
                StartupLadder.Hold();
                var startup = AppUpdater.StartupAsync(shell);
                await Task.Delay(750);
                Assert.Empty(feed.Requests);
                Assert.False(chip.IsVisible);
                CoreSettings.Current.HasAcceptedAgeVerification = true;
                await startup.WaitAsync(TimeSpan.FromSeconds(5));
                for (var i = 0; i < 100 && !chip.IsVisible; i++) await Task.Delay(50);
                Assert.True(chip.IsVisible);
                Assert.Equal(Loc.GetF("launcher_update_tooltip", "99.1.0"), ToolTip.GetTip(chip));
                ld.Activate(TimeSpan.FromMinutes(30));
                Assert.False(chip.IsVisible);
                ld.Deactivate();
                Assert.True(chip.IsVisible);
                chip.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                for (var i = 0; i < 100 && AppUpdater.OpenDialog is null; i++) await Task.Delay(50);
                Assert.NotNull(AppUpdater.OpenDialog);
                AppUpdater.OpenDialog!.FindControl<Button>("BtnLater")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                // Run past the queued update offer after the launcher has already shown it.
                var drained = false;
                StartupLadder.EnqueueModal("after-update", 81, () => { drained = true; return Task.CompletedTask; });
                StartupLadder.Release();
                for (var i = 0; i < 100 && !drained; i++)
                {
                    ((StartupLadder.TestClock)StartupLadder.Time).Advance(StartupLadder.ModalSettle);
                    await Task.Delay(20);
                }
                Assert.True(drained);
                Assert.Null(AppUpdater.OpenDialog);
            }
            finally
            {
                if (ld.IsActive) ld.Deactivate();
                launcher.Close(); shell.Close();
                AppUpdater.Handler = null;
                ReleaseFeed.ClearSkippedUpdateVersion(CorePaths.UserData);
                Environment.SetEnvironmentVariable("CCP_UPDATE_API_URL", null);
                StartupLadder.ResetForTests();
                (AppUpdater.Installed, AppUpdater._offered, AppUpdater.Latest, AppUpdater.BetaInstall) = (installed, offered, latest, beta);
                (CoreSettings.Current.OfflineMode, CoreSettings.Current.MotionLevel, CoreSettings.Current.HasAcceptedAgeVerification) = (offline, motion, accepted);
                CoreReleaseContent.AppVersionProvider = version;
                LockdownService.Current = lockdown;
            }
        });
    }

    // WPF App.xaml.cs:3780-3781 starts the update check during service init (then 500 ms), not after the panel's
    // first frame: here it starts as soon as the shell that owns its pill exists.
    [Fact]
    public void TheUpdateCheckStartsWithTheShellNotAfterItsFirstFrame()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Here())!, "..", ".."));
        var source = File.ReadAllText(Path.Combine(root, "CCP.Avalonia", "App.axaml.cs"));
        Assert.DoesNotContain("AfterFirstFrame.Schedule(shell, async () => await Platform.AppUpdater.StartupAsync(shell))", source);
        var built = source.IndexOf("var shell = (Views.Windows.MainShellWindow)desktop.MainWindow;", StringComparison.Ordinal);
        var check = source.IndexOf("_ = Platform.AppUpdater.StartupAsync(shell);", StringComparison.Ordinal);
        Assert.True(built > 0 && check > built && check - built < 400, "the check starts right after the shell is built");
    }

    private static string Here([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    // WPF UpdateFailedDialog.ShowFor (:46-77) via OfferManualUpdateDownload (App.xaml.cs:5683-5687): Topmost, centred
    // on a visible owner, else on the screen with no owner; the ladder's turn lasts until it closes (WPF ShowDialog).
    [Fact]
    public Task TheFailedUpdateReportIsPlacedAsWpfPlacesIt() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var owner = new Window();
        ConditioningControlPanel.Avalonia.Views.Dialogs.UpdateFailedDialog? opened = null;
        using var watch = Window.WindowOpenedEvent.AddClassHandler<Window>((w, _) =>
        {
            if (w is ConditioningControlPanel.Avalonia.Views.Dialogs.UpdateFailedDialog d) opened = d;
        });
        try
        {
            foreach (var visible in new[] { true, false })
            {
                owner.Show();
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();   // Loaded is raised on the next turn
                if (!visible) owner.Hide();
                opened = null;
                var report = ConditioningControlPanel.Avalonia.Views.Dialogs.UpdateFailedDialog.ShowForAsync(owner, "title", "message");
                var dialog = Assert.IsType<ConditioningControlPanel.Avalonia.Views.Dialogs.UpdateFailedDialog>(opened);
                Assert.True(dialog.Topmost);
                Assert.Equal(visible ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen, dialog.WindowStartupLocation);
                Assert.Equal(visible ? owner : null, dialog.Owner);
                Assert.False(report.IsCompleted);
                dialog.Close();
                await report.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
        finally { opened?.Close(); owner.Close(); }
    });

    // Row B254: under a Lockdown the update offer never opens, neither the queued startup offer nor the pill's manual
    // check, and nothing is marked offered or skipped, so it comes back once the Lockdown is over.
    [Fact]
    public async Task UnderALockdownNoUpdateOfferOpens()
    {
        var (installed, offered, latest, beta, check) = (AppUpdater.Installed, AppUpdater._offered, AppUpdater.Latest, AppUpdater.BetaInstall, AppUpdater.ManualCheck);
        var (offline, motion, accepted, version, lockdown) = (CoreSettings.Current.OfflineMode, CoreSettings.Current.MotionLevel,
            CoreSettings.Current.HasAcceptedAgeVerification, CoreReleaseContent.AppVersionProvider, LockdownService.Current);
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            StartupLadder.ResetForTests();
            AppUpdater.Installed = () => true;
            AppUpdater.BetaInstall = () => true;
            AppUpdater._offered = false;
            AppUpdater.Latest = null;
            AppUpdater.Handler = new FakeFeed();
            Environment.SetEnvironmentVariable("CCP_UPDATE_API_URL", "http://127.0.0.1:9/api");
            CoreSettings.Current.OfflineMode = false;
            CoreSettings.Current.MotionLevel = ConditioningControlPanel.Models.MotionLevel.Off;
            CoreSettings.Current.HasAcceptedAgeVerification = true;
            CoreReleaseContent.AppVersionProvider = () => "6.11.3";
            ReleaseFeed.ClearSkippedUpdateVersion(CorePaths.UserData);
            var s = CoreSettings.Current;
            var oldLock = (s.LockdownDoseKeeperEnabled, s.LockdownPossessionEnabled, s.LockdownForceStrictLock, s.LockdownDisablePanicKey, s.LockdownBlockSystemKeys);
            s.LockdownDoseKeeperEnabled = s.LockdownPossessionEnabled = false;
            s.LockdownForceStrictLock = s.LockdownDisablePanicKey = s.LockdownBlockSystemKeys = false;
            var ld = LockdownService.Current = new LockdownService();
            var shell = new MainShellWindow();
            try
            {
                StartupLadder.ModalWindowReady = () => shell.LadderReady;
                shell.Show();
                ld.Activate(TimeSpan.FromMinutes(30));
                var startup = AppUpdater.StartupAsync(shell);
                Assert.Same(startup, await Task.WhenAny(startup, Task.Delay(5000)));
                var latestInfo = AppUpdater.Latest;
                Assert.True(latestInfo?.IsNewer);
                for (var i = 0; i < 100 && AppUpdater.OpenDialog is null
                         && StartupLadder.World(StartupLadder.Time.GetUtcNow().UtcDateTime).LadderBusy; i++)
                {
                    global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    ((StartupLadder.TestClock)StartupLadder.Time).Advance(StartupLadder.ModalSettle);
                    await Task.Delay(20);
                }
                Assert.Null(AppUpdater.OpenDialog);                              // the startup offer opened nothing
                Assert.False(AppUpdater._offered);
                Assert.Null(ReleaseFeed.GetSkippedUpdateVersion(CorePaths.UserData));

                AppUpdater.ManualCheck = _ => Task.FromResult<ConditioningControlPanel.Models.UpdateInfo?>(latestInfo);
                var manual = AppUpdater.ManualCheckAsync(shell);                 // what the pill and Settings run
                Assert.Same(manual, await Task.WhenAny(manual, Task.Delay(5000)));
                Assert.Null(AppUpdater.OpenDialog);
                Assert.False(AppUpdater._offered);
                Assert.Null(ReleaseFeed.GetSkippedUpdateVersion(CorePaths.UserData));
            }
            finally
            {
                AppUpdater.OpenDialog?.Close();
                if (ld.IsActive) ld.Deactivate();
                shell.Close();
                StartupLadder.ResetForTests();
                AppUpdater.Handler = null;
                ReleaseFeed.ClearSkippedUpdateVersion(CorePaths.UserData);
                Environment.SetEnvironmentVariable("CCP_UPDATE_API_URL", null);
                (AppUpdater.Installed, AppUpdater._offered, AppUpdater.Latest, AppUpdater.BetaInstall, AppUpdater.ManualCheck) = (installed, offered, latest, beta, check);
                (CoreSettings.Current.OfflineMode, CoreSettings.Current.MotionLevel, CoreSettings.Current.HasAcceptedAgeVerification) = (offline, motion, accepted);
                (s.LockdownDoseKeeperEnabled, s.LockdownPossessionEnabled, s.LockdownForceStrictLock, s.LockdownDisablePanicKey, s.LockdownBlockSystemKeys) = oldLock;
                CoreReleaseContent.AppVersionProvider = version;
                LockdownService.Current = lockdown;
            }
        });
    }

    private sealed class RefusingFeed : HttpMessageHandler
    {
        public int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Requests);
            throw new HttpRequestException("refused by the test");
        }
    }

    // Row C74: the offer was open when a Lockdown started behind it, and Install was pressed afterwards. Nothing is
    // hidden and the download never starts (it hid every window until it refused at the installer). Row C88: the updater
    // is handed a real window through its seam, so "no hide" proves the Install left it alone.
    [Fact]
    public Task AnInstallAskedForUnderALockdownHidesNoWindow() => RunDownloadRig("ccp-c74-", new RefusingFeed(), async rig =>
    {
        var hides = 0;
        rig.Host.PropertyChanged += (_, e) => { if (e.Property == Visual.IsVisibleProperty && e.NewValue is false) hides++; };
        rig.Lockdown.Activate(TimeSpan.FromMinutes(30));
        var install = rig.Install = AppUpdater.InstallAsync(rig.Host);
        Assert.Same(install, await Task.WhenAny(install, Task.Delay(5000)));
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, hides);
        Assert.True(rig.Host.IsVisible);
        Assert.Equal(0, Volatile.Read(ref ((RefusingFeed)rig.Feed).Requests));
    });

    /// <summary>Row C88: what an Install test needs, put back afterwards. The updater sees one open window, the
    /// host, through its <see cref="AppUpdater.OpenWindows"/> seam (no reflection into Avalonia); a test may swap
    /// the seam again, and this rig's finally puts the app's own back. Off Windows Install only opens the page.</summary>
    private sealed class DownloadRig
    {
        public required LockdownService Lockdown { get; init; }
        public required Window Host { get; init; }
        public required HttpMessageHandler Feed { get; init; }
        public Task? Install { get; set; }
        public readonly List<Window> Opened = new();

        /// <summary>Bounded wait until the download asked the feed for the release.</summary>
        public async Task UntilRequested(HeldFeed feed)
        {
            for (var i = 0; i < 500 && Volatile.Read(ref feed.Requests) == 0; i++)
            {
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }
            Assert.Equal(1, Volatile.Read(ref feed.Requests));   // the download is running
        }
    }

    private static async Task RunDownloadRig(string prefix, HttpMessageHandler feed, Func<DownloadRig, Task> body)
    {
        if (!OperatingSystem.IsWindows()) return;
        var (latest, handler, lockdown, recovery, windows, oldDir) = (AppUpdater.Latest, AppUpdater.Handler, LockdownService.Current,
            LockdownService.RecoveryPathForTests, AppUpdater.OpenWindows, AppUpdater.DownloadDir);
        var tmp = Directory.CreateTempSubdirectory(prefix).FullName;
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var s = CoreSettings.Current;
            var oldLock = (s.LockdownDoseKeeperEnabled, s.LockdownPossessionEnabled, s.LockdownForceStrictLock, s.LockdownDisablePanicKey, s.LockdownBlockSystemKeys);
            s.LockdownDoseKeeperEnabled = s.LockdownPossessionEnabled = false;
            s.LockdownForceStrictLock = s.LockdownDisablePanicKey = s.LockdownBlockSystemKeys = false;
            LockdownService.RecoveryPathForTests = Path.Combine(tmp, "lockdown_recovery.json");
            var rig = new DownloadRig { Lockdown = LockdownService.Current = new LockdownService(), Host = new Window(), Feed = feed };
            using var watch = Window.WindowOpenedEvent.AddClassHandler<Window>((w, _) => rig.Opened.Add(w));
            try
            {
                AppUpdater.DownloadDir = Path.Combine(tmp, "update");   // never the real %TEMP% updater folder
                AppUpdater.OpenWindows = () => new[] { rig.Host };
                rig.Host.Show();
                Environment.SetEnvironmentVariable("CCP_UPDATE_API_URL", "http://127.0.0.1:9/api");
                AppUpdater.Handler = feed;
                AppUpdater.Latest = new ConditioningControlPanel.Models.UpdateInfo { Version = "99.1.0", IsNewer = true };
                await body(rig);
            }
            finally
            {
                if (feed is HeldFeed held) held.Release.TrySetResult();
                if (rig.Install != null) await Task.WhenAny(rig.Install, Task.Delay(5000));
                if (rig.Lockdown.IsActive) rig.Lockdown.Deactivate();
                foreach (var w in rig.Opened.ToList()) try { w.Close(); } catch { }
                try { rig.Host.Close(); } catch { }
                (AppUpdater.OpenWindows, AppUpdater.DownloadDir, AppUpdater.Latest, AppUpdater.Handler) = (windows, oldDir, latest, handler);
                Environment.SetEnvironmentVariable("CCP_UPDATE_API_URL", null);
                (s.LockdownDoseKeeperEnabled, s.LockdownPossessionEnabled, s.LockdownForceStrictLock, s.LockdownDisablePanicKey, s.LockdownBlockSystemKeys) = oldLock;
                LockdownService.Current = lockdown;
                LockdownService.RecoveryPathForTests = recovery;
                try { Directory.Delete(tmp, true); } catch { }
            }
        });
    }

    /// <summary>A feed that holds every request until the test lets go, then refuses it.</summary>
    private sealed class HeldFeed : HttpMessageHandler
    {
        public int Requests;
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Requests);
            await Release.Task;
            throw new HttpRequestException("refused by the test");
        }
    }

    // The installer comes from the newest GitHub release, so whoever can publish one there decides what runs. A file
    // the signer check refuses is deleted before the "Ready to Update" question is asked: the member is told the
    // version did not install, and is not offered the manual download, since the releases page holds the same file.
    [Fact]
    public Task AnInstallerTheSignerCheckRefusesNeverReachesTheInstall() => RunDownloadRig("ccp-trust-", new FakeFeed(), async rig =>
    {
        var old = AppUpdater.InstallerCheck;
        var seen = new List<(string Path, string Version)>();
        AppUpdater.InstallerCheck = (path, version) =>
        {
            lock (seen) seen.Add((path, version));
            return new InstallerTrust.Verdict(InstallerTrust.Outcome.WrongSigner,
                new InstallerTrust.Signer("Somebody Else", "Somebody Else", "US"), "refused by the test");
        };
        ReleaseFeed.ClearSkippedUpdateVersion(CorePaths.UserData);
        try
        {
            var install = rig.Install = AppUpdater.InstallAsync(rig.Host);
            for (var i = 0; i < 1000 && !(install.IsCompleted && rig.Opened.OfType<MessageDialog>().Any()); i++)
            {
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }
            Assert.True(install.IsCompleted);

            var (installer, offered) = Assert.Single(seen);
            Assert.EndsWith("ConditioningControlPanel-99.1.0-Setup.exe", installer);
            Assert.Equal("99.1.0", offered);                                       // checked against the version on offer
            Assert.False(File.Exists(installer));                                  // deleted: nothing later can run it
            Assert.Equal("99.1.0", ReleaseFeed.GetSkippedUpdateVersion(CorePaths.UserData));   // not fetched again today
            var box = Assert.Single(rig.Opened.OfType<MessageDialog>());           // one box, and it is not the question
            Assert.Equal(Loc.Get("title_update_failed"), box.Title);
            Assert.NotEqual(Loc.Get("title_ready_to_update"), box.Title);
            Assert.DoesNotContain(rig.Opened, w => w is UpdateFailedDialog);       // no manual download of the same file
            Assert.True(rig.Host.IsVisible);                                       // the windows the download hid are back
        }
        finally
        {
            AppUpdater.InstallerCheck = old;
            ReleaseFeed.ClearSkippedUpdateVersion(CorePaths.UserData);
        }
    });

    // The Windows reading on real files, through the check the updater runs. A real signature from a real
    // publisher that is not us (the .NET runtime's own coreclr.dll carries Microsoft's) is accepted by Windows
    // and refused by name; a file with no signature and a file that is not there are refused too.
    [Fact]
    public void TheWindowsReadingRefusesRealFilesThatAreNotOurs()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(InstallerTrust.Outcome.Unsupported, AppUpdater.InstallerCheck("Setup.exe", "7.5.0").Outcome);
            return;
        }
        var signed = Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "coreclr.dll");
        Assert.True(File.Exists(signed), signed);
        var verdict = AppUpdater.InstallerCheck(signed, "7.5.0");
        Assert.Equal(InstallerTrust.Outcome.WrongSigner, verdict.Outcome);
        Assert.Contains("Microsoft", verdict.Signer!.Value.Organization);

        var unsigned = Path.Combine(Path.GetTempPath(), $"ccp-trust-{Guid.NewGuid():N}.exe");
        File.WriteAllBytes(unsigned, new byte[4096]);
        try { Assert.Equal(InstallerTrust.Outcome.NotSigned, AppUpdater.InstallerCheck(unsigned, "7.5.0").Outcome); }
        finally { File.Delete(unsigned); }
        Assert.Equal(InstallerTrust.Outcome.NotSigned, AppUpdater.InstallerCheck(unsigned, "7.5.0").Outcome);   // gone now
    }

    [Theory]
    [InlineData(InstallerTrust.Outcome.WrongSigner, true)]
    [InlineData(InstallerTrust.Outcome.WrongProduct, true)]
    [InlineData(InstallerTrust.Outcome.Revoked, true)]
    [InlineData(InstallerTrust.Outcome.NotSigned, false)]      // also a cut download or a locked file: stays on offer
    [InlineData(InstallerTrust.Outcome.Unsupported, false)]
    public void OnlyARefusalAboutWhatTheFileIsHoldsTheVersionBack(InstallerTrust.Outcome outcome, bool held) =>
        Assert.Equal(held, AppUpdater.HoldsBackRefusedVersion(outcome));

    // The other half: an installer the check accepts goes on to the "Ready to Update" question, with the file
    // still in place. A gate that refused everything would fail here. The question is answered No, so nothing runs.
    [Fact]
    public Task AnInstallerTheSignerCheckAcceptsReachesTheReadyQuestion() => RunDownloadRig("ccp-trust-ok-", new FakeFeed(), async rig =>
    {
        var old = AppUpdater.InstallerCheck;
        string? installer = null;
        AppUpdater.InstallerCheck = (path, _) =>
        {
            installer = path;
            return new InstallerTrust.Verdict(InstallerTrust.Outcome.Trusted, InstallerTrust.TrustedSigners[0], "accepted by the test");
        };
        ReleaseFeed.ClearSkippedUpdateVersion(CorePaths.UserData);
        try
        {
            var install = rig.Install = AppUpdater.InstallAsync(rig.Host);
            MessageDialog? question = null;
            for (var i = 0; i < 1000 && question == null; i++)
            {
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
                question = rig.Opened.OfType<MessageDialog>().FirstOrDefault();
            }
            Assert.NotNull(question);
            Assert.Equal(Loc.Get("title_ready_to_update"), question!.Title);
            Assert.False(install.IsCompleted);                                     // waiting on the member's answer
            Assert.True(File.Exists(installer));                                   // kept for the install
            Assert.Null(ReleaseFeed.GetSkippedUpdateVersion(CorePaths.UserData));

            question.Close();                                                      // No
            Assert.Same(install, await Task.WhenAny(install, Task.Delay(5000)));
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Single(rig.Opened.OfType<MessageDialog>());                     // no failure box followed
            Assert.True(rig.Host.IsVisible);
        }
        finally
        {
            AppUpdater.InstallerCheck = old;
            ReleaseFeed.ClearSkippedUpdateVersion(CorePaths.UserData);
        }
    });

    // The gate itself, with the check the product uses: a download nobody signed is refused and deleted on every
    // OS (off Windows there is no check, so nothing is trusted), and a file the check accepts stays where it is.
    [Fact]
    public async Task TheInstallerGateDeletesWhatItRefusesAndKeepsWhatItAccepts()
    {
        var old = AppUpdater.InstallerCheck;
        var tmp = Directory.CreateTempSubdirectory("ccp-trust-gate-").FullName;
        try
        {
            var path = Path.Combine(tmp, "ConditioningControlPanel-99.1.0-Setup.exe");
            File.WriteAllBytes(path, new byte[4096]);
            var ex = await Assert.ThrowsAsync<InstallerNotTrustedException>(() => AppUpdater.RequireTrustedInstallerAsync(path, "99.1.0"));
            Assert.False(ex.Verdict.Trusted);
            Assert.False(File.Exists(path));

            File.WriteAllBytes(path, new byte[4096]);
            AppUpdater.InstallerCheck = (_, _) => new InstallerTrust.Verdict(InstallerTrust.Outcome.Trusted, InstallerTrust.TrustedSigners[0], "accepted by the test");
            await AppUpdater.RequireTrustedInstallerAsync(path, "99.1.0");
            Assert.True(File.Exists(path));
        }
        finally
        {
            AppUpdater.InstallerCheck = old;
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    // Row C82: a Lockdown that STARTS while the installer downloads found every window hidden until the download ended.
    // Now its start shows them back at once; the download itself is left to end as before.
    [Fact]
    public Task ALockdownStartingMidDownloadShowsTheHiddenWindowsBack() => RunDownloadRig("ccp-c82-", new HeldFeed(), async rig =>
    {
        var install = rig.Install = AppUpdater.InstallAsync(rig.Host);
        await rig.UntilRequested((HeldFeed)rig.Feed);
        Assert.False(rig.Host.IsVisible);                      // the download hides the panel, as WPF does

        rig.Lockdown.Activate(TimeSpan.FromMinutes(30));
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(rig.Host.IsVisible);
        Assert.False(install.IsCompleted);                     // the download goes on
    });

    // Row C88 (the flag check of row C82): a Lockdown that starts after the Install's own check but before the download
    // listens for one is already running when the download subscribes; the windows come back at once all the same.
    // The Lockdown starts here while the updater reads the open windows, the last step before it hides them.
    [Fact]
    public Task ALockdownAlreadyRunningWhenTheDownloadSubscribesShowsTheWindowsBack() => RunDownloadRig("ccp-c88a-", new HeldFeed(), async rig =>
    {
        AppUpdater.OpenWindows = () => { rig.Lockdown.Activate(TimeSpan.FromMinutes(30)); return new[] { rig.Host }; };
        var install = rig.Install = AppUpdater.InstallAsync(rig.Host);
        await rig.UntilRequested((HeldFeed)rig.Feed);
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(rig.Lockdown.IsActive);
        Assert.True(rig.Host.IsVisible);
        Assert.False(install.IsCompleted);                     // the download goes on
    });

    // Row C88 (the unsubscribe of row C82): once the download has ended, a Lockdown start shows no window the member
    // hid afterwards; the updater no longer listens.
    [Fact]
    public Task ALockdownAfterTheDownloadEndedShowsNoWindow() => RunDownloadRig("ccp-c88b-", new HeldFeed(), async rig =>
    {
        var install = rig.Install = AppUpdater.InstallAsync(rig.Host);
        await rig.UntilRequested((HeldFeed)rig.Feed);
        ((HeldFeed)rig.Feed).Release.TrySetResult();          // the download fails: the windows come back, the report opens
        Assert.Same(install, await Task.WhenAny(install, Task.Delay(5000)));
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(rig.Host.IsVisible);
        foreach (var w in rig.Opened.Where(w => w != rig.Host).ToList()) w.Close();
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        rig.Host.Hide();
        rig.Lockdown.Activate(TimeSpan.FromMinutes(30));
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.False(rig.Host.IsVisible);
    });

    // WPF App.xaml.cs:5627 + StartupPresenter.cs:402-409: a panel started in the tray is loaded, so the update offer
    // still comes up; with no window on screen it opens ownerless, on its own taskbar entry.
    [Fact]
    public async Task ATrayStartStillOffersTheUpdate()
    {
        var (installed, offered, latest, beta) = (AppUpdater.Installed, AppUpdater._offered, AppUpdater.Latest, AppUpdater.BetaInstall);
        var (offline, motion, accepted, version) = (CoreSettings.Current.OfflineMode, CoreSettings.Current.MotionLevel,
            CoreSettings.Current.HasAcceptedAgeVerification, CoreReleaseContent.AppVersionProvider);
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            StartupLadder.ResetForTests();
            AppUpdater.Installed = () => true;
            AppUpdater.BetaInstall = () => true;
            AppUpdater._offered = false;
            AppUpdater.Latest = null;
            AppUpdater.Handler = new FakeFeed();
            Environment.SetEnvironmentVariable("CCP_UPDATE_API_URL", "http://127.0.0.1:9/api");
            CoreSettings.Current.OfflineMode = false;
            CoreSettings.Current.MotionLevel = ConditioningControlPanel.Models.MotionLevel.Off;
            CoreSettings.Current.HasAcceptedAgeVerification = true;
            CoreReleaseContent.AppVersionProvider = () => "6.11.3";
            ReleaseFeed.ClearSkippedUpdateVersion(CorePaths.UserData);
            var shell = new MainShellWindow();
            try
            {
                StartupLadder.ModalWindowReady = () => shell.LadderReady;
                shell.Show();
                shell.Hide();   // StartMinimized
                var startup = AppUpdater.StartupAsync(shell);
                Assert.Same(startup, await Task.WhenAny(startup, Task.Delay(5000)));   // never waits for a visible panel
                for (var i = 0; i < 100 && AppUpdater.OpenDialog is null; i++)
                {
                    global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    ((StartupLadder.TestClock)StartupLadder.Time).Advance(StartupLadder.ModalSettle);
                    await Task.Delay(20);
                }
                var dialog = Assert.IsAssignableFrom<Window>(AppUpdater.OpenDialog);
                Assert.Null(dialog.Owner);
                Assert.True(dialog.ShowInTaskbar);
                dialog.FindControl<Button>("BtnLater")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                for (var i = 0; i < 100 && AppUpdater.OpenDialog is not null; i++) await Task.Delay(20);
            }
            finally
            {
                AppUpdater.OpenDialog?.Close();
                shell.Close();
                StartupLadder.ResetForTests();
                AppUpdater.Handler = null;
                ReleaseFeed.ClearSkippedUpdateVersion(CorePaths.UserData);
                Environment.SetEnvironmentVariable("CCP_UPDATE_API_URL", null);
                (AppUpdater.Installed, AppUpdater._offered, AppUpdater.Latest, AppUpdater.BetaInstall) = (installed, offered, latest, beta);
                (CoreSettings.Current.OfflineMode, CoreSettings.Current.MotionLevel, CoreSettings.Current.HasAcceptedAgeVerification) = (offline, motion, accepted);
                CoreReleaseContent.AppVersionProvider = version;
            }
        });
    }

    [Fact]
    public async Task UninstalledWindowsCheckStaysOffline()
    {
        var feed = new FakeFeed();
        var oldApi = Environment.GetEnvironmentVariable("CCP_UPDATE_API_URL");
        var (installed, offline) = (AppUpdater.Installed, CoreSettings.Current.OfflineMode);
        try
        {
            AppUpdater.Installed = () => false;
            AppUpdater.Handler = feed;
            CoreSettings.Current.OfflineMode = false;
            Environment.SetEnvironmentVariable("CCP_UPDATE_API_URL", "http://127.0.0.1:9/api");
            Assert.Null(await AppUpdater.CheckAsync(force: true));
            Assert.Empty(feed.Requests);
        }
        finally
        {
            AppUpdater.Handler = null; Environment.SetEnvironmentVariable("CCP_UPDATE_API_URL", oldApi);
            (AppUpdater.Installed, CoreSettings.Current.OfflineMode) = (installed, offline);
        }
    }

    [Fact]
    public void LauncherChipMotionUsesMatchingWpfCurves() => AvaloniaTestDispatcher.Run(() =>
    {
        var (motion, gentle, probe, stamp, lockdown, latest) = (CoreSettings.Current.MotionLevel, CoreSettings.Current.GentleVisuals,
            UiMotionPreference.OsProbe, UiMotionPreference.CacheStamp, LockdownService.Current, AppUpdater.Latest);
        CoreSettings.Current.MotionLevel = ConditioningControlPanel.Models.MotionLevel.Full;
        CoreSettings.Current.GentleVisuals = false;
        UiMotionPreference.OsProbe = () => true;
        UiMotionPreference.CacheStamp = long.MinValue;
        LockdownService.Current = null;
        AppUpdater.Latest = null;
        var launcher = new LauncherWindow();
        try
        {
            launcher.Show();
            var chip = launcher.FindControl<Button>("UpdateChip")!;
            var scale = Assert.IsType<ScaleTransform>(chip.RenderTransform);
            AppUpdater.Latest = new ConditioningControlPanel.Models.UpdateInfo { Version = "99.1.0", IsNewer = true };
            var x = scale.Transitions!.OfType<DoubleTransition>().Single(t => t.Property == ScaleTransform.ScaleXProperty);
            var y = scale.Transitions!.OfType<DoubleTransition>().Single(t => t.Property == ScaleTransform.ScaleYProperty);
            Assert.Equal(TimeSpan.FromMilliseconds(240), x.Duration);
            Assert.Equal(x.Duration, y.Duration);
            var pop = Assert.IsType<ConditioningControlPanel.Avalonia.Theme.BackEaseOutAmplitude>(x.Easing);
            Assert.Equal(0.4, pop.Amplitude);
            Assert.Same(pop, y.Easing);
            Assert.Equal(1 - (0.5 * 0.5 * 0.5 - 0.4 * 0.5 * Math.Sin(Math.PI * 0.5)), pop.Ease(0.5), 10);

            AppUpdater.Latest = null;
            x = scale.Transitions!.OfType<DoubleTransition>().Single(t => t.Property == ScaleTransform.ScaleXProperty);
            y = scale.Transitions!.OfType<DoubleTransition>().Single(t => t.Property == ScaleTransform.ScaleYProperty);
            Assert.Equal(TimeSpan.FromMilliseconds(160), x.Duration);
            Assert.Equal(x.Duration, y.Duration);
            Assert.IsType<QuadraticEaseIn>(x.Easing);
            Assert.Same(x.Easing, y.Easing);
            Assert.Equal(0.25, x.Easing.Ease(0.5), 10);
        }
        finally
        {
            launcher.Close();
            (CoreSettings.Current.MotionLevel, CoreSettings.Current.GentleVisuals) = (motion, gentle);
            (UiMotionPreference.OsProbe, UiMotionPreference.CacheStamp) = (probe, stamp);
            (LockdownService.Current, AppUpdater.Latest) = (lockdown, latest);
        }
    });

    /// <summary>
    /// WPF ddc9dd047 on this head: a loopback server sends the installer's headers and 1000 bytes, then
    /// goes quiet. Each attempt fails on the stall window, is retried as transient, and the third
    /// failure surfaces - bounded, instead of hanging forever. A moving download still completes.
    /// </summary>
    [Fact(Timeout = 60_000)]   // a regression hangs forever; make it a failure instead
    public async Task AStalledInstallerDownloadRetriesThenFailsInBoundedTime()
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var downloads = 0;
        using var stop = new CancellationTokenSource();
        var ok = new byte[200_000];
        new Random(5).NextBytes(ok);
        _ = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(stop.Token);
                _ = Task.Run(async () =>
                {
                    using var c = client;
                    var s = c.GetStream();
                    var head = new System.Text.StringBuilder();
                    var one = new byte[1];
                    while (!head.ToString().EndsWith("\r\n\r\n") && await s.ReadAsync(one) > 0) head.Append((char)one[0]);
                    var path = head.ToString().Split(' ')[1];
                    async Task Send(string type, byte[] body, long length = -1)
                    {
                        if (length < 0) length = body.Length;
                        await s.WriteAsync(System.Text.Encoding.ASCII.GetBytes(
                            $"HTTP/1.1 200 OK\r\nContent-Type: {type}\r\nContent-Length: {length}\r\nConnection: close\r\n\r\n"));
                        await s.WriteAsync(body);
                        await s.FlushAsync();
                    }
                    if (path.StartsWith("/api/releases/tags/v"))
                    {
                        var v = path["/api/releases/tags/v".Length..];
                        await Send("application/json", System.Text.Encoding.UTF8.GetBytes(
                            $"{{\"assets\":[{{\"browser_download_url\":\"http://127.0.0.1:{port}/dl/ConditioningControlPanel-{v}-Setup.exe\"}}]}}"));
                    }
                    else if (path.Contains("-99.1.0-"))
                    {
                        Interlocked.Increment(ref downloads);
                        await Send("application/octet-stream", new byte[1000], 1_000_000);   // promises 1 MB, sends 1000 bytes
                        try { await s.ReadAsync(one, stop.Token); } catch { }   // stay silent until the client hangs up
                    }
                    else await Send("application/octet-stream", ok);
                });
            }
        });

        var oldStall = AppUpdater.StallTimeout;
        var oldDelay = AppUpdater.RetryDelay;
        var oldDir = AppUpdater.DownloadDir;
        var tmp = Directory.CreateTempSubdirectory("ccp-stall-").FullName;
        try
        {
            AppUpdater.DownloadDir = Path.Combine(tmp, "update");   // never the real %TEMP% updater folder
            AppUpdater.StallTimeout = TimeSpan.FromMilliseconds(300);
            AppUpdater.RetryDelay = _ => TimeSpan.FromMilliseconds(50);
            var api = $"http://127.0.0.1:{port}/api";

            var clock = System.Diagnostics.Stopwatch.StartNew();
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => AppUpdater.DownloadInstallerAsync(api, "99.1.0", _ => { }));
            clock.Stop();
            Assert.IsType<TimeoutException>(ex.InnerException);
            Assert.Contains("after 3 attempts", ex.Message);
            Assert.Equal(3, Volatile.Read(ref downloads));
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), $"took {clock.Elapsed}");

            var path = await AppUpdater.DownloadInstallerAsync(api, "99.2.0", _ => { });
            Assert.Equal(ok, File.ReadAllBytes(path));
        }
        finally
        {
            AppUpdater.StallTimeout = oldStall;
            AppUpdater.RetryDelay = oldDelay;
            AppUpdater.DownloadDir = oldDir;
            try { Directory.Delete(tmp, true); } catch { }
            stop.Cancel();
            listener.Stop();
        }
    }
}
