using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Season;
using Xunit;
using AdornerLayer = Avalonia.Controls.Primitives.AdornerLayer;
using SparkleWallet = ConditioningControlPanel.Avalonia.Views.Controls.SparkleWallet;

namespace CCP.Avalonia.Tests;
public sealed class WinterHatsTests
{
    private sealed class Scope : IDisposable
    {
        private readonly Func<DateTime> _clock = WinterSeason.Clock;
        private readonly Func<ConditioningControlPanel.Services.SettingsService?>? _provider = CoreSettings.ServiceProvider;
        private readonly Func<bool>? _ambient = WinterSeason.AllowAmbientLoopsProvider;
        private readonly string _dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ccp-winter-hats-" + Guid.NewGuid().ToString("N"));
        public Window? Host;
        public Scope(bool look = true, MotionLevel motion = MotionLevel.Off)
        {
            if (Application.Current is null) Program.BuildAvaloniaApp().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            System.IO.Directory.CreateDirectory(_dir);
            var s = new ConditioningControlPanel.Services.SettingsService(System.IO.Path.Combine(_dir, "settings.json"));
            (s.Current.WinterLook, s.Current.MotionLevel, s.Current.GentleVisuals) = (look, motion, false);
            CoreSettings.ServiceProvider = () => s; WinterSeason.Clock = () => new DateTime(2026, 12, 20); WinterSeason.SetServer(true, null, null); App.SeedWinter();
        }
        public void Dispose()
        {
            try { Host?.Close(); Dispatcher.UIThread.RunJobs(); }
            finally
            {
                BeatLoop.Time = TimeProvider.System; AmbientFxCanvas.Env.MotionGateChanged -= WinterSeason.RaiseChanged; WinterSeason.AllowAmbientLoopsProvider = _ambient;
                WinterSeason.Clock = _clock; WinterSeason.SetServer(true, null, null); CoreSettings.ServiceProvider = _provider;
                try { System.IO.Directory.Delete(_dir, true); } catch { }
            }
        }
    }
    private static bool SeasonSubscribed(object target) =>
        (typeof(WinterSeason).GetField(nameof(WinterSeason.Changed), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null) as Delegate)?.GetInvocationList().Any(d => ReferenceEquals(d.Target, target)) == true;
    // Counts green over the left `cols` DIP of the render. The wallet's croupier sits in its first 31 DIP column
    // (WPF SparkleWallet.xaml:29); the label line beside it carries the gold SHOP tag (WPF SparkleWallet.xaml:52-59,
    // ported in 1d31515dc7), whose glyph edges read as green pixels and are not the visor.
    private static int CountGreen(Control root, int w, int h, int k = 4, int cols = int.MaxValue)
    {
        int pw = w * k, ph = h * k, green = 0, limit = Math.Min(pw, cols == int.MaxValue ? pw : cols * k); var px = new byte[pw * ph * 4];
        using var bmp = new global::Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(pw, ph), new Vector(96 * k, 96 * k)); bmp.Render(root);
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(px, System.Runtime.InteropServices.GCHandleType.Pinned);
        try { bmp.CopyPixels(new PixelRect(0, 0, pw, ph), handle.AddrOfPinnedObject(), px.Length, pw * 4); } finally { handle.Free(); }
        for (int i = 0; i < px.Length; i += 4) if (i / 4 % pw < limit && px[i + 3] > 200 && px[i + 1] > Math.Max(px[i], px[i + 2]) + 30) green++;
        return green;
    }

    [Fact]
    public void CroupierHatGeometry_SitsInsideCanvasAndOffMascotFace()
    {
        var canvas = new Rect(0, 0, WinterHats.CroupierCanvas.Width, WinterHats.CroupierCanvas.Height); var face = new Rect(320, 297, 389, 349);
        for (int y = 0; y < SantaHat.PixelMap.Length; y++)
            for (int x = 0; x < SantaHat.PixelMap[y].Length; x++)
                if (SantaHat.PixelMap[y][x] != '.')
                {
                    var cell = new Rect(WinterHats.CroupierHatOrigin.X + x * WinterHats.CroupierHatCell, WinterHats.CroupierHatOrigin.Y + y * WinterHats.CroupierHatCell, WinterHats.CroupierHatCell, WinterHats.CroupierHatCell);
                    Assert.True(canvas.Contains(cell)); Assert.False(cell.Intersects(face));
                }
    }

    [Fact]
    public void SparkleWallet_CroupierWearsSmoothedPixelHat_CoversVisorAndFollowsSeason() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new Scope();
        var wallet = new SparkleWallet(); var host = new Window { Width = 138, Height = 29, Content = wallet }; scope.Host = host; host.Show(); Dispatcher.UIThread.RunJobs();
        var croupier = Assert.IsType<Grid>(wallet.FindControl<Grid>("CroupierBody")); int visorBefore = CountGreen(wallet, 138, 29, cols: 31);
        var previewHat = WinterHats.DressCroupier(croupier, always: true); Dispatcher.UIThread.RunJobs();
        Assert.True(previewHat.Pixel && !previewHat.IsHitTestVisible && RenderOptions.GetEdgeMode(previewHat) == EdgeMode.Unspecified);
        Assert.Equal(croupier.Children.IndexOf(wallet.FindControl<Control>("MascotFace")!) - 1, croupier.Children.IndexOf(previewHat));
        Assert.True(croupier.Children.IndexOf(previewHat) > croupier.Children.IndexOf(wallet.FindControl<Control>("WaveArm")!));
        int visorAfter = CountGreen(wallet, 138, 29, cols: 31); Assert.True(visorBefore > 50 && visorAfter * 10 < visorBefore, $"visor green {visorAfter} of {visorBefore}");
        host.Close();
        var shell = new ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow { Width = 1400, Height = 900 }; scope.Host = shell; shell.Show(); Dispatcher.UIThread.RunJobs();
        var hat = Assert.Single(shell.FindControl<SparkleWallet>("HeaderSparkleWallet")!.FindControl<Grid>("CroupierBody")!.Children.OfType<SantaHat>());
        Assert.True(hat.IsVisible && hat.Opacity == 1 && SeasonSubscribed(hat));
        CoreSettings.Current.WinterLook = false; WinterSeason.RaiseChanged(); Dispatcher.UIThread.RunJobs(); Assert.False(hat.IsVisible); Assert.Equal(0, hat.Opacity);
        CoreSettings.Current.WinterLook = true; WinterSeason.RaiseChanged(); Dispatcher.UIThread.RunJobs(); Assert.True(hat.IsVisible && hat.Opacity == 1);
        shell.Close(); scope.Host = null; Dispatcher.UIThread.RunJobs(); Assert.False(SeasonSubscribed(hat));
    });

    [Fact]
    public void EmiDeskWindow_WearsAliasedPixelHat_YieldsToPrizeHat_AndCleansUp() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new Scope();
        var desk = new ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk.EmiDeskWindow(); scope.Host = desk; desk.Show(); Dispatcher.UIThread.RunJobs();
        var body = desk.FindControl<Grid>("BodyRoot")!; var deskHat = desk.FindControl<Control>("DeskHatOverImage")!; var deskToy = desk.FindControl<Control>("DeskToyOverImage")!;
        var hat = Assert.Single(body.Children.OfType<SantaHat>());
        Assert.True(hat.Pixel && !hat.IsHitTestVisible && hat.IsVisible && hat.Opacity == 1 && RenderOptions.GetEdgeMode(hat) == EdgeMode.Aliased);
        Assert.Equal(Math.Max(body.Children.IndexOf(deskHat), body.Children.IndexOf(deskToy)) + 1, body.Children.IndexOf(hat));
        Assert.True(body.Children.IndexOf(hat) < body.Children.IndexOf(desk.FindControl<Control>("BtnClose")!));
        deskHat.IsVisible = true; Dispatcher.UIThread.RunJobs(); Assert.False(hat.IsVisible);
        deskHat.IsVisible = false; Dispatcher.UIThread.RunJobs(); Assert.True(hat.IsVisible);
        CoreSettings.Current.WinterLook = false; WinterSeason.RaiseChanged(); Dispatcher.UIThread.RunJobs(); Assert.False(hat.IsVisible);
        desk.Close(); scope.Host = null; Dispatcher.UIThread.RunJobs(); Assert.False(SeasonSubscribed(hat));
    });

    [Fact]
    public void LauncherWindow_AdornsLogoUnclipped_FadesOnToggle_AndCleansUp() => AvaloniaTestDispatcher.Run(() =>
    {
        using var scope = new Scope(look: true, motion: MotionLevel.Full); var time = new SteppedTime(); BeatLoop.Time = time;
        var launcher = new ConditioningControlPanel.Avalonia.Views.Windows.LauncherWindow(); scope.Host = launcher; launcher.Show(); Dispatcher.UIThread.RunJobs();
        var mark = launcher.FindControl<Image>("WordmarkImage")!; var layer = Assert.IsType<AdornerLayer>(AdornerLayer.GetAdornerLayer(mark));
        var hat = Assert.Single(layer.Children.OfType<SantaHat>());
        Assert.True(!hat.Pixel && !hat.IsHitTestVisible && hat.IsVisible && hat.Opacity == 1 && ReferenceEquals(mark, AdornerLayer.GetAdornedElement(hat)) && !AdornerLayer.GetIsClipEnabled(hat));
        Assert.Equal((0.6, 0.16, 0.42 / 28, 0.12), (hat.AnchorX, hat.AnchorY, hat.UnitOfWidth, hat.Tilt));
        CoreSettings.Current.WinterLook = false; WinterSeason.RaiseChanged(); Dispatcher.UIThread.RunJobs();
        time.Advance(TimeSpan.FromSeconds(0.22)); BeatLoop.StepAll(); Assert.InRange(hat.Opacity, 0.1, 0.9);
        time.Advance(TimeSpan.FromSeconds(0.30)); BeatLoop.StepAll(); Assert.False(hat.IsVisible); Assert.Equal(0, hat.Opacity);
        CoreSettings.Current.WinterLook = true; WinterSeason.RaiseChanged(); Dispatcher.UIThread.RunJobs();
        Assert.True(hat.IsVisible); time.Advance(TimeSpan.FromSeconds(0.50)); BeatLoop.StepAll(); Assert.Equal(1, hat.Opacity);
        launcher.Close(); scope.Host = null; Dispatcher.UIThread.RunJobs(); Assert.DoesNotContain(hat, layer.Children); Assert.False(SeasonSubscribed(hat));
    });
}
