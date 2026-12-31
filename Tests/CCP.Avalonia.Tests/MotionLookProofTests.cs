using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Lane j9 items 5 and 6 drawn headless (Skia): the release marquee's baked glow and the Chaos hub menu art's pulsing
/// neon glow, each read just outside the glowing thing with the glow on and off. Set CCP_J9_PROOF_DIR to save the
/// frames as PNGs. The hub window itself is never built (it starts its menu music): its glow layer is a plain Border
/// drawn with the hub's own <see cref="ChaosHubWindow.MenuGlowShadow"/>.
/// </summary>
[Collection(RunsAloneCollection.Name)]
public sealed class MotionLookProofTests
{
    private static readonly Color Back = Color.FromRgb(0x1A, 0x1A, 0x2E);

    private static void Setup()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static Bitmap Frame(Window w, string name)
    {
        Dispatcher.UIThread.RunJobs();
        var frame = w.CaptureRenderedFrame()!;
        var dir = Environment.GetEnvironmentVariable("CCP_J9_PROOF_DIR");
        if (!string.IsNullOrEmpty(dir)) { System.IO.Directory.CreateDirectory(dir); frame.Save(System.IO.Path.Combine(dir, name + ".png")); }
        return frame;
    }

    private static Color Pixel(Bitmap frame, Point at)
    {
        var buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(4);
        try
        {
            double sx = frame.PixelSize.Width / frame.Size.Width;
            frame.CopyPixels(new PixelRect((int)(at.X * sx), (int)(at.Y * sx), 1, 1), buf, 4, 4);
            var v = (uint)System.Runtime.InteropServices.Marshal.ReadInt32(buf);
            return frame.Format == global::Avalonia.Platform.PixelFormat.Rgba8888
                ? Color.FromRgb((byte)v, (byte)(v >> 8), (byte)(v >> 16))
                : Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
    }

    /// <summary>The summed red channel over <paramref name="r"/> (window units).</summary>
    private static long Red(Bitmap frame, Rect r)
    {
        long sum = 0;
        for (var y = (int)r.Top; y < (int)r.Bottom; y++)
            for (var x = (int)r.Left; x < (int)r.Right; x++) sum += Pixel(frame, new Point(x, y)).R;
        return sum;
    }

    [Fact]
    public Task MarqueeTextCarriesWpfsBakedDarkPinkGlow() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var axaml = WpfMotionParityTests.Head("Views/Tabs/SettingsTabView.axaml");
        Assert.Contains("<fx:GlowTextBlock x:Name=\"MarqueeText\"", axaml);
        Assert.Contains("GlowColor=\"{DynamicResource DarkPink}\" GlowRadius=\"8\" GlowOpacity=\"0.8\"", axaml);
        Assert.Contains("<DropShadowEffect Color=\"{DynamicResource DarkPink}\" BlurRadius=\"8\" ShadowDepth=\"0\" Opacity=\"0.8\"/>",
            WpfMotionParityTests.Wpf("Views/Tabs/SettingsTabView.xaml"));

        Assert.True(Application.Current!.TryGetResource("DarkPink", null, out var res) && res is Color darkPink);
        Assert.True(Application.Current!.TryGetResource("PinkBrush", null, out var pinkRes) && pinkRes is IBrush pink);
        GlowTextBlock Text(double radius) => new()
        {
            Text = "THE NAUGHTY LIST IS OUT",
            FontFamily = new FontFamily("Impact, Arial Black, Segoe UI"), FontSize = 28, FontWeight = FontWeight.Bold,
            Foreground = (IBrush)pinkRes!, GlowColor = (Color)res!, GlowRadius = radius, GlowOpacity = 0.8,
            Margin = new Thickness(24, 16), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        };
        var glow = Text(8);
        var w = new Window { Width = 520, Height = 140, Background = new SolidColorBrush(Back), Content = new StackPanel { Children = { glow, Text(0) } } };
        try
        {
            w.Show();
            var frame = Frame(w, "5-marquee-glow");
            // The same words twice: round the glowing line the background is tinted pink, round the plain one it is not.
            var plain = (TextBlock)((StackPanel)w.Content!).Children[1];
            long lit = Red(frame, glow.Bounds.Inflate(6)), bare = Red(frame, plain.Bounds.Inflate(6));
            Assert.True(lit > bare * 1.05, $"no halo round the glowing line: {lit} against {bare}");
        }
        finally { w.Close(); Dispatcher.UIThread.RunJobs(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task HubMenuGlowDrawsAndPulses() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        long Halo(double seconds, string name)
        {
            var glow = new Border { CornerRadius = new CornerRadius(24), Margin = new Thickness(60), IsHitTestVisible = false,
                BoxShadow = ChaosHubWindow.MenuGlowShadow(ChaosHubWindow.MenuGlowAt(seconds, still: false)) };
            var panel = new Border { CornerRadius = new CornerRadius(24), Margin = new Thickness(60), BorderThickness = new Thickness(3),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x69, 0xB4)), Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x1B, 0x3D)) };
            var w = new Window { Width = 420, Height = 320, Background = new SolidColorBrush(Back), Content = new Grid { Children = { glow, panel } } };
            try { w.Show(); return Red(Frame(w, name), new Rect(100, 60 - 14, 220, 12)); }   // a band just above the panel's top edge
            finally { w.Close(); Dispatcher.UIThread.RunJobs(); }
        }
        var low = Halo(0, "6-hub-glow-low");          // BlurRadius 16, opacity 0.55
        var mid = Halo(1.2, "6-hub-glow-mid");
        var high = Halo(2.4, "6-hub-glow-high");      // BlurRadius 34, opacity 0.95
        Assert.True(low > Back.R * 220L * 12 * 11 / 10, $"no glow at the low end: {low}");
        Assert.True(high > mid && mid > low, $"the glow does not swell: {low} {mid} {high}");
        return Task.CompletedTask;
    });
}
