using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>s20-notification-history (ccp-bugs #1688, WPF MainWindow.NotificationHistory.cs):
/// title bar bell stays collapsed at zero, opens the newest-first toast list with per-kind accents,
/// updates live, and tears down cleanly on Escape, Panic, Six-Blink Stop, and Window.Close().</summary>
public sealed class NotificationHistoryBellTests
{
    private static void EnsureApp()
    {
        if (Application.Current is null)
            Program.BuildAvaloniaApp()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
    }

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static List<(string Stamp, Color StampColor, string Text)> ReadRows(MainShellWindow shell)
    {
        var card = Assert.IsType<Border>(shell.NotificationHistoryPopupContent);
        var scroller = Assert.IsType<ScrollViewer>(card.Child);
        var list = Assert.IsType<StackPanel>(scroller.Content);
        var rows = new List<(string, Color, string)>();
        foreach (var child in list.Children.Skip(1))
        {
            var grid = Assert.IsType<Grid>(child);
            var stamp = Assert.IsType<TextBlock>(grid.Children[0]);
            var text = Assert.IsType<TextBlock>(grid.Children[1]);
            var brush = Assert.IsType<SolidColorBrush>(stamp.Foreground);
            rows.Add((stamp.Text ?? "", brush.Color, text.Text ?? ""));
        }
        return rows;
    }

    private static string ReadTitle(MainShellWindow shell)
    {
        var card = Assert.IsType<Border>(shell.NotificationHistoryPopupContent);
        var scroller = Assert.IsType<ScrollViewer>(card.Child);
        var list = Assert.IsType<StackPanel>(scroller.Content);
        return Assert.IsType<TextBlock>(list.Children[0]).Text ?? "";
    }

    private static int HistoryChangedSubscriberCount(NotificationHistoryBuffer<NotificationType> history)
    {
        var field = typeof(NotificationHistoryBuffer<NotificationType>)
            .GetField("Changed", BindingFlags.Instance | BindingFlags.NonPublic);
        var del = field?.GetValue(history) as Delegate;
        return del?.GetInvocationList().Length ?? 0;
    }

    [Fact]
    public Task EmptyStartsHiddenThenShowsNewestFirstWithWpfAccentsAndToggle() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();

            var bell = shell.Named<Button>("BtnNotificationHistory")!;
            Assert.False(bell.IsVisible);
            Assert.Equal(Loc.Get("notif_history_tip"), ToolTip.GetTip(bell));
            Assert.Equal(Loc.Get("notif_history_tip"), AutomationProperties.GetName(bell));

            // Language switch updates both tooltip and accessible name.
            LocalizationManager.Instance.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Loc.Get("notif_history_tip"), ToolTip.GetTip(bell));
            Assert.Equal(Loc.Get("notif_history_tip"), AutomationProperties.GetName(bell));
            LocalizationManager.Instance.SetLanguage("en");
            Dispatcher.UIThread.RunJobs();

            // Record four toasts of every NotificationType, oldest -> newest.
            var history = App.Notifications.History;
            history.Record(new DateTime(2026, 12, 8, 9, 5, 0), NotificationType.Info, "first info");
            history.Record(new DateTime(2026, 12, 8, 9, 10, 0), NotificationType.Success, "second success");
            history.Record(new DateTime(2026, 12, 8, 9, 15, 0), NotificationType.Warning, "third warning");
            history.Record(new DateTime(2026, 12, 8, 9, 20, 0), NotificationType.Error, "fourth error");
            Dispatcher.UIThread.RunJobs();

            Assert.True(bell.IsVisible);
            Assert.False(shell.IsNotificationHistoryOpen);

            // Click opens the popup with newest-first rows and exact WPF accent colours.
            Click(bell);
            Dispatcher.UIThread.RunJobs();
            Assert.True(shell.IsNotificationHistoryOpen);
            var popup = shell.NotificationHistoryPopup;
            Assert.NotNull(popup);
            Assert.Equal(PlacementMode.BottomEdgeAlignedLeft, popup.Placement);
            Assert.Equal(-300, popup.HorizontalOffset);
            Assert.Equal(6, popup.VerticalOffset);
            // WPF draws the list in its own popup window, so a short main window never clips it.
            Assert.False(popup.ShouldUseOverlayLayer);
            var card = Assert.IsType<Border>(shell.NotificationHistoryPopupContent);
            Assert.Equal(340, card.Width);
            var scroller = Assert.IsType<ScrollViewer>(card.Child);
            Assert.Equal(420, scroller.MaxHeight);
            Assert.Equal(Loc.Get("notif_history_title"), ReadTitle(shell));

            var rows = ReadRows(shell);
            Assert.Equal(4, rows.Count);
            Assert.Equal(("09:20", Color.Parse("#FF6B6B"), "fourth error"), rows[0]);
            Assert.Equal(("09:15", Color.Parse("#FFB347"), "third warning"), rows[1]);
            Assert.Equal(("09:10", Color.Parse("#4CAF50"), "second success"), rows[2]);
            Assert.Equal(("09:05", Color.Parse("#FF69B4"), "first info"), rows[3]);
            // Evidence still of the list in its own popup window (only when asked for).
            if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } evidence
                && TopLevel.GetTopLevel(card) is { } listRoot)
            {
                System.IO.Directory.CreateDirectory(evidence);
                HeadlessRendering.RenderLiveTree(listRoot);
                using var still = listRoot.CaptureRenderedFrame();
                still?.Save(System.IO.Path.Combine(evidence, "notification-history-popup.png"));
            }

            // Second click toggles it closed.
            Click(bell);
            Dispatcher.UIThread.RunJobs();
            Assert.False(shell.IsNotificationHistoryOpen);
        }
        finally
        {
            LocalizationManager.Instance.SetLanguage("en");
            shell.Close();
            Dispatcher.UIThread.RunJobs();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task LiveUpdateArrivesFromShowAndBackgroundThreadWhilePopupOpen() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureApp();
        var shell = new MainShellWindow();
        Panel? host = null;
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            var bell = shell.Named<Button>("BtnNotificationHistory")!;
            host = shell.Named<Panel>("NotificationHost")!;
            App.Notifications.AttachHost(host);

            Assert.False(bell.IsVisible);
            App.Notifications.Show("live toast one", NotificationType.Info, TimeSpan.FromMinutes(1));
            Dispatcher.UIThread.RunJobs();
            Assert.True(bell.IsVisible);

            Click(bell);
            Dispatcher.UIThread.RunJobs();
            Assert.True(shell.IsNotificationHistoryOpen);
            Assert.Equal(new[] { "live toast one" }, ReadRows(shell).Select(r => r.Text));

            // WPF MainWindow.NotificationHistory.cs:28-46: the open list is the snapshot taken when it opened.
            // A background-thread Record marshals to the UI thread and keeps the bell, never rebuilds the list.
            await Task.Run(() => App.Notifications.History.Record(
                new DateTime(2026, 12, 8, 12, 34, 0), NotificationType.Success, "from worker"));
            Dispatcher.UIThread.RunJobs();

            Assert.True(shell.IsNotificationHistoryOpen);
            Assert.True(bell.IsVisible);
            Assert.Equal(new[] { "live toast one" }, ReadRows(shell).Select(r => r.Text));

            // The next open takes a fresh snapshot.
            Click(bell);
            Dispatcher.UIThread.RunJobs();
            Click(bell);
            Dispatcher.UIThread.RunJobs();
            Assert.True(shell.IsNotificationHistoryOpen);
            Assert.Equal(new[] { "from worker", "live toast one" }, ReadRows(shell).Select(r => r.Text));
        }
        finally
        {
            if (host != null)
            {
                foreach (var toast in host.Children.OfType<Border>())
                    (toast.Tag as DispatcherTimer)?.Stop();
            }
            shell.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public Task PopupClosesOnEscapePanicSixBlinkStopAndWindowCloseUnsubscribes() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var history = App.Notifications.History;
        var beforeSubs = HistoryChangedSubscriberCount(history);
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(beforeSubs + 1, HistoryChangedSubscriberCount(history));

            history.Record(new DateTime(2026, 12, 8, 14, 0, 0), NotificationType.Warning, "remember me");
            Dispatcher.UIThread.RunJobs();
            var bell = shell.Named<Button>("BtnNotificationHistory")!;
            Assert.True(bell.IsVisible);

            // 1. Escape closes the open popup.
            Click(bell);
            Dispatcher.UIThread.RunJobs();
            Assert.True(shell.IsNotificationHistoryOpen);
            shell.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Dispatcher.UIThread.RunJobs();
            Assert.False(shell.IsNotificationHistoryOpen);

            // 2. Panic closes the open popup.
            Click(bell);
            Dispatcher.UIThread.RunJobs();
            Assert.True(shell.IsNotificationHistoryOpen);
            PanicSurfaces.StopAll("test", shell, aftermathArmed: true);
            Dispatcher.UIThread.RunJobs();
            Assert.False(shell.IsNotificationHistoryOpen);

            // 3. Six-Blink Stop closes the open popup.
            Click(bell);
            Dispatcher.UIThread.RunJobs();
            Assert.True(shell.IsNotificationHistoryOpen);
            MainShellWindow.StopAllForRecalibration(shell);
            Dispatcher.UIThread.RunJobs();
            Assert.False(shell.IsNotificationHistoryOpen);

            // 4. OfflineMode keeps the local in-memory bell enabled (WPF parity).
            var savedOffline = CoreSettings.Current.OfflineMode;
            try
            {
                CoreSettings.Current.OfflineMode = true;
                shell.SyncOfflineModeState();
                Assert.True(bell.IsEnabled);
                Click(bell);
                Dispatcher.UIThread.RunJobs();
                Assert.True(shell.IsNotificationHistoryOpen);
            }
            finally
            {
                CoreSettings.Current.OfflineMode = savedOffline;
            }
        }
        finally
        {
            // 5. Window.Close() closes the open popup and unsubscribes from History.Changed.
            shell.Close();
            Dispatcher.UIThread.RunJobs();
        }

        Assert.False(shell.IsNotificationHistoryOpen);
        Assert.Equal(beforeSubs, HistoryChangedSubscriberCount(history));
        // Recording after close must not throw or reopen anything.
        history.Record(new DateTime(2026, 12, 8, 14, 5, 0), NotificationType.Info, "after close");
        Dispatcher.UIThread.RunJobs();
        Assert.False(shell.IsNotificationHistoryOpen);
        return Task.CompletedTask;
    });

    [Fact]
    public Task BackgroundRecordDrainedAfterCloseAndHiddenOrClosedBellClicksAreNoOps() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var history = App.Notifications.History;
        var shell = new MainShellWindow();
        Button? bell = null;
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            bell = shell.Named<Button>("BtnNotificationHistory")!;

            // Clicking the hidden bell at zero notifications must not open or parent a popup.
            Assert.False(bell.IsVisible);
            Click(bell);
            Dispatcher.UIThread.RunJobs();
            Assert.False(shell.IsNotificationHistoryOpen);
            Assert.Null(shell.NotificationHistoryPopup);
            Assert.DoesNotContain(((ILogical)bell).LogicalChildren, c => c is Popup);

            history.Record(new DateTime(2026, 12, 8, 15, 0, 0), NotificationType.Info, "visible toast");
            Dispatcher.UIThread.RunJobs();
            Assert.True(bell.IsVisible);

            // Hiding or minimizing the window closes an open popup, and clicking while hidden is a no-op.
            Click(bell);
            Dispatcher.UIThread.RunJobs();
            Assert.True(shell.IsNotificationHistoryOpen);

            shell.WindowState = WindowState.Minimized;
            Dispatcher.UIThread.RunJobs();
            Assert.False(shell.IsNotificationHistoryOpen);
            shell.WindowState = WindowState.Normal;
            Dispatcher.UIThread.RunJobs();

            Click(bell);
            Dispatcher.UIThread.RunJobs();
            Assert.True(shell.IsNotificationHistoryOpen);

            shell.IsVisible = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(shell.IsNotificationHistoryOpen);

            Click(bell);
            Dispatcher.UIThread.RunJobs();
            Assert.False(shell.IsNotificationHistoryOpen);
            Assert.Null(shell.NotificationHistoryPopup);
            Assert.DoesNotContain(((ILogical)bell).LogicalChildren, c => c is Popup);

            // Restore visibility and reopen popup, then queue a background Record before Close()
            // so its posted UI sync callback drains only after the window is closed.
            shell.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            Click(bell);
            Dispatcher.UIThread.RunJobs();
            Assert.True(shell.IsNotificationHistoryOpen);

            Task.Run(() => history.Record(
                new DateTime(2026, 12, 8, 15, 1, 0), NotificationType.Warning, "queued before close"))
                .GetAwaiter().GetResult();
        }
        finally
        {
            shell.Close();
        }

        // Drain the queued background sync callback after Close().
        Dispatcher.UIThread.RunJobs();
        Assert.False(shell.IsNotificationHistoryOpen);
        Assert.Null(shell.NotificationHistoryPopup);

        // Clicking the bell after Close() must not open a popup or attach a logical child.
        Assert.NotNull(bell);
        Click(bell);
        Dispatcher.UIThread.RunJobs();
        Assert.False(shell.IsNotificationHistoryOpen);
        Assert.Null(shell.NotificationHistoryPopup);
        Assert.DoesNotContain(((ILogical)bell).LogicalChildren, c => c is Popup);
        return Task.CompletedTask;
    });
}
