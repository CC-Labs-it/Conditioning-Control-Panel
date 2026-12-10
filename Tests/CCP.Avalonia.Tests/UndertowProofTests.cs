using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls.Super;
using ConditioningControlPanel.Avalonia.Views.Controls.Studio;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Super;
using ConditioningControlPanel.SuperCore;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Lane G7 stills (CCP_TEST_EVIDENCE_DIR only): the Brain Drain page with the lit Undertow box, and the
/// lens over a drawn backdrop at the smallest and largest Lens size. Asserts hold without the folder too.</summary>
public sealed class UndertowProofTests
{
    private static readonly string? Evidence = Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR");

    private static void Isolated(bool premium, Action<AppSettings> body) => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var language = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        var provider = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        var saved = (CoreEntitlement.HasPremiumProvider, SuperAccess.TryingProvider, SuperStageHost.CursorProvider,
            SuperStageHost.ClickProvider, UndertowOverlay.BlurShowing, UndertowOverlay.ClickProvider);
        var all = Environment.GetEnvironmentVariable("CCP_SUPER_ALL");
        try
        {
            Environment.SetEnvironmentVariable("CCP_SUPER_ALL", null);
            var s = service.Current;
            s.BrainDrainEnabled = true;
            s.SuperModes = SuperModeRule.With(s.SuperModes, SuperEffect.Undertow, SuperMode.Both);
            (s.MotionLevel, s.GentleVisuals) = (MotionLevel.Full, false);
            CoreSettings.ServiceProvider = () => service;
            CoreEntitlement.HasPremiumProvider = () => premium;
            SuperAccess.TryingProvider = () => null;
            SuperStageHost.CursorProvider = () => (400, 300);
            SuperStageHost.ClickProvider = () => (false, false);
            UndertowOverlay.ClickProvider = () => (false, false);
            UndertowOverlay.BlurShowing = () => true;
            UndertowOverlay.Stop();
            body(s);
        }
        finally
        {
            UndertowOverlay.Stop();
            (CoreEntitlement.HasPremiumProvider, SuperAccess.TryingProvider, SuperStageHost.CursorProvider,
                SuperStageHost.ClickProvider, UndertowOverlay.BlurShowing, UndertowOverlay.ClickProvider) = saved;
            Environment.SetEnvironmentVariable("CCP_SUPER_ALL", all);
            CoreSettings.ServiceProvider = provider;
            LocalizationManager.Instance.SetLanguage(language);
            service.SealForReset();
        }
    });

    [Fact]
    public void The_Brain_Drain_page_shows_a_lit_Undertow_box() => Isolated(premium: true, _ =>
    {
        if (!OperatingSystem.IsWindows()) return;   // Linux keeps "coming soon" (SuperPageRowsTests)
        var page = new BrainDrainFeatureControl();
        var window = new Window { Width = 1100, Height = 2400, Content = new ScrollViewer { Content = page } };
        if (Application.Current!.TryFindResource("BackgroundBrush", out var bg) && bg is IBrush b) window.Background = b;
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var box = Assert.Single(page.GetLogicalDescendants().OfType<SuperBox>());
            box.Refresh();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(SuperEffect.Undertow, box.Kind);
            Assert.True(box.IsLit);
            Assert.True(box.StarLit);
            Assert.True(box.Star.IsEnabled);
            Assert.True(Assert.IsType<SuperOptionRows>(box.Body).IsVisible);
            if (Evidence is not { Length: > 0 }) return;
            Directory.CreateDirectory(Evidence);
            using var frame = window.CaptureRenderedFrame();
            frame?.Save(Path.Combine(Evidence, "BrainDrain-UndertowLit.png"));
            // The box alone, scrolled into view, for a close look.
            var sv = (ScrollViewer)window.Content!;
            var at = box.TranslatePoint(new Point(0, 0), page) ?? default;
            sv.Offset = new Vector(0, Math.Max(0, at.Y - 40));
            Dispatcher.UIThread.RunJobs();
            using var close = window.CaptureRenderedFrame();
            close?.Save(Path.Combine(Evidence, "BrainDrain-UndertowBox.png"));
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(UndertowOptions.SizeMin)]
    [InlineData(UndertowOptions.SizeMax)]
    public void The_lens_over_a_backdrop(int size) => Isolated(premium: true, s =>
    {
        s.UndertowLensSize = size;
        for (int i = 0; i < 60; i++) UndertowOverlay.Step(1 / 30.0, 800);
        Assert.True(UndertowOverlay.On);

        // A sharp backdrop (the real desktop) and its quarter-size blurred copy (what the pump hands over).
        using var desk = SKSurface.Create(new SKImageInfo(800, 600, SKColorType.Bgra8888, SKAlphaType.Premul));
        Backdrop(desk.Canvas);
        using var sharp = desk.Snapshot();
        using var small = SKSurface.Create(new SKImageInfo(200, 150, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var blur = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(2.5f, 2.5f), FilterQuality = SKFilterQuality.Low })
            small.Canvas.DrawImage(sharp, new SKRect(0, 0, 200, 150), blur);
        var canvas = new UndertowCanvas(new PixelRect(0, 0, 800, 600), 1) { Alpha = 0xD9 };   // AlphaFor(100)
        canvas.SetFrame(small.Snapshot());

        using var outSurface = SKSurface.Create(new SKImageInfo(800, 600, SKColorType.Bgra8888, SKAlphaType.Premul));
        outSurface.Canvas.DrawImage(sharp, 0, 0);
        Assert.True(canvas.Draw(outSurface.Canvas));
        using var shot = outSurface.Snapshot();
        using var px = SKBitmap.FromImage(shot);
        using var bare = SKBitmap.FromImage(sharp);
        // Under the cursor the sharp desk shows through; far away the blur covers it.
        Assert.Equal(bare.GetPixel(400, 300), px.GetPixel(400, 300));
        canvas.SetFrame(null);
        if (Evidence is not { Length: > 0 }) return;
        Directory.CreateDirectory(Evidence);
        using var data = shot.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(Evidence, $"Undertow-lens-size{size}.png"), data.ToArray());
    });

    private static void Backdrop(SKCanvas c)
    {
        c.Clear(new SKColor(0x22, 0x1E, 0x33));
        using var p = new SKPaint { IsAntialias = true };
        for (int i = 0; i < 16; i++)
        {
            p.Color = i % 2 == 0 ? new SKColor(0xE8, 0x9C, 0xC8) : new SKColor(0x7F, 0xD8, 0xF0);
            c.DrawRect(i * 50, 0, 24, 600, p);
        }
        using var font = new SKFont(SKTypeface.Default, 22);
        p.Color = SKColors.White;
        for (int y = 40; y < 600; y += 44) c.DrawText("the quick brown fox reads sharp here", 30, y, font, p);
    }
}
