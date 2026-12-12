using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services.Race;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Generalized Linux Electron 3D game shell host tests covering all named heavy 3D games
/// (dtrh, backroom, dressing, piecebypiece, prizecounter, fuzz/tc), FrameClock pausing across sessions,
/// multi-session KillAll/DisposeAll, and clean WebKitGTK fallback when Electron is absent.</summary>
public sealed partial class GameWindowTests
{
    [Fact]
    public void GameShell_LaunchesNamedHeavy3dGamesPausesFrameClockAndCleansUpOnDisposeAll() => Run((_, _) =>
    {
        if (!OperatingSystem.IsLinux()) return;
        var oldUse = GameWindow.UseGameShell;
        var oldLaunch = GameWindow.LaunchRaceShell;
        var launched = new List<(string Id, Uri Url)>();
        var processes = new List<Process>();
        var hosts = new List<LinuxRaceHost>();
        try
        {
            TopLevelFrameSource.ResetSharedBeatsForTests();
            GameWindow.ResetShellFailedGamesForTests();
            GameWindow.UseGameShell = id => GameWindow.GameShellGames.Contains(id);
            GameWindow.LaunchRaceShell = (w, u, _) =>
            {
                launched.Add((w.Spec.Id, u));
                var proc = LinuxRaceHostTests.StartCat();
                processes.Add(proc);
                var host = new LinuxRaceHost(w, proc, launchBackend: "x11", serverOrigin: u.GetLeftPart(UriPartial.Authority));
                hosts.Add(host);
                return Task.FromResult<LinuxRaceHost?>(host);
            };

            // Launch Piece by Piece in the generalized Electron shell (no tier gate)
            var pbp = GameWindow.Launch(GameWindow.PbpId);
            Assert.NotNull(pbp);
            Assert.True(pbp!.RaceLaunchPending.Wait(5000));
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(pbp.RaceShell);
            Assert.False(pbp.IsVisible);
            Assert.True(TopLevelFrameSource.ExternalGamePaused);
            Assert.Equal(1, TopLevelFrameSource.ExternalGameSessions);
            Assert.Contains(launched, x => x.Id == GameWindow.PbpId && x.Url.AbsolutePath == "/piecebypiece/index.html");

            // Launch Prize Counter as a second concurrent shell session
            var counter = new GameWindow(GameWindow.Games[GameWindow.PrizeCounterId]);
            var showedInProcess = false;
            Assert.True(counter.StartGameShell(null, () => showedInProcess = true));
            Assert.True(counter.RaceLaunchPending.Wait(5000));
            Dispatcher.UIThread.RunJobs();
            Assert.False(showedInProcess);
            Assert.NotNull(counter.RaceShell);
            Assert.True(TopLevelFrameSource.ExternalGamePaused);
            Assert.Equal(2, TopLevelFrameSource.ExternalGameSessions);
            Assert.Equal(2, LinuxRaceHost.All.Length);

            // Closing one session keeps FrameClock paused while the other game shell stays alive
            pbp.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.True(TopLevelFrameSource.ExternalGamePaused);
            Assert.Equal(1, TopLevelFrameSource.ExternalGameSessions);

            // DisposeAll tears down remaining shells and resumes FrameClock
            LinuxRaceHost.DisposeAll();
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(LinuxRaceHost.All);
            Assert.Null(LinuxRaceHost.Current);
            Assert.False(TopLevelFrameSource.ExternalGamePaused);
            Assert.Equal(0, TopLevelFrameSource.ExternalGameSessions);
        }
        finally
        {
            LinuxRaceHost.DisposeAll();
            foreach (var p in processes) { try { if (!p.HasExited) p.Kill(); p.Dispose(); } catch { } }
            GameWindow.UseGameShell = oldUse;
            GameWindow.LaunchRaceShell = oldLaunch;
            GameWindow.ResetShellFailedGamesForTests();
            TopLevelFrameSource.ResetSharedBeatsForTests();
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public void GameShell_CoversAllSixNonRaceHeavy3dGameIdsAndFallsBackToWebKitWhenElectronAbsent() => Run((_, _) =>
    {
        foreach (var id in new[] { GameWindow.DtrhId, GameWindow.BackRoomId, GameWindow.DressingId, GameWindow.PbpId, GameWindow.PrizeCounterId, GameWindow.TcId })
            Assert.Contains(id, GameWindow.GameShellGames);

        if (!OperatingSystem.IsLinux()) return;
        var oldUse = GameWindow.UseGameShell;
        var oldLaunch = GameWindow.LaunchRaceShell;
        try
        {
            GameWindow.ResetShellFailedGamesForTests();
            GameWindow.UseGameShell = id => GameWindow.GameShellGames.Contains(id);
            GameWindow.LaunchRaceShell = (_, _, _) => Task.FromResult<LinuxRaceHost?>(null);

            var w = new GameWindow(GameWindow.Games[GameWindow.DtrhId]);
            bool fellBack = false;
            Assert.True(w.StartGameShell(null, () => fellBack = true));
            Assert.True(w.RaceLaunchPending.Wait(5000));
            Dispatcher.UIThread.RunJobs();
            Assert.True(fellBack);
            Assert.Null(w.RaceShell);
            Assert.False(TopLevelFrameSource.ExternalGamePaused);
            w.Close();
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            GameWindow.UseGameShell = oldUse;
            GameWindow.LaunchRaceShell = oldLaunch;
            GameWindow.ResetShellFailedGamesForTests();
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public void DressingRoomHost_LaunchesInElectronShellOnLinuxAndRoutesInitLookAndClose() => Run((_, _) =>
    {
        if (!OperatingSystem.IsLinux()) return;
        var oldUse = DressingRoomHost.UseLinuxShell;
        var oldLaunch = GameWindow.LaunchRaceShell;
        var oldPageUrl = DressingRoomHost.PageUrl;
        var oldSavedLook = DressingRoomHost.SavedLook;
        var oldSaveLook = DressingRoomHost.SaveLook;
        var oldClamp = DressingRoomHost.Clamp;
        var oldGentle = DressingRoomHost.Gentle;
        using var proc = LinuxRaceHostTests.StartCat();
        LinuxRaceHost? host = null;
        string? savedJson = null;
        string? closedReason = null;
        void OnClosed(string r) => closedReason = r;
        try
        {
            TopLevelFrameSource.ResetSharedBeatsForTests();
            DressingRoomHost.ResetShellFailedForTests();
            DressingRoomHost.Closed += OnClosed;
            DressingRoomHost.UseLinuxShell = () => true;
            DressingRoomHost.PageUrl = () => new Uri("http://127.0.0.1:4567/dressing/room/index.html?ccp_t=0123456789ABCDEF0123456789ABCDEF");
            DressingRoomHost.SavedLook = () => null;
            DressingRoomHost.SaveLook = json => savedJson = json;
            DressingRoomHost.Clamp = look => look;
            DressingRoomHost.Gentle = () => true;
            GameWindow.LaunchRaceShell = (w, u, _) =>
            {
                host = new LinuxRaceHost(w, proc, launchBackend: "x11", serverOrigin: u.GetLeftPart(UriPartial.Authority));
                return Task.FromResult<LinuxRaceHost?>(host);
            };

            Assert.True(DressingRoomHost.Open());
            Assert.True(DressingRoomHost.IsOpen);
            Assert.NotNull(DressingRoomHost.OpenShellWindow);
            Assert.True(TopLevelFrameSource.ExternalGamePaused);

            // Page sends ready -> host responds with init { gentle: true, look: null }
            host!.Receive(new JObject { ["type"] = "ready", ["protocol"] = 1 });
            var initLine = proc.StandardOutput.ReadLineAsync();
            Assert.True(initLine.Wait(5000));
            var init = JObject.Parse(initLine.Result!);
            Assert.Equal("init", (string?)init["type"]);
            Assert.True((bool)init["gentle"]!);

            // Page sends close -> room closes and resumes FrameClock
            host.Receive(new JObject { ["type"] = "close" });
            Dispatcher.UIThread.RunJobs();
            Assert.False(DressingRoomHost.IsOpen);
            Assert.Equal(DressingRoomHost.CloseBack, closedReason);
            Assert.False(TopLevelFrameSource.ExternalGamePaused);
            Assert.Null(savedJson);
        }
        finally
        {
            DressingRoomHost.Closed -= OnClosed;
            DressingRoomHost.CloseFor(DressingRoomHost.CloseBack);
            host?.Dispose();
            LinuxRaceHost.DisposeAll();
            DressingRoomHost.UseLinuxShell = oldUse;
            GameWindow.LaunchRaceShell = oldLaunch;
            DressingRoomHost.PageUrl = oldPageUrl;
            DressingRoomHost.SavedLook = oldSavedLook;
            DressingRoomHost.SaveLook = oldSaveLook;
            DressingRoomHost.Clamp = oldClamp;
            DressingRoomHost.Gentle = oldGentle;
            DressingRoomHost.ResetShellFailedForTests();
            TopLevelFrameSource.ResetSharedBeatsForTests();
            Dispatcher.UIThread.RunJobs();
        }
    });
}
