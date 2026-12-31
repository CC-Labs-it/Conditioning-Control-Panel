using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using SkiaSharp;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

public sealed class AvatarTubeLegacyGifTests
{
    // Two-frame 1x1 GIF89a: frame 0 red (100 ms), frame 1 blue (100 ms), loops forever.
    private static readonly byte[] TwoFrameGif = {
        0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0x01, 0x00, 0x01, 0x00, 0x80, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x00, 0x00, 0xFF,
        0x21, 0xFF, 0x0B, 0x4E, 0x45, 0x54, 0x53, 0x43, 0x41, 0x50, 0x45, 0x32, 0x2E, 0x30, 0x03, 0x01, 0x00, 0x00, 0x00,
        0x21, 0xF9, 0x04, 0x04, 0x0A, 0x00, 0x00, 0x00, 0x2C, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x02, 0x02, 0x44, 0x01, 0x00,
        0x21, 0xF9, 0x04, 0x04, 0x0A, 0x00, 0x00, 0x00, 0x2C, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x02, 0x02, 0x4C, 0x01, 0x00, 0x3B,
    };

    private static void WritePng(string path, SKColor color) { using var bmp = new SKBitmap(2, 2); bmp.Erase(color); using var png = bmp.Encode(SKEncodedImageFormat.Png, 100); File.WriteAllBytes(path, png.ToArray()); }
    private static (byte B, byte G, byte R) Pixel(Image image) { using var fb = Assert.IsType<WriteableBitmap>(image.Source).Lock(); return (Marshal.ReadByte(fb.Address, 0), Marshal.ReadByte(fb.Address, 1), Marshal.ReadByte(fb.Address, 2)); }

    private static Task WithMod(string id, Action<string> seed, Func<string, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current == null)
            AppBuilder.Configure<AvApp>().WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var dir = Directory.CreateTempSubdirectory("tube-legacy-gif-");
        var resDir = Path.Combine(dir.FullName, "resources"); Directory.CreateDirectory(resDir); seed(resDir);
        var mod = new ModPackage(new ModManifest { Id = id }, dir.FullName, isBuiltIn: false);
        var service = new SettingsService(Path.Combine(dir.FullName, "settings.json")); service.Current.SelectedAvatarSet = 1; service.Current.AvatarTubeDetached = false;
        var saved = (CoreSettings.ServiceProvider, CoreMods.ActiveModIdProvider, CoreMods.ActiveModPackageProvider, CoreModArt.OverridePathProvider);
        try {
            CoreSettings.ServiceProvider = () => service; CoreMods.ActiveModIdProvider = () => mod.Manifest.Id;
            CoreMods.ActiveModPackageProvider = () => mod; CoreModArt.OverridePathProvider = p => CoreModArt.ResolveOverride(p, null, mod.InstalledPath);
            await body(resDir);
        } finally { (CoreSettings.ServiceProvider, CoreMods.ActiveModIdProvider, CoreMods.ActiveModPackageProvider, CoreModArt.OverridePathProvider) = saved; dir.Delete(true); }
    });

    [Fact]
    public Task LegacyGifLoopsPausesWhenHiddenOrAttachedParentMinimizedAndResumesDetached() => WithMod("test-legacy-gif", res => {
        File.WriteAllBytes(Path.Combine(res, "animated1_1.gif"), TwoFrameGif);
        WritePng(Path.Combine(res, "avatar_pose1.png"), SKColors.Green); WritePng(Path.Combine(res, "avatar_pose2.png"), SKColors.Yellow);
    }, async _ => {
        var parent = new Window(); parent.Show();
        var tube = new AvatarTubeWindow(parent);
        try {
            tube.Show(); await tube.LegacyGifLoadTask;
            var animated = tube.FindControl<Image>("ImgAvatarAnimated")!;
            var player = Assert.IsType<RainClipPlayer>(tube.LegacyGifPlayer);
            Assert.True(tube.IsLegacyGifActive && animated.IsVisible && !tube.FindControl<Image>("ImgAvatar")!.IsVisible);
            Assert.True((tube.FindControl<AvatarGlowImage>("ImgAvatarAnimated")!.HasGlow || tube.FindControl<AvatarGlowImage>("ImgAvatarAnimatedB")!.HasGlow));
            Assert.False(tube.IsPoseRotating); tube.StartPoseAnimation(); Assert.False(tube.IsPoseRotating);
            Assert.Equal(2, player.FrameCount); Assert.Equal((0, 0, 255), Pixel(animated));

            long clock = player.FrameStarted; player.Now = () => clock; void Beat() { player.Ahead?.Wait(); player.Tick(clock); }
            clock += 40; Beat(); Assert.Equal(0, player.FrameIndex);
            tube.Hide(); Assert.False(player.TimerRunning);
            clock += 10_000; Beat(); Assert.Equal(0, player.FrameIndex);
            tube.Show(); Assert.True(player.TimerRunning);
            clock += 59; Beat(); Assert.Equal(0, player.FrameIndex);
            clock++; Beat(); Assert.Equal(1, player.FrameIndex); Assert.Equal((255, 0, 0), Pixel(animated));
            clock += 100; Beat();
            Assert.Equal(0, player.FrameIndex); Assert.False(player.IsComplete); Assert.True(player.TimerRunning); Assert.Equal((0, 0, 255), Pixel(animated));
            int decodes = player.Decodes; clock += 10_000_000 + 150; Beat(); // long sleep: no replay of missed frames
            Assert.Equal(1, player.FrameIndex); Assert.True(player.Decodes - decodes <= player.FrameCount); Assert.Equal((255, 0, 0), Pixel(animated));

            if (System.OperatingSystem.IsLinux())
            {
                try
                {
                    ConditioningControlPanel.Avalonia.Platform.SoftwareRender.Report(true);
                    ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.SetLinuxIdlePressure(true);
                    global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    Assert.False(player.TimerRunning);
                }
                finally
                {
                    ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.SetLinuxIdlePressure(false);
                    global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    ConditioningControlPanel.Avalonia.Platform.SoftwareRender.ResetForTests();
                }
                Assert.True(player.TimerRunning);
            }
            parent.WindowState = WindowState.Minimized; Assert.False(player.TimerRunning);
            tube.Detach(); Assert.True(player.TimerRunning); // WPF #744: detached stays animated
            tube.Close();
            Assert.False(player.IsReady); Assert.False(player.TimerRunning); Assert.Null(animated.Source);
            Assert.DoesNotContain(BeatLoop.Running, loop => ReferenceEquals(loop.Owner, animated));
        } finally { tube.Close(); parent.Close(); }
    });

    [Fact]
    public Task FourClicksRefreshGifAndStaticSwitchOrCorruptGifFallsBackCleanly() => WithMod("test-legacy-refresh", res => {
        File.WriteAllBytes(Path.Combine(res, "animated1_1.gif"), TwoFrameGif);
        WritePng(Path.Combine(res, "avatar_pose1.png"), SKColors.Green); WritePng(Path.Combine(res, "avatar_pose2.png"), SKColors.Yellow);
        WritePng(Path.Combine(res, "avatar2_pose1.png"), SKColors.Purple); WritePng(Path.Combine(res, "avatar2_pose2.png"), SKColors.Orange);
    }, async res => {
        var tube = new AvatarTubeWindow(null) { AvatarSwitchScheduler = (_, fire) => { fire(); return static () => { }; } };
        try {
            tube.Show(); await tube.LegacyGifLoadTask;
            var first = Assert.IsType<RainClipPlayer>(tube.LegacyGifPlayer);
            // A tick waits while the next frame is still being unpacked, so one tick may move nothing on a busy PC.
            Assert.True(System.Threading.SpinWait.SpinUntil(() => { if (first.FrameIndex != 1) first.Tick(first.FrameStarted + 100); return first.FrameIndex == 1; }, 5000));
            for (int i = 0; i < 3; i++) tube.HandleAvatarClick();
            Assert.Same(first, tube.LegacyGifPlayer); Assert.Equal(1, first.FrameIndex);

            tube.HandleAvatarClick(); await tube.LegacyGifLoadTask; // 4th click refreshes (WPF ChatInput.cs:51-57)
            var refreshed = Assert.IsType<RainClipPlayer>(tube.LegacyGifPlayer);
            Assert.NotSame(first, refreshed); Assert.False(first.IsReady); Assert.True(refreshed.IsReady && refreshed.TimerRunning); Assert.Equal(0, refreshed.FrameIndex);

            Assert.True(tube.SelectAvatarSet(2)); // set 2 has no animated2_1.gif -> static
            Assert.False(tube.IsLegacyGifActive); Assert.Null(tube.LegacyGifPlayer); Assert.False(refreshed.IsReady);
            Assert.False(tube.FindControl<Image>("ImgAvatarAnimated")!.IsVisible); Assert.True(tube.FindControl<Image>("ImgAvatar")!.IsVisible);
            Assert.False((tube.FindControl<AvatarGlowImage>("ImgAvatarAnimated")!.HasGlow || tube.FindControl<AvatarGlowImage>("ImgAvatarAnimatedB")!.HasGlow));
            for (int i = 0; i < 4; i++) tube.HandleAvatarClick();
            Assert.Null(tube.LegacyGifPlayer);

            File.WriteAllText(Path.Combine(res, "animated1_1.gif"), "not-a-gif");
            Assert.True(tube.SelectAvatarSet(1)); await tube.LegacyGifLoadTask;
            Assert.False(tube.IsLegacyGifActive); Assert.Null(tube.LegacyGifPlayer);
            Assert.True(tube.FindControl<Image>("ImgAvatar")!.IsVisible); Assert.False(tube.FindControl<Image>("ImgAvatarAnimated")!.IsVisible);
            Assert.False((tube.FindControl<AvatarGlowImage>("ImgAvatarAnimated")!.HasGlow || tube.FindControl<AvatarGlowImage>("ImgAvatarAnimatedB")!.HasGlow));
        } finally { tube.Close(); }
    });

    [Fact]
    public Task SingleFrameGifHoldsWithoutTimerAndRefreshFallsBackWhenGifIsGone() => WithMod("test-legacy-single", res => {
        var oneFrame = new byte[62]; Array.Copy(TwoFrameGif, oneFrame, 61); oneFrame[61] = 0x3B; // header, frame 0, trailer
        File.WriteAllBytes(Path.Combine(res, "animated1_1.gif"), oneFrame);
        WritePng(Path.Combine(res, "avatar_pose1.png"), SKColors.Green); WritePng(Path.Combine(res, "avatar_pose2.png"), SKColors.Yellow);
    }, async res => {
        var tube = new AvatarTubeWindow(null);
        try {
            tube.Show(); await tube.LegacyGifLoadTask;
            var player = Assert.IsType<RainClipPlayer>(tube.LegacyGifPlayer);
            Assert.Equal(1, player.FrameCount); Assert.True(player.IsReady); Assert.False(player.TimerRunning);
            player.Tick(player.FrameStarted + 10_000); Assert.Equal(0, player.FrameIndex); Assert.False(player.IsComplete);
            tube.Hide(); tube.Show(); Assert.False(player.TimerRunning);

            File.Delete(Path.Combine(res, "animated1_1.gif"));
            for (int i = 0; i < 4; i++) tube.HandleAvatarClick();
            Assert.False(tube.IsLegacyGifActive); Assert.Null(tube.LegacyGifPlayer); Assert.False(player.IsReady);
            Assert.True(tube.FindControl<Image>("ImgAvatar")!.IsVisible); Assert.True(tube.IsPoseRotating);
        } finally { tube.Close(); }
    });

    [Fact]
    public Task PortraitWinsOverLegacyGifAndCloseCancelsInFlightLoad() => WithMod("test-legacy-precedence", res => {
        File.WriteAllBytes(Path.Combine(res, "animated1_1.gif"), TwoFrameGif);
        var portraitDir = Path.Combine(res, "sounds", "companion_audio"); Directory.CreateDirectory(portraitDir);
        WritePng(Path.Combine(portraitDir, "idle.png"), SKColors.Pink);
        File.WriteAllText(Path.Combine(portraitDir, "avatar_manifest.json"),
            "{\"idleEmotion\":\"idle\",\"skins\":[{\"id\":\"default\",\"title\":\"Default\",\"dir\":\".\"}],\"emotions\":{\"idle\":{\"portraits\":[{\"file\":\"idle.png\"}]}}}");
    }, async res => {
        var portraitTube = new AvatarTubeWindow(null);
        try { portraitTube.Show(); await portraitTube.LegacyGifLoadTask; Assert.True(portraitTube.IsPortraitMode); Assert.False(portraitTube.IsLegacyGifActive); Assert.False(portraitTube.FindControl<Image>("ImgAvatarAnimated")!.IsVisible); Assert.False(portraitTube.FindControl<AvatarGlowImage>("ImgAvatarAnimated")!.HasGlow); }
        finally { portraitTube.Close(); }

        File.Delete(Path.Combine(res, "sounds", "companion_audio", "avatar_manifest.json"));
        var closingTube = new AvatarTubeWindow(null);
        var pending = closingTube.LegacyGifLoadTask;
        closingTube.Close(); await pending;
        var animated = closingTube.FindControl<Image>("ImgAvatarAnimated")!;
        Assert.False(closingTube.IsLegacyGifActive); Assert.Null(closingTube.LegacyGifPlayer); Assert.Null(animated.Source);
        Assert.DoesNotContain(BeatLoop.Running, loop => ReferenceEquals(loop.Owner, animated));
    });
}
