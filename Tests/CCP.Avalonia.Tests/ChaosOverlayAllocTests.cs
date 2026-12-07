using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Chaos;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class ChaosOverlayAllocTests
{
    private const BindingFlags NonPub = BindingFlags.Instance | BindingFlags.NonPublic;
    private sealed class FakeClip : IDisposable { public void Dispose() { } }
    private sealed class SteppedClock : TimeProvider { public long Now = 1_000_000; public override long GetTimestamp() => Now; public override long TimestampFrequency => TimeSpan.TicksPerSecond; }
    private static void EnsureApp() { if (Application.Current is null) global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting(); }
    private static long RgbSum(Bitmap frame)
    {
        var s = frame.PixelSize; var bytes = new byte[s.Width * s.Height * 4]; var mem = System.Runtime.InteropServices.Marshal.AllocHGlobal(bytes.Length);
        try { frame.CopyPixels(new PixelRect(0, 0, s.Width, s.Height), mem, bytes.Length, s.Width * 4); System.Runtime.InteropServices.Marshal.Copy(mem, bytes, 0, bytes.Length); long sum = 0; for (int i = 0; i < bytes.Length; i += 4) sum += bytes[i] + bytes[i + 1] + bytes[i + 2]; return sum; }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(mem); }
    }
    private static double Measure(int iters, Action body)
    {
        body(); body(); var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < iters; i++) body();
        return (GC.GetAllocatedBytesForCurrentThread() - before) / (double)iters;
    }
    private static void VerifySkiaFx<T>(T fx, int w, int h, string artRoot, string rngField, string sheenField, Func<int> twinkles, Action step, long minSum, long maxSum) where T : Control
    {
        EnsureApp();
        var enabled = CoreSettings.Current.ChaosSkiaFxEnabled; var oldTime = BeatLoop.Time; BeatLoop.Time = new SteppedTime();
        fx.Width = w; fx.Height = h; var parent = new Border { Child = fx };
        var host = new Window { Width = w, Height = h, Background = Brushes.Black, Content = parent };
        try
        {
            ChaosArt.RootsOverride = () => new[] { artRoot }; CoreSettings.Current.ChaosSkiaFxEnabled = true;
            typeof(T).GetField(rngField, NonPub)!.SetValue(fx, new Random(7));
            host.Show(); Dispatcher.UIThread.RunJobs();
            for (int i = 0; i < 40 && twinkles() == 0; i++) step();
            Assert.True(twinkles() > 0);
            typeof(T).GetField("_clock", NonPub)!.SetValue(fx, 1.0f); typeof(T).GetField(sheenField, NonPub)!.SetValue(fx, 0.7f);
            fx.InvalidateVisual(); Dispatcher.UIThread.RunJobs();
            long sum; using (var frame = host.CaptureRenderedFrame()!) sum = RgbSum(frame);
            Assert.InRange(sum, minSum, maxSum);
            double stepB = Measure(300, step);
            using var rtb = new RenderTargetBitmap(new PixelSize(w, h));
            typeof(T).GetField(sheenField, NonPub)!.SetValue(fx, 3.0f);
            double renderB = Measure(80, () => rtb.Render(fx));
            Assert.True(stepB == 0 && renderB < 2300, $"{typeof(T).Name} step={stepB:F1}, render={renderB:F1}, sum={sum}");
            parent.Child = null; Dispatcher.UIThread.RunJobs(); parent.Child = fx; Dispatcher.UIThread.RunJobs();
            step(); fx.InvalidateVisual(); Dispatcher.UIThread.RunJobs();
            using var reattached = host.CaptureRenderedFrame()!; Assert.True(RgbSum(reattached) > 0);
        }
        finally { host.Close(); CoreSettings.Current.ChaosSkiaFxEnabled = enabled; BeatLoop.Time = oldTime; ChaosArt.ResetForTest(); }
    }
    [Fact]
    public void ChaosHubLogoFx_alloc_parity_and_reattach() => AvaloniaTestDispatcher.Run(() =>
    { var fx = new ChaosHubLogoFx(); VerifySkiaFx(fx, 314, 224, Path.Combine(AppContext.BaseDirectory, "assets", "Chaos"), "_rng", "_sweep", () => fx.TwinkleCount, fx.Step, 8_540_000, 8_730_000); });
    [Fact]
    public void ChaosHubMenuFx_alloc_parity_and_reattach() => AvaloniaTestDispatcher.Run(() =>
    {
        var root = Path.Combine(Path.GetTempPath(), "ccp-menu-alloc-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            using (var bmp = new SKBitmap(32, 32)) { bmp.Erase(SKColors.White); using var img = SKImage.FromBitmap(bmp); using var data = img.Encode(SKEncodedImageFormat.Png, 100); var b = data.ToArray(); File.WriteAllBytes(Path.Combine(root, "menu_1.png"), b); File.WriteAllBytes(Path.Combine(root, "menu_1_fx.png"), b); }
            var fx = new ChaosHubMenuFx(); VerifySkiaFx(fx, 200, 200, root, "_random", "_clock", () => fx.TwinkleCount, fx.Step, 19_400_000, 19_800_000);
        }
        finally { Directory.Delete(root, true); }
    });
    // WPF reuses one paint per frame: a halo is scaled by the previous sparkle's core alpha, so a faint first sparkle dims the second halo.
    private static void VerifyTwoSparkles<T>(T fx, int w, int h, string artRoot, string sheenField) where T : Control
    {
        EnsureApp();
        var enabled = CoreSettings.Current.ChaosSkiaFxEnabled; var oldTime = BeatLoop.Time; BeatLoop.Time = new SteppedTime();
        fx.Width = w; fx.Height = h; var host = new Window { Width = w, Height = h, Background = Brushes.Black, Content = fx };
        try
        {
            ChaosArt.RootsOverride = () => new[] { artRoot }; CoreSettings.Current.ChaosSkiaFxEnabled = true;
            host.Show(); Dispatcher.UIThread.RunJobs(); typeof(T).GetField(sheenField, NonPub)!.SetValue(fx, 3.0f);
            var list = (System.Collections.IList)typeof(T).GetField("_twinkles", NonPub)!.GetValue(fx)!; var tt = typeof(T).GetNestedType("Twinkle", BindingFlags.NonPublic)!;
            object Tw(float x, float age)
            {
                var o = Activator.CreateInstance(tt)!;
                foreach (var (n, v) in new (string, object)[] { ("X", x), ("Y", .5f), ("Age", age), ("Life", 1f), ("Size", 10f), ("Color", SKColors.White) }) tt.GetField(n)!.SetValue(o, v);
                return o;
            }
            using var rtb = new RenderTargetBitmap(new PixelSize(w, h));
            long Sum(params object[] tws) { list.Clear(); foreach (var t in tws) list.Add(t); rtb.Render(fx); return RgbSum(rtb); }
            object faint = Tw(.25f, .016f), bright = Tw(.75f, .5f);
            long none = Sum(), alone = Sum(bright) - none, afterFaint = Sum(faint, bright) - Sum(faint);
            Assert.True(alone > 0 && afterFaint < alone / 2, $"{typeof(T).Name} alone={alone}, afterFaint={afterFaint}");
        }
        finally { host.Close(); CoreSettings.Current.ChaosSkiaFxEnabled = enabled; BeatLoop.Time = oldTime; ChaosArt.ResetForTest(); }
    }
    [Fact]
    public void Chaos_twinkle_halo_carries_previous_core_alpha_like_WPF() => AvaloniaTestDispatcher.Run(() =>
    {
        VerifyTwoSparkles(new ChaosHubLogoFx(), 314, 224, Path.Combine(AppContext.BaseDirectory, "assets", "Chaos"), "_sweep");
        var root = Path.Combine(Path.GetTempPath(), "ccp-menu-twinkle-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            using (var bmp = new SKBitmap(32, 32)) { bmp.Erase(SKColors.Black); using var img = SKImage.FromBitmap(bmp); using var data = img.Encode(SKEncodedImageFormat.Png, 100); var b = data.ToArray(); File.WriteAllBytes(Path.Combine(root, "menu_1.png"), b); File.WriteAllBytes(Path.Combine(root, "menu_1_fx.png"), b); }
            VerifyTwoSparkles(new ChaosHubMenuFx(), 200, 200, root, "_clock");
        }
        finally { Directory.Delete(root, true); }
    });
    [Fact]
    public void ChaosTweens_and_ShakeOffsetAt_zero_alloc() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        Assert.Equal((0.0, -9.0, 0.0), (ChaosHudWindow.ShakeOffsetAt(0), ChaosHudWindow.ShakeOffsetAt(1.0 / 7), ChaosHudWindow.ShakeOffsetAt(1)));
        double shakeB = Measure(500, () => _ = ChaosHudWindow.ShakeOffsetAt(0.35));
        var enabled = CoreSettings.Current.ChaosSkiaFxEnabled; CoreSettings.Current.ChaosSkiaFxEnabled = false;
        var hud = new ChaosHudWindow(new ChaosRunState(new ChaosRunConfig { DurationSec = 600 }) { Focus = 100 });
        var overlay = ChaosOverlayWindow.ForRun(Array.Empty<string>());
        try
        {
            Action<double> noop = _ => { };
            ((System.Collections.IDictionary)typeof(ChaosHudWindow).GetField("_tweens", NonPub)!.GetValue(hud)!).Clear();
            typeof(ChaosHudWindow).GetMethod("StartTween", NonPub)!.Invoke(hud, new object?[] { "bench", 1000.0, noop, null, -1, false, 0.0, null });
            var hudStep = (Action<double>)Delegate.CreateDelegate(typeof(Action<double>), hud, typeof(ChaosHudWindow).GetMethod("StepTweens", NonPub)!);
            typeof(ChaosOverlayWindow).GetMethod("StartTween", NonPub)!.Invoke(overlay, new object?[] { "bench", 1000.0, noop, null, -1, false, 0.0, null });
            var ovStep = (Action<double>)Delegate.CreateDelegate(typeof(Action<double>), overlay, typeof(ChaosOverlayWindow).GetMethod("StepTweens", NonPub)!);
            double hudB = Measure(500, () => hudStep(16.0)), ovB = Measure(500, () => ovStep(16.0));
            Assert.True(shakeB == 0 && hudB == 0 && ovB == 0, $"shake={shakeB:F1}, hudStep={hudB:F1}, overlayStep={ovB:F1} B/iter");
        }
        finally { hud.Close(); overlay.Close(); CoreSettings.Current.ChaosSkiaFxEnabled = enabled; }
    });
    [Fact]
    public void FlashOverlay_PoolTick_DeckHover_ClipTick_zero_alloc() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        var s = CoreSettings.Current; var saved = (s.FlashShatterEnabled, s.FlashDraggable, s.MotionLevel, s.GentleVisuals, s.CorruptionMode, s.FlashExitStyle);
        var old = (FlashOverlay.Clock, FlashOverlay.PoolOn, FlashOverlay.DeckOn, FlashOverlay.DeckPicture, FlashOverlay.DeckInput, FlashClipPlayer.Create);
        var lastPoolTick = typeof(FlashOverlay).GetField("_lastPoolTick", BindingFlags.Static | BindingFlags.NonPublic)!; var savedTick = lastPoolTick.GetValue(null);
        var stage = ConditioningControlPanel.Services.Super.SuperStageHost.Stage; var oldPoolOn = stage.PoolOn; var clock = new SteppedClock(); var tmp = Path.GetTempFileName();
        using var bmp = new WriteableBitmap(new PixelSize(64, 64), new Vector(96, 96), global::Avalonia.Platform.PixelFormat.Bgra8888, global::Avalonia.Platform.AlphaFormat.Premul);
        try
        {
            (s.FlashShatterEnabled, s.FlashDraggable, s.MotionLevel, s.GentleVisuals, s.CorruptionMode, s.FlashExitStyle) = (false, false, MotionLevel.Full, false, false, FlashExitStyle.None);
            FlashOverlay.Clock = clock; FlashOverlay.PoolOn = () => true; FlashOverlay.DeckOn = () => true; FlashOverlay.DeckPicture = (_, _) => Task.FromResult<(Bitmap, string)?>(null); FlashOverlay.DeckInput = (_, _) => false; FlashClipPlayer.Create = (_, _, _, _) => new FakeClip(); stage.PoolOn = false;
            var w1 = new FlashOverlayWindow(bmp, "a.png"); var w2 = new FlashOverlayWindow(bmp, "b.png"); var r1 = new PixelRect(100, 100, 120, 120); var r2 = new PixelRect(120, 120, 120, 120);
            FlashOverlay.AttachDeck(w1, r1, 1, clickable: true); FlashOverlay.AttachDeck(w2, r2, 1, clickable: true); FlashOverlay.Active.Add((w1, r1)); FlashOverlay.Active.Add((w2, r2)); w1.Show(); w2.Show(); FlashOverlay.StartClip(w1, bmp, tmp, 64, 1);
            var hover = (Action<FlashOverlayWindow, bool>)Delegate.CreateDelegate(typeof(Action<FlashOverlayWindow, bool>), typeof(FlashOverlay).GetMethod("DeckHover", BindingFlags.Static | BindingFlags.NonPublic)!);
            double poolB = Measure(500, () => { clock.Now += TimeSpan.TicksPerSecond / 30; FlashOverlay.PoolTick(); }), hoverB = Measure(500, () => hover(w1, true)), clipB = Measure(500, FlashOverlay.ClipTick);
            Assert.True(poolB == 0 && hoverB == 0 && clipB == 0, $"pool={poolB:F1}, deckHover={hoverB:F1}, clip={clipB:F1} B/iter");
        }
        finally { FlashOverlay.CloseAll(final: false); FlashOverlay.Active.Clear(); lastPoolTick.SetValue(null, savedTick); stage.Reset(); stage.PoolOn = oldPoolOn; (s.FlashShatterEnabled, s.FlashDraggable, s.MotionLevel, s.GentleVisuals, s.CorruptionMode, s.FlashExitStyle) = saved; (FlashOverlay.Clock, FlashOverlay.PoolOn, FlashOverlay.DeckOn, FlashOverlay.DeckPicture, FlashOverlay.DeckInput, FlashClipPlayer.Create) = old; if (File.Exists(tmp)) File.Delete(tmp); }
    });
}
