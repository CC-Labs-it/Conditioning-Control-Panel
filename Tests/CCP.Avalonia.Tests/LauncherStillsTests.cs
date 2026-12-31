using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.GoonGame;
using ConditioningControlPanel.Services.Launcher;
using ConditioningControlPanel.Services.Lobby;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Evidence only: with CCP_TEST_EVIDENCE_DIR set, draws the launcher (doors, the Games and Tools pages, the
/// lobby drop open) at its default 1280 x 800 and at its narrowest 1000 x 680. Without the variable it does nothing.
/// Uses only seams the launcher has had since before the parity wave, so the same file draws an older tree too.</summary>
public sealed class LauncherStillsTests
{
    [Fact]
    public void Draws_the_launcher_at_the_default_and_the_narrow_size()
    {
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } dir) return;
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var service = new SettingsService();
            CoreSettings.ServiceProvider = () => service;
            CoreSettings.Current.Welcomed = true;
            CoreSettings.Current.HasAcceptedAgeVerification = true;
            CoreSettings.Current.MotionLevel = MotionLevel.Off;   // every pose at rest
            CoreSettings.Current.LauncherLastPlayedId = "breakout";
            CoreSettings.Current.LauncherSeenNewIds = new List<string>();
            CoreSettings.Current.SkillPoints = 1240;
            var (oldIn, oldLab) = (CoreAccount.IsLoggedInProvider, CoreEntitlement.HasLabProvider);
            CoreAccount.IsLoggedInProvider = () => true;
            CoreEntitlement.HasLabProvider = () => true;
            var shell = new MainShellWindow();
            try
            {
                shell.Show();
                Dispatcher.UIThread.RunJobs();
                var notes = new List<string>();
                foreach (var (w, h) in new[] { (1280, 800), (1000, 680) })
                {
                    Assert.True(LauncherWindow.BackToLauncher(shell));
                    shell.StepLauncherFade(1);
                    Dispatcher.UIThread.RunJobs();
                    var l = LauncherWindow.Instance!;
                    l.Width = w; l.Height = h;
                    l.SeatDoorPage(null);
                    Shoot(l, dir, $"doors-{w}x{h}.png");
                    l.SeatDoorPage(LauncherDoor.Tools);
                    Shoot(l, dir, $"tools-{w}x{h}.png");
                    // The Games page overflows: the first time, the window grows once to seat every row (WPF
                    // GrowToFitTiles, capped at the screen's work area). Shot as grown, then set back to the size
                    // under test, where it no longer grows (once per window) and the page scrolls.
                    l.SeatDoorPage(LauncherDoor.Games);
                    for (int i = 0; i < 3; i++) { Dispatcher.UIThread.RunJobs(); l.UpdateLayout(); }
                    var wa = l.Screens.ScreenFromWindow(l)?.WorkingArea;
                    notes.Add($"{w}x{h}: games page opened, window now {l.Bounds.Width:0}x{l.Bounds.Height:0}, screen work area {wa}");
                    if (Math.Abs(l.Bounds.Height - h) > 0.5)
                        Shoot(l, dir, $"games-grown-from-{w}x{h}-to-{l.Bounds.Width:0}x{l.Bounds.Height:0}.png");
                    l.Width = w; l.Height = h;
                    Shoot(l, dir, $"games-{w}x{h}.png");
                    l.SeatDoorPage(null);
                    // The lobby drop on a fresh launcher, its poll faked before it shows (as LauncherWindowTests do).
                    l.Hide();
                    Dispatcher.UIThread.RunJobs();
                    var lw = new LauncherWindow { Width = w, Height = h };
                    lw.CreateLobby = () => new LobbyPoll(new StillTimer(), () => true, () => Array.Empty<Friend>(),
                        () => Task.FromResult(new PbpLobbyReply(new[] { new PbpOpenSeat("p_table", "Mina", 300000, 0, 0) }, Array.Empty<PbpPlayingGame>(), true)),
                        () => Task.FromResult(OpenTablesReply.Empty),
                        () => Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)));
                    try
                    {
                        lw.Show();
                        Dispatcher.UIThread.RunJobs();
                        lw.FindControl<Button>("LobbyChip")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Dispatcher.UIThread.RunJobs();
                        Shoot(lw, dir, $"lobby-{w}x{h}.png");
                    }
                    finally { lw.Close(); }
                    l.Hide();
                    Dispatcher.UIThread.RunJobs();
                }
                File.WriteAllLines(Path.Combine(dir, "launcher-sizes.txt"), notes);
            }
            finally
            {
                LauncherWindow.Instance?.Close();
                LauncherWindow.Boot = BootDecision.PanelFirst;
                ConditioningControlPanel.Avalonia.Platform.StartupLadder.ResetForTests();
                (CoreAccount.IsLoggedInProvider, CoreEntitlement.HasLabProvider) = (oldIn, oldLab);
                shell.Close();
                CoreSettings.ServiceProvider = null;
            }
        });
    }

    private static void Shoot(TopLevel top, string dir, string name)
    {
        Directory.CreateDirectory(dir);
        for (int i = 0; i < 3; i++) { Dispatcher.UIThread.RunJobs(); top.UpdateLayout(); }
        HeadlessRendering.RenderLiveTree(top);
        using var frame = top.CaptureRenderedFrame();
        frame?.Save(Path.Combine(dir, name));
    }

    private sealed class StillTimer : IUiTimer
    {
        public TimeSpan Interval { get; set; }
        public event EventHandler? Tick { add { } remove { } }
        public void Start() { }
        public void Stop() { }
        public void OnUiThread(Action action) => action();
    }
}
