using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// WPF Views/Tabs/DiscordTabView.xaml:123-142 + MainWindow.ProfileFx.cs:113-155: the OG card's gold / pink gradient
/// border turns once every 3 s on the shared beat while shown, and a stopped border rests at Angle 0 (Storyboard.Stop).
/// Stills of two moments of the turn go to C:/Projects/ccp-p9-proof/j8/.
/// </summary>
public sealed class ProfileOgBorderTests
{
    private const string ProofDir = "C:/Projects/ccp-p9-proof/j8";

    private static void Save(Window shell, Control target, string name)
    {
        if (!Directory.Exists("C:/Projects")) return;
        Directory.CreateDirectory(ProofDir);
        var size = new PixelSize((int)Math.Ceiling(shell.Bounds.Width), (int)Math.Ceiling(shell.Bounds.Height));
        using var rtb = new RenderTargetBitmap(size, new Vector(96, 96));
        rtb.Render(shell);
        using var ms = new MemoryStream();
        rtb.Save(ms);
        ms.Position = 0;
        using var full = SkiaSharp.SKBitmap.Decode(ms);
        var at = target.TranslatePoint(new Point(0, 0), shell)!.Value;
        var r = new SkiaSharp.SKRectI((int)Math.Max(0, at.X - 8), (int)Math.Max(0, at.Y - 8),
            (int)Math.Min(full.Width, at.X + target.Bounds.Width + 8), (int)Math.Min(full.Height, at.Y + target.Bounds.Height + 8));
        using var crop = new SkiaSharp.SKBitmap();
        full.ExtractSubset(crop, r);
        using var img = SkiaSharp.SKImage.FromBitmap(crop);
        using var png = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(ProofDir, name), png.ToArray());
    }

    [Fact]
    public Task The_og_border_turns_on_the_beat_and_rests_at_zero_when_stopped() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().With(AppFonts.Options(systemEmoji: false))
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var saved = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        service.Current.MotionLevel = MotionLevel.Full;
        service.Current.PerformanceMode = false;
        var time = new SteppedTime();
        global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.Time = time;
        var shell = new MainShellWindow { Width = 1100, Height = 900 };
        try
        {
            shell.Show();
            shell.Activate();
            shell.ShowTab("discord");
            Dispatcher.UIThread.RunJobs();
            var page = shell.ProfilePage!;
            var wrapper = page.FindControl<Grid>("ProfileCardWrapper")!;
            var og = page.FindControl<Border>("OgBorderContainer")!;
            wrapper.IsVisible = true;
            og.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(shell.OgBorderLoopRunning);

            // The WPF stops: gold, orange, the app pink, orange, gold.
            var grad = Assert.IsAssignableFrom<LinearGradientBrush>(og.Background);
            Assert.Equal(5, grad.GradientStops.Count);
            Assert.Equal(Color.Parse("#FFD700"), grad.GradientStops[0].Color);
            Assert.Equal(Color.Parse("#FFA500"), grad.GradientStops[1].Color);

            global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.StepAll();
            Dispatcher.UIThread.RunJobs();
            Save(shell, wrapper, "5-og-border-0deg.png");
            time.Advance(TimeSpan.FromSeconds(1.0));   // a third of the 3 s turn
            global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.StepAll();
            Dispatcher.UIThread.RunJobs();
            var rotation = Assert.IsType<RotateTransform>(og.Background!.Transform);
            Assert.Equal(120, rotation.Angle, 3);
            Save(shell, wrapper, "5-og-border-120deg.png");

            // Motion Reduced (no ambient loops): the loop stands down and the gradient rests at 0, as WPF Stop().
            service.Current.MotionLevel = MotionLevel.Reduced;
            global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.RaiseMotionGateChanged();
            Assert.False(shell.OgBorderLoopRunning);
            Assert.Equal(0, rotation.Angle, 3);
        }
        finally
        {
            shell.Close();
            Dispatcher.UIThread.RunJobs();
            CoreSettings.ServiceProvider = saved;
            global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop.Time = TimeProvider.System;
        }
        return Task.CompletedTask;
    });
}
