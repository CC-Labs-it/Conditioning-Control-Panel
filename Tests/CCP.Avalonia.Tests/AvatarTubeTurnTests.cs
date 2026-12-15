using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Services;
using SkiaSharp;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>Turning her in the tube (AvatarTubeWindow.Turn.cs, TurnTablePlayer): a press and release is today's click, a
/// sideways drag scrubs her turntable and never clicks, a clip asked for mid-turn waits for the release, a set without the
/// clip clicks at once, panic ends a turn at once.</summary>
public sealed class AvatarTubeTurnTests
{
    // A 4-frame animated WebP, 8x12, lossless: a 2 px wide bar a step further right in each frame (red, green, blue, yellow).
    private const string TinyTurn = "UklGRu4AAABXRUJQVlA4WAoAAAASAAAABwAACwAAQU5JTQYAAAAAAAAAAABBTk1GKgAAAAAAAAEAAAIAAAcAAEMAAANWUDhMEQAAAC8CwAEQDxDzH/MfjBpE9D8AAEFOTUYqAAAAAAAAAAAABwAACwAAQwAAAlZQOEwSAAAALwfAAhAPMP8R8x+MYYjof/APQU5NRioAAAAAAAAAAAAHAAALAABDAAACVlA4TBIAAAAvB8ACEA8QMf/zH4zBiOh/8A9BTk1GLAAAAAAAAAAAAAcAAAsAAEMAAAJWUDhMEwAAAC8HwAIQDzD/8x/zHzgGJqL/wT8A";

    internal static Task Run(Func<Task> action) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current == null) AppBuilder.Configure<AvApp>().WithInterFont()
            .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
            .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        return action();
    });

    [Fact]
    public void TheMathOfTheTurn()
    {
        Assert.Equal(0, AvatarTubeWindow.TurnFrameFor(0, 72));
        Assert.Equal(1, AvatarTubeWindow.TurnFrameFor(5, 72));
        Assert.Equal(71, AvatarTubeWindow.TurnFrameFor(-5, 72));
        Assert.Equal(0, AvatarTubeWindow.TurnFrameFor(720, 72));
        Assert.Equal(36, AvatarTubeWindow.TurnFrameFor(-180, 72));
        Assert.Equal(0, AvatarTubeWindow.TurnFrameFor(double.NaN, 72));
        // home is the nearest front: the short way round
        Assert.Equal(0, AvatarTubeWindow.TurnHome(170));
        Assert.Equal(360, AvatarTubeWindow.TurnHome(190));
        Assert.Equal(-360, AvatarTubeWindow.TurnHome(-200));
        Assert.Equal(200, AvatarTubeWindow.TurnReturnMs(0));
        Assert.Equal(600, AvatarTubeWindow.TurnReturnMs(180));
        Assert.Equal(0, AvatarTubeWindow.TurnEaseOut(0));
        Assert.Equal(1, AvatarTubeWindow.TurnEaseOut(1));
        Assert.True(AvatarTubeWindow.TurnEaseOut(0.5) > 0.5);   // eases out: fast first, soft landing
    }

    [Fact]
    public Task EveryFrameIsDecodedAheadAndCroppedToHerBox() => Run(() =>
    {
        var d = TurnTablePlayer.Decode(Convert.FromBase64String(TinyTurn), (w, h) => 1)!;
        Assert.NotNull(d);
        Assert.Equal(4, d.Frames.Length);
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(new PixelRect(1 + i, 2, 2, 8), d.Frames[i].Box);
            Assert.NotNull(d.Frames[i].Glow);
        }
        Assert.Equal(4 * 2 * 8 * 4, d.Bytes);
        Assert.Null(TurnTablePlayer.Decode(Convert.FromBase64String(TinyTurn)[..40], null));   // not a clip: nothing
        return Task.CompletedTask;
    });

    [Fact]
    public Task ShowPutsTheFrameUpAndClearsTheLastOne() => Run(async () =>
    {
        var file = Path.Combine(Path.GetTempPath(), "turn-" + Guid.NewGuid() + ".webp");
        File.WriteAllBytes(file, Convert.FromBase64String(TinyTurn));
        try
        {
            var image = new AvatarGlowImage { MaxWidth = 198, MaxHeight = 306 };
            using var player = (await TurnTablePlayer.LoadAsync(image, new Uri(file)))!;
            Assert.Equal(4, player.FrameCount);
            player.Show(0);
            var bmp = Assert.IsType<WriteableBitmap>(image.Source);
            Assert.Equal(255, Pixel(bmp, 1, 5)[2]);   // red at column 1 (BGRA)
            player.Show(5);   // taken round the circle: frame 1
            Assert.Equal(1, player.FrameIndex);
            Assert.Equal(0, Pixel(bmp, 1, 5)[3]);     // frame 0's column cleared
            Assert.Equal(255, Pixel(bmp, 2, 5)[1]);   // green at column 2
            int copies = player.Copies;
            player.Show(1); Assert.Equal(copies, player.Copies);   // the same frame is not copied again
            player.Hide(); Assert.Null(image.Source);
        }
        finally { File.Delete(file); }
    });

    private static byte[] Pixel(WriteableBitmap bmp, int x, int y)
    {
        using var fb = bmp.Lock();
        var px = new byte[4];
        Marshal.Copy(fb.Address + y * fb.RowBytes + x * 4, px, 0, 4);
        return px;
    }

    /// <summary>A tube on a small pack of strip clips (RainPlaybackTests' way) with the tiny turn clip.</summary>
    internal sealed class Rig : IDisposable
    {
        public readonly string Root, Folder, Turn;
        public readonly SettingsService Service = new();
        public readonly AvatarTubeWindow Tube;
        public readonly AchievementEngine Engine;
        public readonly List<(Action Work, TimeSpan Delay)> Scheduled = new();
        private readonly Func<SettingsService?>? _savedSettings;
        private readonly Func<string?>? _savedMod;
        private readonly PropertyInfo _achievements = typeof(AvApp).GetProperty("Achievements", BindingFlags.Static | BindingFlags.NonPublic)!;
        private readonly object? _savedEngine;

        public Rig(params string[] extraClips)
        {
            Root = Path.Combine(Path.GetTempPath(), "turn-tube-" + Guid.NewGuid());
            var hash = new string('c', 64);
            Folder = Path.Combine(Root, hash);
            Directory.CreateDirectory(Folder);
            var clips = new[] { "idle", "giggle" }.Concat(extraClips).ToArray();
            foreach (var clip in clips) Strip(Path.Combine(Folder, clip + ".strip.png"));
            File.WriteAllText(Path.Combine(Folder, "emotes.json"), "{idleRotation:[{clip:'idle',weight:1}],clickEmotes:['giggle'],fadeMs:0}");
            File.WriteAllText(Path.Combine(Folder, "clip_timing.json"), "{}");
            // the extra clips run 2 s, so a test sees them up before they end
            var entries = string.Join(",", clips.Select(c => $"{c}:{{file:'{c}.strip.png',frames:2,fps:{(extraClips.Contains(c) ? 1 : 10)},w:1,h:1}}"));
            File.WriteAllText(Path.Combine(Folder, "manifest.json"), $"{{rev:1,lookHash:'{hash}',clips:{{{entries}}}}}");
            Turn = Path.Combine(Root, "turn.webp");
            File.WriteAllBytes(Turn, Convert.FromBase64String(TinyTurn));
            Service.Current.AvatarGeneration = "v2"; Service.Current.RainPackHash = hash;
            Service.Current.AiChatEnabled = false; Service.Current.AvatarMuted = false;
            _savedSettings = CoreSettings.ServiceProvider; _savedMod = CoreMods.ActiveModIdProvider;
            CoreSettings.ServiceProvider = () => Service; CoreMods.ActiveModIdProvider = () => "builtin-bambisleep";
            _savedEngine = _achievements.GetValue(null);
            Engine = new AchievementEngine(new AchievementStore(Path.Combine(Root, "achievements.json")));
            _achievements.SetValue(null, Engine);
            Tube = new AvatarTubeWindow(null) { RainPackRoot = Root, RainGateOn = () => true, V2FolderFor = RainPlaybackTests.RainSlot };
            Tube.TurnClipSource = () => new Uri(Turn);
            Tube.TurnScheduler = (work, delay) => { Scheduled.Add((work, delay)); return new Off(); };
            Tube.RainHoldScheduler = (work, delay) => { work(); return new Off(); };   // a click's emote plays at once here
        }

        private sealed class Off : IDisposable { public void Dispose() { } }

        private static void Strip(string path)
        {
            using var bitmap = new SKBitmap(1, 2); bitmap.SetPixel(0, 0, SKColors.Red); bitmap.SetPixel(0, 1, SKColors.Blue);
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100); File.WriteAllBytes(path, png.ToArray());
        }

        public async Task Start()
        {
            Tube.Show();
            await Tube.RefreshRainPlayback();
            Assert.True(Tube.RainActivePlayer!.IsReady);
        }

        public Image TurnLayer => Tube.FindControl<Image>("ImgAvatarTurn")!;

        public void Dispose()
        {
            try { Tube.Close(); }
            finally
            {
                CoreSettings.ServiceProvider = _savedSettings; CoreMods.ActiveModIdProvider = _savedMod;
                _achievements.SetValue(null, _savedEngine);
                try { Directory.Delete(Root, true); } catch (IOException) { }
            }
        }
    }

    private static readonly Point At = new(100, 200);

    [Fact]
    public Task APressAndReleaseIsTodaysClickAndADragTurnsWithoutOne() => Run(async () =>
    {
        using var rig = new Rig();
        await rig.Start();
        var tube = rig.Tube;

        // a real press on her goes to the turn: nothing fires until the release
        var avatar = tube.FindControl<Border>("AvatarBorder")!;
        var pointer = new global::Avalonia.Input.Pointer(global::Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true);
        avatar.RaiseEvent(new PointerPressedEventArgs(avatar, pointer, tube, default, 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));
        Assert.Equal(AvatarTubeWindow.TurnPhase.Pressed, tube.TurnState);
        Assert.Equal(0, rig.Engine.Progress.AvatarClickCount);
        await tube.TurnLoaded;
        Assert.Equal(4, tube.TurnPlayer!.FrameCount);   // decoded ahead on the press, before any drag

        // a wobble under the threshold is still a click, on the release (that press landed at the window's origin)
        tube.TurnMove(new Point(3, 2));
        tube.TurnRelease();
        Assert.Equal(AvatarTubeWindow.TurnPhase.None, tube.TurnState);
        Assert.Equal(1, rig.Engine.Progress.AvatarClickCount);
        Assert.False(tube.TurnLayerShowing);

        // a sideways drag turns her and never clicks
        Assert.True(tube.TurnPress(At, null));
        tube.TurnMove(At + new Point(AvatarTubeWindow.TurnThresholdDip, 0));
        Assert.Equal(AvatarTubeWindow.TurnPhase.Turning, tube.TurnState);
        Assert.True(tube.TurnLayerShowing);
        Assert.True(rig.TurnLayer.IsVisible);
        Assert.Equal(0, tube.TurnPlayer!.FrameIndex);   // the grab point: still the rest frame, no jump
        double perDip = tube.TurnDegreesPerDip();
        Assert.True(perDip > 0.3 && perDip < 3, $"degrees per DIP {perDip}");
        tube.TurnMove(At + new Point(AvatarTubeWindow.TurnThresholdDip + 95 / perDip, 40));   // 95 degrees to the right
        Assert.Equal(1, tube.TurnPlayer.FrameIndex);   // 4 steps of 90 degrees
        Assert.Equal(1, rig.Engine.Progress.AvatarClickCount);

        // a clip asked for mid-turn waits for the release
        var clipBefore = tube.RainClip;
        await tube.PlayRainClip("giggle");
        Assert.Equal("giggle", tube.TurnDeferredClip);
        Assert.Equal(clipBefore, tube.RainClip);

        // the release eases her home the short way, then the clip that waited plays
        tube.TurnEaseAllowed = () => true;
        tube.TurnRelease();
        Assert.Equal(AvatarTubeWindow.TurnPhase.Returning, tube.TurnState);
        tube.StepTurnReturn(AvatarTubeWindow.TurnReturnMs(95) / 2);
        Assert.InRange(tube.TurnAngle, 1, 94);
        tube.StepTurnReturn(10_000);
        Assert.Equal(AvatarTubeWindow.TurnPhase.None, tube.TurnState);
        for (int i = 0; i < 40 && tube.RainClip != "giggle"; i++) await Task.Delay(25);
        Assert.Equal("giggle", tube.RainClip);
        Assert.Null(tube.TurnDeferredClip);
        Assert.Equal(1, rig.Engine.Progress.AvatarClickCount);   // no click and no reaction for the turn itself
        // the turn layer fades off the clip (a short fade, then it hides)
        for (int i = 0; i < 40 && !rig.Scheduled.Exists(s => s.Delay < TimeSpan.FromSeconds(1)); i++) await Task.Delay(25);
        var fadeOff = rig.Scheduled.Find(s => s.Delay < TimeSpan.FromSeconds(1));
        Assert.NotNull(fadeOff.Work);
        Assert.True(rig.TurnLayer.IsVisible);
        fadeOff.Work();
        Assert.False(rig.TurnLayer.IsVisible);
        Assert.False(tube.TurnLayerShowing);
    });

    [Fact]
    public Task WithoutTheEaseShePutsBackAtOnce() => Run(async () =>
    {
        using var rig = new Rig();
        await rig.Start();
        var tube = rig.Tube;
        tube.TurnEaseAllowed = () => false;   // Motion Reduced, Motion Off, Gentle Visuals
        Assert.True(tube.TurnPress(At, null));
        await tube.TurnLoaded;
        tube.TurnMove(At + new Point(40, 0));
        tube.TurnMove(At + new Point(40 + 100 / tube.TurnDegreesPerDip(), 0));
        Assert.NotEqual(0, tube.TurnPlayer!.FrameIndex);   // the drag stays
        tube.TurnRelease();
        Assert.Equal(AvatarTubeWindow.TurnPhase.None, tube.TurnState);   // no return animation
        Assert.Equal(0, tube.TurnAngle);
        for (int i = 0; i < 40 && tube.RainActivePlayer?.IsReady != true; i++) await Task.Delay(25);
        Assert.Equal("idle", tube.RainClip);
        Assert.Equal(0, rig.Engine.Progress.AvatarClickCount);
    });

    [Fact]
    public Task WithoutATurnClipThePressClicksAtOnce() => Run(async () =>
    {
        using var rig = new Rig();
        await rig.Start();
        var tube = rig.Tube;
        tube.TurnClipSource = () => null;   // Rain, the classic sets, an older baked look, a pack without the clip
        var avatar = tube.FindControl<Border>("AvatarBorder")!;
        var pointer = new global::Avalonia.Input.Pointer(global::Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true);
        avatar.RaiseEvent(new PointerPressedEventArgs(avatar, pointer, tube, default, 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));
        Assert.Equal(1, rig.Engine.Progress.AvatarClickCount);   // at the press, as before
        Assert.Equal(AvatarTubeWindow.TurnPhase.None, tube.TurnState);
        tube.TurnMove(At + new Point(80, 0));
        Assert.False(tube.TurnLayerShowing);
        Assert.Null(tube.TurnPlayer);

        // a broken clip is no clip: the press turns, the drag finds no frames, her clip plays on, no error
        File.WriteAllText(rig.Turn, "not a clip");
        tube.TurnClipSource = () => new Uri(rig.Turn);
        Assert.True(tube.TurnPress(At, null));
        await tube.TurnLoaded;
        Assert.Null(tube.TurnPlayer);
        tube.TurnMove(At + new Point(80, 0));
        Assert.False(tube.TurnLayerShowing);
        tube.TurnRelease();
        Assert.Equal(AvatarTubeWindow.TurnPhase.None, tube.TurnState);
        Assert.True(tube.RainActivePlayer!.IsReady);
    });

    [Fact]
    public Task PanicEndsATurnAtOnceAndNothingThatWaitedPlays() => Run(async () =>
    {
        using var rig = new Rig();
        await rig.Start();
        var tube = rig.Tube;
        Assert.True(tube.TurnPress(At, null));
        await tube.TurnLoaded;
        tube.TurnMove(At + new Point(60, 0));
        Assert.True(tube.TurnLayerShowing);
        await tube.PlayRainClip("giggle");
        Assert.Equal("giggle", tube.TurnDeferredClip);
        var held = tube.RainActivePlayer;
        tube.PanicSilence();
        Assert.Equal(AvatarTubeWindow.TurnPhase.None, tube.TurnState);
        Assert.False(tube.TurnLayerShowing);
        Assert.False(rig.TurnLayer.IsVisible);
        Assert.Null(tube.TurnDeferredClip);
        Assert.Equal("idle", tube.RainClip);
        Assert.Same(held, tube.RainActivePlayer);
        Assert.Equal(1, tube.FindControl<Image>(tube.RainActiveImageName)!.Opacity);   // her clip is back at once
        Assert.Equal(0, rig.Engine.Progress.AvatarClickCount);

        // a hide mid-turn ends it the same way
        Assert.True(tube.TurnPress(At, null));
        tube.TurnMove(At + new Point(60, 0));
        Assert.True(tube.TurnLayerShowing);
        tube.Hide();
        Assert.Equal(AvatarTubeWindow.TurnPhase.None, tube.TurnState);
        Assert.False(tube.TurnLayerShowing);
    });

    [Fact]
    public Task AFastDragOnlyCopiesFramesAlreadyDecoded() => Run(async () =>
    {
        using var rig = new Rig();
        await rig.Start();
        var tube = rig.Tube;
        Assert.True(tube.TurnPress(At, null));
        await tube.TurnLoaded;
        tube.TurnMove(At + new Point(10, 0));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 400; i++) tube.TurnMove(At + new Point(10 + i * 3, 0));
        watch.Stop();
        Assert.True(tube.TurnPlayer!.Copies > 10);
        Assert.True(watch.Elapsed.TotalMilliseconds < 2000, $"400 moves took {watch.Elapsed.TotalMilliseconds} ms");
        tube.TurnRelease();
    });

    /// <summary>Evidence only (CCP_TURN_PROOF_CLIP = a baked turn clip, CCP_TEST_EVIDENCE_DIR = where the frames go): a
    /// scripted drag on the real tube window, one frame captured per 1/30 s, plus the decode and copy times.</summary>
    [Fact]
    public Task TheTurnRecordsUnderAScriptedDrag() => Run(async () =>
    {
        if (Environment.GetEnvironmentVariable("CCP_TURN_PROOF_CLIP") is not { Length: > 0 } clip
            || Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        using var rig = new Rig();
        rig.Tube.TurnClipSource = () => new Uri(clip);
        await rig.Start();
        var tube = rig.Tube;
        var log = new List<string>();
        var bytes = File.ReadAllBytes(clip);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var decoded = TurnTablePlayer.Decode(bytes, (w, h) => 0.5)!;
        log.Add($"decode {decoded.Frames.Length} frames of {decoded.Width}x{decoded.Height}, glow baked: {watch.Elapsed.TotalMilliseconds:F0} ms, {decoded.Bytes / 1e6:F1} MB held, file {bytes.Length} bytes");

        Assert.True(tube.TurnPress(new Point(0, 0), null));
        await tube.TurnLoaded;
        log.Add($"window load {tube.TurnPlayer!.DecodeMs:F0} ms");
        double perDip = tube.TurnDegreesPerDip();
        log.Add($"degrees per DIP {perDip:F2} (a full turn over {360 / perDip:F0} DIP)");
        int n = 0;
        void Shot()
        {
            foreach (var layer in new[] { "ImgAvatarAnimated", "ImgAvatarAnimatedB", "ImgAvatarTurn" })
                if (tube.FindControl<Image>(layer) is { } img) img.Transitions = null;   // stills of the end state of each fade
            using var frame = tube.CaptureRenderedFrame();
            frame?.Save(Path.Combine(dir, $"drag-{n++:D3}.png"));
        }
        Shot();
        // 2 s of drag: right, slower past the back, a little way back left, at 30 moves a second
        double x = 0;
        tube.TurnMove(new Point(AvatarTubeWindow.TurnThresholdDip, 0)); x = AvatarTubeWindow.TurnThresholdDip;
        for (int i = 0; i < 60; i++)
        {
            double speed = i < 20 ? 6 : i < 45 ? 3 : -2;   // DIP per 1/30 s
            x += speed;
            tube.TurnMove(new Point(x, 0));
            Shot();
        }
        log.Add($"let go at {tube.TurnAngle:F0} degrees, frame {tube.TurnPlayer.FrameIndex}");
        tube.TurnEaseAllowed = () => true;
        tube.TurnRelease();
        double ms = AvatarTubeWindow.TurnReturnMs(AvatarTubeWindow.TurnHome(tube.TurnAngle) - tube.TurnAngle);
        for (double t = 1000 / 30.0; tube.TurnState == AvatarTubeWindow.TurnPhase.Returning; t += 1000 / 30.0)
        {
            tube.StepTurnReturn(Math.Min(t, ms));
            Shot();
        }
        log.Add($"return {ms:F0} ms");
        var copy = System.Diagnostics.Stopwatch.StartNew();
        using (var p = (await TurnTablePlayer.LoadAsync(new AvatarGlowImage { MaxWidth = 198, MaxHeight = 306 }, new Uri(clip)))!)
        {
            copy.Restart();
            for (int i = 0; i < 720; i++) p.Show(i * 7);
            log.Add($"720 frame changes copied in {copy.Elapsed.TotalMilliseconds:F0} ms ({copy.Elapsed.TotalMilliseconds / 720:F2} ms each)");
        }
        File.WriteAllLines(Path.Combine(dir, "timing.txt"), log);
    });
}
