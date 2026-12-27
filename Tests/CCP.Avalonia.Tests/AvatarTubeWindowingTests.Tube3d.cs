using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Her 3D tube (owner 2026-12-09, lane TUBE3D-APP): the layers in the drawing's place, the detach / attach
/// one-shot on the user's own toggle only, the motion gates, the drawn tube kept for mod art and Midnight Glass, and the
/// input shape following the 3D tube. Runs on tiny stand-in files, so it needs none of the bought art.</summary>
public sealed partial class AvatarTubeWindowingTests
{
    // 2x2 lossless animated WebP, 100 ms a frame. Loop: 4 frames, frame k = RGB(40, 50k, 200). Shot: 3 frames, RGB(80, 50k, 200).
    private const string Tube3dLoop = "UklGRuoAAABXRUJQVlA4WAoAAAACAAAAAQAAAQAAQU5JTQYAAAAAAAAAAABBTk1GKAAAAAAAAAAAAAEAAAEAAGQAAAJWUDhMEAAAAC8BQAAABxBFKXL/AxHR/wBBTk1GKgAAAAAAAAAAAAEAAAEAAGQAAABWUDhMEQAAAC8BQAAAB1CZohS5/4GI6H8AAEFOTUYqAAAAAAAAAAAAAQAAAQAAZAAAAFZQOEwRAAAALwFAAAAHULKiFLn/gYjofwAAQU5NRioAAAAAAAAAAAABAAABAABkAAAAVlA4TBEAAAAvAUAAAAdQy6IUuf+BiOh/AAA=";
    private const string Tube3dShot = "UklGRrgAAABXRUJQVlA4WAoAAAACAAAAAQAAAQAAQU5JTQYAAAAAAAAAAABBTk1GKAAAAAAAAAAAAAEAAAEAAGQAAAJWUDhMEAAAAC8BQAAABxCFKnL/AxHR/wBBTk1GKgAAAAAAAAAAAAEAAAEAAGQAAABWUDhMEQAAAC8BQAAAB1CZQhW5/4GI6H8AAEFOTUYqAAAAAAAAAAAAAQAAAQAAZAAAAFZQOEwRAAAALwFAAAAHULJCFbn/gYjofwAA";

    private sealed class Tube3dRig
    {
        public string Dir = "";
        public long Clock = 1_000;
        public bool ModTube, Midnight, FilesPresent = true;
        public AvatarTubeWindow.Tube3dMotionState Motion = new(true, 1, true);
        public void Step(AvatarTubeWindow tube, int ms)
        {
            // Frames are unpacked beside the window; a beat that comes before its frame is skipped, and a test steps faster.
            foreach (var p in new[] { tube.Tube3dBackPlayer, tube.Tube3dSteamPlayer, tube.Tube3dShotPlayer, tube.Tube3dPuffPlayer,
                         tube.LookPuffPlayer, tube.SmokeShotPlayer, tube.SmokeLoopPlayer })
                p?.Ahead?.Wait(5000);
            Clock += ms; BeatLoop.StepAll();
        }
    }

    /// <summary>The stand-in files. The stills are 4x4 with only the middle two columns painted, so the input shape
    /// has empty sides to pass through; the glass is fully clear.</summary>
    internal static void WriteTube3dFiles(string dir)
    {
        foreach (var n in new[] { "back_attached", "back_detached", "steam" }) File.WriteAllBytes(Path.Combine(dir, n + ".webp"), Convert.FromBase64String(Tube3dLoop));
        foreach (var n in new[] { "detach_back", "detach_puff", "attach_back", "attach_puff" }) File.WriteAllBytes(Path.Combine(dir, n + ".webp"), Convert.FromBase64String(Tube3dShot));
        void Png(string name, bool middle)
        {
            using var bitmap = new SKBitmap(new SKImageInfo(4, 4, SKColorType.Rgba8888, SKAlphaType.Unpremul));
            for (int y = 0; y < 4; y++) for (int x = 0; x < 4; x++)
                bitmap.SetPixel(x, y, middle && x is 1 or 2 ? new SKColor(90, 90, 90, 255) : SKColors.Transparent);
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(dir, name), png.ToArray());
        }
        Png("still_back_attached.png", true); Png("still_back_detached.png", true); Png("still_steam.png", false); Png("glass.png", false);
        File.WriteAllText(Path.Combine(dir, "tube3d.json"), "{\"version\":1}");
    }

    private static Task Run3d(bool detached, Func<Window, AvatarTubeWindow, Tube3dRig, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().WithInterFont()
                .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var rig = new Tube3dRig { Dir = Path.Combine(Path.GetTempPath(), "ccp-tube3d-" + Guid.NewGuid().ToString("N")) };
        Directory.CreateDirectory(rig.Dir);
        WriteTube3dFiles(rig.Dir);
        var service = new SettingsService(Path.Combine(rig.Dir, "settings.json"));
        var savedMod = CoreMods.ActiveModIdProvider;
        CoreSettings.ServiceProvider = () => service;
        CoreMods.ActiveModIdProvider = () => "builtin-bambisleep";
        CoreSettings.Current.AvatarTubeDetached = detached;
        CoreSettings.Current.AvatarGeneration = "v2";
        var main = new Window { Width = 1000, Height = 700, Position = new PixelPoint(2000, 200) };
        AvatarTubeWindow? tube = null;
        try
        {
            main.Show();
            tube = new AvatarTubeWindow(main)
            {
                RainPackRoot = rig.Dir, RainGateOn = () => true, V2FolderFor = _ => "avatar3d_emotes",
                Tube3dFile = name => rig.FilesPresent && File.Exists(Path.Combine(rig.Dir, name)) ? new Uri(Path.Combine(rig.Dir, name)) : null,
                Tube3dMotion = () => rig.Motion, Tube3dModTube = () => rig.ModTube, Tube3dMidnight = () => rig.Midnight,
                Tube3dClock = () => rig.Clock,
            };
            tube.Show();
            Dispatcher.UIThread.RunJobs();
            await tube.RefreshRainPlayback();
            await tube.Tube3dSettled;
            Dispatcher.UIThread.RunJobs();
            await body(main, tube, rig);
        }
        finally
        {
            tube?.Close();
            main.Close();
            Dispatcher.UIThread.RunJobs();
            CoreSettings.ServiceProvider = null;
            CoreMods.ActiveModIdProvider = savedMod;
            try { Directory.Delete(rig.Dir, recursive: true); } catch { }
        }
    });

    private static void ClickMenu(AvatarTubeWindow tube, string name) => tube.FindControl<MenuItem>(name)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static Image Layer(AvatarTubeWindow tube, string name) => tube.FindControl<Image>(name)!;

    /// <summary>BGRA of the back layer's top-left pixel (players write premultiplied BGRA; the stand-ins are opaque).</summary>
    private static (byte b, byte g, byte r) BackPixel(AvatarTubeWindow tube)
    {
        using var fb = Assert.IsType<WriteableBitmap>(Layer(tube, "ImgTube3dBack").Source).Lock();
        return (Marshal.ReadByte(fb.Address, 0), Marshal.ReadByte(fb.Address, 1), Marshal.ReadByte(fb.Address, 2));
    }

    [Fact]
    public Task Tube3d_TheUsersDetachPlaysTheOneShotAndLandsOnTheDetachedLoopAtFrameZero() => Run3d(detached: false, async (main, tube, rig) =>
    {
        Assert.True(tube.Tube3dShowing);
        Assert.False(tube.FindControl<Image>("ImgTubeFrame")!.IsVisible);   // the drawing steps aside
        Assert.False(tube.FindControl<AmbientFxCanvas>("TubeMotes")!.IsVisible);   // the steam takes the motes' place
        foreach (var n in new[] { "ImgTube3dBack", "ImgTube3dSteam", "ImgTube3dPuff", "ImgTube3dGlass" }) Assert.True(Layer(tube, n).IsVisible, n);
        Assert.Equal("back_attached.webp", tube.Tube3dBackName);
        Assert.True(tube.Tube3dBackPlayer!.IsReady);
        Assert.True(tube.Tube3dSteamPlayer!.IsReady);
        var attachedMargin = tube.FindControl<Border>("AvatarBorder")!.Margin;

        ClickMenu(tube, "MenuItemDetach");
        Assert.True(tube.IsDetached);
        Assert.Equal("detach", tube.Tube3dOneShot);
        await tube.Tube3dSettled;
        Assert.Equal("detach_back.webp", tube.Tube3dBackName);
        Assert.Null(tube.Tube3dBackPlayer);
        Assert.True(tube.Tube3dShotPlayer!.IsReady);
        Assert.True(tube.Tube3dPuffPlayer!.IsReady);
        Assert.NotNull(Layer(tube, "ImgTube3dPuff").Source);
        Assert.Equal(attachedMargin, tube.FindControl<Border>("AvatarBorder")!.Margin);   // the chamber never moves, nor does she
        Assert.Equal(80, BackPixel(tube).r);   // the one-shot is on the back layer

        rig.Step(tube, 100); rig.Step(tube, 100);
        Assert.Equal("detach", tube.Tube3dOneShot);
        Assert.Equal(2, tube.Tube3dShotPlayer!.FrameIndex);
        rig.Step(tube, 100);   // the last frame has had its time: the one-shot ends

        Assert.Null(tube.Tube3dOneShot);
        Assert.Null(tube.Tube3dShotPlayer);
        Assert.Equal("back_detached.webp", tube.Tube3dBackName);
        Assert.Equal(0, tube.Tube3dBackPlayer!.FrameIndex);
        Assert.Equal(((byte)200, (byte)0, (byte)40), BackPixel(tube));   // frame 0 of the loop is what shows
        Assert.Null(tube.Tube3dPuffPlayer);
        Assert.Null(Layer(tube, "ImgTube3dPuff").Source);
        rig.Step(tube, 100);
        Assert.Equal(1, tube.Tube3dBackPlayer!.FrameIndex);   // and the loop runs on from there
    });

    [Fact]
    public Task Tube3d_ASecondToggleWhileTheOneShotPlaysCutsAndNeverStacks() => Run3d(detached: false, async (main, tube, rig) =>
    {
        ClickMenu(tube, "MenuItemDetach");
        await tube.Tube3dSettled;
        rig.Step(tube, 100);
        Assert.Equal("detach", tube.Tube3dOneShot);

        ClickMenu(tube, "MenuItemAttach");
        Assert.False(tube.IsDetached);
        Assert.Null(tube.Tube3dOneShot);
        Assert.Null(tube.Tube3dShotPlayer);
        Assert.Null(tube.Tube3dPuffPlayer);
        Assert.Null(Layer(tube, "ImgTube3dPuff").Source);
        Assert.NotNull(Layer(tube, "ImgTube3dBack").Source);   // never an empty back layer
        await tube.Tube3dSettled;
        Assert.Equal("back_attached.webp", tube.Tube3dBackName);
        Assert.Equal(0, tube.Tube3dBackPlayer!.FrameIndex);
    });

    [Fact]
    public Task Tube3d_ACodeMoveCutsStraightToTheOtherLoop() => Run3d(detached: false, async (main, tube, rig) =>
    {
        tube.SetChaosRunActive(true);   // a chaos run frees her: a code move
        Assert.True(tube.IsDetached);
        Assert.Null(tube.Tube3dOneShot);
        Assert.Null(tube.Tube3dShotPlayer);
        await tube.Tube3dSettled;
        Assert.Equal("back_detached.webp", tube.Tube3dBackName);

        tube.SetChaosRunActive(false);
        Assert.False(tube.IsDetached);
        Assert.Null(tube.Tube3dOneShot);
        await tube.Tube3dSettled;
        Assert.Equal("back_attached.webp", tube.Tube3dBackName);
    });

    [Fact]
    public Task Tube3d_ARestoredDetachedTubeStartsOnTheDetachedLoopWithNoOneShot() => Run3d(detached: true, (main, tube, rig) =>
    {
        Assert.True(tube.IsDetached);
        Assert.True(tube.Tube3dDetached);
        Assert.Null(tube.Tube3dOneShot);
        Assert.Equal("back_detached.webp", tube.Tube3dBackName);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Tube3d_LoopsHoldOnTheirStillsWhileTheGateIsClosedAndComeBackOnTheEvent() => Run3d(detached: false, async (main, tube, rig) =>
    {
        rig.Motion = new(false, 1, true);   // the show runs (or the CPU path's lighter tier)
        AmbientFxCanvas.Env.RaiseMotionGateChanged();
        Assert.Equal("still_back_attached.png", tube.Tube3dBackName);
        Assert.Null(tube.Tube3dBackPlayer);
        Assert.Null(tube.Tube3dSteamPlayer);
        Assert.IsNotType<WriteableBitmap>(Layer(tube, "ImgTube3dBack").Source);
        Assert.IsNotType<WriteableBitmap>(Layer(tube, "ImgTube3dSteam").Source);
        Assert.NotNull(Layer(tube, "ImgTube3dSteam").Source);

        rig.Motion = new(true, 0.5, true);  // back, at Motion Reduced or Gentle Visuals
        AmbientFxCanvas.Env.RaiseMotionGateChanged();
        await tube.Tube3dSettled;
        Assert.Equal("back_attached.webp", tube.Tube3dBackName);
        Assert.Equal(0.5, tube.Tube3dBackPlayer!.Rate);
        Assert.Equal(0.5, tube.Tube3dSteamPlayer!.Rate);
        rig.Step(tube, 100);
        Assert.Equal(0, tube.Tube3dBackPlayer.FrameIndex);   // half speed: a 100 ms frame holds 200 ms
        rig.Step(tube, 100);
        Assert.Equal(1, tube.Tube3dBackPlayer.FrameIndex);

        var running = tube.Tube3dBackPlayer;
        rig.Motion = new(true, 1, true);    // Full again: the same loop, at full speed
        AmbientFxCanvas.Env.RaiseMotionGateChanged();
        Assert.Same(running, tube.Tube3dBackPlayer);
        Assert.Equal(1, tube.Tube3dBackPlayer!.Rate);

        rig.Motion = new(false, 1, false);  // Motion Off: no loops, and a toggle cuts
        AmbientFxCanvas.Env.RaiseMotionGateChanged();
        ClickMenu(tube, "MenuItemDetach");
        Assert.Null(tube.Tube3dOneShot);
        Assert.Equal("still_back_detached.png", tube.Tube3dBackName);
    });

    [Fact]
    public Task Tube3d_HidingStopsEveryPlayerAndShowingRestartsTheLoop() => Run3d(detached: false, async (main, tube, rig) =>
    {
        ClickMenu(tube, "MenuItemDetach");
        await tube.Tube3dSettled;
        tube.Hide();   // panic hides the tube
        Assert.Null(tube.Tube3dOneShot);
        Assert.Null(tube.Tube3dShotPlayer);
        Assert.Null(tube.Tube3dBackPlayer);
        Assert.Null(tube.Tube3dSteamPlayer);
        Assert.Equal("still_back_detached.png", tube.Tube3dBackName);
        tube.Show();
        await tube.Tube3dSettled;
        Assert.Equal("back_detached.webp", tube.Tube3dBackName);
        Assert.True(tube.Tube3dBackPlayer!.IsReady);
    });

    [Fact]
    public Task Tube3d_AModTubeOrMidnightGlassKeepsTheDrawnTube() => Run3d(detached: false, async (main, tube, rig) =>
    {
        Assert.True(tube.Tube3dShowing);
        foreach (var (mod, midnight) in new[] { (true, false), (false, true) })
        {
            rig.ModTube = mod; rig.Midnight = midnight;
            tube.RefreshTubeGlass();
            Assert.False(tube.Tube3dShowing);
            Assert.True(tube.FindControl<Image>("ImgTubeFrame")!.IsVisible);
            Assert.NotNull(tube.FindControl<Image>("ImgTubeFrame")!.Source);
            foreach (var n in new[] { "ImgTube3dBack", "ImgTube3dSteam", "ImgTube3dPuff", "ImgTube3dGlass" })
            {
                Assert.False(Layer(tube, n).IsVisible, n);
                Assert.Null(Layer(tube, n).Source);
            }
            Assert.Null(tube.Tube3dBackPlayer);
            Assert.Null(tube.Tube3dSteamPlayer);
            rig.ModTube = rig.Midnight = false;
            tube.RefreshTubeGlass();
            await tube.Tube3dSettled;
            Assert.True(tube.Tube3dShowing);
        }
    });

    [Fact]
    public Task Tube3d_OffLeavesTheDrawnLayoutAndInputShapeAsTheyWere() => Run3d(detached: true, async (main, tube, rig) =>
    {
        rig.FilesPresent = false;   // as on CI and in any build from git: her tube files are not there
        await tube.RefreshRainPlayback();
        Dispatcher.UIThread.RunJobs();
        Assert.False(tube.Tube3dShowing);
        var avatar = tube.FindControl<Border>("AvatarBorder")!.Margin;
        var title = tube.FindControl<Border>("TitleBox")!.Margin;
        // Her picture's share of the shape is the union of the clip frames played so far (AvatarGlowImage.UnionCells), which
        // only grows while the test runs; the layout under test is the drawn tube, the plate and the 3D layers.
        PixelRect[] ShapeWithoutHer()
        {
            var border = tube.FindControl<Border>("AvatarBorder")!;
            border.IsVisible = false;
            try { tube.ApplyInputShape(); return tube.InputRects!.ToArray(); }
            finally { border.IsVisible = true; }
        }
        var before = ShapeWithoutHer();

        rig.FilesPresent = true;
        await tube.RefreshRainPlayback();
        await tube.Tube3dSettled;
        Dispatcher.UIThread.RunJobs();
        Assert.True(tube.Tube3dShowing);
        Assert.NotEqual(avatar, tube.FindControl<Border>("AvatarBorder")!.Margin);   // detached, she stands in the attached chamber

        rig.FilesPresent = false;
        await tube.RefreshRainPlayback();
        Dispatcher.UIThread.RunJobs();
        Assert.False(tube.Tube3dShowing);
        Assert.Equal(avatar, tube.FindControl<Border>("AvatarBorder")!.Margin);
        Assert.Equal(title, tube.FindControl<Border>("TitleBox")!.Margin);
        Assert.True(tube.FindControl<AmbientFxCanvas>("TubeMotes")!.IsVisible);
        Assert.Equal(before, ShapeWithoutHer());
    });

    [Fact]
    public Task Tube3d_TheDetachedShapeFollowsTheTubesPixels() => Run3d(detached: true, (main, tube, rig) =>
    {
        Assert.True(tube.Tube3dShowing);
        Dispatcher.UIThread.RunJobs();
        tube.ApplyInputShape();
        var rects = tube.InputRects;
        Assert.NotNull(rects);
        PixelPoint At(double fx, double fy)
        {
            var img = Layer(tube, "ImgTube3dBack");
            var p = img.TranslatePoint(new Point(img.Bounds.Width * fx, img.Bounds.Height * fy), tube)!.Value;
            return new PixelPoint((int)p.X, (int)p.Y);
        }
        var side = At(0.1, 0.99);   // an empty side of the chamber's box, below her and her plate
        var body = At(0.5, 0.99);   // the painted middle
        Assert.True(Win32Overlay.PassesThrough(rects, side.X, side.Y), $"empty corner {side} kept by the tube");
        Assert.False(Win32Overlay.PassesThrough(rects, body.X, body.Y), $"tube body {body} passes through");
        // Her own clicks stay hers: whichever of her layers shows (the still pose, or her clip when the set is embedded).
        var layer = new[] { "ImgAvatarAnimated", "ImgAvatarAnimatedB", "ImgAvatar" }.FirstOrDefault(n => Layer(tube, n) is { IsVisible: true, Source: not null });
        Assert.NotNull(layer);
        var her = Center(tube, layer!);
        Assert.False(Win32Overlay.PassesThrough(rects, her.X, her.Y), $"her centre {her} ({layer}) passes through");
        return Task.CompletedTask;
    });

    /// <summary>Desk run 1210b (2026-12-10): the detached 3D tube's window region. Resting, it is her chamber's painted
    /// pixels (a little wider, for the loops), so the crop's empty sides leave the window; while the user's one-shot plays,
    /// pipes and the puff move over the whole crop, so the whole crop stays until it lands, then the cut comes back.</summary>
    [Fact]
    public Task Tube3d_TheDetachedWindowRegionKeepsTheWholeCropOnlyWhileTheOneShotPlays() => Run3d(detached: false, async (main, tube, rig) =>
    {
        var sent = new System.Collections.Generic.List<PixelRect[]?>();
        tube.DockRegionWriter = sent.Add;
        PixelPoint At(double fx, double fy)
        {
            var img = Layer(tube, "ImgTube3dBack");
            var p = img.TranslatePoint(new Point(img.Bounds.Width * fx, img.Bounds.Height * fy), tube)!.Value;
            return new PixelPoint((int)p.X, (int)p.Y);
        }
        ClickMenu(tube, "MenuItemDetach");
        await tube.Tube3dSettled;
        Dispatcher.UIThread.RunJobs();
        tube.ApplyInputShape();
        Assert.Equal("detach", tube.Tube3dOneShot);
        var during = Assert.IsType<PixelRect[]>(tube.DockRegion);
        foreach (var (fx, fy) in new[] { (0.01, 0.01), (0.99, 0.01), (0.01, 0.99), (0.99, 0.99) })
            Assert.True(TubeInputShape.Hits(during, At(fx, fy).X, At(fx, fy).Y), $"crop point ({fx}, {fy}) clipped while the one-shot plays");

        rig.Step(tube, 100); rig.Step(tube, 100); rig.Step(tube, 100);   // the one-shot lands
        Assert.Null(tube.Tube3dOneShot);
        Assert.Null(tube.Tube3dPuffPlayer);
        Dispatcher.UIThread.RunJobs();   // the landing asked for a new shape
        var resting = Assert.IsType<PixelRect[]>(tube.DockRegion);
        Assert.Same(resting, sent[^1]);
        var body = At(0.5, 0.5);
        Assert.True(TubeInputShape.Hits(resting, body.X, body.Y), "the chamber's painted middle left the window");
        double pad = AvatarTubeWindow.Tube3dPaintPad * (tube.RenderScaling > 0 ? tube.RenderScaling : 1);
        var side = At(0.01, 0.01);   // the stand-in stills paint only the middle half of the crop
        var herBox = AvatarBoxes(tube);
        Assert.DoesNotContain(herBox, r => r.Contains(side));   // her own frame (with its motion reach) stays clear of this corner
        Assert.False(TubeInputShape.Hits(resting, side.X, side.Y), $"the crop's empty corner {side} is still the window (pad {pad})");
        foreach (var r in tube.InputRects!)
            Assert.True(TubeInputShape.Hits(resting, r.X + r.Width / 2, r.Y + r.Height / 2), $"input rect {r} left the window");
    });

    /// <summary>Her visible picture layers' boxes in window px, widened by her motion reach and their glow.</summary>
    private static System.Collections.Generic.List<PixelRect> AvatarBoxes(AvatarTubeWindow tube)
    {
        var list = new System.Collections.Generic.List<PixelRect>();
        double s = tube.RenderScaling > 0 ? tube.RenderScaling : 1, reach = (AvatarTubeWindow.AvatarMotionReach + 60) * s;
        foreach (var n in new[] { "ImgAvatarAnimated", "ImgAvatarAnimatedB", "ImgAvatar" })
            if (tube.FindControl<Image>(n) is { IsVisible: true, Source: not null } img)
            {
                var a = img.TranslatePoint(new Point(0, 0), tube)!.Value;
                list.Add(new PixelRect((int)(a.X * s - reach), (int)(a.Y * s - reach), (int)(img.Bounds.Width * s + 2 * reach), (int)(img.Bounds.Height * s + 2 * reach)));
            }
        return list;
    }

    [Fact]
    public void Tube3d_TheRulesBehindIt()
    {
        Assert.True(AvatarTubeWindow.Tube3dWantedRule(true, "avatar3d_emotes", "v2", true, false, false));
        Assert.False(AvatarTubeWindow.Tube3dWantedRule(false, "avatar3d_emotes", "v2", true, false, false));   // the switch off
        Assert.False(AvatarTubeWindow.Tube3dWantedRule(true, "rain_emotes", "v2", true, false, false));       // Rain's slot
        Assert.False(AvatarTubeWindow.Tube3dWantedRule(true, "avatar3d_emotes", "v1", true, false, false));   // the pill on Classic
        Assert.False(AvatarTubeWindow.Tube3dWantedRule(true, "avatar3d_emotes", "v2", false, false, false));  // no files
        Assert.False(AvatarTubeWindow.Tube3dWantedRule(true, "avatar3d_emotes", "v2", true, true, false));    // a mod's tube
        Assert.False(AvatarTubeWindow.Tube3dWantedRule(true, "avatar3d_emotes", "v2", true, false, true));    // Midnight Glass

        Assert.Equal(new AvatarTubeWindow.Tube3dMotionState(true, 1, true), AvatarTubeWindow.Tube3dMotionRule(MotionLevel.Full, true));
        Assert.Equal(new AvatarTubeWindow.Tube3dMotionState(true, 0.5, true), AvatarTubeWindow.Tube3dMotionRule(MotionLevel.Reduced, true));
        Assert.Equal(new AvatarTubeWindow.Tube3dMotionState(false, 1, false), AvatarTubeWindow.Tube3dMotionRule(MotionLevel.Off, true));
        Assert.True(AvatarTubeWindow.Tube3dMotionRule(MotionLevel.Full, true).Loops);           // keeps moving while the show runs
        Assert.False(AvatarTubeWindow.Tube3dMotionRule(MotionLevel.Full, false).Loops);  // the lighter tier
        Assert.True(AvatarTubeWindow.Tube3dMotionRule(MotionLevel.Full, true).OneShots);  // a user's toggle still plays
    }
}
