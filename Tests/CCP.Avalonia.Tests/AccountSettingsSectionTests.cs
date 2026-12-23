using System.Threading.Tasks;
using System.Threading;
using System.Net;
using System.Net.Http;
using System.Linq;
using System.Web;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using System;
using System.Collections.Generic;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.Platform.Storage;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Newtonsoft.Json;
using Xunit;
using IconLabel = ConditioningControlPanel.Avalonia.Controls.IconLabel;
using IconGlyph = ConditioningControlPanel.Avalonia.Controls.IconGlyph;
using IconKind = FluentIcons.Common.Symbol;
using Avalonia.Media;

namespace CCP.Avalonia.Tests;

/// <summary>SETTINGS · ACCOUNT on this head, driven from the shell the way a user reaches it:
/// fake providers (in-memory secrets, no keyring, no server), Settings door, the card buttons.</summary>
public sealed class AccountSettingsSectionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Signed_out_account_entries_open_sign_in(bool card) => Run((shell, section, s, _) =>
    {
        CoreAccount.IsLoggedInProvider = () => false;
        if (card)
            ClickTierCard(shell, section);
        else
            shell.FindControl<Button>("BtnAccountChip")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var dialog = Assert.Single(shell.OwnedWindows.OfType<LoginDialog>());
        dialog.Close(false);
    });

    [Fact]
    public void Signed_in_tier_card_is_information_only() => Run((shell, section, s, _) =>
    {
        CoreAccount.IsLoggedInProvider = () => true;
        ClickTierCard(shell, section);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(shell.OwnedWindows.OfType<LoginDialog>());
    });

    /// <summary>WPF main 2ecd886350: the quiet "Redeem a code" link under the tier card opens the code box
    /// titled for any code.</summary>
    [Fact]
    public void Redeem_link_opens_the_code_box_as_the_pass_door() => Run((shell, section, _, _) =>
    {
        try
        {
            section.FindControl<Button>("BtnRedeemCode")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            var box = Assert.IsType<PostCodeDialog>(PostCodeDialog.Open);
            Assert.Contains(global::Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(box).OfType<TextBlock>(),
                t => t.Text == Loc.Get("pass_redeem_door"));
        }
        finally { PostCodeDialog.Open?.Close(); }
    });

    private static void ClickTierCard(MainShellWindow shell, AccountSettingsSection section)
    {
        shell.OpenAppSettingsSection("account");
        var card = section.FindControl<Border>("AccountTierCard")!;
        card.BringIntoView();
        Dispatcher.UIThread.RunJobs();
        shell.UpdateLayout();
        var at = card.TranslatePoint(new Point(card.Bounds.Width / 2, card.Bounds.Height / 2), shell)!.Value;
        shell.MouseMove(at);
        shell.MouseDown(at, global::Avalonia.Input.MouseButton.Left);
        shell.MouseUp(at, global::Avalonia.Input.MouseButton.Left);
    }

    [Theory]
    [InlineData("save")]
    [InlineData("cancel")]
    [InlineData("server-error")]
    [InlineData("picker-error")]
    public Task ExportButtonDownloadsBeforePickingAndAlwaysRestoresItsState(string outcome) => RunAsync(async (shell, section, settings, _) =>
    {
        settings.UnifiedId = "u_export";
        section.Refresh();
        var button = section.FindControl<Button>("BtnExportData")!;
        Assert.True(button.IsVisible);
        var oldPick = AccountSettingsSection.PickExportFile;
        var oldTell = AccountSettingsSection.Tell;
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var messages = new List<string>();
        var picked = 0;
        AccountSettingsSection.NewBackup = () => new CloudSettingsBackup(new CannedBackup(
            outcome == "server-error" ? "invalid json" : "{\"profile\":{\"name\":\"sample\"}}"));
        AccountSettingsSection.Tell = (_, title, _, _) => { messages.Add(title); return Task.CompletedTask; };
        AccountSettingsSection.PickExportFile = async owner =>
        {
            picked++;
            Assert.False(button.IsEnabled);
            Assert.Equal(Loc.Get("btn_exporting"), Text(section, "TxtBtnExportData"));
            if (outcome == "cancel") return null;
            if (outcome == "picker-error") throw new IOException("picker failed");
            await File.WriteAllTextAsync(path, new string('x', 1000));
            return await shell.StorageProvider.TryGetFileFromPathAsync(new Uri(path));
        };
        try
        {
            Click(section, "BtnExportData");
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!button.IsEnabled && DateTime.UtcNow < deadline)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }
            Assert.True(button.IsEnabled);
            Assert.Equal(Loc.Get("btn_export_my_data"), Text(section, "TxtBtnExportData"));
            Assert.Equal(outcome == "server-error" ? 0 : 1, picked);
            if (outcome == "save")
            {
                Assert.Equal(Newtonsoft.Json.Linq.JObject.Parse("{\"profile\":{\"name\":\"sample\"}}").ToString(), await File.ReadAllTextAsync(path));
                Assert.Equal(new[] { Loc.Get("title_export_complete") }, messages);
            }
            else if (outcome == "cancel") Assert.Empty(messages);
            else Assert.Equal(new[] { Loc.Get(outcome == "server-error" ? "title_export_failed" : "title_export_error") }, messages);
        }
        finally
        {
            AccountSettingsSection.PickExportFile = oldPick;
            AccountSettingsSection.Tell = oldTell;
            File.Delete(path);
        }
    });

    private static void Run(Action<MainShellWindow, AccountSettingsSection, AppSettings, Dictionary<string, string?>> body) =>
        RunAsync((shell, section, s, secrets) => { body(shell, section, s, secrets); return Task.CompletedTask; }).GetAwaiter().GetResult();

    private static Task RunAsync(Func<MainShellWindow, AccountSettingsSection, AppSettings, Dictionary<string, string?>, Task> body) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            var builder = global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp();
            if (Application.Current is null)
                builder.UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            else builder.AfterSetupCallback(builder); // Register shipped fonts regardless of test order.
            var oldGet = CoreSecrets.RetrieveProvider;
            var oldSet = CoreSecrets.StoreProvider;
            var oldSettings = CoreSettings.ServiceProvider;
            var settingsPath = Path.Combine(CorePaths.UserData, "settings.json");
            var settingsBefore = File.Exists(settingsPath) ? File.ReadAllBytes(settingsPath) : null;
            var secrets = new Dictionary<string, string?>();
            CoreSecrets.RetrieveProvider = n => secrets.GetValueOrDefault(n);
            CoreSecrets.StoreProvider = (n, v) => secrets[n] = v;
            var service = new SettingsService();
            CoreSettings.ServiceProvider = () => service;
            var s = CoreSettings.Current;
            // No test reaches the real server for the backup status line.
            var oldBackup = AccountSettingsSection.NewBackup;
            AccountSettingsSection.NewBackup = () => new CloudSettingsBackup(new CannedBackup("{\"backup\":null}"));
            MainShellWindow? shell = null;
            try
            {
                Assert.True(AccountSeed.Seed(p => new ProviderSubscription(p, () => s)));
                shell = new MainShellWindow();
                shell.Show();
                shell.ShowTab("appsettings");
                Dispatcher.UIThread.RunJobs();
                var section = shell.AppSettingsPage!.FindControl<AccountSettingsSection>("SectionAccount")!;
                await body(shell, section, s, secrets);
            }
            finally
            {
                shell?.Close();
                Dispatcher.UIThread.RunJobs();
                CoreSecrets.RetrieveProvider = oldGet;
                CoreSecrets.StoreProvider = oldSet;
                CoreSettings.ServiceProvider = oldSettings;
                AccountSettingsSection.NewBackup = oldBackup;
                // P02: providers that read the process settings again, not this test's thrown-away ones.
                AccountSeed.Seed(p => new ProviderSubscription(p));
                CoreAccount.IsLoggedInProvider = CoreAccount.HasPremiumAccessProvider = CoreAccount.HasLabAccessProvider = CoreAccount.IsWhitelistedProvider = null;
                CoreAccount.DisplayNameProvider = null;
                CoreAccount.ChangeDisplayNameProvider = null;
                CoreAccount.DeleteAccountProvider = null;
                CoreAccount.UnifiedUserId = null;
                CoreEntitlement.HasPremiumProvider = CoreEntitlement.HasLabProvider = null;
                CoreProgram.HasPremiumProvider = null;
                if (settingsBefore != null) File.WriteAllBytes(settingsPath, settingsBefore); else File.Delete(settingsPath);
            }
        });

    private sealed class CannedBackup(string body, Action? beforeReply = null) : HttpMessageHandler
    {
        public readonly List<string> Paths = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            lock (Paths) Paths.Add(r.RequestUri!.AbsolutePath);
            beforeReply?.Invoke();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private static string Packed(AppSettings settings)
    {
        using var output = new MemoryStream();
        using (var gz = new System.IO.Compression.GZipStream(output, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
            gz.Write(System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(settings)));
        return Convert.ToBase64String(output.ToArray());
    }

    /// <summary>Settings > Account > Restore from cloud: asked first (No sends nothing), then the backup replaces the
    /// settings with this machine's absolute paths and level kept, and the Backup now button uploads.</summary>
    [Fact]
    public Task CloudRestoreAsksFirstAndKeepsThisMachinesPaths() => RunAsync(async (shell, section, s, _) =>
    {
        s.UnifiedId = "u-test";
        s.AuthToken = "TOK";
        s.SpiralPath = "/home/me/spiral.gif";
        s.FlashEnabled = true;
        s.PlayerLevel = 5;
        var windows = new AppSettings { SpiralPath = @"C:\spiral.gif", FlashEnabled = false, PlayerLevel = 99 };
        var server = new CannedBackup(new Newtonsoft.Json.Linq.JObject
        {
            ["backup"] = new Newtonsoft.Json.Linq.JObject { ["settings_data"] = Packed(windows), ["app_version"] = "6.11.0" },
        }.ToString());
        var oldBackup = AccountSettingsSection.NewBackup;
        var oldTell = AccountSettingsSection.Tell;
        var oldConfirm = AccountSettingsSection.Confirm;
        var oldSession = CoreSession.IsSessionRunningProvider;
        CloudSettingsBackup.OnWindows = () => false; // a Windows backup restored on Linux: its drive path cannot open here
        var dialogs = new List<string>();
        var answer = false;
        AccountSettingsSection.NewBackup = () => new CloudSettingsBackup(server);
        AccountSettingsSection.Tell = (_, title, _, _) => { dialogs.Add(title); return Task.CompletedTask; };
        AccountSettingsSection.Confirm = (_, title, _) => { dialogs.Add(title); return Task.FromResult(answer); };
        try
        {
            section.Refresh();
            Assert.True(Shown(section, "CloudSettingsBackupSection"));

            await section.RestoreAsync();
            Assert.Equal(new[] { Loc.Get("title_restore_settings_from_cloud") }, dialogs);
            Assert.Same(s, CoreSettings.Current);   // No: nothing swapped

            answer = true;
            await section.RestoreAsync();
            var now = CoreSettings.Current;
            Assert.NotSame(s, now);
            Assert.Equal("/home/me/spiral.gif", now.SpiralPath);
            Assert.Equal(5, now.PlayerLevel);
            Assert.False(now.FlashEnabled);
            Assert.Equal("u-test", now.UnifiedId);
            Assert.Contains(Loc.Get("title_settings_restored"), dialogs);
            Assert.True(section.FindControl<Button>("BtnRestoreSettings")!.IsEnabled);

            await section.BackupNowAsync();
            lock (server.Paths) Assert.Contains("/v2/user/backup-settings", server.Paths);
            Assert.Contains(Loc.Get("title_backup_complete"), dialogs);

            // A section with no shell above it still refuses mid-session (PresetsTabView's `?? IsSessionRunning`).
            dialogs.Clear();
            CoreSession.IsSessionRunningProvider = () => true;
            await new AccountSettingsSection().RestoreAsync();
            Assert.Empty(dialogs);
        }
        finally
        {
            CloudSettingsBackup.OnWindows = OperatingSystem.IsWindows;
            CoreSession.IsSessionRunningProvider = oldSession;
            AccountSettingsSection.NewBackup = oldBackup;
            AccountSettingsSection.Tell = oldTell;
            AccountSettingsSection.Confirm = oldConfirm;
        }
    });

    [Fact]
    public Task CloudRestoreRefusesIfSessionStartsWhileAwaitingConfirmation() => RunAsync(async (_, _, s, _) =>
    {
        s.UnifiedId = "u-test";
        s.AuthToken = "TOK";
        var section = new AccountSettingsSection();
        var oldConfirm = AccountSettingsSection.Confirm;
        var oldSession = CoreSession.IsSessionRunningProvider;
        try
        {
            CoreSession.IsSessionRunningProvider = () => false;
            AccountSettingsSection.Confirm = (_, _, _) =>
            {
                CoreSession.IsSessionRunningProvider = () => true;
                return Task.FromResult(true);
            };
            AccountSettingsSection.NewBackup = () => new CloudSettingsBackup(new CannedBackup(
                new Newtonsoft.Json.Linq.JObject { ["backup"] = new Newtonsoft.Json.Linq.JObject
                    { ["settings_data"] = Packed(new AppSettings { FlashEnabled = !s.FlashEnabled }) } }.ToString()));
            await section.RestoreAsync();
            Assert.Same(s, CoreSettings.Current);
            Assert.True(section.FindControl<Button>("BtnRestoreSettings")!.IsEnabled);
        }
        finally
        {
            AccountSettingsSection.Confirm = oldConfirm;
            CoreSession.IsSessionRunningProvider = oldSession;
        }
    });

    [Fact]
    public Task CloudBackupCardSerializesRequestsAndRecoversAfterCompletion() => RunAsync(async (_, section, s, _) =>
    {
        s.UnifiedId = "u-test";
        s.AuthToken = "TOK";
        var oldTell = AccountSettingsSection.Tell;
        var oldConfirm = AccountSettingsSection.Confirm;
        var release = new TaskCompletionSource();
        var dialogs = 0;
        var confirms = 0;
        AccountSettingsSection.Tell = (_, _, _, _) => { dialogs++; return dialogs == 1 ? release.Task : Task.CompletedTask; };
        AccountSettingsSection.Confirm = (_, _, _) => { confirms++; return Task.FromResult(false); };
        try
        {
            var pending = section.BackupNowAsync();
            while (dialogs == 0) await Task.Yield();
            await section.BackupNowAsync();
            await section.RestoreAsync();
            Assert.Equal(1, dialogs);
            Assert.Equal(0, confirms);
            release.SetResult();
            await pending;
            await section.RestoreAsync();
            Assert.Equal(1, confirms);
        }
        finally
        {
            release.TrySetResult();
            AccountSettingsSection.Tell = oldTell;
            AccountSettingsSection.Confirm = oldConfirm;
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CloudRestoreKeepsTheLocalStatePresentWhenTheDownloadFinishes(bool replacedSession) => RunAsync(async (_, section, s, _) =>
    {
        s.UnifiedId = "u-test";
        s.AuthToken = "TOK";
        s.PlayerLevel = 3;
        var oldConfirm = AccountSettingsSection.Confirm;
        var oldTell = AccountSettingsSection.Tell;
        AccountSettingsSection.Confirm = (_, _, _) => Task.FromResult(true);
        AccountSettingsSection.Tell = (_, _, _, _) => Task.CompletedTask;
        s.FlashEnabled = true;
        AccountSettingsSection.NewBackup = () => new CloudSettingsBackup(new CannedBackup(
            new Newtonsoft.Json.Linq.JObject { ["backup"] = new Newtonsoft.Json.Linq.JObject
                { ["settings_data"] = Packed(new AppSettings { FlashEnabled = false }) } }.ToString(),
            () =>
            {
                if (replacedSession)
                    CoreSettings.Service!.RestoreFrom(new AppSettings { PlayerLevel = 8, PanicKeyEnabled = true,
                        StrictLockEnabled = false, FlashEnabled = true });
                else
                    (s.PlayerLevel, s.PanicKeyEnabled, s.StrictLockEnabled) = (8, true, false);
            }));
        try
        {
            await section.RestoreAsync();
            Assert.Equal(8, CoreSettings.Current.PlayerLevel);
            Assert.True(CoreSettings.Current.PanicKeyEnabled);
            Assert.False(CoreSettings.Current.StrictLockEnabled);
            // Only apply the downloaded preferences while the original account session is active.
            Assert.Equal(replacedSession, CoreSettings.Current.FlashEnabled);
        }
        finally
        {
            AccountSettingsSection.Confirm = oldConfirm;
            AccountSettingsSection.Tell = oldTell;
        }
    });

    // WPF MainWindow.CloudBackup.cs:138-162 preserves local state before applying a restore.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RefusedCloudRestoreLeavesLocalPresetsUntouched(bool hasEmptyPresetList) => RunAsync(async (_, _, s, _) =>
    {
        s.UnifiedId = "u-test";
        s.AuthToken = "TOK";
        var preset = new AssetPreset
        {
            Name = "local",
            DisabledAssetPaths = new HashSet<string> { @"images\local.png" },
            DisabledAssetFolders = new HashSet<string> { @"videos\local" }
        };
        s.AssetPresets = new List<AssetPreset> { preset };
        var paths = preset.DisabledAssetPaths;
        var folders = preset.DisabledAssetFolders;
        var before = JsonConvert.SerializeObject(s.AssetPresets);
        var backup = new Newtonsoft.Json.Linq.JObject();
        if (hasEmptyPresetList) backup["AssetPresets"] = new Newtonsoft.Json.Linq.JArray();
        using var output = new MemoryStream();
        using (var gzip = new System.IO.Compression.GZipStream(output, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
            gzip.Write(System.Text.Encoding.UTF8.GetBytes(backup.ToString()));
        var response = new Newtonsoft.Json.Linq.JObject { ["backup"] = new Newtonsoft.Json.Linq.JObject
            { ["settings_data"] = Convert.ToBase64String(output.ToArray()) } }.ToString();
        var section = new AccountSettingsSection();
        var oldTell = AccountSettingsSection.Tell;
        var dialogs = new List<string>();
        var oldConfirm = AccountSettingsSection.Confirm;
        var oldSession = CoreSession.IsSessionRunningProvider;
        var fetched = false;
        try
        {
            AccountSettingsSection.Tell = (_, title, body, _) => { dialogs.Add(title + ": " + body); return Task.CompletedTask; };
            CoreSession.IsSessionRunningProvider = () => false;
            AccountSettingsSection.Confirm = (_, _, _) => Task.FromResult(true);
            AccountSettingsSection.NewBackup = () => new CloudSettingsBackup(new CannedBackup(response, () =>
            {
                fetched = true;
                CoreSession.IsSessionRunningProvider = () => true;
            }));
            Assert.False(fetched);
            await section.RestoreAsync();
            Assert.True(fetched);
            Assert.Empty(dialogs);
            Assert.Same(s, CoreSettings.Current);
            Assert.Same(preset, Assert.Single(s.AssetPresets));
            Assert.Equal(before, JsonConvert.SerializeObject(s.AssetPresets));
            Assert.Same(paths, preset.DisabledAssetPaths);
            Assert.Same(folders, preset.DisabledAssetFolders);
        }
        finally
        {
            AccountSettingsSection.Tell = oldTell;
            AccountSettingsSection.Confirm = oldConfirm;
            CoreSession.IsSessionRunningProvider = oldSession;
        }
    });

    private static string Text(Control c, string name) => c.FindControl<TextBlock>(name)!.Text ?? "";
    private static bool Shown(Control c, string name) => c.FindControl<Control>(name)!.IsVisible;
    private static void Click(Control c, string name)
    {
        c.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void SignInPatreon(Dictionary<string, string?> secrets, AppSettings s)
    {
        secrets["patreon_auth"] = JsonConvert.SerializeObject(new PatreonTokenData
        { AccessToken = "a", RefreshToken = "r", ExpiresAt = DateTime.UtcNow.AddDays(10) });
        secrets["patreon_cache"] = JsonConvert.SerializeObject(new PatreonCachedState
        { Tier = PatreonTier.Level2, IsActive = true, CacheExpiresAt = DateTime.UtcNow.AddHours(1), DisplayName = "Bambi" });
        s.UnifiedId = "u-test";
        s.UserDisplayName = "Bambi";
        s.HasLinkedPatreon = true;
    }

    /// <summary>The tier badge's colour is its meaning (WPF 🧪 violet / 🔒 gold): the Fluent icon must
    /// keep it through the shared semantic brushes (fluent-icons 2026-10-10).</summary>
    [Fact]
    public void TierBadgeKeepsTheTierColourAsAFluentIcon()
    {
        Run((shell, section, s, secrets) =>
        {
            var badge = section.FindControl<IconGlyph>("TxtAccountTierBadge")!;
            Color Res(string key) => ((ISolidColorBrush)section.FindResource(key)!).Color;
            Color Ink() => Assert.IsAssignableFrom<ISolidColorBrush>(badge.Foreground).Color;
            CoreAccount.IsLoggedInProvider = () => true;

            CoreAccount.HasLabAccessProvider = () => true;
            section.RefreshTierBadge();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(IconKind.Beaker, badge.Kind);
            Assert.Equal(Res("IconTier2Brush"), Ink());

            CoreAccount.HasLabAccessProvider = () => false;
            CoreAccount.HasPremiumAccessProvider = () => true;
            section.RefreshTierBadge();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(IconKind.LockClosed, badge.Kind);
            Assert.Equal(Res("IconTier1Brush"), Ink());
            Assert.NotEqual(Res("IconTier1Brush"), Res("IconTier2Brush"));
        });
    }

    /// <summary>The local sandbox whitelist (AccountSeed.SandboxWhitelistRequested) names itself on the tier card in a
    /// DEBUG build; Release compiles it out, so the signed-out card stays.</summary>
    [Fact]
    public void SandboxWhitelistShowsOnTheTierCardOnlyInDebug()
    {
        var old = Environment.GetEnvironmentVariable("CCP_SANDBOX_WHITELIST");
        Environment.SetEnvironmentVariable("CCP_SANDBOX_WHITELIST", "1");   // read by Run's Seed
        try
        {
            Run((shell, section, s, secrets) =>
            {
                Environment.SetEnvironmentVariable("CCP_SANDBOX_WHITELIST", old); // before Run's cleanup re-seeds
                section.OnSectionShown();
#if DEBUG
                Assert.Equal("Whitelisted (sandbox)", Text(section, "TxtAccountSectionTier"));
#else
                Assert.Equal(Loc.Get("label_login_to_unlock_exclusive_features"), Text(section, "TxtAccountSectionTier"));
#endif
            });
        }
        finally { Environment.SetEnvironmentVariable("CCP_SANDBOX_WHITELIST", old); }
    }

    [Fact]
    public void SignedInPatronSeesHerCardsAndTheProviderButtonSignsHerOut()
    {
        Run((shell, section, s, secrets) =>
        {
            SignInPatreon(secrets, s);
            Assert.True(AccountSeed.Seed(p => new ProviderSubscription(p, () => s)));
            shell.ShowTab("dashboard");
            shell.ShowTab("appsettings");          // the door repaints the section (WPF IsVisibleChanged)
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(Loc.GetF("label_welcome", "Bambi"), Text(section, "TxtPatreonStatus"));
            Assert.Equal(Loc.Get("label_patreon_tier_level2"), Text(section, "TxtPatreonTier"));
            Assert.Equal(Loc.Get("btn_logout"), Text(section, "TxtBtnPatreonLogin"));
            Assert.Equal("Link Discord", Text(section, "TxtBtnDiscordLogin"));   // WPF MainWindow.Patreon.cs:649
            ProofStill.SaveControl(section, "y22/03-account-link-discord.png");
            Assert.Equal(Loc.Get("btn_login"), Text(section, "TxtBtnSubscribeStarLogin"));
            Assert.True(Shown(section, "AccountLinkingSection"));   // Discord not linked yet
            Assert.True(Shown(section, "BtnLinkDiscord"));
            Assert.False(Shown(section, "BtnLinkPatreon"));         // the grant works
            Assert.True(Shown(section, "DataPrivacySection"));
            Assert.True(Shown(section, "BtnExportData"));           // live GDPR export

            Click(section, "BtnPatreonLogin");     // the only provider: the whole account goes

            Assert.Null(s.UnifiedId);
            Assert.False(AccountSeed.Patreon!.IsAuthenticated);
            Assert.Equal(Loc.Get("label_not_connected"), Text(section, "TxtPatreonStatus"));
            Assert.Equal(Loc.Get("btn_login"), Text(section, "TxtBtnPatreonLogin"));
            Assert.Equal(Loc.Get("btn_login"), Text(section, "TxtBtnDiscordLogin"));
            Assert.False(Shown(section, "AccountLinkingSection"));
            Assert.False(Shown(section, "DataPrivacySection"));
        });
    }

    [Fact]
    public void APatronWithADeadGrantIsOfferedReconnect()
    {
        Run((shell, section, s, secrets) =>
        {
            // Linked server-side, no token on this PC, premium off because of it (PatreonReconnectRule).
            s.UnifiedId = "u-test";
            s.HasLinkedPatreon = true;
            s.HasLinkedDiscord = true;
            section.OnSectionShown();

            Assert.True(Shown(section, "AccountLinkingSection"));
            Assert.True(Shown(section, "BtnLinkPatreon"));
            Assert.Equal("btn_reconnect_patreon", section.FindControl<IconLabel>("TxtBtnLinkPatreon")!.Key);
            Assert.True(Shown(section, "TxtPatreonReconnectHint"));
            Assert.False(Shown(section, "BtnLinkDiscord"));
            // Audit c22 #3: the provider card's button reads WPF's literal (MainWindow.Patreon.cs:344), no star.
            Assert.Equal("Link Patreon", Text(section, "TxtBtnPatreonLogin"));
            ProofStill.SaveControl(section, "y22/04-account-link-patreon.png");
        });
    }

    [Fact]
    public void AFailedDiscordLinkGivesTheButtonItsLabelBack()
    {
        Run((shell, section, s, secrets) =>
        {
            s.UnifiedId = "u-test";
            s.HasLinkedDiscord = false;
            section.OnSectionShown();
            var discord = AccountSeed.Discord!;
            discord.IsVerifying = true;            // SignInAsync returns at once: no token, the link fails
            var oldProbe = LoginDialog.ProxyReachable;
            LoginDialog.ProxyReachable = _ => Task.FromResult(true); // reachable, so the link runs inline
            try
            {
                Click(section, "BtnLinkDiscord");
                Assert.True(section.FindControl<Button>("BtnLinkDiscord")!.IsEnabled);
                Assert.Equal("btn_link_discord", section.FindControl<IconLabel>("TxtBtnLinkDiscord")!.Key);
            }
            finally { discord.IsVerifying = false; LoginDialog.ProxyReachable = oldProbe; }
        });
    }

    /// <summary>The privacy panel's Discord button goes through this section's real provider flow (no fake action).</summary>
    [Fact]
    public void PrivacyPanelDiscordButtonRunsTheSectionLinkFlow()
    {
        Run((shell, section, s, secrets) =>
        {
            s.UnifiedId = "u-test";
            s.HasLinkedDiscord = false;
            s.OfflineMode = false;
            var discord = AccountSeed.Discord!;
            discord.IsVerifying = true;            // SignInAsync returns at once: no token, the link fails
            var oldProbe = LoginDialog.ProxyReachable;
            int probes = 0;
            LoginDialog.ProxyReachable = _ => { probes++; return Task.FromResult(true); };
            var panel = new global::ConditioningControlPanel.Avalonia.Views.Controls.ProfilePrivacyPanel();
            var dialog = new global::ConditioningControlPanel.Avalonia.Views.Dialogs.ProfilePrivacyDialog(panel);
            try
            {
                dialog.Show(shell);
                var login = panel.LoginAsync();
                Dispatcher.UIThread.RunJobs();
                Assert.True(login.IsCompleted);
                Assert.True(probes > 0);           // the section's LinkAsync ran
                Assert.Equal("btn_link_discord", section.FindControl<IconLabel>("TxtBtnLinkDiscord")!.Key);
            }
            finally { discord.IsVerifying = false; LoginDialog.ProxyReachable = oldProbe; dialog.Close(); }
        });
    }

    [Fact]
    public void PresenceSwitchAndChasterRowWork()
    {
        Run((shell, section, s, secrets) =>
        {
            var oldHead = FriendsHead.Service;
            var oldChaster = ChasterHead.Service;
            var oldMark = PresenceAsk.MarkAsked;
            var asked = false;
            PresenceAsk.MarkAsked = () => asked = true;
            try
            {
                FriendsHead.Service = null;
                ChasterHead.Service = null;
                s.FriendsPresenceShared = false;
                section.OnSectionShown();
                var chk = section.FindControl<CheckBox>("ChkFriendsPresence")!;
                Assert.False(chk.IsChecked);
                chk.IsChecked = true;                   // no friends service: the setting carries it
                Assert.True(s.FriendsPresenceShared);
                Assert.True(asked);

                Assert.Equal(Loc.Get("chaster_account_name") + " · " + Loc.Get("label_not_connected"), Text(section, "TxtChasterStatus"));
                Assert.Equal(Loc.Get("chaster_account_hint"), Text(section, "TxtChasterInfo"));
                Assert.Equal(Loc.Get("chaster_link"), Text(section, "TxtBtnChasterLink"));
                Assert.False(section.FindControl<Button>("BtnChasterLink")!.IsEnabled); // no service, no link
                Click(section, "BtnChasterOpen");
                Assert.Equal("chaster", shell.CurrentTab);
            }
            finally
            {
                FriendsHead.Service = oldHead;
                ChasterHead.Service = oldChaster;
                PresenceAsk.MarkAsked = oldMark;
            }
        });
    }
    private sealed class NoChaster : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
    }

    /// <summary>Audit c29 item 1: WPF AccountSettingsSection.xaml.cs:226 opens the consent page through
    /// BrowserLauncher.OpenUrlOrPrompt(url, "link Chaster"): with no browser the link is copied and a box says so.
    /// The consent page here is the loopback stand-in (no real Chaster), the launch and the box are seams.</summary>
    [Fact]
    public Task ChasterLinkWithNoBrowserCopiesTheConsentLinkAndSaysSo() => RunAsync(async (shell, section, s, _) =>
    {
        var (oldService, oldApi) = (ChasterHead.Service, Environment.GetEnvironmentVariable(ChasterHead.EnvVar));
        var (oldLaunch, oldPrompt, oldRefused) = (MessageDialog.LaunchLink, MessageDialog.LinkCopiedPrompt, MessageDialog.LinkRefused);
        var dir = Directory.CreateTempSubdirectory("ccp-account-chaster-").FullName;
        var prompted = new TaskCompletionSource<(Window Owner, string Url, string? Purpose)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tokens = new SecretChasterTokenStore();   // backed by this harness's in-memory secrets
        var chaster = new ConditioningControlPanel.Services.Chaster.ChasterService(
            new ConditioningControlPanel.Services.Chaster.ChasterClient(new NoChaster()), tokens, Path.Combine(dir, "chaster_tab.json"),
            () => new ConditioningControlPanel.Services.Chaster.ChasterOptions(false, null, new HashSet<string>()));
        try
        {
            Environment.SetEnvironmentVariable(ChasterHead.EnvVar, "http://127.0.0.1:47899");
            MessageDialog.LaunchLink = (_, _) => Task.FromResult(false);
            MessageDialog.LinkRefused = _ => false;
            MessageDialog.LinkCopiedPrompt = (owner, url, purpose) => { prompted.TrySetResult((owner, url, purpose)); return Task.CompletedTask; };
            tokens.Clear();
            ChasterHead.Service = chaster;
            section.OnSectionShown();
            Dispatcher.UIThread.RunJobs();
            Click(section, "BtnChasterLink");
            var p = await prompted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Same(shell, p.Owner);
            Assert.Equal("link Chaster", p.Purpose);
            Assert.StartsWith("http://127.0.0.1:47899/", p.Url);
        }
        finally
        {
            chaster.CancelLink();
            Dispatcher.UIThread.RunJobs();
            ChasterHead.Service = oldService;
            chaster.Dispose();
            tokens.Clear();
            Environment.SetEnvironmentVariable(ChasterHead.EnvVar, oldApi);
            (MessageDialog.LaunchLink, MessageDialog.LinkCopiedPrompt, MessageDialog.LinkRefused) = (oldLaunch, oldPrompt, oldRefused);
            try { Directory.Delete(dir, true); } catch { }
        }
    });

    private sealed class LinkServer(bool success) : HttpMessageHandler
    {
        internal readonly List<string> Paths = new();
        internal string? LinkBody;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            Paths.Add(path);
            var json = path switch
            {
                "/discord/token" => "{\"access_token\":\"fake-discord-token\",\"refresh_token\":\"fake-refresh\",\"expires_in\":3600}",
                "/discord/validate" => "{\"id\":\"discord-test\",\"username\":\"Bambi\",\"unified_id\":\"u-test\"}",
                "/v2/auth/link" when success => "{\"success\":true,\"auth_token\":\"fake-rotated-token\"}",
                "/v2/auth/link" => "{\"error\":\"different account\"}",
                _ => throw new InvalidOperationException("Unexpected fake request " + path),
            };
            if (path == "/v2/auth/link") LinkBody = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(path == "/v2/auth/link" && !success ? HttpStatusCode.Conflict : HttpStatusCode.OK)
            { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task DiscordLinkRoundTripOnlyOffersSharingAfterSuccessfulLink(bool success) => RunAsync(async (shell, section, s, secrets) =>
    {
        s.UnifiedId = "u-test";
        s.HasLinkedDiscord = false;
        s.DiscordShareAchievements = false;
        using var server = new LinkServer(success);
        AccountSeed.Seed(p => new ProviderSubscription(p, () => s), p => new DiscordAccount(() => p, () => s, server));
        var oldV2 = AccountSeed.NewV2;
        var oldProbe = LoginDialog.ProxyReachable;
        var oldTell = AccountSettingsSection.Tell;
        var dialogs = new List<string>();
        Task? callback = null;
        StartupLadder.ResetForTests();
        AccountSeed.NewV2 = () => new V2AuthService(() => s, server);
        LoginDialog.ProxyReachable = _ => Task.FromResult(true);
        AccountSettingsSection.Tell = (_, title, _, _) => { dialogs.Add(title); return Task.CompletedTask; };
        section.OpenProviderForTest = url =>
        {
            var query = HttpUtility.ParseQueryString(new Uri(url).Query);
            callback = Task.Run(async () =>
            {
                using var http = new HttpClient();
                var reply = await http.GetAsync(query["redirect_uri"] + "?code=fake-code&state=" + Uri.EscapeDataString(query["state"]!));
                Assert.True(reply.IsSuccessStatusCode);
            });
        };
        try
        {
            shell.Hide(); // OAuth may resolve minutes later with the panel in the tray.
            await section.LinkAsync("discord", section.FindControl<Button>("BtnLinkDiscord")!, "TxtBtnLinkDiscord").WaitAsync(TimeSpan.FromSeconds(15));
            await callback!;
            Assert.Equal(new[] { "/discord/token", "/discord/validate", "/v2/auth/link" }, server.Paths);
            Assert.Contains("fake-discord-token", server.LinkBody);
            Assert.Equal(success, s.HasLinkedDiscord);
            Assert.False(s.DiscordShareAchievements); // an offer is never consent
            Assert.True(section.FindControl<Button>("BtnLinkDiscord")!.IsEnabled);
            if (success)
            {
                Assert.Equal("fake-rotated-token", s.AuthToken);
                Assert.Equal("discord-share-achievements", Assert.Single(StartupLadder.Inbox.Items).Key);
                Assert.Contains(Loc.Get("account_linked_title"), dialogs);
            }
            else
            {
                Assert.Empty(StartupLadder.Inbox.Items);
                Assert.Contains(Loc.Get("account_link_failed_title"), dialogs);
            }
        }
        finally
        {
            AccountSeed.NewV2 = oldV2;
            LoginDialog.ProxyReachable = oldProbe;
            AccountSettingsSection.Tell = oldTell;
            StartupLadder.ResetForTests();
        }
    });

    /// <summary>WPF MainWindow.Patreon.cs:842: a link that throws says "Failed to link Discord account." with the
    /// provider capitalised, then the exception text (lane z21).</summary>
    [Fact]
    public Task LinkThatThrowsNamesTheProviderCapitalisedAsWpf() => RunAsync(async (_, section, s, _) =>
    {
        s.UnifiedId = "u-test";
        s.HasLinkedDiscord = false;
        using var server = new LinkServer(true);
        AccountSeed.Seed(p => new ProviderSubscription(p, () => s), p => new DiscordAccount(() => p, () => s, server));
        var oldProbe = LoginDialog.ProxyReachable;
        var oldTell = AccountSettingsSection.Tell;
        var bodies = new List<string>();
        LoginDialog.ProxyReachable = _ => Task.FromResult(true);
        AccountSettingsSection.Tell = (_, _, body, _) => { bodies.Add(body); return Task.CompletedTask; };
        section.OpenProviderForTest = _ => throw new InvalidOperationException("boom");
        try
        {
            await section.LinkAsync("discord", section.FindControl<Button>("BtnLinkDiscord")!, "TxtBtnLinkDiscord").WaitAsync(TimeSpan.FromSeconds(15));
            var body = Assert.Single(bodies);
            Assert.StartsWith(Loc.GetF("account_link_failed_generic", "Discord") + "\n\n", body);
            Assert.EndsWith("boom", body);
            Assert.True(section.FindControl<Button>("BtnLinkDiscord")!.IsEnabled);
        }
        finally
        {
            LoginDialog.ProxyReachable = oldProbe;
            AccountSettingsSection.Tell = oldTell;
            section.OpenProviderForTest = null;
        }
    });

}
