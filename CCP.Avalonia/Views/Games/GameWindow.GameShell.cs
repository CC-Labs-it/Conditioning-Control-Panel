// Linux: the heavy 3D games run in the owned Electron shell (LinuxRaceHost, Assets/web/glassroad-shell), as Racing Thoughts
// does (GameWindow.FirstRace.cs), so WebKitGTK and its decode and compositor cost leave the panel's process. The window is
// never shown and keeps the game's whole session; Post and the page frames travel by the shell's pipe. No engine, the
// engine check failing, or CCP_GAME_SHELL=webkit: the game opens in-process on WebKitGTK as before.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.Race;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games
{
    internal sealed partial class GameWindow
    {
        internal const string DressingId = "dressing";

        /// <summary>The games the shell runs besides Racing Thoughts (main.js GAME_PAGES lists their pages).</summary>
        internal static readonly HashSet<string> GameShellGames = new(StringComparer.OrdinalIgnoreCase)
            { DtrhId, BackRoomId, DressingId, PbpId, PrizeCounterId, TcId };

        /// <summary>Optional message sink for non-launcher shell sessions (DressingRoomHost).</summary>
        internal Action<JObject>? ShellMessageHandler;

        /// <summary>Optional hook called when a shell session fails before loading a page.</summary>
        internal Action? ShellFailedHandler;

        /// <summary>Whether a launch of this game tries the shell first (a seam: tests opt in, a test host never spawns one).</summary>
        internal static Func<string, bool> UseGameShell = id => OperatingSystem.IsLinux() && GameShellGames.Contains(id)
            && Environment.GetEnvironmentVariable("CCP_GAME_SHELL") != "webkit" && !LinuxRaceHost.InTestHost;

        /// <summary>Games whose shell died before its page loaded: in-process for the rest of this run.</summary>
        private static readonly HashSet<string> ShellFailedGames = new(StringComparer.OrdinalIgnoreCase);

        private Action? _showInProcess;

        /// <summary>False = not a shell game here (the caller loads and shows in-process). True = this window is the session:
        /// the shell runs or is starting, or the game already fell back to the in-process view and <paramref name="showInProcess"/> ran.</summary>
        internal bool StartGameShell(string? room, Action showInProcess)
        {
            if (!UseGameShell(Spec.Id) || ShellFailedGames.Contains(Spec.Id))
            {
                if (OperatingSystem.IsLinux() && GameShellGames.Contains(Spec.Id))
                    Log.Information("[Game] {Id}: using WebKitGTK in process", Spec.Id);
                return false;
            }
            var server = Server();
            PrepareLoad(server, room);
            _showInProcess = showInProcess;
            var cancel = new CancellationTokenSource();
            _raceLaunch = cancel;
            Task<LinuxRaceHost?> launch;
            try { launch = LaunchRaceShell(this, PageUrl!, cancel.Token); }
            catch (Exception ex) { launch = Task.FromException<LinuxRaceHost?>(ex); }
            // Probing: registered now so a second launch waits for it and panic closes it.
            if (!launch.IsCompleted) RegisterOpen(this);
            RaceLaunchPending = FinishGameShellAsync(launch, cancel, server);
            return true;
        }

        private async Task FinishGameShellAsync(Task<LinuxRaceHost?> launch, CancellationTokenSource cancel, WebAssetServer server)
        {
            var token = cancel.Token;
            LinuxRaceHost? shell = null;
            try { shell = await launch; }
            catch (OperationCanceledException) when (token.IsCancellationRequested || _closing) { }
            catch (Exception ex) { Log.Warning(ex, "[Game] {Id}: Electron shell did not start; opening on WebKitGTK", Spec.Id); }
            finally { ClearRaceLaunch(cancel); }
            if (token.IsCancellationRequested || _closing) { shell?.Dispose(); if (!_closing) Close(); return; }
            if (shell != null) { AttachGameShell(shell, server); return; }
            Log.Information("[Game] {Id}: Electron unavailable, using WebKitGTK in process", Spec.Id);
            ShowInProcess();
        }

        private void AttachGameShell(LinuxRaceHost shell, WebAssetServer server)
        {
            (RaceShell, _server) = (shell, server);
            Closed += (_, _) => shell.Dispose();
            GameActivity.Register(this);
            // The shell owns the visible window, so run the Opened work a shown window gets (RegisterOpen, presence,
            // OpenPbp, OpenTc, StartDtrh); the WebKit memory guard is skipped there (no web process here).
            OnOpened(EventArgs.Empty);
            Log.Information("[Game] {Id}: running in the Electron game shell", Spec.Id);
        }

        private void ShowInProcess()
        {
            if (_closing || PageUrl == null) return;
            Web.Navigate(PageUrl);
            _showInProcess?.Invoke();
        }

        /// <summary>The shell's page loaded (shell-loaded): Racing Thoughts posts its init now; other pages say ready first.</summary>
        internal void OnGameShellLoaded() { if (IsGlassroad) PostGlassroadInit(); }

        /// <summary>The shell's window took focus: match Window.Activated work (panic resume hooks).</summary>
        internal void OnGameShellFocused()
        {
            FunnelPageMessage.OnAppActivated();
            ResumeBreakoutAfterPanic(DateTime.Now);
            if (Spec.Id == BackRoomId) ResumeBackRoomAfterPanic();
        }

        internal void OnGameShellUnresponsive()
        {
            if (IsGlassroad) MarkGlassroadUnresponsive();
            else Log.Information("[Game] {Id}: shell page unresponsive", Spec.Id);
        }

        /// <summary>The shell died before loading a page. Racing Thoughts shows its card; any other game opens again in-process.</summary>
        internal void GameShellFailed()
        {
            if (IsGlassroad) { RaceShellFailed(); return; }
            ShellFailedGames.Add(Spec.Id);
            Log.Warning("[Game] {Id}: Electron shell ended before its page loaded; WebKitGTK for the rest of this run", Spec.Id);
            if (ShellFailedHandler is { } onFailed)
            {
                Close();
                onFailed();
                return;
            }
            Close();
            // The counter's openers hear its close; every other game comes back on its door's own launch.
            if (Spec.Id != PrizeCounterId) { var id = Spec.Id; Dispatcher.UIThread.Post(() => Launch(id)); }
        }

        /// <summary>Attaches an externally launched shell (used by DressingRoomHost) to this unshown session window.</summary>
        internal void AttachExternalShell(LinuxRaceHost shell, Uri pageUrl)
        {
            (RaceShell, PageUrl) = (shell, pageUrl);
            Closed += (_, _) => shell.Dispose();
            GameActivity.Register(this);
            RegisterOpen(this);
        }

        /// <summary>Test helper: resets the per-run failed shell list.</summary>
        internal static void ResetShellFailedGamesForTests() => ShellFailedGames.Clear();

        /// <summary>The page's keyboard: the shell's window when the game runs there, else this window's view.</summary>
        internal void FocusGamePage()
        {
            if (RaceShell != null) RaceShell.Focus();
            else Web.FocusPage();
        }

        /// <summary>The game's window forward with its keyboard (nothing while the shell is still starting: no window yet).</summary>
        internal void ActivateGamePage()
        {
            if (RaceShell != null) RaceShell.Focus();
            else if (!IsRaceLaunching) { Activate(); Web.FocusPage(); }
        }

        /// <summary>The page again from its own url, in the shell or the in-process view.</summary>
        private void ReloadPage()
        {
            if (RaceShell != null) RaceShell.Reload();
            else if (PageUrl != null) Web.Navigate(PageUrl);
        }

        /// <summary>Host to page without the ready queue, past Post's closing gate (a suspend on the way out).</summary>
        private void DeliverNow(string json)
        {
            if (RaceShell != null) RaceShell.Send(json);
            else _ = Web.PostJsonAsync(json);
        }

        /// <summary>The page's fullscreen ask, in the shell's own window when the game runs there.</summary>
        private bool ShellFullscreen(bool on)
        {
            if (RaceShell == null) return false;
            RaceShell.Send(new { type = RaceShellProtocol.Fullscreen, on });
            return true;
        }
    }
}
