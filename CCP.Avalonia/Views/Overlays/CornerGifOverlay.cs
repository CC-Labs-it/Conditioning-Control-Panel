using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;   // ScreenList
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.UI;
using Serilog;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    /// <summary>
    /// The standalone corner-GIF overlays (WPF Services/CornerGifService.cs): one click-through,
    /// topmost, no-taskbar window per enabled <see cref="AppSettings.CornerGifOverlays"/> slot (at most
    /// <see cref="CornerGifPlanner.MaxOverlays"/>) on the primary screen, placed by
    /// <see cref="CornerGifPlanner"/>. Seeded as <see cref="CoreCornerGif.RefreshHandler"/>.
    ///
    /// <para>Kept from WPF: per-slot rebuild (a slider edit leaves the other slot's animation alone), the
    /// <see cref="CornerGifPlanner.StaggerMs"/> realization gap, deferral while a display change is in
    /// flight (8 x 250 ms), a generation counter so a teardown cancels a queued realization, and the
    /// #709/#954/#958 restore sentinel. Frames are decoded once, off the UI thread, at the overlay's
    /// pixel size (WPF CornerGifMedia.Attach); a frame tick only swaps the Image source.</para>
    ///
    /// <para>Also the SESSION-scoped overlay (WPF SessionEngine's own corner window) as one more slot,
    /// <see cref="SessionSlot"/>, driven by Core SessionRunner through the
    /// <see cref="CoreCornerGif.SessionShowHandler"/> seam. Standalone slots stand down while it is up
    /// (Core AllowStandaloneCornerGif) and come back on the session's handback. The restore sentinel
    /// stays standalone-only, as WPF's CornerGifService one is.</para>
    /// </summary>
    internal static class CornerGifOverlay
    {
        internal static bool SkipPlatformChecksForTests;
        /// <summary>Tests step frames with <see cref="Advance(int)"/>; the real-time frame timer would tick
        /// whenever the test dispatcher yields (P08).</summary>
        internal static bool ManualFramesForTests;
        internal static TimeProvider Clock = TimeProvider.System;

        private const int SpawnDeferMaxAttempts = 8;
        private const int SpawnRetryMs = 250;

        private sealed class Shown
        {
            public SpiralOverlayWindow Window = null!;
            public List<Bitmap> Frames = new();
            public DispatcherTimer? Timer;
            public int Index;
            public PixelRect Bounds;
        }

        private sealed record Pending(CornerGifOverlaySetting Setting, long DueMs, int Defers);

        private static readonly Dictionary<int, Shown> Windows = new();
        private static readonly Dictionary<int, Pending> Queue = new();
        private static readonly Dictionary<int, int> Seq = new();
        private static readonly HashSet<int> Decoding = new();
        private static long _nextRealizeTick;
        private static bool _sentinelArmed;
        private static Visual? _host;
        private static DispatcherTimer? _pump;
        private static bool _refused;
        private static int _sessionOpacity;
        private static CornerPosition _sessionPosition;

        internal static Task? LastDecode { get; private set; }
        internal static IReadOnlyCollection<int> ShownSlots => Windows.Keys;
        /// <summary>The session's slot: outside the standalone range, never in settings.</summary>
        internal const int SessionSlot = 99;
        private static bool EngineRunning => CoreEngine.IsRunning || App.Sessions?.IsRunning == true;
        private static bool Standalone(int slot) => slot != SessionSlot;

        /// <summary>A STANDALONE slot is up, queued or decoding (WPF CornerGifService.HasActiveOverlays).</summary>
        internal static bool HasActiveOverlays =>
            Windows.Keys.Any(Standalone) || Queue.Keys.Any(Standalone) || Decoding.Any(Standalone);

        /// <summary>WPF SessionEngine.IsSessionCornerGifActive.</summary>
        internal static bool SessionActive =>
            Windows.ContainsKey(SessionSlot) || Queue.ContainsKey(SessionSlot) || Decoding.Contains(SessionSlot);
        /// <summary>WPF CornerGifService.ActiveWindowCount (:71-78), the hang report's cornerGifWindows= line: live
        /// standalone windows plus queued realizations. Plain count reads on the watchdog thread; a stale value
        /// is fine, a lock would not be.</summary>
        internal static string ActiveWindowCount
        {
            get
            {
                try { return Windows.Keys.Count(Standalone) + "+" + Queue.Keys.Count(Standalone) + "pending"; }
                catch { return "(unavailable)"; }
            }
        }

        /// <summary>WPF SessionEngine.DescribeSessionCornerGif (:2202-2207), the hang report's sessionCornerGif= line.</summary>
        internal static string DescribeSessionCornerGif(bool sessionRunning)
            => !sessionRunning ? "(no session)" : _sessionDiag ?? "none";

        /// <summary>Lock-free snapshot behind <see cref="DescribeSessionCornerGif"/>, stamped before Show.</summary>
        private static volatile string? _sessionDiag;

        internal static SpiralOverlayWindow? WindowFor(int slot) => Windows.TryGetValue(slot, out var s) ? s.Window : null;
        internal static int FrameIndexFor(int slot) => Windows.TryGetValue(slot, out var s) ? s.Index : -1;
        internal static string SentinelPath => Path.Combine(CorePaths.UserData, "logs", "cornergif_restore.active");

        private static long NowMs => (long)Clock.GetElapsedTime(0).TotalMilliseconds;

        /// <summary>WPF App.xaml.cs:480: the <see cref="CoreCornerGif"/> surface seam, on the UI thread.</summary>
        internal static void Seed(Func<Visual?> host)
        {
            // Session startup reads StandaloneActive immediately after refreshing on the UI thread.
            CoreCornerGif.RefreshHandler = index => OnUi(() =>
            {
                if (host() is { } h) Refresh(h, index);
            });
            CoreCornerGif.SessionShowHandler = setting => OnUi(() => { if (host() is { } h) ShowSession(h, setting); });
            CoreCornerGif.SessionCloseHandler = handBack => OnUi(() => CloseSession(handBack ? host() : null));
            CoreCornerGif.SessionOpacityHandler = opacity => OnUi(() => SetSessionOpacity(opacity));
            CoreCornerGif.SessionPositionHandler = position => OnUi(() => SetSessionPosition(position));
            CoreCornerGif.StandaloneActiveProvider = () => HasActiveOverlays;
            CoreCornerGif.SpiralOverlayActiveProvider = () => SpiralOverlay.IsShowing;
        }

        private static void OnUi(Action act)
        {
            if (Dispatcher.UIThread.CheckAccess()) act();
            else Dispatcher.UIThread.Post(act);
        }

        /// <summary>The host window closed: forget it, or this static keeps the closed shell alive
        /// (StartEngine refreshes the slots with the shell as host; ShellMemoryTests).</summary>
        internal static void ReleaseHost(Visual host)
        {
            if (ReferenceEquals(_host, host)) _host = null;
        }

        /// <summary>WPF SessionEngine.ShowCornerGif: replaces whatever the session slot shows.</summary>
        internal static void ShowSession(Visual host, CornerGifOverlaySetting setting)
        {
            _host = host;
            _sessionOpacity = Math.Clamp(setting.Opacity, 1, 100);
            _sessionPosition = setting.Position;
            CloseSlot(SessionSlot);
            QueueShow(SessionSlot, setting);
        }

        // WPF SessionEngine.cs:2389: update the existing surface, preserving its animation.
        // A decode in flight uses the latest value when its window is realized.
        private static void SetSessionOpacity(int opacity)
        {
            _sessionOpacity = opacity;
            if (Windows.TryGetValue(SessionSlot, out var shown))
                shown.Window.Spiral.Opacity = Math.Clamp(opacity / 100.0, 0, 1);
        }

        // WPF SessionEngine.cs:2328: move the existing window and preserve the animation.
        private static PixelRect SessionBounds(PixelRect bounds)
        {
            if (_host is not { } host) return bounds;
            var screens = ScreenList.Enumerate(host);
            var screen = screens.FirstOrDefault(s => s.IsPrimary) ?? screens.FirstOrDefault();
            if (screen is null) return bounds;
            var area = screen.Bounds;
            int x = _sessionPosition is CornerPosition.TopRight or CornerPosition.BottomRight ? area.Right - bounds.Width : area.X;
            int y = _sessionPosition is CornerPosition.BottomLeft or CornerPosition.BottomRight ? area.Bottom - bounds.Height : area.Y;
            return new PixelRect(x, y, bounds.Width, bounds.Height);
        }

        private static void SetSessionPosition(CornerPosition position)
        {
            _sessionPosition = position;
            if (Windows.TryGetValue(SessionSlot, out var shown))
            {
                shown.Bounds = SessionBounds(shown.Bounds);
                shown.Window.Position = shown.Bounds.Position;
            }
        }

        /// <summary>WPF SessionEngine.CloseCornerGif: a non-null host is the handback, which
        /// re-realizes the standalone slots that stood down.</summary>
        internal static void CloseSession(Visual? handBackHost)
        {
            CloseSlot(SessionSlot);
            if (handBackHost != null) Refresh(handBackHost);
        }

        /// <summary>WPF RefreshOverlays (index &lt; 0) / RefreshSlot (index &gt;= 0). UI thread.</summary>
        public static void Refresh(Visual host, int index = -1)
        {
            RefreshSlots(host, index);
            // WPF CornerGifService.RefreshOverlays :172: the session side re-resolves when this side changes.
            App.Sessions?.RefreshCornerGifPolicy();
        }

        private static void RefreshSlots(Visual host, int index)
        {
            _host = host;
            var overlays = CoreSettings.Current.CornerGifOverlays;
            if (index < 0)
            {
                foreach (var i in Seq.Keys.Concat(Windows.Keys).Where(Standalone).Distinct().ToList()) CloseSlot(i);
                if (!SessionActive) _nextRealizeTick = 0;   // a fresh queue, as StopAll leaves it
                if (overlays == null) return;
                int queued = 0;
                for (int i = 0; i < overlays.Count; i++)
                {
                    var o = overlays[i];
                    if (o is not { Enabled: true }) continue;
                    if (!CornerGifPlanner.AllowStandaloneCornerGif(o.Enabled, SessionActive, EngineRunning)) continue;
                    if (queued >= CornerGifPlanner.MaxOverlays)
                    {
                        Log.Warning("CornerGif: more than {Max} enabled corner-GIF slots - ignoring the rest", CornerGifPlanner.MaxOverlays);
                        break;
                    }
                    queued++;
                    QueueShow(i, o);
                }
                return;
            }

            CloseSlot(index);
            if (overlays == null || index >= overlays.Count || index >= CornerGifPlanner.MaxOverlays) return;
            if (overlays[index] is { Enabled: true } setting && CornerGifPlanner.AllowStandaloneCornerGif(true, SessionActive, EngineRunning))
                QueueShow(index, setting);
        }

        /// <summary>WPF StopAll: every window closes and every queued realization is cancelled. Panic,
        /// shell exit. The settings are untouched (a panic stops what is on screen, it does not reconfigure).</summary>
        public static void StopAll()
        {
            foreach (var i in Windows.Keys.ToList()) Close(i);
            foreach (var i in Seq.Keys.ToList()) Seq[i]++;
            Queue.Clear();
            Decoding.Clear();
            _pump?.Stop();
            _pump = null;
            _nextRealizeTick = 0;
            SyncSentinel();
        }

        /// <summary>WPF RestoreOnStartup (#709/#954/#958): a surviving sentinel means the last run died
        /// with a corner GIF on screen, so the slots are switched off (and the user told) instead of replayed.</summary>
        public static void RestoreOnStartup(Visual host)
        {
            var overlays = CoreSettings.Current.CornerGifOverlays;
            bool anyEnabled = overlays?.Any(o => o is { Enabled: true }) == true;
            bool survived = File.Exists(SentinelPath);
            if (survived) ClearSentinel();
            if (!anyEnabled) return;
            if (!survived) { Refresh(host); return; }
            foreach (var o in overlays!) if (o != null) o.Enabled = false;
            CoreSettings.Save();
            Log.Warning("CornerGif: the previous run ended with a corner-GIF overlay on screen - all slots force-disabled so this launch can start. Re-enable them from the Spiral card.");
            CoreProgram.Notify(Loc.Get("corner_gif_force_disabled"), "Warning", TimeSpan.FromSeconds(12));
        }

        private static void CloseSlot(int index)
        {
            Seq[index] = Seq.GetValueOrDefault(index) + 1;
            Queue.Remove(index);
            Decoding.Remove(index);
            Close(index);
            SyncSentinel();
        }

        private static void Close(int index)
        {
            if (index == SessionSlot)
            {
                // WPF CloseCornerGif (SessionEngine.cs:2283-2285) clears both on every exit path.
                HangContext.Leave("session.cornerGif");
                _sessionDiag = null;
            }
            if (!Windows.Remove(index, out var s)) return;
            s.Timer?.Stop();
            s.Window.Spiral.Source = null;   // WPF ReleaseAnimator
            try { s.Window.Close(); } catch (Exception ex) { Log.Debug("CornerGif: close failed: {E}", ex.Message); }
            foreach (var f in s.Frames) f.Dispose();
        }

        private static void QueueShow(int index, CornerGifOverlaySetting setting)
        {
            Seq[index] = Seq.GetValueOrDefault(index) + 1;
            // The session's own window is not staggered (WPF SessionEngine.ShowCornerGif shows at once).
            var delay = index == SessionSlot ? 0 : CornerGifPlanner.NextRealizeDelayMs(ref _nextRealizeTick, NowMs);
            Queue[index] = new Pending(setting, NowMs + Math.Max(0, delay), 0);
            SyncSentinel();
            Pump();
        }

        /// <summary>Realizes every queued slot whose time has come and re-arms one timer for the next.
        /// Tests advance <see cref="Clock"/> and call this.</summary>
        internal static void Pump()
        {
            _pump?.Stop();
            _pump = null;
            var now = NowMs;
            foreach (var (index, p) in Queue.ToList())
            {
                if (p.DueMs > now) continue;
                if (DisplayChangeCoordinator.SpawnsSuppressed && p.Defers < SpawnDeferMaxAttempts)
                {
                    Queue[index] = p with { DueMs = now + SpawnRetryMs, Defers = p.Defers + 1 };
                    continue;
                }
                Queue.Remove(index);
                try { Realize(index, p.Setting); }
                catch (Exception ex) { Log.Error(ex, "CornerGif: realize failed for slot {Index}", index); }
            }
            SyncSentinel();
            if (Queue.Count == 0) return;
            var next = Math.Max(1, Queue.Values.Min(p => p.DueMs) - now);
            _pump = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(next) };
            _pump.Tick += (_, _) => Pump();
            _pump.Start();
        }

        /// <summary>WPF ShowOne up to the decode: resolve the art, read its size, place it.</summary>
        private static void Realize(int index, CornerGifOverlaySetting setting)
        {
            if (_host is not { } host) return;
            if (Standalone(index) && !CornerGifPlanner.AllowStandaloneCornerGif(setting.Enabled, SessionActive, EngineRunning)) return;
            if (!SkipPlatformChecksForTests && (_refused || !X11Overlay.IsAvailable || !X11Overlay.IsCompositing))
            {
                Log.Debug("CornerGif: no composited click-through overlay on this platform, so no corner GIF");
                return;
            }
            // The session's art never falls back to the Spiral Library pick (WPF ShowCornerGif).
            var path = CornerGifPlanner.ResolveSourcePath(setting, index == SessionSlot ? null : CoreSettings.Current.SpiralPath)
                       ?? CoreModArt.SpiralOverridePath()
                       ?? Path.Combine(AppContext.BaseDirectory, "Resources", "spiral_corner.gif");
            int srcW, srcH;
            try
            {
                using var codec = SKCodec.Create(path);
                (srcW, srcH) = codec is null ? (0, 0) : (codec.Info.Width, codec.Info.Height);
            }
            catch { (srcW, srcH) = (0, 0); }

            var screens = ScreenList.Enumerate(host);
            var screen = screens.FirstOrDefault(s => s.IsPrimary) ?? screens.FirstOrDefault();
            if (screen is null) return;
            var scale = screen.Scaling > 0 ? screen.Scaling : 1;
            var place = CornerGifPlanner.Place(setting, srcW, srcH,
                screen.Bounds.Width / scale, screen.Bounds.Height / scale,
                index == SessionSlot ? 0 : CornerGifPlanner.CountEarlierSlotsInCorner(CoreSettings.Current.CornerGifOverlays, index, setting.Position));
            if (place is not { } p)
            {
                Log.Warning("CornerGif: unreadable or degenerate GIF {W}x{H} ({Path}) for slot {Index} - skipping overlay", srcW, srcH, CornerGifPlanner.LogWhere(path), index);
                return;
            }
            var bounds = new PixelRect(screen.Bounds.X + (int)Math.Round(p.Left * scale), screen.Bounds.Y + (int)Math.Round(p.Top * scale),
                Math.Max(1, (int)Math.Round(p.Width * scale)), Math.Max(1, (int)Math.Round(p.Height * scale)));

            // WPF SessionEngine.cs:2099-2103: what the session's overlay is, for the hang report. The source is
            // named by kind (built-in, or "file .gif"), never by the user's file name.
            string? sessionDiag = index != SessionSlot ? null : string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "1 window src={0}x{1} draw={2}x{3} at {4} ({5})", srcW, srcH, (int)p.Width, (int)p.Height, _sessionPosition,
                string.Equals(path, Path.Combine(AppContext.BaseDirectory, "Resources", "spiral_corner.gif"), StringComparison.OrdinalIgnoreCase)
                    ? "built-in" : CornerGifPlanner.LogWhere(path));
            var seq = Seq.GetValueOrDefault(index);
            Decoding.Add(index);
            LastDecode = DecodeThenShow(index, seq, path, bounds, p.Opacity, sessionDiag);
        }

        /// <summary>WPF CornerGifMedia.MaxDecodeDimension / MaxDecodeFrames and AnimatedWebp's 24 MB frame budget.</summary>
        internal const int MaxDecodeDimension = 512, MaxDecodeFrames = 48;
        private const long DecodeBudgetBytes = 24L * 1024 * 1024;

        /// <summary>WPF CornerGifMedia.Attach (:162-168): the long edge the frames decode to is the overlay's own
        /// physical size, never under 64 nor over 512 px.</summary>
        internal static int DecodeLongSide(PixelRect bounds) => Math.Clamp(Math.Max(bounds.Width, bounds.Height), 64, MaxDecodeDimension);

        /// <summary>WPF CornerGifMedia.Attach -> AnimatedWebp.DecodeFrames (AnimatedWebp.cs:167-245), for the standalone
        /// slots and the session's overlay alike: at most 48 frames inside 24 MB, strided over the whole loop, played at
        /// the kept frames' average delay times the stride (a GIF with no usable delay, under 20 ms, plays at 100 ms a
        /// frame; the result is held to 20..2000 ms). No more than the first 600 source frames are decoded (WPF
        /// DECODE_CEILING).</summary>
        internal static (List<Bitmap> Frames, TimeSpan Delay) DecodeCorner(string path, PixelRect bounds) =>
            SpiralOverlay.Decode(path, DecodeLongSide(bounds), maxFrames: MaxDecodeFrames, maxMemoryBytes: DecodeBudgetBytes,
                maxDecodedFrames: FlashFrames.DecodeCeiling, averageFrameDelay: true);

        private static async Task DecodeThenShow(int index, int seq, string path, PixelRect bounds, double opacity, string? sessionDiag = null)
        {
            var (frames, delay) = await Task.Run(() => DecodeCorner(path, bounds));
            if (Seq.GetValueOrDefault(index) != seq || frames.Count == 0)
            {
                if (frames.Count == 0) Log.Warning("CornerGif: no frames decoded from {Path}", CornerGifPlanner.LogWhere(path));
                foreach (var f in frames) f.Dispose();
                if (Seq.GetValueOrDefault(index) == seq) { Decoding.Remove(index); SyncSentinel(); }
                return;
            }
            Decoding.Remove(index);
            if (index == SessionSlot) bounds = SessionBounds(bounds);
            var w = new SpiralOverlayWindow();
            w.Spiral.Stretch = global::Avalonia.Media.Stretch.Uniform;
            w.Spiral.Source = frames[0];
            w.Spiral.Opacity = index == SessionSlot ? Math.Clamp(_sessionOpacity / 100.0, 0, 1) : opacity;
            if (!X11Overlay.SetClickThrough(w, true) | !X11Overlay.SetOverrideRedirect(w, bounds) && !SkipPlatformChecksForTests)
            {
                Log.Warning("CornerGif: the platform refused a click-through topmost overlay window, so no corner GIF");
                _refused = true;
                w.Close();
                foreach (var f in frames) f.Dispose();
                SyncSentinel();
                return;
            }
            var shown = new Shown { Window = w, Frames = frames, Bounds = bounds };
            Windows[index] = shown;   // tracked BEFORE Show, so a throwing Show stays reachable (#709)
            // WPF SessionEngine.cs:2094-2108 / CornerGifService.cs:643-646: both stamped BEFORE Show, so a wedge inside
            // it finds the hang report already naming this overlay. The session's mark lasts until its close.
            if (index == SessionSlot)
            {
                _sessionDiag = sessionDiag;
                HangContext.Enter("session.cornerGif");
            }
            try
            {
                using (VideoDiag.UiScope(index == SessionSlot
                           ? "SessionEngine.ShowCornerGif(layered Show)"
                           : $"CornerGifService.ShowOne(slot {index}, layered Show)"))
                using (HangContext.Scope(index == SessionSlot ? "" : $"cornerGif.show[{index}]"))   // "" records nothing
                    w.Show();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "CornerGif: Show failed for slot {Index} - overlay discarded", index);
                Close(index);
                SyncSentinel();
                return;
            }
            if (frames.Count > 1 && !ManualFramesForTests)
            {
                shown.Timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = delay };
                shown.Timer.Tick += (_, _) => Advance(shown);
                shown.Timer.Start();
            }
            SyncSentinel();
            Log.Information("CornerGif: overlay {Index} shown ({Path}, {W}x{H}px, {Opacity:P0})", index, CornerGifPlanner.LogWhere(path), bounds.Width, bounds.Height, opacity);
        }

        /// <summary>One animation frame. Allocation-free.</summary>
        internal static void Advance(int slot) { if (Windows.TryGetValue(slot, out var s)) Advance(s); }

        private static void Advance(Shown s)
        {
            s.Index = (s.Index + 1) % s.Frames.Count;
            s.Window.Spiral.Source = s.Frames[s.Index];
        }

        /// <summary>Armed while an overlay is up or on its way; cleared once none is (WPF SyncSentinel).</summary>
        private static void SyncSentinel()
        {
            bool wanted = HasActiveOverlays;
            if (wanted == _sentinelArmed) return;
            _sentinelArmed = wanted;
            if (!wanted) { ClearSentinel(); return; }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SentinelPath)!);
                File.WriteAllText(SentinelPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            }
            catch { /* a guard that throws is worse than no guard */ }
        }

        private static void ClearSentinel()
        {
            try { if (File.Exists(SentinelPath)) File.Delete(SentinelPath); } catch { }
        }
    }
}
