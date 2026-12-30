using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>ccp-bugs #1466: the three sections of Presets and sessions fold from their header, and Sessions has the room.</summary>
public sealed class PresetsFoldTests
{
    private static Task With(double height, Action<Window, PresetsTabView> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        BubbleMotionPickerTests.Setup();
        var saved = CoreSettings.Current.PresetsPageFolded;
        CoreSettings.Current.PresetsPageFolded = new ConditioningControlPanel.Models.AppSettings().PresetsPageFolded;
        var view = new PresetsTabView();
        var host = new Window { Width = 1200, Height = height, Content = view };
        try { host.Show(); Settle(); body(host, view); }
        finally { host.Close(); CoreSettings.Current.PresetsPageFolded = saved; Dispatcher.UIThread.RunJobs(); }
        return Task.CompletedTask;
    });

    private static void Settle() { for (int i = 0; i < 3; i++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); } }

    private static void Press(Window host, Control c, Point? at = null)
    {
        var p = c.TranslatePoint(at ?? new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), host)!.Value;
        host.MouseDown(p, MouseButton.Left); host.MouseUp(p, MouseButton.Left); Settle();
    }

    [Theory]
    [InlineData(790.0, 7)]
    [InlineData(600.0, 4)]
    public Task Sessions_has_the_room_from_the_start(double height, int rows) => With(height, (host, view) =>
    {
        Assert.True(view.IsFolded("presets"));
        Assert.False(view.IsFolded("sessions"));
        Assert.True(view.IsFolded("takeaway"));
        var list = view.FindControl<ScrollViewer>("SessionRackScroller")!;
        double open = list.Viewport.Height;
        Assert.True(open >= rows * 49 - 5, $"the session list is {open:0} px at {height:0}");
        view.ToggleFold("takeaway"); Settle();
        Assert.True(list.Viewport.Height < open, "Takeaway opened over Sessions");
        Assert.True(list.Viewport.Height >= 2 * 49, $"with Takeaway open the list is {list.Viewport.Height:0} px");
    });

    [Theory]
    [InlineData("presets", "BtnFoldPresets", "PresetsHeader")]
    [InlineData("sessions", "BtnFoldSessions", "SessionsHeader")]
    [InlineData("takeaway", "BtnFoldTakeaway", "TakeawayHeader")]
    public Task Chevron_and_header_open_and_close_and_the_choice_is_kept(string key, string chevron, string header) => With(790, (host, view) =>
    {
        bool folded = view.IsFolded(key);
        Press(host, view.FindControl<Button>(chevron)!);
        Assert.Equal(!folded, view.IsFolded(key));
        Assert.Equal(!folded, new PresetsTabView().IsFolded(key));
        Press(host, view.FindControl<Grid>(header)!, new Point(60, 12));
        Assert.Equal(folded, view.IsFolded(key));
    });

    [Fact]
    public Task The_other_buttons_on_a_header_do_not_fold_it() => With(790, (_, view) =>
    {
        view.FindControl<Button>("HelpBtnSessions")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(view.IsFolded("sessions"));
    });

    [Fact]
    public Task Pointing_at_a_preset_opens_the_section_and_leaves_the_saved_choice() => With(790, (_, view) =>
    {
        var before = CoreSettings.Current.PresetsPageFolded;
        view.Unfold(view.FindControl<Border>("BtnNewPreset")!);
        Assert.False(view.IsFolded("presets"));
        Assert.True(view.FindControl<Border>("BtnNewPreset")!.IsEffectivelyVisible);
        Assert.Equal(before, CoreSettings.Current.PresetsPageFolded);
    });

    [Fact]
    public Task A_section_a_guide_opened_is_not_saved_as_open() => With(790, (_, view) =>
    {
        view.Unfold(view.FindControl<Border>("BtnNewPreset")!);
        view.ToggleFold("takeaway");
        Assert.Equal("presets", CoreSettings.Current.PresetsPageFolded);
        Assert.False(view.IsFolded("presets"));
        Assert.False(view.IsFolded("takeaway"));
    });

    [Fact]
    public Task The_import_line_shows_while_takeaway_is_folded() => With(790, (_, view) =>
    {
        view.HandlePresetDrop("C:/no-such-file.preset.json"); Settle();
        Assert.True(view.IsFolded("takeaway"));
        Assert.True(view.FindControl<TextBlock>("DropZoneStatus")!.IsEffectivelyVisible);
    });

    [Fact]
    public Task A_revealed_session_opens_the_list() => With(790, (_, view) =>
    {
        view.ToggleFold("sessions"); Settle();
        var id = ((ConditioningControlPanel.Models.Session)view.FindControl<StackPanel>("SessionRackPanel")!.Children.OfType<Border>().First().Tag!).Id;
        Assert.NotNull(view.RevealSession(id));
        Assert.False(view.IsFolded("sessions"));
    });

    [Fact]
    public Task Everything_folded_leaves_three_header_lines_together() => With(790, (_, view) =>
    {
        view.ToggleFold("sessions"); Settle();
        double top = view.FindControl<Border>("PresetsZone")!.Bounds.Top;
        Assert.True(view.FindControl<Border>("TakeawayZone")!.Bounds.Bottom - top < 260);
    });
}
