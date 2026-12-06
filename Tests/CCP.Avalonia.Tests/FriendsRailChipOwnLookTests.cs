using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class FriendsDrawerTests
{
    // WPF FriendsRailChip.cs:202-207,224,297: the chip wears your own frame and picture and repaints when they change.
    [Fact]
    public Task RailChipWearsOwnLookAndRepaintsOnChange() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        ChipApp();
        var (svc, _) = Service();
        var chip = new FriendsRailChip(svc);
        PlayerLook? look = null;
        var reads = 0;
        chip.Drawer.MeLook = () => { reads++; return look; };
        var owner = new Window { Content = chip, Width = 400, Height = 400 };
        try
        {
            owner.Show();
            var face = Assert.IsType<Border>(chip.Children[0]);
            Image? frame() => face.GetVisualDescendants().OfType<Image>().FirstOrDefault(i => Equals(i.Tag, "friends-frame"));
            Assert.Null(frame());

            look = new PlayerLook("avatar_bambi_1", ShopCosmeticsRegistry.FrameIds()!.First());
            ProfileEquipSync.RaiseOwnLook();
            Assert.NotNull(frame());
            Assert.IsType<ImageBrush>(((Border)((Grid)((Grid)face.Child!).Children[0]).Children[0]).Background);

            // An open drawer's own row repaints with it (WPF FriendsRailChip.cs:213, FriendsDrawer.cs:304).
            chip.Toggle();
            Assert.True(chip.IsOpen);
            bool drawerFramed() => chip.Drawer.GetVisualDescendants().OfType<Image>().Any(i => Equals(i.Tag, "friends-frame"));
            Assert.True(drawerFramed());
            look = null;
            ProfileEquipSync.RaiseOwnLook();
            Assert.Null(frame());
            Assert.False(drawerFramed());
            chip.Toggle();

            owner.Close();
            var before = reads;
            ProfileEquipSync.RaiseOwnLook();
            Assert.Equal(before, reads);   // detached: no longer listening
            await Task.CompletedTask;
        }
        finally { owner.Close(); svc.Dispose(); }
    });

    // WPF FriendsDrawer.cs:1230-1233: signed out wears nothing; signed in wears the sanitized own slots.
    [Fact]
    public Task DrawerMeLookFollowsSignInAndSanitizedSlots() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        ChipApp();
        var oldLogged = CoreAccount.IsLoggedInProvider;
        var oldCosmetics = CoreSettings.Current.ProfileCosmetics;
        try
        {
            CoreSettings.Current.ProfileCosmetics = new ProfileCosmetics { AvatarId = "avatar_bambi_1", FrameId = "not.a.frame" };
            var d = new FriendsDrawer(null);
            CoreAccount.IsLoggedInProvider = () => false;
            Assert.Null(d.MeLook());
            CoreAccount.IsLoggedInProvider = () => true;
            Assert.Equal(new PlayerLook("avatar_bambi_1", null), d.MeLook());
            await Task.CompletedTask;
        }
        finally
        {
            CoreAccount.IsLoggedInProvider = oldLogged;
            CoreSettings.Current.ProfileCosmetics = oldCosmetics;
        }
    });
}
