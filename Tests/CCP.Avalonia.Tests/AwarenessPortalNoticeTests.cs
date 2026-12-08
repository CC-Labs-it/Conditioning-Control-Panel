using System;
using System.Collections.Generic;
using System.Drawing;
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

    private static Task RunHostedAsync(bool isLinux, Func<AwarenessTabView, StackPanel, SettingsService, Task> body) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            var saved = (CoreSettings.ServiceProvider, CoreEntitlement.HasPremiumProvider, AvApp.Notifications, ScreenOcrService.IsLinuxPlatform);
            var settings = new SettingsService();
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

                var toasts = new StackPanel();
                AvApp.Notifications = new();
                AvApp.Notifications.AttachHost(toasts);

                var view = new AwarenessTabView();
                host = new Window { Content = view, Width = 900, Height = 700 };
                host.Show();
                Dispatcher.UIThread.RunJobs();
                await body(view, toasts, settings);
            }
            finally
            {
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
