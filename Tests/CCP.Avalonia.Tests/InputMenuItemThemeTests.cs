using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using IconKind = FluentIcons.Common.Symbol;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class InputMenuItemThemeTests
{
    [Theory]
    [InlineData("geometry")]
    [InlineData("disabled")]
    [InlineData("selected")]
    [InlineData("check")]
    public Task DndPickerUsesContextRowChrome(string part) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var oldSettings = CoreSettings.ServiceProvider;
        var oldApps = PerformanceSettingsSection.RunningApps;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        Window? window = null;
        try
        {
            CoreSettings.Current.DndProcessList = new List<string> { "vlc" };
            PerformanceSettingsSection.RunningApps = () => new List<string> { "mpv", "vlc" };
            var section = new PerformanceSettingsSection();
            window = new Window { Content = section, Width = 700, Height = 1400 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            section.FindControl<Button>("BtnDndPickApp")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await section.DndPickerTask.WaitAsync(System.TimeSpan.FromSeconds(5));
            Dispatcher.UIThread.RunJobs();
            var rows = section.PickerMenu!.Items.Cast<MenuItem>().ToArray();
            var row = rows[0];
            if (part == "geometry")
            {
                Assert.Equal(new Thickness(10, 6), row.Padding);
                Assert.Equal(new Thickness(0, 1), row.Margin);
                Assert.Equal(new CornerRadius(6), row.CornerRadius);
                Assert.Equal("Hand", row.Cursor!.ToString());
            }
            if (part == "disabled")
            {
                Assert.True(rows[1].IsChecked);
                Assert.False(rows[1].IsEnabled);
                Assert.Equal(0.45, rows[1].Opacity);
                Assert.Equal("Arrow", rows[1].Cursor!.ToString());
            }
            if (part == "check")
            {
                var checkedRow = rows[1];
                checkedRow.Icon = new TextBlock { Text = "icon" };
                Dispatcher.UIThread.RunJobs();
                var check = checkedRow.GetVisualDescendants().OfType<IconGlyph>().Single();
                Assert.Equal(IconKind.Checkmark, check.Kind);
                Assert.Equal(10, check.Size);
                Assert.True(check.IsVisible);
                Assert.Equal(((ISolidColorBrush)window.FindResource("PinkBrush")!).Color, ((ISolidColorBrush)check.Foreground!).Color);
                var icon = checkedRow.GetVisualDescendants().OfType<ContentControl>().First(x => x.Name == "PART_IconPresenter");
                Assert.False(icon.IsVisible);
            }
            if (part == "selected")
            {
                row.IsSelected = true;
                Dispatcher.UIThread.RunJobs();
                var border = row.GetVisualDescendants().OfType<Border>().First(x => x.Name == "PART_LayoutRoot");
                Assert.Equal(((ISolidColorBrush)window.FindResource("TransparentPink20Brush")!).Color,
                    ((ISolidColorBrush)border.Background!).Color);
            }
            section.PickerMenu.Close();
        }
        finally
        {
            window?.Close();
            PerformanceSettingsSection.RunningApps = oldApps;
            CoreSettings.ServiceProvider = oldSettings;
        }
    });

    // WPF Inputs.xaml:501-529,615-673: nested header chevron, open highlight, flyout shell
    // and offsets, muted gesture text and the checked row inside a menu-bar dropdown.
    [Fact]
    public Task MenuBarSubmenuHeaderUsesHouseChrome() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var header = new MenuItem { Header = "More", Items = { new MenuItem { Header = "Child" } } };
        var gesture = new MenuItem { Header = "Save", InputGesture = global::Avalonia.Input.KeyGesture.Parse("Ctrl+S") };
        var checkedRow = new MenuItem { Header = "On", ToggleType = MenuItemToggleType.CheckBox, IsChecked = true };
        var top = new MenuItem { Header = "File", Items = { header, gesture, checkedRow } };
        var window = new Window { Content = new Menu { Items = { top } }, Width = 400, Height = 400 };
        try
        {
            window.Show();
            top.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();
            header.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();
            Color Brush(string key) => ((ISolidColorBrush)window.FindResource(key)!).Color;

            var chevron = header.GetVisualDescendants().OfType<global::Avalonia.Controls.Shapes.Path>().Single(x => x.Name == "PART_ChevronPath");
            Assert.Equal(Colors.Transparent, ((ISolidColorBrush)chevron.Fill!).Color);
            Assert.Equal(Brush("TextSecondaryBrush"), ((ISolidColorBrush)chevron.Stroke!).Color);
            Assert.Equal(1.5, chevron.StrokeThickness);
            Assert.Equal(new Thickness(18, 0, 0, 0), chevron.Margin);
            Assert.Equal(Stretch.None, chevron.Stretch);
            Assert.True(double.IsNaN(chevron.Width) && double.IsNaN(chevron.Height));
            Assert.Equal(new Rect(0, 0, 4, 8), chevron.Data!.Bounds);

            var root = header.GetVisualDescendants().OfType<Border>().First(x => x.Name == "PART_LayoutRoot");
            Assert.Equal(Brush("TransparentPink20Brush"), ((ISolidColorBrush)root.Background!).Color);

            var popup = header.GetVisualDescendants().OfType<global::Avalonia.Controls.Primitives.Popup>().Single(x => x.Name == "PART_Popup");
            Assert.Equal(4, popup.HorizontalOffset);
            Assert.Equal(-6, popup.VerticalOffset);
            var shell = (Border)popup.Child!;
            Assert.Equal(Brush("ElevatedSurfaceBrush"), ((ISolidColorBrush)shell.Background!).Color);
            Assert.Equal(Brush("TransparentPink20Brush"), ((ISolidColorBrush)shell.BorderBrush!).Color);
            Assert.Equal(new Thickness(1), shell.BorderThickness);
            Assert.Equal(new Thickness(4), shell.Padding);
            Assert.Equal(new CornerRadius(10), shell.CornerRadius);

            var text = gesture.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Name == "PART_InputGestureText");
            Assert.Equal(Brush("TextMutedBrush"), ((ISolidColorBrush)text.Foreground!).Color);
            Assert.Equal(new Thickness(18, 0, 0, 0), text.Margin);

            var check = checkedRow.GetVisualDescendants().OfType<IconGlyph>().Single();
            Assert.Equal(IconKind.Checkmark, check.Kind);
            Assert.Equal(Brush("PinkBrush"), ((ISolidColorBrush)check.Foreground!).Color);
        }
        finally
        {
            window.Close();
        }
        return Task.CompletedTask;
    });
}
