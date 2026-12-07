using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Media;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Controls;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class FriendsPickerAppearanceTests
{
    [Fact]
    public Task PokeStampsAndLockedInviteMatchWpfAndClose() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var old = FriendsInviteCodes.GoonCode;
        var (service, _) = FriendsDrawerTests.Service();
        Window? host = null;
        FriendsDrawer? drawer = null;
        try
        {
            FriendsInviteCodes.GoonCode = () => null;
            await service.RefreshAsync();
            drawer = new FriendsDrawer(service);
            host = new Window { Content = drawer }; host.Show();
            drawer.OpenPickerFor("u_on", "poke");
            var stamp = drawer.GetLogicalDescendants().OfType<Button>().First(x => (x.Tag as string)?.StartsWith("friends-poke:") == true);
            // WPF FriendsDrawer.Pickers.cs:31-45 and DareLook.cs:172,797: compact stamp, radius 6, Video edge.
            Assert.Equal(new CornerRadius(6), stamp.CornerRadius);
            Assert.Equal(Color.FromRgb(0xCC, 0x3D, 0x7A), Assert.IsAssignableFrom<ISolidColorBrush>(stamp.BorderBrush).Color);
            drawer.OpenPickerFor("u_on", "invite");
            var tile = drawer.GetLogicalDescendants().OfType<Button>().Single(x => (string?)x.Tag == "friends-invite:goon");
            Assert.False(tile.IsEnabled);
            Assert.NotNull(ToolTip.GetTip(tile));
            // WPF FriendsDrawer.Pickers.cs:76-84,114-121: disabled with its tooltip and a padlock badge over the art.
            // WPF Pickers.cs:116 and DareLook.cs:826-833: Ink block with a 5 px radius.
            var badge = Assert.IsType<Border>(tile.GetLogicalDescendants().Single(x => x is Control c && (string?)c.Tag == "friends-invite-lock:goon"));
            Assert.Equal(new CornerRadius(5), badge.CornerRadius);
            Assert.Equal(Color.FromRgb(0x3A, 0x1D, 0x78), Assert.IsAssignableFrom<ISolidColorBrush>(badge.Background).Color);
            // WPF Pickers.cs:107-108: the picture keeps rounded corners, so the clip is a rounded Border.
            var clip = Assert.IsType<Border>(Assert.IsType<Grid>(badge.Parent).Parent);
            Assert.True(clip.ClipToBounds);
            Assert.Equal(new CornerRadius(9, 9, 0, 0), clip.CornerRadius);
            drawer.OnClosed();
            Assert.Null(drawer.OpenPicker);
        }
        finally { drawer?.OnClosed(); host?.Close(); service.Dispose(); FriendsInviteCodes.GoonCode = old; }
    });
}
