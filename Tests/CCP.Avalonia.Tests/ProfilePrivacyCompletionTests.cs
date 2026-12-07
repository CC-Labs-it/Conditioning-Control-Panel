using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Input.Platform;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Newtonsoft.Json;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class ProfilePrivacyCompletionTests
{
    private static Task Run(Func<MainShellWindow, DiscordTabView, Task> test) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            var oldSettings = CoreSettings.ServiceProvider;
            var oldGet = CoreSecrets.RetrieveProvider;
            var oldSet = CoreSecrets.StoreProvider;
            var settings = new SettingsService { SaveDebounceDueTimeMilliseconds = System.Threading.Timeout.Infinite };
            CoreSettings.ServiceProvider = () => settings;
            var secrets = new Dictionary<string, string?>
            {
                ["discord_auth"] = JsonConvert.SerializeObject(new DiscordTokenData { AccessToken = "test", ExpiresAt = DateTime.UtcNow.AddHours(1) }),
                ["discord_cache"] = JsonConvert.SerializeObject(new DiscordCachedState { UserId = "123456", CacheExpiresAt = DateTime.UtcNow.AddHours(1) }),
            };
            CoreSecrets.RetrieveProvider = key => secrets.GetValueOrDefault(key);
            CoreSecrets.StoreProvider = (key, value) => secrets[key] = value;
            StartupLadder.ResetForTests();
            MainShellWindow? shell = null;
            try
            {
                Assert.True(AccountSeed.Seed(p => new ProviderSubscription(p, () => settings.Current)));
                shell = new MainShellWindow();
                var tab = shell.FindControl<DiscordTabView>("DiscordTab")!;
                await test(shell, tab);
            }
            finally
            {
                shell?.Close();
                StartupLadder.ResetForTests();
                CoreSettings.ServiceProvider = oldSettings;
                CoreSecrets.RetrieveProvider = oldGet;
                CoreSecrets.StoreProvider = oldSet;
                AccountSeed.Seed();
            }
        });

    [Fact]
    public Task LinkNoticeUsesTheLongLivedPanelsAccountFlowAndTracksLinkedState() => Run((shell, tab) =>
    {
        CoreSettings.Current.OfflineMode = false;
        CoreSettings.Current.HasLinkedDiscord = false;
        tab.RefreshPrivacyActions();
        Assert.True(tab.FindControl<Border>("ProfileLinkNotice")!.IsVisible);
        var calls = 0;
        tab.PrivacyPanel.DiscordAction = host => { Assert.Same(shell, host); calls++; return Task.CompletedTask; };
        shell.Show();
        tab.FindControl<Button>("BtnProfileLinkNotice")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, calls);
        CoreSettings.Current.HasLinkedDiscord = true;
        shell.UpdateQuickLoginUI();
        Assert.False(tab.FindControl<Border>("ProfileLinkNotice")!.IsVisible);
        return Task.CompletedTask;
    });

    [Fact]
    public Task OwnCardLinkDiscordShowsOnlySignedInWithoutDiscordAndUsesTheLoginFlow() => Run((shell, tab) =>
    {
        // WPF MainWindow.ProfileCard.cs:86-96: own card, signed in, no Discord session.
        var button = tab.FindControl<Button>("BtnProfileLinkDiscord")!;
        tab.DisplayOwnProfile();
        Assert.False(button.IsVisible); // the harness Discord session is live
        var oldLogin = CoreAccount.IsLoggedInProvider;
        try
        {
            CoreSecrets.RetrieveProvider = _ => null;
            AccountSeed.Seed();
            CoreSettings.Current.OfflineMode = false;
            CoreAccount.IsLoggedInProvider = () => true;
            tab.DisplayOwnProfile();
            Assert.True(button.IsVisible);
            var calls = 0;
            tab.PrivacyPanel.DiscordAction = host => { Assert.Same(shell, host); calls++; return Task.CompletedTask; };
            shell.Show();
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, calls); // WPF DiscordTabView.xaml:712 uses BtnDiscordTabLogin_Click
            CoreSettings.Current.UserDisplayName = "me";
            tab.DisplayProfileEntry(new LeaderboardRow { DisplayName = "other" });
            Assert.False(button.IsVisible);
            tab.DisplayOwnProfile();
            CoreAccount.IsLoggedInProvider = () => false;
            shell.UpdateQuickLoginUI();
            Assert.False(button.IsVisible);
        }
        finally { CoreAccount.IsLoggedInProvider = oldLogin; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task OwnDmConsentRepaintsImmediatelyAndClickUsesStoredId() => Run((shell, tab) =>
    {
        CoreSettings.Current.AllowDiscordDm = true;
        tab.PrivacyPanel.RefreshPrivacy();
        tab.DisplayOwnProfile();
        var button = tab.FindControl<Button>("BtnProfileDiscord")!;
        Assert.True(button.IsVisible);
        string? opened = null;
        tab.OpenDiscordProfile = url => { opened = url; return Task.FromResult(true); };
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("https://discord.com/users/123456", opened);
        tab.PrivacyPanel.FindControl<CheckBox>("ChkDiscordTabAllowDm")!.IsChecked = false;
        Assert.False(button.IsVisible);
        tab.PrivacyPanel.FindControl<CheckBox>("ChkDiscordTabAllowDm")!.IsChecked = true;
        Assert.True(button.IsVisible);
        tab.DisplayProfileEntry(new LeaderboardRow { DisplayName = "other" });
        Assert.False(button.IsVisible);
        tab.PrivacyPanel.FindControl<CheckBox>("ChkDiscordTabAllowDm")!.IsChecked = false;
        Assert.False(button.IsVisible); // Your consent must not put your DM action on another card.
        return Task.CompletedTask;
    });

    [Fact]
    public Task OtherCardWithoutANameSaysMessageOnDiscordNotTheRawId() => Run((shell, tab) =>
    {
        CoreSettings.Current.UserDisplayName = "me";
        tab.DisplayProfileEntry(new LeaderboardRow { DisplayName = "", DiscordId = "987654" });
        Assert.True(tab.FindControl<Button>("BtnProfileDiscord")!.IsVisible);
        Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("label_message_on_discord"),
            tab.FindControl<TextBlock>("TxtProfileDiscordId")!.Text); // WPF MainWindow.Browser.cs:2268
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public Task FailedDiscordOpenCopiesIdAndRestoresLabelAfter1500Ms(bool throws, bool changeCard) => Run(async (shell, tab) =>
    {
        shell.Show();
        CoreSettings.Current.UserDisplayName = "me";
        tab.DisplayProfileEntry(new LeaderboardRow { DisplayName = "other", DiscordId = "987654" });
        tab.OpenDiscordProfile = _ => throws ? Task.FromException<bool>(new InvalidOperationException("test")) : Task.FromResult(false);
        await shell.Clipboard!.SetTextAsync("untouched");
        var held = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tab.CopyFeedbackDelay = delay => { held.TrySetResult(delay); return release.Task; };
        var opening = tab.OpenProfileDiscordAsync();
        var label = tab.FindControl<TextBlock>("TxtProfileDiscordId")!;
        Assert.Equal(TimeSpan.FromMilliseconds(1500), await held.Task.WaitAsync(TimeSpan.FromSeconds(5))); // WPF MainWindow.Browser.cs:1746 holds feedback for 1500 ms.
        Assert.Equal("987654", await shell.Clipboard.TryGetTextAsync());
        Assert.False(opening.IsCompleted);
        Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("label_id_copied"), label.Text);
        if (changeCard) tab.DisplayProfileEntry(new LeaderboardRow { DisplayName = "next", DiscordId = "654321" });
        release.SetResult();
        await opening.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(changeCard ? "next" : "other", label.Text);
    });

    [Fact]
    public Task OwnLeaderboardCardKeepsServerDiscordIdWithoutLocalDiscordSession() => Run((shell, tab) =>
    {
        CoreSecrets.RetrieveProvider = _ => null;
        AccountSeed.Seed();
        Assert.True(string.IsNullOrEmpty(AccountSeed.Discord?.UserId));
        CoreSettings.Current.UserDisplayName = "me";
        CoreSettings.Current.AllowDiscordDm = true;
        tab.PrivacyPanel.RefreshPrivacy();
        tab.DisplayProfileEntry(new LeaderboardRow { DisplayName = "me", DiscordId = "987654" });
        var button = tab.FindControl<Button>("BtnProfileDiscord")!;
        Assert.True(button.IsVisible); // WPF MainWindow.Browser.cs:2263 uses entry even on your own row.
        Assert.Equal("987654", button.Tag);
        string? opened = null;
        tab.OpenDiscordProfile = url => { opened = url; return Task.FromResult(true); };
        tab.PrivacyPanel.FindControl<CheckBox>("ChkDiscordTabAllowDm")!.IsChecked = false;
        Assert.False(button.IsVisible);
        tab.PrivacyPanel.FindControl<CheckBox>("ChkDiscordTabAllowDm")!.IsChecked = true;
        Assert.True(button.IsVisible);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("https://discord.com/users/987654", opened);
        tab.DisplayOwnProfile(); // Local cards must not inherit a previously displayed server id.
        Assert.False(button.IsVisible);
        return Task.CompletedTask;
    });

    [Fact]
    public Task PanicDismissesOfferWithoutGrantingConsent() => Run(async (shell, tab) =>
    {
        CoreSettings.Current.DiscordShareAchievements = false;
        shell.Show();
        var ask = shell.OfferAchievementSharingAfterDiscordLink(userAsked: true);
        Assert.False(ask.IsCompleted);
        var stop = Assert.Single(PanicSurfaces.All, surface => surface.Id == "discord-share-prompt");
        stop.Stop(shell);
        await ask;
        Assert.False(CoreSettings.Current.DiscordShareAchievements);
    });
}
