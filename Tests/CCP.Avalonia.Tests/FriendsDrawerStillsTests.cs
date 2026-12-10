using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls.Leash;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Lane y46 stills of the drawer's parts (CCP_TEST_EVIDENCE_DIR): the poke picker, the invite picker with
/// a locked tile, the add box with both link lines, the Remove question with the foot row, and the leashed side's
/// own card. No picture surface here shows Scrolller media (the invite tiles wear the shipped feature art).</summary>
public sealed class FriendsDrawerStillsTests
{
    private static async Task<(FriendsDrawer, Window, ConditioningControlPanel.Services.Friends.FriendsService)> Drawer()
    {
        var (svc, _) = FriendsDrawerTests.Service();
        await svc.RefreshAsync();
        var d = new FriendsDrawer(svc) { VerticalAlignment = VerticalAlignment.Top };
        var host = new Window { Width = 340, Height = 760, Content = d, Background = global::Avalonia.Media.Brushes.Black };
        host.Show();
        d.OnOpened();
        Dispatcher.UIThread.RunJobs();
        return (d, host, svc);
    }

    [Fact]
    public Task DrawerPartsStills() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var oldGoon = FriendsInviteCodes.GoonCode;
        var oldHost = FriendsInviteCodes.CanHostGoon;
        // Stills show each part settled: motion off, so the add box is not caught mid fade-in.
        var oldMotion = ConditioningControlPanel.CoreSettings.Current.MotionLevel;
        ConditioningControlPanel.CoreSettings.Current.MotionLevel = ConditioningControlPanel.Models.MotionLevel.Off;
        ConditioningControlPanel.Avalonia.Platform.UiMotionPreference.CacheStamp = long.MinValue;
        var (d, host, svc) = await Drawer();
        // The list scrolls under the drawer foot: bring the part into the viewport, as a player scrolls to it.
        void Into(string tag)
        {
            HeadlessRendering.RenderLiveTree(host);
            d.GetLogicalDescendants().OfType<Control>().FirstOrDefault(c => (c.Tag as string) == tag)?.BringIntoView();
            HeadlessRendering.RenderLiveTree(host);
        }
        try
        {
            d.Toggle("u_on");
            d.OpenPickerFor("u_on", "poke");
            Into("friends-picker:poke");
            FriendsDrawerStills.Save(host, null, "y46-poke.png");

            FriendsInviteCodes.GoonCode = () => null;
            FriendsInviteCodes.CanHostGoon = () => false;
            d.OpenPickerFor("u_on", "invite");
            Assert.Contains(d.GetLogicalDescendants().OfType<Control>(), c => (c.Tag as string)?.StartsWith("friends-invite-lock:") == true);
            Into("friends-picker:invite");
            FriendsDrawerStills.Save(host, null, "y46-invite.png");

            d.Toggle("u_on");
            d.OffersInviteLink = () => true;
            d.ToggleAddBox(true);
            FriendsDrawerStills.Save(host, null, "y46-addbox.png");

            d.ToggleAddBox(false);
            await d.RunMenuAsync(svc.Snapshot.Friends.First(f => f.Id == "u_on"), "remove");
            Into("friends-confirm:remove");
            FriendsDrawerStills.Save(host, null, "y46-remove-and-foot.png");
        }
        finally
        {
            FriendsInviteCodes.GoonCode = oldGoon;
            FriendsInviteCodes.CanHostGoon = oldHost;
            ConditioningControlPanel.CoreSettings.Current.MotionLevel = oldMotion;
            ConditioningControlPanel.Avalonia.Platform.UiMotionPreference.CacheStamp = long.MinValue;
            d.OnClosed(); host.Close(); svc.Dispose();
        }
    });

    [Fact]
    public Task LeashSelfCardStill() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var card = new LeashSelfCard();
        var host = new Window { Width = 340, Height = 760, Background = global::Avalonia.Media.Brushes.Black,
            Content = new ScrollViewer { Content = new Border { Padding = new Thickness(8), Child = card } } };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(card.GetLogicalDescendants().OfType<Button>().FirstOrDefault(b => (b.Tag as string) == "leash-cut"));
            FriendsDrawerStills.Save(host, null, "y46-leash-self.png");
            await Task.CompletedTask;
        }
        finally { host.Close(); }
    });
}
