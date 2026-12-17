using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Commands;
using ConditioningControlPanel.Services.Safety;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Fix wave 2 #3: the post-panic quiet (Core PanicAftermath, WPF ccp-bugs #1464) on this head. Every
/// panic route arms it, the AI command gate reads it (seeded at start-up, WPF App.AiEffects.cs:19-20), and
/// only the user's own Start or Resume ends it early.</summary>
public sealed class PanicAftermathHeadTests
{
    private static void WithShell(Action<MainShellWindow, List<string>> body) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var s = CoreSettings.Current;
        var old = (s.PanicKeyEnabled, s.PanicKey);
        var oldAll = PanicSurfaces.All;
        var stops = new List<string>();
        PanicSurfaces.All = new[] { new PanicSurfaces.Surface("probe", _ => stops.Add("stop")) };
        var shell = new MainShellWindow();
        shell.Show();
        PanicAftermath.EndQuiet();
        try { body(shell, stops); }
        finally
        {
            PanicAftermath.EndQuiet();
            PanicSurfaces.All = oldAll;
            if (LockCardWindow.IsAnyOpen()) LockCardWindow.ForceCloseAll();
            shell.Close();
            (s.PanicKeyEnabled, s.PanicKey) = old;
        }
    });

    [Fact]
    public void APressSpentOnALockCard_StillArmsTheQuiet() => WithShell((shell, stops) =>
    {
        var s = CoreSettings.Current;
        (s.PanicKeyEnabled, s.PanicKey) = (true, "F8");
        LockCardWindow.ShowOnAllMonitors("good girl", 1, strictMode: true);
        Assert.True(LockCardWindow.IsAnyOpen());
        var before = PanicAftermath.PanicCount;

        shell.HandlePanicKeyPress(new DateTime(2026, 1, 1));

        Assert.Empty(stops);                                // the lock-card rung returns before the stop pass
        Assert.True(PanicAftermath.TriggersSilenced());     // WPF arms it right after the rung is decided
        Assert.True(PanicAftermath.PanicCount > before);
    });

    /// <summary>Row C35: the panic fallback muted the videos and the radio while the window was busy; the press's
    /// own handler then decides. A lock card takes the press and stops nothing: the levels are put back.</summary>
    [Fact]
    public void APressThatStopsNothing_PutsBackTheFallbacksMutes() => WithShell((shell, stops) =>
    {
        var s = CoreSettings.Current;
        (s.PanicKeyEnabled, s.PanicKey) = (true, "F8");
        LockCardWindow.ShowOnAllMonitors("good girl", 1, strictMode: true);
        var restored = 0;
        var oldRestore = ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.RestoreSound;
        ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.ResetPressStateForTest();
        ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.RestoreSound = _ => restored++;
        try
        {
            ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.QueuePressForTest();
            ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.MuteForTest(() => { });   // the fallback, window busy
            ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.RunAsQueuedPressForTest(
                () => shell.HandlePanicKeyPress(new DateTime(2026, 1, 1)));
            Assert.Empty(stops);
            Assert.Equal(1, restored);
        }
        finally
        {
            ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.RestoreSound = oldRestore;
            ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.ResetPressStateForTest();
        }
    });

    /// <summary>Row C48: a rung of the full-stop path that throws before the stop pass (here the achievement count,
    /// with no lock card open) counts as a stop for the fallback's mutes: they stay, as they did before row C35.
    /// Row C58: the count's throw no longer ends the press, so the stop pass runs (C48 asserted nothing stopped).</summary>
    [Fact]
    public void APressWhoseRungThrows_KeepsTheFallbacksMutes() => WithShell((shell, stops) =>
    {
        var s = CoreSettings.Current;
        (s.PanicKeyEnabled, s.PanicKey) = (true, "F8");
        Assert.False(LockCardWindow.IsAnyOpen());
        var restored = 0;
        var oldRestore = ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.RestoreSound;
        var oldAchievements = global::ConditioningControlPanel.Avalonia.App.Achievements;
        var running = typeof(CoreEngine).GetField("_running", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        // An achievement engine whose count throws: its progress is gone. The store's file is never created.
        var broken = new ConditioningControlPanel.Services.AchievementEngine(
            new ConditioningControlPanel.Services.AchievementStore(Path.Combine(Path.GetTempPath(), "ccp-c48-" + Guid.NewGuid().ToString("N"), "achievements.json")));
        typeof(ConditioningControlPanel.Services.AchievementEngine).GetProperty("Progress")!.SetValue(broken, null);
        ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.ResetPressStateForTest();
        ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.RestoreSound = _ => restored++;
        try
        {
            global::ConditioningControlPanel.Avalonia.App.Achievements = broken;
            running.SetValue(null, true);   // the count only runs for a running engine
            ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.QueuePressForTest();
            ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.MuteForTest(() => { });   // the fallback, window busy
            ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.RunAsQueuedPressForTest(
                () => shell.HandlePanicKeyPress(new DateTime(2026, 1, 1)));
            Assert.Single(stops);      // row C58: the count's throw is caught, the stop pass runs
            Assert.Equal(0, restored); // and the mutes stay
        }
        finally
        {
            running.SetValue(null, false);
            global::ConditioningControlPanel.Avalonia.App.Achievements = oldAchievements;
            ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.RestoreSound = oldRestore;
            ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.ResetPressStateForTest();
        }
    });

    /// <summary>Row B216: a game hand-off that throws is "not handed off": the stop of everything runs, and the press
    /// does not count toward the two-press exit. Ladder mode, so the hand-off rungs are asked.</summary>
    [Fact]
    public void AHandOffThatThrows_StopsEverythingAndIsNoExitRung() => WithShell((shell, stops) =>
    {
        var s = CoreSettings.Current;
        (s.PanicKeyEnabled, s.PanicKey) = (true, "F8");
        var oldOverride = s.PanicOverridesAll;
        var oldProbe = MainShellWindow.ForYouHandOff;
        var asked = 0;
        try
        {
            s.PanicOverridesAll = false;
            MainShellWindow.ForYouHandOff = () => { asked++; throw new InvalidOperationException("stand-in hand-off"); };
            shell.HandlePanicKeyPress(new DateTime(2026, 1, 1));
            Assert.Equal(1, asked);
            Assert.Single(stops);                             // the stop of everything ran
            Assert.Equal(0, shell.PanicPressCountForTest);    // and the press is no exit rung
        }
        finally
        {
            MainShellWindow.ForYouHandOff = oldProbe;
            s.PanicOverridesAll = oldOverride;
        }
    });

    /// <summary>Row C63: the Back Room's hand-off throws and a LATER probe (For You) answers yes: the press is not
    /// handed off, the stop of everything runs once, and the press is still no exit rung.</summary>
    [Fact]
    public void AProbeThatThrows_KeepsALaterProbeFromTakingThePress() => WithShell((shell, stops) =>
    {
        var s = CoreSettings.Current;
        (s.PanicKeyEnabled, s.PanicKey) = (true, "F8");
        var oldOverride = s.PanicOverridesAll;
        var (oldBackRoom, oldForYou) = (MainShellWindow.BackRoomHandOff, MainShellWindow.ForYouHandOff);
        var forYouAsked = 0;
        try
        {
            s.PanicOverridesAll = false;
            MainShellWindow.BackRoomHandOff = () => throw new InvalidOperationException("stand-in hand-off");
            MainShellWindow.ForYouHandOff = () => { forYouAsked++; return true; };
            shell.HandlePanicKeyPress(new DateTime(2026, 1, 1));
            Assert.Equal(1, forYouAsked);
            Assert.Single(stops);                             // the stop of everything ran
            Assert.Equal(0, shell.PanicPressCountForTest);    // and the press is still no exit rung
        }
        finally
        {
            (MainShellWindow.BackRoomHandOff, MainShellWindow.ForYouHandOff) = (oldBackRoom, oldForYou);
            s.PanicOverridesAll = oldOverride;
        }
    });

    /// <summary>Row C63 (row C48's rule again): the lock card rung's stop throws; the press counts as a throw did under
    /// row C48, so the panic fallback's mutes are kept and never put back.</summary>
    [Fact]
    public void ALockCardStopThatThrows_KeepsTheFallbacksMutes() => WithShell((shell, stops) =>
    {
        var s = CoreSettings.Current;
        (s.PanicKeyEnabled, s.PanicKey) = (true, "F8");
        LockCardWindow.ShowOnAllMonitors("good girl", 1, strictMode: true);
        var restored = 0;
        var oldRestore = ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.RestoreSound;
        var oldStop = MainShellWindow.LockCardRungStop;
        ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.ResetPressStateForTest();
        ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.RestoreSound = _ => restored++;
        try
        {
            MainShellWindow.LockCardRungStop = () => throw new InvalidOperationException("stand-in lock card stop");
            ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.QueuePressForTest();
            ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.MuteForTest(() => { });   // the fallback, window busy
            ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.RunAsQueuedPressForTest(
                () => shell.HandlePanicKeyPress(new DateTime(2026, 1, 1)));
            Assert.Empty(stops);
            Assert.Equal(0, restored);
        }
        finally
        {
            MainShellWindow.LockCardRungStop = oldStop;
            ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.RestoreSound = oldRestore;
            ConditioningControlPanel.Avalonia.Platform.PanicWatchdog.ResetPressStateForTest();
        }
    });

    [Fact]
    public void ThePanicKeyThatCannotRun_ArmsNothing() => WithShell((shell, _) =>
    {
        var s = CoreSettings.Current;
        (s.PanicKeyEnabled, s.PanicKey) = (false, "F8");
        shell.HandlePanicKeyPress(new DateTime(2026, 1, 1));
        Assert.False(PanicAftermath.TriggersSilenced());
    });

    [Fact]
    public void TheStopPass_ArmsTheQuiet_ForTrayVoiceAndTheLeashGate()
    {
        // Tray Stop everything, the spoken safe word and the leash gate's Panic all run PanicSurfaces.StopAll.
        var saved = PanicSurfaces.All;
        var quietAtStop = new List<bool>();
        PanicAftermath.EndQuiet();
        try
        {
            // Quiet is a preamble, not a surface. Check it at every production stop position,
            // retaining a production quiet action if one is accidentally reintroduced.
            PanicSurfaces.All = saved.Select(s => s.Id == "panic-quiet"
                ? s : s with { Stop = _ => quietAtStop.Add(PanicAftermath.TriggersSilenced()) }).ToArray();
            PanicSurfaces.StopAll("tray/voice/leash");
            Assert.NotEmpty(quietAtStop);
            Assert.All(quietAtStop, quiet => Assert.True(quiet));
        }
        finally { PanicSurfaces.All = saved; PanicAftermath.EndQuiet(); }
    }

    [Fact]
    public void TheAiGate_ReadsTheQuietAndTheCount_OnceSeeded()
    {
        var (oldQuiet, oldCount) = (AiCommandService.PanicQuietProvider, AiCommandService.PanicCountProvider);
        try
        {
            AiCommandService.PanicQuietProvider = null;
            AiCommandService.PanicCountProvider = null;
            MainShellWindow.SeedPanicAftermath();
            PanicAftermath.EndQuiet();
            Assert.False(AiCommandService.PanicQuietProvider!());
            PanicAftermath.ArmQuiet();
            Assert.True(AiCommandService.PanicQuietProvider!());
            Assert.Equal(PanicAftermath.PanicCount, AiCommandService.PanicCountProvider!());
        }
        finally
        {
            PanicAftermath.EndQuiet();
            (AiCommandService.PanicQuietProvider, AiCommandService.PanicCountProvider) = (oldQuiet, oldCount);
        }
    }

    [Fact]
    public void TheUsersOwnStart_EndsTheQuiet() => WithShell((shell, _) =>
    {
        PanicAftermath.ArmQuiet();
        try
        {
            shell.RandomizeAndStart(new Random(1));   // "Jump right in", the user's own Start
            Assert.False(PanicAftermath.TriggersSilenced());
        }
        finally { MainShellWindow.StopEngine(); }
    });

    /// <summary>Routes that need a live desktop or a controller: a source scan, like PanicCancelsAiScanTests.</summary>
    [Theory]
    [InlineData("CCP.Avalonia/Views/Windows/MainShellWindow.PanicKey.cs", "internal bool StartPanicKey()", "SeedPanicAftermath();")]
    [InlineData("CCP.Avalonia/Platform/PanicWatchdog.cs", "private static void RunEmergencyTeardown()", "PanicAftermath.ArmQuiet()")]
    [InlineData("CCP.Core/Services/RemoteControl/RemoteCommands.cs", "public static void StopEffects(bool force", "if (force) Safety.PanicAftermath.ArmQuiet();")]
    [InlineData("CCP.Avalonia/Views/Windows/MainShellWindow.SessionRun.cs", "private async void BtnPauseSession_Click(", "PanicAftermath.EndQuiet();")]
    public void EveryRouteArmsOrEndsTheQuiet(string file, string signature, string call)
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), file)).ReplaceLineEndings("\n");
        var start = src.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"{signature} not found in {file}");
        var end = src.IndexOf("\n        }\n", start, StringComparison.Ordinal);
        if (end < 0) end = src.IndexOf("\n    }\n", start, StringComparison.Ordinal);
        Assert.Contains(call, src.Substring(start, end - start));
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
