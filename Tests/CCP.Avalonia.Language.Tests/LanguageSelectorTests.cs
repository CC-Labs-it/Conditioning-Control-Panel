using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace CCP.Avalonia.Language.Tests;

internal static class TestProfile
{
    internal static string DirectoryPath { get; } = Path.Combine(
        Path.GetTempPath(), "ccp-language-tests-" + Guid.NewGuid().ToString("N"));

    [ModuleInitializer]
    internal static void Initialize()
    {
        Directory.CreateDirectory(DirectoryPath);
        Environment.SetEnvironmentVariable("CCP_USERDATA_DIR", DirectoryPath);
        _ = ConditioningControlPanel.CorePaths.UserData;   // installs the SandboxNet guard before any test runs
    }
}

/// <summary>Headless proof for the saved language and the two live selector surfaces.</summary>
public sealed class LanguageSelectorTests
{
    private sealed class CatalogueTestApp : App
    {
        private readonly string _customFolder;
        private readonly string _builtInFolder;

        internal CatalogueTestApp(string customFolder, string builtInFolder)
        {
            _customFolder = customFolder;
            _builtInFolder = builtInFolder;
        }

        protected override string AchievementsPath =>
            System.IO.Path.Combine(TestProfile.DirectoryPath, "achievements.json");

        protected override SessionManager CreateSessionManager() =>
            new(new SessionFileService(_customFolder, _builtInFolder));
    }

    /// <summary>Every offered language ships a strict-JSON file, and every shipped file is offered.</summary>
    [Fact]
    public void EveryLanguageFileParsesStrictlyAndIsOffered()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Localization", "Languages");
        var shipped = Directory.GetFiles(dir, "*.json").Select(Path.GetFileNameWithoutExtension).Order().ToArray();
        var offered = LocalizationManager.AvailableLanguages.Select(l => l.Code).Order().ToArray();
        Assert.Equal(offered, shipped);
        Assert.Contains("it", offered);
        var en = System.Text.Json.JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<string, string>>(
            File.ReadAllText(Path.Combine(dir, "en.json")))!;
        foreach (var code in offered)
        {
            var strings = System.Text.Json.JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<string, string>>(
                File.ReadAllText(Path.Combine(dir, code + ".json")))!;
            Assert.True(strings.Keys.Count(en.ContainsKey) > en.Count / 2, code + ".json covers under half of en.json");
        }
    }

    [Fact]
    public void LanguageSelectorsRestoreAndDesktopExitFlushesPendingState()
    {
        var previousLanguage = LocalizationManager.Instance.CurrentLanguage;
        var settingsPath = Path.Combine(TestProfile.DirectoryPath, "settings.json");
        var settingsBeforeStartup = SeedProfile(settingsPath);
        var settingsWriteBeforeStartup = File.GetLastWriteTimeUtc(settingsPath);
        var catalogue = CreateSessionCatalogue();
        try
        {
            AvaloniaTestDispatcher.Run(() =>
            {
                var (shell, lifetime) = StartApp(catalogue.CustomFolder, catalogue.BuiltInFolder);

            try
        {
            Assert.Equal("2021-01-01", CoreSettings.Current.InstallDate);
            Assert.Equal(CoreReleaseContent.AppVersion, CoreSettings.Current.LastSeenVersion);
            Assert.Equal("ja", LocalizationManager.Instance.CurrentLanguage);
            Assert.Equal("ja", SelectedCode(Pill(shell)));
            Assert.Equal("ja", SelectedCode(General(shell)));

            var presets = Assert.IsType<PresetsTabView>(shell.FindControl<PresetsTabView>("PresetsTab"));
            var rows = presets.FindControl<StackPanel>("SessionRackPanel")!.Children.OfType<Border>().ToArray();
            Assert.Equal(3, rows.Length);   // the locked session is listed too, as WPF (audit #1318)
            var builtIn = Assert.Single(rows, row => (row.Tag as Session)?.Id == "language_builtin");
            var builtInSession = Assert.IsType<Session>(builtIn.Tag);
            Assert.Equal(SessionSource.BuiltIn, builtInSession.Source);
            Assert.Equal(Path.Combine(catalogue.BuiltInFolder, "language_builtin.session.json"),
                builtInSession.SourceFilePath);
            var customRow = Assert.Single(rows, row => (row.Tag as Session)?.Id == "language_custom");
            var custom = Assert.IsType<Session>(customRow.Tag);
            Assert.Equal(SessionSource.Custom, custom.Source);
            Assert.Equal(Path.Combine(catalogue.CustomFolder, "language_custom.session.json"),
                custom.SourceFilePath);
            Assert.Equal("Language Custom", custom.Name);
            Assert.True(custom.IsAvailable);
            Assert.Contains(rows, row => (row.Tag as Session)?.Id == "language_unavailable");

            // Navigate through the real shell door before exercising the row's keyboard path.
            // (the Studio row, then its Presets pill: the rail entries left with cd426fe36).
            shell.FindControl<Button>("DoorStudio")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            global::Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(shell).OfType<Button>()
                .First(b => b.Name == "NavPill_presets").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            // Arriving on the tab repaints the rack (WPF OnPresetsTabVisibilityChanged), so take the fresh row.
            customRow = presets.FindControl<StackPanel>("SessionRackPanel")!.Children.OfType<Border>()
                .Single(row => (row.Tag as Session)?.Id == "language_custom");
            customRow.Focus();
            shell.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("🧭 Language Custom", presets.FindControl<TextBlock>("TxtDetailTitle")!.Text);
            Assert.StartsWith("Raw language description" + "\n\n",
                presets.FindControl<TextBlock>("TxtSessionDescription")!.Text);
            Assert.Equal(Loc.GetF("label_0_minutes", 23),
                presets.FindControl<TextBlock>("TxtSessionDuration")!.Text);
            Assert.Equal(custom.GetDifficultyText(),
                presets.FindControl<TextBlock>("TxtSessionDifficulty")!.Text);

            WaitForDebouncedSave(); // A startup save must not hide behind the first user edit.
            Assert.Equal(settingsBeforeStartup, File.ReadAllText(settingsPath));
            Assert.Equal(settingsWriteBeforeStartup, File.GetLastWriteTimeUtc(settingsPath));

            // This is the real desktop/provider path: the mounted chip writes the actual settings
            // file, and a newly constructed view restores the validated token without another app
            // lifetime or a second profile.
            var sourceChips = presets.FindControl<StackPanel>("RackSourceChips")!
                .Children.OfType<ToggleButton>().ToArray();
            var yours = sourceChips.Single(chip => (string)chip.Tag! == "yours");
            Click(shell, yours);
            Assert.Equal("yours", CoreSettings.Current.SessionRackSourceFilter);
            WaitForPersistedSetting(settingsPath, "SessionRackSourceFilter", "yours");
            Assert.Equal("yours", new SettingsService().Current.SessionRackSourceFilter);

            var sort = presets.FindControl<ComboBox>("CmbRackSort")!;
            sort.SelectedItem = sort.Items.OfType<ComboBoxItem>()
                .Single(item => (item.Tag as string) == "xp");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("xp", RackSortTag(sort));
            WaitForPersistedSetting(settingsPath, "SessionRackSort", "xp");
            Assert.Equal("xp", new SettingsService().Current.SessionRackSort);

            // Search and difficulty are deliberately transient. Type through the mounted control,
            // then hide the selected medium row before constructing a fresh view.
            var search = presets.FindControl<TextBox>("TxtRackSearch")!;
            search.Focus();
            shell.KeyTextInput("language");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("language", search.Text);
            var medium = presets.FindControl<StackPanel>("RackDifficultyChips")!
                .Children.OfType<ToggleButton>()
                .Single(dot => (SessionDifficulty)dot.Tag! == SessionDifficulty.Medium);
            Click(shell, medium);
            Assert.False(medium.IsChecked == true);

            var restoredView = new PresetsTabView();
            var restoredSources = restoredView.FindControl<StackPanel>("RackSourceChips")!
                .Children.OfType<ToggleButton>().ToArray();
            Assert.Single(restoredSources, chip => (string)chip.Tag! == "yours" && chip.IsChecked == true);
            Assert.All(restoredSources.Where(chip => (string)chip.Tag! != "yours"),
                chip => Assert.False(chip.IsChecked == true));
            Assert.Equal("xp", RackSortTag(restoredView.FindControl<ComboBox>("CmbRackSort")!));
            Assert.True(string.IsNullOrEmpty(restoredView.FindControl<TextBox>("TxtRackSearch")!.Text));
            Assert.All(restoredView.FindControl<StackPanel>("RackDifficultyChips")!
                .Children.OfType<ToggleButton>(), dot => Assert.True(dot.IsChecked == true));

            // Leave the profile in its original state for the remainder of this lifecycle test.
            sort.SelectedItem = sort.Items.OfType<ComboBoxItem>()
                .Single(item => (item.Tag as string) == "recent");
            Dispatcher.UIThread.RunJobs();
            WaitForPersistedSetting(settingsPath, "SessionRackSort", "recent");
            var all = sourceChips.Single(chip => (string)chip.Tag! == "all");
            Click(shell, all);
            Assert.Equal("all", CoreSettings.Current.SessionRackSourceFilter);
            Assert.True(all.IsChecked == true, "the All source chip did not stay selected after the click");
            Assert.All(sourceChips.Where(chip => !ReferenceEquals(chip, all)),
                chip => Assert.False(chip.IsChecked == true));
            WaitForPersistedSetting(settingsPath, "SessionRackSourceFilter", "all");
            Assert.Equal("all", new SettingsService().Current.SessionRackSourceFilter);

            Select(Pill(shell), "fr");

            Assert.Equal("fr", CoreSettings.Current.Language);
            Assert.Equal("fr", LocalizationManager.Instance.CurrentLanguage);
            Assert.Equal("fr", SelectedCode(General(shell)));
            Assert.Equal("🧭 Language Custom", presets.FindControl<TextBlock>("TxtDetailTitle")!.Text);
            Assert.StartsWith("Raw language description" + "\n\n",
                presets.FindControl<TextBlock>("TxtSessionDescription")!.Text);
            Assert.Equal(custom.GetDifficultyText(),
                presets.FindControl<TextBlock>("TxtSessionDifficulty")!.Text);
            Assert.Equal(Loc.Get("msg_restart_to_apply"),
                shell.FindControl<TextBlock>("TxtBannerSecondary")?.Text);
            Assert.True(shell.FindControl<TextBlock>("TxtBannerSecondary")?.Opacity > 0);
            WaitForPersistedSetting(settingsPath, "Language", "fr");
            Assert.Equal("fr", new SettingsService().Current.Language);

            // Italian is offered like the other languages, and a key it.json lacks falls back to English.
            Select(Pill(shell), "it");
            Assert.Equal("it", CoreSettings.Current.Language);
            WaitForPersistedSetting(settingsPath, "Language", "it");
            Assert.Equal("it", LocalizationManager.Instance.CurrentLanguage);
            Assert.Equal("it", SelectedCode(General(shell)));
            Assert.NotEqual(LocalizationManager.Instance.GetEnglish("msg_restart_to_apply"), Loc.Get("msg_restart_to_apply"));
            Assert.Equal(LocalizationManager.Instance.GetEnglish("programs_photo_not_local"), Loc.Get("programs_photo_not_local"));

            Select(General(shell), "de");

            Assert.Equal("de", CoreSettings.Current.Language);
            Assert.Equal("de", LocalizationManager.Instance.CurrentLanguage);
            Assert.Equal("de", SelectedCode(Pill(shell)));
            WaitForPersistedSetting(settingsPath, "Language", "de");
            Assert.Equal("de", new SettingsService().Current.Language);
            Assert.False(RoadmapExists());
            DisposeRoadmapIfCreated();
            Assert.False(RoadmapExists());

            var roadmap = ExistingRoadmap();
            // The shell's one roadmap must pop RoadmapStepPopup on completion (WPF MainWindow.xaml.cs:507).
            var stepCompleted = (Delegate?)typeof(RoadmapService)
                .GetField("StepCompleted", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(roadmap);
            Assert.Contains(stepCompleted?.GetInvocationList() ?? Array.Empty<Delegate>(),
                d => d.Method.Name == "OnRoadmapStepCompleted" && d.Method.DeclaringType == typeof(MainShellWindow));
            roadmap.StartStep("t1_step1");
            Assert.NotNull(roadmap.GetStepProgress("t1_step1")?.StartedAt);

            var uiThread = Environment.CurrentManagedThreadId;
            var postedThread = 0;
            using var posted = new ManualResetEventSlim();
            var postThread = new Thread(() => CoreDispatch.Post(() =>
            {
                postedThread = Environment.CurrentManagedThreadId;
                posted.Set();
            })) { IsBackground = true };
            postThread.Start();
            Assert.True(postThread.Join(TimeSpan.FromSeconds(5)));
            Dispatcher.UIThread.RunJobs();
            Assert.True(posted.IsSet);
            Assert.Equal(uiThread, postedThread);

            var inlineThread = 0;
            CoreDispatch.Post(() => inlineThread = Environment.CurrentManagedThreadId);
            Assert.Equal(uiThread, inlineThread);

            // Leave the UI dispatcher unpumped. The worker must time out on its own; only then do
            // we pump the queue and prove the canceled callback does not execute late.
            var lateCallback = 0;
            (bool Completed, int? Result) invocation = default;
            var invokeThread = new Thread(() => invocation = CoreDispatch.Invoke(() =>
            {
                Interlocked.Exchange(ref lateCallback, 1);
                return 42;
            }, TimeSpan.FromMilliseconds(50))) { IsBackground = true };
            invokeThread.Start();
            Assert.True(invokeThread.Join(TimeSpan.FromSeconds(5)));
            Assert.False(invocation.Completed);
            Dispatcher.UIThread.RunJobs();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, Volatile.Read(ref lateCallback));

            // This callback really starts, outlives the bounded Invoke wait, and faults only after
            // the invoking worker has returned. The continuation in the provider observes that
            // late fault; the entry/fault gates make this an executable proof of the timing.
            using var callbackEntered = new ManualResetEventSlim();
            using var invokeReturned = new ManualResetEventSlim();
            using var releaseFault = new ManualResetEventSlim();
            var callbackExecuted = 0;
            var callbackFaulted = 0;
            var releasedAfterReturn = false;
            var coordinatorSawEntry = false;
            var coordinatorSawReturn = false;
            (bool Completed, int? Result) faultInvocation = default;
            var faultThread = new Thread(() =>
            {
                faultInvocation = CoreDispatch.Invoke<int>(() =>
                {
                    Interlocked.Exchange(ref callbackExecuted, 1);
                    callbackEntered.Set();
                    releasedAfterReturn = releaseFault.Wait(TimeSpan.FromSeconds(10))
                        && invokeReturned.IsSet;
                    Interlocked.Exchange(ref callbackFaulted, 1);
                    throw new InvalidOperationException("dispatcher probe");
                }, TimeSpan.FromSeconds(2));
                invokeReturned.Set();
            }) { IsBackground = true };
            var releaseFaultThread = new Thread(() =>
            {
                coordinatorSawEntry = callbackEntered.Wait(TimeSpan.FromSeconds(10));
                coordinatorSawReturn = invokeReturned.Wait(TimeSpan.FromSeconds(10));
                releaseFault.Set();
            }) { IsBackground = true };
            faultThread.Start();
            releaseFaultThread.Start();
            Assert.True(SpinWait.SpinUntil(() =>
            {
                Dispatcher.UIThread.RunJobs();
                return callbackEntered.IsSet;
            }, TimeSpan.FromSeconds(5)));
            Assert.True(faultThread.Join(TimeSpan.FromSeconds(5)));
            Assert.True(releaseFaultThread.Join(TimeSpan.FromSeconds(5)));
            Assert.True(callbackEntered.IsSet);
            Assert.True(invokeReturned.IsSet);
            Assert.True(coordinatorSawEntry, "Coordinator did not observe callback entry");
            Assert.True(coordinatorSawReturn, "Coordinator did not observe Invoke returning");
            Assert.True(releasedAfterReturn, "Callback faulted before release after Invoke returned");
            Assert.Equal(1, Volatile.Read(ref callbackExecuted));
            Assert.Equal(1, Volatile.Read(ref callbackFaulted));
            Assert.False(faultInvocation.Completed);

            Assert.NotNull(App.Settings);
            var settingsService = App.Settings!;
            Assert.Equal(500, settingsService.SaveDebounceDueTimeMilliseconds);
            var originalSaveDebounceDueTimeMilliseconds = settingsService.SaveDebounceDueTimeMilliseconds;
            try
            {
                // Queue work from a background caller, then perform the final mutation immediately
                // before actual application exit. Hold the real timer past its normal due time so
                // the file must still contain the old value until the Exit handler's SaveImmediate.
                var queuedBeforeExit = 0;
                var queuedPostThread = new Thread(() => CoreDispatch.Post(() =>
                    Interlocked.Exchange(ref queuedBeforeExit, 1))) { IsBackground = true };
                queuedPostThread.Start();
                Assert.True(queuedPostThread.Join(TimeSpan.FromSeconds(5)));
                var diskBeforeExit = File.ReadAllText(settingsPath);
                CoreSettings.Current.Language = "fr";
                CoreSettings.Current.SuppressPerkNotifications = true;
                settingsService.SaveDebounceDueTimeMilliseconds = Timeout.Infinite;
                CoreSettings.Save();
                Assert.Equal(diskBeforeExit, File.ReadAllText(settingsPath));
                Thread.Sleep(650); // Beyond the production 500ms due time, without pumping the UI queue.
                Assert.Equal(diskBeforeExit, File.ReadAllText(settingsPath));
                var achievementsPath = Path.Combine(TestProfile.DirectoryPath, "achievements.json");
                var achievements = Assert.IsType<AchievementEngine>(typeof(App)
                    .GetProperty("Achievements", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null));
                Assert.False(achievements.IsDirty);
                Assert.Empty(achievements.Progress.UnlockedAchievements);
                Assert.False(File.Exists(achievementsPath)); // idle startup must not create the file
                var expectedProgress = System.Text.Json.JsonSerializer.Serialize(achievements.Progress);
                lifetime.Shutdown();
                // WPF AchievementService.cs:947-954 always flushes on exit, even a clean idle profile.
                Assert.True(File.Exists(achievementsPath));
                var savedProgress = Assert.IsType<AchievementProgress>(
                    System.Text.Json.JsonSerializer.Deserialize<AchievementProgress>(File.ReadAllText(achievementsPath)));
                Assert.Equal(expectedProgress, System.Text.Json.JsonSerializer.Serialize(savedProgress));
                var reloaded = new SettingsService();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(0, Volatile.Read(ref queuedBeforeExit));

                Assert.Equal("fr", reloaded.Current.Language);
                Assert.True(reloaded.Current.SuppressPerkNotifications);
                using var roadmapReload = new RoadmapService();
                Assert.NotNull(roadmapReload.GetStepProgress("t1_step1")?.StartedAt);

                var afterExit = 0;
                CoreDispatch.Post(() => Interlocked.Exchange(ref afterExit, 1));
                var afterExitInvoke = CoreDispatch.Invoke(() => 7, TimeSpan.FromMilliseconds(50));
                Assert.False(afterExitInvoke.Completed);
                Assert.Equal(0, Volatile.Read(ref afterExit));
            }
            finally
            {
                settingsService.SaveDebounceDueTimeMilliseconds = originalSaveDebounceDueTimeMilliseconds;
            }
        }
        finally
        {
            try { shell.Close(); } catch { }
            try { Dispatcher.UIThread.RunJobs(); } catch { }
            LocalizationManager.Instance.SetLanguage(previousLanguage);
            Dispatcher.UIThread.RunJobs();
            CoreSettings.ServiceProvider = null;
            CoreDispatch.PostProvider = null;
                CoreDispatch.InvokeProvider = null;
            }
            });
        }
        finally
        {
            if (Directory.Exists(catalogue.Root))
                Directory.Delete(catalogue.Root, recursive: true);
        }
    }

    private static ComboBox Pill(MainShellWindow shell) =>
        shell.FindControl<ComboBox>("CmbLanguagePill")!;

    private static ComboBox General(MainShellWindow shell) =>
        shell.FindControl<AppSettingsTabView>("AppSettingsTab")!
            .FindControl<GeneralSettingsSection>("SectionGeneral")!
            .FindControl<ComboBox>("CmbLanguageSetting")!;

    private static string? SelectedCode(ComboBox combo) =>
        (combo.SelectedItem as ComboBoxItem)?.Tag as string;

    private static string? RackSortTag(ComboBox combo) =>
        (combo.SelectedItem as ComboBoxItem)?.Tag as string;

    private static void Select(ComboBox combo, string code)
    {
        combo.SelectedItem = combo.Items.OfType<ComboBoxItem>()
            .Single(item => (item.Tag as string) == code);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Click(TopLevel host, Control target)
    {
        var point = target.TranslatePoint(
            new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), host);
        Assert.True(point.HasValue, "could not translate control into host");
        host.MouseMove(point!.Value, RawInputModifiers.None);
        host.MouseDown(point.Value, MouseButton.Left, RawInputModifiers.None);
        host.MouseUp(point.Value, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    private static void WaitForDebouncedSave()
    {
        Thread.Sleep(650);
        Dispatcher.UIThread.RunJobs();
    }

    private static void WaitForPersistedSetting(string settingsPath, string property, string expected)
    {
        var stopwatch = Stopwatch.StartNew();
        var actual = ReadSetting(settingsPath, property);
        while (!string.Equals(actual, expected, StringComparison.Ordinal)
            && stopwatch.Elapsed < TimeSpan.FromSeconds(5))
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(25);
            actual = ReadSetting(settingsPath, property);
        }

        Assert.True(string.Equals(actual, expected, StringComparison.Ordinal),
            $"Timed out waiting for {property}={expected}; last disk value was {actual} after {stopwatch.Elapsed.TotalMilliseconds:0}ms");
    }

    private static string ReadSetting(string settingsPath, string property)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(settingsPath));
            if (!document.RootElement.TryGetProperty(property, out var value)) return "<missing>";
            return value.ValueKind == System.Text.Json.JsonValueKind.String
                ? value.GetString() ?? "<null>"
                : value.ToString();
        }
        catch (Exception ex)
        {
            return $"<error:{ex.GetType().Name}>";
        }
    }

    private static string SeedProfile(string settingsPath)
    {
        var settings = new SettingsService();
        settings.Current.Language = "ja";
        settings.Current.SessionRackSourceFilter = "all";
        settings.Current.Welcomed = true;
        // A returning profile accepted the age gate. WPF App.xaml.cs:3412-3414 (the ladder's "age-gate" modal
        // here) asks a Welcomed-but-unaccepted install: left unset, the gate came up mid-test once the ladder
        // pumped and its default Cancel shut the app down under the Enter press. Accepted, WPF boots to the
        // launcher unless Skip to panel is ticked (LauncherBoot.Decide); this test drives the panel.
        settings.Current.HasAcceptedAgeVerification = true;
        settings.Current.LauncherSkipToPanel = true;
        // This is a returning profile, so the one-time install-date repair has already run.
        settings.Current.InstallDate = "2021-01-01";
        // A returning profile has also run the one-time asset rescue: WPF App.xaml.cs:2725 MigrateAssetsToUserFolder
        // (Platform/LegacyAssetMigration on Windows, lane z29) sets this flag and saves once on a profile that never ran it.
        settings.Current.HasMigratedAssetsToUserFolder = true;
        // A current-version profile has no upgrade bookkeeping (WPF MainWindow.Marquee.cs:311-325).
        // Versionless startup is separately exercised by FeatureIntroUpgradeTests.
        var version = typeof(App).Assembly.GetName().Version!; // the provider is seeded only by StartApp
        settings.Current.LastSeenVersion = $"{version.Major}.{version.Minor}.{version.Build}";
        // Returning profile: first-run demo seeding legitimately saves this flag, as WPF does.
        settings.Current.HasSeededDeeperDemos = true;
        // An upgrader's launch seeds the awareness deny groups and migrates intensity once, then saves,
        // as WPF App.xaml.cs:3125 does (restack b231, #4762); a returning profile has both done.
        ConditioningControlPanel.Services.Awareness.AwarenessPrivacyRules.EnsureSeeded(settings.Current);
        ConditioningControlPanel.Services.Awareness.AwarenessIntensityMigration.EnsureMigrated(settings.Current);
        // The Dashboard's launch cards spend their seen-flag (a real save) when they open, like WPF;
        // spent here so the no-startup-save assertion keeps measuring startup itself.
        settings.Current.SeenFeatureIntros.AddRange(new[] { "daily-free", "one-account" });
        // Likewise the upgrade-only What moved card spends its flag when it opens (sync6-nav-search).
        settings.Current.WhatMovedCardShown = 1;
        // Likewise the assets nudge (WPF MainWindow.xaml.cs:621, offered at launch on an upgrade with an empty library)
        // spends AssetsNudgeShown when its cards open (WPF MainWindow.AssetsNudge.cs:41-48) and walks to Library.
        settings.Current.AssetsNudgeShown = true;
        // And the neon icons hint, offered at the first launch after the update (MainShellWindow.NeonNudge.cs).
        settings.Current.NeonIconsNudgeShown = true;
        // The first Presets visit speaks her one-shot tutorial bark and latches it (a real save, WPF CommitFire).
        settings.Current.MarkBarkFired("tut_presets");
        // A returning profile has had its one-shot launch migrations (a real save, WPF App.xaml.cs:2612-2624, 2787).
        App.RunLaunchMigrations(settings, Path.Combine(TestProfile.DirectoryPath, "assets"), TestProfile.DirectoryPath);
        // A v2 profile with no perk gets its bundle perk saved at companion start (WPF CompanionService ctor :140).
        settings.Current.CompanionPerk = ConditioningControlPanel.Models.CompanionDefinition.GetById(
            (ConditioningControlPanel.Models.CompanionId)settings.Current.ActiveCompanionId).BonusType;
        // Opening Presets notes it in the dashboard's RECENT rail (a real save, WPF NoteDestinationOpened);
        // already at the head here, so the visit below is not a write.
        settings.Current.RailRecent.Add("tab.presets");
        // Opening a section page remembers its last tab (a real save, WPF SyncSectionChrome); already so.
        settings.Current.NavLastTabBySection = "{\"studio\":\"presets\"}";
        // Launch marks today active for the season stats and raises their peak streak
        // (a real save, WPF SeasonRecapService.cs:146-165); already so for this profile.
        ConditioningControlPanel.Services.SeasonActivity.MarkActiveToday(settings.Current, DateTime.UtcNow);
        ConditioningControlPanel.Services.SeasonActivity.TrackStreakPeak(settings.Current, 1);
        // A shown tube greets 2 s after open and saves LastSeenUtc (always now) plus the AppOpened bark's
        // rotation on every launch (WPF AvatarTubeWindow.Speech.cs:2581-2590), so no seed can make that
        // launch write-free. This profile has dismissed her (#888); TubeGreetingBubbleTests owns the greeting.
        settings.Current.AvatarEnabled = false;
        settings.SaveImmediate();
        return File.ReadAllText(settingsPath);
    }

    private static (string Root, string CustomFolder, string BuiltInFolder) CreateSessionCatalogue()
    {
        var root = Path.Combine(TestProfile.DirectoryPath, "session-catalogue-" + Guid.NewGuid().ToString("N"));
        var customFolder = Path.Combine(root, "custom");
        var builtInFolder = Path.Combine(root, "built-in");
        Directory.CreateDirectory(customFolder);
        Directory.CreateDirectory(builtInFolder);
        var service = new SessionFileService(customFolder, builtInFolder);
        service.ExportSession(new SessionDefinition
        {
            Id = "language_builtin",
            Name = "Language Built In",
            Icon = "🧪",
            Description = "Built-in language fixture",
            DurationMinutes = 11,
            IsAvailable = true
        }, Path.Combine(builtInFolder, "language_builtin.session.json"));
        service.ExportSession(new SessionDefinition
        {
            Id = "language_custom",
            Name = "Language Custom",
            Icon = "🧭",
            Description = "Raw language description",
            DurationMinutes = 23,
            Difficulty = SessionDifficulty.Medium,
            BonusXP = 123,
            IsAvailable = true
        }, Path.Combine(customFolder, "language_custom.session.json"));
        service.ExportSession(new SessionDefinition
        {
            Id = "language_unavailable",
            Name = "Unavailable Language Fixture",
            IsAvailable = false
        }, Path.Combine(customFolder, "language_unavailable.session.json"));
        return (root, customFolder, builtInFolder);
    }

    private static (MainShellWindow Shell, ClassicDesktopStyleApplicationLifetime Lifetime) StartApp(
        string customFolder, string builtInFolder)
    {
        var lifetime = new ClassicDesktopStyleApplicationLifetime
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown,
        };

        AppBuilder.Configure<CatalogueTestApp>(() => new CatalogueTestApp(customFolder, builtInFolder))
            .WithInterFont()
            .With(ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
            .ConfigureFonts(ConditioningControlPanel.Avalonia.Platform.AppFonts.Register)
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithLifetime(lifetime);
        var app = Assert.IsType<CatalogueTestApp>(Application.Current);
        Assert.True(app.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime,
            $"lifetime={app.ApplicationLifetime?.GetType().FullName}");
        Assert.NotNull(App.Settings);
        Assert.True(AvaloniaTestDispatcher.IsDispatcherThread, "Avalonia setup did not stay on the test dispatcher");
        if (OperatingSystem.IsWindows())
            Assert.Equal(ApartmentState.STA, Thread.CurrentThread.GetApartmentState());

        var shell = Assert.IsType<MainShellWindow>(lifetime.MainWindow);
        shell.Show();
        Dispatcher.UIThread.RunJobs();
        return (shell, lifetime);
    }

    private static bool RoadmapExists() =>
        typeof(MainShellWindow)
            .GetField("_roadmap", BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null) is not null;

    private static void DisposeRoadmapIfCreated() =>
        typeof(MainShellWindow)
            .GetMethod("DisposeRoadmapIfCreated", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, null);

    private static RoadmapService ExistingRoadmap() =>
        (RoadmapService)typeof(MainShellWindow)
            .GetProperty("Roadmap", BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null)!;
}
