using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.ScreenCapture;
using Tmds.DBus.Protocol;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class AwarenessPortalNoticeTests
{
    private sealed class StubOcrEngine : IScreenOcrEngine
    {
        public string Recognizers => "latin";
        public bool IsAvailable => true;
        public IReadOnlyList<OcrWord>? Recognize(ScreenFrame frame, CancellationToken cancellationToken = default) => [];
        public void Dispose() { }
    }

    private static Task<IReadOnlyList<CaptureMonitor>> OneMonitor() =>
        Task.FromResult<IReadOnlyList<CaptureMonitor>>([new("screen", new Rectangle(0, 0, 2, 2), 1)]);

    private static PortalScreenFrames RefusingPortal() =>
        new(_ => Task.FromResult((1u, new Dictionary<string, VariantValue>())), OneMonitor);

    private static int PortalRefusedListenerCount(object target)
    {
        var field = typeof(ScreenOcrService).GetField("PortalRefused", BindingFlags.Static | BindingFlags.NonPublic)!;
        return ((Delegate?)field.GetValue(null))?.GetInvocationList().Count(d => ReferenceEquals(d.Target, target)) ?? 0;
    }

    private static Task RunHostedAsync(bool isLinux, Func<AwarenessTabView, StackPanel, SettingsService, Task> body) =>
        RunHostedAsync(isLinux, (_, view, toasts, settings) => body(view, toasts, settings));

    private static Task RunHostedAsync(bool isLinux, Func<Window, AwarenessTabView, StackPanel, SettingsService, Task> body) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            var saved = (CoreSettings.ServiceProvider, CoreEntitlement.HasPremiumProvider, AvApp.Notifications, ScreenOcrService.IsLinuxPlatform);
            var settings = new SettingsService();
            var toasts = new StackPanel();
            Window? host = null;
            try
            {
                PortalScreenFrames.Refused = false;
                ScreenOcrService.PortalRefusalNotifiedFlag = 0;
                ScreenOcrService.IsLinuxPlatform = () => isLinux;
                CoreSettings.ServiceProvider = () => settings;
                CoreEntitlement.HasPremiumProvider = () => true;
                settings.Current.KeywordTriggersEnabled = true;
                settings.Current.ScreenOcrEnabled = true;

                AvApp.Notifications = new();
                AvApp.Notifications.AttachHost(toasts);

                var view = new AwarenessTabView();
                host = new Window { Content = view, Width = 900, Height = 700 };
                host.Show();
                Dispatcher.UIThread.RunJobs();
                await body(host, view, toasts, settings);
            }
            finally
            {
                foreach (var child in toasts.Children)
                    if (child is Control c && c.Tag is DispatcherTimer timer) timer.Stop();
                host?.Close();
                Dispatcher.UIThread.RunJobs();
                PortalScreenFrames.Refused = false;
                ScreenOcrService.PortalRefusalNotifiedFlag = 0;
                (CoreSettings.ServiceProvider, CoreEntitlement.HasPremiumProvider, AvApp.Notifications, ScreenOcrService.IsLinuxPlatform) = saved;
            }
        });

    [Fact]
    public Task PortalRefusalOnLinuxShowsNoticeOnceAndKeepsSwitchesUnchanged() => RunHostedAsync(true, async (view, toasts, settings) =>
    {
        var eventCount = 0;
        void OnRefused() => eventCount++;
        ScreenOcrService.PortalRefused += OnRefused;
        try
        {
            var s = settings.Current;
            var master = view.FindControl<CheckBox>("ChkAwarenessMaster")!;
            var ocr = view.FindControl<CheckBox>("ChkAwarenessOcr")!;
            var notice = view.FindControl<Border>("AwarenessOcrPortalNotice");
            Assert.NotNull(notice);
            Assert.False(notice!.IsVisible);

            var ct = TestContext.Current.CancellationToken;
            var retryable = new PortalScreenFrames(_ => Task.FromResult((2u, new Dictionary<string, VariantValue>())), OneMonitor);
            Assert.Empty(await ScreenOcrService.Scan(retryable, new StubOcrEngine())(ct));
            Dispatcher.UIThread.RunJobs();
            Assert.False(notice!.IsVisible);
            Assert.Empty(toasts.Children);

            var scan = ScreenOcrService.Scan(RefusingPortal(), new StubOcrEngine());
            Assert.Empty(await scan(ct));
            Dispatcher.UIThread.RunJobs();

            var expectedText = Loc.Get("awareness_ocr_portal_refused");
            Assert.NotEqual("awareness_ocr_portal_refused", expectedText);
            Assert.True(PortalScreenFrames.Refused);
            Assert.True(notice.IsVisible);
            Assert.Equal(1, eventCount);
            Assert.Single(toasts.Children);
            var entry = Assert.Single(AvApp.Notifications.History.Snapshot());
            Assert.Equal(ConditioningControlPanel.Avalonia.Helpers.NotificationType.Warning, entry.Type);
            Assert.Equal(expectedText, entry.Text);
            Assert.True(master.IsChecked);
            Assert.True(ocr.IsChecked);
            Assert.True(s.KeywordTriggersEnabled);
            Assert.True(s.ScreenOcrEnabled);

            // Subsequent refusals must not spam or re-show the notice.
            Assert.Empty(await scan(ct));
            PortalScreenFrames.Refused = false;
            Assert.Empty(await ScreenOcrService.Scan(RefusingPortal(), new StubOcrEngine())(ct));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(1, eventCount);
            Assert.Single(toasts.Children);
            Assert.Single(AvApp.Notifications.History.Snapshot());
            Assert.True(notice.IsVisible);
            Assert.True(master.IsChecked);
            Assert.True(ocr.IsChecked);
            Assert.True(s.KeywordTriggersEnabled);
            Assert.True(s.ScreenOcrEnabled);

            // A tab opened after refusal still shows the inline notice on Linux.
            Assert.True(new AwarenessTabView().FindControl<Border>("AwarenessOcrPortalNotice")!.IsVisible);
        }
        finally { ScreenOcrService.PortalRefused -= OnRefused; }
    });

    [Fact]
    public Task NonLinuxDoesNotShowLinuxOnlyPortalNotice() => RunHostedAsync(false, async (view, toasts, settings) =>
    {
        var notice = view.FindControl<Border>("AwarenessOcrPortalNotice")!;
        Assert.Empty(await ScreenOcrService.Scan(RefusingPortal(), new StubOcrEngine())(TestContext.Current.CancellationToken));
        Dispatcher.UIThread.RunJobs();

        Assert.False(ScreenOcrService.PortalRefusalNotified);
        Assert.False(notice.IsVisible);
        Assert.Empty(toasts.Children);
        Assert.Empty(AvApp.Notifications.History.Snapshot());
        Assert.True(settings.Current.KeywordTriggersEnabled);
        Assert.True(settings.Current.ScreenOcrEnabled);

        ScreenOcrService.PortalRefusalNotifiedFlag = 1;
        view.SyncAwarenessTabUi();
        Assert.False(notice.IsVisible);
    });

    [Fact]
    public Task DesktopCaptureUnavailableOnLinuxDoesNotShowPortalNotice() => RunHostedAsync(true, async (view, toasts, settings) =>
    {
        var notice = view.FindControl<Border>("AwarenessOcrPortalNotice")!;
        var x11Like = new DesktopScreenFrames(_ => null, OneMonitor);
        Assert.Empty(await ScreenOcrService.Scan(x11Like, new StubOcrEngine())(TestContext.Current.CancellationToken));
        Dispatcher.UIThread.RunJobs();

        Assert.False(PortalScreenFrames.Refused);
        Assert.False(ScreenOcrService.PortalRefusalNotified);
        Assert.False(notice.IsVisible);
        Assert.Empty(toasts.Children);
        Assert.Empty(AvApp.Notifications.History.Snapshot());
        Assert.True(settings.Current.KeywordTriggersEnabled);
        Assert.True(settings.Current.ScreenOcrEnabled);
    });

    [Fact]
    public Task DetachingViewUnsubscribesPortalNoticeAndReattachingSyncsOnce() => RunHostedAsync(true, async (host, view, toasts, _) =>
    {
        var notice = view.FindControl<Border>("AwarenessOcrPortalNotice")!;
        Assert.Equal(1, PortalRefusedListenerCount(view));
        Assert.False(notice.IsVisible);

        host.Content = null;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, PortalRefusedListenerCount(view));

        Assert.Empty(await ScreenOcrService.Scan(RefusingPortal(), new StubOcrEngine())(TestContext.Current.CancellationToken));
        Dispatcher.UIThread.RunJobs();
        Assert.False(notice.IsVisible);
        Assert.Single(toasts.Children);

        host.Content = view;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, PortalRefusedListenerCount(view));
        Assert.True(notice.IsVisible);

        host.Content = null;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, PortalRefusedListenerCount(view));
    });

    [Fact]
    public Task ServiceStopAndPanicTeardownLeaveNoTimersOrSpuriousNotice() => RunHostedAsync(true, async (view, toasts, settings) =>
    {
        var notice = view.FindControl<Border>("AwarenessOcrPortalNotice")!;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closeCalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new TaskCompletionSource<(uint, Dictionary<string, VariantValue>)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = 0;
        var cancellable = new PortalScreenFrames(ct =>
        {
            started.TrySetResult();
            return PortalPanicShortcut.AwaitOrCloseAsync(pending.Task, ct, () =>
            {
                Interlocked.Increment(ref closed);
                closeCalled.TrySetResult();
                return Task.CompletedTask;
            });
        }, OneMonitor);

        using (var cancelledSvc = new ScreenOcrService(
            ScreenOcrService.Scan(cancellable, new StubOcrEngine()),
            () => true,
            (_, _) => Task.FromResult(false)))
        {
            cancelledSvc.Sync(master: true, ocr: true, intervalMs: 60_000);
            var tick = cancelledSvc.TickAsync();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
            cancelledSvc.Stop();
            await tick.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        }

        await closeCalled.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        pending.TrySetCanceled();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, Volatile.Read(ref closed));
        Assert.False(PortalScreenFrames.Refused);
        Assert.False(ScreenOcrService.PortalRefusalNotified);
        Assert.False(notice.IsVisible);
        Assert.Empty(toasts.Children);

        using var refusingSvc = new ScreenOcrService(
            ScreenOcrService.Scan(RefusingPortal(), new StubOcrEngine()),
            () => true,
            (_, _) => Task.FromResult(false));
        refusingSvc.Sync(master: true, ocr: true, intervalMs: 60_000);
        await refusingSvc.TickAsync().WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();

        Assert.True(notice.IsVisible);
        Assert.Single(toasts.Children);
        Assert.True(settings.Current.KeywordTriggersEnabled);
        Assert.True(settings.Current.ScreenOcrEnabled);

        refusingSvc.Stop();
        Assert.True(KeywordTriggerHead.SwitchOffForPanic());
        Dispatcher.UIThread.RunJobs();
        Assert.Single(toasts.Children);
        Assert.Single(AvApp.Notifications.History.Snapshot());
    });

    [Theory]
    [InlineData("de"), InlineData("en"), InlineData("es"), InlineData("fr"), InlineData("it")]
    [InlineData("ja"), InlineData("ko"), InlineData("pt-BR"), InlineData("ru"), InlineData("zh-CN")]
    public void PortalRefusalNoticeIsLocalizedInAllTenLanguages(string language)
    {
        var previous = LocalizationManager.Instance.CurrentLanguage;
        try
        {
            LocalizationManager.Instance.SetLanguage(language);
            var text = Loc.Get("awareness_ocr_portal_refused");
            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.NotEqual("awareness_ocr_portal_refused", text);
            Assert.DoesNotContain("\u2014", text);
            Assert.DoesNotContain("\u2013", text);
            Assert.DoesNotContain("!", text);
            Assert.DoesNotContain("\uff01", text);
        }
        finally { LocalizationManager.Instance.SetLanguage(previous); }
    }
}
