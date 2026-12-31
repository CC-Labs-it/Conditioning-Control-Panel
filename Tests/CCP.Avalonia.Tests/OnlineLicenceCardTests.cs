using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Fyp.Online;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The one-time licence card (parity lane reports; WPF Dialogs/OnlineLicenceCard, #2503), modelled on WPF
/// OnlineLicenceCardHoldTests: the copy, the plan line, "Nice", and the hold the card asks itself because the
/// startup modal route never waits for a session or a Lockdown.
/// </summary>
public class OnlineLicenceCardTests
{
    private static void EnsureApp()
    {
        if (Application.Current is null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public Task TheCardCarriesTheFourFlowLinesAndThePlanLine(int planValue) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var plan = (ScrolllerPlan)planValue;   // Free, Basic, Prime
        var card = new OnlineLicenceCard(plan);
        var lines = card.FlowLines.ItemsSource!.Cast<string>().ToArray();
        Assert.Equal(OnlineLicenceCard.FlowKeys.Select(k => Loc.Get(k)), lines);
        Assert.Equal(4, lines.Length);
        Assert.Equal(Loc.Get(OnlineMeterRules.OfficialPlanKey(plan)), card.TxtPlan.Text);
        Assert.True(card.BtnNice.IsDefault);
        return Task.CompletedTask;
    });

    [Fact]
    public Task NiceClosesTheCard() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var card = new OnlineLicenceCard(ScrolllerPlan.Free);
        card.Show();
        Dispatcher.UIThread.RunJobs();
        var closed = false;
        card.Closed += (_, _) => closed = true;
        card.BtnNice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.True(closed);
        return Task.CompletedTask;
    });

    [Fact]
    public void TheCardIsNeverQueuedWhileAHoldIsOnAndStepsAsideAtShowTime()
    {
        var src = Source("CCP.Avalonia", "Views", "Windows", "MainShellWindow.OnlineLicence.cs");
        Assert.Contains("if (!st.ShowOfficialNote || _onlineLicenceCardQueued || FriendsLanding.World().Holding) return;", src);
        const string recheck = "if (FriendsLanding.World().Holding) { _onlineLicenceCardQueued = false; return; }";
        Assert.Contains(recheck, src);
        Assert.True(src.IndexOf(recheck, StringComparison.Ordinal) < src.IndexOf("new OnlineLicenceCard(now.Plan)", StringComparison.Ordinal));
        // "Nice" marks the note seen for both surfaces (the Assets tab's note shares the flag).
        Assert.Contains("ScrolllerOfficialNoteSeen = true", src);
        // Offered from every meter refresh, as WPF RefreshOnlineMeter does.
        Assert.Contains("OfferOnlineLicenceCard(st);", Source("CCP.Avalonia", "Views", "Windows", "MainShellWindow.OnlineMeter.cs"));
    }

    [Fact]
    public void PanicClosesTheCardUnseen()
    {
        Assert.Contains(PanicSurfaces.All, s => s.Id == "online-licence");
    }

    [Fact]
    public Task LicenceCardQueuesBehindPriority30AndBeforePriority70() => RunWithShell(async shell =>
    {
        var order = new List<string>();
        var p30Done = new TaskCompletionSource();
        StartupLadder.EnqueueModal("test-p30", 30, () => { order.Add("p30"); return p30Done.Task; });
        StartupLadder.EnqueueModal("test-p70", 70, () => { order.Add("p70"); return Task.CompletedTask; });

        var state = OnlineMeterHead.Now();
        Assert.True(state.ShowOfficialNote);
        shell.OfferOnlineLicenceCard(state);
        Assert.Empty(shell.OwnedWindows.OfType<OnlineLicenceCard>());

        // Priority 30 runs first; licence (40) and priority 70 stay queued.
        await StepLadder();
        Assert.Equal(new[] { "p30" }, order);
        Assert.Empty(shell.OwnedWindows.OfType<OnlineLicenceCard>());
        Assert.False(shell.OnlineLicenceTask!.IsCompleted);

        // Once priority 30 completes, licence (40) runs before priority 70.
        p30Done.SetResult();
        await StepLadder();
        var licence = Assert.Single(shell.OwnedWindows.OfType<OnlineLicenceCard>());
        order.Add("online-licence");
        Assert.Equal(new[] { "p30", "online-licence" }, order);
        Assert.False(CoreSettings.Current.ScrolllerOfficialNoteSeen);

        licence.Close();
        await shell.OnlineLicenceTask!;
        Assert.True(CoreSettings.Current.ScrolllerOfficialNoteSeen);

        // Priority 70 runs after the licence card closes.
        await StepLadder();
        Assert.Equal(new[] { "p30", "online-licence", "p70" }, order);
    });

    [Fact]
    public Task LicenceCardCleansUpOnPanicWhileQueued() => RunWithShell(async shell =>
    {
        var p30Done = new TaskCompletionSource();
        StartupLadder.EnqueueModal("test-p30", 30, () => p30Done.Task);
        shell.OfferOnlineLicenceCard(OnlineMeterHead.Now());
        await StepLadder();

        MainShellWindow.CloseOnlineLicenceCardForPanic(shell);
        await shell.OnlineLicenceTask!;
        p30Done.SetResult();
        await StepLadder();

        Assert.Empty(shell.OwnedWindows.OfType<OnlineLicenceCard>());
        Assert.False(CoreSettings.Current.ScrolllerOfficialNoteSeen);
        Assert.Empty(((StartupLadder.TestClock)StartupLadder.Time).Timers);
    });

    [Fact]
    public Task LicenceCardCleansUpOnPanicWhileOpen() => RunWithShell(async shell =>
    {
        shell.OfferOnlineLicenceCard(OnlineMeterHead.Now());
        await StepLadder();
        var licence = Assert.Single(shell.OwnedWindows.OfType<OnlineLicenceCard>());
        Assert.True(licence.IsVisible);

        MainShellWindow.CloseOnlineLicenceCardForPanic(shell);
        await shell.OnlineLicenceTask!;
        Dispatcher.UIThread.RunJobs();

        Assert.Empty(shell.OwnedWindows.OfType<OnlineLicenceCard>());
        Assert.False(CoreSettings.Current.ScrolllerOfficialNoteSeen);
    });

    [Fact]
    public Task LicenceCardCleansUpOnWindowClose() => RunWithShell(async shell =>
    {
        var p30Done = new TaskCompletionSource();
        StartupLadder.EnqueueModal("test-p30", 30, () => p30Done.Task);
        shell.OfferOnlineLicenceCard(OnlineMeterHead.Now());
        await StepLadder();

        shell.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.True(shell.OnlineLicenceTask!.IsCompleted);

        p30Done.SetResult();
        await StepLadder();
        Assert.False(CoreSettings.Current.ScrolllerOfficialNoteSeen);
        Assert.Empty(((StartupLadder.TestClock)StartupLadder.Time).Timers);
    });

    [Fact]
    public Task LicenceCardCleansUpOnWindowCloseWhileOpen() => RunWithShell(async shell =>
    {
        shell.OfferOnlineLicenceCard(OnlineMeterHead.Now());
        await StepLadder();
        var licence = Assert.Single(shell.OwnedWindows.OfType<OnlineLicenceCard>());
        Assert.True(licence.IsVisible);

        shell.Close();
        await shell.OnlineLicenceTask!;
        Dispatcher.UIThread.RunJobs();

        Assert.False(licence.IsVisible);
        Assert.False(CoreSettings.Current.ScrolllerOfficialNoteSeen);
    });

    [Fact]
    public Task OfflineModePreventsQueueingAndOpeningLicenceCard() => RunWithShell(async shell =>
    {
        var state = OnlineMeterHead.Now();
        Assert.True(ScrolllerPolicy.Official);
        Assert.True(state.ShowOfficialNote);

        // OfflineMode at offer time never queues or opens the card.
        CoreSettings.Current.OfflineMode = true;
        shell.OfferOnlineLicenceCard(state);
        Assert.Null(shell.OnlineLicenceTask);
        await StepLadder();
        Assert.Empty(shell.OwnedWindows.OfType<OnlineLicenceCard>());
        Assert.False(CoreSettings.Current.ScrolllerOfficialNoteSeen);

        // Flipping OfflineMode on while queued steps aside at show time and clears the queued guard.
        CoreSettings.Current.OfflineMode = false;
        var p30Done = new TaskCompletionSource();
        StartupLadder.EnqueueModal("test-p30", 30, () => p30Done.Task);
        shell.OfferOnlineLicenceCard(state);
        await StepLadder();
        CoreSettings.Current.OfflineMode = true;
        p30Done.SetResult();
        await StepLadder();
        await shell.OnlineLicenceTask!;
        Assert.Empty(shell.OwnedWindows.OfType<OnlineLicenceCard>());
        Assert.False(CoreSettings.Current.ScrolllerOfficialNoteSeen);

        // Leaving OfflineMode allows a later offer to open normally.
        CoreSettings.Current.OfflineMode = false;
        shell.OfferOnlineLicenceCard(OnlineMeterHead.Now());
        await StepLadder();
        var licence = Assert.Single(shell.OwnedWindows.OfType<OnlineLicenceCard>());
        licence.Close();
        await shell.OnlineLicenceTask!;
        Assert.True(CoreSettings.Current.ScrolllerOfficialNoteSeen);
    });

    private static async Task StepLadder()
    {
        for (var i = 0; i < 5; i++) await Task.Yield();
        Dispatcher.UIThread.RunJobs();
        ((StartupLadder.TestClock)StartupLadder.Time).Advance(StartupLadder.ModalSettle);
        for (var i = 0; i < 5; i++) await Task.Yield();
        Dispatcher.UIThread.RunJobs();
    }

    private static Task RunWithShell(Func<MainShellWindow, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureApp();
        var dir = Path.Combine(Path.GetTempPath(), "ccp-online-licence-" + Guid.NewGuid().ToString("N"));
        var oldProvider = CoreSettings.ServiceProvider;
        var official = ScrolllerPolicy.Official;
        var enabled = ScrolllerPolicy.Enabled;
        var cap = ScrolllerPolicy.MaxClipShortSide;
        SettingsService? service = null;
        MainShellWindow? shell = null;
        try
        {
            Directory.CreateDirectory(dir);
            service = new SettingsService(Path.Combine(dir, "settings.json"));
            CoreSettings.ServiceProvider = () => service;
            var s = service.Current;
            s.PerformanceMode = true;
            s.Welcomed = true;
            s.FirstRunAssetsPromptShown = true;
            s.HasAcceptedAgeVerification = true;
            s.LastSeenVersion = CoreReleaseContent.AppVersion;
            s.MediaSource = "online";
            s.RemoteMediaConsented = true;
            s.ScrolllerOfficialNoteSeen = true;   // keep Opened->WireOnlineMeterPill from pre-queueing before each test sets up its ladder
            s.SeenFeatureIntros.Clear();
            s.SeenFeatureIntros.AddRange(FeatureIntros.All.Keys);
            ScrolllerPolicy.Official = true;
            ScrolllerPolicy.Apply(true, cap);
            StartupLadder.ResetForTests();
            FeatureIntroPopup.ResetForTests();
            shell = new MainShellWindow();
            shell.Opened -= shell.OnUpgradeShellOpened;
            StartupLadder.ModalWindowReady = () => shell.IsVisible;
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            s.ScrolllerOfficialNoteSeen = false;
            await body(shell);
        }
        finally
        {
            if (shell != null)
            {
                foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
                MainShellWindow.CloseOnlineLicenceCardForPanic(shell);
                shell.Close();
            }
            MainShellWindow.IsStartupDialogShowing = false;
            service?.TrySaveImmediate(suppressCloudBackup: true);
            service?.SealForReset();
            CoreSettings.ServiceProvider = oldProvider;
            ScrolllerPolicy.Official = official;
            ScrolllerPolicy.Apply(enabled, cap);
            StartupLadder.ResetForTests();
            FeatureIntroPopup.ResetForTests();
            Dispatcher.UIThread.RunJobs();
            try { Directory.Delete(dir, true); } catch { }
        }
    });

    private static string Source(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CCP.Avalonia", "CCP.Avalonia.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir!.FullName, Path.Combine(parts)));
    }
}
