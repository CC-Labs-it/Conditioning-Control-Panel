using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Tours;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Fyp.Online;
using ConditioningControlPanel.Localization;
using Xunit;
namespace CCP.Avalonia.Tests;
public sealed class FeatureIntroUpgradeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunRestoresPatchNotesProvider(bool bodyThrows)
    {
        var original = CoreReleaseContent.PatchNotesProvider;
        Func<string?> sentinel = () => "original notes";
        CoreReleaseContent.PatchNotesProvider = sentinel;
        try
        {
            async Task Exercise() => await Run("old-version", _ =>
            {
                CoreReleaseContent.PatchNotesProvider = () => "";
                if (bodyThrows) throw new InvalidOperationException("test cleanup");
                return Task.CompletedTask;
            });
            if (bodyThrows) await Assert.ThrowsAsync<InvalidOperationException>(Exercise);
            else await Exercise();
            Assert.Same(sentinel, CoreReleaseContent.PatchNotesProvider);
        }
        finally { CoreReleaseContent.PatchNotesProvider = original; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task VersionBumpFiresBeforeStampEvenWithoutNotes(bool blankNotes) => Run("old-version", async shell =>
    {
        var calls = new List<(string moment, object? context, string seen)>();
        shell.UpgradeFire = (moment, context) => calls.Add((moment, context, CoreSettings.Current.LastSeenVersion));
        if (blankNotes) CoreReleaseContent.PatchNotesProvider = () => "";
        var showing = shell.ShowWhatsNewIfNeeded();
        var call = Assert.Single(calls);
        Assert.Equal("afterUpdate", call.moment);
        Assert.Equal(CoreReleaseContent.AppVersion, call.context!.GetType().GetProperty("target")!.GetValue(call.context));
        Assert.Equal("old-version", call.seen);
        await Step(); // the notes wait their priority 30 turn on the ladder
        foreach (var dialog in shell.OwnedWindows.OfType<WhatsNewDialog>().ToArray()) dialog.Close();
        await showing;
        await shell.ShowWhatsNewIfNeeded();
        Assert.Single(calls);
    });

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public Task FreshAndCurrentDoNotFireAfterUpdate(string? previous) => Run(previous, async shell =>
    {
        var calls = 0;
        shell.UpgradeFire = (_, _) => calls++;
        await shell.ShowWhatsNewIfNeeded();
        Assert.Equal(0, calls);
    });

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public Task FreshAndCurrentVersionsStaySilent(string? previous) => Run(previous, async shell =>
    {
        await shell.ShowWhatsNewIfNeeded();
        Assert.Empty(shell.OwnedWindows.OfType<WhatsNewDialog>());
        Assert.Equal(CoreReleaseContent.AppVersion, CoreSettings.Current.LastSeenVersion);
    });
    [Fact]
    public Task ShellOpenedStampsVersionlessWelcomedProfileWithoutNotes() => Run("", shell =>
    {
        CoreReleaseContent.AppVersionProvider = () => "9.8.7";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("9.8.7", CoreSettings.Current.LastSeenVersion);
        Assert.Empty(shell.OwnedWindows.OfType<WhatsNewDialog>());
        Assert.False(MainShellWindow.IsStartupDialogShowing);
        return Task.CompletedTask;
    }, detachStartup: false);
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task MissingNotesStaySilentWithoutSpendingCancelledUpgrade(bool cancelled) => Run("old-version", async shell =>
    {
        CoreReleaseContent.PatchNotesProvider = () => "";
        if (cancelled) MainShellWindow.StopUpgradeIntroForPanic(shell);
        await shell.ShowWhatsNewIfNeeded();
        Assert.Empty(shell.OwnedWindows.OfType<WhatsNewDialog>());
        Assert.Equal(cancelled ? "old-version" : CoreReleaseContent.AppVersion, CoreSettings.Current.LastSeenVersion);
        Assert.False(StartupLadder.ModalPending);
        Assert.False(LadderBusy());
    });
    [Fact]
    public Task UpgradeHoldsCardsAndStampsOnlyAfterDismissal() => Run("old-version", async shell =>
    {
        var showing = shell.ShowWhatsNewIfNeeded();
        await Step();
        var news = Assert.Single(shell.OwnedWindows.OfType<WhatsNewDialog>());
        Assert.True(MainShellWindow.IsStartupDialogShowing);
        Assert.Equal("old-version", CoreSettings.Current.LastSeenVersion);
        Assert.Equal($"What's New in v{CoreReleaseContent.AppVersion}", news.FindControl<TextBlock>("TxtTitle")!.Text);
        var notes = news.FindControl<TextBlock>("TxtNotes")!.Text;
        Assert.False(string.IsNullOrWhiteSpace(notes));
        Assert.Contains(CoreReleaseContent.AppVersion, notes);
        Assert.Equal(CoreReleaseContent.PatchNotes, notes);
        Assert.False(news.FindControl<Button>("BtnTour")!.IsVisible);
        Assert.Equal("Show me around (60s)", news.FindControl<TextBlock>("TourLabel")!.Text);
        FeatureIntroPopup.ShowWhenStartupSettles("lockdown", shell, "play");
        Assert.True(StartupLadder.Inbox.Contains("intro:lockdown"));
        Assert.DoesNotContain("lockdown", CoreSettings.Current.SeenFeatureIntros);
        Assert.Empty(shell.OwnedWindows.OfType<FeatureIntroPopup>());
        news.Close();
        await showing;
        await Step();
        Assert.False(MainShellWindow.IsStartupDialogShowing);
        Assert.Equal(CoreReleaseContent.AppVersion, CoreSettings.Current.LastSeenVersion);
        await shell.ShowWhatsNewIfNeeded();
        Assert.Empty(shell.OwnedWindows.OfType<WhatsNewDialog>());
    });
    [Fact]
    public Task UpgradeTakesPriorityThirtyTurnOnStartupLadder() => Run("old-version", async shell =>
    {
        // WPF Marquee.cs:342 / AppUpdater.cs:201 / FirstRun.cs:62: wizard 20, What's New 30, update 80.
        var order = new List<string>();
        StartupLadder.EnqueueModal("update-available", 80, () => { order.Add("update"); return Task.CompletedTask; });
        var showing = shell.ShowWhatsNewIfNeeded();
        StartupLadder.EnqueueModal("first-run-wizard", 20, () => { order.Add("wizard"); return Task.CompletedTask; });
        Assert.Empty(shell.OwnedWindows.OfType<WhatsNewDialog>());
        await Step();
        Assert.Equal(new[] { "wizard" }, order);
        await Step();
        var news = Assert.Single(shell.OwnedWindows.OfType<WhatsNewDialog>());
        Assert.Equal(new[] { "wizard" }, order);
        news.Close();
        await showing;
        await Step();
        await Step();
        Assert.Equal(new[] { "wizard", "update" }, order);
        Assert.Equal(CoreReleaseContent.AppVersion, CoreSettings.Current.LastSeenVersion);
    });

    [Fact]
    public Task OnlineLicenceWaitsForQueuedUpgrade() => Run("old-version", async shell =>
    {
        // WPF Marquee.cs:342 and OnlineMeter.cs:468 queue notes at 30, licence at 40.
        var official = ScrolllerPolicy.Official;
        var enabled = ScrolllerPolicy.Enabled;
        var cap = ScrolllerPolicy.MaxClipShortSide;
        TaskCompletionSource? poll = null;
        try
        {
            ScrolllerPolicy.Official = true;
            ScrolllerPolicy.Apply(true, cap);
            CoreSettings.Current.MediaSource = "online";
            CoreSettings.Current.RemoteMediaConsented = true;
            CoreSettings.Current.ScrolllerOfficialNoteSeen = false;
            shell.OnlineLicenceDelay = delay => delay == TimeSpan.FromMilliseconds(750)
                ? Task.CompletedTask : (poll = new TaskCompletionSource()).Task;
            var upgrade = shell.ShowWhatsNewIfNeeded();
            var state = OnlineMeterHead.Now();
            Assert.True(state.ShowOfficialNote);
            shell.OfferOnlineLicenceCard(state);
            Assert.Empty(shell.OwnedWindows.OfType<OnlineLicenceCard>());
            Assert.NotNull(poll); // the licence is waiting during the upgrade's settle
            for (var i = 0; i < 610; i++)
            {
                var previousPoll = poll!;
                previousPoll.SetResult();
                for (var j = 0; j < 5; j++) await Task.Yield();
                Assert.False(shell.OnlineLicenceTask!.IsCompleted); // its own deadline is not spent
                Assert.NotSame(previousPoll, poll);
            }
            await Step();
            var news = Assert.Single(shell.OwnedWindows.OfType<WhatsNewDialog>());
            poll!.SetResult();
            for (var i = 0; i < 5; i++) await Task.Yield();
            Assert.Empty(shell.OwnedWindows.OfType<OnlineLicenceCard>());
            news.Close();
            await upgrade;
            await Step();
            poll!.SetResult();
            for (var i = 0; i < 5; i++) await Task.Yield();
            var licence = Assert.Single(shell.OwnedWindows.OfType<OnlineLicenceCard>());
            Assert.False(CoreSettings.Current.ScrolllerOfficialNoteSeen);
            licence.Close();
            await shell.OnlineLicenceTask!;
            Assert.True(CoreSettings.Current.ScrolllerOfficialNoteSeen);
        }
        finally
        {
            MainShellWindow.CloseOnlineLicenceCardForPanic(shell);
            poll?.TrySetResult();
            ScrolllerPolicy.Official = official;
            ScrolllerPolicy.Apply(enabled, cap);
        }
    });

    [Fact]
    public Task BusyStartupAbandonsUnspent() => Run("old-version", async shell =>
    {
        MainShellWindow.IsStartupDialogShowing = true;
        var showing = shell.ShowWhatsNewIfNeeded();
        await Step();
        var clock = (StartupLadder.TestClock)StartupLadder.Time;
        for (var i = 0; i < (int)(StartupLadder.ModalMaxWait / StartupLadder.ModalPoll); i++)
        { clock.Advance(StartupLadder.ModalPoll); for (var j = 0; j < 5; j++) await Task.Yield(); }
        await showing;
        Assert.Empty(shell.OwnedWindows.OfType<WhatsNewDialog>());
        Assert.Equal("old-version", CoreSettings.Current.LastSeenVersion);
        Assert.True(MainShellWindow.IsStartupDialogShowing); // somebody else's flag stays theirs
    });

    [Fact]
    public Task UnacceptedAgeGateLeavesUpgradeUnspent() => Run("old-version", async shell =>
    {
        CoreSettings.Current.HasAcceptedAgeVerification = false;
        var showing = shell.ShowWhatsNewIfNeeded();
        await Step();
        await showing;
        Assert.Empty(shell.OwnedWindows.OfType<WhatsNewDialog>());
        Assert.Equal("old-version", CoreSettings.Current.LastSeenVersion);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ParkedUpgradeStopsOnPanicOrClose(bool close) => Run("old-version", async shell =>
    {
        StartupLadder.Hold();
        CoreSettings.Current.StrictLockEnabled = true;
        CoreSettings.Current.LockdownForceStrictLock = true;
        var showing = shell.ShowWhatsNewIfNeeded();
        await Step();
        if (close) shell.Close();
        else PanicSurfaces.All.Single(s => s.Id == "upgrade-intro").Stop(shell);
        StartupLadder.Release();
        await Step();
        Assert.Empty(shell.OwnedWindows.OfType<WhatsNewDialog>());
        await showing;
        Assert.False(LadderBusy());
        Assert.Equal("old-version", CoreSettings.Current.LastSeenVersion);
        Assert.False(StartupLadder.ModalPending);
        Assert.True(CoreSettings.Current.StrictLockEnabled);
        Assert.True(CoreSettings.Current.LockdownForceStrictLock);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PanicClosesUpgradeAndReleasesModalGate(bool tray) => Run("old-version", async shell =>
    {
        var showing = shell.ShowWhatsNewIfNeeded();
        FeatureIntroPopup.ShowWhenStartupSettles("lockdown", shell, "play");
        await Step();
        Assert.Single(shell.OwnedWindows.OfType<WhatsNewDialog>());
        PanicSurfaces.All.Single(s => s.Id == "upgrade-intro").Stop(tray ? null : shell);
        Assert.Empty(shell.OwnedWindows.OfType<WhatsNewDialog>());
        await showing;
        await Step();
        ((StartupLadder.TestClock)StartupLadder.Time).Advance(TimeSpan.FromSeconds(5));
        StartupLadder.PumpHeld(); // panic parked the offer instead of presenting it
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(((StartupLadder.TestClock)StartupLadder.Time).Timers);
        Assert.False(MainShellWindow.IsStartupDialogShowing);
        Assert.Empty(shell.OwnedWindows.OfType<FeatureIntroPopup>());
        Assert.True(StartupLadder.Inbox.Contains("intro:lockdown"));
        Assert.DoesNotContain("lockdown", CoreSettings.Current.SeenFeatureIntros);
        Assert.Equal("old-version", CoreSettings.Current.LastSeenVersion);
        // Re-offering stays deduplicated; the parked card is opened only by the user.
        FeatureIntroPopup.ShowWhenStartupSettles("lockdown", shell, "play");
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(shell.OwnedWindows.OfType<FeatureIntroPopup>());
        StartupLadder.Inbox.Open(Assert.Single(StartupLadder.Inbox.Items, i => i.Key == "intro:lockdown"));
        Dispatcher.UIThread.RunJobs();
        Assert.Single(shell.OwnedWindows.OfType<FeatureIntroPopup>());
    }, desktop: true);
    [Fact]
    public Task RealShellOpenedCallbackReachesUpgradeDialog() => Run("old-version", async shell =>
    {
        await Step();
        await Step();
        var news = Assert.Single(shell.OwnedWindows.OfType<WhatsNewDialog>());
        Assert.True(MainShellWindow.IsStartupDialogShowing);
        news.Close();
        await Task.Yield();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(CoreReleaseContent.AppVersion, CoreSettings.Current.LastSeenVersion);
    }, detachStartup: false);
    [Fact]
    public Task QueuedUpgradeDefersFeatureCardWithoutSpendingIt() => Run("old-version", async shell =>
    {
        var showing = shell.ShowWhatsNewIfNeeded();
        FeatureIntroPopup.ShowWhenStartupSettles("lockdown", shell, "play");
        Assert.False(StartupLadder.Inbox.Contains("intro:lockdown"));
        Assert.DoesNotContain("lockdown", CoreSettings.Current.SeenFeatureIntros);
        Assert.Empty(shell.OwnedWindows.OfType<FeatureIntroPopup>());
        Assert.Empty(((StartupLadder.TestClock)StartupLadder.Time).Timers); // WPF modal defer never arms a watch
        await Step();
        var news = Assert.Single(shell.OwnedWindows.OfType<WhatsNewDialog>());
        ((StartupLadder.TestClock)StartupLadder.Time).Advance(TimeSpan.FromSeconds(3));
        Assert.True(LadderBusy());
        Assert.False(StartupLadder.Inbox.Contains("intro:lockdown"));
        Assert.DoesNotContain("lockdown", CoreSettings.Current.SeenFeatureIntros);
        Assert.Empty(shell.OwnedWindows.OfType<FeatureIntroPopup>());
        news.Close();
        await showing;
        await Step();
        Assert.False(LadderBusy());
        Assert.Single(shell.OwnedWindows.OfType<FeatureIntroPopup>());
        Assert.Contains("lockdown", CoreSettings.Current.SeenFeatureIntros);
    });
    [Fact]
    public Task PanicWhileWaitingNeverOpensOrSpendsUpgrade() => Run("old-version", async shell =>
    {
        var showing = shell.ShowWhatsNewIfNeeded();
        Dispatcher.UIThread.RunJobs(); // the ladder has selected the notes and is settling
        PanicSurfaces.All.Single(s => s.Id == "upgrade-intro").Stop(shell);
        Assert.False(StartupLadder.ModalPending);
        await showing;
        await Step();
        Assert.Empty(shell.OwnedWindows.OfType<WhatsNewDialog>());
        Assert.Equal("old-version", CoreSettings.Current.LastSeenVersion);
        Assert.False(LadderBusy());
    });
    [Fact]
    public Task CurrentVersionSkipsSettleAndModal() => Run(null, async shell =>
    {
        await shell.ShowWhatsNewIfNeeded();
        Assert.Empty(shell.OwnedWindows.OfType<WhatsNewDialog>());
        Assert.False(LadderBusy());
    });
    [Fact]
    public Task RetiredTourButtonDoesNotStartUpgradeTour() => Run("old-version", async shell =>
    {
        global::ConditioningControlPanel.Avalonia.Tours.TutorialHead.Seed();
        global::ConditioningControlPanel.Avalonia.Tours.TutorialHead.ResetForTests();
        TutorialHeadHooks.ShellProvider = () => shell;
        var showing = shell.ShowWhatsNewIfNeeded();
        await Step();
        var news = Assert.Single(shell.OwnedWindows.OfType<WhatsNewDialog>());
        news.FindControl<Button>("BtnTour")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await showing;
        await Step();
        Assert.False(MainShellWindow.IsStartupDialogShowing);
        Assert.Null(global::ConditioningControlPanel.Avalonia.Tours.TutorialHead.ShellOverlay);
        global::ConditioningControlPanel.Avalonia.Tours.TutorialHead.OnPanic();
    });
    [Theory]
    [InlineData("en", "What's New in v{0}", "Show me around (60s)")]
    [InlineData("de", "Neu in v{0}", "Rundgang starten (60 s)")]
    [InlineData("es", "Novedades de v{0}", "Mostrar recorrido (60 s)")]
    [InlineData("fr", "Nouveautés de la v{0}", "Voir la visite (60 s)")]
    [InlineData("it", "Novità della v{0}", "Mostra il tour (60 s)")]
    [InlineData("ja", "v{0} の新機能", "使い方を見る (60秒)")]
    [InlineData("ko", "v{0}의 새로운 기능", "둘러보기 (60초)")]
    [InlineData("pt-BR", "Novidades da v{0}", "Mostrar o tour (60 s)")]
    [InlineData("ru", "Что нового в v{0}", "Показать обзор (60 с)")]
    [InlineData("zh-CN", "v{0} 版本更新", "查看导览 (60秒)")]
    public Task UpgradeNotesUseSelectedLanguage(string language, string title, string tour) => Run("old-version", async shell =>
    {
        LocalizationManager.Instance.SetLanguage(language);
        var showing = shell.ShowWhatsNewIfNeeded();
        await Step();
        var news = Assert.Single(shell.OwnedWindows.OfType<WhatsNewDialog>());
        Assert.Equal(title.Replace("{0}", CoreReleaseContent.AppVersion), news.FindControl<TextBlock>("TxtTitle")!.Text);
        Assert.Equal(tour, news.FindControl<TextBlock>("TourLabel")!.Text);
        news.Close();
        await showing;
    });

    [Fact]
    public Task PanicDisposesWatchAndInvalidatesQueuedTimerTick() => Run("old-version", async shell =>
    {
        StartupLadder.ModalPending = false; // a passive watch predating the upgrade modal
        StartupLadder.PresentOrInbox(new() { Key = "prime", Open = () => { } });
        FeatureIntroPopup.ShowWhenStartupSettles("lockdown", shell, "play");
        var clock = (StartupLadder.TestClock)StartupLadder.Time;
        var timer = Assert.Single(clock.Timers);
        var dismissed = false;
        var offered = false;
        StartupLadder.PresentOrInbox(new() { Key = "held", Open = () => offered = true, Dismiss = () => dismissed = true });
        var showing = shell.ShowWhatsNewIfNeeded();
        Task.Run(timer.Fire).GetAwaiter().GetResult(); // tick queued, UI thread still occupied
        PanicSurfaces.All.Single(s => s.Id == "upgrade-intro").Stop(shell);
        Assert.Empty(clock.Timers);
        Assert.False(dismissed); // panic is not the user's dismiss action
        await showing;
        Dispatcher.UIThread.RunJobs(); // the cancelled ladder drains before the next offer
        // A new offer after cancellation must not be opened by the stale queued tick.
        var opened = false;
        StartupLadder.PresentOrInbox(new() { Key = "new-offer", Open = () => opened = true });
        clock.Now += TimeSpan.FromSeconds(5); // advance without firing the NEW timer
        Task.Run(timer.Fire).GetAwaiter().GetResult(); // disposed timer callback races with cancellation
        Dispatcher.UIThread.RunJobs();
        Assert.False(opened);
        clock.Advance(TimeSpan.FromSeconds(5));
        Dispatcher.UIThread.RunJobs();
        Assert.True(opened);
        Assert.Empty(shell.OwnedWindows.OfType<FeatureIntroPopup>());
        Assert.DoesNotContain("lockdown", CoreSettings.Current.SeenFeatureIntros);
        Assert.False(offered);
        StartupLadder.Inbox.Open(Assert.Single(StartupLadder.Inbox.Items, i => i.Key == "held"));
        Assert.True(offered);
        Assert.False(dismissed);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PanicCancelsAlreadyQueuedCardOpen(bool noShell) => Run(null, shell =>
    {
        Assert.Null(MainShellWindow.Current);
        FeatureIntroPopup.ShowWhenStartupSettles("lockdown", shell, "play");
        var opened = false;
        StartupLadder.ModalPending = true;
        StartupLadder.PresentOrInbox(new() { Key = "held", Open = () => opened = true });
        PanicSurfaces.All.Single(s => s.Id == "upgrade-intro").Stop(noShell ? null : shell);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(shell.OwnedWindows.OfType<FeatureIntroPopup>());
        Assert.DoesNotContain("lockdown", CoreSettings.Current.SeenFeatureIntros);
        Assert.False(StartupLadder.ModalPending);
        ((StartupLadder.TestClock)StartupLadder.Time).Advance(TimeSpan.FromSeconds(5));
        Assert.False(opened);
        Assert.True(StartupLadder.Inbox.Contains("held"));
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PanicCancelsOfferAlreadyPostedFromWorker(bool noShell) => Run(null, shell =>
    {
        Assert.Null(MainShellWindow.Current);
        var opened = false;
        Task.Run(() => StartupLadder.PresentOrInbox(new() { Key = "worker", Open = () => opened = true }))
            .GetAwaiter().GetResult();
        PanicSurfaces.All.Single(s => s.Id == "upgrade-intro").Stop(noShell ? null : shell);
        Dispatcher.UIThread.RunJobs();
        Assert.False(StartupLadder.ModalPending);
        Assert.Empty(((StartupLadder.TestClock)StartupLadder.Time).Timers);
        ((StartupLadder.TestClock)StartupLadder.Time).Advance(TimeSpan.FromSeconds(5));
        StartupLadder.PumpHeld();
        Dispatcher.UIThread.RunJobs();
        Assert.False(opened);
        Assert.True(StartupLadder.Inbox.Contains("worker"));
        StartupLadder.Inbox.Open(Assert.Single(StartupLadder.Inbox.Items, i => i.Key == "worker"));
        Assert.True(opened);
        return Task.CompletedTask;
    });

    [Fact]
    public Task PanicKeepsExistingInboxIntroAvailableWithoutDuplicatingIt() => Run(null, shell =>
    {
        MainShellWindow.IsStartupDialogShowing = true;
        FeatureIntroPopup.ShowWhenStartupSettles("lockdown", shell, "play");
        MainShellWindow.IsStartupDialogShowing = false;
        PanicSurfaces.All.Single(s => s.Id == "upgrade-intro").Stop(shell);
        FeatureIntroPopup.ShowWhenStartupSettles("lockdown", shell, "play");
        ((StartupLadder.TestClock)StartupLadder.Time).Advance(TimeSpan.FromSeconds(5));
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(shell.OwnedWindows.OfType<FeatureIntroPopup>());
        var row = Assert.Single(StartupLadder.Inbox.Items, i => i.Key == "intro:lockdown");
        StartupLadder.Inbox.Open(row);
        Dispatcher.UIThread.RunJobs();
        Assert.Single(shell.OwnedWindows.OfType<FeatureIntroPopup>());
        return Task.CompletedTask;
    });

    [Fact]
    public Task NullShellPanicBeforeOpenedCallbackNeverQueuesUpgrade() => Run("old-version", async shell =>
    {
        Assert.Null(MainShellWindow.Current);
        // Shell Opened already posted ShowWhatsNewIfNeeded; a null-shell panic before it runs must cancel it.
        PanicSurfaces.All.Single(s => s.Id == "upgrade-intro").Stop(null);
        await Step();
        await Step();
        Assert.Empty(shell.OwnedWindows.OfType<WhatsNewDialog>());
        Assert.Equal("old-version", CoreSettings.Current.LastSeenVersion);
        Assert.False(StartupLadder.ModalPending);
        Assert.False(LadderBusy());
    }, detachStartup: false);

    [Fact]
    public Task PanicClosingUpgradeModalDoesNotFlushParkedRemoteMediaOffer() => Run("old-version", async shell =>
    {
        var oldSource = CoreSettings.Current.MediaSource;
        var oldShow = RemoteMediaOffer.ShowCard;
        var opened = 0;
        RemoteMediaOffer.ResetForTests();
        RemoteMediaOffer.ShowCard = _ => opened++;
        CoreSettings.Current.MediaSource = "local";
        try
        {
            var showing = shell.ShowWhatsNewIfNeeded();
            await Step();
            Assert.Single(shell.OwnedWindows.OfType<WhatsNewDialog>());
            RemoteMediaOffer.Offer("flashes", shell);
            Assert.Equal(0, opened);
            PanicSurfaces.All.Single(s => s.Id == "upgrade-intro").Stop(shell);
            await showing;
            await Step();
            Assert.Equal(0, opened);
            Assert.Empty(shell.OwnedWindows.OfType<WhatsNewDialog>());
            Assert.Equal("old-version", CoreSettings.Current.LastSeenVersion);
        }
        finally
        {
            CoreSettings.Current.MediaSource = oldSource;
            RemoteMediaOffer.ShowCard = oldShow;
            RemoteMediaOffer.ResetForTests();
        }
    });

    [Fact]
    public Task PanicClosesOpenFeatureIntroPopupAndCancelsQueuedAction() => Run(null, shell =>
    {
        const string actionKey = "test-panic-action";
        var actionRan = false;
        FeatureIntros.All[actionKey] = new FeatureIntroContent
        {
            Key = actionKey,
            Title = "Test",
            Tagline = "Test",
            Bullets = new[] { "Bullet" },
            ActionLabel = "Go",
            OnAction = () => actionRan = true,
        };
        try
        {
            FeatureIntroPopup.ShowIfFirstTime("lockdown", shell, "play");
            Dispatcher.UIThread.RunJobs();
            Assert.Single(shell.OwnedWindows.OfType<FeatureIntroPopup>());

            PanicSurfaces.All.Single(s => s.Id == "upgrade-intro").Stop(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(shell.OwnedWindows.OfType<FeatureIntroPopup>());

            FeatureIntroPopup.ResetForTests();
            FeatureIntroPopup.ShowIfFirstTime(actionKey, shell, null);
            Dispatcher.UIThread.RunJobs();
            var popup = Assert.Single(shell.OwnedWindows.OfType<FeatureIntroPopup>());
            popup.FindControl<Button>("BtnAction")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            PanicSurfaces.All.Single(s => s.Id == "upgrade-intro").Stop(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(shell.OwnedWindows.OfType<FeatureIntroPopup>());
            Assert.False(actionRan);

            // Positive control: without panic, clicking the CTA executes OnAction once.
            var normalCalls = 0;
            FeatureIntros.All[actionKey] = new FeatureIntroContent
            {
                Key = actionKey,
                Title = "Test",
                Tagline = "Test",
                Bullets = new[] { "Bullet" },
                ActionLabel = "Go",
                OnAction = () => normalCalls++,
            };
            CoreSettings.Current.SeenFeatureIntros.Remove(actionKey);
            FeatureIntroPopup.ResetForTests();
            FeatureIntroPopup.ShowIfFirstTime(actionKey, shell, null);
            Dispatcher.UIThread.RunJobs();
            var normalPopup = Assert.Single(shell.OwnedWindows.OfType<FeatureIntroPopup>());
            normalPopup.FindControl<Button>("BtnAction")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(shell.OwnedWindows.OfType<FeatureIntroPopup>());
            Assert.Equal(1, normalCalls);
        }
        finally
        {
            FeatureIntros.All.Remove(actionKey);
        }
        return Task.CompletedTask;
    });

    private static bool LadderBusy() => StartupLadder.World(StartupLadder.Time.GetUtcNow().UtcDateTime).LadderBusy;

    private static async Task Step()
    {
        Dispatcher.UIThread.RunJobs();
        ((StartupLadder.TestClock)StartupLadder.Time).Advance(StartupLadder.ModalSettle);
        for (var i = 0; i < 5; i++) await Task.Yield();
        Dispatcher.UIThread.RunJobs();
    }

    private static Task Run(string? previous, Func<MainShellWindow, Task> body, bool detachStartup = true, bool desktop = false) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current == null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var oldLanguage = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        var oldPatchNotesProvider = CoreReleaseContent.PatchNotesProvider;
        CoreReleaseContent.PatchNotesProvider = () => $"v{CoreReleaseContent.AppVersion} - Test notes";
        var old = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = service.Current;
        s.PerformanceMode = true;
        s.Welcomed = true;
        s.FirstRunAssetsPromptShown = true; // upgrade tests start after the legacy folder prompt
        s.HasAcceptedAgeVerification = true;
        s.LastSeenVersion = previous ?? CoreReleaseContent.AppVersion;
        s.SeenFeatureIntros.Clear();
        s.SeenFeatureIntros.AddRange(FeatureIntros.All.Keys.Where(k => k != "lockdown"));
        StartupLadder.ResetForTests();
        FeatureIntroPopup.ResetForTests();
        var shell = new MainShellWindow();
        if (detachStartup) shell.Opened -= shell.OnUpgradeShellOpened;
        shell.UpgradeFire = (_, _) => { }; // never reach the shared EMI Desk; the afterUpdate tests set their own
        StartupLadder.ModalWindowReady = () => shell.IsVisible;
        // The initialized headless app forbids the lifetime setter; restore its backing field below.
        var lifetimeField = typeof(Application).GetField("_applicationLifetime", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var lifetime = lifetimeField.GetValue(Application.Current);
        if (desktop) lifetimeField.SetValue(Application.Current, new ClassicDesktopStyleApplicationLifetime { MainWindow = shell, ShutdownMode = ShutdownMode.OnExplicitShutdown });
        try { shell.Show(); await body(shell); }
        finally
        {
            foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
            MainShellWindow.StopUpgradeIntroForPanic(shell);
            shell.Close();
            lifetimeField.SetValue(Application.Current, lifetime);
            MainShellWindow.IsStartupDialogShowing = false;
            service.SaveImmediate();
            CoreSettings.ServiceProvider = old;
            CoreReleaseContent.PatchNotesProvider = oldPatchNotesProvider;
            LocalizationManager.Instance.SetLanguage(oldLanguage);
            StartupLadder.ResetForTests();
            FeatureIntroPopup.ResetForTests();
            Dispatcher.UIThread.RunJobs();
        }
    });
}
