using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.Super;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class OverlayAllocTests(ITestOutputHelper output)
{
    private static void Run(Action body) => AvaloniaTestDispatcher.Run(() => {
        if (Application.Current is null) global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
            .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        body();
    });
    private static double BytesPerIter(int n, Action step) { var b = GC.GetAllocatedBytesForCurrentThread(); for (int i = 0; i < n; i++) step(); return (GC.GetAllocatedBytesForCurrentThread() - b) / (double)n; }
    private static Control Layout(Control c, int w, int h) { c.Measure(new Size(w, h)); c.Arrange(new Rect(0, 0, w, h)); return c; }
    private static (double Extra, int Lit, uint Alpha) MeasureRender(Control target, int w, int h, int n, int px = -1, int py = -1)
    {
        Layout(target, w, h); var empty = Layout(new Canvas { Width = w, Height = h }, w, h);
        using var bmp = new RenderTargetBitmap(new PixelSize(w, h));
        for (int i = 0; i < 3; i++) { bmp.Render(empty); bmp.Render(target); }
        int bytes = w * h * 4, lit = 0; uint alpha; var buf = Marshal.AllocHGlobal(bytes);
        try { bmp.CopyPixels(new PixelRect(0, 0, w, h), buf, bytes, w * 4); for (int i = 3; i < bytes; i += 4) if (Marshal.ReadByte(buf, i) > 10) lit++; alpha = px >= 0 ? Marshal.ReadByte(buf, (py * w + px) * 4 + 3) : 0u; }
        finally { Marshal.FreeHGlobal(buf); }
        return (BytesPerIter(n, () => bmp.Render(target)) - BytesPerIter(n, () => bmp.Render(empty)), lit, alpha);
    }

    [Fact] public void FloatingVideoFrame_tick_mutates_border_brush_without_allocating() => Run(() =>
    {
        double now = 0; var s = CoreSettings.Current; var saved = s.MotionLevel;
        var border = new Border(); var win = new Window { Width = 300, Height = 200, Content = border }; win.Show();
        var frame = new FloatingVideoFrame(win, () => now, border, () => true);
        try
        {
            s.MotionLevel = ConditioningControlPanel.Models.MotionLevel.Full; frame.Refresh();
            for (int i = 0; i < 6; i++) { now += 33; frame.Tick(); }
            var brush = Assert.IsType<SolidColorBrush>(border.BorderBrush); var start = brush.Color;
            var perTick = BytesPerIter(400, () => { now += 33; frame.Tick(); });
            output.WriteLine($"FloatingVideoFrame.Tick: {perTick:F1} B/tick");
            Assert.Same(brush, border.BorderBrush); Assert.NotEqual(start, brush.Color); Assert.True(perTick < 450, $"{perTick:F1}");
        }
        finally { win.Close(); s.MotionLevel = saved; }
    });

    [Fact] public void SteamCanvas_draw_caches_field_key_and_font_face() => Run(() =>
    {
        var saved = CoreSettings.ServiceProvider; var svc = new SettingsService(); CoreSettings.ServiceProvider = () => svc;
        try
        {
            SteamOverlay.Seed(); svc.Current.SubliminalFont = " Fredoka (bundled) "; SuperStageHost.Stage.SteamOn = true;
            var canvas = new SteamCanvas(new PixelRect(0, 0, 320, 240), 1);
            using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(320, 240));
            for (int i = 0; i < 3; i++) canvas.Draw(surface.Canvas);
            var perDraw = BytesPerIter(300, () => canvas.Draw(surface.Canvas));
            output.WriteLine($"SteamCanvas.Draw: {perDraw:F1} B/draw");
            var shared = ConditioningControlPanel.Services.Super.Draw.AfterglowLineDraw.FaceFor(" Fredoka (bundled) ");
            svc.Current.SubliminalFont = "Arial"; canvas.Draw(surface.Canvas);
            Assert.NotEqual(IntPtr.Zero, shared.Handle); Assert.True(perDraw < 160, $"{perDraw:F1}");
        }
        finally { SuperStageHost.Stop(); CoreSettings.ServiceProvider = saved; }
    });

    [Fact] public void ChaosFieldFx_field_canvas_render_caches_pens_and_dash_style() => Run(() =>
    {
        var canvas = new ChaosFieldFxOverlay.FieldCanvas();
        for (int i = 0; i < 10; i++)
        {
            canvas.Prims.Add(new(FieldFxKind.Ring, 100 + i * 10, 100, 0, 0, 30, 3.0, 0.8, ChaosFieldFxModel.RingColor));
            canvas.Prims.Add(new(FieldFxKind.Shard, 60 + i * 12, 160, 80 + i * 12, 180, 0, 3.0, 0.8, ChaosFieldFxModel.ShardColor));
            canvas.Prims.Add(new(FieldFxKind.Tether, 40, 200 + i * 5, 340, 200 + i * 5, 0, 2.5, 0.6, ChaosFieldFxModel.TetherColor));
        }
        var (extra, lit, _) = MeasureRender(canvas, 400, 300, 120);
        output.WriteLine($"FieldCanvas.Render extra: {extra:F1} B/frame");
        Assert.True(lit > 200 && extra < 2200, $"lit={lit}, extra={extra:F1}");
    });

    [Fact] public void BouncingText_next_frame_and_outlined_text_block_avoid_per_frame_allocs() => Run(() =>
    {
        var panel = new Canvas { Width = 400, Height = 300 };
        for (int i = 0; i < 8; i++)
        {
            var ot = new OutlinedTextBlock { Text = "OBEY", FontSize = 42, Fill = Brushes.HotPink, Stroke = Brushes.Black };
            ot.Build(); Canvas.SetLeft(ot, 10 + i * 12); Canvas.SetTop(ot, 20 + i * 24); panel.Children.Add(ot);
        }
        var (otExtra, lit, _) = MeasureRender(panel, 400, 300, 120);
        var saved = (BouncingTextOverlay.SkipPlatformChecksForTests, BouncingTextOverlay.ManualFramesForTests, CoreSettings.Current.BouncingTextAlwaysOnTop);
        var host = new Window();
        try
        {
            host.Show(); CoreSettings.Current.BouncingTextAlwaysOnTop = false;
            BouncingTextOverlay.SkipPlatformChecksForTests = true; BouncingTextOverlay.ManualFramesForTests = true; BouncingTextOverlay.Start(host);
            var nextFrame = typeof(BouncingTextOverlay).GetMethod("NextFrame", BindingFlags.NonPublic | BindingFlags.Static)!.CreateDelegate<Action>();
            for (int i = 0; i < 400; i++) nextFrame();
            BouncingTextOverlay.PauseForVideo(true); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); global::Avalonia.Threading.Dispatcher.UIThread.RunJobs(); BouncingTextOverlay.PauseForVideo(false);
            var nfBytes = BytesPerIter(300, nextFrame);
            output.WriteLine($"OutlinedTextBlock extra: {otExtra:F1} B/frame, NextFrame: {nfBytes:F1} B/call");
            Assert.True(lit > 500 && otExtra < 1024 && nfBytes < 90, $"lit={lit}, otExtra={otExtra:F1}, nf={nfBytes:F1}");
        }
        finally { BouncingTextOverlay.Stop(); host.Close(); (BouncingTextOverlay.SkipPlatformChecksForTests, BouncingTextOverlay.ManualFramesForTests, CoreSettings.Current.BouncingTextAlwaysOnTop) = saved; }
    });

    [Fact] public void BubbleOverlay_tick_loops_and_tease_render_avoid_per_frame_allocs() => Run(() =>
    {
        var stateField = typeof(ConditioningControlPanel.Avalonia.Views.Chaos.ChaosRunHost).GetField("_state", BindingFlags.NonPublic | BindingFlags.Static)!;
        var saved = (stateField.GetValue(null), BubbleOverlay.Field.Clock, ChaosFieldFxOverlay.PlatformReady, CoreSettings.Current.ChaosSkiaFxEnabled);
        var t0 = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        try
        {
            CoreSettings.Current.ChaosSkiaFxEnabled = false; ChaosFieldFxOverlay.PlatformReady = () => false;
            BubbleOverlay.Field.Clock = () => t0; BubbleOverlay.Field.Bubbles.Clear();
            stateField.SetValue(null, new ChaosRunState(new ChaosRunConfig()) { RabbitTrailSec = 2.0 });
            BubbleOverlay.BeginChaos(new Border(), _ => { });
            var r0 = BytesPerIter(200, BubbleOverlay.StepRabbitTrails); var b0 = BytesPerIter(200, BubbleOverlay.TickBoundPairs);
            var darter = new AmbientBubble { X = 100, Y = 100, Size = 20, Spec = ChaosBubbleVariants.BuildDarter(0.5) };
            BubbleOverlay.Field.Bubbles.Add(darter); BubbleOverlay.RabbitTrailSteps[darter] = 100;
            for (int i = 0; i < 8; i++) BubbleOverlay.Field.Bubbles.Add(new AmbientBubble { X = 900 + i * 20, Y = 900, Size = 20, Spec = new() { VariantId = "pink" } });
            BubbleOverlay.StepRabbitTrails(); darter.X = 150; BubbleOverlay.StepRabbitTrails(); BubbleOverlay.StepRabbitTrails();
            var r1 = BytesPerIter(200, BubbleOverlay.StepRabbitTrails);
            BubbleOverlay.AddChaosResidue(darter); BubbleOverlay.TickChaosResidues(); var res = BytesPerIter(200, BubbleOverlay.TickChaosResidues);
            BubbleOverlay.TriggerPlayerRipple(new Point(0, 0), 10, 100_000); BubbleOverlay.StepPlayerRipples(); var pl = BytesPerIter(200, BubbleOverlay.StepPlayerRipples);
            BubbleOverlay.TriggerChaosRipple(darter); var rip = BytesPerIter(14, BubbleOverlay.TickChaosRipples);
            for (int i = 0; i < 6; i++) BubbleOverlay.SpawnBoundPair(new() { VariantId = "bound", PairId = 100 + i, IsBoundHalf = true }, new() { VariantId = "bound", PairId = 100 + i, IsBoundHalf = true });
            BubbleOverlay.TickBoundPairs(); var b1 = BytesPerIter(200, BubbleOverlay.TickBoundPairs);
            output.WriteLine($"Bubble ticks: r0={r0:F1}, r1={r1:F1}, rip={rip:F1}, res={res:F1}, pl={pl:F1}, b0={b0:F1}, b1={b1:F1}");
            Assert.True(r0 < 16 && r1 < 16 && rip < 16 && res < 16 && pl < 16 && b0 < 16 && b1 < 1040);
        }
        finally { BubbleOverlay.EndChaos(); BubbleOverlay.Field.Bubbles.Clear(); (var st, BubbleOverlay.Field.Clock, ChaosFieldFxOverlay.PlatformReady, CoreSettings.Current.ChaosSkiaFxEnabled) = saved; stateField.SetValue(null, st); }
        var learned = ChaosMeta.State.BubbleHintsLearned.Remove("tease"); var w = new BubbleOverlayWindow(0, new PixelRect(0, 0, 400, 400), 1.0);
        var faceBmp = new RenderTargetBitmap(new PixelSize(32, 32)); faceBmp.Render(Layout(new Border { Width = 32, Height = 32, Background = Brushes.HotPink }, 32, 32));
        var added = new List<AmbientBubble>();
        try
        {
            for (int i = 0; i < 4; i++) { var b = new AmbientBubble { X = 40 + i * 80, Y = 120, Size = 70, Screen = 0, Spec = new() { VariantId = "tease", IsTease = true, Tint = 0xFFFF69B4 } }; BubbleOverlay.Field.Bubbles.Add(b); BubbleOverlay.TeaseFaces[b] = (new() { faceBmp }, 0, 0, false); added.Add(b); }
            var (extra, lit, alpha) = MeasureRender((Control)w.Content!, 400, 400, 80, 75, 155);
            output.WriteLine($"BubbleOverlay tease Render extra: {extra:F1} B/frame");
            Assert.True(lit > 500 && alpha > 100 && extra < 28000, $"lit={lit}, alpha={alpha}, extra={extra:F1}");
        }
        finally { foreach (var b in added) BubbleOverlay.TeaseFaces.Remove(b); BubbleOverlay.Field.Bubbles.Clear(); faceBmp.Dispose(); w.Close(); if (learned) ChaosMeta.State.BubbleHintsLearned.Add("tease"); }
    });
}
