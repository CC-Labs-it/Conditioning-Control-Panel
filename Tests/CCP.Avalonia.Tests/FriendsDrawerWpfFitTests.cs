using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Controls.Friends;
using ConditioningControlPanel.Services.Friends;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Lane y46 (audit c34): the Friends drawer and rail chip set to WPF 7.4.5's placement, spacing,
/// links, easing and fold rules.</summary>
public sealed partial class FriendsDrawerTests
{
    private static Window ChipHost(FriendsRailChip chip, Control? beside = null, double width = 900, double height = 700)
    {
        chip.HorizontalAlignment = HorizontalAlignment.Left;
        chip.VerticalAlignment = VerticalAlignment.Bottom;
        chip.Margin = new Thickness(40, 0, 0, 20);
        var grid = new Grid { Children = { chip } };
        if (beside != null) grid.Children.Add(beside);
        var w = new Window { Width = width, Height = height, Content = grid };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        return w;
    }

    // Item 1, WPF FriendsRailChip.cs:162-173: Placement Top lines the drawer's left edge up with the chip's (+4).
    [Fact]
    public Task TheDrawerRisesFromTheChipsLeftEdge() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        ChipApp();
        var (svc, _) = Service();
        var chip = new FriendsRailChip(svc) { Width = 200 };
        // Tall enough that the whole drawer fits above the chip (a shorter screen slides it down to stay on it).
        var host = ChipHost(chip, null, 900, 1000);
        try
        {
            chip.Toggle();
            Dispatcher.UIThread.RunJobs();
            Assert.True(chip.IsOpen);
            // Placement only: with motion on (a class earlier in the run can leave it so) the entrance juice is still
            // mid-way, its 0.94 scale and 14 px slide landing the drawer's foot over the chip for a frame.
            chip.Drawer.RenderTransform = null;
            var root = TopLevel.GetTopLevel(chip.Drawer)!;
            HeadlessRendering.RenderLiveTree(root);
            Dispatcher.UIThread.RunJobs();
            var chipLeft = chip.PointToScreen(new Point(0, 0));
            var drawerTopLeft = chip.Drawer.PointToScreen(new Point(0, 0));
            var drawerBottom = chip.Drawer.PointToScreen(new Point(0, chip.Drawer.Bounds.Height));
            Assert.InRange(drawerTopLeft.X, chipLeft.X + 3, chipLeft.X + 5);
            Assert.True(drawerBottom.Y <= chipLeft.Y,
                $"drawer {drawerTopLeft.Y}..{drawerBottom.Y} sits over the chip top {chipLeft.Y} (root {root.PointToScreen(new Point(0, 0))} {root.ClientSize}, drawer {chip.Drawer.Bounds}, host at {host.Position}, screen {host.Screens.Primary?.WorkingArea})");
            await Task.CompletedTask;
        }
        finally { chip.CloseDrawer(); host.Close(); svc.Dispose(); }
    });

    // Light-dismiss question, WPF FriendsRailChip.cs host PreviewMouseDown: the press that folds the drawer goes on
    // to the control under it.
    [Fact]
    public Task TheDismissingPressReachesTheControlUnderIt() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        ChipApp();
        var (svc, _) = Service();
        var chip = new FriendsRailChip(svc) { Width = 200 };
        int clicks = 0;
        var other = new Button { Content = "other", Width = 120, Height = 40, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 20, 20, 0) };
        other.Click += (_, _) => clicks++;
        var host = ChipHost(chip, other);
        try
        {
            chip.Toggle();
            Dispatcher.UIThread.RunJobs();
            Assert.True(chip.IsOpen);
            var at = other.TranslatePoint(new Point(60, 20), host)!.Value;
            host.MouseDown(at, MouseButton.Left);
            host.MouseUp(at, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.False(chip.IsOpen);
            Assert.Equal(1, clicks);
            await Task.CompletedTask;
        }
        finally { chip.CloseDrawer(); host.Close(); svc.Dispose(); }
    });

    // Item 5, WPF FriendsDrawer.cs:1196-1202 + Blocked.cs:34-39: folding the card keeps a Remove question; the drawer
    // fold forgets it, and so does the launcher's panic fold.
    [Fact]
    public Task TheRemoveQuestionSurvivesTheCardFoldNotTheDrawerFold() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var (svc, _) = Service();
        var d = new FriendsDrawer(svc);
        await svc.RefreshAsync();
        var mia = svc.Snapshot.Friends.First(f => f.Id == "u_on");
        await d.RunMenuAsync(mia, "remove");
        Assert.NotNull(Tagged<Border>(d, "friends-confirm:remove"));
        d.Toggle("u_on");
        Assert.Null(d.OpenId);
        d.Toggle("u_on");
        Assert.NotNull(Tagged<Border>(d, "friends-confirm:remove"));
        d.OnClosed();
        d.OnOpened();
        d.Toggle("u_on");
        Assert.Null(Tagged<Border>(d, "friends-confirm:remove"));
        await d.RunMenuAsync(mia, "remove");
        d.ForgetForPanic();
        d.Render();
        Assert.Null(Tagged<Border>(d, "friends-confirm:remove"));
        d.OnClosed();
        svc.Dispose();
    });

    // Item 16, WPF FriendsDrawer.cs:203-213, 1154-1168: a result and its 5 s hold outlive a fold; a panic clears them.
    [Fact]
    public Task AResultOutlivesTheFoldAndPanicClearsIt() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        ChipApp();
        var (svc, wire) = Service();
        await svc.RefreshAsync();
        wire.ActSucceeds = false;
        var chip = new FriendsRailChip(svc);
        var d = chip.Drawer;
        var timers = new List<(Action Fire, bool[] Dead)>();
        d.After = (fire, _) => { var dead = new bool[1]; timers.Add((fire, dead)); return new Off(dead); };
        var host = ChipHost(chip);
        try
        {
            chip.Toggle();
            Dispatcher.UIThread.RunJobs();
            await d.AnswerRequestAsync(svc.Snapshot.Incoming[0], "accept");
            var text = Tagged<TextBlock>(d, "friends-result")!.Text;
            chip.CloseDrawer();
            Dispatcher.UIThread.RunJobs();
            Assert.False(chip.IsOpen);
            Assert.All(timers, t => Assert.False(t.Dead[0]));
            await Task.Delay(260);   // the chip's reopen guard
            chip.Toggle();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(text, Tagged<TextBlock>(d, "friends-result")?.Text);
            // The hold ends: the line goes.
            foreach (var (fire, dead) in timers.ToList()) if (!dead[0]) fire();
            Assert.Null(Tagged<TextBlock>(d, "friends-result"));
            // A fresh result, then the launcher's panic fold: gone, its hold disposed.
            timers.Clear();
            await d.AnswerRequestAsync(svc.Snapshot.Incoming[0], "accept");
            Assert.NotNull(Tagged<TextBlock>(d, "friends-result"));
            chip.CloseDrawerForPanic();
            Dispatcher.UIThread.RunJobs();
            Assert.All(timers, t => Assert.True(t.Dead[0]));
            await Task.Delay(260);
            chip.Toggle();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(Tagged<TextBlock>(d, "friends-result"));
        }
        finally { chip.CloseDrawer(); host.Close(); svc.Dispose(); }
    });

    private sealed class Off(bool[] dead) : IDisposable { public void Dispose() => dead[0] = true; }

    // Items 6-9, 11-13: WPF's paddings, radii, margins and the dot ring.
    [Fact]
    public Task TheDrawerKeepsWpfsSpacing() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var (svc, _) = Service();
        var d = new FriendsDrawer(svc);
        await svc.RefreshAsync();
        d.Render();
        // Item 6, WPF FriendsDrawer.cs:1050-1052: Add go padding 12,4, 13 pt.
        var go = Tagged<Button>(d, "friends-add-go")!;
        Assert.Equal(new Thickness(12, 4, 12, 4), go.Padding);
        Assert.Equal(13, Assert.IsType<TextBlock>(go.Content).FontSize);
        // Item 7, WPF FootButton (FriendsDrawer.cs:961-975), the bell (:881) and Blocked (Blocked.cs:164): radius 9, padding 8,6.
        foreach (var tag in new[] { "friends-settings", "friends-notices", "friends-blocked-toggle", "friends-add-open" })
        {
            var b = Tagged<Button>(d, tag)!;
            Assert.Equal(new CornerRadius(9), b.CornerRadius);
            Assert.Equal(new Thickness(8, 6, 8, 6), b.Padding);
        }
        // Item 8, WPF FriendsDrawer.cs:937-946: the copy pill.
        var copy = Tagged<Button>(d, "friends-copy")!;
        Assert.Equal(new CornerRadius(6), copy.CornerRadius);
        Assert.Equal(new Thickness(5, 3, 5, 3), copy.Padding);
        Assert.Equal(new Thickness(4, 0, 0, 0), copy.Margin);
        // Item 9, WPF Presence.cs:62-63: the status pill.
        var status = Tagged<Button>(d, "friends-me-status")!;
        Assert.Equal(new CornerRadius(9), status.CornerRadius);
        Assert.Equal(new Thickness(7, 2, 8, 2), status.Padding);
        // Item 13, WPF FriendsLook.cs:234: the presence dot's ring is PanelBrush 1C1233.
        var dot = d.GetLogicalDescendants().OfType<global::Avalonia.Controls.Shapes.Ellipse>().First(e => e.StrokeThickness == 2);
        Assert.Equal(Color.FromRgb(0x1C, 0x12, 0x33), Assert.IsAssignableFrom<ISolidColorBrush>(dot.Stroke).Color);
        // Item 11, WPF Blocked.cs:76-96: the question box.
        await d.RunMenuAsync(svc.Snapshot.Friends.First(f => f.Id == "u_on"), "remove");
        var box = Tagged<Border>(d, "friends-confirm:remove")!;
        Assert.Equal(new Thickness(0, 6, 0, 2), box.Margin);
        Assert.Equal(new Thickness(0, 2, 0, 6), Tagged<TextBlock>(d, "friends-confirm-sub")!.Margin);
        foreach (var tag in new[] { "friends-confirm-keep", "friends-confirm-yes" })
            Assert.Equal(new Thickness(10, 3, 10, 3), Tagged<Button>(d, tag)!.Padding);
        var row = Assert.IsType<StackPanel>(Tagged<Button>(d, "friends-confirm-yes")!.Parent);
        Assert.Equal(default, row.Margin);
        svc.Dispose();
        // Item 12, WPF Blocked.cs:191-196: the empty blocked line (a state with nobody blocked, a fresh local list).
        var (svc2, wire2) = Service();
        wire2.StateBody = State.Replace(",\"blocked\":[{\"id\":\"u_bad\",\"name\":\"Bob\"}]", "");
        var (oldList, oldAccount) = (FriendsBlockList.Shared, FriendsBlockList.Account);
        var entries = new List<BlockedEntry>();
        FriendsBlockList.Shared = new FriendsBlockList(() => entries, rows => entries = rows.ToList());
        FriendsBlockList.Account = () => "me";
        try
        {
            var d2 = new FriendsDrawer(svc2);
            await svc2.RefreshAsync();
            d2.ToggleBlocked();
            Assert.Equal(new Thickness(10, 4, 10, 8), Tagged<TextBlock>(d2, "friends-blocked-empty")!.Margin);
        }
        finally { (FriendsBlockList.Shared, FriendsBlockList.Account) = (oldList, oldAccount); svc2.Dispose(); }
    });

    // Item 4, WPF FriendsDrawer.cs:734-741: the More menu opens under the More tile.
    [Fact]
    public Task TheMoreMenuOpensUnderItsTile() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var (svc, _) = Service();
        var d = new FriendsDrawer(svc);
        var host = new Window { Width = 360, Height = 700, Content = d };
        try
        {
            host.Show();
            await svc.RefreshAsync();
            d.Toggle("u_on");
            Click(d, "friends-action:more");
            var menu = Assert.IsType<ContextMenu>(d.LastMenu);
            Assert.Equal(PlacementMode.BottomEdgeAlignedLeft, menu.Placement);   // WPF Bottom: left edges level (lane zdesk2)
            Assert.Same(Tagged<Button>(d, "friends-action:more"), menu.PlacementTarget);
            menu.Close();
        }
        finally { d.OnClosed(); host.Close(); svc.Dispose(); }
    });

    // Item 10, WPF FriendsDrawer.cs:1065-1088 and Link.cs:76-95: running Segoe UI text with an underlined pink link
    // at its end; a press on the link's words follows it, a press on the lead words does not.
    [Fact]
    public Task TheAddBoxLinksAreUnderlinedWordsInRunningText() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        ChipApp();
        var (svc, _) = Service();
        var d = new FriendsDrawer(svc) { VerticalAlignment = VerticalAlignment.Top };
        var host = new Window { Width = 300, Height = 700, Content = d };
        try
        {
            host.Show();
            await svc.RefreshAsync();
            d.OffersInviteLink = () => true;
            d.ToggleAddBox(true);
            d.Render();
            Dispatcher.UIThread.RunJobs();
            int asked = 0;
            d.InvitesRequested += () => asked++;
            foreach (var tag in new[] { "friends-invite-line", "friends-new-link-line" })
            {
                var line = Tagged<TextBlock>(d, tag)!;
                Assert.Equal("Segoe UI", line.FontFamily.Name);
                Assert.Equal(11.5, line.FontSize);
                Assert.Equal(TextWrapping.Wrap, line.TextWrapping);
                Assert.Equal(new Thickness(2, 6, 0, 0), line.Margin);
                var runs = line.Inlines!.OfType<Run>().ToList();
                Assert.Equal(2, runs.Count);
                Assert.Null(runs[0].TextDecorations);
                Assert.Equal(TextDecorations.Underline, runs[1].TextDecorations);
                Assert.Equal(FriendsDrawer.Pink, runs[1].Foreground);
                Assert.True(line.Bounds.Width <= d.Bounds.Width);
            }
            var invite = Tagged<TextBlock>(d, "friends-invite-line")!;
            var lead = invite.Inlines!.OfType<Run>().First().Text!.Length;
            var linkRect = invite.TextLayout.HitTestTextPosition(lead + 1);
            var onLink = invite.TranslatePoint(linkRect.Center, host)!.Value;
            var onLead = invite.TranslatePoint(invite.TextLayout.HitTestTextPosition(1).Center, host)!.Value;
            host.MouseDown(onLead, MouseButton.Left);
            host.MouseUp(onLead, MouseButton.Left);
            Assert.Equal(0, asked);
            host.MouseDown(onLink, MouseButton.Left);
            host.MouseUp(onLink, MouseButton.Left);
            Assert.Equal(1, asked);
        }
        finally { d.OnClosed(); host.Close(); svc.Dispose(); }
    });

    // Item 15, WPF BounceEase (Bounces 2, Bounciness 3) against values worked out by hand from WPF's formula:
    // S = (1 - 9) / (1 - 3) + 9 / 2 = 8.5, so arc i spans [(3^i - 1) / 17, (3^(i+1) - 1) / 17] with height (1/3)^(2 - i),
    // and on it EaseIn = h·(1 - ((t - mid) / r)²). EaseOut(t) = 1 - EaseIn(1 - t).
    //   t = 0.25: EaseIn(0.75), u = 6.375, log3(13.75) = 2.39, arc 2 [8/17, 26/17], mid 1, r 9/17, h 1: 1 - (17/36)² → EaseOut 289/1296.
    //   t = 0.5:  EaseIn(0.5),  u = 4.25,  log3(9.5) = 2.05, arc 2: 1 - (17/18)² → EaseOut 289/324.
    //   t = 0.7:  EaseIn(0.3),  u = 2.55,  log3(6.1) = 1.65, arc 1 [2/17, 8/17], mid 5/17, r 3/17, h 1/3: (1/3)(1 - 1/900) → EaseOut 1 - 899/2700.
    //   t = 0.9:  EaseIn(0.1),  u = 0.85,  log3(2.7) = 0.90, arc 0 [0, 2/17], mid 1/17, r 1/17, h 1/9: (1/9)(1 - 0.49) → EaseOut 849/900.
    [Theory]
    [InlineData(0.25, 289.0 / 1296.0)]
    [InlineData(0.5, 289.0 / 324.0)]
    [InlineData(0.7, 1.0 - 899.0 / 2700.0)]
    [InlineData(0.9, 849.0 / 900.0)]
    [InlineData(0.0, 0.0)]
    [InlineData(1.0, 1.0)]
    public void TheHopLandsOnWpfsBounce(double t, double expected) =>
        Assert.Equal(expected, FriendsDrawer.WpfBounce.EaseOut(t, 2, 3), 9);
}
