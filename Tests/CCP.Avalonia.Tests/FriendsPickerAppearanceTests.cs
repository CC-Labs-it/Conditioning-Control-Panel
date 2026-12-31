using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls.Dares;
using ConditioningControlPanel.Controls.Dares;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class FriendsPickerAppearanceTests
{
    // Lane y46 items 2 and 3: the poke chips are DareLook.Choice(compact) word stamps and the invite tiles
    // DareLook.PressTile tiles, as WPF FriendsDrawer.Pickers.cs:31-46 and 104-129 draw them.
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
            // WPF DareLook.Choice(compact, edge: ToneColor(Video)): a TileFace word stamp on a CC3D7A edge with a
            // 4 px base, radius 6, padding 9,3, 15 px bold Barlow print in CardInk; margin 0,0,8,8.
            var face = stamp.GetLogicalDescendants().OfType<Border>().First();
            Assert.Equal(new CornerRadius(6), face.CornerRadius);
            Assert.Equal(new Thickness(1.5, 1.5, 1.5, 4), face.BorderThickness);
            Assert.Equal(new Thickness(9, 3, 9, 3), face.Padding);
            Assert.Equal(DareLook.ToneColor(DareTone.Video), Assert.IsAssignableFrom<ISolidColorBrush>(face.BorderBrush).Color);
            Assert.Equal(DareLook.TileFace, Assert.IsAssignableFrom<ISolidColorBrush>(face.Background).Color);
            Assert.Equal(new Thickness(0, 0, 8, 8), stamp.Margin);
            var word = stamp.GetLogicalDescendants().OfType<TextBlock>().Single();
            Assert.Equal(DareLook.CompactWord, word.FontSize);
            Assert.Equal(FontWeight.Bold, word.FontWeight);
            Assert.Equal(DareLook.CardInk, Assert.IsAssignableFrom<ISolidColorBrush>(word.Foreground).Color);

            drawer.OpenPickerFor("u_on", "invite");
            var tile = drawer.GetLogicalDescendants().OfType<Button>().Single(x => (string?)x.Tag == "friends-invite:goon");
            Assert.False(tile.IsEnabled);
            Assert.NotNull(ToolTip.GetTip(tile));
            // WPF DareLook.PressTile(…, ToneColor(Minutes), padding 4): a Minutes ledge under a TileFace face.
            var tileFace = tile.GetLogicalDescendants().OfType<Border>().First(b => b.Padding == new Thickness(4));
            Assert.Equal(DareLook.TileFace, Assert.IsAssignableFrom<ISolidColorBrush>(tileFace.Background).Color);
            Assert.Contains(tile.GetLogicalDescendants().OfType<Border>(),
                b => b.Background is ISolidColorBrush { Color: var c } && c == DareLook.ToneColor(DareTone.Minutes));
            // WPF Pickers.cs:116: DareLook.Block(lock, Ink, 24) top right, margin 0,4,4,0, over a 58 px picture with a 4 px clip.
            var badge = Assert.IsAssignableFrom<Control>(tile.GetLogicalDescendants().Single(x => x is Control c && (string?)c.Tag == "friends-invite-lock:goon"));
            Assert.Equal(24, badge.Width);
            Assert.Equal(new Thickness(0, 4, 4, 0), badge.Margin);
            var block = badge.GetLogicalDescendants().OfType<Border>().First();
            Assert.Equal(new CornerRadius(5), block.CornerRadius);
            Assert.Equal(DareLook.Ink, Assert.IsAssignableFrom<ISolidColorBrush>(block.Background).Color);
            var clip = tile.GetLogicalDescendants().OfType<Border>().Single(b => (string?)b.Tag == "friends-invite-art");
            Assert.True(clip.ClipToBounds);
            Assert.Equal(new CornerRadius(4), clip.CornerRadius);
            Assert.Equal(58, clip.Height);
            var name = tile.GetLogicalDescendants().OfType<TextBlock>().Single();
            Assert.Equal(15, name.FontSize);
            Assert.Equal(FontWeight.Bold, name.FontWeight);
            Assert.Equal(new Thickness(3, 4, 3, 1), name.Margin);
            drawer.OnClosed();
            Assert.Null(drawer.OpenPicker);
        }
        finally { drawer?.OnClosed(); host?.Close(); service.Dispose(); FriendsInviteCodes.GoonCode = old; }
    });

    /// <summary>WPF DareLook.PressTo: a tile face whitens while the pointer is over it and goes back after.</summary>
    [Fact]
    public Task AnInviteTileWhitensOnHover() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var old = FriendsInviteCodes.GoonCode;
        var (service, _) = FriendsDrawerTests.Service();
        Window? host = null;
        FriendsDrawer? drawer = null;
        try
        {
            FriendsInviteCodes.GoonCode = () => "ABC123";
            await service.RefreshAsync();
            drawer = new FriendsDrawer(service) { VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top };
            host = new Window { Width = 360, Height = 1000, Content = drawer }; host.Show();
            drawer.OpenPickerFor("u_on", "invite");
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            HeadlessRendering.RenderLiveTree(host);
            var tile = drawer.GetVisualDescendants().OfType<Button>().First(x => (string?)x.Tag == "friends-invite:backroom");
            var face = tile.GetLogicalDescendants().OfType<Border>().First(b => b.Padding == new Thickness(4));
            // The list scrolls under the drawer's foot: bring the tile into the viewport before pointing at it.
            tile.BringIntoView();
            HeadlessRendering.RenderLiveTree(host);
            var centre = tile.TranslatePoint(new Point(tile.Bounds.Width / 2, tile.Bounds.Height / 2), host)!.Value;
            Assert.True(centre.Y < host.Height, $"tile centre {centre} lies below the window");
            global::Avalonia.Headless.HeadlessWindowExtensions.MouseMove(host, centre);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var hit = global::Avalonia.Input.InputExtensions.InputHitTest(host, centre) as Control;
            Assert.True(Colors.White == Assert.IsAssignableFrom<ISolidColorBrush>(face.Background).Color,
                $"over {hit} in {string.Join(" < ", (hit?.GetVisualAncestors() ?? Enumerable.Empty<global::Avalonia.Visual>()).OfType<Control>().Where(c => c.Tag != null).Select(c => c.Tag))}, tile over {tile.IsPointerOver}, at {centre}, tile {tile.Bounds}");
            global::Avalonia.Headless.HeadlessWindowExtensions.MouseMove(host, new Point(1, 1));
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(DareLook.TileFace, Assert.IsAssignableFrom<ISolidColorBrush>(face.Background).Color);
        }
        finally { drawer?.OnClosed(); host?.Close(); service.Dispose(); FriendsInviteCodes.GoonCode = old; }
    });
}
