// B2 section 4: Linux first race card and the owned shell launch (LinuxRaceHost).
using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Race;

namespace ConditioningControlPanel.Avalonia.Views.Games
{
    internal sealed partial class GameWindow
    {
        internal static Func<bool> UseLinuxRaceCard = OperatingSystem.IsLinux;
        internal static IRaceEngineFetch? RaceEngineFetch;
        internal static Func<string, bool> OpenRaceBrowser = ExternalOpener.Open;
        internal const string RaceBrowserUrl = "https://app.cclabs.app/race3d";
        private bool _raceCard;
        private CancellationTokenSource? _raceFetch;
        internal Button RaceDownload = null!, RaceCancel = null!, RaceSlower = null!, RaceBrowser = null!;
        internal TextBlock RaceStatus = null!;
        internal Task RaceFetchPending { get; private set; } = Task.CompletedTask;

        private void ShowRaceCard()
        {
            _raceCard = true;
            var title = new TextBlock { Text = Loc.Get("rt_engine_intro"), FontSize = 20, TextWrapping = TextWrapping.Wrap };
            RaceStatus = new TextBlock { TextWrapping = TextWrapping.Wrap };
            RaceDownload = new Button { Content = Loc.Get("rt_engine_download") };
            RaceCancel = new Button { Content = Loc.Get("rt_engine_cancel") };
            RaceSlower = new Button { Content = Loc.Get("rt_engine_slower") };
            RaceBrowser = new Button { Content = Loc.Get("rt_engine_browser") };
            RaceDownload.Click += (_, _) => RaceFetchPending = DownloadRaceEngine();
            RaceCancel.Click += (_, _) => { if (_raceFetch != null) { CancelRaceFetch(); RaceStatus.Text = ""; } else Close(); };
            RaceSlower.Click += (_, _) => PlayRaceSlower();
            RaceBrowser.Click += (_, _) =>
            {
                CancelRaceFetch();
                RaceDownload.IsEnabled = _raceFetch == null && RaceEngineFetch != null;
                bool opened;
                try { opened = OpenRaceBrowser(RaceBrowserUrl); } catch { opened = false; }
                if (opened) Close();
                else RaceStatus.Text = Loc.Get("rt_engine_browser_failed");
            };
            var buttons = new WrapPanel { Children = { RaceDownload, RaceCancel } };
            var card = new StackPanel { Spacing = 14, MaxWidth = 560, Children =
            {
                title, RaceStatus, buttons, RaceSlower, RaceBrowser,
                new TextBlock { Text = Loc.Get("rt_engine_browser_warning"), TextWrapping = TextWrapping.Wrap },
            } };
            Content = new Border { Padding = new Thickness(28), Child = card, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center };
            if (RaceEngineFetch == null)
            {
                // No engine fetch in this build (the owned Electron host is not in it yet): say so before
                // anyone presses Download, and leave the two labelled fallbacks.
                RaceDownload.IsEnabled = false;
                RaceStatus.Text = Loc.Get("rt_engine_unavailable");
                return;
            }
            try { if (RaceEngineFetch?.IsInstalled == true) RaceStatus.Text = Loc.Get("rt_engine_start_failed"); }
            catch { RaceStatus.Text = Loc.Get("rt_engine_unavailable"); }
        }

        private async Task DownloadRaceEngine()
        {
            if (_raceFetch != null || _closing) return;
            var fetch = RaceEngineFetch;
            if (fetch == null) { RaceStatus.Text = Loc.Get("rt_engine_unavailable"); return; }
            var cancel = new CancellationTokenSource();
            _raceFetch = cancel;
            RaceDownload.IsEnabled = false;
            RaceStatus.Text = Loc.GetF("rt_engine_progress", 0);
            var progress = new Progress<double>(value =>
            {
                if (_raceFetch == cancel && !cancel.IsCancellationRequested && !_closing)
                    RaceStatus.Text = double.IsNaN(value) ? Loc.Get("rt_engine_downloading") : Loc.GetF("rt_engine_progress", (int)Math.Clamp(value, 0, 100));
            });
            try
            {
                var result = await fetch.FetchAsync(progress, cancel.Token);
                if (_raceFetch != cancel || cancel.IsCancellationRequested || _closing) return;
                if (result == RaceEngineFetchResult.Installed)
                {
                    // The card is a shown window; the shell needs its own unshown session so closing the card
                    // does not dispose the newly launched process. The first queued invite rides the launch URL
                    // (as LaunchWindow does) and stays queued here until the shell is known to run.
                    var session = new GameWindow(Spec);
                    if (await session.StartRaceShellAsync(_raceRooms.TryPeek(out var first) ? first : null, cancel.Token) == true)
                    {
                        if (_raceFetch != cancel || cancel.IsCancellationRequested || _closing) { session.Close(); return; }
                        if (first != null) _raceRooms.Dequeue();
                        while (_raceRooms.TryDequeue(out var room)) session.HandoffRaceRoom(room);
                        Close();
                        return;
                    }
                }
                RaceStatus.Text = Loc.Get(result switch
                {
                    RaceEngineFetchResult.Installed => "rt_engine_start_failed",
                    RaceEngineFetchResult.Network => "rt_engine_network",
                    RaceEngineFetchResult.Checksum => "rt_engine_checksum",
                    RaceEngineFetchResult.Storage => "rt_engine_storage",
                    RaceEngineFetchResult.Unsupported => "rt_engine_unsupported",
                    _ => "rt_engine_unavailable",
                });
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            catch { if (_raceFetch == cancel && !_closing) RaceStatus.Text = Loc.Get("rt_engine_failed"); }
            finally
            {
                if (_raceFetch == cancel) { _raceFetch = null; if (!_closing) RaceDownload.IsEnabled = true; }
                cancel.Dispose();
            }
        }

        /// <summary>B2 (#3702) step 3: the race runs in the owned Electron shell (LinuxRaceHost). This window is never
        /// shown and keeps the whole Glassroad session; Post and the page frames travel by the shell's pipe.</summary>
        internal LinuxRaceHost? RaceShell { get; private set; }
        internal static Func<GameWindow, Uri, CancellationToken, Task<LinuxRaceHost?>> LaunchRaceShell = LinuxRaceHost.TryLaunchAsync;
        internal static Func<GameWindow, Uri, CancellationToken, Task<LinuxRaceHost?>> LaunchWebKitRaceHelper = LinuxRaceHost.TryLaunchWebKitRaceAsync;
        internal Task RaceLaunchPending { get; private set; } = Task.CompletedTask;
        private CancellationTokenSource? _raceLaunch;
        private bool IsRaceLaunching => _raceLaunch != null;
        private string? _shellRoom;
        /// <summary>True = the shell runs or is probing; null = no engine or shell installed; false = installed and did not start.</summary>
        private bool? StartRaceShell(string? room)
        {
            var server = Server();
            var url = new Uri(server.Url(Spec.Page, RaceQuery(Spec, room)));
            var cancel = new CancellationTokenSource();
            var token = cancel.Token;
            _raceLaunch = cancel;
            Task<LinuxRaceHost?> launch;
            try { launch = LaunchRaceShell(this, url, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested || _closing) { ClearRaceLaunch(cancel); return null; }
            catch (Exception ex) { ClearRaceLaunch(cancel); Serilog.Log.Warning(ex, "Glassroad: race shell did not start"); return false; }
            if (launch.IsCompleted)
            {
                ClearRaceLaunch(cancel);
                try { return launch.GetAwaiter().GetResult() is { } shell ? AttachRaceShell(shell, server, url, room) : null; }
                catch (OperationCanceledException) when (token.IsCancellationRequested || _closing) { return null; }
                catch (Exception ex) { Serilog.Log.Warning(ex, "Glassroad: race shell did not start"); return false; }
            }
            // Probing asynchronously: register in Open now so a second launch queues its room and panic/close cancels the probe.
            _shellRoom = room;
            RegisterOpen(this);
            RaceLaunchPending = FinishRaceShellAsync(launch, cancel, server, url, room);
            return true;
        }
        private async Task FinishRaceShellAsync(Task<LinuxRaceHost?> launch, CancellationTokenSource cancel, WebAssetServer server, Uri url, string? room)
        {
            var token = cancel.Token;
            try
            {
                var shell = await launch;
                ClearRaceLaunch(cancel);
                if (token.IsCancellationRequested || _closing) { shell?.Dispose(); if (!_closing) Close(); return; }
                if (shell != null) { AttachRaceShell(shell, server, url, room); return; }
                ShowRaceCard(room, failed: false); ShowLateRaceCard();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested || _closing) { ClearRaceLaunch(cancel); if (!_closing) Close(); }
            catch (Exception ex)
            {
                ClearRaceLaunch(cancel);
                Serilog.Log.Warning(ex, "Glassroad: race shell did not start");
                if (!token.IsCancellationRequested && !_closing) { ShowRaceCard(room, failed: true); ShowLateRaceCard(); }
            }
            finally { ClearRaceLaunch(cancel); }
        }
        // LaunchWindow returned before its owner attach; WPF GlassroadHostService.cs:118 keeps the race owned by the main window.
        private void ShowLateRaceCard()
        {
            CenterDefaultFrame(); Show();
            if (Windows.MainShellWindow.Current is { } main) AttachEligibleGameOwner(main);
        }
        private async Task<bool?> StartRaceShellAsync(string? room, CancellationToken ct)
        {
            var server = Server();
            var url = new Uri(server.Url(Spec.Page, RaceQuery(Spec, room)));
            LinuxRaceHost? shell;
            try { shell = await LaunchRaceShell(this, url, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested || _closing) { throw; }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Glassroad: race shell did not start"); return false; }
            if (shell == null) return null;
            if (ct.IsCancellationRequested || _closing) { shell.Dispose(); throw new OperationCanceledException(ct); }
            return AttachRaceShell(shell, server, url, room);
        }
        private bool AttachRaceShell(LinuxRaceHost shell, WebAssetServer server, Uri url, string? room)
        {
            (RaceShell, PageUrl, _shellRoom, _server) = (shell, url, room, server);
            Closed += (_, _) => { GameActivity.Unregister(this); shell.Dispose(); };
            // The shell owns the visible window, so this session never raises Opened.
            GameActivity.Register(this);
            RegisterOpen(this);   // what Opened does for a shown window
            OpenGlassroad();
            return true;
        }
        private void ClearRaceLaunch(CancellationTokenSource cancel) { if (_raceLaunch == cancel) { _raceLaunch = null; cancel.Dispose(); } }
        private void CancelRaceLaunch() { try { _raceLaunch?.Cancel(); } catch (AggregateException) { } catch (ObjectDisposedException) { } }
        /// <summary>The shell died before loading a page: close this session and show the card saying so.</summary>
        internal void RaceShellFailed()
        {
            var pending = _raceRooms.ToArray();   // Close clears the queue; invites not yet joined go to the card
            Close();
            var card = new GameWindow(Spec);
            card.ShowRaceCard(_shellRoom, failed: true);
            foreach (var room in pending) card.HandoffRaceRoom(room);
            card.Show();
        }
        private void ShowRaceCard(string? room, bool failed)
        {
            ShowRaceCard();
            if (failed) RaceStatus.Text = Loc.Get("rt_engine_start_failed");
            HandoffRaceRoom(room);   // joins once the in-app page is ready (Play race slower)
        }

        private void CancelRaceFetch()
        {
            var cancel = _raceFetch;
            try { cancel?.Cancel(); } catch (AggregateException) { }
        }

        private void PlayRaceSlower()
        {
            CancelRaceFetch();
            _raceCard = false;
            var server = Server();
            var firstRoom = _raceRooms.TryPeek(out var room) ? room : null;
            var url = new Uri(server.Url(Spec.Page, RaceQuery(Spec, firstRoom)));
            var cancel = new CancellationTokenSource();
            var token = cancel.Token;
            _raceLaunch = cancel;
            Task<LinuxRaceHost?> launch;
            try { launch = LaunchWebKitRaceHelper(this, url, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested || _closing) { ClearRaceLaunch(cancel); return; }
            catch (Exception ex) { ClearRaceLaunch(cancel); Serilog.Log.Warning(ex, "Glassroad: webkit race helper failed, using in-process view"); FallbackInProcess(server, firstRoom); return; }
            if (launch.IsCompleted)
            {
                ClearRaceLaunch(cancel);
                try
                {
                    if (launch.GetAwaiter().GetResult() is { } shell)
                    {
                        if (firstRoom != null) _raceRooms.Dequeue();
                        AttachRaceShell(shell, server, url, firstRoom);
                        if (IsVisible) Hide();
                        return;
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested || _closing) { return; }
                catch (Exception ex) { Serilog.Log.Warning(ex, "Glassroad: webkit race helper failed, using in-process view"); }
                FallbackInProcess(server, firstRoom);
                return;
            }
            _shellRoom = firstRoom;
            RaceLaunchPending = FinishWebKitRaceAsync(launch, cancel, server, url, firstRoom);
        }

        private async Task FinishWebKitRaceAsync(Task<LinuxRaceHost?> launch, CancellationTokenSource cancel, WebAssetServer server, Uri url, string? room)
        {
            var token = cancel.Token;
            try
            {
                var shell = await launch;
                ClearRaceLaunch(cancel);
                if (token.IsCancellationRequested || _closing) { shell?.Dispose(); return; }
                if (shell != null)
                {
                    if (room != null && _raceRooms.TryPeek(out var peek) && peek == room) _raceRooms.Dequeue();
                    AttachRaceShell(shell, server, url, room);
                    if (IsVisible) Hide();
                    return;
                }
                FallbackInProcess(server, room);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested || _closing) { ClearRaceLaunch(cancel); }
            catch (Exception ex)
            {
                ClearRaceLaunch(cancel);
                Serilog.Log.Warning(ex, "Glassroad: webkit race helper failed, using in-process view");
                if (!token.IsCancellationRequested && !_closing) FallbackInProcess(server, room);
            }
            finally { ClearRaceLaunch(cancel); }
        }

        private void FallbackInProcess(WebAssetServer server, string? room)
        {
            if (_closing) return;
            if (room != null && _raceRooms.TryPeek(out var peek) && peek == room) _raceRooms.Dequeue();
            Content = Web;
            OpenGlassroad();
            Load(server, room);
        }
    }
}
