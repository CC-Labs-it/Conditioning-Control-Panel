using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// The head half of the updater over Core <see cref="ReleaseFeed"/>: WPF UpdateService (check,
    /// download, silent install through the Inno helper) plus the App.xaml.cs flows that drive it
    /// (startup check :4858, manual check :5252, install :5063). Windows installs in place exactly
    /// as WPF does; every other OS only notifies and opens the releases page - it never downloads
    /// or runs anything.
    /// </summary>
    internal static class AppUpdater
    {
        // WPF UpdateService.cs:151-152.
        internal const string GitHubApi = "https://api.github.com/repos/CC-Labs-it/Conditioning-Control-Panel";

        /// <summary>Test transport; null = the default one.</summary>
        internal static HttpMessageHandler? Handler;

        /// <summary>Opens a page in the browser, else copies it (WPF BrowserLauncher). Tests capture it.</summary>
        internal static Func<TopLevel?, string, Task> OpenUrl = async (top, url) =>
        {
            if (await ExternalOpener.OpenAsync(top, url)) return;
            try { if (top?.Clipboard is { } c) await c.SetTextAsync(url); } catch { }
        };

        private static UpdateInfo? _latest;
        internal static event Action? LatestChanged;
        internal static UpdateInfo? Latest
        {
            get => _latest;
            set { _latest = value; LatestChanged?.Invoke(); }
        }
        // The launcher chip's offer and the startup offer are one offer a run (#4511).
        internal static bool _offered;
        private static bool _busy;
        private static bool _offering;

        /// <summary>WPF App.IsUpdateDialogActive: raised only while a newer version is offered
        /// (App.xaml.cs:5507), not while a manual check still waits on the network.</summary>
        internal static bool IsUpdateDialogActive => _offering;
        private static string UserData => CorePaths.UserData;

        /// <summary>
        /// Where the releases API lives, or null for "no network": a CCP_USERDATA_DIR sandbox
        /// (tests, Keincheck) never calls GitHub unless CCP_UPDATE_API_URL names a loopback host -
        /// the same rule App.SkipStartupFetch applies to content packs. The Windows preview (PreviewProfile) never
        /// updates itself either: the release feed's Setup is the WPF installer, and the preview must not touch WPF.
        /// </summary>
        internal static string? ApiBase()
        {
            if (LoopbackUrl.IsHonoured(Environment.GetEnvironmentVariable("CCP_UPDATE_API_URL"), out var u))
                return u.GetLeftPart(UriPartial.Path).TrimEnd('/');
            return Sandboxed || PreviewProfile.IsActive ? null : GitHubApi;
        }

        private static bool Sandboxed => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CCP_USERDATA_DIR"));

        /// <summary>The startup dialog while it is open (tests close it).</summary>
        internal static UpdateNotificationDialog? OpenDialog { get; private set; }

        private static HttpClient Client(TimeSpan timeout)
        {
            var c = Handler is null ? new HttpClient() : new HttpClient(Handler, disposeHandler: false);
            c.DefaultRequestHeaders.Add("User-Agent", "ConditioningControlPanel");
            c.Timeout = timeout;
            return c;
        }

        private static MainShellWindow? Shell =>
            (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as MainShellWindow;

        // ---- check (WPF UpdateService.CheckForUpdatesAsync :303 / CheckGitHubReleasesAsync :1261) ----

        // Test seam: Windows CI runs from the build output, not an Inno install.
        internal static Func<bool> Installed = () => !OperatingSystem.IsWindows()
            || ReleaseFeed.InnoInstallDirOf(Environment.ProcessPath) is not null || RegistryInstallPath() is not null;

        internal static async Task<UpdateInfo?> CheckAsync(bool force)
        {
            if (CoreSettings.Current.OfflineMode)
            {
                Log.Information("Offline mode enabled, skipping update check");
                return null;
            }
            // Only installed users can self-update on Windows (UpdateService.cs:316); Linux notifies.
            if (!Installed())
            {
                Log.Information("App not installed via installer (running from source/dev), skipping update check");
                return null;
            }
            if (ApiBase() is not { } api)
            {
                Log.Information("Updater: sandboxed profile without a loopback CCP_UPDATE_API_URL - no update check");
                return null;
            }

            // Loop-prevention: a skipped/failed version stays quiet for 24h unless forced (#849).
            var skipped = ReleaseFeed.GetSkippedUpdateVersion(UserData);
            if (!string.IsNullOrEmpty(skipped) && (force
                || (DateTime.Now - ReleaseFeed.GetSkippedUpdateTime(UserData)).TotalHours >= ReleaseFeed.SkipMarkerLifetimeHours))
            {
                ReleaseFeed.ClearSkippedUpdateVersion(UserData);
                skipped = null;
            }

            var info = await FetchLatestAsync(api);
            if (info is null)
            {
                Latest = null;
                ReleaseFeed.ClearSkippedUpdateVersion(UserData);
                return null;
            }
            if (skipped == info.Version)
            {
                Log.Information("Suppressing update to {Version} - skipped/attempted within {Limit}h", info.Version, ReleaseFeed.SkipMarkerLifetimeHours);
                info.IsNewer = false;
            }
            Latest = info;
            if (info.IsNewer)
            {
                // WPF UpdateService.cs:221-223: every check that finds a newer, unskipped version (the companion's egg_update).
                Log.Information("Update available: {Version}", info.Version);
                try { UpdateAvailable?.Invoke(info); }
                catch (Exception ex) { Log.Debug("UpdateAvailable handler threw: {E}", ex.Message); }
            }
            return info;
        }

        /// <summary>WPF UpdateService.UpdateAvailable.</summary>
        internal static event Action<UpdateInfo>? UpdateAvailable;

        /// <summary>A beta install also takes pre-releases (the build's CcpReleaseChannel, CCP.Avalonia.csproj).</summary>
        internal static Func<bool> BetaInstall = () => string.Equals(typeof(AppUpdater).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "CcpReleaseChannel")?.Value, "beta", StringComparison.OrdinalIgnoreCase);

        /// <summary>The page "Download" opens off Windows: the offered release's own page (ccp-bugs #1627).</summary>
        internal static string? LinuxPage { get; private set; }

        private static Task<UpdateInfo?> FetchLatestAsync(string api) =>
            OperatingSystem.IsWindows() ? FetchWindowsAsync(api) : FetchLinuxAsync(api);

        /// <summary>
        /// ccp-bugs #1627: /releases/latest is the Windows installer, so off Windows the newest
        /// release that carries the linux-x64 tarball is offered instead, and nothing when none is
        /// newer than this build. Pre-releases count only on a beta install.
        /// </summary>
        private static async Task<UpdateInfo?> FetchLinuxAsync(string api)
        {
            LinuxPage = null;
            try
            {
                using var client = Client(TimeSpan.FromSeconds(15));
                var response = await client.GetStringAsync($"{api}/releases?per_page=50");
                var beta = BetaInstall();
                var pick = ReleaseFeed.PickLinuxRelease(response, includePrereleases: beta);
                if (!Version.TryParse(CoreReleaseContent.AppVersion, out var current)) current = new Version(1, 0, 0);
                Log.Information("Linux release check: newest Linux release={Latest} ({Tag}), current={Current}, beta={Beta}",
                    pick?.Version, pick?.Tag, current, beta);
                if (pick is null || pick.Version <= current) return null;
                LinuxPage = pick.PageUrl;
                return new UpdateInfo
                {
                    Version = pick.Version.ToString(), ReleaseDate = DateTime.Now, IsNewer = true, IsGitHubFallback = true,
                    ReleaseNotes = pick.Notes, FileSizeBytes = pick.Size,
                };
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "GitHub releases API check failed");
                return null;
            }
        }

        private static async Task<UpdateInfo?> FetchWindowsAsync(string api)
        {
            try
            {
                using var client = Client(TimeSpan.FromSeconds(15));
                var response = await client.GetStringAsync($"{api}/releases/latest");
                var tag = ReleaseFeed.ParseTagVersion(response);
                if (tag is null || !Version.TryParse(tag, out var latest)) return null;
                if (!Version.TryParse(CoreReleaseContent.AppVersion, out var current)) current = new Version(1, 0, 0);
                Log.Information("GitHub version comparison: latest={Latest}, current={Current}", latest, current);
                if (latest <= current) return null;

                var info = new UpdateInfo { Version = tag, ReleaseDate = DateTime.Now, IsNewer = true, IsGitHubFallback = true };
                try
                {
                    var (notes, size) = ReleaseFeed.ParseNotesAndSetupSize(response);
                    info.ReleaseNotes = notes;
                    info.FileSizeBytes = size ?? 0;
                }
                catch (Exception ex) { Log.Debug("Could not parse assets from GitHub response: {Error}", ex.Message); }
                return info;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "GitHub releases API check failed");
                return null;
            }
        }

        // ---- flows (WPF App.xaml.cs) --------------------------------------------------------------

        /// <summary>
        /// WPF CheckForUpdatesInBackgroundAsync (:4858): report a previous install that did not take
        /// (reads WPF's own update_attempt/update_result markers), light the pill, then offer the
        /// notification dialog once (App.xaml.cs:4903). WPF queues it last on its StartupLadder;
        /// the failed-update report and available update use the ladder at priorities 10 and 80.
        /// A skipped version never gets here (CheckAsync).
        /// </summary>
        internal static async Task StartupAsync(MainShellWindow shell)
        {
            var closed = false;
            shell.Closed += (_, _) => closed = true;
            try
            {
                await Task.Delay(500);
                var outcome = ReleaseFeed.ConsumePendingUpdateOutcome(UserData, CoreReleaseContent.AppVersion);
                if (outcome is { Succeeded: false })
                {
                    var title = Loc.Get("title_update_failed");
                    var message = Loc.GetF("msg_update_install_failed", outcome.Version, CoreReleaseContent.AppVersion);
                    // WPF StartupPresenter.cs:401 reads IsLoaded, true in the tray: a hidden panel still gets the report.
                    StartupLadder.EnqueueModal("failed-update-report", 10, () => UpdateFailedDialog.ShowForAsync(shell, title, message),
                        () => UpdateFailedDialog.ShowFor(shell, title, message));
                }
                _ = QueueBrowserResetNoticeAsync(shell, () => closed);
                _ = QueueHomeProfileNoticeAsync(shell, () => closed);

                while (!closed && !CoreSettings.Current.HasAcceptedAgeVerification)
                    await Task.Delay(500);
                if (closed) return;
                var info = await CheckAsync(force: false);
                if (closed || info?.IsNewer != true) return;
                shell.ShowUpdatePill(info.Version);
                if (!closed) StartupLadder.EnqueueModal("update-available", 80, async () =>
                {
                    if (CoreSettings.Current.HasAcceptedAgeVerification && !_busy && !_offered)
                        await OfferAsync(shell, info);
                });
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Background update check failed");
            }
        }

        internal const string BrowserResetAcknowledged = "browser-reset.ack.json";
        internal static MessageDialog? BrowserResetDialog { get; private set; }

        // Test seam: the old WPF browser profile only exists on Windows.
        internal static bool OnWindows = OperatingSystem.IsWindows();

        // WPF BrowserService.cs:125-132 keeps the old profile per user; checking it on each Windows launch covers
        // machine installs, an installer run by another account, and a profile this head already created.
        internal static bool NeedsBrowserResetNotice(string userData, bool windows) =>
            windows && Directory.Exists(Path.Combine(userData, "browser_data"))
            && !File.Exists(Path.Combine(userData, BrowserResetAcknowledged));

        // A silent upgrade skips the installer's notice page. It goes on the ladder between the failed-update
        // report (10) and the update offer (80); the ladder parks it for a game or the launcher hold.
        private static async Task QueueBrowserResetNoticeAsync(MainShellWindow shell, Func<bool> closed)
        {
            try
            {
                if (!NeedsBrowserResetNotice(UserData, OnWindows)) return;
                while (!closed() && !CoreSettings.Current.HasAcceptedAgeVerification)
                    await Task.Delay(500);
                if (!closed()) StartupLadder.EnqueueModal("browser-reset-notice", 20, async () =>
                {
                    if (CoreSettings.Current.HasAcceptedAgeVerification)
                        await ShowBrowserResetNoticeAsync(shell, UserData);
                });
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Browser reset notice could not be queued");
            }
        }

        internal const string HomeProfileNoticeState = "home-browser-profile-notice.txt";
        internal static MessageDialog? HomeProfileDialog { get; private set; }
        internal static bool HomeProfileNoticeOwed => _homeProfileUserData != null;
        private static string? _homeProfileUserData; // set while the notice is owed

        /// <summary>Owner decision 2026-12-07 (follow-up 130): Home moved from the shared browser_data_avalonia to
        /// <see cref="WebViewProfile.HomeFolderName"/> on Windows, so an upgrader is signed out of Home's sites once.
        /// Decided on the first launch with this code, before the shell builds any web view, and kept in a state file
        /// ("owed" until shown, then "shown"; a fresh install or an already moved Home is "shown" at once), so a profile
        /// a later launch creates never looks like an old one.</summary>
        internal static bool DecideHomeProfileNotice(string userData, bool windows)
        {
            _homeProfileUserData = null;
            if (!windows) return false;
            try
            {
                var state = Path.Combine(userData, HomeProfileNoticeState);
                var owed = File.Exists(state)
                    ? File.ReadAllText(state).Trim() == "owed"
                    : Directory.Exists(Path.Combine(userData, WebViewProfile.FolderName))
                      && !Directory.Exists(Path.Combine(userData, WebViewProfile.HomeFolderName));
                if (!File.Exists(state)) File.WriteAllText(state, owed ? "owed" : "shown");
                if (owed) _homeProfileUserData = userData;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Home browser profile notice could not be decided");
            }
            return HomeProfileNoticeOwed;
        }

        private static async Task QueueHomeProfileNoticeAsync(MainShellWindow shell, Func<bool> closed)
        {
            try
            {
                if (!HomeProfileNoticeOwed) return;
                while (!closed() && !CoreSettings.Current.HasAcceptedAgeVerification)
                    await Task.Delay(500);
                if (!closed()) StartupLadder.EnqueueModal("home-profile-notice", 25, async () =>
                {
                    if (CoreSettings.Current.HasAcceptedAgeVerification)
                        await ShowHomeProfileNoticeAsync(shell);
                });
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Home browser profile notice could not be queued");
            }
        }

        // Once per user: "shown" is written before the dialog opens, so closing the app with it up still counts.
        internal static async Task ShowHomeProfileNoticeAsync(Window owner)
        {
            // Stricter than WPF: never over a session, the engine, Lockdown or a panic's quiet; stays owed for a later launch.
            if (CoreSession.IsSessionRunning || CoreEngine.IsRunning || MainShellWindow.LockdownActive
                || ConditioningControlPanel.Services.Safety.PanicAftermath.TriggersSilenced()) return;
            if (_homeProfileUserData is not { } userData) return;
            _homeProfileUserData = null;
            try
            {
                File.WriteAllText(Path.Combine(userData, HomeProfileNoticeState), "shown");
                var dialog = HomeProfileDialog = new MessageDialog(Loc.Get("title_home_profile_signed_out"), Loc.Get("msg_home_profile_signed_out"), false);
                await dialog.ShowDialogSafe<bool?>(owner);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Home browser profile notice failed");
            }
            finally
            {
                HomeProfileDialog = null;
            }
        }

        // WPF's updater runs setup /SILENT (UpdateService.cs:914, ReleaseFeed.cs:432), skipping the installer page; owed until OK.
        internal static async Task ShowBrowserResetNoticeAsync(Window owner, string userData)
        {
            if (!NeedsBrowserResetNotice(userData, OnWindows))
                return;
            var notice = Loc.Get("installer_avalonia_upgrade_notice").Split(new[] { "\n\n" }, 2, StringSplitOptions.None);
            var dialog = BrowserResetDialog = new MessageDialog(notice[0], notice.Length > 1 ? notice[1] : notice[0], false);
            try
            {
                if (await dialog.ShowDialogSafe<bool?>(owner) == true)
                    File.WriteAllText(Path.Combine(userData, BrowserResetAcknowledged), "{}");
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Browser reset notice failed");
            }
            finally
            {
                BrowserResetDialog = null;
            }
        }

        /// <summary>The notification dialog: Install (Windows) / Download (elsewhere), or Later = quiet for 24h.</summary>
        internal static async Task OfferAsync(Window owner, UpdateInfo info)
        {
            if (_busy) return;
            // Row B254: the update is a door out of a Lockdown (its installer hides every window and exits past the
            // exit's Lockdown refusal), so under a Lockdown no offer opens; nothing is marked offered or skipped, and
            // the pill and the next start offer it again once the Lockdown is over.
            if (MainShellWindow.LockdownActive) { Log.Information("Update offer held: a Lockdown is running"); return; }
            _offered = true;
            _busy = _offering = true;
            try
            {
                var dialog = OpenDialog = new UpdateNotificationDialog(info)
                {
                    Topmost = true,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                };
                await dialog.ShowDialogSafe<bool?>(owner);
                OpenDialog = null;
                if (dialog.InstallRequested) await InstallAsync(owner);
                else ReleaseFeed.SetSkippedUpdateVersion(UserData, info.Version);
            }
            finally
            {
                OpenDialog = null;
                _busy = _offering = false;
                RemoteMediaOffer.FlushPending();
            }
        }

        /// <summary>WPF MainWindow.AccountShell.cs:482. A known update on Linux opens the page
        /// directly (the pill's tooltip says so); otherwise the manual check runs.</summary>
        internal static Task PillClickedAsync(Window owner) =>
            !OperatingSystem.IsWindows() && Latest?.IsNewer == true
                ? InstallAsync(owner)
                : ManualCheckAsync(owner);

        /// <summary>WPF CheckForUpdatesManuallyAsync (App.xaml.cs:5252-6070), with its server-banner
        /// fallback: when the banner says a newer version is out (the pill's Tag is "UrgentUpdate")
        /// but the check finds none or fails, the user is offered the releases page instead.</summary>
        internal static async Task ManualCheckAsync(Window owner)
        {
            if (_busy) return;
            _busy = true;
            try
            {
                var info = await ManualCheck(true);
                if (info?.IsNewer == true)
                {
                    // WPF App.xaml.cs:5957-5988 goes straight to the offer and leaves the pill alone.
                    _busy = false;
                    await OfferAsync(owner, info);
                }
                else if (ServerIndicatedUpdate())
                {
                    // WPF App.xaml.cs:5990-6022: some installs come up empty while the server knows better.
                    Log.Warning("Update check returned no update, but server banner indicated update available. Offering browser fallback.");
                    if (await AskFallback(owner, Loc.Get("dialog_update_available"), Loc.Get("msg_update_manual_fallback"), MessageIcon.Information))
                        await OpenReleasesFallback(owner);
                }
                else
                {
                    Shell?.ShowUpdateAvailableButton(false);
                    await MessageDialog.ShowAsync(owner, Loc.Get("title_no_updates"),
                        Loc.GetF("msg_already_on_latest", CoreReleaseContent.AppVersion), MessageIcon.Information);
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Manual update check failed");
                // WPF App.xaml.cs:6038-6062: even on an error, a server banner earns the browser fallback.
                if (ServerIndicatedUpdate())
                {
                    if (await AskFallback(owner, Loc.Get("title_update_check_failed"), Loc.GetF("msg_update_check_failed_fallback", ex.Message), MessageIcon.Warning))
                        await OpenReleasesFallback(owner);
                }
                else
                    await MessageDialog.ShowAsync(owner, Loc.Get("title_update_check_failed"), Loc.GetF("msg_update_check_failed", ex.Message), MessageIcon.Warning);
            }
            finally
            {
                _busy = false;
                RemoteMediaOffer.FlushPending();
            }
        }

        /// <summary>The manual check's network half (test seam).</summary>
        internal static Func<bool, Task<UpdateInfo?>> ManualCheck = CheckAsync;

        /// <summary>The Yes/No fallback question (test seam), WPF's MessageBoxButton.YesNo.</summary>
        internal static Func<Window, string, string, MessageIcon, Task<bool>> AskFallback = (owner, title, body, icon) =>
            MessageDialog.AskYesNoAsync(owner, title, body, icon);

        /// <summary>WPF: <c>mainWindow?.BtnUpdateAvailable?.Tag?.ToString() == "UrgentUpdate"</c>, set by the
        /// server update banner (MainShellWindow.ApplyServerUpdateBanner).</summary>
        internal static bool BannerSaysUpdate(MainShellWindow? shell) =>
            shell?.Named<Button>("BtnUpdateAvailable")?.Tag?.ToString() == "UrgentUpdate";

        /// <summary>Test seam over <see cref="BannerSaysUpdate"/> for the running shell.</summary>
        internal static Func<bool> ServerIndicatedUpdate = () => BannerSaysUpdate(Shell);

        /// <summary>The page the fallback opens: WPF's /releases/latest on Windows; off Windows the
        /// offered Linux release's page, never /releases/latest, which is the Windows-only build
        /// (ccp-bugs #1627, as <see cref="InstallAsync"/>).</summary>
        internal static string FallbackPage(bool windows) =>
            windows ? ReleaseLinks.ReleasesPageUrl : LinuxPage ?? ReleaseLinks.ReleasesListUrl;

        /// <summary>Hands the browser launcher the page as <c>uri.AbsoluteUri</c>, refusing quotes and
        /// control characters (the house rule for any URL given to the launcher).</summary>
        private static async Task OpenReleasesFallback(Window owner)
        {
            try
            {
                if (SafeAbsoluteUri(FallbackPage(OperatingSystem.IsWindows())) is { } url) await OpenUrl(owner, url);
            }
            catch (Exception ex) { Log.Error(ex, "Failed to open releases page"); }
        }

        internal static string? SafeAbsoluteUri(string? candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate) || candidate.Any(c => c == '"' || char.IsControl(c))) return null;
            if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri)) return null;
            if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return null;
            return uri.AbsoluteUri;
        }

        /// <summary>
        /// "Install" for <see cref="Latest"/>. Off Windows this is notify-only by design (the Linux
        /// packages update through their own channels): open the releases page, nothing else.
        /// </summary>
        internal static async Task InstallAsync(Window owner)
        {
            if (!OperatingSystem.IsWindows())
            {
                // The offered Linux release's page; never /releases/latest, the Windows build (ccp-bugs #1627).
                await OpenUrl(owner, LinuxPage ?? ReleaseLinks.ReleasesListUrl);
                return;
            }
            if (Latest is { } info) await DownloadAndRunAsync(owner, info);
        }

        // ---- Windows install (WPF App.DownloadAndRunInstallerAsync :5063, UpdateService :418-790) ----

        private static async Task DownloadAndRunAsync(Window owner, UpdateInfo info)
        {
            // Row C74: a Lockdown that started behind an open offer: the Install hides no window and downloads nothing.
            if (MainShellWindow.LockdownActive) { Log.Information("Update download held: a Lockdown is running"); return; }
            var progress = new UpdateProgressDialog { Topmost = true };
            // WPF :5071-5085 hides the main window and the avatar tube while it downloads; the
            // progress dialog stays up and owns the confirm (ShowDialog needs a visible owner).
            var hidden = OpenWindows().Where(w => w.IsVisible).ToList();
            void Restore() { foreach (var w in hidden) try { w.Show(); } catch { } }
            // Row C82: a Lockdown that starts during the download shows the hidden windows back at once; the install
            // itself stays held by row B254 below.
            var lockdown = LockdownService.Current;
            void LockdownStarted() => Dispatcher.UIThread.Post(Restore);
            try
            {
                var api = ApiBase() ?? throw new InvalidOperationException("No release feed in a sandboxed profile");
                progress.Show();
                foreach (var w in hidden) w.Hide();
                if (lockdown != null) lockdown.LockdownActivated += LockdownStarted;
                if (MainShellWindow.LockdownActive) Restore();
                var fill = progress.FindControl<Border>("ProgressFill");
                var installer = await DownloadInstallerAsync(api, info.Version, p => Dispatcher.UIThread.Post(() =>
                    progress.SetProgress(p / 100.0, (fill?.Parent as Control)?.Bounds.Width ?? 0)));
                // Nothing downloaded is run until Windows vouches for its signature and the signer is CC Labs.
                await RequireTrustedInstallerAsync(installer, info.Version);

                var go = await MessageDialog.AskYesNoAsync(progress, Loc.Get("title_ready_to_update"), Loc.Get("msg_ready_to_update"), MessageIcon.Question);
                progress.Close();
                if (!go) { Restore(); return; }
                // Row B254: a Lockdown started while the installer downloaded keeps the installer from running.
                if (MainShellWindow.LockdownActive) { Log.Information("Update install held: a Lockdown is running"); Restore(); return; }
                if (!RunInstallerSilentlyAndExit(installer, info.Version))
                {
                    Restore();
                    UpdateFailedDialog.ShowFor(owner, Loc.Get("title_update_not_installed"), Loc.Get("msg_update_permission_declined"));
                }
            }
            catch (InstallerNotTrustedException refused)
            {
                // Logged, and the file deleted, by RequireTrustedInstallerAsync.
                try { progress.Close(); } catch { }
                Restore();
                if (HoldsBackRefusedVersion(refused.Verdict.Outcome)) ReleaseFeed.SetSkippedUpdateVersion(UserData, info.Version);
                _ = TellInstallerRefusedAsync(owner, info.Version);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to download installer");
                try { progress.Close(); } catch { }
                Restore();
                UpdateFailedDialog.ShowFor(owner, Loc.Get("title_update_failed"), Loc.Get("msg_update_download_failed"), ex.Message);
            }
            finally { if (lockdown != null) lockdown.LockdownActivated -= LockdownStarted; }
        }

        /// <summary>The signer check, a test seam no product code assigns.</summary>
        internal static Func<string, string, InstallerTrust.Verdict> InstallerCheck = (path, version) =>
            InstallerTrust.Check(path, version, OperatingSystem.IsWindows() ? new WindowsAuthenticode() : null);

        /// <summary>
        /// Whether a refused version is left off offer for SkipMarkerLifetimeHours. Yes when the refusal is about
        /// what the file is (somebody else's, another product or version, a revoked certificate): the same download
        /// would only be fetched and refused again. No when Windows could not vouch for the file, which is also
        /// what a cut download or a file locked by a scanner looks like, so the next try may well pass.
        /// </summary>
        internal static bool HoldsBackRefusedVersion(InstallerTrust.Outcome outcome) =>
            outcome is InstallerTrust.Outcome.WrongSigner or InstallerTrust.Outcome.WrongProduct or InstallerTrust.Outcome.Revoked;

        /// <summary>
        /// The gate between the download and the install. The Setup comes from the newest GitHub release, so it is
        /// run only when Windows accepts its signature, the signer is CC Labs and the file is this product at
        /// <paramref name="version"/>, the version being offered (<see cref="InstallerTrust"/>). A refused file is
        /// deleted, so nothing later can run it, and <see cref="InstallerNotTrustedException"/> is thrown.
        /// </summary>
        internal static async Task RequireTrustedInstallerAsync(string installerPath, string version)
        {
            var check = InstallerCheck;
            var verdict = await Task.Run(() => check(installerPath, version));   // Windows hashes the whole file: off the UI thread
            if (verdict.Trusted)
            {
                Log.Information("Installer signature accepted: {Detail}", verdict.Detail);
                return;
            }
            Log.Error("Installer refused and deleted ({Outcome}): {Detail}", verdict.Outcome, verdict.Detail);
            try { File.Delete(installerPath); } catch (Exception ex) { Log.Warning(ex, "Could not delete the refused installer"); }
            throw new InstallerNotTrustedException(verdict);
        }

        /// <summary>A refused installer is reported with the plain "did not install" box, in words the app already
        /// has. Not <see cref="UpdateFailedDialog"/>: its whole point is the manual download, and the releases page
        /// holds the very file that was just refused.</summary>
        private static async Task TellInstallerRefusedAsync(Window owner, string version)
        {
            try
            {
                // Topmost, as the update failure dialog it stands in for is.
                var box = new MessageDialog(Loc.Get("title_update_failed"),
                    Loc.GetF("msg_update_install_failed", version, CoreReleaseContent.AppVersion),
                    showCancel: false, icon: MessageIcon.Warning) { Topmost = true };
                await box.ShowDialogSafe<bool?>(owner);
            }
            catch (Exception ex) { Log.Warning(ex, "Could not show the refused-installer notice"); }
        }

        /// <summary>Row C88, a test seam no product code assigns: the open windows the download hides, the app's own
        /// list of windows.</summary>
        internal static Func<System.Collections.Generic.IReadOnlyList<Window>> OpenWindows = () =>
            (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows ?? Array.Empty<Window>();

        /// <summary>Per-read stall window and retry backoff; tests shrink both.</summary>
        internal static TimeSpan StallTimeout = ReleaseFeed.DownloadStallTimeout;
        internal static Func<int, TimeSpan> RetryDelay = attempt => TimeSpan.FromSeconds(Math.Pow(2, attempt));
        /// <summary>Where the installer lands (wiped first); tests point it at their own temp folder.</summary>
        internal static string DownloadDir = Path.Combine(Path.GetTempPath(), "ConditioningControlPanel_Update");

        internal static async Task<string> DownloadInstallerAsync(string api, string version, Action<int> progress)
        {
            using var client = Client(TimeSpan.FromMinutes(10));
            string? url = null;
            foreach (var tag in new[] { $"v{version}", version })
            {
                try { url = ReleaseFeed.FindSetupAssetUrl(await client.GetStringAsync($"{api}/releases/tags/{tag}"), version, tag); }
                catch { /* tag not found, try next */ }
                if (url != null) break;
            }
            if (url is null) throw new InvalidOperationException($"Could not find Setup.exe installer in GitHub release {version}");
            if (Sandboxed && !LoopbackUrl.IsHonoured(url, out _))
                throw new InvalidOperationException($"Sandboxed profile: refusing non-loopback installer URL {url}");

            var dir = DownloadDir;
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, Path.GetFileName(new Uri(url).LocalPath));

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    if (attempt > 1) await Task.Delay(RetryDelay(attempt));
                    using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                    response.EnsureSuccessStatusCode();
                    var total = response.Content.Headers.ContentLength ?? -1;
                    await using var src = await response.Content.ReadAsStreamAsync();
                    await using var dst = File.Create(path);
                    var last = -1;
                    // A stalled read fails the attempt (TimeoutException = transient, so it retries).
                    await ReleaseFeed.CopyWithStallTimeoutAsync(src, dst, StallTimeout, done =>
                    {
                        if (total > 0 && (int)(done * 100 / total) is var p && p != last) progress(last = p);
                    }, default);
                    return path;
                }
                catch (Exception ex) when (ReleaseFeed.IsTransientNetworkError(ex))
                {
                    if (attempt >= 3)
                        throw new InvalidOperationException($"Failed to download installer after 3 attempts: {ex.Message}", ex);
                    Log.Warning(ex, "Download attempt {Attempt} failed with transient error", attempt);
                }
            }
        }

        /// <summary>
        /// WPF RunInstallerSilentlyAndExit (UpdateService.cs:603): the Core helper script waits for
        /// this pid, runs Setup /SILENT into the running install dir, records the exit code and
        /// relaunches ConditioningControlPanel.exe. False = the helper never started (UAC declined).
        /// No WebView2 cleanup: this head keeps no browser_data folder next to the exe.
        /// </summary>
        private static bool RunInstallerSilentlyAndExit(string installerPath, string version)
        {
            var registry = RegistryInstallPath();
            var installPath = ReleaseFeed.InnoInstallDirOf(Environment.ProcessPath)
                ?? (string.IsNullOrEmpty(registry) ? Path.GetDirectoryName(Environment.ProcessPath) : registry);
            var appExe = !string.IsNullOrEmpty(installPath)
                ? Path.Combine(installPath, "ConditioningControlPanel.exe")
                : Environment.ProcessPath ?? "";
            var logPath = Path.Combine(UserData, "logs", "update-helper.log");
            var elevate = ReleaseFeed.NeedsElevationToInstall(installPath);
            try { Directory.CreateDirectory(Path.GetDirectoryName(logPath)!); } catch { }

            var helper = Path.Combine(Path.GetDirectoryName(installerPath)!, "update-helper.cmd");
            File.WriteAllText(helper, ReleaseFeed.BuildUpdateHelperScript(installerPath, installPath, Environment.ProcessId,
                appExe, logPath, ReleaseFeed.AttemptResultFilePath(UserData), elevate), new UTF8Encoding(false));

            var start = new ProcessStartInfo(WindowsPrograms.Cmd, $"/d /c \"{helper}\"") { WindowStyle = ProcessWindowStyle.Hidden };
            if (elevate) { start.UseShellExecute = true; start.Verb = "runas"; }
            else { start.UseShellExecute = false; start.CreateNoWindow = true; }

            ReleaseFeed.SetPendingUpdateAttempt(UserData, version);
            try { Process.Start(start); }
            catch (Exception ex)
            {
                Log.Warning(ex, "Update helper did not launch (elevation declined?)");
                ReleaseFeed.ClearPendingUpdateAttempt(UserData);
                ReleaseFeed.SetSkippedUpdateVersion(UserData, version);
                return false;
            }
            Log.Information("Exiting for silent update (helper will install + relaunch)");
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                App.RequestDesktopShutdown(desktop);
            return true;
        }

        private static string? RegistryInstallPath()
        {
            if (!OperatingSystem.IsWindows()) return null;
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\CodeBambi\Conditioning Control Panel");
                return key?.GetValue("InstallPath") as string;
            }
            catch { return null; }
        }
    }
}
