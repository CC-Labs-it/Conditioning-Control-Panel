using System;
using System.IO;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class X11AltTabTests
{
    private const int TabCode = 23;
    private const int LeftAltCode = 64;
    private const int RightAltCode = 108;
    private const int KeyACode = 38;

    private static byte[] KeymapWith(params int[] pressedCodes)
    {
        var keys = new byte[32];
        foreach (var code in pressedCodes)
            keys[code >> 3] |= (byte)(1 << (code & 7));
        return keys;
    }

    private static void WithGamerGirlHarness(Action<AchievementEngine, SessionRunner, Session> body)
    {
        var oldSettings = CoreSettings.ServiceProvider;
        var oldAchievements = AvApp.Achievements;
        var oldLockdown = LockdownService.Current;
        var oldBonus = CoreQuests.CheckPerfectWeekBonusProvider;
        var oldSessionRunning = CoreSession.IsSessionRunningProvider;
        var oldSessionPaused = CoreSession.IsSessionPausedProvider;
        var dir = Directory.CreateTempSubdirectory("ccp-x11-alttab-").FullName;
        var settings = new SettingsService(Path.Combine(dir, "settings.json"));
        var engine = new AchievementEngine(new AchievementStore(Path.Combine(dir, "achievements.json")));
        var runner = new SessionRunner(new SessionLogService());
        using var lockdown = new LockdownService();
        var session = new Session { Id = "gamer-girl", Name = "Gamer Girl", DurationMinutes = 1 };
        try
        {
            CoreSettings.ServiceProvider = () => settings;
            AvApp.Achievements = engine;
            LockdownService.Current = lockdown;
            AvApp.WireQuestRewards(runner);
            body(engine, runner, session);
        }
        finally
        {
            if (lockdown.IsActive) lockdown.Deactivate();
            runner.Stop();
            CoreEngine.Stop();
            CoreSession.IsSessionPausedProvider = oldSessionPaused;
            CoreSession.IsSessionRunningProvider = oldSessionRunning;
            CoreQuests.CheckPerfectWeekBonusProvider = oldBonus;
            LockdownService.Current = oldLockdown;
            AvApp.Achievements = oldAchievements;
            CoreSettings.ServiceProvider = oldSettings;
            Directory.Delete(dir, true);
        }
    }

    private static void Press(int code, byte[] keymap) =>
        X11PanicKey.RouteAltTab(code, TabCode, () => X11PanicKey.IsAnyKeyDownInKeymap(keymap, LeftAltCode, RightAltCode));

    [Fact]
    public void SyntheticAltTabDuringGamerGirlSessionClearsEligibility()
    {
        WithGamerGirlHarness((engine, runner, session) =>
        {
            runner.Start(session);
            Assert.True(CoreEngine.IsRunning);
            Assert.False(engine.Progress.AltTabPressedThisSession);

            Press(TabCode, KeymapWith(LeftAltCode));

            Assert.True(engine.Progress.AltTabPressedThisSession);
            runner.Stop(completed: true);
            Assert.False(engine.Progress.CompletedGamerGirlNoAltTab);
            Assert.False(engine.Progress.IsUnlocked("player_2_disconnected"));
        });
    }

    [Fact]
    public void NonAltTabKeysPreserveEligibilityAndRightAltClearsIt()
    {
        WithGamerGirlHarness((engine, runner, session) =>
        {
            runner.Start(session);

            // Plain Tab without Alt (including after a prior session where Alt was released).
            Press(TabCode, KeymapWith());
            // Non-Tab key pressed while Alt is held.
            Press(KeyACode, KeymapWith(LeftAltCode));
            // Alt key pressed while Tab is already held (WPF checks key == Key.Tab).
            Press(LeftAltCode, KeymapWith(TabCode));
            Press(RightAltCode, KeymapWith(TabCode));
            // Unbound Tab keycode (0) never matches.
            X11PanicKey.RouteAltTab(0, 0, () => true);

            Assert.False(engine.Progress.AltTabPressedThisSession);
            runner.Stop(completed: true);
            Assert.True(engine.Progress.CompletedGamerGirlNoAltTab);
            Assert.True(engine.Progress.IsUnlocked("player_2_disconnected"));

            // RightAlt + Tab and LeftAlt + RightAlt + Tab both clear eligibility, matching WPF LeftAlt || RightAlt.
            runner.Start(session);
            Assert.False(engine.Progress.AltTabPressedThisSession);
            Press(TabCode, KeymapWith(RightAltCode));
            Assert.True(engine.Progress.AltTabPressedThisSession);
            runner.Stop();

            runner.Start(session);
            Press(TabCode, KeymapWith(LeftAltCode, RightAltCode));
            Assert.True(engine.Progress.AltTabPressedThisSession);
        });
    }

    [Fact]
    public void AltTabSkipsKeymapQueryWhenIdleUnderLockdownOrNotTab()
    {
        WithGamerGirlHarness((engine, runner, session) =>
        {
            int queries = 0;
            bool QueryAltDown() { queries++; return true; }

            // Engine stopped: WPF MainWindow.xaml.cs:943 guards on _isRunning before querying Alt.
            CoreEngine.Stop();
            Assert.False(CoreEngine.IsRunning);
            X11PanicKey.RouteAltTab(TabCode, TabCode, QueryAltDown);
            Assert.Equal(0, queries);
            Assert.False(engine.Progress.AltTabPressedThisSession);

            // Non-Tab key while running never queries XQueryKeymap.
            runner.Start(session);
            X11PanicKey.RouteAltTab(KeyACode, TabCode, QueryAltDown);
            Assert.Equal(0, queries);
            Assert.False(engine.Progress.AltTabPressedThisSession);

            // Lockdown active: WPF MainWindow.xaml.cs:934-938 returns before Alt+Tab tracking.
            LockdownService.Current!.Activate(TimeSpan.FromMinutes(10));
            X11PanicKey.RouteAltTab(TabCode, TabCode, QueryAltDown);
            Assert.Equal(0, queries);
            Assert.False(engine.Progress.AltTabPressedThisSession);

            // Once Lockdown ends, Tab queries Alt state and tracks Alt+Tab.
            LockdownService.Current.Deactivate();
            X11PanicKey.RouteAltTab(TabCode, TabCode, QueryAltDown);
            Assert.Equal(1, queries);
            Assert.True(engine.Progress.AltTabPressedThisSession);
        });
    }

    [Fact]
    public void KeymapBitmaskAndX11KeysymNamesMatchAltAndTab()
    {
        var empty = KeymapWith();
        var leftOnly = KeymapWith(LeftAltCode);
        var rightOnly = KeymapWith(RightAltCode);
        var other = KeymapWith(KeyACode);

        Assert.False(X11PanicKey.IsAnyKeyDownInKeymap(empty, LeftAltCode, RightAltCode));
        Assert.False(X11PanicKey.IsAnyKeyDownInKeymap(other, LeftAltCode, RightAltCode));
        Assert.True(X11PanicKey.IsAnyKeyDownInKeymap(leftOnly, LeftAltCode, RightAltCode));
        Assert.True(X11PanicKey.IsAnyKeyDownInKeymap(rightOnly, LeftAltCode, RightAltCode));
        Assert.False(X11PanicKey.IsKeymapBitSet(leftOnly, 0));
        Assert.False(X11PanicKey.IsKeymapBitSet(leftOnly, -1));
        Assert.False(X11PanicKey.IsKeymapBitSet(leftOnly, 256));
        Assert.False(X11PanicKey.IsKeymapBitSet(Array.Empty<byte>(), LeftAltCode));

        Assert.Equal("Tab", X11PanicKey.XKeyName("Tab"));
        Assert.Equal("Alt_L", X11PanicKey.XKeyName("LeftAlt"));
        Assert.Equal("Alt_R", X11PanicKey.XKeyName("RightAlt"));
        if (OperatingSystem.IsLinux())
        {
            Assert.Equal(0xff09UL, X11PanicKey.KeysymOf("Tab"));
            Assert.Equal(0xffe9UL, X11PanicKey.KeysymOf("LeftAlt"));
            Assert.Equal(0xffeaUL, X11PanicKey.KeysymOf("RightAlt"));
        }
    }
}
