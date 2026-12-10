using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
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

/// <summary>
/// Desk proof for audit c3 (lane y5): writes stills of the tube (attached and detached with her baked pink
/// glow, the click pulse at its peak, the CCP Default title, the muted indicator, the listening bubble) on a
/// dark ground, and measures the glow bake on a real clip. Opt-in: set CCP_TUBE_PROOF_DIR to a folder and
/// CCP_TUBE_PROOF_ART to a checkout's ConditioningControlPanel/Resources (LFS filled); skipped otherwise.
/// Async all the way: the clip load is awaited, never blocked on.
/// </summary>
public sealed class AvatarTubeProofStills
{
    private sealed class FixedClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public Task TubeProofStillsAndGlowBakeCost() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var outDir = Environment.GetEnvironmentVariable("CCP_TUBE_PROOF_DIR");
        var art = Environment.GetEnvironmentVariable("CCP_TUBE_PROOF_ART");
        if (string.IsNullOrWhiteSpace(outDir) || string.IsNullOrWhiteSpace(art) || !Directory.Exists(art))
            Assert.Skip("Desk proof only: set CCP_TUBE_PROOF_DIR and CCP_TUBE_PROOF_ART.");
        var clip = Path.Combine(art!, "avatar0_emotes", "adoring.gif");
        Assert.True(File.Exists(clip) && new FileInfo(clip).Length > 10_000, "the real clip (LFS) is needed: " + clip);
        Directory.CreateDirectory(outDir!);

        if (Application.Current == null)
            AppBuilder.Configure<AvApp>().WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var dir = Directory.CreateTempSubdirectory("tube-proof-");
        var res = Path.Combine(dir.FullName, "resources");
        Directory.CreateDirectory(res);
        File.Copy(clip, Path.Combine(res, "animated1_1.gif"));
        for (int i = 1; i <= 4; i++)
            if (File.Exists(Path.Combine(art!, $"avatar_pose{i}.png"))) File.Copy(Path.Combine(art!, $"avatar_pose{i}.png"), Path.Combine(res, $"avatar_pose{i}.png"));
        var mod = new ModPackage(new ModManifest { Id = "tube-proof" }, dir.FullName, isBuiltIn: false);
        var service = new SettingsService(Path.Combine(dir.FullName, "settings.json"));
        service.Current.SelectedAvatarSet = 1;
        service.Current.AvatarTubeDetached = false;
        service.Current.AvatarEnabled = true;
        var saved = (CoreSettings.ServiceProvider, CoreMods.ActiveModIdProvider, CoreMods.ActiveModPackageProvider, CoreModArt.OverridePathProvider);
        var report = new System.Text.StringBuilder();
        var main = new Window { Width = 1000, Height = 700, Position = new PixelPoint(2000, 200), Background = new global::Avalonia.Media.Immutable.ImmutableSolidColorBrush(global::Avalonia.Media.Color.FromRgb(20, 18, 28)) };
        AvatarTubeWindow? tube = null;
        try
        {
            CoreSettings.ServiceProvider = () => service;
            CoreMods.ActiveModIdProvider = () => mod.Manifest.Id;
            CoreMods.ActiveModPackageProvider = () => mod;
            CoreModArt.OverridePathProvider = p => CoreModArt.ResolveOverride(p, null, mod.InstalledPath);
            main.Show();
            tube = new AvatarTubeWindow(main);
            tube.Show();
            await tube.LegacyGifLoadTask;
            Dispatcher.UIThread.RunJobs();
            var layer = tube.FindControl<AvatarGlowImage>("ImgAvatarAnimated")!;
            Assert.True(tube.IsLegacyGifActive, "the clip did not load");
            Assert.True(layer.HasGlow, "no baked glow on the animated layer");
            tube.LegacyGifPlayer!.Pause();
            var bubble = tube.FindControl<Border>("SpeechBubble")!;

            bubble.IsVisible = false;
            Save(tube, Path.Combine(outDir!, "y5-attached-glow.png"));

            // The click pulse at its peak (blur 60, opacity 1), then the resting glow again.
            tube.HandleAvatarClick();
            bubble.IsVisible = false;
            tube.StepAvatarGlow(200);
            report.AppendLine($"pulse at 200 ms: GlowPulse={layer.GlowPulse:0.00} HasPulseGlow={layer.HasPulseGlow}");
            Save(tube, Path.Combine(outDir!, "y5-attached-click-pulse-peak.png"));
            tube.StepAvatarGlow(400);

            // The detach line, typed out at once (its lead-in fires now, the typewriter runs to the end).
            tube.SpeechDelayScheduler = (_, fire) => { fire(); return () => { }; };
            tube.Detach();
            Dispatcher.UIThread.RunJobs();
            while (tube.TypewriterFrame is { } typing) typing();
            Save(tube, Path.Combine(outDir!, "y5-detached-glow-with-detach-line.png"));
            bubble.IsVisible = false;
            Save(tube, Path.Combine(outDir!, "y5-detached-glow.png"));
            tube.Attach();
            Dispatcher.UIThread.RunJobs();
            bubble.IsVisible = false;

            // The muted indicator: a double click while muted (WPF Speech.cs:845-849).
            var clock = new FixedClock();
            tube.SpeechClock = clock;
            tube.SpeechDelayScheduler = (_, _) => () => { };
            service.Current.AvatarMuted = true;
            clock.Now += TimeSpan.FromSeconds(5);
            tube.HandleAvatarClick();
            clock.Now += TimeSpan.FromMilliseconds(200);
            tube.HandleAvatarClick();
            tube.FindControl<Border>("InputPanel")!.IsVisible = false;
            tube.StepAvatarGlow(400);
            Save(tube, Path.Combine(outDir!, "y5-muted-indicator.png"));
            bubble.IsVisible = false;
            service.Current.AvatarMuted = false;

            // The listening bubble (WPF Speech.cs:702-750).
            tube.StartThinkingAnimation();
            tube.ShowListeningBubble("Listening...");
            Dispatcher.UIThread.RunJobs();
            Save(tube, Path.Combine(outDir!, "y5-listening-bubble.png"));
            tube.HideListeningBubble();
            Dispatcher.UIThread.RunJobs();

            // The CCP Default title (audit item 10/11): the companion's name, upper case.
            var oldService = CoreMods.Service;
            var snapshot = new CoreModsSnapshot();
            try
            {
                var mods = new ModService();
                CoreMods.Attach(mods);
                mods.ActivateMod(BuiltInMods.CCPDefaultId);
                tube.RefreshTitleDisplay();
                Dispatcher.UIThread.RunJobs();
                report.AppendLine($"CCP Default title: {tube.FindControl<TextBlock>("TxtAvatarTitle")!.Text}");
                Save(tube, Path.Combine(outDir!, "y5-ccp-default-title.png"));
            }
            finally
            {
                snapshot.Dispose();
                typeof(CoreMods).GetProperty(nameof(CoreMods.Service))!.SetValue(null, oldService);
            }

            // The bake cost on the real clip, at the layer's real drawn scale.
            MeasureBake(clip, layer, report);
        }
        finally
        {
            tube?.Close();
            main.Close();
            Dispatcher.UIThread.RunJobs();
            (CoreSettings.ServiceProvider, CoreMods.ActiveModIdProvider, CoreMods.ActiveModPackageProvider, CoreModArt.OverridePathProvider) = saved;
            try { dir.Delete(true); } catch { }
            File.WriteAllText(Path.Combine(outDir!, "y5-glow-bake.txt"), report.ToString());
        }
    });

    private static void MeasureBake(string clip, AvatarGlowImage layer, System.Text.StringBuilder report)
    {
        using var data = SKData.Create(clip);
        using var codec = SKCodec.Create(data);
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        int frames = Math.Max(1, codec.FrameCount);
        var px = new byte[info.RowBytes * info.Height];
        double scale = AvatarGlow.LayoutScale(layer, info.Width, info.Height);
        var handle = GCHandle.Alloc(px, GCHandleType.Pinned);
        double bakeTotal = 0, bakeMax = 0, wideTotal = 0;
        long bytes = 0, wideBytes = 0, runs = 0;
        AvatarGlowCells? first = null;
        try
        {
            // One warm-up bake so the JIT is not counted.
            codec.GetPixels(info, handle.AddrOfPinnedObject(), new SKCodecOptions(0));
            AvatarGlow.Bake(px, info.Width, info.Height, info.RowBytes, scale, AvatarGlow.AnimatedBlurRadius, AvatarGlow.AnimatedOpacity);
            for (int i = 0; i < frames; i++)
            {
                int req = codec.FrameInfo.Length > i ? codec.FrameInfo[i].RequiredFrame : -1;
                if (req < 0) Array.Clear(px);
                codec.GetPixels(info, handle.AddrOfPinnedObject(), new SKCodecOptions(i, req == i - 1 ? req : -1));
                var sw = Stopwatch.StartNew();
                var cells = AvatarGlow.Bake(px, info.Width, info.Height, info.RowBytes, scale, AvatarGlow.AnimatedBlurRadius, AvatarGlow.AnimatedOpacity);
                sw.Stop();
                double ms = sw.Elapsed.TotalMilliseconds;
                bakeTotal += ms; bakeMax = Math.Max(bakeMax, ms);
                bytes += (cells.Glow?.Length ?? 0) + cells.Hit.Length + cells.Mask.Runs.Count * 16;
                runs += cells.Mask.Runs.Count;
                sw.Restart();
                var wide = AvatarGlow.Widen(cells);
                sw.Stop();
                wideTotal += sw.Elapsed.TotalMilliseconds;
                wideBytes += wide?.Glow.Length ?? 0;
                first ??= cells;
            }
        }
        finally { handle.Free(); }
        report.AppendLine($"clip {Path.GetFileName(clip)}: {info.Width}x{info.Height}, {frames} frames, drawn at {scale:0.000} DIP per pixel");
        report.AppendLine($"cells per frame: {first!.Cols}x{first.Rows} (cell {first.Cell} px, pad {first.Pad})");
        report.AppendLine($"resting glow bake: {bakeTotal / frames:0.000} ms a frame on average, {bakeMax:0.000} ms at most, {bakeTotal:0.0} ms for the clip");
        report.AppendLine($"cached for the clip: {bytes} bytes ({bytes / frames} a frame; glow + hit bytes + {runs / frames} mask runs a frame at 16 bytes)");
        report.AppendLine($"click-pulse wide bake: {wideTotal / frames:0.000} ms a frame on average, {wideBytes} bytes for the clip if every frame pulses");
        report.AppendLine("each frame bakes once per clip load (RainClipPlayer caches by frame index); the wide bake only while a pulse shows that frame");
    }

    /// <summary>Renders the tube's content and, when it is up, the speech bubble's own window, each with its
    /// alpha (a headless capture paints a transparent window's clear colour white), placed where they sit on
    /// screen over a dark ground, so the pink glow and the bubble read as on a desktop.</summary>
    private static void Save(AvatarTubeWindow tube, string path)
    {
        Dispatcher.UIThread.RunJobs();
        var parts = new System.Collections.Generic.List<(SKBitmap Bmp, PixelPoint At)>();
        try
        {
            void Add(Window w)
            {
                if (!w.IsVisible || w.Content is not Control root || root.Bounds.Width < 1) return;
                // A still is one frame: settle the bubble's 160 ms fade-in (headless runs no transition clock).
                if (root.Transitions != null) { root.Transitions = null; root.Opacity = 1; }
                double k = w.RenderScaling > 0 ? w.RenderScaling : 1;
                var size = new PixelSize((int)Math.Ceiling(root.Bounds.Width * k), (int)Math.Ceiling(root.Bounds.Height * k));
                using var rtb = new RenderTargetBitmap(size, new Vector(96 * k, 96 * k));
                rtb.Render(root);
                using var ms = new MemoryStream();
                rtb.Save(ms);
                parts.Add((SKBitmap.Decode(ms.ToArray()), w.Position));
            }
            Add(tube);
            if (tube.BubbleWindow is { } bubble) Add(bubble);
            if (parts.Count == 0) return;
            int x0 = parts.Min(p => p.At.X), y0 = parts.Min(p => p.At.Y);
            int x1 = parts.Max(p => p.At.X + p.Bmp.Width), y1 = parts.Max(p => p.At.Y + p.Bmp.Height);
            using var bg = new SKBitmap(x1 - x0, y1 - y0, SKColorType.Bgra8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(bg))
            {
                canvas.Clear(new SKColor(20, 18, 28));
                foreach (var (bmp, at) in parts) canvas.DrawBitmap(bmp, at.X - x0, at.Y - y0);
            }
            using var png = bg.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, png.ToArray());
        }
        finally { foreach (var (bmp, _) in parts) bmp.Dispose(); }
    }
}
