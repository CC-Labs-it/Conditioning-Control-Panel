using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// WPF MainWindow.ProfileBubble.cs:208, 222-227 + Controls/ProfileBubbleFrame: the header account chip wears the
/// equipped profile frame (one frame geometry, face / FrameWindowRatio) in place of the pink ring, and takes it
/// off again for no frame. Proof stills go to C:/Projects/ccp-p9-proof/j8/.
/// </summary>
public sealed class ProfileBubbleFrameTests
{
    private const string ProofDir = "C:/Projects/ccp-p9-proof/j8";

    /// <summary>The whole window at 4x, cropped to the chip with room round it (the frame overhangs the chip).</summary>
    private static void Save(Window shell, Control target, string name, string dir = ProofDir)
    {
        if (!Directory.Exists("C:/Projects")) return;
        Directory.CreateDirectory(dir);
        const int k = 4;
        var size = new PixelSize((int)Math.Ceiling(shell.Bounds.Width * k), (int)Math.Ceiling(shell.Bounds.Height * k));
        using var rtb = new RenderTargetBitmap(size, new Vector(96 * k, 96 * k));
        rtb.Render(shell);
        using var ms = new MemoryStream();
        rtb.Save(ms);
        ms.Position = 0;
        using var full = SkiaSharp.SKBitmap.Decode(ms);
        var at = target.TranslatePoint(new Point(0, 0), shell)!.Value;
        var r = new SkiaSharp.SKRectI((int)((at.X - 60) * k), (int)Math.Max(0, (at.Y - 16) * k),
            (int)((at.X + target.Bounds.Width + 30) * k), (int)((at.Y + target.Bounds.Height + 16) * k));
        using var crop = new SkiaSharp.SKBitmap();
        full.ExtractSubset(crop, r);
        using var img = SkiaSharp.SKImage.FromBitmap(crop);
        using var png = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(System.IO.Path.Combine(dir, name), png.ToArray());
    }

    [Fact]
    public Task The_header_bubble_wears_the_equipped_frame_instead_of_the_pink_ring() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var oldSettings = CoreSettings.ServiceProvider; var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        CoreSettings.Current.OfflineMode = true; CoreSettings.Current.OfflineUsername = "frame-test";
        var shell = new MainShellWindow { Width = 1100, Height = 800 };
        try
        {
            shell.Show(); Dispatcher.UIThread.RunJobs();
            var visual = shell.FindControl<Grid>("ProfileBubbleVisual")!;
            var ring = shell.FindControl<Ellipse>("ProfileBubbleRing")!;
            var chip = shell.FindControl<Button>("BtnProfileBubble")!;

            // No frame: the pink ring, as before.
            shell.ApplyProfileBubbleFrame(null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(ring.IsVisible);
            Assert.DoesNotContain(visual.Children.OfType<Image>(), i => Equals(i.Tag, MainShellWindow.ProfileBubbleFrameTag) && i.IsVisible);
            Save(shell, chip, "2-bubble-no-frame.png");

            shell.ApplyProfileBubbleFrame("profile.frame.lace");
            Dispatcher.UIThread.RunJobs();
            var frame = Assert.Single(visual.Children.OfType<Image>(), i => Equals(i.Tag, MainShellWindow.ProfileBubbleFrameTag));
            Assert.True(frame.IsVisible);
            Assert.False(ring.IsVisible);
            Assert.NotNull(frame.Source);
            // 28 px face (34 minus the fill's 3 px margins) / 0.78, centred over the 34 px box.
            Assert.Equal(28 / ShopCosmeticsRegistry.FrameWindowRatio, frame.Width, 3);
            Assert.Equal(-(frame.Width - 34) / 2d, frame.Margin.Left, 3);
            // Over the ring, under the glow ring and the tier badge.
            Assert.Equal(visual.Children.IndexOf(ring) + 1, visual.Children.IndexOf(frame));
            Assert.True(visual.Children.IndexOf(frame) < visual.Children.IndexOf(shell.FindControl<Ellipse>("ProfileBubbleGlowRing")!));
            Save(shell, chip, "2-bubble-lace-frame.png");

            // Taking it off brings the ring back and reuses the one image.
            shell.ApplyProfileBubbleFrame(null);
            Assert.True(ring.IsVisible);
            Assert.False(frame.IsVisible);
            shell.ApplyProfileBubbleFrame("profile.frame.gilt");
            Assert.Single(visual.Children.OfType<Image>(), i => Equals(i.Tag, MainShellWindow.ProfileBubbleFrameTag));
        }
        finally { shell.Close(); Dispatcher.UIThread.RunJobs(); CoreSettings.ServiceProvider = oldSettings; }
        return Task.CompletedTask;
    });

    /// <summary>
    /// Every shop frame id lands on the chip as WPF picks it (ProfileBubbleFrame.cs:26,
    /// CosmeticsCatalog.GetFrameImage(frameId, size) at the chip's ~36 px frame): a drawn frame (Core ProfileFrames)
    /// is its SMALL still, the simpler drawing WPF gives a list row, never the 133 px card drawing; any other frame is
    /// the very picture the profile card wears. WPF reads no frame picture from a mod (ShopCosmetics.GetImage opens
    /// Resources/cosmetics only), and neither does this head.
    /// </summary>
    [Fact]
    public Task Every_shop_frame_on_the_bubble_is_the_picture_wpf_draws_there() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var oldSettings = CoreSettings.ServiceProvider; var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        CoreSettings.Current.OfflineMode = true; CoreSettings.Current.OfflineUsername = "frame-test";
        var shell = new MainShellWindow { Width = 1100, Height = 800 };
        try
        {
            shell.Show(); Dispatcher.UIThread.RunJobs();
            var visual = shell.FindControl<Grid>("ProfileBubbleVisual")!;
            var size = 28 / ShopCosmeticsRegistry.FrameWindowRatio;
            Assert.True(size <= 48, "the chip's frame is a small canvas (ProfileFrames.DetailFor 0)");
            var frames = ShopCosmeticsRegistry.Frames;
            Assert.NotEmpty(frames);
            Assert.Contains(frames, f => global::ConditioningControlPanel.FrameCore.ProfileFrames.Knows(f.Id));   // today all six shop frames are drawn ones
            foreach (var item in frames)
            {
                shell.ApplyProfileBubbleFrame(item.Id);
                Dispatcher.UIThread.RunJobs();
                var frame = Assert.Single(visual.Children.OfType<Image>(), i => Equals(i.Tag, MainShellWindow.ProfileBubbleFrameTag));
                Assert.True(frame.IsVisible, item.Id);
                if (global::ConditioningControlPanel.FrameCore.ProfileFrames.Knows(item.Id))
                {
                    Assert.Same(global::ConditioningControlPanel.Avalonia.Helpers.ProfileFrameArt.Still(item.Id, size), frame.Source);
                    Assert.NotSame(global::ConditioningControlPanel.Avalonia.Helpers.ProfileFrameArt.Still(item.Id, 133), frame.Source);
                }
                else
                {
                    // The card's picture: AdornedAvatar wears ModArt.WearFrame, which shows ShopFrame's PNG.
                    var card = new Image();
                    Assert.True(global::ConditioningControlPanel.Avalonia.Helpers.ModArt.WearFrame(card, item.Id, 133), item.Id);
                    Assert.IsType<Bitmap>(frame.Source);
                    Assert.Same(card.Source, frame.Source);
                }
                Save(shell, shell.FindControl<Button>("BtnProfileBubble")!, $"bubble-{item.Id.Replace('.', '-')}.png", "C:/Projects/ccp-p9-proof/q3");
            }
            // An id that is not a frame (or unknown) shows the pink ring, as WPF's null art does.
            shell.ApplyProfileBubbleFrame("profile.frame.unknown");
            Assert.True(shell.FindControl<Ellipse>("ProfileBubbleRing")!.IsVisible);
        }
        finally { shell.Close(); Dispatcher.UIThread.RunJobs(); CoreSettings.ServiceProvider = oldSettings; }
        return Task.CompletedTask;
    });

    [Fact]
    public void The_bubble_refresh_wears_the_sanitized_own_frame_and_a_saved_look_repaints_the_chip()
    {
        var root = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var bubble = File.ReadAllText(System.IO.Path.Combine(root, "CCP.Avalonia", "Views", "Windows", "MainShellWindow.ProfileBubble.cs"));
        Assert.Contains("var own = loggedIn ? SanitizeOwnWardrobe(CoreSettings.Current.ProfileCosmetics) : null;", bubble);
        Assert.Contains("ApplyProfileBubbleFrame(own?.FrameId);", bubble);
        Assert.Contains("Helpers.ModArt.ShopFrame(frameId, size)", bubble);
        var wardrobe = File.ReadAllText(System.IO.Path.Combine(root, "CCP.Avalonia", "Views", "Windows", "MainShellWindow.ProfileWardrobe.cs"));
        var persist = wardrobe[wardrobe.IndexOf("internal void PersistOwnCosmetics", StringComparison.Ordinal)..];
        Assert.Contains("RefreshProfileBubble();", persist);
    }
}
