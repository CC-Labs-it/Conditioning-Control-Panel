using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.Flash;
using ConditioningControlPanel.Services.Fyp.Online;
using ConditioningControlPanel.Services.UI;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Chaos
{
    /// <summary>
    /// PORTED from ConditioningControlPanel/Chaos/ChaosGifCascadeOverlay.cs: the full-screen, click-through
    /// "gif rain". One override-redirect window over every screen, kept alive between cascades (hidden
    /// after an 8 s idle grace) and closed only by <see cref="CloseActive"/> (run teardown, panic). The
    /// maths (spawn timing, caps, speeds, growth, despawn) is Core <see cref="GifCascade"/>; this draws one
    /// Image per clip on the window's <see cref="FrameClock"/> (no timer of its own per frame).
    /// Refuses without a compositor (no per-pixel alpha: the full-screen window would be an opaque sheet).
    /// </summary>
    internal sealed class ChaosGifCascadeOverlay : Window
    {
        internal static TimeProvider Clock = TimeProvider.System;
        internal static bool SkipPlatformChecksForTests;
        /// <summary>Tests drive <see cref="Frame"/> themselves; the frame clock stays off (P08).</summary>
        internal static bool ManualFramesForTests;
        internal static Func<Window, PixelRect, bool, bool, bool> ConfigureWindow = X11Overlay.SetOverrideRedirect;
        /// <summary>Poll interval for <see cref="RunWhenClear"/> (WPF 500 ms).</summary>
        internal static TimeSpan RunWhenClearPollInterval = TimeSpan.FromMilliseconds(500);
        /// <summary>Tests override to simulate a missing/shutting-down dispatcher (WPF ChaosGifCascadeOverlay.cs:146-152).</summary>
        internal static Func<bool>? CanDispatchForTests;
        internal static bool Refused;
        internal static long RunId { get; private set; }
        // WPF Services/Media/AnimatedWebp.cs:89-96,167-195 and :399-401.
        private const int MaxFrames = 96, MaxDecodedFrames = 600;
        private const long MaxFrameBytes = 24L * 1024 * 1024, MaxSourcePixels = 4096L * 4096;
        private static ChaosGifCascadeOverlay? _active;
        private static int _generation;
        private static readonly List<ClearWaiter> _clearWaiters = new();
        // NUL cannot occur in a file name: mark a remote poster and optionally carry its cached clip.
        private const string RemotePoster = "\0";
        internal static Func<int, AppSettings, List<string>> PickForTests = PickFiles;

        internal static ChaosGifCascadeOverlay? Active => _active;
        internal static int PendingClearWaiters => _clearWaiters.Count;
        internal static Task? LastPick { get; private set; }
        /// <summary>The newest clip decode (tests await it, then run the posted attach).</summary>
        internal static Task? LastDecode { get; private set; }
        internal static Action<string>? BeforeDecodeForTests;

        /// <summary>WPF IsRaining: a cascade is spawning or clips are still falling.</summary>
        public static bool IsRaining => _active?._cascade.IsRaining == true;

        /// <summary>Tests drive pending <see cref="RunWhenClear"/> polls deterministically.</summary>
        internal static void PollClearWaitersForTests()
        {
            foreach (var waiter in _clearWaiters.ToArray()) waiter.Poll();
        }

        /// <summary>
        /// WPF ChaosGifCascadeOverlay.cs:143-193: run <paramref name="action"/> as soon as the rain stops.
        /// Fires immediately when not raining; otherwise polls the UI dispatcher until clear or
        /// <paramref name="maxWait"/> elapses. <paramref name="onExpired"/> is the unconditional give-up
        /// callback on every path where <paramref name="action"/> will not run (no dispatcher, timeout,
        /// or deferred exception). Like WPF, <see cref="CloseActive"/> leaves pending waits alone; callers
        /// re-check their own preconditions at fire time and <c>BubblePayloadHost.Stop</c> disposes its handle.
        /// </summary>
        public static void RunWhenClear(Action action, TimeSpan maxWait, string tag, Action? onExpired = null)
        {
            _ = RunWhenClearHandle(action, maxWait, tag, onExpired);
        }

        internal static IDisposable? RunWhenClearHandle(Action action, TimeSpan maxWait, string tag, Action? onExpired = null)
        {
            if (action == null) return null;
            bool canDispatch = CanDispatchForTests?.Invoke() ?? (Application.Current != null);
            if (!canDispatch)
            {
                try { onExpired?.Invoke(); } catch { }
                return null;
            }

            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => RunWhenClear(action, maxWait, tag, onExpired), DispatcherPriority.Normal);
                return null;
            }

            if (!IsRaining)
            {
                try { action(); }
                catch (Exception ex) { Log.Debug("GifCascade.RunWhenClear({Tag}) immediate: {E}", tag, ex.Message); }
                return null;
            }

            var waiter = new ClearWaiter(action, maxWait, tag, onExpired);
            _clearWaiters.Add(waiter);
            Log.Information("GifCascade: deferring {Tag} until the cascade clears", tag);
            return waiter;
        }

        private sealed class ClearWaiter : IDisposable
        {
            private readonly Action _action;
            private readonly Action? _onExpired;
            private readonly string _tag;
            private readonly TimeSpan _maxWait;
            private readonly long _started;
            private readonly DispatcherTimer _timer;
            private bool _done;

            public ClearWaiter(Action action, TimeSpan maxWait, string tag, Action? onExpired)
            {
                _action = action;
                _onExpired = onExpired;
                _tag = tag;
                _maxWait = maxWait;
                _started = Clock.GetTimestamp();
                _timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = RunWhenClearPollInterval };
                _timer.Tick += (_, _) => Poll();
                _timer.Start();
            }

            public void Poll()
            {
                if (_done) return;
                bool expiredInvoked = false;
                try
                {
                    if (IsRaining && Clock.GetElapsedTime(_started, Clock.GetTimestamp()) < _maxWait) return;
                    _done = true;
                    _timer.Stop();
                    _clearWaiters.Remove(this);
                    if (IsRaining)
                    {
                        Log.Information("GifCascade: deferred {Tag} expired - still raining after {Sec:F0}s", _tag, _maxWait.TotalSeconds);
                        expiredInvoked = true;
                        _onExpired?.Invoke();
                        return;
                    }
                    Log.Information("GifCascade: cascade cleared - firing deferred {Tag}", _tag);
                    _action();
                }
                catch (Exception ex)
                {
                    _done = true;
                    try { _timer.Stop(); } catch { }
                    _clearWaiters.Remove(this);
                    if (!expiredInvoked)
                    {
                        try { _onExpired?.Invoke(); } catch { }
                    }
                    Log.Debug("GifCascade.RunWhenClear({Tag}): {E}", _tag, ex.Message);
                }
            }

            public void Dispose()
            {
                _done = true;
                _timer.Stop();
                _clearWaiters.Remove(this);
            }
        }

        /// <summary>WPF Show: draws a batch from the enabled flash pool off the UI thread, then rains it.</summary>
        public static void Show(double spawnRatePerSec, double durationSec, double gifSize, double fallSpeed, double opacity, double startScale = 1.0)
        {
            RemoteFlashSource.ClipConsumer = true;
            RemoteFlashSource.EnsurePrefetch();
            int generation = _generation;
            int batch = GifCascade.BatchSize(spawnRatePerSec, durationSec);
            var s = CoreSettings.Current;
            LastPick = Task.Run(() => PickForTests(batch, s)).ContinueWith(t => Dispatcher.UIThread.Post(() =>
            {
                if (generation != _generation) return; // panic/run end wins over a pending pool pick
                try { ShowWithFiles(t.IsCompletedSuccessfully ? t.Result : new List<string>(), spawnRatePerSec, durationSec, gifSize, fallSpeed, opacity, startScale); }
                catch (Exception ex) { Log.Debug("GifCascade.ShowWithFiles: {E}", ex.Message); }
            }), TaskScheduler.Default);
        }

        /// <summary>WPF GetChaosImagePaths: distinct picks from the enabled images (folder + content packs).
        /// An empty enabled pool rains nothing (#762/#798).</summary>
        internal static List<string> PickFiles(int batch, AppSettings s)
            => PickFiles(batch, s, () => RemoteFlashSource.TryTake(FlashOverlay.Rng));

        /// <param name="takeRemote">The remote draw (a bubble face wraps it to keep the item URL).</param>
        internal static List<string> PickFiles(int batch, AppSettings s, Func<RemoteFlashItem?> takeRemote)
        {
            var root = CorePaths.EffectiveAssets;
            var files = AssetFolderExclusion.Enabled(ChaosImagePool.GetFiles(), root, s);
            return PickFiles(batch, files, FlashOverlay.PackImages, s, RemoteFlashSource.ReadyCount, takeRemote);
        }

        internal static List<string> PickFiles(int batch, IReadOnlyList<string> files, PackMediaPool packs, AppSettings s)
            => PickFiles(batch, files, packs, s, RemoteFlashSource.ReadyCount, () => RemoteFlashSource.TryTake(FlashOverlay.Rng));

        internal static List<string> PickFiles(int batch, IReadOnlyList<string> files, PackMediaPool packs)
            => PickFiles(batch, files, packs, null, 0, () => null);

        // WPF FlashService.cs:3693-3740: remote draws use flash weighting and dedup by URL.
        internal static List<string> PickFiles(int batch, IReadOnlyList<string> files, PackMediaPool packs,
            AppSettings? settings, int remoteReady, Func<RemoteFlashItem?> takeRemote)
        {
            int localPool = files.Count + packs.Count;
            if (!FlashSourceRules.RemoteEnabled(settings)) remoteReady = 0;
            int poolSize = localPool + remoteReady;
            int want = Math.Min(Math.Max(0, batch), poolSize);
            var picked = new List<string>(want);
            var chosenPack = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var chosenRemote = new HashSet<string>(StringComparer.Ordinal);
            long guard = (long)poolSize * 8 + 16;
            while (picked.Count < want && guard-- > 0)
            {
                bool remoteSpent = remoteReady <= 0 || chosenRemote.Count >= remoteReady;
                if (localPool == 0 && remoteSpent) break;
                if (!remoteSpent && FlashSourceRules.ShouldDrawRemote(settings, localPool > 0, FlashOverlay.Rng))
                {
                    var item = takeRemote();
                    if (item is { } remote)
                    {
                        if (chosenRemote.Add(remote.Url)) picked.Add(RemotePoster + remote.PosterPath +
                            (string.IsNullOrEmpty(remote.ClipPath) ? "" : RemotePoster + remote.ClipPath));
                        continue;
                    }
                    remoteReady = 0; // cold remote pool falls back to local
                    if (localPool == 0) break;
                }
                var p = packs.TryDraw(files.Count, chosen: chosenPack) ?? FlashOverlay.NextPath(files);
                if (p != null && !picked.Contains(p, StringComparer.OrdinalIgnoreCase)) picked.Add(p);
            }
            return picked;
        }

        internal static void ShowWithFiles(List<string> files, double spawnRatePerSec, double durationSec,
                                           double gifSize, double fallSpeed, double opacity, double startScale)
        {
            if (files.Count == 0) { Log.Debug("GifCascade: no images in pool - nothing to rain"); return; }
            var w = Create();
            if (w == null) return;
            bool chaosRun = ChaosRunHost.IsActive;
            bool topmost = !chaosRun || CoreSettings.Current.ChaosPinOnTop;
            w.Topmost = topmost;
            if (!w.IsVisible) w.Show();   // idles hidden between cascades
            if (!SkipPlatformChecksForTests)
            {
                if (topmost) X11Overlay.Raise(w);   // WPF ChaosWindowZ.RaiseAboveVideo / ForceTopmost
                else ConfigureWindow(w, w._bounds, false, false);
            }
            w.Restart(files, spawnRatePerSec, durationSec, gifSize, fallSpeed, opacity, startScale);
            try { RecordPicks(MediaLogPaths(files)); }
            catch (Exception ex) { Log.Debug("GifCascade: media log failed: {E}", ex.Message); }
            RunId++;
            Log.Information("GifCascade: raining (pool={N}, spread=[{L:F0}..{R:F0}], chaos={Chaos})",
                files.Count, w._cascade.SpawnLeft, w._cascade.SpawnLeft + w._cascade.SpawnWidth, chaosRun);
        }

        /// <summary>ccp-bugs #1777: the batch a cascade rains goes in the Media Log (test seam).</summary>
        internal static Action<IReadOnlyList<string>> RecordPicks = picks => App.MediaHistory?.RecordImages(picks);

        /// <summary>The Media Log rows for a batch: a local pick by its path, an online pick by its URL
        /// (FlashOverlay's rule), or by its poster when the URL is no longer known.</summary>
        internal static List<string> MediaLogPaths(IReadOnlyList<string> files)
        {
            var list = new List<string>(files.Count);
            foreach (var file in files)
            {
                if (!file.StartsWith(RemotePoster, StringComparison.Ordinal)) { list.Add(file); continue; }
                int separator = file.IndexOf('\0', 1);
                var poster = separator >= 0 ? file.Substring(1, separator - 1) : file.Substring(1);
                list.Add(RemoteFlashSource.SourceUrlOf(poster) ?? poster);
            }
            return list;
        }

        /// <summary>Re-stack the live window above a mandatory video (or demote when ChaosPinOnTop is off).</summary>
        public static void RaiseActive()
        {
            if (_active == null) return;
            bool topmost = !ChaosRunHost.IsActive || CoreSettings.Current.ChaosPinOnTop;
            _active.Topmost = topmost;
            if (SkipPlatformChecksForTests) return;
            if (topmost) X11Overlay.Raise(_active);
            else ConfigureWindow(_active, _active._bounds, false, false);
        }

        /// <summary>Close any cascade immediately (run teardown, panic). Safe when idle.</summary>
        public static void CloseActive()
        {
            _generation++;
            Refused = false;
            RunId++;
            try { _active?.CloseNow(); } catch (Exception ex) { Log.Debug("GifCascade.CloseActive: {E}", ex.Message); }
        }

        private static ChaosGifCascadeOverlay? Create()
        {
            if (_active != null) return _active;
            if (Refused) return null;
            if (!SkipPlatformChecksForTests && (!X11Overlay.IsAvailable || !X11Overlay.IsCompositing))
            {
                Log.Warning("GifCascade: no composited click-through overlay on this platform, so no gif rain");
                Refused = true;
                return null;
            }
            var w = new ChaosGifCascadeOverlay();
            if ((!X11Overlay.SetClickThrough(w, true) | !ConfigureWindow(w, w._bounds, false, w.Topmost)) && !SkipPlatformChecksForTests)
            {
                Log.Warning("GifCascade: the platform refused a click-through topmost window, so no gif rain");
                Refused = true;
                w.Close();
                return null;
            }
            _active = w;
            return w;
        }

        private sealed class Clip
        {
            public Image Image = null!;
            public ScaleTransform Grow = null!;
            public TranslateTransform Move = null!;
            public List<Bitmap>? Frames;
            public TimeSpan Delay;
            public double FrameAcc;
            public int FrameIndex;
            public CancellationTokenSource? DecodeCancellation = new();
            public FlashClipPlayer? Player;
        }

        private readonly GifCascade _cascade = new();
        private readonly Dictionary<GifCascade.Faller, Clip> _clips = new();
        private readonly List<Task> _pendingDecodes = new();
        private readonly Canvas _canvas = new() { IsHitTestVisible = false };
        private readonly FrameClock _frames;
        private readonly DispatcherTimer _hideGrace = new() { Interval = TimeSpan.FromSeconds(8) };
        private readonly PixelRect _bounds;
        private readonly double _scale = 1;
        private IReadOnlyList<string> _files = Array.Empty<string>();
        private long _last;

        // Close remains immediate. Test teardown awaits every outstanding reader before deleting media.
        internal Task PendingDecodes => Task.WhenAll(_pendingDecodes);
        internal GifCascade Cascade => _cascade;
        internal Canvas Surface => _canvas;
        internal bool IsAnimating => _frames.IsEnabled;
        internal TimeSpan FrameInterval => _frames.Interval;
        internal double Scale => _scale;
        internal bool IsHideGraceArmed => _hideGrace.IsEnabled;

        public ChaosGifCascadeOverlay()
        {
            SystemDecorations = WindowDecorations.None;
            TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
            Background = Brushes.Transparent;
            Topmost = !ChaosRunHost.IsActive || CoreSettings.Current.ChaosPinOnTop;
            ShowInTaskbar = false;
            ShowActivated = false;
            CanResize = false;
            Focusable = false;
            IsHitTestVisible = false;
            WindowStartupLocation = WindowStartupLocation.Manual;

            // WPF sizes to the whole virtual screen once and confines only where clips spawn.
            var all = Screens?.All ?? Array.Empty<Screen>();
            // The window's own DesktopScaling, the factor X11Overlay.SetOverrideRedirect sizes it with,
            // so the spawn band and the window agree on mixed-DPI desktops.
            _scale = DesktopScaling > 0 ? DesktopScaling : 1;
            _bounds = all.Count == 0 ? new PixelRect(0, 0, 1280, 720) : all.Select(x => x.Bounds).Aggregate((a, b) => a.Union(b));
            Width = _bounds.Width / _scale;
            Height = _bounds.Height / _scale;
            Content = _canvas;

            // Every composed frame, like WPF CompositionTarget.Rendering; dt is real elapsed time.
            _frames = new FrameClock(this) { Interval = TimeSpan.Zero };
            _frames.Tick += (_, _) => Frame();
            _hideGrace.Tick += (_, _) =>
            {
                _hideGrace.Stop();
                if (!_cascade.IsRaining) { try { Hide(); } catch (Exception ex) { Log.Debug("GifCascade hide: {E}", ex.Message); } }
            };
            _cascade.Spawned += OnSpawned;
            _cascade.Gone += OnGone;

            if (RenderProof.Rendering)   // --render-all: a cascade two seconds in, on the bundled spiral gif
            {
                Restart(new[] { Path.Combine(AppContext.BaseDirectory, "Resources", "spiral_corner.gif") },
                    GifCascade.PayloadSpawnRatePerSec, GifCascade.PayloadDurationSec, GifCascade.PayloadGifSize / 2,
                    GifCascade.PayloadFallSpeed, GifCascade.PayloadOpacity, GifCascade.PayloadStartScale);
                for (int i = 0; i < 120; i++) _cascade.Step(1.0 / 60);
                Paint(0);
                _frames.Stop();
            }
        }

        /// <summary>WPF Restart: replace any clips in flight and start a cascade over the resolved screens.</summary>
        private void Restart(IReadOnlyList<string> files, double rate, double dur, double size, double fall, double opacity, double startScale)
        {
            _hideGrace.Stop();
            _files = files;
            var (left, width) = SpawnBand();
            _cascade.Restart(files.Count, rate, dur, size, fall, opacity, startScale, Height, left, width);
            _last = Clock.GetTimestamp();
            Paint(0);
            if (!ManualFramesForTests) _frames.Start();
        }

        /// <summary>WPF SetSpawnSpread over App.ResolveScreens(MonitorTargetFollowGlobal): DualMonitorEnabled
        /// rains on every screen, otherwise on the global "Show content on" pick (GlobalTargetMonitor).</summary>
        private (double Left, double Width) SpawnBand()
        {
            var all = Screens?.All ?? Array.Empty<Screen>();
            if (all.Count == 0) return (0, Width);
            int primary = Math.Max(0, all.ToList().FindIndex(x => x.IsPrimary));
            var picked = PinkFilterOverlay.ResolveScreenIndices(MonitorTarget.FollowGlobal, CoreSettings.Current.GlobalTargetMonitor, CoreSettings.Current.DualMonitorEnabled, all.Count, primary)
                .Select(i => ((all[i].Bounds.X - _bounds.X) / _scale, (all[i].Bounds.Right - _bounds.X) / _scale));
            return GifCascade.SpawnBand(picked, 0, Width);
        }

        /// <summary>One frame: real elapsed time since the last (P40), then the clips follow the maths.</summary>
        internal void Frame()
        {
            long now = Clock.GetTimestamp();
            double dt = Clock.GetElapsedTime(_last, now).TotalSeconds;
            _last = now;
            _cascade.Step(dt);
            Paint(dt);
            if (_cascade.IsRaining) return;
            // Drained: idle the frames; keep the empty window up for the grace so a follow-up cascade
            // does not pay a full-screen Show, then hide (WPF _hideGrace).
            _frames.Stop();
            _hideGrace.Stop();
            _hideGrace.Start();
        }

        private void Paint(double dt)
        {
            foreach (var (f, c) in _clips)
            {
                double s = _cascade.ScaleAt(f.Y);
                c.Grow.ScaleX = s;
                c.Grow.ScaleY = s;
                c.Move.Y = f.Y;
                if (c.Player != null && CoreSettings.Current.MotionLevel == MotionLevel.Off && c.Frames is { Count: > 0 })
                    c.Image.Source = c.Frames[0];
                if (c.Frames is { Count: > 1 } frames)   // WPF: a local GIF keeps animating at Motion Off; only remote clips freeze there
                {
                    c.FrameAcc += dt;
                    double delay = Math.Max(0.02, c.Delay.TotalSeconds);
                    if (c.FrameAcc < delay) continue;
                    c.FrameAcc %= delay;
                    c.FrameIndex = (c.FrameIndex + 1) % frames.Count;
                    c.Image.Source = frames[c.FrameIndex];
                }
            }
        }

        private void OnSpawned(GifCascade.Faller f)
        {
            string path = _files[f.FileIndex];
            bool remote = path.StartsWith(RemotePoster, StringComparison.Ordinal);
            string? clipPath = null;
            if (remote)
            {
                int separator = path.IndexOf('\0', 1);
                if (separator >= 0) { clipPath = path.Substring(separator + 1); path = path.Substring(1, separator - 1); }
                else path = path.Substring(1);
            }
            bool animatedFormat = !remote && (path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)
                                  || IsAnimatedWebp(path));
            long len = 0;
            if (animatedFormat) { try { len = new FileInfo(path).Length; } catch { } }
            f.Animated = remote
                ? !string.IsNullOrEmpty(clipPath) && _cascade.AnimatedAlive < GifCascade.MaxAnimated && CoreSettings.Current.MotionLevel != MotionLevel.Off
                : _cascade.CanAnimate(animatedFormat, len);

            double size = _cascade.Size;
            var grow = new ScaleTransform(_cascade.ScaleAt(f.Y), _cascade.ScaleAt(f.Y));
            var move = new TranslateTransform(0, f.Y);
            var img = new Image
            {
                Stretch = Stretch.Uniform,
                Opacity = _cascade.Opacity,
                Width = size,
                RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                RenderTransform = new TransformGroup { Children = { grow, move } },
            };
            Canvas.SetLeft(img, f.CenterX - size / 2);
            Canvas.SetTop(img, 0);
            // Do not show Scrolller media unless its independent credit window is available.
            if ((remote || ScrolllerCreditRules.IsScrolllerMedia(path)) && !ScrolllerCreditChip.Hold(img, _bounds))
            { f.Animated = false; return; }
            _canvas.Children.Add(img);
            var clip = new Clip { Image = img, Grow = grow, Move = move };
            _clips[f] = clip;

            // Decoded at display size off the UI thread; the clip falls empty for the few frames it takes.
            bool animate = f.Animated && !remote;
            int px = (int)Math.Round(size * _scale);
            var cancellation = clip.DecodeCancellation!.Token;
            if (RenderProof.Rendering) { Attach(f, clip, Decode(path, px, animate, cancellation), remote, clipPath, px); return; }
            LastDecode = Task.Run(() =>
            {
                BeforeDecodeForTests?.Invoke(path);
                return Decode(path, px, animate, cancellation);
            }, cancellation).ContinueWith(t =>
                Dispatcher.UIThread.Post(() => Attach(f, clip, t.IsCompletedSuccessfully ? t.Result : (new List<Bitmap>(), default), remote, clipPath, px)),
                TaskScheduler.Default);
            _pendingDecodes.RemoveAll(t => t.IsCompleted);
            _pendingDecodes.Add(LastDecode);
        }

        // WPF AnimatedWebp.IsAnimated: a static WebP must not consume an animation slot.
        internal static bool IsAnimatedWebp(string path)
        {
            if (!path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)) return false;
            try
            {
                using var stream = File.OpenRead(path);
                var head = new byte[21];
                int count = stream.Read(head, 0, head.Length);
                return ConditioningControlPanel.Services.Fyp.Online.ScrolllerDiskCache.IsAnimatedWebp(head, count);
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        // WPF AnimatedWebp bounds (frames, bytes, visited frames, canvas size), its average frame timing,
        // and the shared two-permit decode gate; an animation that decodes nothing falls back to one still.
        internal static (List<Bitmap> Frames, TimeSpan Delay) Decode(string path, int px, bool animate, CancellationToken cancellationToken = default)
        {
            if (animate)
            {
                var decoded = SpiralOverlay.Decode(path, px, MaxFrames, maxMemoryBytes: MaxFrameBytes, maxDecodedFrames: MaxDecodedFrames,
                    maxSourcePixels: MaxSourcePixels, averageFrameDelay: true, cancellationToken: cancellationToken, averageKeptFramesOnly: true);
                if (decoded.Frames.Count > 0) return decoded;
            }
            try
            {
                return SpiralOverlay.RunGatedDecode(() =>
                {
                    using var stream = File.OpenRead(path);
                    var bitmap = Bitmap.DecodeToWidth(stream, Math.Max(1, px));
                    if (cancellationToken.IsCancellationRequested)
                    {
                        bitmap.Dispose();
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                    return (new List<Bitmap> { bitmap }, TimeSpan.Zero);
                }, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                Log.Debug("GifCascade decode: {E}", ex.Message);
                return (new List<Bitmap>(), default);
            }
        }

        private void Attach(GifCascade.Faller f, Clip clip, (List<Bitmap> Frames, TimeSpan Delay) decoded,
            bool remote, string? clipPath, int px)
        {
            clip.DecodeCancellation?.Dispose();
            clip.DecodeCancellation = null;
            if (!_clips.TryGetValue(f, out var live) || !ReferenceEquals(live, clip))
            {
                foreach (var b in decoded.Frames) b.Dispose();   // the clip already fell out
                return;
            }
            // A local GIF keeps its reserved slot until despawn, even after a still or empty decode.
            if (decoded.Frames.Count > 0)
            {
                clip.Frames = decoded.Frames;
                clip.Delay = decoded.Delay;
                clip.Image.Source = decoded.Frames[0];
            }
            if (!remote || !f.Animated) return;
            // WPF ChaosGifCascadeOverlay.cs:368-398: poster first; a failed start gives its slot back.
            if (decoded.Frames.Count > 0 && CoreSettings.Current.MotionLevel != MotionLevel.Off)
                clip.Player = FlashClipPlayer.TryStart(clipPath, px, 1,
                    frame => { if (_clips.ContainsKey(f) && CoreSettings.Current.MotionLevel != MotionLevel.Off) { clip.Image.Source = frame; clip.Image.InvalidateVisual(); } },
                    () => Dispatcher.UIThread.Post(() => ReleaseRemote(f, clip)), out _);
            if (clip.Player == null) f.Animated = false;
        }

        private void ReleaseRemote(GifCascade.Faller f, Clip clip)
        {
            if (!_clips.TryGetValue(f, out var live) || !ReferenceEquals(live, clip)) return;
            clip.Player = null;
            f.Animated = false;
            if (clip.Frames is { Count: > 0 }) clip.Image.Source = clip.Frames[0];
        }

        private void OnGone(GifCascade.Faller f)
        {
            if (!_clips.Remove(f, out var c)) return;
            // WPF ChaosGifCascadeOverlay.cs:511-521,555-560 detaches media on removal.
            c.DecodeCancellation?.Cancel();
            ScrolllerCreditChip.Release(c.Image);
            c.Image.Source = null;
            c.Player?.Dispose();
            _canvas.Children.Remove(c.Image);
            if (c.Frames != null) foreach (var b in c.Frames) b.Dispose();
        }

        private void CloseNow()
        {
            _hideGrace.Stop();
            _frames.Stop();
            _cascade.Clear();
            if (ReferenceEquals(_active, this)) _active = null;
            try { Close(); } catch (Exception ex) { Log.Debug("GifCascade close: {E}", ex.Message); }
        }
    }
}
