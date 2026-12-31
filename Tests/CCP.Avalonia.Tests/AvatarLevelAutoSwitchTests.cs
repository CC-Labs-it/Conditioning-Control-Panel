using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class AvatarLevelAutoSwitchTests
{
    private static void RaiseProfileLoaded()
    {
        var field = typeof(AccountSeed).GetField("ProfileLoaded", BindingFlags.Static | BindingFlags.NonPublic)!;
        ((Action?)field.GetValue(null))?.Invoke();
    }

    [Fact]
    public Task ProfileLoadedAndLevelUpAutoSwitchWhenHigherSetUnlocksAndPreserveManualPick() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var settings = new SettingsService();
        var oldSettings = CoreSettings.ServiceProvider;
        var oldPkg = CoreMods.ActiveModPackageProvider;
        var oldId = CoreMods.ActiveModIdProvider;
        var oldSwitch = CoreModsHooks.SwitchCompanion;
        var oldRule = AvatarTubeWindow.AvatarSetForLevel;
        var switches = new List<CompanionId>();
        MainShellWindow? shell = null;
        try
        {
            CoreSettings.ServiceProvider = () => settings;
            var s = CoreSettings.Current;
            s.MotionLevel = MotionLevel.Off;
            s.AvatarEnabled = true;
            s.AvatarTubeDetached = false;
            s.AutonomyModeEnabled = s.AutonomyResumeOnStartup = s.AwarenessModeEnabled = false;
            s.PanicKeyEnabled = false;
            s.PlayerLevel = 1;
            s.SelectedAvatarSet = 1;
            CoreMods.ActiveModPackageProvider = () => new ModPackage(new ModManifest { Id = "tube-test" }, null, false);
            CoreMods.ActiveModIdProvider = () => "tube-test";
            CoreModsHooks.SwitchCompanion = id => switches.Add(id);
            AvatarTubeWindow.AvatarSetForLevel = level => level >= 50 ? 4 : level >= 20 ? 2 : 1;

            shell = new MainShellWindow();
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            var tube = shell.Tube!;
            tube.AvatarSwitchScheduler = (_, fire) => { fire(); return () => { }; };
            Assert.Equal(1, tube.CurrentAvatarSet);
            Assert.False(tube.FindControl<Border>("BtnPrevAvatar")!.IsVisible);

            // Profile load jumping past level 20 unlocks set 2 and auto-switches.
            s.PlayerLevel = 25;
            RaiseProfileLoaded();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, tube.CurrentAvatarSet);
            Assert.Equal(2, s.SelectedAvatarSet);
            Assert.Equal(2, s.ModAvatarSet["tube-test"]);
            Assert.Equal(AvatarTubeWindow.AvatarSetTitle(2), tube.FindControl<TextBlock>("TxtAvatarTitle")!.Text);
            Assert.True(tube.FindControl<Border>("BtnPrevAvatar")!.IsVisible);
            Assert.True(tube.FindControl<Border>("BtnNextAvatar")!.IsVisible);

            // User manually chooses set 1; another load inside the same unlock tier preserves the manual pick.
            Assert.True(tube.SelectAvatarSet(1));
            Assert.Equal(1, tube.CurrentAvatarSet);
            s.PlayerLevel = 30;
            RaiseProfileLoaded();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, tube.CurrentAvatarSet);
            Assert.Equal(1, s.SelectedAvatarSet);

            // Level-up crossing level 50 unlocks set 4, auto-switches, updates title/arrows and couples companion.
            s.PlayerLevel = 50;
            shell.CelebrateHeroLevelUp(50);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(4, tube.CurrentAvatarSet);
            Assert.Equal(4, s.SelectedAvatarSet);
            Assert.Equal(4, s.ModAvatarSet["tube-test"]);
            Assert.Equal(new[] { CompanionId.CultBunny }, switches);
            Assert.Equal(AvatarTubeWindow.AvatarSetTitle(4).ToUpperInvariant(), tube.FindControl<TextBlock>("TxtAvatarTitle")!.Text);
            Assert.True(tube.FindControl<Border>("BtnPrevAvatar")!.IsVisible);
            Assert.True(tube.FindControl<Border>("BtnNextAvatar")!.IsVisible);
        }
        finally
        {
            shell?.Close();
            Dispatcher.UIThread.RunJobs();
            AvatarTubeWindow.AvatarSetForLevel = oldRule;
            CoreModsHooks.SwitchCompanion = oldSwitch;
            CoreMods.ActiveModPackageProvider = oldPkg;
            CoreMods.ActiveModIdProvider = oldId;
            CoreSettings.ServiceProvider = oldSettings;
            SettingsService.DisarmAllPendingSaves();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task DefaultLevelRuleMatchesWpfAndPreservesChosenSetOnProfileLoad() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var settings = new SettingsService();
        var oldSettings = CoreSettings.ServiceProvider;
        var oldPkg = CoreMods.ActiveModPackageProvider;
        var oldId = CoreMods.ActiveModIdProvider;
        MainShellWindow? shell = null;
        try
        {
            Assert.Equal(7, AvatarTubeWindow.GetAvatarSetForLevel(1));
            Assert.Equal(7, AvatarTubeWindow.GetAvatarSetForLevel(200));

            CoreSettings.ServiceProvider = () => settings;
            var s = CoreSettings.Current;
            s.MotionLevel = MotionLevel.Off;
            s.AvatarEnabled = true;
            s.AvatarTubeDetached = false;
            s.AutonomyModeEnabled = s.AutonomyResumeOnStartup = s.AwarenessModeEnabled = false;
            s.PanicKeyEnabled = false;
            s.PlayerLevel = 1;
            s.SelectedAvatarSet = 3;
            CoreMods.ActiveModPackageProvider = () => new ModPackage(new ModManifest { Id = "tube-test" }, null, false);
            CoreMods.ActiveModIdProvider = () => "tube-test";

            shell = new MainShellWindow();
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            var tube = shell.Tube!;
            tube.AvatarSwitchScheduler = (_, fire) => { fire(); return () => { }; };
            Assert.Equal(3, tube.CurrentAvatarSet);

            s.PlayerLevel = 100;
            RaiseProfileLoaded();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(3, tube.CurrentAvatarSet);
            Assert.Equal(3, s.SelectedAvatarSet);
        }
        finally
        {
            shell?.Close();
            Dispatcher.UIThread.RunJobs();
            CoreMods.ActiveModPackageProvider = oldPkg;
            CoreMods.ActiveModIdProvider = oldId;
            CoreSettings.ServiceProvider = oldSettings;
            SettingsService.DisarmAllPendingSaves();
        }
        return Task.CompletedTask;
    });
}
