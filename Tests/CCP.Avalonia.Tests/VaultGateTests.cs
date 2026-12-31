using System;
using System.Linq;
using System.Collections.Concurrent;
using ConditioningControlPanel.Services.Funnel;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Vault;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Main fbe161de2 et al.: a padlock opens the vault gate card, not Settings · Account.</summary>
public sealed class VaultGateTests
{
    [Theory]
    [InlineData("quest_reroll_daily_none_free")]
    [InlineData("quest_reroll_weekly_none_free")]
    [InlineData("intake")]
    public Task SpentPassAndRerollToastsOpenPricedCards(string route) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureAvalonia();
        var shell = new MainShellWindow();
        var host = new StackPanel();
        global::ConditioningControlPanel.Avalonia.App.Notifications.AttachHost(host);
        var oldReconnect = TierGate.ReconnectIsTheAnswerProvider;
        var oldPremium = CoreEntitlement.HasPremiumProvider;
        var oldLogin = CoreAccount.IsLoggedInProvider;
        var oldLab = CoreAccount.HasLabAccessProvider;
        var oldAccountPremium = CoreAccount.HasPremiumAccessProvider;
        // IntakePassService reads CoreSettings.Service; with no provider CoreSettings.Current is a fallback it never sees.
        var oldProvider = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var settings = CoreSettings.Current;
        var spent = (settings.IntakePassSpentWeek, settings.IntakePassSpentUtc);
        var oldQuests = global::ConditioningControlPanel.Avalonia.App.Quests;
        var dir = System.IO.Directory.CreateTempSubdirectory("ccp-vaultgate-reroll-").FullName;
        try
        {
            TierGate.ReconnectIsTheAnswerProvider = () => false;
            CoreEntitlement.HasPremiumProvider = () => false;
            CoreAccount.IsLoggedInProvider = () => true;
            CoreAccount.HasLabAccessProvider = () => false;
            CoreAccount.HasPremiumAccessProvider = () => false;
            var board = new QuestService(null, dir);
            board.Progress.DailyQuests = new System.Collections.Generic.List<ActiveQuest> { new("pop_parade_d"), new("flash_rush_d"), new("spiral_sink_d") };
            board.Progress.WeeklyQuest = new ActiveQuest("flash_monsoon_w");
            global::ConditioningControlPanel.Avalonia.App.Quests = board;
            var quests = new QuestsTabView();
            shell.Content = quests;
            shell.Show();
            shell.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            // The board was painted with a reroll left; the budget runs out before the click (WPF RerollDailySlot / BtnRerollWeekly_Click).
            board.Progress.DailyRerollsUsed = 99;
            board.Progress.WeeklyRerollsUsed = 99;
            var buttons = new[]
            {
                ("quest_reroll_daily_none_free", quests.FindControl<DailyQuestCard>("DailyCard0")!.FindControl<Button>("BtnReroll")!),
                ("quest_reroll_weekly_none_free", quests.FindControl<Button>("BtnRerollWeekly")!),
            };
            foreach (var (key, button) in buttons.Where(b => b.Item1 == route))
            {
                Assert.True(button.IsEnabled);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.Contains(host.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == Loc.Get(key));
                Click(host, Loc.Get("quest_reroll_see_basic"));
                Assert.Contains(Loc.Get("vaultgate_chip_vault"), Texts(VaultGateDialog.Open!));
                VaultGateDialog.Open!.Close();
                host.Children.Clear();
            }
            if (route == "intake")
            {
                settings.IntakePassSpentWeek = IntakePassService.CurrentWeekKey();
                settings.IntakePassSpentUtc = DateTime.UtcNow;
                var intake = new GradedIntakeTabView();
                shell.Content = intake;
                shell.UpdateLayout();
                intake.BtnStartIntake_Click(null, new RoutedEventArgs());
                Click(host, Loc.Get("intake_gate_spent_cta"));
                // WPF MainWindow.Lab.cs:183: tier 1, because unlimited runs are HasPremiumAccess.
                Assert.Contains(Loc.Get("vaultgate_chip_vault"), Texts(VaultGateDialog.Open!));
            }
        }
        finally
        {
            TierGate.ReconnectIsTheAnswerProvider = oldReconnect;
            CoreEntitlement.HasPremiumProvider = oldPremium;
            CoreAccount.IsLoggedInProvider = oldLogin;
            CoreAccount.HasLabAccessProvider = oldLab;
            CoreAccount.HasPremiumAccessProvider = oldAccountPremium;
            (settings.IntakePassSpentWeek, settings.IntakePassSpentUtc) = spent;
            CoreSettings.ServiceProvider = oldProvider;
            global::ConditioningControlPanel.Avalonia.App.Quests = oldQuests;
            VaultGateDialog.Open?.Close();
            shell.Close();
            global::ConditioningControlPanel.Avalonia.App.Notifications.AttachHost(new StackPanel());
            try { System.IO.Directory.Delete(dir, true); } catch { }
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task SpentMomentCardUsesRequestedTierAndReconnectsDeadGrants() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureAvalonia();
        var shell = new MainShellWindow();
        var old = TierGate.ReconnectIsTheAnswerProvider;
        var oldLd = LockdownService.Current;
        var reconnects = 0;
        shell.ReconnectFromGateOverride = () => { reconnects++; return Task.CompletedTask; };
        try
        {
            TierGate.ReconnectIsTheAnswerProvider = () => false;
            shell.OpenPricedCard("gradedintake", 2);
            Assert.Contains(Loc.Get("vaultgate_chip_lab"), Texts(VaultGateDialog.Open!));
            VaultGateDialog.Open!.Close();
            shell.OpenPricedCard("quest_reroll", 1);
            Assert.Contains(Loc.Get("vaultgate_chip_vault"), Texts(VaultGateDialog.Open!));
            VaultGateDialog.Open!.Close();
            TierGate.ReconnectIsTheAnswerProvider = () => true;
            shell.OpenPricedCard("gradedintake", 1);
            shell.OpenPricedCard("quest_reroll", 1);
            Assert.Equal(2, reconnects);
            Assert.Null(VaultGateDialog.Open);
            using var lockdown = new LockdownService();
            LockdownService.Current = lockdown;
            lockdown.Activate(TimeSpan.FromMinutes(5));
            shell.OpenPricedCard("gradedintake", 1);
            Assert.Equal(2, reconnects);
            TierGate.ReconnectIsTheAnswerProvider = () => false;
            shell.OpenPricedCard("quest_reroll", 1);
            Assert.Null(VaultGateDialog.Open);
        }
        finally { LockdownService.Current = oldLd; TierGate.ReconnectIsTheAnswerProvider = old; VaultGateDialog.Open?.Close(); shell.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task PadlockOpensTheCardAndItsLinksClick() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureAvalonia();
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            var remote = shell.Named<RemoteControlTabView>("RemoteControlTab")!;
            var unlock = remote.GetLogicalDescendants().OfType<Button>()
                .Single(b => b.Content is IconLabel { Key: "gate_unlock_with_patreon" });
            unlock.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            var card = VaultGateDialog.Open;
            Assert.NotNull(card);
            Assert.Contains(Loc.GetF("vaultgate_title_vault", Loc.Get("tab_remote_control")), Texts(card!));
            Assert.Contains(Loc.Get("vaultgate_basic_8"), Texts(card!));
            Assert.NotEqual("appsettings", shell.CurrentTab);   // the old jump to Settings - Account is gone

            // "Sign in" is the account door, as WPF's ShowAppInfoPopup.
            Click(card!, Loc.Get("vaultgate_signin"));
            Assert.Equal("appsettings", shell.CurrentTab);
            Assert.Null(VaultGateDialog.Open);
            unlock.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            card = VaultGateDialog.Open;

            // 99f48bc22: the links are buttons and click; Compare -> Yearly -> Back -> Close.
            Click(card!, Loc.Get("vaultgate_compare"));
            Assert.Contains(Loc.Get("vaultgate_compare_title"), Texts(card!));
            Assert.Contains(Loc.Get("vaultgate_prime_7"), Texts(card!));
            Click(card!, Loc.GetF("vaultgate_billing_yearly", PlanCatalog.YearlyOffPercent(PlanCatalog.Current.Basic)));
            Assert.Contains(Loc.Get("vaultgate_yearly_note"), Texts(card!));
            Click(card!, Loc.Get("vaultgate_back"));
            // The offer comes back when the fade-out animation ends; a loaded Linux runner can take longer than the fade (run 47844052090).
            for (var waited = 0; waited < 5000 && !Texts(card!).Contains(Loc.Get("vaultgate_signin")); waited += 50) await Task.Delay(50);
            Assert.Contains(Loc.Get("vaultgate_signin"), Texts(card!));
            Click(card!, Loc.Get("vaultgate_close"));
            Assert.Null(VaultGateDialog.Open);
        }
        finally { VaultGateDialog.Open?.Close(); shell.Close(); }
    });

    [Fact]
    public Task SaleStrikesTheMonthlyPriceOnTheCoveredTier() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureAvalonia();
        try
        {
            VaultGateDialog.Sale = new VaultSaleInfo(20, null, new[] { 1 });
            var card = VaultGateDialog.ShowOffer(null, null, 2, () => { });
            Dispatcher.UIThread.RunJobs();
            // Lab card: the sale covers Basic only, so no strike and the Prime chip.
            Assert.Contains(Loc.Get("vaultgate_chip_lab"), Texts(card));
            Assert.DoesNotContain(card.GetVisualDescendants().OfType<TextBlock>(), t => "struck".Equals(t.Tag));

            card = VaultGateDialog.ShowOffer(null, "lockdown", 1, () => { });
            Dispatcher.UIThread.RunJobs();
            var cur = VaultOffer.HeadlineCurrency();   // WPF 5265111bc: the plan list's headline currency
            var struck = card.GetVisualDescendants().OfType<TextBlock>().Single(t => "struck".Equals(t.Tag));
            Assert.Equal(VaultOffer.Money(VaultOffer.PriceFor(1, cur).MonthlyCents, cur), struck.Text);
            Assert.Contains(Loc.Get("vaultgate_sale_first"), Texts(card));
            VaultGateDialog.Sale = new VaultSaleInfo(20, DateTime.UtcNow.AddDays(2), new[] { 1 });
            Click(card, Loc.Get("vaultgate_compare"));
            var basic = card.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "BasicSale");
            var prime = card.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "PrimeSale");
            Assert.Equal(2, basic.Children.Count); Assert.Equal(Loc.GetF("vaultgate_sale_line", 20, VaultOffer.Money(VaultOffer.PriceFor(1, cur).MonthlyCents, cur)), ((TextBlock)basic.Children[0]).Text);
            Assert.Empty(prime.Children); Assert.Equal(Loc.GetF("vaultgate_sale_ends", VaultSale.EndsText(VaultGateDialog.Sale!)!), ((TextBlock)basic.Children[1]).Text);
            Assert.DoesNotContain(card.GetVisualDescendants().OfType<Border>().Where(b => b.Name == "PriceStamp").SelectMany(b => b.GetVisualDescendants().OfType<TextBlock>()), t => basic.Children.OfType<TextBlock>().Any(sale => sale.Text == t.Text));
            Click(card, Loc.Get("vaultgate_billing_yearly"));
            Assert.Empty(basic.Children);
            Click(card, Loc.Get("vaultgate_billing_monthly"));
            Assert.Equal(2, basic.Children.Count);
        }
        finally { VaultGateDialog.Sale = null; VaultGateDialog.Open?.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task SeeTiersOpensTheCardAtTheDoorsTierAndReconnectReplacesItForADeadGrant() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureAvalonia();
        var shell = new MainShellWindow();
        var s = CoreSettings.Current;
        var (oldId, oldLinked, oldProvider, oldPremium) = (s.UnifiedId, s.HasLinkedPatreon, TierGate.ReconnectIsTheAnswerProvider, CoreAccount.HasPremiumAccessProvider);
        try
        {
            shell.Show();
            var reconnects = 0;
            shell.ReconnectFromGateOverride = () => { reconnects++; return Task.CompletedTask; };
            TierGate.ReconnectIsTheAnswerProvider = MainShellWindow.ReconnectIsTheAnswerNow;   // as App.axaml.cs seeds it
            CoreAccount.HasPremiumAccessProvider = () => false;
            s.UnifiedId = null;
            s.HasLinkedPatreon = false;
            var verdict = new TierVerdict(false, "Down the Rabbit Hole", PatreonTier.Level2, "refused");

            var toasts = Toasts(out var host);
            shell.ShowTierDenied(verdict, toasts);
            Click(host, Loc.Get("tiergate_see_tiers"));
            Assert.Contains(Loc.Get("vaultgate_chip_lab"), Texts(VaultGateDialog.Open!));
            VaultGateDialog.Open!.Close();

            // Linked server-side, no grant on this PC, no premium: Core PatreonReconnectRule says Reconnect.
            s.UnifiedId = "u-1";
            s.HasLinkedPatreon = true;
            toasts = Toasts(out host);
            shell.ShowTierDenied(verdict, toasts);
            Assert.Contains(host.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == Loc.Get("tiergate_denied_reconnect"));
            Click(host, Loc.Get("tiergate_reconnect_action"));
            Assert.Equal(1, reconnects);
            var unlock = shell.Named<RemoteControlTabView>("RemoteControlTab")!.GetLogicalDescendants().OfType<Button>()
                .Single(b => b.Content is IconLabel { Key: "gate_unlock_with_patreon" });
            unlock.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2, reconnects);
            Assert.Null(VaultGateDialog.Open);
        }
        finally
        {
            (s.UnifiedId, s.HasLinkedPatreon) = (oldId, oldLinked);
            (TierGate.ReconnectIsTheAnswerProvider, CoreAccount.HasPremiumAccessProvider) = (oldProvider, oldPremium);
            VaultGateDialog.Open?.Close();
            shell.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task PadlockAndVaultCardsRefuseUnderLockdown() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureAvalonia();
        var shell = new MainShellWindow();
        var (oldLd, oldProvider) = (LockdownService.Current, TierGate.ReconnectIsTheAnswerProvider);
        try
        {
            shell.Show();
            var unlock = shell.Named<RemoteControlTabView>("RemoteControlTab")!.GetLogicalDescendants().OfType<Button>()
                .Single(b => b.Content is IconLabel { Key: "gate_unlock_with_patreon" });
            shell.ShowTab("achievements");
            var ld = LockdownService.Current = new LockdownService();
            ld.Activate(TimeSpan.FromMinutes(30));
            unlock.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            shell.OpenExclusiveFeature("remotecontrol");
            shell.ShowVaultGate(null, 1);
            Assert.Null(VaultGateDialog.Open);
            // The padlock refuses before either branch: not even the Reconnect sign-in opens.
            var reconnects = 0;
            shell.ReconnectFromGateOverride = () => { reconnects++; return Task.CompletedTask; };
            TierGate.ReconnectIsTheAnswerProvider = () => true;
            unlock.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(0, reconnects);
            TierGate.ReconnectIsTheAnswerProvider = oldProvider;
            Assert.Equal("achievements", shell.CurrentTab);

            ld.Deactivate();
            shell.OpenExclusiveFeature("remotecontrol");
            Assert.Equal("remotecontrol", shell.CurrentTab);
            unlock.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.NotNull(VaultGateDialog.Open);
        }
        finally { (LockdownService.Current, TierGate.ReconnectIsTheAnswerProvider) = (oldLd, oldProvider); VaultGateDialog.Open?.Close(); shell.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task InviteWeekLastDayCardOpensOncePerWeek() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureAvalonia();
        var shell = new MainShellWindow();
        var s = CoreSettings.Current;
        var (oldUntil, oldSeen) = (s.InviteGrantUntil, s.SeenFeatureIntros.ToList());
        try
        {
            s.InviteGrantUntil = DateTime.UtcNow.AddHours(10);
            var key = VaultOffer.InviteEndingOwed(s.InviteGrantUntil, DateTime.UtcNow, true, null)!;
            s.SeenFeatureIntros.Remove(key);
            shell.MaybeShowInviteEnding();
            Dispatcher.UIThread.RunJobs();
            if (VaultGateDialog.Open == null)   // a quiet window parks it in the Inbox instead
                StartupLadder.Inbox.Items.Single(i => i.Key == "intro:" + key).Open!();
            Assert.Contains(Loc.Get("vaultgate_ending_title"), Texts(VaultGateDialog.Open!));
            Assert.Contains(key, s.SeenFeatureIntros);
            VaultGateDialog.Open!.Close();
            shell.MaybeShowInviteEnding();
            Assert.Null(VaultGateDialog.Open);
        }
        finally
        {
            s.InviteGrantUntil = oldUntil;
            s.SeenFeatureIntros.Clear();
            s.SeenFeatureIntros.AddRange(oldSeen);
            VaultGateDialog.Open?.Close();
            shell.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task CardLinksShowAKeyboardFocusOutline() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureAvalonia();
        var card = VaultGateDialog.ShowOffer(null, null, 1, () => { });
        try
        {
            Dispatcher.UIThread.RunJobs();
            var link = card.GetVisualDescendants().OfType<Button>()
                .First(b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == Loc.Get("vaultgate_compare")));
            var presenter = link.GetVisualDescendants().OfType<global::Avalonia.Controls.Presenters.ContentPresenter>().First();
            Assert.True(link.Focusable);
            Assert.Equal(default, presenter.BorderThickness);
            link.Focus(global::Avalonia.Input.NavigationMethod.Tab);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new Thickness(1), presenter.BorderThickness);
        }
        finally { card.Close(); }
        return Task.CompletedTask;
    });

    /// <summary>WPF 750e76812: under every Patreon button a link opens the site's card / PayPal checkout for that plan.</summary>
    [Fact]
    public Task EveryPayButtonAlsoOffersTheCardCheckoutForItsPlan() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureAvalonia();
        var opened = new System.Collections.Generic.List<string>();
        var previous = VaultGateDialog.Launch;
        VaultGateDialog.Launch = t => { opened.Add(t); return true; };   // never a real URL
        string Url(string plan) => string.Format(VaultGateDialog.CardUrlFormat, plan);
        try
        {
            var card = VaultGateDialog.ShowOffer(null, null, 2, () => { });   // Lab card -> prime
            Dispatcher.UIThread.RunJobs();
            Click(card, Loc.Get("vaultgate_or_card"));
            Assert.Null(VaultGateDialog.Open);

            card = VaultGateDialog.ShowOffer(null, null, 1, () => { });       // Vault card -> basic
            Dispatcher.UIThread.RunJobs();
            Click(card, Loc.Get("vaultgate_or_card"));

            card = VaultGateDialog.ShowOffer(null, null, 1, () => { });       // Compare: one link per tier column
            Dispatcher.UIThread.RunJobs();
            Click(card, Loc.Get("vaultgate_compare"));
            var links = card.GetVisualDescendants().OfType<Button>()
                .Where(b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == Loc.Get("vaultgate_or_card"))).ToList();
            Assert.Equal(2, links.Count);
            Assert.All(links, l => Assert.True(l.Focusable));
            Assert.All(links, l => Assert.Equal(TextAlignment.Center, ((TextBlock)l.Content!).TextAlignment));   // WPF centres wrapped lines
            links[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            card = VaultGateDialog.ShowEnding(null, DateTime.UtcNow.AddDays(2), () => { });   // Keep Basic -> basic
            Dispatcher.UIThread.RunJobs();
            Click(card, Loc.Get("vaultgate_or_card"));

            Assert.Equal(new[] { Url("prime"), Url("basic"), Url("prime"), Url("basic") }, opened);
            Assert.Equal("https://app.cclabs.app/subscribe?plan=basic&from=panel", Url("basic"));
        }
        finally { VaultGateDialog.Launch = previous; VaultGateDialog.Open?.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task BitcoinIsAvailableOnEveryFaceAndCountsTheClick() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureAvalonia();
        var lines = new ConcurrentQueue<string>();
        var oldRoot = FunnelBeacon.BaseUrlOverride;
        var oldSend = FunnelBeacon.SendOverride;
        var oldLaunch = VaultGateDialog.Launch;
        var opened = new System.Collections.Generic.List<string>();
        FunnelBeacon.BaseUrlOverride = "https://proxy.test";
        FunnelBeacon.SendOverride = (_, body) => { lines.Enqueue(body); return Task.CompletedTask; };
        VaultGateDialog.Launch = url => { opened.Add(url); return true; };
        try
        {
            void Check(VaultGateDialog dialog, int count, bool stacked)
            {
                Dispatcher.UIThread.RunJobs();
                var buttons = dialog.GetVisualDescendants().OfType<Button>().ToList();
                var coins = buttons.Where(b => b.Content is TextBlock t && t.Text == Loc.Get("vaultgate_or_crypto")).ToList();
                Assert.Equal(count, coins.Count);
                Assert.Equal(count, buttons.Count(b => b.Content is TextBlock t && t.Text == Loc.Get("vaultgate_or_card")));
                Assert.All(coins, coin => { Assert.Equal(Loc.Get("vaultgate_crypto_tip"), ToolTip.GetTip(coin)); Assert.True(coin.Focusable); });
                if (stacked) Assert.All(coins, coin => Assert.Equal(new Thickness(0, 4, 0, 0), coin.Margin));
            }
            var dialog = VaultGateDialog.ShowOffer(null, null, 1, () => { });
            Check(dialog, 1, false);
            Click(dialog, Loc.Get("vaultgate_compare"));
            Check(dialog, 2, true);
            Click(dialog, Loc.Get("vaultgate_or_crypto"));
            Assert.Null(VaultGateDialog.Open);
            Assert.Equal(PlanCatalog.CryptoPassUrl, Assert.Single(opened));
            for (var i = 0; i < 100 && !lines.Contains("cta_clicked|panel|vault|crypto"); i++) await Task.Delay(10);
            Assert.Contains("cta_clicked|panel|vault|crypto", lines);
            dialog = VaultGateDialog.ShowEnding(null, DateTime.UtcNow.AddDays(2), () => { });
            Check(dialog, 1, false);
        }
        finally
        {
            VaultGateDialog.Open?.Close();
            FunnelBeacon.BaseUrlOverride = oldRoot;
            FunnelBeacon.SendOverride = oldSend;
            VaultGateDialog.Launch = oldLaunch;
        }
    });

    [Theory]
    [InlineData("prices")]
    [InlineData("hints")]
    [InlineData("links")]
    [InlineData("billing")]
    public Task PlanRefreshRepaintsHintsAndEveryCheckoutUsesItsTier(string check) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureAvalonia();
        PlanCatalog.Reset();
        var launch = VaultGateDialog.Launch;
        var baseUrl = ConditioningControlPanel.Services.Invites.InviteApi.DefaultBaseUrl;
        var opened = new System.Collections.Generic.List<string>();
        VaultGateDialog.Launch = url => { opened.Add(url); return true; };
        ConditioningControlPanel.Services.Invites.InviteApi.DefaultBaseUrl = () => null;
        VaultGateDialog.Sale = null;
        var card = new VaultGateDialog();
        try
        {
            card.Show();
            var plans = PlanCatalog.Fallback with
            {
                Basic = PlanCatalog.Fallback.Basic with { MonthlyCents = 1000, MonthlyEurCents = 800, YearlyCents = 9000,
                    PatreonUrl = "https://www.patreon.com/checkout/CodeBambi?rid=101",
                    WebUrl = "https://app.cclabs.app/subscribe?plan=basic&offer=test" },
                Prime = PlanCatalog.Fallback.Prime with { PatreonUrl = "https://www.patreon.com/checkout/CodeBambi?rid=202" },
            };
            var body = PlanCatalog.ToWire(plans);
            body["basic"]!["web_url"] = plans.Basic.WebUrl;
            body["prime"]!["web_url"] = plans.Prime.WebUrl;
            PlanCatalog.FetchOverride = _ => Task.FromResult<string?>(body.ToString());
            await PlanCatalog.GetAsync("https://plans.test");
            await card.FillPlansAsync();
            Dispatcher.UIThread.RunJobs();
            if (check == "prices") { Assert.Contains("$10", Texts(card)); return; }
            if (check == "hints")
            {
                Assert.Contains(Loc.GetF("vaultgate_price_eur", "€8"), Texts(card));
                Assert.Contains(Loc.GetF("vaultgate_yearly_hint", "$90", 25), Texts(card));
                return;
            }
            if (check == "billing")
            {
                Click(card, Loc.Get("vaultgate_compare"));
                var yearly = Loc.GetF("vaultgate_billing_yearly", 25);
                Assert.Contains(yearly, Texts(card));
                Click(card, yearly);
                Assert.Contains("$90", Texts(card));
                Assert.Contains(yearly, Texts(card));
                return;
            }
            Click(card, Loc.Get("vaultgate_open_vault"));
            Assert.Equal(plans.Basic.PatreonUrl, Assert.Single(opened));

            card = VaultGateDialog.ShowOffer(null, null, 2, () => { });
            Click(card, Loc.Get("vaultgate_open_lab"));
            Assert.Equal(plans.Prime.PatreonUrl, opened.Last());
            card = VaultGateDialog.ShowOffer(null, null, 1, () => { });
            Click(card, Loc.Get("vaultgate_or_card"));
            Assert.Equal(plans.Basic.WebUrl + "&from=panel", opened.Last());

            card = VaultGateDialog.ShowOffer(null, null, 1, () => { });
            Click(card, Loc.Get("vaultgate_compare"));
            Assert.DoesNotContain(Loc.GetF("vaultgate_price_eur", "€8"), Texts(card));
            Click(card, Loc.GetF("vaultgate_choose", Loc.Get("vaultgate_tier_lab_name")));
            Assert.Equal(plans.Prime.PatreonUrl, opened.Last());
            card = VaultGateDialog.ShowEnding(null, DateTime.UtcNow.AddHours(12), () => { });
            Assert.Contains(Loc.GetF("vaultgate_price_eur", "€8"), Texts(card));
            Click(card, Loc.Get("vaultgate_ending_keep"));
            Assert.Equal(plans.Basic.PatreonUrl, opened.Last());
        }
        finally
        {
            card.Close();
            VaultGateDialog.Launch = launch;
            ConditioningControlPanel.Services.Invites.InviteApi.DefaultBaseUrl = baseUrl;
            PlanCatalog.Reset();
            VaultGateDialog.Sale = null;
        }
    });

    [Fact]
    public Task CatalogSaleReplacesNormalHints() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureAvalonia();
        PlanCatalog.Reset();
        var card = new VaultGateDialog();
        try
        {
            var body = PlanCatalog.ToWire(PlanCatalog.Fallback);
            body["sale"] = Newtonsoft.Json.Linq.JObject.Parse("{\"active\":true,\"percent\":20,\"tiers\":[\"basic\"]}");
            PlanCatalog.FetchOverride = _ => Task.FromResult<string?>(body.ToString());
            await PlanCatalog.GetAsync("https://plans.test");
            await card.FillPlansAsync();
            card.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(20, VaultGateDialog.Sale?.Percent);
            Assert.Contains("$6", Texts(card));
            Assert.DoesNotContain(Loc.GetF("vaultgate_price_eur", "€6"), Texts(card));
        }
        finally { card.Close(); PlanCatalog.Reset(); VaultGateDialog.Sale = null; }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ServerNoSaleClearsCachedSaleAndNeverReadsLegacy(bool cached) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureAvalonia();
        PlanCatalog.Reset();
        var baseUrl = ConditioningControlPanel.Services.Invites.InviteApi.DefaultBaseUrl;
        var readUtc = typeof(VaultGateDialog).GetField("_saleReadUtc",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var oldReadUtc = readUtc.GetValue(null);
        using var server = new CCP.Tests.Shared.FakeServer();
        server.Handle = c => CCP.Tests.Shared.FakeServer.Send(c, System.Text.Encoding.UTF8.GetBytes(
            "{\"active\":true,\"percent\":20,\"tiers\":[\"basic\"]}"));
        ConditioningControlPanel.Services.Invites.InviteApi.DefaultBaseUrl = () => server.Prefix.TrimEnd('/');
        VaultGateDialog.Sale = cached ? new VaultSaleInfo(20, null, new[] { 1 }) : null;
        readUtc.SetValue(null, cached ? DateTime.UtcNow : DateTime.MinValue);
        var card = new VaultGateDialog();
        try
        {
            // A valid server response explicitly removes the sale, even if the legacy route disagrees.
            PlanCatalog.FetchOverride = _ => Task.FromResult<string?>(PlanCatalog.ToWire(PlanCatalog.Fallback).ToString());
            await PlanCatalog.GetAsync(server.Prefix);
            Assert.True(PlanCatalog.Current.FromServer);
            Assert.Null(PlanCatalog.Current.Sale);
            await card.FillPlansAsync();
            card.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(VaultGateDialog.Sale);
            Assert.Empty(server.Requests);
            Assert.Contains("$7.50", Texts(card));
            Assert.DoesNotContain(Loc.Get("vaultgate_sale_first"), Texts(card));
        }
        finally
        {
            card.Close();
            ConditioningControlPanel.Services.Invites.InviteApi.DefaultBaseUrl = baseUrl;
            readUtc.SetValue(null, oldReadUtc);
            PlanCatalog.Reset();
            VaultGateDialog.Sale = null;
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task DisabledProxyWithColdCacheNeverReadsPlans(bool ending) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureAvalonia();
        PlanCatalog.Reset();
        var baseUrl = ConditioningControlPanel.Services.Invites.InviteApi.DefaultBaseUrl;
        var reads = 0;
        ConditioningControlPanel.Services.Invites.InviteApi.DefaultBaseUrl = () => null;
        CoreSettings.Current.OfflineMode = false;
        PlanCatalog.FetchOverride = _ =>
        {
            reads++;
            return Task.FromResult<string?>(PlanCatalog.ToWire(PlanCatalog.Fallback).ToString());
        };
        VaultGateDialog? card = null;
        try
        {
            card = ending ? VaultGateDialog.ShowEnding(null, DateTime.UtcNow.AddHours(12), () => { })
                : VaultGateDialog.ShowOffer(null, null, 1, () => { });
            await card.FillPlansAsync();
            Assert.Equal(0, reads);
            Assert.Same(PlanCatalog.Fallback, PlanCatalog.Current);
            Assert.Contains("$7.50", Texts(card));
        }
        finally
        {
            card?.Close();
            ConditioningControlPanel.Services.Invites.InviteApi.DefaultBaseUrl = baseUrl;
            PlanCatalog.Reset();
        }
    });

    [Fact]
    public Task PlanRefreshFailureLeavesTheFallbackCardUsable() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureAvalonia();
        PlanCatalog.Reset();
        var baseUrl = ConditioningControlPanel.Services.Invites.InviteApi.DefaultBaseUrl;
        var launch = VaultGateDialog.Launch;
        string? opened = null;
        VaultGateDialog.Launch = url => { opened = url; return true; };
        ConditioningControlPanel.Services.Invites.InviteApi.DefaultBaseUrl = () => throw new InvalidOperationException("proxy unavailable");
        var card = new VaultGateDialog();
        try
        {
            await card.FillPlansAsync();
            card.Show();
            Assert.Contains("$7.50", Texts(card));
            Click(card, Loc.Get("vaultgate_open_vault"));
            Assert.Equal(PlanCatalog.Fallback.Basic.PatreonUrl, opened);
        }
        finally
        {
            card.Close();
            VaultGateDialog.Launch = launch;
            ConditioningControlPanel.Services.Invites.InviteApi.DefaultBaseUrl = baseUrl;
            PlanCatalog.Reset();
        }
    });

    /// <summary>WPF MainWindow.QuestsTab.cs:96 OpenPricedCard: the spent toast's CTA opens the priced intake
    /// card, except for a patron whose grant died, who is sent to Reconnect instead. One test, one shell:
    /// two shells built around a seeded SettingsService break later VaultGate tests.</summary>
    [Fact]
    public Task SpentIntakeToastOpensThePricedIntakeCard() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureAvalonia();
        // The pass reads CoreSettings.Service (not CoreSettings.Current), so a service of our own is seeded
        // around each click only.
        var oldLockdown = LockdownService.Current;
        var lockdown = LockdownService.Current = new LockdownService();
        var prevSettings = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        var login = CoreAccount.IsLoggedInProvider;
        var lab = CoreAccount.HasLabAccessProvider;
        var premium = CoreAccount.HasPremiumAccessProvider;
        var provider = TierGate.ReconnectIsTheAnswerProvider;
        var reconnect = true;
        CoreAccount.HasPremiumAccessProvider = () => false;
        CoreAccount.IsLoggedInProvider = () => true;
        CoreAccount.HasLabAccessProvider = () => false;
        TierGate.ReconnectIsTheAnswerProvider = () => reconnect;
        var shell = new MainShellWindow();
        var reconnects = 0;
        shell.ReconnectFromGateOverride = () => { reconnects++; return Task.CompletedTask; };
        shell.Show();
        var host = new StackPanel();
        global::ConditioningControlPanel.Avalonia.App.Notifications.AttachHost(host);
        void ClickSpentCta(Action? beforeClick = null)
        {
            host.Children.Clear();
            CoreSettings.ServiceProvider = () => service;
            try { shell.Named<GradedIntakeTabView>("GradedIntakeTab")!.BtnStartIntake_Click(null, new RoutedEventArgs()); }
            finally { CoreSettings.ServiceProvider = prevSettings; }
            beforeClick?.Invoke();
            Click(host, Loc.Get("intake_gate_spent_cta"));
        }
        try
        {
            service.Current.IntakePassSpentWeek = IntakePassService.CurrentWeekKey();
            service.Current.IntakePassSpentUtc = DateTime.UtcNow;

            // A toast raised before Lockdown must refuse a later click, including Reconnect.
            ClickSpentCta(() => lockdown.Activate(TimeSpan.FromMinutes(30)));
            Assert.Equal(0, reconnects);
            Assert.Null(VaultGateDialog.Open);
            lockdown.Deactivate();

            ClickSpentCta();   // lapsed patron: Reconnect, no price card
            Assert.Equal(1, reconnects);
            Assert.Null(VaultGateDialog.Open);

            reconnect = false;
            ClickSpentCta();   // everyone else: the priced Basic intake card
            Assert.Equal(1, reconnects);
            Assert.NotNull(VaultGateDialog.Open);
            Assert.Contains(Loc.Get("vaultgate_chip_vault"), Texts(VaultGateDialog.Open!));
        }
        finally
        {
            lockdown.Deactivate();
            LockdownService.Current = oldLockdown;
            VaultGateDialog.Open?.Close();
            shell.Close();
            CoreSettings.ServiceProvider = prevSettings;
            CoreAccount.IsLoggedInProvider = login;
            CoreAccount.HasLabAccessProvider = lab;
            CoreAccount.HasPremiumAccessProvider = premium;
            TierGate.ReconnectIsTheAnswerProvider = provider;
            global::ConditioningControlPanel.Avalonia.App.Notifications.AttachHost(new StackPanel());
        }
        return Task.CompletedTask;
    });

    private static ConditioningControlPanel.Avalonia.Helpers.NotificationService Toasts(out StackPanel host)
    {
        var toasts = new ConditioningControlPanel.Avalonia.Helpers.NotificationService();
        toasts.AttachHost(host = new StackPanel());
        return toasts;
    }

    private static void Click(Panel host, string text)
    {
        host.GetLogicalDescendants().OfType<Button>().First(b => b.Content is TextBlock t && t.Text == text)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public Task FunnelCountsFeatureShowsAndBothCheckoutRails() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureAvalonia();
        var lines = new ConcurrentQueue<string>();
        var oldRoot = FunnelBeacon.BaseUrlOverride;
        var oldSend = FunnelBeacon.SendOverride;
        var oldLaunch = VaultGateDialog.Launch;
        FunnelBeacon.BaseUrlOverride = "https://proxy.test";
        FunnelBeacon.SendOverride = (_, body) => { lines.Enqueue(body); return Task.CompletedTask; };
        VaultGateDialog.Launch = _ => true;
        try
        {
            var card = VaultGateDialog.ShowOffer(null, "remote-control", 1, () => { });
            Click(card, Loc.Get("vaultgate_open_vault"));
            card = VaultGateDialog.ShowOffer(null, null, 2, () => { });
            Click(card, Loc.Get("vaultgate_or_card"));
            card = VaultGateDialog.ShowEnding(null, DateTime.UtcNow.AddHours(4), () => { });
            for (var i = 0; i < 100 && lines.Count < 5; i++) await Task.Delay(10);
            Assert.Contains("gate_shown|panel|remote_control|basic", lines);
            Assert.Contains("cta_clicked|panel|remote_control|patreon", lines);
            Assert.Contains("gate_shown|panel|vault|prime", lines);
            Assert.Contains("cta_clicked|panel|vault|web", lines);
            Assert.Contains("gate_shown|panel|invite_ending|basic", lines);
        }
        finally
        {
            VaultGateDialog.Open?.Close();
            FunnelBeacon.BaseUrlOverride = oldRoot;
            FunnelBeacon.SendOverride = oldSend;
            VaultGateDialog.Launch = oldLaunch;
        }
    });

    private static void EnsureAvalonia()
    {
        if (global::Avalonia.Application.Current is not null) return;
        global::Avalonia.AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
            .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
            .UseHeadless(new global::Avalonia.Headless.AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private static string?[] Texts(Window w) => w.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();

    private static void Click(Window w, string text)
    {
        var button = w.GetVisualDescendants().OfType<Button>()
            .First(b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }
}
