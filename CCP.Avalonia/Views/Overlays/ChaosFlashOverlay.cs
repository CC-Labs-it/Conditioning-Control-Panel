using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using SkiaSharp;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Flash;
using ConditioningControlPanel.Services.Fyp.Online;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Features;   // ScreenList
using ConditioningControlPanel.Services;                   // AssetFolderExclusion
using ConditioningControlPanel.Services.UI;                // MonitorTarget
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    /// <summary>
    /// The Chaos "braindrain" wash (WPF ConditioningControlPanel/Chaos/ChaosFlashOverlay.cs): one
    /// random image from the flash pool held over the desktop at a low opacity, fading in, holding and
    /// fading out on the <see cref="ChaosFlashWash"/> curve. GIFs and animated webp loop; stills hold.
    ///
    /// <para>One click-through virtual-stage window for each independent wash/hero surface. Windows
    /// remain alive between pictures, clear after fading, and hide after eight quiet seconds.
    /// Refused without the Win32/X11 composited overlay shim. Remote posters use the flash pool;
    /// local animation decoding reuses the spiral's bounded worker path.</para>
    /// </summary>
    internal static class ChaosFlashOverlay
    {
        internal static bool SkipPlatformChecksForTests;
        internal static Func<Window, PixelRect, bool, bool, bool> ConfigureWindow = X11Overlay.SetOverrideRedirect;
        /// <summary>The one-shot scheduler for the fade steps; tests swap in a stepped clock (P08).</summary>
        internal static Action<Action, TimeSpan> Schedule = (a, t) => DispatcherTimer.RunOnce(a, t);

        private static bool _refused;
        /// <summary>Tests only: forget a platform refusal so it does not leak into later tests (P02).</summary>
        internal static void ResetRefusalForTests() => _refused = false;
        private static readonly Surface Wash = new();
        private static readonly Surface Hero = new();
        private static int _heroPostGen;
        internal static IReadOnlyList<SpiralOverlayWindow> Shown => Wash.Windows;
        internal static IReadOnlyList<SpiralOverlayWindow> HeroShown => Hero.Windows;
        internal static bool IsShowing => Wash.IsShowing;
        internal static bool IsAnimating => Wash.IsAnimating;
        internal static bool IsHeroAnimating => Hero.IsAnimating;
        internal static double Alpha => Wash.Alpha;

        // WPF ChaosFlashOverlay RaiseActive (ChaosModeService.cs:755): re-stack both surfaces above a video.
        internal static void RaiseActive(Action<Window> raise)
        {
            foreach (var w in Wash.Windows.Concat(Hero.Windows).ToArray()) if (w.IsVisible) raise(w);
        }
        internal static Task? LastShow { get; private set; }
        internal static Task? LastHeroShow { get; private set; }

        private static bool CanShow =>
            SkipPlatformChecksForTests || (!_refused && X11Overlay.IsAvailable && X11Overlay.IsCompositing);

        /// <summary>WPF EffectPayloadFiring.Overlay (:55-59): a pop that carries its own opacity (the glitch bubble, 30 %)
        /// washes for the payload's scaled duration at it; a Chaos braindrain takes the wash's defaults.</summary>
        internal static (int DurationMs, double Opacity) WashFor(double? payloadOpacity, int payloadDurationMs) =>
            payloadOpacity is double o ? (payloadDurationMs, o) : (ChaosFlashWash.DefaultDurationMs, ChaosFlashWash.DefaultOpacity);

        /// <summary>WPF Show: wash a random flash-pool image for <paramref name="durationMs"/> at
        /// <paramref name="opacity"/>. Silent no-op with an empty pool or no composited overlay.
        /// <paramref name="host"/> is any attached visual, used to reach the screens.</summary>
        public static void Show(Visual host, int durationMs = ChaosFlashWash.DefaultDurationMs,
            double opacity = ChaosFlashWash.DefaultOpacity)
        {
            if (!CanShow)
            {
                Log.Debug("ChaosFlash: no composited click-through overlay on this platform, so no wash");
                return;
            }
            var s = CoreSettings.Current;
            var files = ChaosImagePool.GetFiles();   // UI thread only
            var root = CorePaths.EffectiveAssets;
            var screens = ScreenList.Enumerate(host);
            var primary = -1;
            for (var i = 0; i < screens.Count; i++) if (screens[i].IsPrimary) { primary = i; break; }
            var want = WashScreens(s, screens.Count, primary);
            if (want.Length == 0) return;
            var targets = want.Select(i => screens[i].Bounds).ToArray();
            // The pick and the decode run off the UI thread: a pack pick decrypts (WPF :45-58).
            RemoteFlashSource.ClipConsumer = true;
            RemoteFlashSource.EnsurePrefetch();
            LastShow = Wash.ShowAsync(targets, durationMs, opacity, () => PickMedia(files, root, s));
        }

        internal static int[] WashScreens(ConditioningControlPanel.Models.AppSettings settings, int count, int primary) =>
            PinkFilterOverlay.ResolveScreenIndices(MonitorTarget.FollowGlobal, settings.GlobalTargetMonitor,
                settings.DualMonitorEnabled, count, primary);

        internal static (string? Path, bool Remote, string? ClipPath) PickMedia(IReadOnlyList<string> files, string root, AppSettings s)
        {
            var enabled = AssetFolderExclusion.Enabled(files.ToList(), root, s);
            var remote = ScrolllerPolicy.Enabled
                && FlashSourceRules.ShouldDrawRemote(s, FlashOverlay.HasLocalImages(enabled.Count), FlashOverlay.Rng)
                ? RemoteFlashSource.TryTake(FlashOverlay.Rng) : null;
            return remote is { } item
                ? (item.PosterPath, true, string.IsNullOrEmpty(item.ClipPath) ? null : item.ClipPath)
                : (FlashOverlay.NextFlashPath(enabled), false, null);
        }

        internal static (string? Path, bool Remote) Pick(IReadOnlyList<string> files, string root, AppSettings s)
        {
            var picked = PickMedia(files, root, s);
            return (picked.Path, picked.Remote);
        }

        /// <summary>A wash of one given file (tests and a future caller that picked its own).</summary>
        internal static Task ShowPath(IReadOnlyList<PixelRect> targets, string path, int durationMs, double opacity)
            => ShowPick(targets, () => (path, false, (string?)null), durationMs, opacity);

        internal static Task ShowPick(IReadOnlyList<PixelRect> targets, Func<(string? Path, bool Remote)> pick, int durationMs, double opacity)
            => ShowPick(targets, () => { var picked = pick(); return (picked.Path, picked.Remote, (string?)null); }, durationMs, opacity);

        internal static Task ShowPick(IReadOnlyList<PixelRect> targets, Func<(string? Path, bool Remote, string? ClipPath)> pick, int durationMs, double opacity)
            => LastShow = Wash.ShowAsync(targets, durationMs, opacity, pick);

        /// <summary>Back Room gif-full: a separate local-only surface, spanning every screen.</summary>
        public static void ShowHero(Visual host, string path, int durationMs, double opacity, bool still, Action? shown = null)
        {
            if (string.IsNullOrEmpty(path) || !System.IO.Path.IsPathFullyQualified(path)) return;
            var gen = _heroPostGen;
            Dispatcher.UIThread.Post(() =>
            {
                if (gen != _heroPostGen || !CanShow) return;
                var targets = ScreenList.Enumerate(host).Select(s => s.Bounds).ToArray();
                LastHeroShow = Hero.ShowAsync(targets, durationMs, opacity, () => (path, false, (string?)null), still, shown);
            });
        }

        internal static Task ShowHeroPath(IReadOnlyList<PixelRect> targets, string path, bool still, Action? shown = null)
            => Hero.ShowAsync(targets, 10000, .1, () =>
                (System.IO.Path.IsPathFullyQualified(path) ? path : null, false, (string?)null), still, shown);

        public static void StopHero()
        {
            ++_heroPostGen;
            if (Dispatcher.UIThread.CheckAccess()) Hero.Idle();
            else Dispatcher.UIThread.Post(Hero.Idle);
        }
        public static void RaiseActive()
        {
            foreach (var window in Wash.Windows)
                if (!ChaosRunHost.IsDescending || CoreSettings.Current.ChaosPinOnTop) X11Overlay.Raise(window);
                else { window.Topmost = false; ConfigureWindow(window, Wash.Bounds, false, false); }
        }
        internal static void NextFrame() => Wash.NextFrame();

        /// <summary>Run teardown, panic and exit also orphan decodes for both surfaces.</summary>
        public static void CloseActive() { ++_heroPostGen; Wash.Close(); Hero.Close(); }

        /// <summary>WPF uses one UniformToFill image over the virtual desktop, including negative origins.</summary>
        internal static PixelRect StageBounds(IReadOnlyList<PixelRect> targets)
        {
            if (targets.Count == 0) return default;
            var left = targets.Min(b => b.X);
            var top = targets.Min(b => b.Y);
            return new PixelRect(left, top, targets.Max(b => b.Right) - left, targets.Max(b => b.Bottom) - top);
        }

        // Reuse the existing animation decoder; only stills need WPF's larger width budget.
        internal static (List<Bitmap> Frames, TimeSpan Delay) Decode(string path, int stageWidth, bool still)
        {
            // Remote media must never reach a file-shaped codec probe (WPF overlay :219).
            // Remote posters reach this decoder as cached local files (RemoteFlashSource), never as URLs.
            if (Uri.TryCreate(path, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                return (new(), TimeSpan.Zero);
            int frameCount;
            using (var probe = SKCodec.Create(path))
            {
                if (probe == null) return (new(), TimeSpan.Zero);
                frameCount = probe.FrameCount;
            }
            if (!still && frameCount > 1)
            {
                // WPF AnimatedWebp.DecodeFrames (:137-245): 24 MB kept, 600 visited, 4096x4096 canvas,
                // average kept delay times the stride; under two frames falls back to a 1280 still (:357-371).
                var animated = SpiralOverlay.Decode(path, ChaosFlashWash.MaxDecodeDim, ChaosFlashWash.MaxFrames,
                    maxMemoryBytes: 24L * 1024 * 1024, maxDecodedFrames: 600, maxSourcePixels: 4096L * 4096,
                    averageFrameDelay: true);
                if (animated.Frames.Count >= 2) return animated;
                foreach (var frame in animated.Frames) frame.Dispose();
                stageWidth = ChaosFlashWash.MaxDecodeDim;
            }
            // Every Skia decode shares the two-permit gate (WPF AnimatedWebp.cs:62-85, :89).
            return SpiralOverlay.RunGatedDecode(() => DecodeStill(path, stageWidth));
        }

        private static (List<Bitmap> Frames, TimeSpan Delay) DecodeStill(string path, int stageWidth)
        {
            using var codec = SKCodec.Create(path);
            if (codec == null) return (new(), TimeSpan.Zero);
            var width = Math.Min(codec.Info.Width, Math.Clamp(stageWidth, 640, 2560));
            var height = Math.Max(1, (int)Math.Round(codec.Info.Height * (double)width / codec.Info.Width));
            // WPF DecodePixelWidth: let the codec downsample (JPEG/WebP) before the final exact scale.
            var native = codec.GetScaledDimensions((float)width / codec.Info.Width);
            if (native.Width < width || native.Height < height) native = codec.Info.Size;
            using var full = new SKBitmap(codec.Info.WithSize(native).WithColorType(SKColorType.Bgra8888).WithAlphaType(SKAlphaType.Premul));
            var result = codec.GetPixels(full.Info, full.GetPixels());
            if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
                return (new(), TimeSpan.Zero);
            using var scaled = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
            full.ScalePixels(scaled, new SKSamplingOptions(SKFilterMode.Linear));
            // Bitmap copies the pixels before the mutable worker-owned SKBitmap is disposed.
            return (new() { new Bitmap(global::Avalonia.Platform.PixelFormat.Bgra8888,
                global::Avalonia.Platform.AlphaFormat.Premul, scaled.GetPixels(),
                new PixelSize(width, height), new Vector(96, 96), scaled.RowBytes) }, TimeSpan.Zero);
        }

        private sealed class Surface
        {
            private int _gen, _request, _clipGen;
            internal readonly List<SpiralOverlayWindow> Windows = new();
            private List<Bitmap> _frames = new();
            private int _index;
            private DispatcherTimer? _gifTimer;
            private FlashClipPlayer? _clipPlayer;
            internal PixelRect Bounds { get; private set; }
            internal bool IsShowing => Windows.Count > 0 && _frames.Count > 0;
            internal bool IsAnimating => _gifTimer is not null || _clipPlayer is not null;
            internal double Alpha { get; private set; }

            internal async Task ShowAsync(IReadOnlyList<PixelRect> targets, int durationMs, double opacity,
                Func<(string? Path, bool Remote, string? ClipPath)> pick, bool still = false, Action? shown = null)
            {
                if (targets.Count == 0) return;
                var request = ++_request;
                var bounds = StageBounds(targets);
                (string? Path, bool Remote, string? ClipPath) selected;
                try { selected = await Task.Run(pick); }
                catch (Exception ex) { Log.Debug("ChaosFlash: pick failed: {E}", ex.Message); return; }
                var path = selected.Path;
                if (request != _request || path == null) return;
                // After the pick, like WPF ShowWithPick (ChaosFlashOverlay.cs:74): a run may start mid-pick.
                var topmost = this == Hero || !ChaosRunHost.IsDescending || CoreSettings.Current.ChaosPinOnTop;

                var gen = ++_gen;
                var fadingOut = false;
                ClearImage();
                if (Windows.Count > 0 && Bounds != bounds) CloseWindows();
                Bounds = bounds;
                if (Windows.Count == 0)
                {
                    var w = new SpiralOverlayWindow { Topmost = topmost };
                    // Apply before Show: a full-stage surface must never intercept desktop clicks.
                    var safe = X11Overlay.SetClickThrough(w, true) & X11Overlay.SetOpacity(w, 0)
                        & ConfigureWindow(w, bounds, false, topmost);
                    if (!safe && !SkipPlatformChecksForTests)
                    {
                        _refused = true;
                        w.Close();
                        Close();
                        return;
                    }
                    if (SkipPlatformChecksForTests)
                    {
                        w.Position = bounds.Position;
                        w.Width = bounds.Width;
                        w.Height = bounds.Height;
                    }
                    Windows.Add(w);
                }
                foreach (var w in Windows)
                {
                    w.Topmost = topmost;
                    X11Overlay.SetOpacity(w, 0);
                    w.Show();
                    ConfigureWindow(w, bounds, false, topmost);
                    if (topmost) X11Overlay.Raise(w); // WPF ChaosWindowZ demotes an unpinned run
                    // WPF tiles the wash per screen; the Back Room hero spans the stage (ChaosFlashOverlay.cs:217, :306).
                    w.LayoutTiles(this == Hero ? Array.Empty<Rect>() : WashTiles.For(bounds, targets, w.RenderScaling));
                }
                Alpha = 0;
                var plan = ChaosFlashWash.For(durationMs, opacity);
                foreach (var (at, alpha) in ChaosFlashWash.Keyframes(plan))
                {
                    var last = at == plan.EndMs;
                    var isFadeOut = at > plan.FadeOutAtMs;
                    Schedule(() =>
                    {
                        if (gen != _gen) return;
                        if (last) { Idle(cancelPending: false); return; }
                        if (isFadeOut)
                        {
                            fadingOut = true;
                            if (_clipPlayer is { } player) player.Evictable = true;
                        }
                        SetAlpha(alpha);
                    }, TimeSpan.FromMilliseconds(at));
                }
                // WPF starts the envelope and acknowledges the window before the still decode.
                try { shown?.Invoke(); }
                catch (Exception ex) { Log.Debug("ChaosFlash: shown callback failed: {E}", ex.Message); }
                var (frames, delay) = await Task.Run(() =>
                {
                    try { return Decode(path, bounds.Width, still || selected.Remote); }
                    catch (Exception ex) { Log.Debug("ChaosFlash: decode failed: {E}", ex.Message); return (new List<Bitmap>(), TimeSpan.Zero); }
                });
                if (gen != _gen)
                {
                    foreach (var frame in frames) frame.Dispose();
                    return;
                }
                (_frames, _index) = (frames, 0);
                if (frames.Count == 0) return;
                if (selected.Remote && (!ScrolllerPolicy.Enabled || !ScrolllerCreditChip.Hold(this, bounds)))
                {
                    Idle(cancelPending: false);
                    return;
                }
                SetSource(frames[0]);
                if (frames.Count > 1)
                {
                    _gifTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = delay };
                    _gifTimer.Tick += (_, _) => NextFrame();
                    _gifTimer.Start();
                }
                else if (this != Hero
                    && selected.Remote
                    && !still
                    && !fadingOut
                    && !RenderProof.Rendering
                    && !string.IsNullOrEmpty(selected.ClipPath)
                    && CoreSettings.Current.MotionLevel != MotionLevel.Off
                    && ScrolllerPolicy.Enabled)
                {
                    StartClip(gen, selected.ClipPath, bounds.Width);
                }
            }

            private void StartClip(int gen, string clipPath, int width)
            {
                var clipGen = Interlocked.Increment(ref _clipGen);
                var player = FlashClipPlayer.TryStart(
                    clipPath,
                    width,
                    1,
                    frame => OnClipFrame(gen, clipGen, frame),
                    () => OnClipEvictedCallback(gen, clipGen),
                    out _,
                    flash: false);
                if (player == null)
                {
                    if (gen == _gen && _frames.Count > 0) SetSource(_frames[0]);
                    return;
                }
                if (gen != _gen || Volatile.Read(ref _clipGen) != clipGen)
                    player.Dispose();
                else if (!ScrolllerPolicy.Enabled)
                {
                    player.Dispose();
                    Idle(cancelPending: false);
                }
                else
                    _clipPlayer = player;
            }

            private void OnClipFrame(int gen, int clipGen, Bitmap frame)
            {
                if (Dispatcher.UIThread.CheckAccess()) ApplyClipFrame(gen, clipGen, frame);
                else PostClipFrame(gen, clipGen, frame);
            }

            private void PostClipFrame(int gen, int clipGen, Bitmap frame)
                => Dispatcher.UIThread.Post(() => ApplyClipFrame(gen, clipGen, frame));

            private void OnClipEvictedCallback(int gen, int clipGen)
            {
                Interlocked.CompareExchange(ref _clipGen, clipGen + 1, clipGen);
                if (Dispatcher.UIThread.CheckAccess()) OnClipEvicted(gen);
                else PostClipEvicted(gen);
            }

            private void PostClipEvicted(int gen)
                => Dispatcher.UIThread.Post(() => OnClipEvicted(gen));

            private void ApplyClipFrame(int gen, int clipGen, Bitmap frame)
            {
                if (gen != _gen || Volatile.Read(ref _clipGen) != clipGen) return;
                if (!ScrolllerPolicy.Enabled)
                {
                    Idle(cancelPending: false);
                    return;
                }
                if (CoreSettings.Current.MotionLevel == MotionLevel.Off)
                {
                    StopClipAndRevert();
                    return;
                }
                SetSource(frame, invalidate: true);
            }

            private void OnClipEvicted(int gen)
            {
                if (gen != _gen) return;
                _clipPlayer = null;
                if (!ScrolllerPolicy.Enabled)
                {
                    Idle(cancelPending: false);
                    return;
                }
                if (_frames.Count > 0) SetSource(_frames[0]);
            }

            private void StopClipAndRevert()
            {
                Interlocked.Increment(ref _clipGen);
                if (_frames.Count > 0) SetSource(_frames[0]);
                var player = _clipPlayer;
                _clipPlayer = null;
                player?.Dispose();
            }

            private void SetSource(Bitmap? source, bool invalidate = false)
            {
                for (var i = 0; i < Windows.Count; i++)
                {
                    var w = Windows[i];
                    w.Spiral.Source = source;
                    if (!invalidate) continue;
                    // VlcFrameSink reuses one WriteableBitmap across frames, so bound tiles need explicit invalidation.
                    if (w.Content is Panel layers)
                    {
                        var children = layers.Children;
                        for (var j = 0; j < children.Count; j++)
                            children[j].InvalidateVisual();
                    }
                    else w.Spiral.InvalidateVisual();
                }
            }

            internal void NextFrame()
            {
                if (_frames.Count == 0) return;
                _index = (_index + 1) % _frames.Count;
                SetSource(_frames[_index]);
            }

            private void SetAlpha(double alpha)
            {
                Alpha = alpha;
                foreach (var w in Windows) X11Overlay.SetOpacity(w, alpha);
            }

            internal void Idle() => Idle(cancelPending: true);

            private void Idle(bool cancelPending)
            {
                var gen = ++_gen;
                if (cancelPending) ++_request;
                SetAlpha(0);
                ClearImage();
                // WPF: retain the cleared click-through window, hide only after 8 quiet seconds.
                Schedule(() =>
                {
                    if (gen != _gen) return;
                    foreach (var w in Windows) w.Hide();
                }, TimeSpan.FromSeconds(8));
            }

            private void ClearImage()
            {
                Interlocked.Increment(ref _clipGen);
                ScrolllerCreditChip.Release(this);
                _gifTimer?.Stop();
                _gifTimer = null;
                SetSource(null);
                var player = _clipPlayer;
                _clipPlayer = null;
                player?.Dispose();
                foreach (var frame in _frames) frame.Dispose();
                _frames.Clear();
            }

            internal void Close()
            {
                ++_gen;
                ++_request;
                ClearImage();
                SetAlpha(0);
                CloseWindows();
            }

            private void CloseWindows()
            {
                foreach (var w in Windows)
                {
                    try { w.Close(); }
                    catch (Exception ex) { Log.Debug("ChaosFlash: close failed: {E}", ex.Message); }
                }
                Windows.Clear();
            }
        }
    }
}
