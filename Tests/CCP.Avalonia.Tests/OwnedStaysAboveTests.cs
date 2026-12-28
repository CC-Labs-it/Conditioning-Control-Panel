using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>ccp-bugs #2039: a dialog opened by a pinned panel lay under it, and the panel waited for its answer.</summary>
public class OwnedStaysAboveTests
{
    private static readonly IntPtr Panel = 1, News = 2, Dialog = 3, Card = 9, Other = 8;

    /// <summary>The desktop, top first, with the topmost windows.</summary>
    private sealed class Desk(IntPtr[] order, params IntPtr[] topmost)
    {
        public readonly List<IntPtr> Order = order.ToList();
        public readonly HashSet<IntPtr> Topmost = topmost.ToHashSet();
        public int Moves;

        public bool Repair(params OwnedStaysAbove.Child[] children) => OwnedStaysAbove.Repair(Panel, children,
            Topmost.Contains, (h, o) => Order.IndexOf(h) < Order.IndexOf(o), (h, sibling) =>
            {
                Moves++;
                Order.Remove(h);
                Order.Insert(Order.IndexOf(sibling), h);
                if (Topmost.Contains(sibling)) Topmost.Add(h); else Topmost.Remove(h);
                return true;
            });
    }

    private static OwnedStaysAbove.Child C(IntPtr h, bool topmost = false, bool lifted = false) => new(h, topmost, lifted);

    [Fact]
    public void A_dialog_under_a_pinned_panel_comes_up_right_above_it_and_under_a_lock_card()
    {
        var d = new Desk([Card, Panel, Other, Dialog], Card, Panel);
        Assert.True(d.Repair(C(Dialog)));
        Assert.Equal(new[] { Card, Dialog, Panel, Other }, d.Order);
        Assert.Contains(Dialog, d.Topmost);
        Assert.False(d.Repair(C(Dialog)));
    }

    [Fact]
    public void The_last_opened_window_ends_on_top_of_the_older_one()
    {
        var d = new Desk([Panel, News, Dialog], Panel);
        Assert.True(d.Repair(C(News), C(Dialog)));
        Assert.Equal(new[] { Dialog, News, Panel }, d.Order);
    }

    [Fact]
    public void An_unpinned_panel_takes_its_dialog_back_down()
    {
        var d = new Desk([Dialog, Other, Panel], Dialog);
        Assert.True(d.Repair(C(Dialog, lifted: true)));
        Assert.Equal(new[] { Other, Dialog, Panel }, d.Order);
        Assert.Empty(d.Topmost);
    }

    [Fact]
    public void A_dialog_the_player_pinned_himself_stays_pinned()
    {
        var d = new Desk([Dialog, Other, Panel], Dialog);
        Assert.False(d.Repair(C(Dialog)));
        Assert.Equal(0, d.Moves);
    }

    [Fact]
    public void An_own_topmost_window_stays_where_it_is_when_the_panel_is_pinned_too()
    {
        var d = new Desk([News, Card, Panel, Dialog], News, Card, Panel);
        Assert.True(d.Repair(C(News, topmost: true), C(Dialog)));
        Assert.Equal(new[] { News, Card, Dialog, Panel }, d.Order);
    }

    [Fact]
    public void Nothing_moves_when_every_window_is_in_place()
    {
        var d = new Desk([Card, News, Dialog, Other, Panel], Card, News);
        Assert.False(d.Repair(C(News, topmost: true), C(Dialog)));
        Assert.Equal(0, d.Moves);
    }

    [Fact]
    public void A_window_that_asked_for_the_top_keeps_it_while_another_is_repaired()
    {
        var d = new Desk([News, Panel, Dialog], News);
        Assert.True(d.Repair(C(News, topmost: true), C(Dialog)));
        Assert.Equal(new[] { News, Dialog, Panel }, d.Order);
        Assert.Equal(new[] { News }, d.Topmost);
    }
}
