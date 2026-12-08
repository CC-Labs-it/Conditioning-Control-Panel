using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>
    /// ccp-bugs #1688 (WPF MainWindow/MainWindow.NotificationHistory.cs): the title bar bell opens
    /// the last in-app toasts (time, kind, text), newest first. Collapsed until something has shown,
    /// so a fresh launch has no new glyph to explain. Opening it never raises anything; the list
    /// lives in memory only.
    /// </summary>
    public partial class MainShellWindow
    {
        private Popup? _notifHistoryPopup;
        private NotificationHistoryBuffer<NotificationType>? _notifHistory;
        private bool _notifHistoryClosed;

        internal bool IsNotificationHistoryOpen => _notifHistoryPopup?.IsOpen == true;
        internal Control? NotificationHistoryPopupContent => _notifHistoryPopup?.Child;

        private void WireNotificationHistory()
        {
            var history = App.Notifications?.History;
            if (history == null) return;
            _notifHistory = history;
            SyncNotificationHistoryButton();

            void onChanged() => OnNotificationHistoryChanged();
            void onDeactivated(object? _, EventArgs __) => CloseNotificationHistoryPopup();
            void onKeyDown(object? _, KeyEventArgs e)
            {
                if (e.Key != Key.Escape || _notifHistoryPopup?.IsOpen != true) return;
                CloseNotificationHistoryPopup();
                e.Handled = true;
            }

            history.Changed += onChanged;
            Deactivated += onDeactivated;
            AddHandler(KeyDownEvent, onKeyDown, RoutingStrategies.Tunnel);
            Closed += (_, _) =>
            {
                _notifHistoryClosed = true;
                history.Changed -= onChanged;
                Deactivated -= onDeactivated;
                RemoveHandler(KeyDownEvent, onKeyDown);
                CloseNotificationHistoryPopup();
                _notifHistory = null;
            };
        }

        private void OnNotificationHistoryChanged()
        {
            if (_notifHistoryClosed) return;
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(SyncNotificationHistoryButton);
                return;
            }
            SyncNotificationHistoryButton();
        }

        private void SyncNotificationHistoryButton()
        {
            if (_notifHistoryClosed) return;
            try
            {
                var history = _notifHistory ?? App.Notifications?.History;
                var count = history?.Count ?? 0;
                if (Named<Button>("BtnNotificationHistory") is { } btn)
                    btn.IsVisible = count > 0;
                if (count == 0)
                    CloseNotificationHistoryPopup();
                else if (_notifHistoryPopup is { IsOpen: true } popup && history != null)
                    popup.Child = BuildNotificationHistoryList(history);
            }
            catch (Exception ex) { Log.Debug("Notification history sync: {E}", ex.Message); }
        }

        private void BtnNotificationHistory_Click(object? sender, RoutedEventArgs e)
        {
            try
            {
                if (_notifHistoryPopup?.IsOpen == true) { CloseNotificationHistoryPopup(); return; }
                if (_notifHistoryClosed) return;
                var history = _notifHistory ?? App.Notifications?.History;
                var btn = Named<Button>("BtnNotificationHistory");
                if (history == null || btn == null) return;

                var popup = new Popup
                {
                    Child = BuildNotificationHistoryList(history),
                    PlacementTarget = btn,
                    Placement = PlacementMode.Bottom,
                    HorizontalOffset = -300,
                    VerticalOffset = 6,
                    IsLightDismissEnabled = true,   // WPF StaysOpen=false
                    ShouldUseOverlayLayer = true,
                };
                ((ISetLogicalParent)popup).SetParent(btn);
                popup.Closed += (_, _) =>
                {
                    if (popup.Parent != null) ((ISetLogicalParent)popup).SetParent(null);
                    if (_notifHistoryPopup == popup) _notifHistoryPopup = null;
                };
                _notifHistoryPopup = popup;
                popup.IsOpen = true;
            }
            catch (Exception ex) { Log.Warning(ex, "Notification history could not be opened"); }
        }

        internal void CloseNotificationHistoryPopup()
        {
            try
            {
                var popup = _notifHistoryPopup;
                if (popup == null) return;
                _notifHistoryPopup = null;
                popup.IsOpen = false;
                if (popup.Parent != null) ((ISetLogicalParent)popup).SetParent(null);
            }
            catch (Exception ex) { Log.Debug("Notification history popup close: {E}", ex.Message); }
        }

        private static Control BuildNotificationHistoryList(NotificationHistoryBuffer<NotificationType> history)
        {
            var list = new StackPanel { Name = "NotificationHistoryList" };
            list.Children.Add(new TextBlock
            {
                Name = "NotificationHistoryTitle",
                Text = Loc.Get("notif_history_title"),
                Foreground = Brushes.White,
                FontSize = 13,
                FontWeight = FontWeight.Bold,
                Margin = new Thickness(0, 0, 0, 8),
            });

            foreach (var entry in history.Snapshot())
            {
                var row = new Grid
                {
                    Margin = new Thickness(0, 0, 0, 8),
                    ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                };

                var stamp = new TextBlock
                {
                    Text = entry.At.ToString("HH:mm"),
                    Foreground = AccentFor(entry.Type),
                    FontSize = 11,
                    Margin = new Thickness(0, 1, 10, 0),
                    VerticalAlignment = VerticalAlignment.Top,
                };
                var text = new TextBlock
                {
                    Text = entry.Text,
                    Foreground = new SolidColorBrush(Color.Parse("#D6D6E8")),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                };
                Grid.SetColumn(text, 1);
                row.Children.Add(stamp);
                row.Children.Add(text);
                list.Children.Add(row);
            }

            var border = new Border
            {
                Name = "NotificationHistoryCard",
                Background = new SolidColorBrush(Color.Parse("#252542")),
                BorderBrush = new SolidColorBrush(Color.Parse("#3D3D60")),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 12, 14, 4),
                Width = 340,
                Child = new ScrollViewer
                {
                    MaxHeight = 420,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Content = list,
                },
            };
            // The overlay popup's logical parent is inside the draggable title bar.
            border.AddHandler(InputElement.PointerPressedEvent, (_, e) => e.Handled = true,
                RoutingStrategies.Bubble, handledEventsToo: true);
            return border;
        }

        private static IBrush AccentFor(NotificationType type) => new SolidColorBrush(Color.Parse(type switch
        {
            NotificationType.Success => "#4CAF50",
            NotificationType.Warning => "#FFB347",
            NotificationType.Error => "#FF6B6B",
            _ => "#FF69B4",
        }));
    }
}
