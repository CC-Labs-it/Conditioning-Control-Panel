using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using ConditioningControlPanel.Models.Deeper;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class DeeperEditorMenuChromeExtraTests
{
    [Fact]
    public Task FileMenuEntryAndPopupUseEditorMenuItemChrome() => RunEditor(editor =>
    {
        var file = (MenuItem)editor.GetVisualDescendants().OfType<Menu>().Single().Items[0]!;
        Assert.Equal(ColorOf(editor, "TextLightBrush"), BrushColor(file.Foreground));
        Assert.Equal(new Thickness(10, 6), file.Padding);
        Assert.Equal(new CornerRadius(0), file.CornerRadius);
        var root = Part<Border>(file, "PART_LayoutRoot");
        Assert.Equal(new CornerRadius(0), root.CornerRadius);

        file.IsSelected = true; Dispatcher.UIThread.RunJobs();
        Assert.Equal(ColorOf(editor, "DeeperMenuItemHoverBgBrush"), BrushColor(root.Background));

        file.IsSelected = false; file.IsSubMenuOpen = true; Dispatcher.UIThread.RunJobs();
        Assert.Equal(ColorOf(editor, "DeeperMenuItemHoverBgBrush"), BrushColor(root.Background));

        var popup = Part<Popup>(file, "PART_Popup");
        Assert.Equal(2, popup.VerticalOffset);
        Assert.Equal(InputPopupFx.Motion.Fade, InputPopupFx.GetAnimation(popup));
        AssertDeeperPopupBorder(editor, PopupBorder(popup));

        file.IsSubMenuOpen = false; Dispatcher.UIThread.RunJobs();
    });

    [Fact]
    public Task TimelineContextMenuRowsAndSubmenusUseTimelineCtxMenuItemChrome() => RunEditor(editor =>
    {
        var canvas = editor.FindControl<Canvas>("TimelineCanvas")!;
        var menu = canvas.ContextMenu!;
        menu.Open(canvas); Dispatcher.UIThread.RunJobs();

        var topItems = menu.Items.OfType<MenuItem>().ToArray();
        var (addEffect, addRule) = (topItems[0], topItems[1]);
        Assert.Equal(ColorOf(editor, "DeeperAccentBrush"), BrushColor(addEffect.Foreground));
        AssertTimelineRow(editor, addEffect);
        var chevron = Part<IconGlyph>(addEffect, "PART_ChevronPath");
        Assert.True(chevron.IsVisible);
        Assert.Equal(ColorOf(editor, "DeeperAccentBrush"), BrushColor(chevron.Foreground));

        addEffect.IsSubMenuOpen = true; Dispatcher.UIThread.RunJobs();
        var effectPopup = Part<Popup>(addEffect, "PART_Popup");
        Assert.Equal(-2, effectPopup.HorizontalOffset);
        Assert.Equal(InputPopupFx.Motion.Fade, InputPopupFx.GetAnimation(effectPopup));
        AssertDeeperPopupBorder(editor, PopupBorder(effectPopup));

        var haptic = editor.FindControl<MenuItem>("CtxEffectHaptic")!;
        Assert.Equal(Colors.White, BrushColor(haptic.Foreground));
        AssertTimelineRow(editor, haptic, checkDisabled: true);
        Assert.False(Part<IconGlyph>(haptic, "PART_ChevronPath").IsVisible);

        addEffect.IsSubMenuOpen = false; addRule.IsSubMenuOpen = true; Dispatcher.UIThread.RunJobs();
        var rulePopup = Part<Popup>(addRule, "PART_Popup");
        Assert.Equal(-2, rulePopup.HorizontalOffset);
        AssertDeeperPopupBorder(editor, PopupBorder(rulePopup));

        addRule.IsSubMenuOpen = false; menu.Close(); Dispatcher.UIThread.RunJobs();
    });

    [Fact]
    public Task TimelineItemContextMenuRowsUseTimelineCtxMenuItemChrome() => RunEditor(editor =>
    {
        editor.FindControl<Button>("BtnAddRuleHero")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var pin = editor.TimelineCanvas.Children.OfType<Rectangle>().First(r => r.Tag is EnhancementRule);
        var ptr = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        var props = new PointerPointProperties(RawInputModifiers.RightMouseButton, PointerUpdateKind.RightButtonPressed);
        pin.RaiseEvent(new PointerPressedEventArgs(pin, ptr, editor.TimelineCanvas, new Point(10, 10), 0, props, KeyModifiers.None));
        var itemMenu = editor.TimelineCanvas.ContextMenu!;
        Assert.NotSame(editor.TimelineCtxMenu, itemMenu);
        itemMenu.Open(editor.TimelineCanvas); Dispatcher.UIThread.RunJobs();

        var items = itemMenu.Items.OfType<MenuItem>().ToDictionary(m => m.Name ?? "");
        Assert.Equal(Colors.White, BrushColor(items["CtxItemDuplicate"].Foreground));
        AssertTimelineRow(editor, items["CtxItemDuplicate"]);
        // WPF TimelineCtxMenuItem (DeeperEditorWindow.xaml:155-208) has no gesture text presenter.
        Assert.NotNull(items["CtxItemDuplicate"].InputGesture);
        Assert.DoesNotContain(items["CtxItemDuplicate"].GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "Ctrl+D");

        var copy = items["CtxItemCopy"];
        Assert.False(copy.IsEnabled);
        Assert.Equal(1, copy.Opacity);
        Assert.Equal(Color.Parse("#666666"), BrushColor(Part<ContentPresenter>(copy, "PART_HeaderPresenter").Foreground));

        itemMenu.Close(); Dispatcher.UIThread.RunJobs();
    });

    private static void AssertTimelineRow(Window editor, MenuItem row, bool checkDisabled = false)
    {
        Assert.Equal(new Thickness(10, 6), row.Padding);
        Assert.Equal(new Thickness(0), row.Margin);
        Assert.Equal(new CornerRadius(0), row.CornerRadius);
        Assert.Equal(12, row.FontSize);
        Assert.Equal("Arrow", row.Cursor?.ToString());
        row.IsSelected = true; Dispatcher.UIThread.RunJobs();
        var root = Part<Border>(row, "PART_LayoutRoot");
        Assert.Equal(new CornerRadius(0), root.CornerRadius);
        Assert.Equal(ColorOf(editor, "DeeperMenuItemHoverBgBrush"), BrushColor(root.Background));
        row.IsSelected = false;
        if (!checkDisabled) return;
        row.IsEnabled = false; Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, row.Opacity);
        Assert.Equal(Color.Parse("#666666"), BrushColor(Part<ContentPresenter>(row, "PART_HeaderPresenter").Foreground));
    }

    private static void AssertDeeperPopupBorder(Window editor, Border border)
    {
        Assert.Equal(new CornerRadius(8), border.CornerRadius);
        Assert.Equal(new Thickness(2), border.BorderThickness);
        Assert.Equal(new Thickness(4), border.Padding);
        Assert.Equal(ColorOf(editor, "DarkerBgBrush"), BrushColor(border.Background));
        Assert.Equal(ColorOf(editor, "DeeperAccentBrush"), BrushColor(border.BorderBrush));
    }

    private static Border PopupBorder(Popup popup) =>
        popup.Child as Border ?? popup.Child!.GetVisualDescendants().OfType<Border>().First();

    private static T Part<T>(Visual host, string name) where T : Control =>
        host.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    private static Color ColorOf(Window window, string key) => ((ISolidColorBrush)window.FindResource(key)!).Color;
    private static Color BrushColor(IBrush? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

    private static Task RunEditor(Action<DeeperEditorWindow> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var editor = new DeeperEditorWindow();
        try { editor.Show(); editor.UpdateLayout(); Dispatcher.UIThread.RunJobs(); body(editor); }
        finally { editor.ForceClose(); }
        return Task.CompletedTask;
    });
}
