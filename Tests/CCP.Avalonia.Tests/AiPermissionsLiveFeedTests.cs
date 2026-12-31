using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Models.CommandData;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.AIService;
using ConditioningControlPanel.Services.Commands;
using Mode = ConditioningControlPanel.Views.Controls.Companion.CompanionProviderMode;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class AiPermissionsLiveFeedTests
{
    [Fact]
    public Task RealCommandUpdatesTheBoundCollectionAndWorkerLinesReachTheUi() => Run(async service =>
    {
        var previousSink = AiCommandService.LiveActionSink;
        var previousFlash = FlashImageCommand.Surface;
        var previousLab = CoreAccount.HasLabAccessProvider;
        Window? window = null;
        try
        {
            CompanionEffects.Seed();
            Assert.NotNull(AiCommandService.LiveActionSink);
            service.Current.AiChatEnabled = true;
            service.Current.CompanionPrompt.AiProvider = AiProviderType.Local;
            service.Current.CompanionPrompt.AllowAiToControlEffects = true;
            service.Current.CompanionPrompt.AllowAiFlash = true;
            CoreAccount.HasLabAccessProvider = () => true;
            var drawer = new EngineRoomDrawer();
            var vm = (EngineRoomVm)drawer.DataContext!;
            var feed = Assert.IsType<ObservableCollection<string>>(vm.LiveActions);
            feed.Clear();
            vm.IsExpanded = true;
            window = new Window { Width = 900, Height = 600, Content = drawer };
            window.Show();
            FlashImageCommand.Surface = (_, _, _) => true;
            new AiCommandService().ExecuteCommand(new AiCommandData {
                Command = AICommandType.flash_image, Data = new FlashImage(3, 4, 100, 100) });
            Assert.Contains("Flash · 3 images for 4s", Assert.Single(feed));
            await Task.Run(() => AiCommandService.LiveActionSink!("⛔ Follow-up flash_image blocked"));
            Dispatcher.UIThread.RunJobs();
            Assert.Same(feed, vm.LiveActions);
            Assert.Equal(2, feed.Count);
            Assert.EndsWith("Follow-up flash_image blocked", feed.Last());
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, drawer.FindControl<ItemsControl>("LiveActionsFeed")!.Items.Count);
            feed.Clear();
        }
        finally
        {
            window?.Close();
            AiCommandService.LiveActionSink = previousSink;
            FlashImageCommand.Surface = previousFlash;
            CoreAccount.HasLabAccessProvider = previousLab;
        }
    });

    [Fact]
    public Task ProviderPicksShowLocalFeedAndClearOldEntriesForCloudAndOff() => Run(_ =>
    {
        var drawer = new EngineRoomDrawer();
        var vm = (EngineRoomVm)drawer.DataContext!;
        vm.Provider = Mode.LocalOllama;
        Assert.True(vm.ShowLiveActions);
        var feed = Assert.IsType<ObservableCollection<string>>(vm.LiveActions);
        feed.Add("test local action");
        vm.Provider = Mode.Custom;
        Assert.True(vm.ShowLiveActions);
        Assert.Single(feed);
        vm.Provider = Mode.Cloud;
        Assert.False(vm.ShowLiveActions);
        Assert.Empty(feed);
        vm.Provider = Mode.LocalOllama;
        feed.Add("second local action");
        vm.Provider = Mode.Off;
        Assert.False(vm.ShowLiveActions);
        Assert.Empty(feed);
        return Task.CompletedTask;
    });

    [Fact]
    public Task TurningMemoryOffAlsoDeletesLegacyLocalHistory() => Run(_ =>
    {
        Assert.Equal(TestUserDataProfile.Root, CorePaths.UserData);
        var history = Path.Combine(CorePaths.UserData, "local_chat_history.json");
        var previous = File.Exists(history) ? File.ReadAllBytes(history) : null;
        var oldAi = App.Ai;
        try
        {
            File.WriteAllText(history, "[]");
            App.Ai = new AiServiceStrategy();
            CoreSettings.Current.CompanionPrompt.ChatMemoryEnabled = true;
            var permissions = new AiPermissionsGrid();
            permissions.FindControl<CheckBox>("ChkChatMemoryEnabled")!.IsChecked = false;
            Assert.False(CoreSettings.Current.CompanionPrompt.ChatMemoryEnabled);
            Assert.False(File.Exists(history));
        }
        finally
        {
            App.Ai = oldAi;
            if (previous is null) File.Delete(history); else File.WriteAllBytes(history, previous);
        }
        return Task.CompletedTask;
    });

    /// <summary>WPF AiPermissionsGrid.xaml.cs:53 / MainWindow.UiUpdates.cs:951: a mid-session upgrade or a
    /// re-show repaints the lock band; Loaded alone left it locked for the rest of the session.</summary>
    [Fact]
    public Task LockBandFollowsTierChangesAndReShowWithoutReload() => Run(_ =>
    {
        var (oldGet, oldSet) = (CoreSecrets.RetrieveProvider, CoreSecrets.StoreProvider);
        CoreSecrets.RetrieveProvider = _ => null;
        CoreSecrets.StoreProvider = (_, _) => { };
        Window? window = null;
        try
        {
            Assert.True(ConditioningControlPanel.Avalonia.Platform.AccountSeed.Seed(p => new ProviderSubscription(p, () => new AppSettings())));
            var lab = false;
            CoreAccount.HasLabAccessProvider = () => lab;
            var grid = new AiPermissionsGrid();
            window = new Window { Width = 900, Height = 700, Content = grid };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var band = grid.FindControl<Grid>("EffectsLockBand")!;
            Assert.True(band.IsVisible);

            lab = true;   // signed in / upgraded: the provider says so
            ConditioningControlPanel.Avalonia.Platform.AccountSeed.Patreon!.NotifyEntitlementRaised(PatreonTier.Level2);
            Dispatcher.UIThread.RunJobs();
            Assert.False(band.IsVisible);

            lab = false;  // lapsed while hidden: becoming visible repaints
            grid.IsVisible = false;
            grid.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(band.IsVisible);
        }
        finally
        {
            window?.Close();
            CoreSecrets.RetrieveProvider = oldGet;
            CoreSecrets.StoreProvider = oldSet;
            ConditioningControlPanel.Avalonia.Platform.AccountSeed.Seed(p => new ProviderSubscription(p, () => new AppSettings()));
            CoreAccount.IsLoggedInProvider = CoreAccount.HasPremiumAccessProvider = CoreAccount.HasLabAccessProvider = CoreAccount.IsWhitelistedProvider = null;
            CoreAccount.DisplayNameProvider = null;
            CoreAccount.ChangeDisplayNameProvider = null;
            CoreAccount.DeleteAccountProvider = null;
            CoreEntitlement.HasPremiumProvider = CoreEntitlement.HasLabProvider = null;
            CoreProgram.HasPremiumProvider = null;
        }
        return Task.CompletedTask;
    });

    // WPF MainWindow.UiUpdates.cs:915-928. A provider event must repaint both verdicts,
    // preserve the stored choice, and leave per-effect permissions intact.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public Task EffectiveEffectsChoiceFollowsLiveTierWithoutSaving(bool savedChoice, bool subscribeStar) => Run(_ =>
    {
        WithFakeSubscriptions((patreon, substar) =>
        {
            var lab = true;
            CoreAccount.HasLabAccessProvider = () => lab;
            var prompt = CoreSettings.Current.CompanionPrompt;
            var (oldEffects, oldFlash) = (prompt.AllowAiToControlEffects, prompt.AllowAiFlash);
            Window? window = null;
            try
            {
                prompt.AllowAiToControlEffects = savedChoice;
                prompt.AllowAiFlash = true;
                var grid = new AiPermissionsGrid();
                window = new Window { Content = grid };
                window.Show();
                foreach (var allowed in new[] { false, true, false, true })
                {
                    lab = allowed;
                    (subscribeStar ? substar : patreon).NotifyEntitlementRaised(
                        allowed ? PatreonTier.Level2 : PatreonTier.None);
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(savedChoice && allowed, grid.FindControl<CheckBox>("ChkCapEffects")!.IsChecked);
                    Assert.Equal(savedChoice && allowed, grid.FindControl<Border>("EffectPermsPanel")!.IsVisible);
                    Assert.Equal(savedChoice, prompt.AllowAiToControlEffects);
                    Assert.True(prompt.AllowAiFlash);
                }
            }
            finally
            {
                try { window?.Close(); }
                finally { (prompt.AllowAiToControlEffects, prompt.AllowAiFlash) = (oldEffects, oldFlash); }
            }
        });
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task TierTheoryRestoresPermissionsBeforeSavingProfile(bool flash) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Assert.Equal(TestUserDataProfile.Root, CorePaths.UserData);
        var baseline = new SettingsService();
        baseline.Current.CompanionPrompt.AllowAiToControlEffects = false;
        baseline.Current.CompanionPrompt.AllowAiFlash = false;
        baseline.SaveImmediate();

        await EffectiveEffectsChoiceFollowsLiveTierWithoutSaving(true, false);

        var reloaded = new SettingsService();
        if (flash) Assert.False(reloaded.Current.CompanionPrompt.AllowAiFlash);
        else Assert.False(reloaded.Current.CompanionPrompt.AllowAiToControlEffects);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task FakeSubscriptionsRestoreStateAfterFailure(bool failDuringSetup) => Run(_ =>
    {
        var get = CoreSecrets.RetrieveProvider;
        var set = CoreSecrets.StoreProvider;
        var lab = CoreAccount.HasLabAccessProvider;
        var entitlement = CoreEntitlement.HasLabProvider;
        var oldPatreon = ConditioningControlPanel.Avalonia.Platform.AccountSeed.Patreon;
        var oldSubstar = ConditioningControlPanel.Avalonia.Platform.AccountSeed.SubscribeStar;
        Assert.Throws<InvalidOperationException>(() => WithFakeSubscriptions(
            (_, _) =>
            {
                CoreAccount.HasLabAccessProvider = () => true;
                throw new InvalidOperationException("test body");
            },
            () => { if (failDuringSetup) throw new InvalidOperationException("setup"); }));
        Assert.Same(get, CoreSecrets.RetrieveProvider);
        Assert.Same(set, CoreSecrets.StoreProvider);
        Assert.Same(lab, CoreAccount.HasLabAccessProvider);
        Assert.Same(entitlement, CoreEntitlement.HasLabProvider);
        Assert.Same(oldPatreon, ConditioningControlPanel.Avalonia.Platform.AccountSeed.Patreon);
        Assert.Same(oldSubstar, ConditioningControlPanel.Avalonia.Platform.AccountSeed.SubscribeStar);
        return Task.CompletedTask;
    });

    // Install only the event sources used by this test. Seed also replaces account delegates and
    // rewires IntakePass, so calling it here would leave unrelated process state behind.
    private static void WithFakeSubscriptions(Action<ProviderSubscription, ProviderSubscription> body, Action? afterFirstInstall = null)
    {
        var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
        var type = typeof(ConditioningControlPanel.Avalonia.Platform.AccountSeed);
        var patreonProperty = type.GetProperty("Patreon", flags)!;
        var substarProperty = type.GetProperty("SubscribeStar", flags)!;
        var oldPatreon = patreonProperty.GetValue(null);
        var oldSubstar = substarProperty.GetValue(null);
        var oldGet = CoreSecrets.RetrieveProvider;
        var oldSet = CoreSecrets.StoreProvider;
        var oldLab = CoreAccount.HasLabAccessProvider;
        var oldEntitlement = CoreEntitlement.HasLabProvider;
        ProviderSubscription? patreon = null, substar = null;
        try
        {
            CoreSecrets.RetrieveProvider = _ => null;
            CoreSecrets.StoreProvider = (_, _) => { };
            CoreEntitlement.HasLabProvider = () => CoreAccount.HasLabAccess;
            patreon = new ProviderSubscription("patreon", () => new AppSettings());
            substar = new ProviderSubscription("substar", () => new AppSettings());
            patreonProperty.SetValue(null, patreon);
            afterFirstInstall?.Invoke();
            substarProperty.SetValue(null, substar);
            body(patreon, substar);
        }
        finally
        {
            patreonProperty.SetValue(null, oldPatreon);
            substarProperty.SetValue(null, oldSubstar);
            CoreSecrets.RetrieveProvider = oldGet;
            CoreSecrets.StoreProvider = oldSet;
            CoreAccount.HasLabAccessProvider = oldLab;
            CoreEntitlement.HasLabProvider = oldEntitlement;
            patreon?.Dispose();
            substar?.Dispose();
        }
    }

    [Fact]
    public Task TierChangesRepaintEffectiveEffectsWithoutChangingSavedChoice() => Run(service =>
    {
        var restore = ProcessStateSnapshot.CaptureAccountSeed();
        Window? window = null;
        try
        {
            CoreSecrets.RetrieveProvider = _ => null;
            CoreSecrets.StoreProvider = (_, _) => { };
            Assert.True(ConditioningControlPanel.Avalonia.Platform.AccountSeed.Seed(p => new ProviderSubscription(p)));
            bool lab = false;
            CoreAccount.HasLabAccessProvider = () => lab;
            service.Current.CompanionPrompt.AllowAiToControlEffects = true;
            var grid = new AiPermissionsGrid();
            window = new Window { Content = grid };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var toggle = grid.FindControl<CheckBox>("ChkCapEffects")!;
            var panel = grid.FindControl<Control>("EffectPermsPanel")!;
            Assert.False(toggle.IsChecked);
            Assert.False(panel.IsVisible);
            lab = true;
            ConditioningControlPanel.Avalonia.Platform.AccountSeed.Patreon!.NotifyEntitlementRaised(PatreonTier.Level2);
            Dispatcher.UIThread.RunJobs();
            Assert.True(toggle.IsChecked);
            Assert.True(panel.IsVisible);
            lab = false;
            ConditioningControlPanel.Avalonia.Platform.AccountSeed.SubscribeStar!.NotifyEntitlementRaised(PatreonTier.None);
            Dispatcher.UIThread.RunJobs();
            Assert.False(toggle.IsChecked);
            Assert.False(panel.IsVisible);
            Assert.True(service.Current.CompanionPrompt.AllowAiToControlEffects);
        }
        finally
        {
            try { window?.Close(); }
            finally { restore(); }
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task CachedLabLogoutRepaintsPermissionsWithoutTierChanged() => Run(async service =>
    {
        var restore = ProcessStateSnapshot.CaptureAccountSeed();
        var oldSync = ConditioningControlPanel.Avalonia.Platform.AccountSeed.Sync;
        var oldUser = CoreAccount.UnifiedUserId;
        var oldClearFailed = ConditioningControlPanel.Avalonia.Platform.SecretStore.ClearFailed;
        var achievements = typeof(App).GetProperty("Achievements", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var oldAchievements = achievements.GetValue(null);
        MainShellWindow? shell = null;
        ProviderSubscription? patreon = null, substar = null;
        int changes = 0;
        EventHandler<PatreonTier> tierChanged = (_, _) => changes++;
        try
        {
            CoreSecrets.RetrieveProvider = _ => null;
            CoreSecrets.StoreProvider = (_, _) => { };
            ConditioningControlPanel.Avalonia.Platform.AccountSeed.Sync = null;
            achievements.SetValue(null, null);
            var s = service.Current;
            s.AwarenessModeEnabled = false;
            s.Welcomed = true;
            s.HasAcceptedAgeVerification = true;
            // An accepted profile with an empty library is offered the launch assets nudge (WPF MainWindow.xaml.cs:620-621),
            // whose first card walks the panel to Library and leaves the permissions page unlaid; the content folder prompt
            // (#4809) opens 500 ms after Show as a modal. Both are spent here so the page under test is the one on screen.
            s.AssetsNudgeShown = s.FirstRunAssetsPromptShown = true;
            foreach (var key in FeatureIntros.All.Keys)
                if (!s.SeenFeatureIntros.Contains(key)) s.SeenFeatureIntros.Add(key);
            s.UnifiedId = CoreAccount.UnifiedUserId = "test-account";
            s.PatreonTier = 2;
            s.PatreonPremiumValidUntil = s.PatreonLabValidUntil = DateTime.UtcNow.AddDays(3);
            s.CompanionPrompt.AllowAiToControlEffects = true;
            Assert.True(ConditioningControlPanel.Avalonia.Platform.AccountSeed.Seed(p => new ProviderSubscription(p, () => s)));
            patreon = ConditioningControlPanel.Avalonia.Platform.AccountSeed.Patreon!;
            substar = ConditioningControlPanel.Avalonia.Platform.AccountSeed.SubscribeStar!;
            Assert.Equal(PatreonTier.None, patreon.CurrentTier);
            Assert.Equal(PatreonTier.None, substar.CurrentTier);
            Assert.True(CoreAccount.HasLabAccess);
            patreon.TierChanged += tierChanged;
            substar.TierChanged += tierChanged;
            shell = new MainShellWindow();
            shell.Show();
            shell.ShowTab("permissions");
            Dispatcher.UIThread.RunJobs();
            var grid = shell.GetVisualDescendants().OfType<AiPermissionsGrid>().Single();
            var toggle = grid.FindControl<CheckBox>("ChkCapEffects")!;
            var panel = grid.FindControl<Control>("EffectPermsPanel")!;
            var band = grid.FindControl<Grid>("EffectsLockBand")!;
            Assert.True(toggle.IsChecked);
            Assert.True(panel.IsVisible);
            Assert.False(band.IsVisible);

            await shell.LogoutAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, changes);
            Assert.False(CoreAccount.HasLabAccess);
            Assert.False(toggle.IsChecked);
            Assert.False(panel.IsVisible);
            Assert.True(band.IsVisible);
            Assert.True(s.CompanionPrompt.AllowAiToControlEffects);
        }
        finally
        {
            try
            {
                if (patreon != null) patreon.TierChanged -= tierChanged;
                if (substar != null) substar.TierChanged -= tierChanged;
                shell?.Close();
            }
            finally
            {
                achievements.SetValue(null, oldAchievements);
                ConditioningControlPanel.Avalonia.Platform.SecretStore.ClearFailed = oldClearFailed;
                ConditioningControlPanel.Avalonia.Platform.AccountSeed.Sync = oldSync;
                CoreAccount.UnifiedUserId = oldUser;
                restore();
            }
        }
    });

    [Fact]
    public Task LockBandCtaOpensSettingsAccountAsWpfDoes() => Run(_ =>
    {
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            shell.ShowTab("permissions");
            Dispatcher.UIThread.RunJobs();
            var permissions = shell.GetVisualDescendants().OfType<AiPermissionsGrid>().Single();
            permissions.FindControl<Button>("BtnEffectsLockCta")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("appsettings", shell.CurrentTab);
            Assert.Equal("account", shell.AppSettingsPage!.CheckedSectionKey);
        }
        finally { foreach (var owned in shell.OwnedWindows.ToArray()) owned.Close(); shell.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ForgetEverythingKeepsTheFeedOnCancelAndClearsItOnlyOnConfirm() => Run(async _ =>
    {
        var feed = (ObservableCollection<string>)new EngineRoomVm(new EngineRoomDrawer()).LiveActions;
        feed.Clear();
        feed.Add("test local action");
        var permissions = new AiPermissionsGrid();
        var owner = new Window { Width = 800, Height = 600, Content = permissions };
        try
        {
            owner.Show();
            var forget = permissions.FindControl<Button>("BtnClearChatMemory")!;
            forget.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var cancel = await PendingDialog(owner);
            cancel.FindControl<Button>("BtnCancel")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => owner.OwnedWindows.Any(x => x.IsVisible) ? null : owner);
            Assert.Single(feed);
            forget.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var confirm = await PendingDialog(owner);
            confirm.FindControl<Button>("BtnOk")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var done = await PendingDialog(owner);
            Assert.Empty(feed);
            done.FindControl<Button>("BtnOk")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        finally { foreach (var owned in owner.OwnedWindows.ToArray()) owned.Close(); owner.Close(); feed.Clear(); }
    });

    /// <summary>WPF MainWindow.Patreon.cs:2012-2029: the "needs a local model" notice and its "set up local" button show
    /// whenever chat is off or the provider is Cloud, and hide for Local and OpenAI-compatible.</summary>
    [Fact]
    public Task NeedsLocalNoticeShowsWhileChatIsOffOrCloudAndFollowsAProviderPick() => Run(service =>
    {
        var s = service.Current;
        var saved = (s.AiChatEnabled, s.CompanionPrompt.AiProvider);
        s.CompanionPrompt.AiProvider = AiProviderType.Cloud;
        s.AiChatEnabled = false;
        var permissions = new AiPermissionsGrid();
        var owner = new Window { Width = 1100, Height = 1000, Content = new ScrollViewer { Content = permissions } };
        try
        {
            owner.Show();
            Dispatcher.UIThread.RunJobs();
            var notice = permissions.FindControl<Border>("LabEffectsNeedsLocalNotice")!;
            var button = permissions.FindControl<Button>("BtnLabEffectsSetupLocal")!;
            Assert.True(notice.IsVisible);
            Assert.True(button.IsEffectivelyVisible);
            if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } evidence)
            {
                Directory.CreateDirectory(evidence);
                owner.UpdateLayout();
                using var frame = owner.CaptureRenderedFrame();
                frame?.Save(Path.Combine(evidence, "AiPermissions-needs-local-notice.png"));
            }

            s.AiChatEnabled = true;   // Cloud
            Dispatcher.UIThread.RunJobs();
            Assert.True(notice.IsVisible);

            s.CompanionPrompt.AiProvider = AiProviderType.Local;
            s.AiChatEnabled = true;
            Dispatcher.UIThread.RunJobs();
            Assert.False(notice.IsVisible);

            s.CompanionPrompt.AiProvider = AiProviderType.OpenAiCompatible;
            s.AiChatEnabled = true;
            Dispatcher.UIThread.RunJobs();
            Assert.False(notice.IsVisible);
            if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } evidence2)
            {
                owner.UpdateLayout();
                using var frame = owner.CaptureRenderedFrame();
                frame?.Save(Path.Combine(evidence2, "AiPermissions-local-no-notice.png"));
            }

            s.AiChatEnabled = false;   // chat off: back
            Dispatcher.UIThread.RunJobs();
            Assert.True(notice.IsVisible);

            // The room preview never shows it (WPF: only MainWindow writes it).
            var preview = new AiPermissionsGrid();
            preview.UsePreview();
            Assert.False(preview.FindControl<Border>("LabEffectsNeedsLocalNotice")!.IsVisible);
        }
        finally
        {
            owner.Close();
            (s.AiChatEnabled, s.CompanionPrompt.AiProvider) = saved;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ActionRowUsesFluentGlyphAndWrappingText() => Run(_ =>
    {
        var row = new AiLiveActionRow { DataContext = "[14:03:05] 💥 Flash · 3 images for 4s" };
        Assert.Single(row.Children.OfType<ConditioningControlPanel.Avalonia.Controls.IconGlyph>());
        var texts = row.Children.OfType<TextBlock>().Select(x => x.Text).ToArray();
        Assert.Equal(new[] { "[14:03:05]", "Flash · 3 images for 4s" }, texts);
        Assert.Equal(global::Avalonia.Media.TextWrapping.Wrap, row.Children.OfType<TextBlock>().Last().TextWrapping);
        return Task.CompletedTask;
    });

    [Fact]
    public Task V2PermissionsStackMemoryBelowEffectsForTheNarrowSheet() => Run(_ =>
    {
        var permissions = new AiPermissionsGrid();
        var effects = permissions.FindControl<StackPanel>("EffectsGateHost")!;
        var columns = (Grid)((Grid)effects.Parent!).Parent!;
        var memory = columns.Children.OfType<Border>().Single();
        Assert.Empty(columns.ColumnDefinitions);
        Assert.Equal(2, columns.RowDefinitions.Count);
        Assert.Equal(0, Grid.GetColumn(memory));
        Assert.Equal(1, Grid.GetRow(memory));
        Assert.Equal(new Thickness(0, 16, 0, 0), memory.Margin);
        Assert.False(permissions.FindControl<Border>("PreviewBetaTag")!.IsVisible);
        Assert.False(permissions.FindControl<Border>("HeaderTierTag")!.IsVisible);
        return Task.CompletedTask;
    });

    private static Task<ConditioningControlPanel.Avalonia.Views.Dialogs.MessageDialog> PendingDialog(Window owner) =>
        WaitFor(() => owner.OwnedWindows.OfType<ConditioningControlPanel.Avalonia.Views.Dialogs.MessageDialog>()
            .FirstOrDefault(x => x.IsVisible));

    /// <summary>P73/P08: bounded by time (10 s), yields instead of sleeping.</summary>
    private static async Task<T> WaitFor<T>(Func<T?> probe) where T : class
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(10))
        {
            Dispatcher.UIThread.RunJobs();
            if (probe() is { } hit) return hit;
            await Task.Yield();
        }
        throw new TimeoutException("The permissions dialog state never appeared");
    }

    private static Task Run(Func<SettingsService, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<App>().WithInterFont().With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                .ConfigureFonts(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Register).UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var old = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        try { await body(settings); }
        finally { settings.SaveImmediate(); CoreSettings.ServiceProvider = old; Dispatcher.UIThread.RunJobs(); }
    });
}
