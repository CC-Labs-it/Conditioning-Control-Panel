using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Headless stills of Home for lane y12 (set <c>CCP_HOME_PROOF</c> to a folder, otherwise it returns at once): the real
/// shell at WPF's default size (1661 x 1002) and at its minimum (1131 x 620), the ? box gift still unopened, plus a
/// 3x crop of the badge and of the account strip's right end, and the marquee banner.
/// </summary>
public sealed class HomeProofStillTests
{
    [Fact]
    public void Home_default_and_narrow_stills_when_asked() => AvaloniaTestDispatcher.Run(() =>
    {
        var dir = Environment.GetEnvironmentVariable("CCP_HOME_PROOF");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        var old = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        CoreSettings.Current.DailyGiftLastRevealDate = "";
        try
        {
            foreach (var (w, h, name) in new[] { (1661, 1002, "default"), (1131, 620, "narrow") })
            {
                var shell = new MainShellWindow { Width = w, Height = h };
                try
                {
                    shell.Show(); Dispatcher.UIThread.RunJobs();
                    shell.ShowTab("settings"); Dispatcher.UIThread.RunJobs();
                    var tab = shell.FindControl<SettingsTabView>("SettingsTab")!;
                    tab.ApplyDashboardDecoration(false, false);
                    Dispatcher.UIThread.RunJobs(); Dispatcher.UIThread.RunJobs();
                    using var frame = shell.CaptureRenderedFrame()!;
                    frame.Save(Path.Combine(dir, $"home-{name}.png"));
                    Crop(shell, frame, tab.FindControl<global::Avalonia.Controls.Control>("MysteryBadge")!, 40, Path.Combine(dir, $"home-{name}-badge-3x.png"));
                    Crop(shell, frame, tab.FindControl<global::Avalonia.Controls.Control>("HelpBtnQuickLinks")!, 60, Path.Combine(dir, $"home-{name}-strip-end-3x.png"));
                    Crop(shell, frame, tab.FindControl<global::Avalonia.Controls.Control>("MarqueeBanner")!, 6, Path.Combine(dir, $"home-{name}-marquee.png"), 1);
                }
                finally { shell.Close(); Dispatcher.UIThread.RunJobs(); }
            }
        }
        finally { CoreSettings.ServiceProvider = old; }
    });

    /// <summary>
    /// Set <c>CCP_HOME_BENCH</c> to a file: times one composed CPU-Skia frame of a marquee step (the strip moved by
    /// 80/30 px) with WPF's alpha mask, with no mask, and with the two painted 40 px overlays this head used before,
    /// each at the default and the narrow size, median and p90 of 60 frames, in the same process so the numbers compare.
    /// </summary>
    [Fact]
    public void Quest_clipboard_stills_when_asked() => AvaloniaTestDispatcher.Run(() =>
    {
        var dir = Environment.GetEnvironmentVariable("CCP_HOME_PROOF");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        // Two of four done: t 3.07 = stamp on the slip (p 1.67), t 4.85 = the pointer's poke (p 3.45).
        foreach (double t in new[] { 3.07, 4.85 })
        {
            var art = new ConditioningControlPanel.Avalonia.Controls.Billboard.QuestsArtView(
                new System.Collections.Generic.Dictionary<string, int> { ["done"] = 2, ["total"] = 4 });
            var size = new Size(600, 340);
            art.Measure(size); art.Arrange(new Rect(size)); art.Frame(t);
            using var bmp = new global::Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(1200, 680), new Vector(192, 192));
            bmp.Render(art);
            bmp.Save(Path.Combine(dir, $"quests-t{t:0.00}.png"));
            art.Release();
        }
    });

    [Fact]
    public void Marquee_step_cost_with_and_without_the_mask_when_asked() => AvaloniaTestDispatcher.Run(() =>
    {
        var file = Environment.GetEnvironmentVariable("CCP_HOME_BENCH");
        if (string.IsNullOrEmpty(file)) return;
        var old = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var lines = new System.Collections.Generic.List<string>();
        try
        {
            foreach (var (w, h) in new[] { (1661, 1002), (1131, 620) })
            {
                var shell = new MainShellWindow { Width = w, Height = h };
                try
                {
                    shell.Show(); shell.ShowTab("settings");
                    for (int i = 0; i < 10; i++) Frame();
                    var tab = shell.FindControl<SettingsTabView>("SettingsTab")!;
                    var host = tab.FindControl<Grid>("MarqueeFadeHost")!;
                    var marquee = tab.Marquee;
                    marquee.Stop();   // the bench moves the strip itself
                    var mask = host.OpacityMask;
                    double Median(out double p90)
                    {
                        for (int i = 0; i < 5; i++) { marquee.Transform.X -= 80.0 / 30; Frame(); }
                        var ms = new System.Collections.Generic.List<double>();
                        var sw = new System.Diagnostics.Stopwatch();
                        for (int i = 0; i < 60; i++)
                        {
                            marquee.Transform.X -= 80.0 / 30;
                            sw.Restart(); Frame(); ms.Add(sw.Elapsed.TotalMilliseconds);
                        }
                        ms.Sort(); p90 = ms[54]; return ms[30];
                    }
                    double idleP90; double idle;
                    {
                        for (int i = 0; i < 5; i++) Frame();
                        var ms = new System.Collections.Generic.List<double>(); var sw = new System.Diagnostics.Stopwatch();
                        for (int i = 0; i < 60; i++) { sw.Restart(); Frame(); ms.Add(sw.Elapsed.TotalMilliseconds); }
                        ms.Sort(); idle = ms[30]; idleP90 = ms[54];
                    }
                    double withMask = Median(out var withMaskP90);
                    host.OpacityMask = null;
                    double none = Median(out var noneP90);
                    Border Overlay(bool left) => new()
                    {
                        Width = 40, HorizontalAlignment = left ? global::Avalonia.Layout.HorizontalAlignment.Left : global::Avalonia.Layout.HorizontalAlignment.Right,
                        IsHitTestVisible = false,
                        Background = new global::Avalonia.Media.LinearGradientBrush
                        {
                            StartPoint = new RelativePoint(left ? 0 : 1, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(left ? 1 : 0, 0, RelativeUnit.Relative),
                            GradientStops = { new global::Avalonia.Media.GradientStop(global::Avalonia.Media.Color.Parse("#FF1A0A1A"), 0), new global::Avalonia.Media.GradientStop(global::Avalonia.Media.Color.Parse("#001A0A1A"), 1) },
                        },
                    };
                    host.Children.Add(Overlay(true)); host.Children.Add(Overlay(false));
                    double overlays = Median(out var overlaysP90);
                    host.OpacityMask = mask;
                    lines.Add($"{w}x{h}: idle {idle:F2} ms (p90 {idleP90:F2}); marquee step with WPF mask {withMask:F2} ms (p90 {withMaskP90:F2}); no mask {none:F2} ms (p90 {noneP90:F2}); old painted overlays {overlays:F2} ms (p90 {overlaysP90:F2})");
                }
                finally { shell.Close(); Frame(); }
            }
        }
        finally { CoreSettings.ServiceProvider = old; }
        File.WriteAllLines(file, lines);
    });

    private static void Frame()
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Crop(MainShellWindow shell, global::Avalonia.Media.Imaging.Bitmap frame, global::Avalonia.Controls.Control c, double pad, string path, int zoom = 3)
    {
        var at = c.TranslatePoint(default, shell);
        if (at is null || !c.IsVisible) return;
        double sc = frame.PixelSize.Width / shell.Bounds.Width;
        var src = new PixelRect((int)Math.Max(0, (at.Value.X - pad) * sc), (int)Math.Max(0, (at.Value.Y - pad) * sc),
            (int)((c.Bounds.Width + pad * 2) * sc), (int)((c.Bounds.Height + pad * 2) * sc));
        src = src.Intersect(new PixelRect(frame.PixelSize));
        var target = new global::Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(src.Width * zoom, src.Height * zoom));
        using (var ctx = target.CreateDrawingContext())
            ctx.DrawImage(frame, new Rect(src.X, src.Y, src.Width, src.Height), new Rect(0, 0, src.Width * zoom, src.Height * zoom));
        target.Save(path);
    }
}
