using System;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Row r3-5469-banner-beat-glow: all four banner beat TextBlocks paint a PinkColor text glow
/// (BlurRadius 8, Offset 0,0, Opacity 0.6) without Visual.Effect / DropShadowEffect (P82), following
/// drum roll and pop transforms and updating with the dynamic PinkColor resource.</summary>
public sealed class BannerGlowTests
{
    private static readonly string[] BeatNames =
        { "TxtBannerPrimary", "TxtBannerSecondary", "TxtBannerWeb", "TxtBannerPool" };

    private static void InShell(Action<MainShellWindow> check) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();

        var oldSettings = CoreSettings.ServiceProvider;
        var oldClock = BeatLoop.Time;
        var oldProbe = UiMotionPreference.OsProbe;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var s = settings.Current;
        s.Welcomed = true;
        s.HasAcceptedAgeVerification = true;
        s.WhatMovedCardShown = 1;
        // WPF MainWindow.xaml.cs:620-621: an accepted profile with an empty library gets the launch assets nudge, which walks the panel off Home and parks the banner; the folder prompt (#4809) is a modal 500 ms after Show. Both spent.
        s.AssetsNudgeShown = s.FirstRunAssetsPromptShown = true;
        s.SeenFeatureIntros.AddRange(FeatureIntros.All.Keys);
        s.MotionLevel = MotionLevel.Full;
        s.GentleVisuals = false;
        s.PerformanceMode = false;
        s.AutoPerformanceMode = false;
        s.OfflineMode = true;
        UiMotionPreference.OsProbe = () => true;
        UiMotionPreference.CacheStamp = long.MinValue;
        BeatLoop.Time = new FrozenClock();

        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            shell.Activate();
            Dispatcher.UIThread.RunJobs();
            shell.UpdateLayout();
            check(shell);
        }
        finally
        {
            shell.Close();
            Dispatcher.UIThread.RunJobs();
            BeatLoop.Time = oldClock;
            UiMotionPreference.OsProbe = oldProbe;
            UiMotionPreference.CacheStamp = long.MinValue;
            CoreSettings.ServiceProvider = oldSettings;
        }
    });

    [Fact]
    public void EveryBeatHasPaintedGlowWithoutEffectAndFollowsDynamicThemeColor() => InShell(shell =>
    {
        var pink = Assert.IsType<Color>(shell.FindResource("PinkColor"));

        foreach (var name in BeatNames)
        {
            var beat = Assert.IsType<GlowTextBlock>(shell.FindControl<TextBlock>(name));
            Assert.Null(beat.Effect);
            Assert.Equal(pink, beat.GlowColor);
            Assert.Equal(8, beat.GlowRadius);
            Assert.Equal(0.6, beat.GlowOpacity);
        }

        // DynamicResource PinkColor updates propagate to all four beats without re-wiring.
        var custom = Color.FromRgb(0x33, 0xCC, 0xFF);
        shell.Resources["PinkColor"] = custom;
        Dispatcher.UIThread.RunJobs();
        foreach (var name in BeatNames)
        {
            var beat = Assert.IsType<GlowTextBlock>(shell.FindControl<TextBlock>(name));
            Assert.Equal(custom, beat.GlowColor);
            Assert.Null(beat.Effect);
        }
    });

    [Fact]
    public void IncomingBeatKeepsPaintedGlowAndNoEffectDuringDrumAndPop() => InShell(shell =>
    {
        var pink = Assert.IsType<Color>(shell.FindResource("PinkColor"));
        var beats = (TextBlock[])typeof(MainShellWindow)
            .GetField("_bannerBeats", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shell)!;
        var index = (int)typeof(MainShellWindow)
            .GetField("_bannerCurrentIndex", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shell)!;
        var incoming = Assert.IsType<GlowTextBlock>(beats[(index + 1) % beats.Length]);

        shell.BannerRotationTimer_Tick(null, EventArgs.Empty);

        var group = Assert.IsType<TransformGroup>(incoming.RenderTransform);
        Assert.IsType<ScaleTransform>(group.Children[0]);
        Assert.IsType<TranslateTransform>(group.Children[1]);
        Assert.Null(incoming.Effect);
        Assert.Equal(pink, incoming.GlowColor);
        Assert.Equal(8, incoming.GlowRadius);
        Assert.Equal(0.6, incoming.GlowOpacity);
    });

    [Theory]
    [InlineData("TxtBannerPrimary")]
    [InlineData("TxtBannerSecondary")]
    [InlineData("TxtBannerWeb")]
    [InlineData("TxtBannerPool")]
    public void PaintedGlowRendersPinkHaloPixelsForEveryBeatKind(string beatName) => InShell(shell =>
    {
        var drum = shell.Named<Grid>("BannerDrum")!;
        var target = Assert.IsType<GlowTextBlock>(shell.FindControl<TextBlock>(beatName));
        if (beatName == "TxtBannerPool") target.Text = "Sample authored pool line";

        foreach (var name in BeatNames)
        {
            var b = shell.FindControl<TextBlock>(name)!;
            b.Transitions = null;
            b.RenderTransform = null;
            b.Opacity = name == beatName ? 1 : 0;
        }
        shell.UpdateLayout();

        var size = new PixelSize(
            Math.Max(1, (int)Math.Ceiling(drum.Bounds.Width)),
            Math.Max(1, (int)Math.Ceiling(drum.Bounds.Height)));
        Assert.True(size.Width > 50 && size.Height > 10, $"unexpected BannerDrum size {size}");

        byte[] lit = RenderBytes(drum, size);
        target.GlowRadius = 0;
        byte[] dark = RenderBytes(drum, size);
        target.GlowRadius = 8;

        int pinkPixels = 0;
        for (int i = 0; i < lit.Length; i += 4)
        {
            // Bgra8888: B=0, G=1, R=2, A=3. PinkColor (#FF69B4) adds strong red + blue glow halo.
            int dB = lit[i] - dark[i];
            int dG = lit[i + 1] - dark[i + 1];
            int dR = lit[i + 2] - dark[i + 2];
            int dA = lit[i + 3] - dark[i + 3];
            if (dR >= 8 && dA >= 4 && dR + dB + dG >= 12) pinkPixels++;
        }

        Assert.True(pinkPixels >= 40,
            $"{beatName} painted only {pinkPixels} glow-tinted pixels on Skia (expected a visible halo)");
        Assert.Null(target.Effect);
    });

    private static byte[] RenderBytes(Visual visual, PixelSize size)
    {
        using var rtb = new RenderTargetBitmap(size, new Vector(96, 96));
        rtb.Render(visual);
        var bytes = new byte[size.Width * size.Height * 4];
        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            rtb.CopyPixels(new PixelRect(0, 0, size.Width, size.Height),
                handle.AddrOfPinnedObject(), bytes.Length, size.Width * 4);
        }
        finally { handle.Free(); }
        return bytes;
    }

    private sealed class FrozenClock : TimeProvider
    {
        public override long GetTimestamp() => 0;
    }
}
