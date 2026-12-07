using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class InputMenuThemeTests
{
    [Fact]
    public Task ContextMenuUsesHouseSurfaceAndRespectsLocalValues() => Run(window =>
    {
        var button = new Button();
        var menu = new ContextMenu { Items = { new MenuItem { Header = new Border() } } };
        button.ContextMenu = menu;
        window.Content = button;
        window.Show();
        menu.Open(button);
        Dispatcher.UIThread.RunJobs();

        Assert.Same(Application.Current!.FindResource("InputContextMenuTheme"), menu.Theme);
        Assert.Equal(Colour(window, "ElevatedSurfaceBrush"), ((ISolidColorBrush)menu.Background!).Color);
        Assert.Equal(Colour(window, "TransparentPink20Brush"), ((ISolidColorBrush)menu.BorderBrush!).Color);
        Assert.Equal(new Thickness(1), menu.BorderThickness);
        Assert.Equal(new CornerRadius(10), menu.CornerRadius);
        Assert.Equal(new Thickness(4), menu.Padding);
        var presenter = menu.GetVisualDescendants().OfType<ItemsPresenter>().Single(p => p.Name == "PART_ItemsPresenter");
        Assert.Equal(new Thickness(0), presenter.Margin);

        menu.Background = Brushes.Red;
        menu.CornerRadius = new CornerRadius(8);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Colors.Red, ((ISolidColorBrush)menu.Background).Color);
        Assert.Equal(new CornerRadius(8), menu.CornerRadius);
        menu.Close();
        return Task.CompletedTask;
    });

    [Fact]
    public Task TextBoxFlyoutUsesHouseSurfaceRowsAndDividers() => Run(window =>
    {
        var box = new TextBox { Text = "abc" };
        var flyout = new MenuFlyout { Items = { new MenuItem { Header = "Cut" }, new Separator(), new MenuItem { Header = "Copy", IsEnabled = false } } };
        box.ContextFlyout = flyout;
        window.Content = box;
        window.Show();
        flyout.ShowAt(box);
        Dispatcher.UIThread.RunJobs();

        var presenter = ((MenuItem)flyout.Items[0]!).FindLogicalAncestorOfType<MenuFlyoutPresenter>()!;
        Assert.Same(Application.Current!.FindResource("InputMenuFlyoutPresenterTheme"), presenter.Theme);
        var surface = presenter.GetVisualDescendants().OfType<Border>().First(b => b.Name == "LayoutRoot");
        Assert.Equal(Colour(window, "ElevatedSurfaceBrush"), ((ISolidColorBrush)surface.Background!).Color);
        Assert.Equal(Colour(window, "TransparentPink20Brush"), ((ISolidColorBrush)surface.BorderBrush!).Color);
        Assert.Equal(new CornerRadius(10), surface.CornerRadius);
        Assert.Equal(new Thickness(4), surface.Padding);

        var cut = (MenuItem)flyout.Items[0]!;
        Assert.Equal(new Thickness(10, 6), cut.Padding);
        Assert.Equal(new CornerRadius(6), cut.CornerRadius);
        Assert.Equal(0.45, ((MenuItem)flyout.Items[2]!).Opacity);
        var divider = (Separator)flyout.Items[1]!;
        Assert.Same(Application.Current.FindResource("InputSeparatorTheme"), divider.Theme);
        Assert.Equal(new Thickness(6, 4), divider.Margin);
        flyout.Hide();
        return Task.CompletedTask;
    });

    [Fact]
    public Task MenuSeparatorUsesTheKeyedWpfInset() => Run(window =>
    {
        var standalone = new Separator();
        var divider = new Separator();
        var button = new Button();
        var menu = new ContextMenu { Items = { new MenuItem { Header = new Border() }, divider } };
        button.ContextMenu = menu;
        window.Content = new StackPanel { Children = { standalone, button } };
        window.Show();
        menu.Open(button);
        Dispatcher.UIThread.RunJobs();

        Assert.NotSame(Application.Current!.FindResource("InputSeparatorTheme"), standalone.Theme);
        Assert.Same(Application.Current.FindResource("InputSeparatorTheme"), divider.Theme);
        Assert.Equal(1, divider.Height);
        Assert.Equal(new Thickness(6, 4), divider.Margin);
        Assert.Equal(Colour(window, "GlassBorderBrush"), ((ISolidColorBrush)divider.Background!).Color);
        var line = divider.GetVisualDescendants().OfType<Border>().Single();
        Assert.Equal(1, line.Bounds.Height);
        Assert.Equal(Colour(window, "GlassBorderBrush"), ((ISolidColorBrush)line.Background!).Color);
        divider.Background = Brushes.Red;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Colors.Red, ((ISolidColorBrush)line.Background!).Color);
        menu.Close();
        return Task.CompletedTask;
    });

    [Fact]
    public Task StandaloneAndMenuBarDividersUseWpfInsets() => Run(window =>
    {
        var standalone = new Separator();
        var divider = new Separator();
        var menu = new Menu { Items = { divider } };
        window.Content = new StackPanel { Children = { standalone, menu } };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.Same(Application.Current!.FindResource("InputStandaloneSeparatorTheme"), standalone.Theme);
        Assert.Equal(new Thickness(0, 6), standalone.Margin);
        Assert.Equal(1, standalone.Height);
        Assert.Equal(Colour(window, "GlassBorderBrush"), ((ISolidColorBrush)standalone.Background!).Color);
        Assert.Same(Application.Current.FindResource("InputSeparatorTheme"), divider.Theme);
        Assert.Equal(new Thickness(6, 4), divider.Margin);
        Assert.Equal(1, divider.Height);
        standalone.Margin = new Thickness(0, 0, 0, 10);
        Assert.Equal(new Thickness(0, 0, 0, 10), standalone.Margin);
        return Task.CompletedTask;
    });

    [Fact]
    public Task DeeperFileMenuUsesTheKeyedDividerBrush() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var editor = new DeeperEditorWindow();
        try
        {
            editor.Show();
            Dispatcher.UIThread.RunJobs();
            var menu = editor.GetVisualDescendants().OfType<Menu>().Single();
            var file = (MenuItem)menu.Items[0]!;
            file.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();
            var dividers = file.Items.OfType<Separator>().ToArray();
            Assert.Equal(2, dividers.Length);
            foreach (var divider in dividers)
            {
                Assert.Same(Application.Current!.FindResource("InputSeparatorTheme"), divider.Theme);
                Assert.Equal(new Thickness(6, 4), divider.Margin);
                Assert.Equal(1, divider.Height);
                Assert.Equal(Colour(editor, "GlassBorderBrush"), ((ISolidColorBrush)divider.Background!).Color);
                var line = divider.GetVisualDescendants().OfType<Border>().Single();
                Assert.Equal(Colour(editor, "GlassBorderBrush"), ((ISolidColorBrush)line.Background!).Color);
            }
            var standalone = editor.FindControl<StackPanel>("RuleRegionDetails")!.Children.OfType<Separator>().Single();
            Assert.Equal(Colour(editor, "DeeperAccentTransparent40Brush"), ((ISolidColorBrush)standalone.Background!).Color);
            dividers[0].Background = Brushes.Red;
            Assert.Equal(Colors.Red, ((ISolidColorBrush)dividers[0].Background!).Color);
        }
        finally
        {
            editor.Close();
            Dispatcher.UIThread.RunJobs();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task MenuBarRowsUseHouseChrome() => Run(window =>
    {
        var row = new MenuItem { Header = "Row" };
        var top = new MenuItem { Header = "Top", Items = { row } };
        window.Content = new Menu { Items = { top } };
        window.Show();
        top.IsSubMenuOpen = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new Thickness(10, 6), row.Padding);
        Assert.Equal(new Thickness(0, 1), row.Margin);
        Assert.Equal(new CornerRadius(6), row.CornerRadius);
        row.IsSelected = true;
        Dispatcher.UIThread.RunJobs();
        var border = row.GetVisualDescendants().OfType<Border>().First(x => x.Name == "PART_LayoutRoot");
        Assert.Equal(Colour(window, "TransparentPink20Brush"), ((ISolidColorBrush)border.Background!).Color);
        row.IsEnabled = false;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0.45, row.Opacity);
        top.IsSubMenuOpen = false;
        return Task.CompletedTask;
    });

    // WPF Inputs.xaml:543-612: TopLevelItem / TopLevelHeader chrome and the dropdown shell.
    [Fact]
    public Task MenuBarTopLevelEntriesUseHouseRolesAndDropdownShell() => Run(window =>
    {
        var plain = new MenuItem { Header = "Plain" };
        var top = new MenuItem { Header = "Top", Items = { new MenuItem { Header = "Row" } } };
        window.Content = new Menu { Items = { top, plain } };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        foreach (var item in new[] { top, plain })
        {
            Assert.Equal(new Thickness(10, 4), item.Padding);
            Assert.Equal(new CornerRadius(6), item.CornerRadius);
            Assert.Equal(Colour(window, "TextLightBrush"), ((ISolidColorBrush)item.Foreground!).Color);
        }
        plain.IsSelected = true;
        Dispatcher.UIThread.RunJobs();
        var plainRoot = plain.GetVisualDescendants().OfType<Border>().First(x => x.Name == "PART_LayoutRoot");
        Assert.Equal(Colour(window, "TransparentPink20Brush"), ((ISolidColorBrush)plainRoot.Background!).Color);

        top.IsSubMenuOpen = true;
        Dispatcher.UIThread.RunJobs();
        var topRoot = top.GetVisualDescendants().OfType<Border>().First(x => x.Name == "PART_LayoutRoot");
        Assert.Equal(Colour(window, "TransparentPink40Brush"), ((ISolidColorBrush)topRoot.Background!).Color);
        var shell = (Border)top.GetVisualDescendants().OfType<Popup>().Single(x => x.Name == "PART_Popup").Child!;
        Assert.Same(Application.Current!.FindResource("InputTopLevelMenuItemTheme"), top.Theme);
        Assert.Equal(Colour(window, "ElevatedSurfaceBrush"), ((ISolidColorBrush)shell.Background!).Color);
        Assert.Equal(Colour(window, "TransparentPink20Brush"), ((ISolidColorBrush)shell.BorderBrush!).Color);
        Assert.Equal(new Thickness(1), shell.BorderThickness);
        Assert.Equal(new CornerRadius(10), shell.CornerRadius);
        Assert.Equal(new Thickness(4), shell.Padding);
        Assert.Equal(new Thickness(0, 4, 0, 0), shell.Margin);
        var rows = shell.GetVisualDescendants().OfType<ItemsPresenter>().Single(x => x.Name == "PART_ItemsPresenter");
        Assert.Equal(new Thickness(0), rows.Margin);
        top.IsSubMenuOpen = false;

        plain.IsEnabled = false;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0.45, plain.Opacity);
        return Task.CompletedTask;
    });

    // WPF DeeperEditorWindow.xaml:155-206,476-486: File rows use the local TimelineCtxMenuItem.
    [Fact]
    public Task DeeperFileRowsKeepTheirLocalRowChrome() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var editor = new DeeperEditorWindow();
        try
        {
            editor.Show();
            var file = (MenuItem)editor.GetVisualDescendants().OfType<Menu>().Single().Items[0]!;
            file.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();
            var row = editor.FindControl<MenuItem>("MenuSave")!;
            Assert.Equal(new Thickness(10, 6), row.Padding);
            Assert.Equal(new Thickness(0), row.Margin);
            Assert.Equal(new CornerRadius(0), row.CornerRadius);
            Assert.Equal(12, row.FontSize);
            row.IsSelected = true;
            Dispatcher.UIThread.RunJobs();
            var border = row.GetVisualDescendants().OfType<Border>().First(x => x.Name == "PART_LayoutRoot");
            Assert.Equal(new CornerRadius(0), border.CornerRadius);
            Assert.Equal(Colour(editor, "DeeperMenuItemHoverBgBrush"), ((ISolidColorBrush)border.Background!).Color);
            row.IsSelected = false;
            row.IsEnabled = false;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, row.Opacity);
            var header = row.GetVisualDescendants().OfType<ContentPresenter>().Single(x => x.Name == "PART_HeaderPresenter");
            Assert.Equal(Color.Parse("#666666"), ((ISolidColorBrush)header.Foreground!).Color);
            file.IsSubMenuOpen = false;
        }
        finally
        {
            editor.Close();
            Dispatcher.UIThread.RunJobs();
        }
        return Task.CompletedTask;
    });

    private static void Setup()
    {
        if (Application.Current is not null) return;
        var fonts = global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options(systemEmoji: false);
        var mappings = new Dictionary<string, FontFamily>(fonts.FontFamilyMappings!);
        mappings["Segoe UI"] = mappings["Segoe UI Black"] = new FontFamily(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Inter);
        fonts.FontFamilyMappings = mappings;
        global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().With(fonts).UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private static Color Colour(Window window, string key) => ((ISolidColorBrush)window.FindResource(key)!).Color;

    private static Task Run(Func<Window, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var window = new Window { Width = 500, Height = 400 };
        try { await body(window); }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });
}
