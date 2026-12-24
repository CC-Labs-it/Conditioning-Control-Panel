using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using CCP.Tests.Shared;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The one mod-switching path (WPF MainWindow ApplyActiveModChange / ActivateChosenMod /
/// PendingModActivation) and the first-run mod step (WPF FirstRunWizard PrepareModStep /
/// CommitModChoice), against a loopback fake release server only.
/// </summary>
public sealed class ModChoiceTests
{
    [Fact]
    public Task FirstRunTracksExternalPackEventsAndDetachesOnClose() => Run(async (shell, svc, server) =>
    {
        var wizard = Wizard(shell);
        var card = Card(wizard, BuiltInMods.BambiSleepId);
        var progress = typeof(ReleaseContentService).GetField("PackProgressChanged", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var availability = typeof(CoreMods).GetField("ModAvailabilityChanged", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        ((EventHandler<PackProgressEventArgs>)progress.GetValue(svc)!).Invoke(svc, new PackProgressEventArgs { PackId = "mod-bambi", Percent = 43 });
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(43, card.Percent);
        ((EventHandler<string>)availability.GetValue(null)!).Invoke(null, BuiltInMods.BambiSleepId);
        Dispatcher.UIThread.RunJobs();
        Assert.True(card.IsInstalled);
        wizard.Close();
        Assert.DoesNotContain(((Delegate?)progress.GetValue(svc))?.GetInvocationList() ?? Array.Empty<Delegate>(), d => d.Target == wizard);
        Assert.DoesNotContain(((Delegate?)availability.GetValue(null))?.GetInvocationList() ?? Array.Empty<Delegate>(), d => d.Target == wizard);
        await Task.CompletedTask;
    });

    // Restack b164 (#4129): WPF MainWindow.xaml.cs:2455-2458, the support card names the active takeover.
    [Fact]
    public Task AccountSupportCopyTracksTakeoverName() => Run(async (shell, svc, server) =>
    {
        shell.ShowTab("appsettings");
        var section = shell.AppSettingsPage!.FindControl<ConditioningControlPanel.Avalonia.Views.Controls.AppSettings.AccountSettingsSection>("SectionAccount")!;
        AvApp.Mods!.ActivateMod(BuiltInMods.DronificationId);
        Dispatcher.UIThread.RunJobs();
        var drone = ConditioningControlPanel.Localization.Loc.GetF("label_patreon_features", AvApp.Mods.GetTakeoverLabel());
        Assert.Equal(drone, section.SupportFeaturesText);
        AvApp.Mods.ActivateMod(BuiltInMods.CCPDefaultId);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(ConditioningControlPanel.Localization.Loc.GetF("label_patreon_features", AvApp.Mods.GetTakeoverLabel()), section.SupportFeaturesText);
        Assert.NotEqual(drone, section.SupportFeaturesText);
        await Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task WelcomeBackOffersTheBackupsMissingFlavourAndHonoursTheChoice(bool restore) => Run(async (shell, svc, server) =>
    {
        var dir = Directory.CreateTempSubdirectory("welcome-flavour-");
        var backup = new AppSettings { ActiveModId = BuiltInMods.BambiSleepId, FlashEnabled = false };
        var settings = CoreSettings.Current;
        settings.FlashEnabled = true;
        var old = (CoreAccount.UnifiedUserId, settings.UnifiedId,
            ConditioningControlPanel.Avalonia.Platform.WelcomeBackOffer.NewBackup,
            ConditioningControlPanel.Avalonia.Platform.WelcomeBackOffer.Choose,
            ConditioningControlPanel.Avalonia.Platform.WelcomeBackOffer.Present,
            ConditioningControlPanel.Avalonia.Platform.WelcomeBackOffer.Shell);
        try
        {
            settings.UnifiedId = CoreAccount.UnifiedUserId = "welcome-test";
            ConditioningControlPanel.Avalonia.Platform.WelcomeBackOffer.ResetForTests();
            ConditioningControlPanel.Avalonia.Platform.WelcomeBackOffer.RunModal = show => show();
            ConditioningControlPanel.Avalonia.Platform.WelcomeBackOffer.Shell = () => shell;
            ConditioningControlPanel.Avalonia.Platform.WelcomeBackOffer.NewBackup = () => WelcomeBackRestoreTests.ClientFor(backup);
            ConditioningControlPanel.Avalonia.Platform.WelcomeBackOffer.Choose = content =>
            {
                Assert.True(content.Plan.ShowFlavourRow);
                Assert.Equal("mod-bambi", content.Plan.FlavourPackId);
                Assert.False(string.IsNullOrWhiteSpace(content.BackupModName));
                Assert.Equal(content.BackupModName, content.FlavourModName);
                Assert.False(string.IsNullOrWhiteSpace(content.FlavourSizeText));
                return Task.FromResult((restore, true));
            };
            ConditioningControlPanel.Avalonia.Platform.WelcomeBackOffer.Arm(true, dir.FullName);
            await ConditioningControlPanel.Avalonia.Platform.WelcomeBackOffer.TryOfferAsync("test");
            await WaitFor(() => svc.IsInstalled("mod-bambi") && AvApp.Mods!.ActiveModId == BuiltInMods.BambiSleepId);
            Assert.Equal(!restore, CoreSettings.Current.FlashEnabled);
            Assert.Equal(1, server.PackGets);
            Assert.Null(PendingModChoice.Pending);
            shell.ActivateChosenMod(BuiltInMods.CCPDefaultId, MainShellWindow.ModChoiceTrigger.Immediate);
            await ConditioningControlPanel.Avalonia.Platform.WelcomeBackOffer.BringFlavourAsync(BuiltInMods.BambiSleepId, "mod-bambi");
            Assert.Equal(BuiltInMods.BambiSleepId, AvApp.Mods!.ActiveModId); // installed: immediate, no second download
            Assert.Equal(1, server.PackGets);
        }
        finally
        {
            ConditioningControlPanel.Avalonia.Platform.WelcomeBackOffer.ResetForTests();
            (CoreAccount.UnifiedUserId, settings.UnifiedId,
                ConditioningControlPanel.Avalonia.Platform.WelcomeBackOffer.NewBackup,
                ConditioningControlPanel.Avalonia.Platform.WelcomeBackOffer.Choose,
                ConditioningControlPanel.Avalonia.Platform.WelcomeBackOffer.Present,
                ConditioningControlPanel.Avalonia.Platform.WelcomeBackOffer.Shell) = old;
            dir.Delete(true);
        }
    });

    // WPF App.xaml.cs:5183-5214: a welcome-back choice uses the wizard's pending activation path.
    [Fact]
    public Task WelcomeBackFlavourRecordsDownloadsAndActivates() => Run(async (shell, svc, server) =>
    {
        var task = ConditioningControlPanel.Avalonia.Platform.WelcomeBackOffer.BringFlavourAsync(BuiltInMods.BambiSleepId, "mod-bambi");
        Assert.Equal(BuiltInMods.BambiSleepId, PendingModChoice.Pending);
        await task;
        await WaitFor(() => AvApp.Mods!.ActiveModId == BuiltInMods.BambiSleepId);
        Assert.True(svc.IsInstalled("mod-bambi"));
        Assert.Equal(1, server.PackGets);
        Assert.Null(PendingModChoice.Pending);
    });

    [Fact]
    public Task ShellAccentControlsTrackModChanges() => Run(async (shell, svc, server) =>
    {
        var xp = shell.FindControl<Border>("XPBar")!;
        var primary = shell.FindControl<TextBlock>("TxtBannerPrimary")!;
        var secondary = shell.FindControl<TextBlock>("TxtBannerSecondary")!;
        // The visible lead words sit in an inner TextBlock inside the InlineUIContainer.
        var lead = primary.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Name == "TxtBannerPrimaryLead");
        foreach (var id in new[] { BuiltInMods.CCPDefaultId, BuiltInMods.DronificationId, BuiltInMods.CCPDefaultId })
        {
            AvApp.Mods!.ActivateMod(id);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(Application.Current!.Resources["AccentGradientBrush"], xp.Background);
            Assert.Equal(((ISolidColorBrush)Application.Current.Resources["PinkBrush"]!).Color, ((ISolidColorBrush)primary.Foreground!).Color);
            Assert.Equal(((ISolidColorBrush)Application.Current.Resources["PinkBrush"]!).Color, ((ISolidColorBrush)secondary.Foreground!).Color);
            Assert.Equal(((ISolidColorBrush)Application.Current.Resources["PinkBrush"]!).Color, ((ISolidColorBrush)lead.Foreground!).Color);
        }
        await Task.CompletedTask;
    });

    // WPF MainWindow.xaml.cs:2628-2636: a mod switch mid-Lockdown repaints the XP fill, title glow and LVL glow.
    [Fact]
    public Task ModSwitchDuringLockdownRepaintsTheXpFillAndGlows() => Run(async (shell, svc, server) =>
    {
        var s = CoreSettings.Current;
        s.LockdownDoseKeeperEnabled = s.LockdownPossessionEnabled = false;
        s.LockdownForceStrictLock = s.LockdownDisablePanicKey = s.LockdownBlockSystemKeys = false;
        var xp = shell.FindControl<Border>("XPBar")!;
        var chip = shell.FindControl<Border>("LevelChip")!;
        Assert.Null(chip.Effect);
        var titleGlow = Assert.IsType<ConditioningControlPanel.Avalonia.Controls.GlowTextBlock>(shell.FindControl<TextBlock>("TxtPlayerTitle")!);
        Assert.Null(titleGlow.Effect);
        var crimson = Color.Parse("#DC143C");
        LockdownService.Current!.Activate(TimeSpan.FromMinutes(30));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(crimson, Assert.IsType<SolidColorBrush>(xp.Background).Color);
        Assert.Equal(crimson, ConditioningControlPanel.Avalonia.Controls.InputFx.GetGlowColor(chip));
        Assert.Equal(Color.FromArgb(115, crimson.R, crimson.G, crimson.B), chip.BoxShadow[0].Color);
        AvApp.Mods!.ActivateMod(BuiltInMods.DronificationId);
        Dispatcher.UIThread.RunJobs();
        Assert.True(shell.LockdownThemed);
        var accent = (Color)Application.Current!.Resources["PinkColor"]!;
        Assert.NotEqual(crimson, accent);
        Assert.Same(Application.Current.Resources["AccentGradientBrush"], xp.Background);
        Assert.Equal(accent, ConditioningControlPanel.Avalonia.Controls.InputFx.GetGlowColor(chip));
        Assert.Equal(Color.FromArgb(115, accent.R, accent.G, accent.B), chip.BoxShadow[0].Color);
        Assert.Equal(accent, titleGlow.GlowColor);
        LockdownService.Current.Deactivate();
        Dispatcher.UIThread.RunJobs();
        Assert.Same(Application.Current.Resources["AccentGradientBrush"], xp.Background);
        Assert.Equal(accent, ConditioningControlPanel.Avalonia.Controls.InputFx.GetGlowColor(chip));
        await Task.CompletedTask;
    }, withLockdown: true);

    // Row B260 a: a pack that arrives under a Lockdown no longer switches the mod mid-run; the choice waits, stays saved,
    // and applies at the Lockdown's end. The member's own pick in the picker (the Immediate trigger) is unchanged and
    // still switches at once under a Lockdown.
    [Fact]
    public Task APackArrivingUnderALockdownWaitsForItsEnd_AnOwnPickDoesNot() => Run(async (shell, svc, server) =>
    {
        var s = CoreSettings.Current;
        s.LockdownDoseKeeperEnabled = s.LockdownPossessionEnabled = false;
        s.LockdownForceStrictLock = s.LockdownDisablePanicKey = s.LockdownBlockSystemKeys = false;
        // CCP Default is the one mod with no pack, so it is the choice whose content is always on disk here.
        shell.ActivateChosenMod(BuiltInMods.DronificationId, MainShellWindow.ModChoiceTrigger.Immediate);
        LockdownService.Current!.Activate(TimeSpan.FromMinutes(30));
        Dispatcher.UIThread.RunJobs();

        PendingModChoice.Record(BuiltInMods.CCPDefaultId, AvApp.Mods!.ActiveModId);
        MainShellWindow.ApplyPendingModChoice(MainShellWindow.ModChoiceTrigger.PackArrived);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(BuiltInMods.DronificationId, AvApp.Mods.ActiveModId);
        Assert.Equal(BuiltInMods.CCPDefaultId, PendingModChoice.Pending);

        LockdownService.Current.Deactivate();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(BuiltInMods.CCPDefaultId, AvApp.Mods.ActiveModId);
        Assert.Equal(BuiltInMods.CCPDefaultId, CoreSettings.Current.ActiveModId);
        Assert.Null(PendingModChoice.Pending);

        shell.ActivateChosenMod(BuiltInMods.DronificationId, MainShellWindow.ModChoiceTrigger.Immediate);
        LockdownService.Current.Activate(TimeSpan.FromMinutes(30));
        Dispatcher.UIThread.RunJobs();
        PendingModChoice.Record(BuiltInMods.CCPDefaultId, AvApp.Mods.ActiveModId);   // the picker's own pick
        MainShellWindow.ApplyPendingModChoice(MainShellWindow.ModChoiceTrigger.Immediate);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(BuiltInMods.CCPDefaultId, AvApp.Mods.ActiveModId);
        Assert.Null(PendingModChoice.Pending);
        await Task.CompletedTask;
    }, withLockdown: true);

    // Row C75: a pack that arrives while the Arcademy is open waits (row B260 a), and was tried again only at a
    // Lockdown's, a session's, a remote session's or the engine's end. Now closing the Arcademy applies it.
    [Fact]
    public Task APackHeldOnlyByAnOpenArcademyAppliesWhenItCloses() => Run(async (shell, svc, server) =>
    {
        shell.ActivateChosenMod(BuiltInMods.DronificationId, MainShellWindow.ModChoiceTrigger.Immediate);
        Dispatcher.UIThread.RunJobs();
        var game = new ConditioningControlPanel.Avalonia.Views.Games.GameWindow(
            new ConditioningControlPanel.Avalonia.Views.Games.GameWindow.Game("arcademy", "tab_fyp", "arcademy/index.html"));
        try
        {
            game.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(ConditioningControlPanel.Avalonia.Views.Games.GameWindow.IsArcademyOpen());
            PendingModChoice.Record(BuiltInMods.CCPDefaultId, AvApp.Mods!.ActiveModId);
            MainShellWindow.ApplyPendingModChoice(MainShellWindow.ModChoiceTrigger.PackArrived);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(BuiltInMods.DronificationId, AvApp.Mods.ActiveModId);   // held while the Arcademy is open
            Assert.Equal(BuiltInMods.CCPDefaultId, PendingModChoice.Pending);

            game.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(BuiltInMods.CCPDefaultId, AvApp.Mods.ActiveModId);
            Assert.Null(PendingModChoice.Pending);
        }
        finally
        {
            game.Close();
            Dispatcher.UIThread.RunJobs();
        }
        await Task.CompletedTask;
    });

    // Row C83 f (rows C75 and C83): the same for the Descent. A pack that arrives while the Descent is open waits, and
    // closing the Descent applies it. The Descent's open asks for its audio pack and notes its use: both stood in here.
    [Fact]
    public Task APackHeldOnlyByAnOpenDescentAppliesWhenItCloses() => Run(async (shell, svc, server) =>
    {
        var (oldPack, oldUsage) = (ConditioningControlPanel.Avalonia.Views.Games.GameWindow.RaceRequestPack,
            ConditioningControlPanel.Avalonia.Views.Games.GameWindow.RaceNoteUsage);
        ConditioningControlPanel.Avalonia.Views.Games.GameWindow.RaceRequestPack = _ => { };
        ConditioningControlPanel.Avalonia.Views.Games.GameWindow.RaceNoteUsage = _ => { };
        shell.ActivateChosenMod(BuiltInMods.DronificationId, MainShellWindow.ModChoiceTrigger.Immediate);
        Dispatcher.UIThread.RunJobs();
        var game = new ConditioningControlPanel.Avalonia.Views.Games.GameWindow(
            new ConditioningControlPanel.Avalonia.Views.Games.GameWindow.Game("dtrh", "launcher_game_dtrh_title", "dtrh/index.html"));
        try
        {
            game.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(ConditioningControlPanel.Avalonia.Views.Games.GameWindow.IsDtrhOpen());
            Assert.False(ConditioningControlPanel.Avalonia.Views.Games.GameWindow.IsArcademyOpen());
            PendingModChoice.Record(BuiltInMods.CCPDefaultId, AvApp.Mods!.ActiveModId);
            MainShellWindow.ApplyPendingModChoice(MainShellWindow.ModChoiceTrigger.PackArrived);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(BuiltInMods.DronificationId, AvApp.Mods.ActiveModId);   // held while the Descent is open
            Assert.Equal(BuiltInMods.CCPDefaultId, PendingModChoice.Pending);

            game.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(BuiltInMods.CCPDefaultId, AvApp.Mods.ActiveModId);
            Assert.Null(PendingModChoice.Pending);
        }
        finally
        {
            game.Close();
            Dispatcher.UIThread.RunJobs();
            ConditioningControlPanel.Avalonia.Views.Games.GameWindow.RaceRequestPack = oldPack;
            ConditioningControlPanel.Avalonia.Views.Games.GameWindow.RaceNoteUsage = oldUsage;
        }
        await Task.CompletedTask;
    });

    [Fact]
    public Task HeaderComboSwitchesTheModSavesAndRethemes() => Run(async (shell, svc, server) =>
    {
        var combo = shell.FindControl<ComboBox>("ModSelectorCombo")!;
        Assert.Equal(BuiltInMods.CCPDefaultId, ((ModSelectorItem)combo.SelectedItem!).Id);
        var before = (Color)Application.Current!.Resources["PinkColor"]!;
        PendingModChoice.Record(BuiltInMods.BambiSleepId, BuiltInMods.CCPDefaultId);

        combo.SelectedItem = shell.AvailableMods.Single(i => i.Id == BuiltInMods.DronificationId);
        Dispatcher.UIThread.RunJobs();   // the repaint is posted out of SelectionChanged

        Assert.Equal(BuiltInMods.DronificationId, AvApp.Mods!.ActiveModId);
        Assert.Equal(BuiltInMods.DronificationId, CoreSettings.Current.ActiveModId);   // saved
        Assert.True(CoreSettings.Current.ModChosen);
        var after = (Color)Application.Current.Resources["PinkColor"]!;
        Assert.Equal(Color.Parse(AvApp.Mods.GetAccentColorHex()), after);                 // re-themed live
        Assert.NotEqual(before, after);
        Assert.Null(PendingModChoice.Pending);                                           // manual switch outranks it
        Assert.Equal(BuiltInMods.DronificationId, ((ModSelectorItem)combo.SelectedItem!).Id);
        Assert.Equal(BuiltInMods.DronificationId, (combo.SelectionBoxItem as ModSelectorItem)?.Id);   // chip not blank
        await Task.CompletedTask;
    });

    [Fact]
    public Task CompanionChipPicksAreRememberedAndRestoredByTheHeaderModSwitch() => Run(async (shell, svc, server) =>
    {
        var s = CoreSettings.Current;
        s.ModPersonalityPreset.Clear();
        s.UserPersonalityPresets.Add(new PersonalityPreset { Id = "pick-neutral", Name = "Neutral pick" });
        s.UserPersonalityPresets.Add(new PersonalityPreset { Id = "pick-drone", Name = "Drone pick" });
        s.SlutModeEnabled = false;
        // Companion v2 collapses the room; the chips live on Companion > Personality, whose OnShown re-syncs them.
        shell.ShowTab("personality");
        Dispatcher.UIThread.RunJobs();
        var personality = shell.GetLogicalDescendants().OfType<MakeHerYoursView>().Single().ViewModel;
        personality.Presets.Single(p => p.Id == "pick-neutral").IsSelected = true;
        Assert.Equal("pick-neutral", s.ModPersonalityPreset[BuiltInMods.CCPDefaultId]);

        var combo = shell.FindControl<ComboBox>("ModSelectorCombo")!;
        combo.SelectedItem = shell.AvailableMods.Single(i => i.Id == BuiltInMods.DronificationId);
        Dispatcher.UIThread.RunJobs();
        personality.Presets.Single(p => p.Id == "pick-drone").IsSelected = true;
        Assert.Equal("pick-drone", s.ModPersonalityPreset[BuiltInMods.DronificationId]);

        // A mod restore is not a fresh pick: it must keep a custom prompt. (No fence assert here:
        // ModService fences on every mod switch, so it cannot tell a broken restore apart.)
        s.ActiveCommunityPromptId = "remembered-custom";
        s.CompanionPrompt.UseCustomPrompt = true;
        combo.SelectedItem = shell.AvailableMods.Single(i => i.Id == BuiltInMods.CCPDefaultId);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("pick-neutral", s.ActivePersonalityPresetId);
        Assert.Equal("remembered-custom", s.ActiveCommunityPromptId);
        Assert.True(s.CompanionPrompt.UseCustomPrompt);
        Assert.True(personality.Presets.Single(p => p.Id == "pick-neutral").IsSelected);
        Assert.False(personality.Presets.Single(p => p.Id == "pick-drone").IsSelected);
        Assert.Equal(2, s.ModPersonalityPreset.Count);

        combo.SelectedItem = shell.AvailableMods.Single(i => i.Id == BuiltInMods.DronificationId);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("pick-drone", s.ActivePersonalityPresetId);
        Assert.True(personality.Presets.Single(p => p.Id == "pick-drone").IsSelected);
        await Task.CompletedTask;
    });

    [Fact]
    public Task ModSwitchWithoutAnAvailableStoredPickDoesNotInventAnExplicitChoice() => Run(async (shell, svc, server) =>
    {
        var s = CoreSettings.Current;
        s.ModPersonalityPreset.Clear();
        s.ActivePersonalityPresetId = "gone-personality";
        s.PersonaVoiceFenceUtc = DateTime.UnixEpoch;
        var combo = shell.FindControl<ComboBox>("ModSelectorCombo")!;
        combo.SelectedItem = shell.AvailableMods.Single(i => i.Id == BuiltInMods.DronificationId);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(s.ModPersonalityPreset);
        Assert.Equal("gone-personality", s.ActivePersonalityPresetId);
        // ModService fences replies on every real mod change, independently of restoring a pick.
        Assert.True(s.PersonaVoiceFenceUtc > DateTime.UnixEpoch);
        Assert.NotEqual("gone-personality", PersonalityService.Shared.GetActivePreset().Id);

        s.ModPersonalityPreset[BuiltInMods.CCPDefaultId] = "removed-pick";
        combo.SelectedItem = shell.AvailableMods.Single(i => i.Id == BuiltInMods.CCPDefaultId);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("gone-personality", s.ActivePersonalityPresetId);
        // ModService fences replies on every real mod change, independently of restoring a pick.
        Assert.True(s.PersonaVoiceFenceUtc > DateTime.UnixEpoch);
        Assert.Equal("removed-pick", s.ModPersonalityPreset[BuiltInMods.CCPDefaultId]);
        Assert.Equal(PersonalityPresets.NeutralDefaultId, PersonalityService.Shared.GetActivePreset().Id);
        await Task.CompletedTask;
    });

    [Fact]
    public Task UninstallingANonActiveModRefreshesTheComboAndTheChipKeepsItsName() => Run(async (shell, svc, server) =>
    {
        // A user mod, installed before the shell is built, so it is one of the combo's rows.
        shell.Close();
        var scratch = Directory.CreateTempSubdirectory("ccp-choice-").FullName;
        var ccpmod = Path.Combine(scratch, "t.ccpmod");
        using (var zip = ZipFile.Open(ccpmod, ZipArchiveMode.Create))
        using (var w = new StreamWriter(zip.CreateEntry("mod.json").Open()))
            w.Write(Newtonsoft.Json.JsonConvert.SerializeObject(new ModManifest { Id = "choice-test-mod", Name = "Choice Test", Version = "1.0.0", Author = "tests" }));
        Assert.True((await AvApp.Mods!.InstallModAsync(ccpmod)).Success);
        shell = new MainShellWindow();
        shell.Show();
        Assert.Contains(shell.AvailableMods, i => i.Id == "choice-test-mod");

        shell.FindControl<Button>("BtnManageMods")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var manager = await Owned<ConditioningControlPanel.Avalonia.Views.Dialogs.ModManagerDialog>(shell);
        var list = manager.FindControl<ListBox>("ModList")!;
        list.SelectedItem = list.Items.OfType<ListBoxItem>().Single(i => (string)i.Tag! == "choice-test-mod");
        manager.FindControl<MenuItem>("BtnUninstall")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var confirm = await Owned<ConditioningControlPanel.Avalonia.Views.Dialogs.MessageDialog>(manager);
        confirm.FindControl<Button>("BtnOk")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => !AvApp.Mods.InstalledMods.ContainsKey("choice-test-mod"));
        manager.Close();
        await WaitFor(() => shell.AvailableMods.All(i => i.Id != "choice-test-mod"));   // refreshed on close

        var combo = shell.FindControl<ComboBox>("ModSelectorCombo")!;
        combo.SelectedItem = shell.AvailableMods.Single(i => i.Id == BuiltInMods.DronificationId);
        await WaitFor(() => AvApp.Mods.ActiveModId == BuiltInMods.DronificationId);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(BuiltInMods.DronificationId, (combo.SelectionBoxItem as ModSelectorItem)?.Id);   // chip not blank
        shell.Close();
    });

    [Fact]
    public Task HeaderManagerFooterOpensManagerWithoutChangingTheModOrPendingChoice() => Run(async (shell, svc, server) =>
    {
        var combo = shell.FindControl<ComboBox>("ModSelectorCombo")!;
        var active = AvApp.Mods!.ActiveModId;
        PendingModChoice.Record(BuiltInMods.BambiSleepId, active);
        var footer = Assert.Single(shell.AvailableMods, i => i.Id == "__open_mod_manager__");
        Assert.Same(footer, shell.AvailableMods.Last());
        Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("label_open_mod_manager"), footer.Name);

        combo.IsDropDownOpen = true;
        combo.SelectedItem = footer;
        Assert.False(combo.IsDropDownOpen);
        Assert.Equal(active, ((ModSelectorItem)combo.SelectedItem!).Id);
        var manager = await Owned<ModManagerDialog>(shell);
        Assert.Equal(active, AvApp.Mods.ActiveModId);
        Assert.Equal(BuiltInMods.BambiSleepId, PendingModChoice.Pending);
        Assert.Equal(active, (combo.SelectionBoxItem as ModSelectorItem)?.Id);
        manager.Close();
        await WaitFor(() => !shell.OwnedWindows.OfType<ModManagerDialog>().Any());
        Assert.Equal(active, ((ModSelectorItem)combo.SelectedItem!).Id);
    });

    [Fact]   // WPF MainWindow.xaml.cs:3869: the palette hangs off ModChanged too (restack b78, from #3465)
    public Task ExternalModChangeRethemesWithoutApplyActiveModChange() => Run(async (shell, svc, server) =>
    {
        AvApp.Mods!.ActivateMod(BuiltInMods.DronificationId);   // the uninstall route: no ApplyActiveModChange
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Color.Parse(AvApp.Mods.GetAccentColorHex()), (Color)Application.Current!.Resources["PinkColor"]!);
        AvApp.Mods.ActivateMod(BuiltInMods.CCPDefaultId);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Color.Parse(AvApp.Mods.GetAccentColorHex()), (Color)Application.Current.Resources["PinkColor"]!);
        await Task.CompletedTask;
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ManagerSwitchRepaintsLeaderboardAfterPalette(bool allTime) => Run(async (shell, svc, server) =>
    {
        CoreSettings.Current.OfflineMode = true;
        shell.ShowTab("leaderboard");
        Dispatcher.UIThread.RunJobs();
        var board = shell.FindControl<ConditioningControlPanel.Avalonia.Views.Tabs.LeaderboardTabView>("LeaderboardTab")!;
        await board.SetLeaderboardMode(allTime);
        Dispatcher.UIThread.RunJobs();
        var monthly = board.FindControl<Button>("BtnLeaderboardMonthly")!;
        var all = board.FindControl<Button>("BtnLeaderboardAllTime")!;
        var inactive = allTime ? monthly : all;
        var before = ((ISolidColorBrush)inactive.Background!).Color;
        Assert.Equal(((ISolidColorBrush)Application.Current!.Resources["AccentTintedBgBrush"]!).Color, before);

        shell.FindControl<Button>("BtnManageMods")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var manager = await Owned<ModManagerDialog>(shell);
        var list = manager.FindControl<ListBox>("ModList")!;
        list.SelectedItem = list.Items.OfType<ListBoxItem>().Single(i => (string?)i.Tag == BuiltInMods.DronificationId);
        manager.FindControl<Button>("BtnActivate")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs(); // the mod event runs while the manager is still open
        Assert.Equal(BuiltInMods.DronificationId, AvApp.Mods!.ActiveModId);
        var during = ((ISolidColorBrush)Application.Current!.Resources["AccentTintedBgBrush"]!).Color;
        Assert.NotEqual(before, during);
        Assert.Equal(during, ((ISolidColorBrush)inactive.Background!).Color);
        manager.Close();
        await WaitFor(() => (Color)Application.Current!.Resources["PinkColor"]! == Color.Parse(AvApp.Mods.GetAccentColorHex()));
        Dispatcher.UIThread.RunJobs();
        var expected = ((ISolidColorBrush)Application.Current!.Resources["AccentTintedBgBrush"]!).Color;
        Assert.NotEqual(before, expected);
        Assert.Equal(expected, ((ISolidColorBrush)inactive.Background!).Color);
        if (allTime) Assert.Equal(((ISolidColorBrush)Application.Current.Resources["DarkerBgBrush"]!).Color, ((ISolidColorBrush)all.Foreground!).Color);
        Assert.Equal(allTime, board.IsAllTimeMode);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task LateActivePackageRepaintsPaletteAndLeaderboard(bool allTime) => Run(async (shell, svc, server) =>
    {
        CoreSettings.Current.OfflineMode = true;
        shell.ShowTab("leaderboard");
        Dispatcher.UIThread.RunJobs();
        var board = shell.FindControl<ConditioningControlPanel.Avalonia.Views.Tabs.LeaderboardTabView>("LeaderboardTab")!;
        await board.SetLeaderboardMode(allTime);
        Dispatcher.UIThread.RunJobs();
        var inactive = board.FindControl<Button>(allTime ? "BtnLeaderboardMonthly" : "BtnLeaderboardAllTime")!;
        var before = ((ISolidColorBrush)inactive.Background!).Color;
        var mods = AvApp.Mods!;
        var id = mods.ActiveModId;
        var manifest = new ModManifest { Id = id, Name = "Adopted", Theme = new ModTheme { AccentColor = "#1267A3", BackgroundColor = "#152635" } };
        var package = new ModPackage(manifest, null, true);
        // Invoke the registry's real late-adoption path: same active id, new manifest, ModChanged.
        typeof(ModService).GetMethod("AdoptBuiltInPackage", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(mods, new object[] { id, package });
        Assert.Same(package, mods.ActiveMod);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(id, mods.ActiveModId);
        Assert.Equal(Color.Parse("#1267A3"), (Color)Application.Current!.Resources["PinkColor"]!);
        var expected = ((ISolidColorBrush)Application.Current.Resources["AccentTintedBgBrush"]!).Color;
        Assert.NotEqual(before, expected);
        Assert.Equal(expected, ((ISolidColorBrush)inactive.Background!).Color);
        Assert.Equal(allTime, board.IsAllTimeMode);
    });

    [Fact]
    public Task HeaderModSwitchRepaintsHomeArtAndExternalModChangeRestoresShippedArt() => Run(async (shell, svc, server) =>
    {
        var dash = shell.FindControl<ConditioningControlPanel.Avalonia.Views.Tabs.SettingsTabView>("SettingsTab")!;
        var cards = new[] { dash.CardFlash, dash.CardSubliminal, dash.CardBouncingText,
            dash.CardBubblePop, dash.CardLockCard, dash.CardDeeperEditor, dash.CardSessions, dash.CardMystery, dash.CardVault };
        var pairs = new[] { dash.ComboVideoBubble, dash.ComboSpiralPink, dash.ComboMindDrain };
        var old = CoreModArt.OverridePathProvider;
        var scratch = Directory.CreateTempSubdirectory("ccp-home-art-");
        var png = Path.Combine(scratch.FullName, "art.png");
        using (var bmp = new global::Avalonia.Media.Imaging.WriteableBitmap(new PixelSize(6, 3), new Vector(96, 96)))
            bmp.Save(png);
        try
        {
            CoreModArt.OverridePathProvider = p => AvApp.Mods!.ActiveModId == BuiltInMods.DronificationId
                && p.StartsWith("features/", StringComparison.Ordinal) ? png : null;
            var combo = shell.FindControl<ComboBox>("ModSelectorCombo")!;
            combo.SelectedItem = shell.AvailableMods.Single(i => i.Id == BuiltInMods.DronificationId);
            Dispatcher.UIThread.RunJobs();
            Assert.All(cards, card => Assert.Equal(2, ((global::Avalonia.Media.Imaging.Bitmap)card.Icon!).Size.AspectRatio));
            Assert.All(pairs, pair =>
            {
                Assert.Equal(2, ((global::Avalonia.Media.Imaging.Bitmap)pair.IconA!).Size.AspectRatio);
                Assert.Equal(2, ((global::Avalonia.Media.Imaging.Bitmap)pair.IconB!).Size.AspectRatio);
            });
            var custom = dash.CardFlash.Icon;
            var deeperCustom = dash.CardDeeperEditor.Icon;
            // Uninstalling the active mod switches it without going through ApplyActiveModChange.
            AvApp.Mods!.ActivateMod(BuiltInMods.CCPDefaultId);
            Dispatcher.UIThread.RunJobs();
            Assert.NotSame(custom, dash.CardFlash.Icon);
            Assert.NotSame(deeperCustom, dash.CardDeeperEditor.Icon);
            Assert.NotEqual(2, ((global::Avalonia.Media.Imaging.Bitmap)dash.CardFlash.Icon!).Size.AspectRatio);
        }
        finally { CoreModArt.OverridePathProvider = old; scratch.Delete(true); }
        await Task.CompletedTask;
    });

    [Fact]
    public Task FirstRunPackChoiceRecordsDownloadsThenActivatesOnArrival() => Run(async (shell, svc, server) =>
    {
        var wizard = Wizard(shell);
        wizard.Select(Card(wizard, BuiltInMods.BambiSleepId));
        Next(wizard);   // step 2 -> CommitModChoice

        Assert.Equal(BuiltInMods.BambiSleepId, PendingModChoice.Pending);   // recorded before the bytes land
        Assert.Equal(BuiltInMods.CCPDefaultId, AvApp.Mods!.ActiveModId);
        Assert.True(CoreSettings.Current.ModPickerShown);                    // offer spent at open
        await wizard.ChosenPackDownload!;
        await WaitFor(() => AvApp.Mods.ActiveModId == BuiltInMods.BambiSleepId);   // PackArrived

        Assert.True(svc.IsInstalled("mod-bambi"));
        Assert.Equal(BuiltInMods.BambiSleepId, CoreSettings.Current.ActiveModId);
        Assert.Null(PendingModChoice.Pending);
        Assert.Equal(1, server.PackGets);
        wizard.Close();
    });

    [Fact]
    public Task FirstRunChoiceOnDiskActivatesNow() => Run(async (shell, svc, server) =>
    {
        shell.ActivateChosenMod(BuiltInMods.DronificationId, MainShellWindow.ModChoiceTrigger.Immediate);
        var wizard = Wizard(shell);
        wizard.Select(Card(wizard, BuiltInMods.CCPDefaultId));   // ships in the box
        Next(wizard);

        Assert.Equal(BuiltInMods.CCPDefaultId, AvApp.Mods!.ActiveModId);
        Assert.Null(PendingModChoice.Pending);
        Assert.Equal(0, server.PackGets);
        wizard.Close();
        await Task.CompletedTask;
    });

    [Fact]
    public Task FirstRunOfflineLatchesTheOfferAndRecordsNothing() => Run(async (shell, svc, server) =>
    {
        CoreSettings.Current.OfflineMode = true;
        var wizard = Wizard(shell);
        wizard.Select(Card(wizard, BuiltInMods.BambiSleepId));
        Next(wizard);

        Assert.Equal(1, CoreSettings.Current.ModPickerOfflineOffers);
        Assert.True(CoreSettings.Current.ModPickerShown);
        Assert.Null(PendingModChoice.Pending);
        Assert.Null(wizard.ChosenPackDownload);
        Assert.Equal(BuiltInMods.CCPDefaultId, AvApp.Mods!.ActiveModId);
        wizard.Close();
        await Task.CompletedTask;
    });

    [Fact]
    public Task ReturningUserStartupOpensNoPickerAndFetchesNothing() => Run(async (shell, svc, server) =>
    {
        // Run's profile is a returning user (Welcomed, age accepted, ModPickerShown=false). WPF 6.11.x
        // removed the standalone popup (MainWindow.xaml.cs:587-588), so nothing opens or fetches.
        for (var i = 0; i < 10; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(50); }
        Assert.Empty(shell.OwnedWindows.OfType<ModPickerDialog>());
        Assert.False(CoreSettings.Current.ModPickerShown);
        Assert.Empty(server.Requests);
    });

    [Fact]
    public Task PickerDialogDownloadsShowsProgressAndActivates() => Run(async (shell, svc, server) =>
    {
        // No caller on either head (see ShowIfNeeded); the ported flow is exercised directly.
        var picker = new ModPickerDialog(null);
        _ = picker.ShowDialog(shell);
        var card = picker.FindControl<ItemsControl>("CardsList")!.ItemsSource!.Cast<ModPickerCard>()
            .Single(c => c.PackId == "mod-bambi");
        await WaitFor(() => card.SizeText != "" && picker.FindControl<Button>("BtnDownload")!.IsEnabled);
        var seen = new System.Collections.Generic.List<double>();
        card.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ModPickerCard.Percent)) seen.Add(card.Percent); };
        card.IsSelected = true;

        await picker.BtnDownload_Click();
        await WaitFor(() => AvApp.Mods!.ActiveModId == BuiltInMods.BambiSleepId);

        Assert.Contains(seen, p => p > 0 && p < 100);   // progress shown
        Assert.True(card.IsInstalled);
        Assert.True(svc.IsInstalled("mod-bambi"));
        Assert.Equal(BuiltInMods.BambiSleepId, CoreSettings.Current.ActiveModId);
        Assert.Null(PendingModChoice.Pending);
        Assert.Equal(1, server.PackGets);
        picker.Close();
    });

    [Theory]
    [InlineData("BtnSkip")]
    [InlineData("BtnCloseX")]
    public Task ClosingPickerMidDownloadKeepsTheRequestAndActivatesAfterItCloses(string closeButton) => Run(async (shell, svc, server) =>
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var original = server.Handle;
        server.Handle = async context =>
        {
            if (context.Request.Url!.AbsolutePath.EndsWith(".zip", StringComparison.Ordinal))
                await release.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await original(context);
        };
        var picker = await ReadyPicker(shell);
        var card = PickerCard(picker);
        card.IsSelected = true;
        PressDownload(picker);
        try
        {
            await WaitFor(() => server.PackGets == 1);
            Assert.False(card.IsInstalled);
            Assert.False(picker.FindControl<Button>("BtnDownload")!.IsEnabled);
            Assert.Equal(BuiltInMods.BambiSleepId, PendingModChoice.Pending);
            picker.FindControl<Button>(closeButton)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(picker.IsVisible);
            Assert.False(card.IsInstalled);
        }
        finally { release.TrySetResult(); }

        await WaitFor(() => card.IsInstalled);
        await WaitFor(() => AvApp.Mods!.ActiveModId == BuiltInMods.BambiSleepId);
        Assert.True(svc.IsInstalled("mod-bambi"));
        Assert.True(card.IsInstalled);
        Assert.Null(PendingModChoice.Pending);
        Assert.Equal(1, server.PackGets);
    });

    [Fact]
    public Task FailedPickerDownloadStaysSelectedAndRetriesThroughTheSameButton() => Run(async (shell, svc, server) =>
    {
        var original = server.Handle;
        var corrupt = BuildZip();
        corrupt[^1] ^= 1;   // valid HTTP response, wrong hash: fails promptly after two verification passes
        server.Handle = c => c.Request.Url!.AbsolutePath.EndsWith(".zip", StringComparison.Ordinal)
            ? FakeServer.Send(c, corrupt)
            : original(c);
        var picker = await ReadyPicker(shell);
        var card = PickerCard(picker);
        card.IsSelected = true;
        PressDownload(picker);
        await WaitFor(() => card.State == ModPickerCard.CardState.Failed);

        Assert.True(card.IsSelected);
        Assert.True(card.CanSelect);
        Assert.True(card.StatusOnlyVisible);
        Assert.False(card.ProgressVisible);
        Assert.True(picker.FindControl<Button>("BtnDownload")!.IsEnabled);
        Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("modpicker_btn_download"),
            picker.FindControl<TextBlock>("TxtDownload")!.Text);
        Assert.Equal(BuiltInMods.CCPDefaultId, AvApp.Mods!.ActiveModId);

        server.Handle = original;
        var attempts = server.PackGets;
        PressDownload(picker);
        // PackInstalled marks the card and activates the mod before the RequestPackAsync continuation
        // relabels the button, so wait for the label too.
        var close = ConditioningControlPanel.Localization.Loc.Get("modpicker_btn_close");
        await WaitFor(() => AvApp.Mods.ActiveModId == BuiltInMods.BambiSleepId && card.IsInstalled
            && picker.FindControl<TextBlock>("TxtDownload")!.Text == close);
        Assert.Equal(attempts + 1, server.PackGets);
        Assert.True(card.IsInstalled);
        Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("modpicker_btn_close"),
            picker.FindControl<TextBlock>("TxtDownload")!.Text);
        Assert.Null(PendingModChoice.Pending);
        PressDownload(picker);   // finished: the same button now closes
        Assert.False(picker.IsVisible);
    });

    [Fact]
    public Task UpgraderRestoringAPreselectedPackKeepsTheActiveModAndRecordsNoSwitch() => Run(async (shell, svc, server) =>
    {
        shell.ActivateChosenMod(BuiltInMods.DronificationId, MainShellWindow.ModChoiceTrigger.Immediate);
        var picker = await ReadyPicker(shell, BuiltInMods.DronificationId);
        var cards = picker.FindControl<ItemsControl>("CardsList")!.ItemsSource!.Cast<ModPickerCard>().ToList();
        Assert.True(cards.Single(c => c.ModId == BuiltInMods.DronificationId).IsSelected);
        // Earlier catalogue entry finishes first, but an upgrader's intent is still their active mod.
        cards.Single(c => c.ModId == BuiltInMods.DronificationId).IsSelected = false;
        PickerCard(picker).IsSelected = true;
        PressDownload(picker);
        await WaitFor(() => PickerCard(picker).IsInstalled);
        Assert.True(svc.IsInstalled("mod-bambi"));
        Assert.Equal(BuiltInMods.DronificationId, AvApp.Mods!.ActiveModId);
        Assert.Equal(BuiltInMods.DronificationId, CoreSettings.Current.ActiveModId);
        Assert.Null(PendingModChoice.Pending);
        Assert.Equal(1, server.PackGets);
        picker.Close();
    });

    [Fact]
    public Task ShowIfNeededFollowsTheLiveServiceRules() => Run(async (shell, svc, server) =>
    {
        Assert.True(ModPickerDialog.HasPackService);
        Assert.False(svc.IsFullInstall);

        CoreSettings.Current.ModPickerShown = false;
        server.Handle = c => FakeServer.Send(c, Array.Empty<byte>(), 404);   // manifest gone
        Assert.Null(await svc.FetchManifestAsync());
        Assert.True(svc.ManifestUnavailable);
        var shown = ModPickerDialog.ShowIfNeeded(shell);   // a regression opens a modal: fail, never hang
        await Task.Delay(300);
        Dispatcher.UIThread.RunJobs();
        Assert.True(shown.IsCompleted);
        Assert.False(await shown);   // guard 1: deferred, offer kept
        Assert.False(CoreSettings.Current.ModPickerShown);

        AvApp.ResetReleaseContent();
        Assert.False(ModPickerDialog.HasPackService);
        Assert.False(await ModPickerDialog.ShowIfNeeded(shell));   // no service
        Assert.Empty(shell.OwnedWindows.OfType<ModPickerDialog>());
    });

    // ---- helpers ----

    /// <summary>A real click on Download (its Click handler, not the method); callers wait on the result.</summary>
    private static void PressDownload(ModPickerDialog picker) =>
        picker.FindControl<Button>("BtnDownload")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task<ModPickerDialog> ReadyPicker(MainShellWindow shell, string? preselect = null)
    {
        var picker = new ModPickerDialog(preselect);
        _ = picker.ShowDialog(shell);
        await WaitFor(() => PickerCard(picker).SizeText != "" && picker.FindControl<Button>("BtnDownload")!.IsEnabled);
        return picker;
    }

    private static ModPickerCard PickerCard(ModPickerDialog picker) =>
        picker.FindControl<ItemsControl>("CardsList")!.ItemsSource!.Cast<ModPickerCard>().Single(c => c.PackId == "mod-bambi");

    private static FirstRunWizard Wizard(MainShellWindow shell)
    {
        var wizard = new FirstRunWizard { ShellOwner = shell };
        wizard.Show();
        wizard.FindControl<CheckBox>("ChkAgeConfirm")!.IsChecked = true;
        Next(wizard);   // step 1 -> 2: PrepareModStep
        return wizard;
    }

    private static FirstRunModCard Card(FirstRunWizard w, string modId) =>
        w.FindControl<ItemsControl>("ModCardsList")!.ItemsSource!.Cast<FirstRunModCard>().Single(c => c.ModId == modId);

    private static void Next(FirstRunWizard w) =>
        w.FindControl<Button>("BtnNext")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task<T> Owned<T>(Window owner) where T : Window
    {
        await WaitFor(() => owner.OwnedWindows.OfType<T>().Any());
        return owner.OwnedWindows.OfType<T>().Single();
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        // A hang guard, not a tolerance: it returns on completion. The pack service itself retries a
        // download after 3 s and an install after 5 s, so one transient retry on a loaded runner outlasts 10 s.
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        Assert.True(condition(), "timed out");
    }

    private static byte[] BuildZip()
    {
        var payload = new byte[256 * 1024];
        new Random(7).NextBytes(payload);
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        using (var s = zip.CreateEntry("Resources/sounds/test/clip.mp3", CompressionLevel.NoCompression).Open())
            s.Write(payload);
        return ms.ToArray();
    }

    private static Task Run(Func<MainShellWindow, ReleaseContentService, FakeServer, Task> body, bool withLockdown = false) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Assert.Equal(TestUserDataProfile.Root, CorePaths.UserData);   // never the real profile
        if (Application.Current is null)
            AppBuilder.Configure<AvApp>()
                .WithInterFont()
                .With(ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                .ConfigureFonts(ConditioningControlPanel.Avalonia.Platform.AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var zip = BuildZip();
        var sha = Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant();
        var manifest = System.Text.Encoding.UTF8.GetBytes(
            "{\"packs\":[{\"id\":\"mod-bambi\",\"file\":\"mod-bambi.zip\",\"sizeBytes\":" + zip.Length +
            ",\"sha256\":\"" + sha + "\",\"contentVersion\":1,\"targetRoot\":\"\"}]}");
        using var server = new FakeServer();
        server.Handle = c => c.Request.Url!.AbsolutePath switch
        {
            "/v6.6.0/content-manifest.json" => FakeServer.Send(c, manifest),
            "/v6.6.0/mod-bambi.zip" => FakeServer.Send(c, zip),
            _ => FakeServer.Send(c, Array.Empty<byte>(), 404),
        };
        var handler = new LoopbackOnlyHandler();
        var oldSettings = CoreSettings.ServiceProvider;
        var oldVersion = CoreReleaseContent.AppVersionProvider;
        var mods = new CoreModsSnapshot();
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        CoreReleaseContent.AppVersionProvider = () => "6.6.3";   // cycle v6.6.0
        using var svc = new ReleaseContentService(server.Prefix + "{0}/", handler);
        var oldResources = Application.Current!.Resources.ToDictionary(x => x.Key, x => x.Value);
        var oldLockdown = LockdownService.Current;
        using var lockdown = withLockdown ? new LockdownService() : null;
        if (lockdown != null) LockdownService.Current = lockdown;   // before the shell subscribes
        MainShellWindow? shell = null;
        try
        {
            var s = settings.Current;
            s.InstalledContentPacks.Clear();
            s.OfflineMode = false;
            s.ModPickerShown = false;
            s.ModPickerOfflineOffers = 0;
            s.PendingModActivationId = "";
            s.ActiveModId = BuiltInMods.CCPDefaultId;
            s.Welcomed = true;
            s.HasAcceptedAgeVerification = true;
            // An empty library on a calm launch opens the assets nudge (WPF 7.4.5), whose cards walk the panel to Assets.
            s.WhatMovedCardShown = 1;
            s.AssetsNudgeShown = s.FirstRunAssetsPromptShown = true;
            AvApp.StartMods();
            AvApp.StartReleaseContent(svc);
            shell = new MainShellWindow();
            shell.Show();
            await body(shell, svc, server);
            Assert.Empty(handler.Violations);
        }
        finally
        {
            lockdown?.Deactivate();
            Dispatcher.UIThread.RunJobs();
            foreach (var w in shell?.OwnedWindows.ToList() ?? new()) w.Close();
            shell?.RequestExit();
            Dispatcher.UIThread.RunJobs();
            LockdownService.Current = oldLockdown;
            foreach (var key in Application.Current.Resources.Keys.Where(k => !oldResources.ContainsKey(k)).ToList())
                Application.Current.Resources.Remove(key);   // the palette must not leak into later tests
            foreach (var entry in oldResources) Application.Current.Resources[entry.Key] = entry.Value;   // nor overwrite an earlier value
            settings.SaveImmediate();
            settings.SealForReset();
            CoreSettings.ServiceProvider = oldSettings;
            CoreReleaseContent.AppVersionProvider = oldVersion;
            mods.Dispose();
            CoreReleaseContent.StampProvider = null;
            CoreReleaseContent.PackInfoProvider = null;
            CoreReleaseContent.UiInvoke = null;
            AvApp.ResetReleaseContent();
        }
    });
}
