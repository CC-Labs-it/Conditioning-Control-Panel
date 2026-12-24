using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>What keeps the panel quick (owner, 2026-12-24): hover lines without a window of their own, half the pictures
/// while another program is in front, and the Studio page built before anybody asks for it.</summary>
public sealed class QuickPanelTests
{
    [Fact]
    public void A_window_behind_others_keeps_moving_at_half_the_rate() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var window = new Window { Width = 300, Height = 200, Content = new Border() };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var source = TopLevelFrameSource.For(window);
            Assert.False(source.IsCalmIdle);
            source.SetBehind(true);
            Assert.True(source.IsCalmIdle);
            var clock = new FrameClock((Visual)window.Content!) { Interval = TimeSpan.FromSeconds(1d / 30), PauseWhenInactive = true };
            clock.Start();
            Assert.False(source.Gated(clock));   // slower, never stopped
            source.SetBehind(false);
            Assert.False(source.IsCalmIdle);
            clock.Stop();
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task Another_program_in_front_eases_the_panel_and_our_own_windows_do_not() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        ShellTestPlatform.Ensure();
        var panel = new Window { Width = 300, Height = 200, Content = new Border() };
        var avatar = new Window { Width = 100, Height = 100, Content = new Border(), ShowActivated = false };
        static void Front(Window w, bool on)
        {
            // What Windows tells the window; Avalonia keeps the member to itself.
            const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            object impl = w.PlatformImpl!;
            var told = impl.GetType().GetInterfaces().SelectMany(t => t.GetProperties(any)).First(p => p.Name == (on ? "Activated" : "Deactivated"));
            ((Action?)told.GetValue(impl))?.Invoke();
            Assert.Equal(on, w.IsActive);
        }
        static async Task Settle() { await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle); }
        try
        {
            panel.Show(); avatar.Show(); await Settle();   // a window says that it is in front a moment after it opens
            var source = TopLevelFrameSource.For(panel);
            Front(panel, false);
            source.EaseBehindOtherPrograms();
            source.EaseBehindOtherPrograms();   // Opened comes again after the tray
            await Settle();
            Assert.True(source.IsBehind);       // it opened behind another program

            Front(panel, true); Assert.False(source.IsBehind);
            Front(panel, false); await Settle(); Assert.True(source.IsBehind);

            Front(avatar, true); await Settle(); Assert.False(source.IsBehind);   // straight from the other program to the avatar
            Front(avatar, false); await Settle(); Assert.True(source.IsBehind);

            Front(avatar, true); Front(avatar, false); Front(panel, true); await Settle(); Assert.False(source.IsBehind);

            Front(panel, false); await Settle();
            panel.MouseMove(new Point(50, 50), RawInputModifiers.None);
            await Settle(); Assert.False(source.IsBehind);                       // the pointer on it is enough
        }
        finally { avatar.Close(); panel.Close(); }
    });

    [Fact]
    public Task Studio_is_built_ahead_only_while_the_panel_is_on_screen() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        ShellTestPlatform.Ensure();
        var shell = new MainShellWindow { Width = 1200, Height = 860 };
        try
        {
            shell.Show();
            shell.Hide();                                  // the tray, the launcher or a game
            shell.BuildStudioWhenResting(200, 100);
            await Task.Delay(900);
            Assert.DoesNotContain("StudioTab", shell.MaterializedLazyTabs);

            shell.Show();
            for (int i = 0; i < 100 && !shell.MaterializedLazyTabs.Contains("StudioTab"); i++) await Task.Delay(100);
            Assert.Contains("StudioTab", shell.MaterializedLazyTabs);
            Assert.False(shell.NamedIfCreated<Control>("StudioTab")!.IsVisible);   // built, not opened
        }
        finally { shell.Close(); Dispatcher.UIThread.RunJobs(); }
    });

    [Fact]
    public void Hover_lines_open_inside_the_main_window_and_nowhere_else() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        ShellTips.Hook();
        var shell = new MainShellWindow { Width = 1200, Height = 860 };
        var other = new Window { Width = 300, Height = 200, Content = new Border() };
        try
        {
            shell.Show();
            other.Show();
            Dispatcher.UIThread.RunJobs();
            var door = shell.FindControl<Button>("DoorHome")!;
            Assert.True(ShellTips.Inside(door));
            Assert.False(ShellTips.Inside((Control)other.Content!));
            ToolTip.SetTip(door, "Home");
            ToolTip.SetIsOpen(door, true);
            Dispatcher.UIThread.RunJobs();
            Assert.True(ToolTip.GetShouldUseOverlayLayer(door));
            var line = Assert.Single(shell.GetVisualDescendants().OfType<ToolTip>());
            Assert.False(line.IsHitTestVisible);   // it never catches the pointer it slid under
            ToolTip.SetIsOpen(door, false);

            // The pointer itself, on a tile of Home.
            var card = shell.GetVisualDescendants().OfType<FeatureCard>().First(c => c.IsEffectivelyVisible && ToolTip.GetTip(c) is string);
            ToolTip.SetShowDelay(card, 0);
            HeadlessInput.RenderLiveTree(shell);
            var at = card.TranslatePoint(new Point(card.Bounds.Width * .5, card.Bounds.Height * .5), shell)!.Value;
            shell.MouseMove(at, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.True(ToolTip.GetIsOpen(card), "the pointer opens the line of a tile");
            Assert.Equal(DashCardTip.Text(), Assert.Single(shell.GetVisualDescendants().OfType<ToolTip>()).Content);
            HeadlessInput.RenderLiveTree(shell);
            shell.MouseMove(at + new Point(3, 2), RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.True(ToolTip.GetIsOpen(card), "it stays while the pointer moves on the tile");
            ToolTip.SetIsOpen(card, false);
        }
        finally { other.Close(); shell.Close(); Dispatcher.UIThread.RunJobs(); }
    });
}
