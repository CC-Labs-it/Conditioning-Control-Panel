using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Platform;

// The shell owns its title bar. Keep its three real buttons so mouse and menu commands
// both reach the same existing event handlers, state checks and localized automation names.
internal static class MacPanelChrome
{
    // A worker cannot verify UI state. Only the current owner of the actual
    // Dock menu can offer the user a second route back to a hidden window.
    private static NativeMenu? _restoreMenu;
    internal static bool DockRestoreAvailable =>
        global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess() &&
        Application.Current is { } app && OwnsMenu(_restoreMenu, NativeDock.GetMenu(app));

    internal static bool OwnsMenu(NativeMenu? installed, NativeMenu? active) =>
        installed != null && ReferenceEquals(installed, active);

    internal static void Install(MainShellWindow shell)
    {
        if (shell.FindControl<TextBlock>("TxtTitleBarVersion")?.Parent is not StackPanel left ||
            shell.FindControl<Button>("BtnClose") is not { Parent: StackPanel right } close ||
            shell.FindControl<Button>("BtnMinimize") is not { } minimize ||
            shell.FindControl<Button>("BtnMaximize") is not { } maximize ||
            !Arrange(left, right, close, minimize, maximize)) return;

        var window = new NativeMenu();
        var hide = ActionItem("titlebar_minimize_tip", minimize, Key.M);
        var zoom = ActionItem("titlebar_maximize_tip", maximize, null);
        var dismiss = ActionItem("titlebar_close_tip", close, Key.W);
        window.Add(hide);
        window.Add(zoom);
        window.Add(new NativeMenuItemSeparator());
        window.Add(dismiss);
        void Refresh(object? sender, EventArgs args)
        {
            hide.IsEnabled = CanUse(minimize);
            zoom.IsEnabled = CanUse(maximize);
            dismiss.IsEnabled = CanUse(close);
        }
        window.Opening += Refresh;
        window.NeedsUpdate += Refresh;
        shell.Activated += Refresh;
        var root = new NativeMenu();
        root.Add(new NativeMenuItem(Loc.Get("app_title")) { Menu = window });
        NativeMenu.SetMenu(shell, root);

        if (SandboxNet.Active || Application.Current is not { } app) return;
        var dock = new NativeMenu();
        dock.Add(new NativeMenuItem(Loc.Get("tray_show"))
        {
            Command = new CompanionRelayCommand(shell.ShowFromTray)
        });
        shell.Opened += (_, _) =>
        {
            NativeDock.SetMenu(app, dock);
            if (ReferenceEquals(NativeDock.GetMenu(app), dock)) _restoreMenu = dock;
        };
        shell.Closed += (_, _) =>
        {
            if (ReferenceEquals(_restoreMenu, dock)) _restoreMenu = null;
            if (ReferenceEquals(NativeDock.GetMenu(app), dock)) NativeDock.SetMenu(app, null);
        };
    }

    internal static bool CanUse(Button target) => target.IsEffectivelyVisible && target.IsEffectivelyEnabled &&
        TopLevel.GetTopLevel(target) is Window { IsActive: true };

    internal static NativeMenuItem ActionItem(string label, Button target, Key? key)
    {
        var item = new NativeMenuItem(Loc.Get(label))
        {
            Command = new CompanionRelayCommand(() =>
            {
                if (CanUse(target))
                    target.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            })
        };
        if (key is { } k) item.Gesture = new KeyGesture(k, KeyModifiers.Meta);
        return item;
    }

    internal static bool Arrange(StackPanel left, StackPanel right, Button close, Button minimize, Button maximize)
    {
        if (left == right || close == minimize || close == maximize || minimize == maximize ||
            close.Parent != right || minimize.Parent != right || maximize.Parent != right) return false;

        // A 14 DIP face in a 22 DIP button leaves room to click without dragging the window.
        Move(close, 0, "#FF5F57", IconKind.Dismiss);
        Move(minimize, 1, "#FEBC2E", IconKind.Subtract);
        Move(maximize, 2, "#28C840", IconKind.Add);
        return true;

        void Move(Button button, int position, string fill, IconKind glyph)
        {
            right.Children.Remove(button);
            button.Width = 22;
            button.MinWidth = 0;
            // Keep the full 22 DIP hit targets and equal space on both sides
            // inside their parent, including when a title-bar effect is active.
            button.Margin = new Thickness(position == 0 ? 10 : 0, 0, position == 2 ? 10 : 0, 0);
            button.Template = new FuncControlTemplate<Button>((owner, _) =>
            {
                var mark = new IconGlyph
                {
                    Kind = glyph, Size = 10, Foreground = Brushes.Black,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center, IsVisible = false
                };
                var face = new Border
                {
                    Width = 14, Height = 14, CornerRadius = new CornerRadius(7),
                    VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
                    Background = SolidColorBrush.Parse(fill), Child = mark
                };
                var hit = new Border { Background = Brushes.Transparent, Child = face };
                hit.PointerEntered += (_, _) =>
                {
                    mark.Kind = position == 2 && TopLevel.GetTopLevel(owner) is Window { WindowState: WindowState.Maximized }
                        ? IconKind.Copy : glyph;
                    mark.IsVisible = true;
                };
                hit.PointerExited += (_, _) => mark.IsVisible = false;
                return hit;
            });
            left.Children.Insert(position, button);
        }
    }
}
