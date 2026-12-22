using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.FrameCore;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Lane j9 item 1: the drawn profile frames live as WPF 7.4.5's do (Services/Profile/ProfileFrameArt.cs): drawn from
/// Core ProfileFrames.Build, the still steps once and the moving steps every 33 ms on one shared time base, only while
/// showing, and at rest when Motion is Off. Set CCP_J9_PROOF_DIR to save the frames as PNGs.
/// </summary>
[Collection(RunsAloneCollection.Name)]
public sealed class ProfileFrameArtTests
{
    private static void Setup()
    {
        if (Application.Current is null)
            AppBuilder.Configure<ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private static Bitmap Frame(Window w, string name)
    {
        Dispatcher.UIThread.RunJobs();
        var frame = w.CaptureRenderedFrame()!;
        var dir = Environment.GetEnvironmentVariable("CCP_J9_PROOF_DIR");
        if (!string.IsNullOrEmpty(dir)) { System.IO.Directory.CreateDirectory(dir); frame.Save(System.IO.Path.Combine(dir, name + ".png")); }
        return frame;
    }

    private static byte[] Pixels(Bitmap frame)
    {
        var stride = frame.PixelSize.Width * 4;
        var bytes = new byte[stride * frame.PixelSize.Height];
        var buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(bytes.Length);
        try
        {
            frame.CopyPixels(new PixelRect(frame.PixelSize), buf, bytes.Length, stride);
            System.Runtime.InteropServices.Marshal.Copy(buf, bytes, 0, bytes.Length);
        }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
        return bytes;
    }

    private static int Changed(byte[] a, byte[] b) { var n = 0; for (var i = 0; i < a.Length; i += 4) if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]) > 30) n++; return n; }

    [Fact]
    public void TheNumbersAreWpfs()
    {
        var wpf = WpfMotionParityTests.Wpf("Services/Profile/ProfileFrameArt.cs").Replace("\r\n", "\n");
        Assert.Contains($"new FrameClock {{ Interval = TimeSpan.FromMilliseconds({ProfileFrameArt.Beat.TotalMilliseconds}) }}", wpf);
        Assert.Contains("if (!PerformanceProfile.AllowAmbientMotion(PerformanceProfile.CurrentTier)) return FrameMotion.Still;", wpf);
        Assert.Contains("return FrameMotion.Of(level == MotionLevel.Off ? 2 : level == MotionLevel.Reduced ? 1 : 0, GentleVisuals.On);", wpf);
        Assert.Contains("private static double MinStrokeFor(double canvasPx) => canvasPx > 0 ? 0.75 * Unit / canvasPx : 0;", wpf);
        Assert.Equal(100, ProfileFrameArt.Unit);
        // Every surface WPF draws a living frame on does here too: profile card, customize picker, Year One card.
        Assert.Contains("ProfileFrameArt.Attach(FrameLayer, FrameId", WpfMotionParityTests.Wpf("Views/Controls/AdornedAvatar.xaml.cs"));
        Assert.Contains("Helpers.ModArt.WearFrame(_frameLayer, FrameId", WpfMotionParityTests.Head("Views/Controls/AdornedAvatar.axaml.cs"));
        Assert.Contains("ProfileFrameArt.Attach(img, key, 56);", WpfMotionParityTests.Wpf("Dialogs/ProfileCustomizeDialog.xaml.cs"));
        Assert.Contains("ProfileFrameArt.Attach(image, key, 122);", WpfMotionParityTests.Head("Views/Dialogs/ProfileCustomizeDialog.axaml.cs"));
        Assert.Contains("new ProfileFrameArt.Live(frame, ProfileFrames.YearOne, FrameBox)", WpfMotionParityTests.Wpf("Windows/PromoCardWindow.YearOne.cs"));
        Assert.Contains("Helpers.ProfileFrameArt.Attach(frame, FrameCore.ProfileFrames.YearOne, FrameBox)", WpfMotionParityTests.Head("Views/Windows/PromoCardWindow.YearOne.cs"));
    }

    [Fact]
    public Task ListsGetTheDrawnStillAndOtherFramesTheirPng() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        foreach (var id in ProfileFrames.Ids)
        {
            var still = ProfileFrameArt.Still(id, 133);
            Assert.NotNull(still);
            Assert.Equal(new Size(100, 100), still!.Size);
            Assert.Same(still, ProfileFrameArt.Still(id, 140));                  // same detail, one picture
            Assert.NotSame(still, ProfileFrameArt.Still(id, 28));                // a list row gets the simpler drawing
            if (ShopCosmeticsRegistry.Find(id) is { IsFrame: true })
                Assert.Same(ProfileFrameArt.Still(id, 133), ModArt.ShopFrame(id)); // WPF CosmeticsCatalog.GetFrameImage
        }
        Assert.Null(ProfileFrameArt.Still("profile.frame.unknown"));
        foreach (var png in ShopCosmeticsRegistry.Frames.Where(f => !ProfileFrames.Knows(f.Id)))
            Assert.IsType<Bitmap>(ModArt.ShopFrame(png.Id));
        return Task.CompletedTask;
    });

    [Fact]
    public Task DrawnFramesLiveOnTheProfileCardAndRestWhenMotionIsOff() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var old = ProfileFrameArt.MotionOverride;
        var w = new Window { Width = 6 * 150, Height = 200, Background = new SolidColorBrush(Color.FromRgb(0x26, 0x27, 0x33)) };
        try
        {
            ProfileFrameArt.MotionOverride = () => FrameMotion.Full;
            var row = new StackPanel { Orientation = global::Avalonia.Layout.Orientation.Horizontal, Margin = new Thickness(20) };
            var cards = ProfileFrames.Ids.Select(id => new AdornedAvatar { AvatarSize = 104, FrameId = id, Margin = new Thickness(22) }).ToArray();
            foreach (var c in cards) row.Children.Add(c);
            w.Content = row;
            w.Show();
            Assert.All(cards, c => Assert.False(c.ClipToBounds));   // the frame overflows the avatar box, as WPF draws it
            var layers = cards.Select(c => c.FindControl<Image>("FrameLayer")!).ToArray();
            for (var i = 0; i < cards.Length; i++)
            {
                if (ShopCosmeticsRegistry.Find(ProfileFrames.Ids[i]) is not { IsFrame: true }) continue;
                var live = ProfileFrameArt.LiveOn(layers[i]);
                Assert.NotNull(live);                                   // drawn, not the shop PNG
                Assert.Same(live!.Source, layers[i].Source);
                Assert.True(layers[i].IsVisible);
                Assert.Equal(ProfileFrames.DetailFor(104 / ShopCosmeticsRegistry.FrameWindowRatio), live.Detail);
                Assert.True(live.Moving);                               // on the beat while showing
            }

            // Motion Off: one still pose, the beat stops (WPF Ticker.Kick).
            ProfileFrameArt.MotionOverride = () => FrameMotion.Still;
            foreach (var l in layers) ProfileFrameArt.LiveOn(l)?.Kick();
            foreach (var l in layers)
                if (ProfileFrameArt.LiveOn(l) is { } live) { Assert.False(live.Moving); Assert.Equal(0, live.DrawnAt); }
            var still = Pixels(Frame(w, "1-frames-motion-off"));

            // Two moments on the one time base (stepped by hand, the beat is off): the Image redraws itself when
            // the moving steps change, and the rest pose comes back exactly.
            foreach (var l in layers) ProfileFrameArt.LiveOn(l)?.Render(0.4, FrameMotion.Full);
            var a = Pixels(Frame(w, "1-frames-t0.4"));
            foreach (var l in layers) ProfileFrameArt.LiveOn(l)?.Render(1.3, FrameMotion.Full);
            var b = Pixels(Frame(w, "1-frames-t1.3"));
            Assert.True(Changed(a, b) > 50, $"only {Changed(a, b)} pixels moved");
            foreach (var l in layers) ProfileFrameArt.LiveOn(l)?.Render(0, FrameMotion.Still);
            Assert.Equal(0, Changed(still, Pixels(Frame(w, "1-frames-rest-again"))));

            // An unknown id clears the layer and drops its beat.
            cards[0].FrameId = "unknown";
            Assert.Null(ProfileFrameArt.LiveOn(layers[0]));
            Assert.Null(layers[0].Source);
            Assert.False(layers[0].IsVisible);
        }
        finally { ProfileFrameArt.MotionOverride = old; w.Close(); Dispatcher.UIThread.RunJobs(); }
        return Task.CompletedTask;
    });
}
