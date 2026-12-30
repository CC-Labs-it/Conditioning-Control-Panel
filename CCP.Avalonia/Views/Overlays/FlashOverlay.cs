using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;   // ScreenList
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaster;
using ConditioningControlPanel.Services.Flash;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel.Services.Compositor;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    /// <summary>
    /// One burst of flash images, the head half of WPF's <c>FlashService.TriggerFlashOnce()</c>
    /// with default arguments (ConditioningControlPanel/Services/Flash/FlashService.cs:696):
    /// SimultaneousImages pictures from the enabled pool, each on a random targeted monitor,
    /// sized and placed by <see cref="FlashPlacement"/> (the math WPF itself calls), staggered
    /// 300 ms, faded by the Fade/Opacity sliders, living FlashDuration + 1 s.
    ///
    /// <para>Every window is override-redirect and click-through (X11Overlay; on Windows its
    /// Win32Overlay half). Where that is not available - a native Wayland backend, headless -
    /// nothing is shown and it is logged
    /// once: a topmost picture that swallows clicks is worse than no picture.</para>
    ///
    /// <para>The ambient rhythm is Core <c>CoreFlash</c>, which calls this.</para>
    ///
    /// <para>The flash voice marks the bark whisper (PlayFlashVoice), the lucky glow pulses (StartLuckyPulse),
    /// Natasha's favourite rolls in ShowOwned and gaze pop/linger is Platform/GazeFocus. Clickable, gazed, moving and
    /// glowing flashes ride the shared stage in a slot (FlashOverlayWindow.Staged.cs), as WPF's FlashLayer items, and
    /// a Jackpot Remix rides the same show path (FlashOverlay.Remix.cs).</para>
    /// </summary>
    internal static partial class FlashOverlay
    {
        // FlashService.ResolveFlashCap (:75-76): 30 on a shared host (the unified renderer or solid mode), 10 for
        // classic per-flash windows.
        internal const int MaxConcurrent = 30, MaxConcurrentWindows = 10;
        private const int StaggerMs = 300;

        internal sealed class HostedFlash
        {
            internal required Decorator Root { get; init; }
            internal Control Item => Root.Child!;
            internal PixelRect Rect { get; init; }
            internal Window? Stage { get; init; }
            internal bool Unified { get; init; }
            internal required Action Stop { get; init; }
            internal bool IsFadingOut;
        }

        internal static readonly List<(FlashOverlayWindow Window, PixelRect Rect)> Active = new();
        /// <summary>Passive flashes on the shared stage, each with its own lifetime and Stop handle.</summary>
        internal static readonly List<HostedFlash> Hosted = new();
        internal static int OnScreen => Active.Count + Hosted.Count;

        // A native card lives through its exit. Keep it in the window budget and under any
        // video or held round until it actually closes, including after it has left Active.
        internal static readonly HashSet<FlashOverlayWindow> DesktopDrags = new();
        internal static bool AnchorAboveFlashes => !SharedOverlayHost.DeeperOverlayBandActive
            && (CoreEngine.Video?.IsPlaying == true || SharedOverlayHost.Anchors().Count > 0);

        // WPF FlashService.cs:342-375: lift visible non-fading flash windows, then each visible shared stage once
        // for non-fading hosted flashes (skipping unified stages while a mandatory video is playing, #497).
        internal static void RaiseAll(Action<Window> raise)
        {
            var videoPlaying = AnchorAboveFlashes;
            HashSet<Window>? stages = null;
            List<FlashOverlayWindow>? drags = null;
            // A staged flash has no window of its own (WPF UsesLayer): its stage is raised once, never over a video (:364).
            foreach (var (window, _) in Active)
            {
                if (!window.IsVisible || window.IsFadingOut) continue;
                if (!window.Staged)
                {
                    if (!DesktopDrags.Contains(window)) raise(window);
                    else if (!videoPlaying) (drags ??= new()).Add(window);
                }
                else if (!(videoPlaying && CoreSettings.Current.UnifiedOverlayHost) && window.StageWindow is { IsVisible: true } st
                    && (stages ??= new()).Add(st)) raise(st);
            }
            foreach (var h in Hosted)
            {
                if (h.IsFadingOut || (h.Unified && videoPlaying)) continue;
                if (h.Stage is { IsVisible: true } stage && (stages ??= new()).Add(stage)) raise(stage);
            }
            if (drags != null) SeatDrags(drags, raise);   // last: under the stage where it now is
        }

        /// <summary>Seats windows under the effects (tests swap it; headless has no window order).</summary>
        internal static Func<IReadOnlyList<Window>, IReadOnlyList<Window>, bool> StackUnderEffects = X11Overlay.StackGroupUnder;

        /// <summary>What lies over a flash: the layers above CompositorLayers.Flash, each in its own window here.</summary>
        internal static IReadOnlyList<Window> EffectsOverFlashes()
        {
            var over = new List<Window>(SharedOverlayHost.ActivePinnedStages());
            over.AddRange(PinkFilterOverlay.Shown);   // both of its places (PinkTintUnder 35, PinkTint 70) are over a flash (30)
            over.AddRange(SpiralOverlay.Shown);
            // With "Keep pictures clear" the drain belongs under the pictures (BrainDrainOverlay.SinkKeepClear).
            if (!CoreSettings.Current.BrainDrainKeepPicturesClear) over.AddRange(BrainDrainOverlay.Active);
            foreach (var slot in CornerGifOverlay.ShownSlots) if (CornerGifOverlay.WindowFor(slot) is { } gif) over.Add(gif);
            return over;
        }

        /// <summary>A draggable flash has a window of its own where a picture on the stage is a layer under the spiral and
        /// the pink filter. Raising that window with the rest put it over the filter, until the next pass raised the
        /// filter over it for a few frames, every five seconds (ccp-bugs #2012, #2034). It keeps the layer's place:
        /// directly under the lowest effect. With no effect up it is raised as before.</summary>
        internal static void SeatDrags(IReadOnlyList<Window> drags, Action<Window> raise)
        {
            if (drags.Count == 0 || StackUnderEffects(drags, EffectsOverFlashes())) return;
            foreach (var w in drags) raise(w);
        }

        // ---- Clickable flashes on the stage: their rects join the stage's input (WPF's layer hook, FlashService.cs:2648) ----

        private static readonly object StageInputOwner = new();
        private static readonly Dictionary<Window, (PixelRect[] Rects, int Count)> StageInputBuf = new();
        private static readonly List<Window> StageInputGone = new();
        private static DispatcherTimer? _stageInputPump;

        /// <summary>True while the stage-input pump runs (a clickable flash is on a stage).</summary>
        internal static bool StageInputPumping => _stageInputPump != null;

        /// <summary>Send every stage the rects of its clickable flashes (their live, moved rects; a card's picture box),
        /// joined with the bubble field's by <see cref="SharedOverlayHost.SetInputRects"/>. A 30 Hz pump keeps the rects on
        /// moving flashes (and, on Windows, polls the cursor) while any clickable flash is staged, and stops with the last.</summary>
        internal static void RefreshStageInput()
        {
            foreach (var key in StageInputBuf.Keys) StageInputGone.Add(key);
            foreach (var key in StageInputGone) StageInputBuf[key] = (StageInputBuf[key].Rects, 0);
            StageInputGone.Clear();
            var any = false;
            foreach (var (w, r) in Active)
            {
                if (w.StageWindow is not { } sw || w.StageInputRect(r) is not { } rect) continue;
                var (buf, n) = StageInputBuf.TryGetValue(sw, out var had) ? had : (new PixelRect[8], 0);
                if (n == buf.Length) Array.Resize(ref buf, buf.Length * 2);
                buf[n++] = rect;
                StageInputBuf[sw] = (buf, n);
                any = true;
            }
            foreach (var (sw, (buf, n)) in StageInputBuf)
            {
                SharedOverlayHost.SetInputRects(sw, StageInputOwner, buf, n);
                if (n == 0) StageInputGone.Add(sw);
            }
            foreach (var sw in StageInputGone) StageInputBuf.Remove(sw);
            StageInputGone.Clear();
            if (any && _stageInputPump == null)
            {
                _stageInputPump = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Input, (_, _) => RefreshStageInput());
                _stageInputPump.Start();
            }
            else if (!any && _stageInputPump != null) { _stageInputPump.Stop(); _stageInputPump = null; }
        }
        internal static Random Rng = new();
        // #627: one shuffled walk of the folder (WPF FlashService DiskBag), so every image comes up
        // before any repeats. Not thread-safe: LoadPictures draws under the bag's own lock.
        internal static readonly ShuffleBag<string> DiskBag = new(p => p, Rng);

        /// <summary>WPF FlashService _packImageList + PackBag + _tempPackFiles (:173-191).</summary>
        internal static readonly ConditioningControlPanel.Services.PackMediaPool PackImages =
            new(ConditioningControlPanel.Services.ContentPackStore.ImageType);
        // WPF FlashService.cs:1674: notify at display, after loading and the pre-display wait.
        internal static event Action? Displayed;
        internal static event Action? AboutToDisplay;
        internal static bool Announce(int generation)
        {
            if (_closed || generation != Volatile.Read(ref _generation)) return false;
            AboutToDisplay?.Invoke();
            return true;
        }
        /// <summary>WPF FlashService.LastDisplayedImagePaths.Count for the latest Displayed batch.</summary>
        internal static int LastDisplayedCount { get; private set; } = 1;
        internal static event Action? Clicked;
        internal static Action<Action, TimeSpan> After = (then, delay) => DispatcherTimer.RunOnce(then, delay);
        // Test seam: headless has no click-through overlays, so the burst would stop before loading.
        internal static Func<bool> OverlaysAvailable = () => X11Overlay.IsAvailable;
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> WarnedDecodePaths = new(StringComparer.OrdinalIgnoreCase);
        private static bool _busy, _warnedUnavailable, _warnedEmpty, _closed;
        private static readonly object BurstGate = new();
        private static int _generation;
        private static CancellationTokenSource _generationCts = new();
        private static CancellationTokenSource? _burstOwner;
        private static int _voiceAttempted;

        /// <summary>Bumped by every CloseAll; a burst scheduled under an older one never spawns.</summary>
        internal static int Generation => _generation;
        internal static CancellationToken CurrentGenerationToken() { lock (BurstGate) return _generationCts.Token; }

        /// <summary>A burst is still spawning (WPF <c>_isBusy</c>); the ambient tick skips.</summary>
        public static bool IsBusy { get { lock (BurstGate) return _busy; } }
        internal static int BeginBurst() { lock (BurstGate) { _busy = true; Volatile.Write(ref _voiceAttempted, 0); return _generation; } }
        internal static void FinishBurst(int generation) => FinishOwnedBurst(generation, null);
        private static void FinishOwnedBurst(int generation, CancellationTokenSource? owner)
        {
            lock (BurstGate)
                if (generation == _generation && ReferenceEquals(_burstOwner, owner)) { _busy = false; _burstOwner = null; }
        }

        /// <summary>Fire one burst. Any attached visual works as <paramref name="host"/>; it only
        /// reaches <c>Screens</c>. Like WPF's _isBusy, a second press is ignored from the click
        /// until the burst's last flash has spawned. The overrides are WPF TriggerFlashOnce's
        /// (amount, duration ms, size %); null keeps the user's setting.</summary>
        public static void TriggerOnce(Visual host, int? amount = null, int? durationMs = null, int? size = null, bool ambient = false, bool suppressHaptic = false)
            => TriggerOwned(host, amount, durationMs, size, ambient, null, suppressHaptic);

        internal static async void TriggerOwned(Visual host, int? amount, int? durationMs, int? size, bool ambient, CancellationTokenSource? owner, bool suppressHaptic = false, Delivered? delivery = null, BurstLook? look = null)
        {
            if (owner?.IsCancellationRequested == true) { Log.Debug("Flash burst skipped: owner cancelled"); return; }
            if (IsBusy) { Log.Information("Flash burst skipped: previous burst busy"); return; }
            if (Services.UI.DisplayChangeCoordinator.SpawnsSuppressed) { Log.Debug("Flash burst skipped: display change"); return; }
            if (!OverlaysAvailable())
            {
                if (!_warnedUnavailable) Log.Warning("Flash: this platform cannot show click-through overlays, so flashes are skipped");
                _warnedUnavailable = true;
                return;
            }

            var screens = ScreenList.Enumerate(host);
            if (screens.Count == 0) { Log.Debug("Flash burst skipped: no screens"); return; }
            // WPF FlashService.cs:843-847: the bubble's monitor, or no flash.
            var leadScreen = delivery is { } at ? screens.FirstOrDefault(x => x.Bounds.Contains(new PixelPoint((int)at.X, (int)at.Y))) : null;
            if (delivery != null && leadScreen == null) { Log.Debug("Flash burst skipped: bubble off screen"); return; }
            var generation = BeginBurst();
            lock (BurstGate) _burstOwner = owner;
            var scheduled = false;
            try
            {
                var s = CoreSettings.Current;
                if (delivery == null && await TryShowRemix(s, screens, durationMs, ambient && amount == null, generation, suppressHaptic, owner)) return;
                if (generation != _generation || _closed || owner?.IsCancellationRequested == true) return;
                var primary = Math.Max(0, screens.ToList().FindIndex(x => x.IsPrimary));
                var targets = PinkFilterOverlay.ResolveScreenIndices(Services.UI.MonitorTarget.FollowGlobal, s.GlobalTargetMonitor, s.DualMonitorEnabled, screens.Count, primary);
                var occupied = Active.Select(a => a.Rect).Concat(Hosted.Select(h => h.Rect)).ToList();
                RemoteFlashSource.EnsurePrefetch();
                var burstCount = BurstCount(amount, s, Rng);
                if (delivery != null) burstCount = Math.Clamp(burstCount, 1, 20);   // WPF FlashService.cs:856: the lead plus the rest
                // Test seam: a replaced loader both selects and decodes. A bubble's picture always decodes its own face.
                var customLoad = delivery == null && !ReferenceEquals(LoadPicturesAsync, DefaultLoadPicturesAsync);
                var selection = customLoad || delivery != null ? default : await Task.Run(() => look != null ? (Files: new List<string>(), Picks: DistinctPicks(burstCount, s)) : SelectPictures(burstCount, s));
                if (generation != _generation || _closed || owner?.IsCancellationRequested == true) return;
                if (delivery == null && !customLoad && (selection.Picks.Count == 0 || targets.Length == 0))
                {
                    if (!_warnedEmpty) Log.Warning("Flash: no images found in {Path}", ImagesPath());
                    _warnedEmpty = true;
                    // Outside the warn-once flag: the offer keeps its own once-per-launch budget (WPF FlashService.cs:971).
                    Platform.RemoteMediaOffer.Offer("flashes");
                    Windows.EmiDesk.EmiOffers.AnnounceEmptyLibrary();
                    return;
                }

                var flashes = new List<(Bitmap Bitmap, PixelRect Rect, string Path, Screen Screen)>();
                async Task<bool> Decode()
                {
                    if (customLoad) flashes = await LoadPicturesAsync(burstCount, screens, targets, s, occupied, size);
                    else
                    {
                        var decodeMax = ComputeDecodeMaxDim(s);
                        var genToken = CurrentGenerationToken();
                        using var linked = owner != null ? CancellationTokenSource.CreateLinkedTokenSource(genToken, owner.Token) : null;
                        flashes = await LoadPicturesOffThreadAsync(burstCount, screens, targets, s, occupied, size, decodeMax,
                            linked?.Token ?? genToken, selection.Files, selection.Picks, delivery == null ? null : (delivery, leadScreen!),
                            fixedPool: look != null, peripheral: look?.Peripheral == true);
                    }
                    return flashes.Count > 0;
                }
                var timing = new BurstLifetime(s, ambient, durationMs);
                Action<double> durationChanged = seconds => Dispatcher.UIThread.Post(() =>
                {
                    if (!_closed && generation == _generation && owner?.IsCancellationRequested != true) timing.Report(seconds);
                });
                if (delivery != null)
                {
                    // WPF LoadAndShowSpecificImage (FlashService.cs:822-874) decodes, then calls ShowImages at once:
                    // no pre-announce lead. A face that fails to load gets no substitute and no empty-pool notice.
                    if (!await Decode()) return;
                    if (_closed || generation != _generation || owner?.IsCancellationRequested == true) { foreach (var f in flashes) Drop(f.Bitmap); return; }
                    await PlayFlashVoice(s, null, generation, durationChanged, owner);
                }
                else
                {
                    // WPF FlashService.cs:955,993-1019: select, announce, wait, then decode.
                    if (!Announce(generation)) return;
                    await VoiceAfterLead(s, generation, durationChanged: durationChanged, owner: owner, prepare: Decode);
                }
                if (_closed || generation != _generation || owner?.IsCancellationRequested == true) { foreach (var f in flashes) Drop(f.Bitmap); return; }
                if (flashes.Count == 0) { Log.Information("Flash burst skipped: no pictures decoded"); return; }
                var clickable = s.FlashClickable;
                var lifetime = timing.Current;
                var fade = TimeSpan.FromSeconds(s.FadeDuration * FlashPlacement.FadeSecondsPerPercent);
                // WPF FlashService.cs:1616-1617: an authored burst names its own stagger and peak alpha.
                var alpha = Math.Clamp(look?.Opacity ?? s.FlashOpacity / 100.0, 0, 1);

                // WPF waits 1 s after FlashAboutToDisplay so the avatar's line lands first, then
                // staggers 300 ms per image.
                ScheduleOwned(flashes, 0, look is { } authored ? Math.Max(0, authored.StaggerMs) : StaggerMs, generation, alpha, fade, lifetime, clickable, ambient, hydraGeneration: 0,
                    done: () => FinishOwnedBurst(generation, owner), inheritMotion: look?.Peripheral == true ? FlashMotionStyle.Still : null, timing: timing, owner: owner, suppressHaptic: suppressHaptic, delivery: delivery, look: look);
                scheduled = true;
            }
            catch (Exception ex) { Log.Error(ex, "Flash: burst failed"); }
            finally { if (!scheduled) FinishOwnedBurst(generation, owner); }
        }
        internal static TimeSpan VoiceLifetime(AppSettings s, bool ambient, int? durationMs, double? voiceSeconds) =>
            Lifetime(s, ambient, voiceSeconds is > 0 ? (int)(voiceSeconds.Value * 1000) : durationMs);
        internal sealed class BurstLifetime
        {
            private readonly AppSettings _settings;
            private readonly bool _ambient;
            private readonly int? _durationMs;
            private readonly List<Action<TimeSpan>> _active = new();
            internal TimeSpan Current { get; private set; }
            internal BurstLifetime(AppSettings settings, bool ambient, int? durationMs)
            {
                _settings = settings; _ambient = ambient; _durationMs = durationMs;
                Current = VoiceLifetime(settings, ambient, durationMs, null);
            }
            internal void Track(Action<TimeSpan> update) => _active.Add(update);
            internal void Report(double seconds)
            {
                Current = VoiceLifetime(_settings, _ambient, _durationMs, seconds);
                foreach (var update in _active) update(Current);
            }
        }

        // WPF FlashService.GetNextSound/BuildVoiceLinePool (4410-4465): enabled library
        // files plus recursively scanned active-mod files, deduplicated by filename.
        private sealed record VoiceScan(List<string> Catalogue, string[] Custom, List<string> Recursive);

        // Only paths cross to the worker. Migration, saving and the live muted/removed sets stay on the UI thread.
        private static VoiceScan ScanVoices((string Absolute, string? Relative) folder, string[] custom)
        {
            var catalogue = CompanionVoiceLines.GetFiles(folder);
            var recursive = new List<string>();
            try
            {
                if (Directory.Exists(folder.Absolute))
                    foreach (var path in Directory.EnumerateFiles(folder.Absolute, "*", SearchOption.AllDirectories))
                    {
                        var ext = Path.GetExtension(path);
                        if (ext.Equals(".mp3", StringComparison.OrdinalIgnoreCase) || ext.Equals(".wav", StringComparison.OrdinalIgnoreCase)
                            || ext.Equals(".ogg", StringComparison.OrdinalIgnoreCase)) recursive.Add(path);
                    }
            }
            catch (Exception ex) { Log.Debug("Flash: voice scan failed: {Error}", ex.Message); }
            return new VoiceScan(catalogue, custom.Where(File.Exists).ToArray(), recursive);
        }

        internal static List<string> VoicePool(AppSettings s) =>
            VoicePool(s, ScanVoices(CompanionVoiceLines.ResolveFolder(), CompanionVoiceLines.CustomVoicePaths(s).ToArray()));

        private static List<string> VoicePool(AppSettings s, VoiceScan scan)
        {
            var files = CompanionVoiceLines.GetRows(s, scan.Catalogue).Where(row => row.IsEnabled)
                .Select(row => row.AudioFilePath!).ToList();
            var allowedCustom = CompanionVoiceLines.CustomVoicePaths(s).ToHashSet(StringComparer.Ordinal);
            files.AddRange(scan.Custom.Where(allowedCustom.Contains));
            var seen = new HashSet<string>(files.Select(Path.GetFileName)!, StringComparer.OrdinalIgnoreCase);
            foreach (var path in scan.Recursive)
            {
                if (!seen.Add(Path.GetFileName(path))) continue;
                var id = CompanionPhraseIds.VoiceLineId(path);
                if (!s.DisabledPhraseIds.Contains(id) && !s.RemovedPhraseIds.Contains(id)) files.Add(path);
            }
            return files;
        }

        private static readonly Queue<string> VoiceQueue = new();
        private static Action? _stopFlashVoice;
        private static CancellationTokenSource? _voiceOwner;
        private static object? _voiceStarting;
        internal static bool VoiceStarting => Volatile.Read(ref _voiceStarting) != null;
        internal static Func<Task> VoiceLead = () => Task.Delay(1000);
        internal static TimeProvider VoiceClock = TimeProvider.System;
        internal static Action<int, Action> AfterVoice = (ms, action) => _ = Task.Delay(ms).ContinueWith(_ => action());
        internal static string? NextVoice(AppSettings s) => NextVoice(VoicePool(s));

        private static string? NextVoice(List<string> enabled)
        {
            var allowed = new HashSet<string>(enabled, StringComparer.OrdinalIgnoreCase);
            lock (VoiceQueue)
            {
                while (VoiceQueue.Count > 0 && !allowed.Contains(VoiceQueue.Peek())) VoiceQueue.Dequeue();
                if (VoiceQueue.Count == 0)
                    foreach (var file in enabled.OrderBy(_ => Rng.Next())) VoiceQueue.Enqueue(file);
                return VoiceQueue.Count == 0 ? null : VoiceQueue.Dequeue();
            }
        }
        internal static async Task<double?> VoiceAfterLead(AppSettings s, int generation, string? path = null,
            Action<double>? durationChanged = null, CancellationTokenSource? owner = null, Func<Task<bool>>? prepare = null)
        {
            await VoiceLead();
            if (generation != Volatile.Read(ref _generation) || _closed || owner?.IsCancellationRequested == true) return null;
            if (prepare != null && !await prepare()) return null;
            return generation == Volatile.Read(ref _generation) && !_closed && owner?.IsCancellationRequested != true
                ? await PlayFlashVoice(s, path, generation, durationChanged, owner) : null;
        }

        /// <summary>WPF ShowImages/PlaySound: one voice per burst, respect voice mutes, use the
        /// clip length for images, and return the generation-guarded duck 1.5 s after its duration.</summary>
        internal static async Task<double?> PlayFlashVoice(AppSettings s, string? path = null, int? generation = null, Action<double>? durationChanged = null, CancellationTokenSource? owner = null)
        {
            if (path == null)
            {
                if (!s.FlashAudioEnabled || s.MasterVolume <= 0 || s.AvatarMuted || s.CompanionVoiceLinesMuted) return null;
                var folder = CompanionVoiceLines.ResolveFolder();
                var mod = CoreMods.ActiveModId;
                var custom = CompanionVoiceLines.CustomVoicePaths(s).ToArray();
                var scan = await Task.Run(() => ScanVoices(folder, custom));
                if ((generation.HasValue && (generation.Value != Volatile.Read(ref _generation) || _closed))
                    || owner?.IsCancellationRequested == true || mod != CoreMods.ActiveModId
                    || folder != CompanionVoiceLines.ResolveFolder()) return null;
                path = NextVoice(VoicePool(s, scan));
            }
            if (!s.FlashAudioEnabled || s.MasterVolume <= 0 || s.AvatarMuted || s.CompanionVoiceLinesMuted
                || string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            if ((generation.HasValue && generation.Value != Volatile.Read(ref _generation)) || !s.FlashAudioEnabled
                || s.MasterVolume <= 0 || s.AvatarMuted || s.CompanionVoiceLinesMuted) return null;
            var gain = CompanionVoiceGain.ApplyLevel(Math.Max(0.05f, (float)Math.Pow(s.MasterVolume / 100f, 1.5))
                * CompanionVoiceGain.BarkTrim, s.CompanionVoiceLevel);
            var started = new TaskCompletionSource<double?>(TaskCreationOptions.RunContinuationsAsynchronously);
            long startedAt = -1;
            var pending = new object();
            Interlocked.Exchange(ref _stopFlashVoice, null)?.Invoke();
            _voiceOwner = owner;
            Interlocked.Exchange(ref _voiceStarting, pending);
            void ClearPending() => Interlocked.CompareExchange(ref _voiceStarting, null, pending);
            var sync = new object();
            double? latest = null;
            bool didStart = false, ended = false, duckReleased = false;
            int endedFlag = 0;
            IDisposable? duckLease = null;
            int duckVersion = 0, cancelled = 0;
            void ScheduleUnduck(double seconds)
            {
                if (duckReleased) return;
                var version = ++duckVersion;
                AfterVoice((int)(seconds * 1000) + 1500, () =>
                {
                    lock (sync)
                    {
                        if (version == duckVersion && !duckReleased)
                        {
                            duckReleased = true;
                            duckLease?.Dispose();
                            duckLease = null;
                        }
                    }
                });
            }
            // WPF marks the burst before PlaySound, even if output fails.
            Volatile.Write(ref _voiceAttempted, 1);
            var stop = CoreAudio.PlayStoppable(path, gain, "flash-voice", reported =>
            {
                lock (sync)
                {
                    if (ended || Volatile.Read(ref cancelled) != 0 || (generation.HasValue && generation.Value != Volatile.Read(ref _generation))) return;
                    didStart = true;
                    var stamp = VoiceClock.GetTimestamp();
                    var first = Interlocked.CompareExchange(ref startedAt, stamp, -1);
                    var elapsed = first < 0 ? 0 : Math.Max(0, VoiceClock.GetElapsedTime(first, stamp).TotalSeconds);
                    if (reported > TimeSpan.Zero) latest = Math.Max(0.001, reported.TotalSeconds - elapsed);
                    var firstReport = started.TrySetResult(latest);
                    if (latest.HasValue) ClearPending();
                    if (!firstReport && latest.HasValue && duckLease != null) ScheduleUnduck(latest.Value);
                    if (latest.HasValue)
                    {
                        Platform.BarkHead.Engine?.MarkWhisperAudio(latest.Value);
                        if (reported > TimeSpan.Zero) durationChanged?.Invoke(reported.TotalSeconds);
                    }
                }
            }, () =>
            {
                lock (sync)
                {
                    ended = true;
                    Volatile.Write(ref endedFlag, 1);
                    started.TrySetResult(null); ClearPending();
                    if (duckLease != null) ScheduleUnduck(0);
                }
            });
            Action cancel = () =>
            {
                if (Interlocked.Exchange(ref cancelled, 1) != 0) return;
                started.TrySetResult(null); ClearPending(); stop();
            };
            _stopFlashVoice = cancel;
            if ((generation.HasValue && generation.Value != Volatile.Read(ref _generation)) || owner?.IsCancellationRequested == true) cancel();
            var length = await started.Task;
            if (generation.HasValue && generation.Value != Volatile.Read(ref _generation))
            {
                if (ReferenceEquals(Interlocked.CompareExchange(ref _stopFlashVoice, null, cancel), cancel)) cancel();
                return null;
            }
            lock (sync)
            {
                if (didStart && !ended && Volatile.Read(ref cancelled) == 0 && (!generation.HasValue || generation.Value == Volatile.Read(ref _generation)) && s.AudioDuckingEnabled)
                {
                    duckLease = CoreAudio.AcquireDuck(s.DuckingLevel, isAlive: () => Volatile.Read(ref endedFlag) == 0);
                    if (latest.HasValue) ScheduleUnduck(latest.Value);
                }
            }
            if (didStart) FlashVoiceText(Path.GetFileNameWithoutExtension(path));
            return length;
        }

        /// <summary>WPF FlashAudioPlaying: the tube's speech bubble shows the clip's line (tests swap it).</summary>
        internal static Action<string> FlashVoiceText = text => Views.AvatarTube.AvatarTubeWindow.Live?.ShowFlashVoice(text);

        /// <summary>Spawn each placed picture on its own dispatcher timer: Task.Delay continuations
        /// were measured landing 1.7 s late here (thread-pool timer), dispatcher timers stayed on time.
        /// A spawn the platform refuses stops the rest; CloseAll (a newer generation) drops them.</summary>
        internal static void Schedule(List<(Bitmap Bitmap, PixelRect Rect, string Path, Screen Screen)> flashes, int firstMs, int staggerMs,
            int generation, double alpha, TimeSpan fade, TimeSpan lifetime, bool clickable, bool ambient, int hydraGeneration, Action? done,
            FlashMotionStyle? inheritMotion = null, BurstLifetime? timing = null, bool suppressHaptic = false)
        {
            ScheduleOwned(flashes, firstMs, staggerMs, generation, alpha, fade, lifetime, clickable, ambient,
                hydraGeneration, done, inheritMotion, timing, null, suppressHaptic);
        }

        private static void ScheduleOwned(List<(Bitmap Bitmap, PixelRect Rect, string Path, Screen Screen)> flashes, int firstMs, int staggerMs,
            int generation, double alpha, TimeSpan fade, TimeSpan lifetime, bool clickable, bool ambient, int hydraGeneration, Action? done,
            FlashMotionStyle? inheritMotion, BurstLifetime? timing, CancellationTokenSource? owner, bool suppressHaptic = false, Delivered? delivery = null, BurstLook? look = null)
        {
            // WPF FlashService.cs:1674: FlashDisplayed once per batch, right after its spawns are queued.
            if (flashes.Count > 0) Platform.BarkHead.Engine?.Raise("FlashDisplayed");
            if (flashes.Count > 0)   // WPF RemoteControlService.Screen.cs:117-120: online when any picture came from Scrolller
                ConditioningControlPanel.Services.Remote.RemoteScreenFeed.Flash(IsRemoteLead(delivery) || flashes.Any(f => ConditioningControlPanel.Services.Fyp.Online.ScrolllerCreditRules.IsScrolllerMedia(f.Path)));
            var refused = false;
            var notified = false; // WPF FlashService.cs:1674: one display event per burst.
            for (var i = 0; i < flashes.Count; i++)
            {
                var (bmp, rect, path, screen) = flashes[i];
                var last = i == flashes.Count - 1;
                var lead = i == 0 ? delivery : null;
                var index = i;
                After(() =>
                {
                    try
                    {
                        // WPF FlashService.cs:1705-1711 reads the current cap at each spawn.
                        if (refused || _closed || generation != _generation || owner?.IsCancellationRequested == true || OnScreen >= Cap(CoreSettings.Current, ambient)) { Drop(bmp); return; }
                        refused = !ShowOwned(bmp, rect, path, screen, alpha, fade, timing?.Current ?? lifetime, clickable, ambient, hydraGeneration, inheritMotion, !notified, timing, owner, suppressHaptic, flashes.Count, lead, look, index);
                        notified |= !refused;
                    }
                    catch (Exception ex) { refused = true; Log.Error(ex, "Flash: spawn failed"); }
                    finally { if (last && generation == _generation) done?.Invoke(); }
                }, TimeSpan.FromMilliseconds(firstMs + i * staggerMs));
            }
        }

        /// <summary>Desktop idle seconds for Natasha's roll (WPF ActivityTracker.GetIdleSeconds, read fresh at the
        /// roll, FlashService.cs:1880; Wayland has no synchronous read and falls back to the cached one; tests swap it).</summary>
        internal static Func<int> IdleSeconds = () => Platform.DesktopIdle.FreshReader() ?? Platform.DesktopIdle.LastSeconds();

        /// <summary>One flash on screen plus what WPF SpawnFlashWindow pays for it: the lucky roll
        /// before the show (FlashService.cs:1851) and its glow (1881-1967).</summary>
        internal static bool Show(Bitmap bmp, PixelRect rect, string path, Screen screen, double alpha, TimeSpan fade,
            TimeSpan lifetime, bool clickable, bool ambient, int hydraGeneration, FlashMotionStyle? inheritMotion = null, bool notify = true, BurstLifetime? timing = null, bool suppressHaptic = false)
        {
            return ShowOwned(bmp, rect, path, screen, alpha, fade, lifetime, clickable, ambient, hydraGeneration, inheritMotion, notify, timing, null, suppressHaptic);
        }

        private static bool ShowOwned(Bitmap bmp, PixelRect rect, string path, Screen screen, double alpha, TimeSpan fade,
            TimeSpan lifetime, bool clickable, bool ambient, int hydraGeneration, FlashMotionStyle? inheritMotion, bool notify, BurstLifetime? timing, CancellationTokenSource? owner, bool suppressHaptic, int batchCount = 1, Delivered? delivery = null, BurstLook? look = null, int index = 0)
        {
            var generation = Volatile.Read(ref _generation);
            var preview = look?.PreviewV2 == true;
            var s = CoreSettings.Current;
            if (OnScreen >= Cap(s, ambient)) { Drop(bmp); return false; }
            // A Jackpot Remix is one flash shown once per targeted monitor (WPF TryShowRemixAsync :1098-1108): every
            // copy after the first is a mirror, which never rolls lucky or Natasha and pays nothing (:1874, :1884, :2211).
            RemixFrames.TryGetValue(bmp, out var remix);
            var mirror = remix != null && index > 0;
            var multiplier = FlashFxRules.RollLucky(SkillTreeRules.HasSkill(s, FlashFxRules.LuckySkillId), hydraGeneration, remixMirror: mirror, Rng);
            if (multiplier > 1) LuckyProc(App.Mods?.GetLuckyFlashLabel() ?? ConditioningControlPanel.Localization.Loc.Get("skill_lucky_flash"), multiplier);
            var isClickable = MouseClickable(s, clickable || preview);   // WPF FlashService.cs:1788: a v2 preview always takes the mouse
            // WPF FlashService.cs:1878-1890: about 1 in 10 clickable flashes turns red when ChasterFlashDodge is on and Natasha can be booked.
            // Never a v2 preview, a remix mirror or a picture a bubble delivered (:1884-1885).
            var natasha = hydraGeneration == 0 && !preview && !mirror && delivery == null
                && NatashasFavourite.FlashMayRoll(s.ChasterFlashDodge, isClickable, IdleSeconds())
                && ChasterHead.Service?.CanBook(NatashasFavourite.EventId) == true
                && NatashasFavourite.Roll(Rng);
            // Perk effects Off (WPF 7.2.3 FlashService :1895): no lucky gold, no Sparkle Boost pink; XP is paid either way.
            var perkFx = PerkEffectsRules.ShowsVisuals(s.PerkEffects);
            var glow = FlashFxRules.ResolveGlow(s.FlashGlowEnabled, ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.CurrentTier,
                multiplier > 1 && perkFx, perkFx ? SkillTreeRules.GetSparkleBoostTier(s) : 0, natasha);
            // An owned burst (Deeper one-shot) stays a window so StopOwned can close it; hosted items carry no owner.
            // A lit Whirlpool drags every still flash (FlashOverlay.Stage rides the windows): those stay windows too.
            // A picture flying out of its bubble moves its window, so it never rides the shared stage.
            // A remix's copies share one decode, which only windows know how to release.
            if (owner == null && delivery == null && look == null && remix == null && !PoolOn() && CanHost(s, clickable, glow.HasGlow, inheritMotion, path, GazeFocus.Instance.IsActive) && !GifFrames.TryGetValue(bmp, out _) && !ClipPaths.TryGetValue(bmp, out _)
                && ShowHosted(bmp, rect, screen, lifetime, timing))
            {
                if (!suppressHaptic)
                {
                    ApplyLuminance(bmp, path, lifetime);
                    _ = CoreHaptics.Service?.FlashDecayVibeAsync();
                }
                if (notify) { LastDisplayedCount = Math.Max(1, batchCount); Displayed?.Invoke(); }
                Paid(path, s, hydraGeneration, multiplier);
                return true;
            }
            var w = new FlashOverlayWindow(bmp, path, ownsPicture: remix == null, scrolller: IsRemoteLead(delivery))
            {
                HydraGeneration = hydraGeneration, Ambient = ambient, Lifetime = lifetime, FlashOwner = owner,
                SpawnedAt = Clock.GetTimestamp(), SpawnScreen = screen, InheritMotion = inheritMotion, Delivery = delivery,
                IsNatasha = natasha, PreviewV2 = preview, IsRemix = remix != null,
            };
            // WPF FlashService.cs:1774-1776 + heartbeat :3328-3340: an animated flash plays at the GIF speed slider.
            if (remix != null)
            {
                w.Closed += (_, _) => remix.Release();
                w.Animate(remix.Frames, GifFrameDelay(remix.Delay, s.FlashGifSpeedMultiplier), ownsFrames: false);
            }
            else if (GifFrames.TryGetValue(bmp, out var gif))
            {
                GifFrames.Remove(bmp);
                w.Animate(gif.Frames, GifFrameDelay(gif.Delay, s.FlashGifSpeedMultiplier));
            }
            if (!Spawn(w, rect, screen.Bounds, screen.Scaling, glow, alpha, fade, lifetime, isClickable)) return false;
            if (w.IsNatasha) StartNatashaDodge(w, generation); // WPF FlashService.cs:2171
            StartClip(w, bmp, ClipPaths.TryGetValue(bmp, out var clip) ? clip.Path : null, rect.Width, s.FlashGifSpeedMultiplier);
            if (!suppressHaptic)
            {
                ApplyLuminance(bmp, path, lifetime);
                _ = CoreHaptics.Service?.FlashDecayVibeAsync(); // WPF FlashService.cs:2143-2155
            }
            timing?.Track(w.SetVoiceLifetime);
            if (notify) { LastDisplayedCount = Math.Max(1, batchCount); Displayed?.Invoke(); }
            Paid(path, s, hydraGeneration, multiplier, mirror);
            return true;
        }

        /// <summary>WPF FlashService.cs:2171,3176-3200: when the 4 s ring empties, book +5:00 at the
        /// flash's physical-px centre unless popped, flung, fading, or cleared by stop/panic.</summary>
        private static void StartNatashaDodge(FlashOverlayWindow w, int generation)
        {
            var remainingMs = Math.Max(1, Clock.GetElapsedTime(Clock.GetTimestamp(), w.NatashaDodgeUntil).TotalMilliseconds);
            IDisposable? timer = null;
            w.Closed += (_, _) => { timer?.Dispose(); timer = null; };
            timer = HostedTimer(() =>
            {
                timer = null;
                try
                {
                    w.HideDodgeRing();
                    var index = Active.FindIndex(e => e.Window == w);
                    var up = !_closed && generation == Volatile.Read(ref _generation)
                        && w.FlashOwner?.IsCancellationRequested != true
                        && index >= 0 && !w.IsFadingOut;
                    if (!NatashasFavourite.DodgeBooks(up, w.NatashaDodged)) return;
                    var r = Active[index].Rect;
                    // Unprompted: the player did nothing, so Circe does not say they popped it.
                    ChasterHead.Service?.NoteAt(NatashasFavourite.EventId,
                        new ScreenPoint(r.X + r.Width / 2.0, r.Y + r.Height / 2.0), unprompted: true);
                }
                catch (Exception ex) { Log.Debug(ex, "Flash: natasha dodge failed"); }
            }, TimeSpan.FromMilliseconds(remainingMs));
        }

        /// <summary>WPF FlashService.cs:1697: the compositor (or solid host) takes the flash unless it needs
        /// input, gaze, motion, glow or a credit badge, which keep their window as a state bag and ride the stage in a slot (Spawn).
        /// The gaze settings default on, so they only count while the gaze tracker runs.</summary>
        internal static bool CanHost(AppSettings s, bool clickable, bool glow, FlashMotionStyle? inheritMotion, string path, bool gazeActive) =>
            (s.UnifiedOverlayHost || s.FlashSolidMode) && !MouseClickable(s, clickable) && !glow
            && !(gazeActive && (s.FlashGazePopEnabled || s.FlashGazeLingerEnabled))
            && (inheritMotion ?? s.FlashMotionStyle) == FlashMotionStyle.Still && !Services.Fyp.Online.ScrolllerCreditRules.IsScrolllerMedia(path);

        private static readonly TimeSpan HostedFrame = TimeSpan.FromMilliseconds(16);
        internal static Func<Action, TimeSpan, IDisposable> HostedTimer = (action, delay) => DispatcherTimer.RunOnce(action, delay);

        /// <summary>WPF FlashService.cs:2100,2485 SpawnLayerVisual + FlashLayer.cs:395-470: the picture on the screen's
        /// shared stage at <see cref="CompositorLayers.Flash"/> (or 1000 in legacy solid mode, under subliminal cards),
        /// its black backing and the picture fading together, corners from the fitted picture. False when the stage is refused.</summary>
        internal static bool ShowHosted(Bitmap bmp, PixelRect rect, Screen screen, TimeSpan lifetime, BurstLifetime? timing = null)
        {
            var lease = SharedOverlayHost.Acquire(screen.Bounds);
            if (lease == null) return false;
            var unified = CoreSettings.Current.UnifiedOverlayHost;
            var stage = TopLevel.GetTopLevel(lease.Canvas) as Window;
            var k = stage is { IsVisible: true, DesktopScaling: > 0 }
                ? stage.DesktopScaling
                : (screen.Scaling > 0 ? screen.Scaling : 1);
            var box = new Size(rect.Width / k, rect.Height / k);
            var fit = Stretch.Uniform.CalculateSize(box, bmp.Size);
            var r = FlashCorners.Resolve(CoreSettings.Current.FlashRoundedCorners, PrizeOwnership.OwnsFlashV2(), false,
                Math.Min(fit.Width, fit.Height), 1.0);
            var item = new Border
            {
                Background = Brushes.Black, CornerRadius = new CornerRadius(r), IsHitTestVisible = false, Opacity = 0,
                Width = box.Width, Height = box.Height,
                Child = new Image
                {
                    Source = bmp, Stretch = Stretch.Uniform,
                    Clip = r > 0 ? new RectangleGeometry(new Rect((box.Width - fit.Width) / 2, (box.Height - fit.Height) / 2,
                        fit.Width, fit.Height), r, r) : null,
                },
            };
            // As in TryStage, group the picture and its backing before applying the item's opacity.
            // Fading two overlapping opaque paints separately turns a 60% flash into an 84% one.
            var root = new Decorator
            {
                Child = item, IsHitTestVisible = false, ZIndex = unified ? CompositorLayers.Flash : 1000,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness((rect.X - screen.Bounds.X) / k, (rect.Y - screen.Bounds.Y) / k, 0, 0),
            };
            RenderOptions.SetRequiresFullOpacityHandling(root, true);
            IDisposable? tick = null;
            var stopped = false;
            var last = Clock.GetTimestamp();
            var spawnedAt = last;
            long ExpiresAt(TimeSpan life) => spawnedAt + (long)(life.TotalSeconds * Clock.TimestampFrequency);
            var expiresAt = ExpiresAt(lifetime);
            HostedFlash entry = null!;
            void Stop()
            {
                if (stopped) return;
                stopped = true;
                tick?.Dispose();
                Hosted.Remove(entry);
                lease.Canvas.Children.Remove(root);
                lease.Dispose();
                bmp.Dispose();
            }
            // WPF Heartbeat_Tick (FlashService.cs:3199-3206, 3238-3290): Opacity and Fade are read live every
            // frame, alpha moves dt/fadeSeconds towards the target, and expiry turns the ramp around from wherever it is.
            void Tick()
            {
                tick = null;
                if (stopped) return;
                var now = Clock.GetTimestamp();
                var dt = Clock.GetElapsedTime(last, now).TotalSeconds;
                last = now;
                var s = CoreSettings.Current;
                entry.IsFadingOut |= now >= expiresAt;
                var target = entry.IsFadingOut ? 0 : Math.Clamp(s.FlashOpacity / 100.0, 0, 1);
                var fadeSeconds = ConditioningControlPanel.Services.Safety.GentleVisuals.Fade(s.FadeDuration * FlashPlacement.FadeSecondsPerPercent);
                var step = fadeSeconds > 0 ? dt / fadeSeconds : 1.0;
                var from = item.Opacity;
                item.Opacity = target > from ? Math.Min(target, from + step) : Math.Max(target, from - step);
                if (entry.IsFadingOut && item.Opacity <= 0) { Stop(); return; }
                tick = HostedTimer(Tick, HostedFrame);
            }
            entry = new HostedFlash
            {
                Root = root,
                Rect = rect,
                Stage = TopLevel.GetTopLevel(lease.Canvas) as Window,
                Unified = unified,
                Stop = Stop,
            };
            lease.Canvas.Children.Add(root);
            Hosted.Add(entry);
            lease.Raise();
            SubliminalOverlay.RestackStages(); // the stage raise buried the spiral (60) and an over tint (70)
            tick = HostedTimer(Tick, HostedFrame);
            timing?.Track(life => { if (!stopped && !entry.IsFadingOut) expiresAt = ExpiresAt(life); });
            return true;
        }

        /// <summary>What a shown flash pays (WPF FlashService.cs:1608, 1834-1877, 2165-2172): session
        /// log and history, the lucky chime, XP (a hydra child with
        /// independent timing pays less; x10 lucky), and the achievement + quest tick, which a linked
        /// hydra child skips only when timing is independent.</summary>
        internal static void Paid(string path, AppSettings s, int hydraGeneration, int multiplier, bool remixMirror = false)
        {
            App.Sessions?.SessionLog.RecordImages(new[] { path });
            // WPF MediaHistoryService.OnFlashDisplayed: an online pick is logged by its URL (WPF FlashImage.FilePath), so its
            // Media Log row is the link with the Scrolller credit and previews from the device cache, never a cache file.
            App.MediaHistory?.RecordImages(new[] { Services.Flash.RemoteFlashSource.SourceUrlOf(path) ?? path });
            // WPF FlashService.cs:2210-2211: a remix is ONE flash, its copies on the other monitors pay and count nothing
            // (ShowImages still logs every copy's path, :1671-1680).
            if (remixMirror) return;
            if (multiplier > 1 && !s.SuppressPerkNotifications) LuckyChime(s);   // WPF :4441 PerkNotificationsSuppressed
            CoreProgression.AddXP(FlashFxRules.Xp(soundPlaying: Volatile.Read(ref _voiceAttempted) != 0, s.HydraLinkedTiming, hydraGeneration, multiplier), "Flash");
            if (s.HydraLinkedTiming || hydraGeneration == 0)
            {
                App.Achievements?.TrackFlashImage();   // WPF AchievementService.cs:388
                App.Quests?.TrackFlashImage();         // ...which credits the quest (:399)
                // WPF FlashService.cs:2218-2223: read after TrackFlashImage so == 1 is the first flash ever.
                try
                {
                    if (App.Achievements?.Progress?.TotalFlashImages == 1)
                        EmiMoment("firstFlashEver", null);
                }
                catch (Exception ex) { Log.Debug(ex, "Flash: firstFlashEver EMI moment failed"); }
            }
        }

        /// <summary>EMI Desk moments; tests swap it.</summary>
        internal static Action<string, object?> EmiMoment = (moment, context) => Views.Windows.EmiDesk.EmiDeskService.Instance.Fire(moment, context);

        internal static Action<string, int> LuckyProc = LuckyFlashToast.ShowLucky;

        /// <summary>The frames of an animated flash, keyed by its first frame (the Bitmap the burst
        /// carries), until <see cref="Show"/> hands them to the window.</summary>
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Bitmap, GifAnimation> GifFrames = new();
        private sealed record GifAnimation(List<Bitmap> Frames, TimeSpan Delay);
        private sealed record ClipPathRecord(string Path);
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Bitmap, ClipPathRecord> ClipPaths = new();

        /// <summary>A picture that will not be shown, with any animation frames it carries.</summary>
        private static void Drop(Bitmap bmp)
        {
            if (RemixFrames.TryGetValue(bmp, out var remix)) { remix.Release(); return; }
            if (GifFrames.TryGetValue(bmp, out var gif))
            {
                GifFrames.Remove(bmp);
                for (var i = 1; i < gif.Frames.Count; i++) gif.Frames[i].Dispose();
            }
            bmp.Dispose();
        }

        /// <summary>WPF FlashService.ScaleFrameDelay (:119-126) then the gentle-visuals slow-down
        /// (:1775-1776): 2x plays twice as fast, never under 10 ms a frame. A deck face skips the
        /// slow-down, as WPF ApplyDeckSwap (:2930) does.</summary>
        internal static TimeSpan GifFrameDelay(TimeSpan sourceDelay, double multiplier, bool gentle = true)
        {
            var ms = sourceDelay.TotalMilliseconds;
            if (double.IsNaN(ms) || double.IsInfinity(ms) || ms <= 0) ms = 100.0;
            if (double.IsNaN(multiplier) || double.IsInfinity(multiplier) || multiplier <= 0) multiplier = 1.0;
            ms = Math.Max(10.0, ms / Math.Clamp(multiplier, 0.25, 4.0));
            if (gentle && ConditioningControlPanel.Services.Safety.GentleVisuals.On)
                ms = ConditioningControlPanel.Services.Safety.GentleVisuals.ScaleDelayMs(ms);
            return TimeSpan.FromMilliseconds(ms);
        }

        /// <summary>The chime a lucky flash plays (tests swap it).</summary>
        internal static Action<AppSettings> LuckyChime = s =>
        {
            // WPF PlayLuckyFlashSound (FlashService.cs:4439): a random chime at master^1.5 x 0.35.
            try
            {
                var file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Resources", "sounds", $"chime{Rng.Next(1, 4)}.mp3");
                if (File.Exists(file)) CoreAudio.PlayOneShot(file, (float)Math.Pow(s.MasterVolume / 100f, 1.5) * 0.35f, "lucky-flash");
                Log.Information("Lucky Flash! 10x XP!");
            }
            catch (Exception ex) { Log.Debug("Lucky flash chime failed: {E}", ex.Message); }
        };

        /// <summary>
        /// Where one flash goes on one screen, in physical pixels. WPF does the math in that
        /// monitor's DIPs (bounds / DPI scale, truncated) - the 40% fit, the 50-DIP edge padding,
        /// the #770 avoid-center box, 10 re-rolls away from &gt;30% overlap - and so does this, then
        /// scales the answer back onto the screen.
        /// </summary>
        internal static PixelRect Place(PixelRect screen, double scaling, int imgW, int imgH, AppSettings s, Random rng,
            IEnumerable<PixelRect> occupied, int? size = null)
        {
            var k = scaling > 0 ? scaling : 1.0;
            int monW = (int)(screen.Width / k), monH = (int)(screen.Height / k);
            // A named size wins; none, or 0 (an AI flash that left the field out), is the player's
            // Image Scale (FlashScaleRule, main 4dcdb625f).
            var (w, h) = FlashPlacement.FitSize(imgW, imgH, monW, monH, FlashScaleRule.Resolve(size, s.ImageScale));

            PixelRect ToPx(int x, int y) => new(screen.X + (int)(x * k), screen.Y + (int)(y * k), (int)(w * k), (int)(h * k));
            var others = occupied.Select(r => (r.X, r.Y, r.Width, r.Height)).ToList();

            PixelRect Pick()
            {
                var (x, y) = FlashPlacement.PickSpawnPoint(0, 0, monW, monH, w, h, s.FlashAvoidCenter,
                    s.FlashCenterExclusionPercent, rng, out var fellBack);
                if (fellBack) Log.Debug("Flash avoid-center: no legal band for {W}x{H} on {MW}x{MH}; unconstrained", w, h, monW, monH);
                return ToPx(x, y);
            }

            var rect = Pick();
            for (var attempt = 0; attempt < 10 && FlashPlacement.IsOverlapping(rect.X, rect.Y, rect.Width, rect.Height, others); attempt++)
                rect = Pick();
            return rect;
        }

        /// <summary>The platform half of <see cref="Spawn"/> (tests swap it; headless has no X11).</summary>
        internal static Func<FlashOverlayWindow, PixelRect, bool, bool> Present = (w, rect, clickable) =>
            X11Overlay.SetClickThrough(w, !clickable) && X11Overlay.SetOpacity(w, 0) && X11Overlay.SetOverrideRedirect(w, rect, passive: clickable);

        /// <summary>The pre-map recipe proved by --overlay-check, with every attribute requested
        /// BEFORE SetOverrideRedirect so its XSync covers them: the window maps already
        /// click-through and at alpha 0, never as one opaque or clickable frame. False (window
        /// closed) when the platform refuses.</summary>
        private static bool Spawn(FlashOverlayWindow w, PixelRect rect, PixelRect screen, double scaling, FlashGlowLook glow,
            double alpha, TimeSpan fade, TimeSpan lifetime, bool clickable)
        {
            // #1953: a stage clips at the monitor edge. A draggable picture that can cross that edge needs
            // its own window from the start, so the pointer stays captured and the Deck tree stays attached.
            // Choose the host before connecting the click and Deck handlers to their target.
            var s0 = CoreSettings.Current;
            // Stay mode permits 40 cards on a host, but only ten independent layered windows.
            // Keep overflow and priority-layer cards on their stage, still clickable and flippable.
            var multiDrag = s0.UnifiedOverlayHost && clickable && w.CanDrag && ScreenList.Enumerate(w).Count > 1;
            var desktopDrag = multiDrag && DesktopDrags.Count < MaxConcurrentWindows && !AnchorAboveFlashes;
            var staged = !desktopDrag && (s0.UnifiedOverlayHost || s0.FlashSolidMode) && SharedOverlayHost.CanUseHost
                && w.TryStage(screen, scaling, rect, s0.UnifiedOverlayHost);
            if (multiDrag && !desktopDrag && !staged) { w.Close(); return false; }
            var effectiveScaling = staged && w.DesktopScaling > 0 ? w.DesktopScaling : (scaling > 0 ? scaling : 1);
            var pad = w.ApplyGlow(glow, effectiveScaling);
            w.ApplyCorners(FlashCorners.Resolve(CoreSettings.Current.FlashRoundedCorners, PrizeOwnership.OwnsFlashV2(), glow.HasGlow,
                Math.Min(rect.Width, rect.Height) / effectiveScaling, dpiScale: 1.0));
            // Click on (WPF FlashService.cs:1765): the window keeps its input and never takes focus
            // (passive); off: exactly the click-through recipe above.
            if (clickable) w.MakeClickable(() => Pop(w), () => DeckPress(w));
            AttachDeck(w, rect, effectiveScaling, clickable);
            pad = w.GlowPadPx;
            var winRect = new PixelRect(rect.X - pad, rect.Y - pad, rect.Width + 2 * pad, rect.Height + 2 * pad);
            if (staged)
            {
                w.Width = winRect.Width / effectiveScaling;
                w.Height = winRect.Height / effectiveScaling;
                w.Position = winRect.Position;
            }
            else if (!Present(w, winRect, clickable))
            {
                if (!_warnedUnavailable) Log.Warning("Flash: the platform refused a click-through topmost overlay window; flashes skipped");
                _warnedUnavailable = true;
                w.Close();
                return false;
            }
            // A card's grown margin stays click-through: only the picture and its glow take the mouse.
            // Windows: polled by the deck tick (DeckInput). Staged: the stage's input takes the card rect.
            if (!staged && w.DeckInputPx is { } input) X11Overlay.SetInputRect(w, input[0]);
            if (desktopDrag)
            {
                DesktopDrags.Add(w);
                w.Closed += (_, _) => DesktopDrags.Remove(w);
            }
            var entry = (w, rect);
            w.Closed += (_, _) => { Active.RemoveAll(e => e.Window == w); if (w.Staged) RefreshStageInput(); };
            Active.Add(entry);
            EnsurePoolTick();
            w.ApplyCorners(CoreSettings.Current.FlashRoundedCorners, OwnsMotion, glow.HasGlow,
                rect.Width / effectiveScaling, rect.Height / effectiveScaling);
            if (w.IsNatasha) w.AttachNatashaRing();
            w.Show();
            SubliminalOverlay.RestackStages(); // CompositorLayers: Flash (30) stays under a hosted subliminal card (40)
            if (desktopDrag) SeatDrags(new Window[] { w }, _ => { });   // it mapped on top, over the filter
            if (staged) RefreshStageInput();
            // WPF FlashService.cs:3614-3618: a delivered picture fades in over .18 s (0 with motion Off), not the Fade slider.
            w.Run(alpha, fade, lifetime, w.Delivery == null ? null
                : TimeSpan.FromSeconds(global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.Level == MotionLevel.Off ? 0 : .18));
            if (w.IsNatasha) w.BoostLifetime(NatashasFavourite.DodgeMinLifetimeMs);
            w.StartLuckyPulse();
            var motion = BuildMotion(rect, screen, CoreSettings.Current, Rng, w.InheritMotion, delivered: w.Delivery != null, preview: w.PreviewV2);
            w.MotionStyle = motion?.Style ?? FlashMotionStyle.Still;
            // The entrance rides the drift tick, so a still lead gets a still state there (as MotionForDrag does).
            if (w.Delivery != null) motion ??= FlashMotion.Create(FlashMotionStyle.Still, rect.X, rect.Y, rect.Width, rect.Height,
                screen.X, screen.Y, screen.Width, screen.Height, CoreSettings.Current.MotionLevel, Rng);
            if (motion != null) StartDrift(w, motion);
            if (w.Delivery != null) StepDelivery(w, motion!);   // starts at the bubble, before the first frame
            return true;
        }

        // ---- Flashes v2 motion: Drift and Bounce (WPF FlashService.SpawnLayerVisual + FlashLayer tick) ----

        /// <summary>Stepped clock for the drift tick (tests swap it).</summary>
        internal static TimeProvider Clock = TimeProvider.System;
        internal static readonly List<(Window Window, FlashMotionState Motion)> Drifting = new();
        private static DispatcherTimer? _driftTimer;
        private static long _lastDriftTick;

        /// <summary>
        /// The motion one flash plays, or null for Still. WPF ResolveMotionStyle + FlashMotion.Create
        /// + #1265 speed, in screen pixels. Pendulums separate their pivots and phases from live
        /// neighbours on the same monitor (WPF FlashPendulumRig).
        /// </summary>
        internal static FlashMotionState? BuildMotion(PixelRect rect, PixelRect screen, AppSettings s, Random rng, FlashMotionStyle? inherit = null, bool delivered = false, bool preview = false)
        {
            // WPF ResolveMotionStyle: a hydra child takes its parent's motion kind (inheritMotion).
            // WPF FlashService.cs:2079-2081: a v2 preview always drifts (owned for the preview), in its peripheral lane.
            var picked = preview ? FlashMotionStyle.DriftBounce : inherit ?? s.FlashMotionStyle;
            if (picked == FlashMotionStyle.Still) return null;
            var style = FlashMotion.Resolve(picked, preview || PrizeOwnership.IsGranted(PrizeOwnership.FlashDriftBounce),
                preview || PrizeOwnership.IsGranted(Services.Prizes.PrizeGrants.FlashPendulum), s.MotionLevel, rng);
            if (preview) screen = PreviewLane(rect, screen);
            if (style == FlashMotionStyle.Still) return null;
            // WPF FlashService.cs:2077-2080 (a24b6bd0c0): a picture flying out of a bubble cannot land on a tilted rope, so it drifts.
            if (delivered && style == FlashMotionStyle.Pendulum) style = FlashMotionStyle.DriftBounce;
            var m = FlashMotion.Create(style, rect.X, rect.Y, rect.Width, rect.Height,
                screen.X, screen.Y, screen.Width, screen.Height, s.MotionLevel, rng,
                Drifting.Where(e => e.Motion.Style == FlashMotionStyle.Pendulum
                    && FlashPendulumRig.SameMonitor(e.Motion.BoundsX, e.Motion.BoundsY, e.Motion.BoundsW, e.Motion.BoundsH,
                        screen.X, screen.Y, screen.Width, screen.Height))
                    .Select(e => new PendulumNeighbour(e.Motion.PivotX, FlashPendulumRig.EffectivePhase(e.Motion))).ToList());
            if (m.Style == FlashMotionStyle.Still) return null;
            if (m.Style == FlashMotionStyle.DriftBounce) { m.Vx *= s.FlashDriftSpeed; m.Vy *= s.FlashDriftSpeed; }
            if (preview) { m.Vx *= PreviewDriftFactor; m.Vy *= PreviewDriftFactor; }   // WPF FlashService.cs:2547
            return m;
        }

        /// <summary>Moves <paramref name="w"/> with <paramref name="m"/> on the one shared tick, which
        /// runs only while some flash drifts: closing the last (expiry, Stop, panic via CloseAll)
        /// stops it.</summary>
        internal static void StartDrift(Window w, FlashMotionState m)
        {
            var entry = (w, m);
            Drifting.Add(entry);
            w.Closed += (_, _) =>
            {
                Drifting.Remove(entry);
                if (Drifting.Count == 0) { _driftTimer?.Stop(); _driftTimer = null; }
            };
            if (w is FlashOverlayWindow flash && m.Style == FlashMotionStyle.Pendulum) flash.ApplyMotion(m);
            if (_driftTimer != null) return;
            _lastDriftTick = Clock.GetTimestamp();
            _driftTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => DriftTick());
            _driftTimer.Start();
        }

        /// <summary>WPF EnsureDragMotion: a still flash gets a rect state when first grabbed.</summary>
        internal static FlashMotionState MotionForDrag(FlashOverlayWindow w)
        {
            var existing = Drifting.Find(e => e.Window == w).Motion;
            if (existing != null) return existing;
            var r = Active.First(e => e.Window == w).Rect;
            var b = w.SpawnScreen?.Bounds ?? r;
            var m = FlashMotion.Create(FlashMotionStyle.Still, r.X, r.Y, r.Width, r.Height,
                b.X, b.Y, b.Width, b.Height, CoreSettings.Current.MotionLevel, Rng);
            StartDrift(w, m);
            return m;
        }

        internal static bool OwnsMotion => PrizeOwnership.IsGranted(PrizeOwnership.FlashDriftBounce)
            || PrizeOwnership.IsGranted(Services.Prizes.PrizeGrants.FlashPendulum);

        /// <summary>True while the shared drift tick is running.</summary>
        internal static bool DriftRunning => _driftTimer != null;

        /// <summary>One frame: real elapsed time since the last (P40), FlashMotion.Step, and a window
        /// move only when the position changed - a move, never a re-render.</summary>
        internal static void DriftTick()
        {
            var now = Clock.GetTimestamp();
            var dt = Clock.GetElapsedTime(_lastDriftTick, now).TotalSeconds;
            _lastDriftTick = now;
            for (var d = Drifting.Count - 1; d >= 0; d--)   // backwards: a landed still delivery leaves the list (StepDelivery)
            {
                var (w, m) = Drifting[d];
                if (w is FlashOverlayWindow { Delivery: not null, Exit: null, Shatter: null, DeckShatter: null } entering) { StepDelivery(entering, m); continue; }
                if (w is not FlashOverlayWindow { Exit: not null } && w is not FlashOverlayWindow { Shatter: not null }
                    && w is not FlashOverlayWindow { DeckShatter: not null }
                    && FlashMotion.Step(m, dt))   // a leaving flash holds still
                    PositionMotion(w, m);
            }
        }

        internal static void PositionMotion(Window w, FlashMotionState m)
        {
            var p = new PixelPoint((int)Math.Round(m.X), (int)Math.Round(m.Y));
            var pad = (w as FlashOverlayWindow)?.GlowPadPx ?? 0;   // the glow card sits round the picture
            if (w is FlashOverlayWindow flash && m.Style == FlashMotionStyle.Pendulum) flash.ApplyMotion(m);
            else if (w is FlashOverlayWindow moved) moved.Position = new PixelPoint(p.X - pad, p.Y - pad);   // staged: the slot moves
            else w.Position = new PixelPoint(p.X - pad, p.Y - pad);
            // The overlap check of later bursts reads the LIVE rect, as WPF reads MotionState X/Y.
            for (var i = 0; i < Active.Count; i++)   // a loop, not FindIndex: no closure per frame
                if (Active[i].Window == w) Active[i] = (Active[i].Window, new PixelRect(p, new PixelSize((int)Math.Ceiling(m.W), (int)Math.Ceiling(m.H))));
        }

        /// <summary>Close every flash on screen and drop the spawns still queued. <paramref name="final"/>
        /// (shell closing) refuses every later burst; the tray's Stop everything passes false so a
        /// re-enabled flash can show again.</summary>
        public static void CloseAll(bool final = true)
        {
            LuckyFlashToast.CloseActive();
            StopRemix();
            RetireBurst();
            CloseWindows(final);
        }

        // The burst generation and the voice stop at once; windows close on the UI thread.
        private static void RetireBurst()
        {
            CancellationTokenSource retiring;
            lock (BurstGate)
            {
                Interlocked.Increment(ref _generation);
                _burstOwner = null;
                _busy = false;
                Volatile.Write(ref _voiceAttempted, 0);   // WPF FlashService.cs:5118
                retiring = _generationCts;
                _generationCts = new CancellationTokenSource();
            }
            retiring.Cancel();
            Interlocked.Exchange(ref _stopFlashVoice, null)?.Invoke();
        }

        internal static void StopOwned(CancellationTokenSource owner)
        {
            owner.Cancel();
            void Close()
            {
                lock (BurstGate)
                    if (ReferenceEquals(_burstOwner, owner)) { _burstOwner = null; _busy = false; }
                if (ReferenceEquals(_voiceOwner, owner))
                {
                    _voiceOwner = null;
                    Interlocked.Exchange(ref _stopFlashVoice, null)?.Invoke();
                }
                foreach (var (window, _) in Active.ToList())
                    if (ReferenceEquals(window.FlashOwner, owner)) window.Close();
                foreach (var window in Exiting.ToList())
                    if (ReferenceEquals(window.FlashOwner, owner)) window.Close();
            }
            if (Dispatcher.UIThread.CheckAccess()) Close(); else Dispatcher.UIThread.Post(Close);
        }

        /// <summary>Tests only: the shell's Closed handler latches <c>_closed</c> for the process, which
        /// in the app is exiting (ShutdownMode.OnMainWindowClose; the tray X only hides). A test host
        /// outlives its shells, so test isolation clears the latch before each test.</summary>
        internal static void ResetClosedForTests() => _closed = false;

        private static void CloseWindows(bool final)
        {
            _closed |= final;
            StopDeckTick();
            StopPoolTick();
            foreach (var h in Hosted.ToList()) h.Stop();
            foreach (var (w, _) in Active.ToList()) w.Close();
            foreach (var w in Exiting.ToList()) w.Close();
            PackImages.CleanupTemps();
            if (final) RemoteFlashSource.CleanupCache();
        }

        // WPF FlashService.LoadAssets (FlashService.cs:884-896): drop the voice queue and sweep
        // decrypted pack temps (retaining refused deletes for the next sweep). The shuffle bags keep
        // their cycle, as WPF's DiskBag/PackBag do: a changed pool is re-dealt without restarting coverage.
        internal static void ReloadAssets()
        {
            lock (VoiceQueue) VoiceQueue.Clear();
            PackImages.CleanupTemps();
        }

        /// <summary>The burst a Core provider fires (tests swap it).</summary>
        internal static Action<Visual, bool> Fire = (host, ambient) => TriggerOnce(host, ambient: ambient);

        /// <summary>Seeds CoreFlash at startup. The scheduler tick is ambient; ShowProvider (remote
        /// trigger_flash, voice, autonomy) is point-fired like WPF TriggerFlashOnce, so it never stays
        /// until popped (FlashService.cs:1567). A full screen of staying flashes skips the tick.</summary>
        internal static void SeedCore(Func<Visual?> host, Action noteUsed)
        {
            RemoteFlashSource.ClipConsumer = true;
            void Show(bool ambient)
            {
                if (host() is not { } h) return;
                Fire(h, ambient);
                noteUsed();
            }
            void PrepareRemix()
            {
                void Start() { if (CoreFlash.IsRunning && !_closed) EnsureRemix(); }
                if (Dispatcher.UIThread.CheckAccess()) Start();
                else Dispatcher.UIThread.Post(Start);
            }
            CoreFlash.StartProvider = PrepareRemix;
            if (CoreFlash.IsRunning) PrepareRemix();
            CoreFlash.StopProvider = () =>
            {
                RetireBurst();   // the flash voice stops now, off the UI thread too
                if (Dispatcher.UIThread.CheckAccess()) CloseAll(final: false);
                else Dispatcher.UIThread.Post(() => CloseAll(final: false));
            };
            CoreFlash.IsBusyProvider = () => IsBusy || StayScreenFull(CoreSettings.Current);
            CoreFlash.ShowProvider = () => Show(ambient: false);
            CoreFlash.AmbientShowProvider = () => Show(ambient: true);
            CoreFlash.EmiMomentProvider = (moment, context) => EmiMoment(moment, context);
        }

        // ---- Click to pop, stay until popped (WPF FlashService.OnFlashClicked / BuildExit / FlashStayRule) ----

        /// <summary>Popped flashes still playing their leave animation; off <see cref="Active"/> like WPF,
        /// but panic and Stop still close them.</summary>
        internal static readonly List<FlashOverlayWindow> Exiting = new();
        private static FlashExitStyle? _lastExitStyle;

        /// <summary>WPF FlashService.cs:81-92: solid hosting without the unified host cannot receive mouse clicks.</summary>
        internal static bool MouseClickable(AppSettings s, bool clickable) =>
            clickable && (s.UnifiedOverlayHost || !s.FlashSolidMode);

        /// <summary>Only an ambient flash the mouse can pop stays until popped.</summary>
        internal static bool Stays(AppSettings s, bool ambient) =>
            FlashStayRule.Applies(s.FlashStayUntilPopped, MouseClickable(s, s.FlashClickable), pointFired: !ambient);

        /// <summary>WPF FlashService.cs:1557-1568: FlashDuration + 1 s (or the caller's override + 1 s),
        /// and the 10-minute safety lifetime for a flash that stays until popped.</summary>
        internal static TimeSpan Lifetime(AppSettings s, bool ambient, int? durationMs) => Stays(s, ambient)
            ? TimeSpan.FromMilliseconds(FlashStayRule.SafetyLifetimeMs)
            : TimeSpan.FromMilliseconds((durationMs ?? s.FlashDuration * 1000) + 1000);

        /// <summary>WPF FlashService.cs:696-707 and :1704-1713: the shared-host cap (30, or 40 while flashes stay) when
        /// the unified renderer or solid mode is on, else the classic windows' 10 (stay or not); the player's Max on
        /// screen under it unless the flash stays.</summary>
        internal static int Cap(AppSettings s, bool ambient)
        {
            var shared = s.UnifiedOverlayHost || s.FlashSolidMode;
            var stay = Stays(s, ambient);
            return FlashStayRule.OnScreen(FlashStayRule.Cap(shared ? MaxConcurrent : MaxConcurrentWindows, stay, sharedHost: shared),
                s.HydraLimit, stay);
        }

        /// <summary>WPF FlashService.cs:696-706: with stay on and the screen full, the ambient tick
        /// skips whole (picture and whisper) and waits for a pop.</summary>
        internal static bool StayScreenFull(AppSettings s) =>
            FlashStayRule.ScreenFull(Stays(s, ambient: true), OnScreen, Cap(s, ambient: true));

        /// <summary>WPF OnFlashClicked: off the active list (cap, overlap), then the leave animation
        /// (BuildExit, FlashService.cs:2334) or the plain cut for None. A card knocked by a break ring or the
        /// bouncing word (<paramref name="fromKnock"/>) never feeds the Hydra (ccp-bugs #1957).</summary>
        internal static void Pop(FlashOverlayWindow w, bool fromGaze = false, bool fromKnock = false)
        {
            if (w.IsFadingOut || w.Exit != null || w.Shatter != null || w.DeckShatter != null || !Active.Any(e => e.Window == w)) return;
            var rect = Active.Find(e => e.Window == w).Rect;
            Active.RemoveAll(e => e.Window == w);
            _ = CoreHaptics.Service?.FlashClickVibeAsync();   // WPF FlashService.cs:2945
            var s = CoreSettings.Current;
            // WPF OnFlashClicked hydra (FlashService.cs:2956-2970): Corruption mode, up to two more.
            var n = FlashFxRules.HydraSpawnCount(s.CorruptionMode, s.HydraLimit, isRemix: w.IsRemix, fromGaze: fromGaze, w.HydraGeneration, OnScreen, fromKnock);
            if (n > 0) Multiply(w, n, ChildLifetime(w, s), w.HydraGeneration + 1);
            Clicked?.Invoke(); // WPF FlashService.cs:2986
            Leave(w, rect, s);
        }

        /// <summary>A flash off the active list leaves: a card's break, the gentle fade, the owned shatter, the
        /// exit picker or the plain cut (WPF SafeCloseFlashWindow :5300-5350). A pop and the pool's eye share it.</summary>
        private static void Leave(FlashOverlayWindow w, PixelRect rect, AppSettings s)
        {
            // WPF FlashService.cs:5225-5240: the click that reached BreakAt breaks the card, ahead of Gentle and the exit picker.
            if (w.DeckBreak)
            {
                w.DeckBreak = false;
                DeckBreakBlast(w, rect);
                if (!w.TryBeginDeckShatter(FlashOverlayWindow.DeckLevel, Rng)) { w.Close(); return; }
                Exiting.Add(w);
                w.Closed += (_, _) => Exiting.Remove(w);
                return;
            }
            if (s.GentleVisuals)
            {
                Exiting.Add(w);
                w.Closed += (_, _) => Exiting.Remove(w);
                w.BeginExit(FlashExit.Gentle(ConditioningControlPanel.Services.Safety.GentleVisuals.ClampFade(s.GentleFadeSeconds), Rng.Next()), fromDisplayedAlpha: true);
                return;
            }
            // WPF FlashService.BuildShatter (:2392-2396): a v2 preview always breaks, into nine pieces.
            if ((w.PreviewV2 || FlashShatter.DecidesClick(s.FlashShatterEnabled, PrizeOwnership.OwnsFlashV2()))
                && w.TryBeginShatter(s.MotionLevel, Rng, ninePieces: w.PreviewV2))
            {
                Exiting.Add(w);
                w.Closed += (_, _) => Exiting.Remove(w);
                return;
            }
            if (FlashExit.Pick(s.FlashExitStyle, _lastExitStyle, Rng) is not { } style) { w.Close(); return; }
            _lastExitStyle = style;
            Exiting.Add(w);
            w.Closed += (_, _) => Exiting.Remove(w);
            w.BeginExit(FlashExit.Begin(style, s.MotionLevel, Rng.Next()));
        }

        /// <summary>Spawns hydra children of a popped flash (tests swap it): parent, count, lifetime, generation.</summary>
        internal static Action<FlashOverlayWindow, int, TimeSpan, int> Multiply = SpawnChildren;

        /// <summary>WPF TriggerMultiplication + ShowImages: linked timing inherits what the parent had
        /// left (at least 1 s), independent a fresh full lifetime; children of an ambient flash still
        /// stay until popped.</summary>
        internal static TimeSpan ChildLifetime(FlashOverlayWindow parent, AppSettings s)
        {
            if (Stays(s, parent.Ambient)) return TimeSpan.FromMilliseconds(FlashStayRule.SafetyLifetimeMs);
            var remaining = (parent.ExpiresAt > 0 ? Clock.GetElapsedTime(Clock.GetTimestamp(), parent.ExpiresAt)
                : parent.Lifetime - Clock.GetElapsedTime(parent.SpawnedAt)).TotalMilliseconds;
            return TimeSpan.FromMilliseconds(FlashFxRules.HydraChildLifetimeMs(s.HydraLinkedTiming, (int)parent.Lifetime.TotalMilliseconds, remaining));
        }

        /// <summary>WPF TriggerMultiplication: the children stay on the parent's screen, play no
        /// sound and spawn 100 ms apart; a CloseAll in between drops them.</summary>
        private static async void SpawnChildren(FlashOverlayWindow parent, int count, TimeSpan lifetime, int hydraGeneration) =>
            await SpawnChildrenAsync(parent, count, lifetime, hydraGeneration);

        internal static async Task SpawnChildrenAsync(FlashOverlayWindow parent, int count, TimeSpan lifetime, int hydraGeneration)
        {
            if (_closed || parent.FlashOwner?.IsCancellationRequested == true || parent.SpawnScreen is not { } screen) return;
            var generation = _generation;
            try
            {
                var s = CoreSettings.Current;
                var occupied = Active.Select(a => a.Rect).Concat(Hosted.Select(h => h.Rect)).ToList();
                RemoteFlashSource.EnsurePrefetch();
                var decodeMax = ComputeDecodeMaxDim(s);
                var genToken = CurrentGenerationToken();
                using var linked = parent.FlashOwner != null ? CancellationTokenSource.CreateLinkedTokenSource(genToken, parent.FlashOwner.Token) : null;
                var flashes = await LoadPicturesOffThreadAsync(count, new[] { screen }, new[] { 0 }, s, occupied, null, decodeMax, linked?.Token ?? genToken);
                if (generation != _generation || parent.FlashOwner?.IsCancellationRequested == true) { foreach (var f in flashes) Drop(f.Bitmap); return; }
                ScheduleOwned(flashes, 0, 100, generation, Math.Clamp(s.FlashOpacity / 100.0, 0, 1),
                    TimeSpan.FromSeconds(s.FadeDuration * FlashPlacement.FadeSecondsPerPercent), lifetime, s.FlashClickable,
                    parent.Ambient, hydraGeneration, done: null, parent.MotionStyle, timing: null, owner: parent.FlashOwner);
            }
            catch (Exception ex) { Log.Error(ex, "Flash: hydra spawn failed"); }
        }

        /// <summary>Images in one burst (WPF TriggerFlashOnce, #658): the caller's override, else
        /// the flat count or a roll between Fewest and Images, rolled once per burst.</summary>
        internal static int BurstCount(int? amount, AppSettings s, Random rng) =>
            amount ?? AppSettings.RollFlashImageCount(s.SimultaneousImagesRandom, s.SimultaneousImagesMin, s.SimultaneousImages, rng);

        /// <summary>The next file of the shuffled walk; the caller re-lists the folder per burst.</summary>
        internal static string? NextPath(IReadOnlyList<string> files)
        {
            lock (DiskBag) return DiskBag.TryNext(files, out var p) ? p : null;
        }

        /// <summary>WPF GetNextImages (FlashService.cs:3553-3583): active content-pack images are the second
        /// local source, weighted by count; a pack pick decrypts to a temp file kept on PackImages'
        /// record, and a failed decrypt falls back to the folder.</summary>
        internal static string? NextFlashPath(IReadOnlyList<string> files) => PackImages.TryDraw(files.Count) ?? NextPath(files);

        internal static bool HasLocalImages(int diskCount) =>
            diskCount > 0 || ContentPackStore.Current?.GetAllActivePackImages().Count > 0;

        private static string ImagesPath() => Path.Combine(CorePaths.EffectiveAssets, "images");

        /// <summary>WPF FlashService.ComputeDecodeMaxDim (:1494-1500): tier cap scaled by ImageScale (never the per-burst size), clamped 256..2048.
        /// Read before entering a worker thread because CurrentTier inspects live overlay counts.</summary>
        internal static int ComputeDecodeMaxDim(AppSettings s) =>
            FlashFrames.ComputeDecodeMaxDim(ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.CurrentTier,
                s.ImageScale);

        /// <summary>
        /// Up to <paramref name="count"/> placed pictures, dealt from <see cref="DiskBag"/> over the enabled
        /// images (FlashService.GetNextImages / GetMediaFiles), re-drawing past unreadable files the
        /// way LoadImagesUntilAsync does (at most max(count*5, 20) tries). Placement happens first,
        /// from the header size alone, so each picture is decoded off the UI thread under the shared
        /// 2-permit decode gate at min(display size, ComputeDecodeMaxDim).
        /// </summary>
        private static readonly Func<int, IReadOnlyList<Screen>, int[], AppSettings, List<PixelRect>, int?, Task<List<(Bitmap Bitmap, PixelRect Rect, string Path, Screen Screen)>>> DefaultLoadPicturesAsync =
            (count, screens, targets, settings, occupied, size) =>
                LoadPicturesOffThreadAsync(count, screens, targets, settings, occupied, size, ComputeDecodeMaxDim(settings), CurrentGenerationToken());

        internal static Func<int, IReadOnlyList<Screen>, int[], AppSettings, List<PixelRect>, int?, Task<List<(Bitmap Bitmap, PixelRect Rect, string Path, Screen Screen)>>> LoadPicturesAsync =
            DefaultLoadPicturesAsync;

        private static Task<List<(Bitmap Bitmap, PixelRect Rect, string Path, Screen Screen)>> LoadPicturesOffThreadAsync(
            int count, IReadOnlyList<Screen> screens, int[] targets, AppSettings s, List<PixelRect> occupied, int? size, int decodeMax, CancellationToken cancellationToken,
            IReadOnlyList<string>? files = null, List<(string Path, RemoteFlashItem? Remote)>? picks = null, (Delivered Request, Screen Screen)? lead = null,
            bool fixedPool = false, bool peripheral = false) =>
            Task.Run(() => LoadPicturesCore(count, screens, targets, s, occupied, size, decodeMax, cancellationToken, files, picks, lead, fixedPool, peripheral));

        private static List<(Bitmap Bitmap, PixelRect Rect, string Path, Screen Screen)> LoadPictures(int count, IReadOnlyList<Screen> screens,
            int[] targets, AppSettings s, List<PixelRect> occupied, int? size) =>
            LoadPicturesCore(count, screens, targets, s, occupied, size, ComputeDecodeMaxDim(s), CurrentGenerationToken());

        private static List<(Bitmap Bitmap, PixelRect Rect, string Path, Screen Screen)> LoadPicturesCore(int count, IReadOnlyList<Screen> screens,
            int[] targets, AppSettings s, List<PixelRect> occupied, int? size, int decodeMax, CancellationToken cancellationToken,
            IReadOnlyList<string>? files = null, List<(string Path, RemoteFlashItem? Remote)>? picks = null, (Delivered Request, Screen Screen)? lead = null,
            bool fixedPool = false, bool peripheral = false)
        {
            var result = new List<(Bitmap, PixelRect, string, Screen)>(count);
            var leadTried = false;
            if (targets.Length == 0 || cancellationToken.IsCancellationRequested) return result;
            // Pre-announce picks decode first; unreadable ones are replaced as in WPF LoadImagesUntilAsync.
            var pending = new Queue<(string Path, RemoteFlashItem? Remote)>(picks ?? new());
            var clock = System.Diagnostics.Stopwatch.StartNew();
            TimeSpan Remaining() => DecodeBudget - clock.Elapsed;
            List<string>? late = null;   // set when the time ran out: the picks that were not decoded

            try
            {
                for (var tries = Math.Max(count * 5, 20); result.Count < count && tries > 0; tries--)
                {
                    if (cancellationToken.IsCancellationRequested) break;
                    // Out of time: show what is ready, so slow files cannot hold up the schedule.
                    if (Remaining() <= TimeSpan.Zero) { late = pending.Select(p => p.Path).ToList(); break; }
                    // WPF FlashService.cs:809: never substitute another picture for the face the user saw.
                    var leadTurn = lead != null && result.Count == 0;
                    if (leadTurn && leadTried) break;
                    leadTried |= leadTurn;
                    // A remote face is "\0poster\0clip\0url" (BubbleOverlay.PickFlashFace): decode the poster, play the clip, record the URL.
                    var leadParts = leadTurn ? lead!.Value.Request.Path.Split('\0') : null;
                    var leadClip = leadParts is { Length: > 2 } ? leadParts[2] : null;
                    var leadUrl = leadParts is { Length: > 3 } ? leadParts[3] : null;
                    (string Path, RemoteFlashItem? Remote)? candidate = leadParts != null ? (leadParts[Math.Min(1, leadParts.Length - 1)], null)
                        : pending.Count > 0 ? pending.Dequeue() : fixedPool ? null : DrawPicture(files ??= FlashFiles(s), s);   // an authored burst is never topped up (WPF :1125)
                    if (candidate is not { } chosen) break;
                    var (path, remote) = chosen;
                    try
                    {
                        SkiaSharp.SKImageInfo info;
                        int frameCount;
                        bool turned;
                        using (var codec = SkiaSharp.SKCodec.Create(path))
                        {
                            if (codec is null) { LogDecodeFailure(path, "Unsupported or corrupt image"); continue; }
                            info = codec.Info;
                            frameCount = codec.FrameCount;
                            turned = ImageOrientation.SwapsAxes(codec.EncodedOrigin);
                        }
                        if (info.Width <= 0 || info.Height <= 0) continue;
                        var animated = frameCount > 1 && FlashFrames.IsSourceWithinGuard(info.Width, info.Height);
                        // Only stills are turned upright, so only they are placed by their upright size.
                        var (w, h) = turned && !animated ? (info.Height, info.Width) : (info.Width, info.Height);
                        var screen = leadTurn ? lead!.Value.Screen : screens[targets[Rng.Next(targets.Length)]];
                        var rect = peripheral ? PlacePeripheral(screen.Bounds, w, h, Rng)
                            : Place(screen.Bounds, screen.Scaling, w, h, s, Rng, occupied, size);
                        if (leadTurn) rect = AtBubble(rect, screen.Bounds, lead!.Value.Request.X, lead!.Value.Request.Y);
                        Bitmap? bmp = animated
                            ? DecodeAnimated(path, rect, decodeMax, cancellationToken, PictureDecodeBudget, Remaining)
                            : null;
                        bmp ??= DecodeStill(path, info.Width, info.Height, rect, decodeMax, cancellationToken, Remaining);
                        if (cancellationToken.IsCancellationRequested) { Drop(bmp); break; }
                        result.Add((bmp, rect, remote?.Url ?? leadUrl ?? path, screen));
                        if ((remote?.ClipPath ?? leadClip) is { Length: > 0 } clip)
                            ClipPaths.Add(bmp, new ClipPathRecord(clip));
                        occupied.Add(rect);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
                    catch (TimeoutException) { late = pending.Select(p => p.Path).Prepend(path).ToList(); break; }
                    catch (Exception ex) { LogDecodeFailure(path, ex.Message); }
                }
                if (late != null)
                    Log.Information("Flash: decode time ran out with {Ready} of {Count} pictures ready, skipped: {Paths}",
                        result.Count, count, string.Join(", ", late.Select(CornerGifPlanner.LogWhere)));
                if (cancellationToken.IsCancellationRequested)
                {
                    foreach (var f in result) Drop(f.Item1);
                    result.Clear();
                }
                return result;
            }
            catch
            {
                foreach (var f in result) Drop(f.Item1);
                throw;
            }
        }

        private static void LogDecodeFailure(string path, string error)
        {
            if (WarnedDecodePaths.TryAdd(path, 0))
                Log.Warning("Flash: could not decode {Path}: {E}", path, error);
            else
                Log.Debug("Flash: could not decode {Path}: {E}", path, error);
        }

        /// <summary>The enabled images under the assets folder (WPF GetMediaFiles).</summary>
        internal static List<string> FlashFiles(AppSettings s)
        {
            var root = CorePaths.EffectiveAssets;
            var dir = Path.Combine(root, "images");
            return Directory.Exists(dir)
                ? AssetFolderExclusion.Enabled(Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                    .Where(f => FlashPlacement.ImageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                    .ToList(), root, s)
                : new List<string>();
        }

        private static (string Path, RemoteFlashItem? Remote)? DrawPicture(IReadOnlyList<string> files, AppSettings s)
        {
            var remote = FlashSourceRules.ShouldDrawRemote(s, HasLocalImages(files.Count), Rng)
                ? RemoteFlashSource.TryTake(Rng) : null;
            var path = remote?.PosterPath ?? NextFlashPath(files);
            return path == null ? null : (path, remote);
        }

        // WPF GetNextImages checks availability before the pre-announce, without decoding.
        private static (List<string> Files, List<(string Path, RemoteFlashItem? Remote)> Picks) SelectPictures(int count, AppSettings s)
        {
            var files = FlashFiles(s);
            var picks = new List<(string, RemoteFlashItem?)>(count);
            for (var i = 0; i < count; i++)
            {
                if (DrawPicture(files, s) is not { } pick) break;
                picks.Add(pick);
            }
            return (files, picks);
        }

        private static int DecodeTargetLongSide(PixelRect rect, int decodeMax)
        {
            var displayLongSide = Math.Max(rect.Width, rect.Height);
            return displayLongSide > 0 ? Math.Min(displayLongSide, decodeMax) : decodeMax;
        }

        /// <summary>Tests shorten them.</summary>
        internal static TimeSpan DecodeBudget = FlashFrames.BurstDecodeBudget, PictureDecodeBudget = FlashFrames.PictureDecodeBudget;

        /// <summary>An animated GIF/WebP decoded off-thread under the shared 2-permit gate at
        /// min(display size, ComputeDecodeMaxDim) with WPF's 4096x4096 source guard and flash frame
        /// budget (Core <see cref="FlashFrames"/>: at most 60 frames, 30 MB kept but never under 10,
        /// 600 decoded). Returns the first frame, with the rest recorded in <see cref="GifFrames"/>
        /// (a lone frame is shown as a still); null when nothing decoded so the caller falls back to a still.</summary>
        private static Bitmap? DecodeAnimated(string path, PixelRect rect, int decodeMax, CancellationToken cancellationToken = default, TimeSpan? budget = null, Func<TimeSpan>? maxWait = null)
        {
            var (frames, delay) = SpiralOverlay.Decode(path, DecodeTargetLongSide(rect, decodeMax), flash: true,
                maxSourcePixels: FlashFrames.MaxSourcePixels, cancellationToken: cancellationToken, timeBudget: budget ?? DecodeBudget, maxWait: maxWait);
            if (frames.Count < 2) return frames.FirstOrDefault();
            GifFrames.AddOrUpdate(frames[0], new GifAnimation(frames, delay));
            return frames[0];
        }

        /// <summary>Single still decode under the same 2-permit gate, capped to min(display size, decodeMax)
        /// along the longest edge without upscaling small sources (WPF FlashService.cs:1284).</summary>
        private static Bitmap DecodeStill(string path, int srcW, int srcH, PixelRect rect, int decodeMax, CancellationToken cancellationToken = default, Func<TimeSpan>? maxWait = null) =>
            SpiralOverlay.RunGatedDecode(() =>
            {
                using var stream = File.OpenRead(path);
                var target = Math.Max(1, DecodeTargetLongSide(rect, decodeMax));
                var longest = Math.Max(srcW, srcH);
                Bitmap bmp;
                if (longest <= target)
                    bmp = new Bitmap(stream);
                else if ((long)Math.Min(srcW, srcH) * target < longest)
                    bmp = srcH > srcW ? Bitmap.DecodeToWidth(stream, 1) : Bitmap.DecodeToHeight(stream, 1);
                else
                    bmp = srcH > srcW ? Bitmap.DecodeToHeight(stream, target) : Bitmap.DecodeToWidth(stream, target);
                if (cancellationToken.IsCancellationRequested)
                {
                    bmp.Dispose();
                    cancellationToken.ThrowIfCancellationRequested();
                }
                using var codec = SkiaSharp.SKCodec.Create(path);
                return codec == null ? bmp : Helpers.UprightBitmap.From(bmp, codec.EncodedOrigin);
            }, cancellationToken, maxWait);
    }
}
