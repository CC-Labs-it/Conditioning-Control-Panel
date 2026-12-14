using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using global::Avalonia.Controls.ApplicationLifetimes;
using global::Avalonia.Threading;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services.Deeper;

namespace ConditioningControlPanel.Avalonia.Platform.Deeper;

// WPF RealActionDispatcher: the head supplies the actual effects and playback commands.
internal sealed class BrowserEnhancementDispatcher : IActionDispatcher, IEnhancementRunCleanup
{
    internal readonly CancellationTokenSource FlashOwner = new();
    private readonly object _audioGate = new();
    private readonly HashSet<Action> _audioStops = new();
    private volatile bool _retired;
    private readonly Dictionary<string, string> _overlayBands = new(); // WPF RealActionDispatcher.cs:27
    // WPF OverlayService.cs:72-95 DeeperOverlayBandActive: while a band is live the z-order sweep keeps
    // the tint and spiral above the enhanced video instead of pinning them below it.
    private static int _liveBands;
    internal static bool OverlayBandActive => Volatile.Read(ref _liveBands) > 0;

    // EnhancementEngine.Stop calls this on unbind and panic.
    public void ResetOverlayBands()
    {
        Action[] stops;
        lock (_audioGate) { _retired = true; stops = _audioStops.ToArray(); _audioStops.Clear(); }
        Interlocked.Exchange(ref _liveBands, 0); // WPF EnhancementEngine.cs:502
        foreach (var stop in stops) { try { stop(); } catch { } }
        // A band whose Stop was dropped must not keep its overlay hold (WPF OverlayService.cs:95 safety belt).
        Views.Overlays.SharedOverlayHost.ResetDeeperOverlayBands();
        OnUi(() =>
        {
            Views.Overlays.SharedOverlayHost.ReassertVideoOrder();
            string[] kinds;
            lock (_overlayBands) { kinds = _overlayBands.Values.Distinct().ToArray(); _overlayBands.Clear(); }
            foreach (var kind in kinds) if ((OverlayHost ?? Host) is { } h) Sustain(h, kind, null);
        });
    }
    public void StopOneShotFlashes() => Views.Overlays.FlashOverlay.StopOwned(FlashOwner);
    public void StopOneShotSubliminals() => Views.Overlays.SubliminalWhisperShow.StopOneShots();

    // WPF AudioService.PlaySound (:856): a live clip whose gain follows the master dial (:897). Null without
    // the LibVLC player (tests, probes): the plain stoppable one-shot then plays at the start gain.
    internal static Func<Func<string, float, Action, MindWipePlayer.IVoice?>?> LiveClipPlayer = () =>
        LibVlcAudio.Instance is { } vlc ? (path, gain, finished) => vlc.PlaySound(path, gain,
            _ => ConditioningControlPanel.Services.Audio.RecentSounds.Shared.Note("sound", path, CoreEngine.IsRunning, false, DateTime.Now), finished) : null;

    private void PlayAudio(string path, int volumePercent, bool duckOtherAudio)
    {
        if (_retired || CoreAudio.PlayStoppableProvider == null) return;
        // WPF AudioService.cs:833 StopSound first: the one clip slot, a companion Audio clip included.
        CompanionEffects.StopAudio();
        Action? slot = null;
        lock (_audioGate)
        {
            if (_retired || CoreAudio.PlayStoppableProvider == null) return;
            foreach (var previous in _audioStops.ToArray()) { try { previous(); } catch { } }
            var ducked = duckOtherAudio && CoreSettings.Current.AudioDuckingEnabled;
            int finishedFlag = 0;
            var duckLease = ducked
                ? CoreAudio.AcquireDuck(CoreSettings.Current.DuckingLevel, isAlive: () => Volatile.Read(ref finishedFlag) == 0)
                : null;
            Action? stop = null;
            bool finished = false;
            var settings = CoreSettings.Current;
            MindWipePlayer.IVoice? voice = null;
            void Follow(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(settings.MasterVolume) && voice is { } v) v.Volume = CoreAudio.SoundGain(volumePercent, settings.MasterVolume);
            }
            void Finish()
            {
                lock (_audioGate)
                {
                    if (finished) return;
                    finished = true;
                    Volatile.Write(ref finishedFlag, 1);
                    settings.PropertyChanged -= Follow;
                    if (stop != null) { _audioStops.Remove(stop); CompanionEffects.LeaveSoundSlot(stop); }
                    duckLease?.Dispose();
                }
            }
            var gain = CoreAudio.SoundGain(volumePercent, settings.MasterVolume);
            Action stopPlayer;
            if (LiveClipPlayer() is { } live)
            {
                voice = live(path, gain, Finish);
                if (voice != null && !finished) settings.PropertyChanged += Follow;
                stopPlayer = voice == null ? () => { } : voice.Dispose;
                if (voice == null) Finish(); // a clip that never started must not hold the duck
            }
            else stopPlayer = CoreAudio.PlayStoppable(path, gain, "deeper", onFinished: Finish);
            stop = () => { try { stopPlayer(); } finally { Finish(); } };
            if (!finished) { _audioStops.Add(stop); slot = stop; }
        }
        if (slot != null)
        {
            CompanionEffects.TakeSoundSlot(slot);   // outside the gate: a displaced clip may take another
            lock (_audioGate) if (!_audioStops.Contains(slot)) CompanionEffects.LeaveSoundSlot(slot);   // it ended meanwhile
        }
    }

    // Do not claim a match is active when this head cannot run its effects.
    internal static bool Supports(Enhancement enhancement)
    {
        // Brain drain kinds play the real drain (BrainDrainOverlay, melt for "braindrain_melt") the bubble and keyword
        // payloads use, or the veil where this desktop has no drain; a desktop with neither keeps refusing.
        var drain = Views.Overlays.BubblePayloadHost.DrainCanRun;
        bool EffectSupported(string? type, string? overlay) => type is EffectTypes.Haptic or EffectTypes.Flash or EffectTypes.Subliminal or EffectTypes.Bubble or EffectTypes.Speak
            || (type == EffectTypes.Overlay && (overlay is null or OverlayKinds.PinkFilter or OverlayKinds.Spiral
                || (drain && overlay is OverlayKinds.BrainDrain or OverlayKinds.BrainDrainMelt)));
        bool ActionSupported(EnhancementAction? action) => action is not TriggerEffectAction effect || EffectSupported(effect.EffectType, effect.OverlayKind);
        return enhancement.Rules.All(r => !r.Enabled || ActionSupported(r.Action))
            && enhancement.TimelineItems.All(i => !i.Enabled || (i.Kind == TimelineItemKind.Effect ? EffectSupported(i.EffectType, i.EffectOverlayKind) : ActionSupported(i.Action)));
    }
    public async Task DispatchAsync(EnhancementAction action, EnhancementDispatchContext ctx, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return;
        switch (action)
        {
            case PauseAction: ctx.Source.Pause(); break;
            case SeekAction seek:
                var region = Resolve(ctx, seek.RegionId);
                var target = seek.Target switch { SeekTargets.Time => seek.Time, SeekTargets.RegionStart => region?.start, SeekTargets.RegionEnd => region?.end, _ => null };
                if (target.HasValue) ctx.Source.Seek(target.Value);
                break;
            case LoopRegionAction loop:
                var band = Resolve(ctx, loop.RegionId ?? ctx.CurrentRegionId);
                if (band.HasValue) ctx.Source.Seek(band.Value.start);
                break;
            case PlayAudioAction audio when !string.IsNullOrEmpty(audio.Path):
                var path = Path.IsPathRooted(audio.Path) ? audio.Path : Path.Combine(CorePaths.EffectiveAssets, audio.Path);
                if (File.Exists(path)) PlayAudio(path, audio.Volume, audio.DuckOtherAudio);
                break;
            case ScreenShakeAction shake: Views.Deeper.ScreenShake.Shake(shake.Intensity, shake.DurationMs); break;
            case TriggerHapticAction haptic: await Haptic(haptic); break;
            case TriggerEffectAction effect when effect.EffectType == EffectTypes.Haptic:
                await Haptic(new TriggerHapticAction { PatternName = effect.PatternName, CustomPattern = effect.CustomPattern, Intensity = effect.Intensity, DurationMs = effect.DurationMs, Phase = effect.Phase });
                break;
            case TriggerEffectAction effect when effect.EffectType == EffectTypes.Flash && effect.Phase != EffectPhase.Stop:
                // WPF RealActionDispatcher.cs:188-194 -> FlashService.cs:793: one picture for the authored duration.
                Dispatcher.UIThread.Post(() => { if (!ct.IsCancellationRequested && !_retired && Host is { } h) Views.Overlays.FlashOverlay.TriggerOwned(h, 1, effect.DurationMs, null, false, FlashOwner, effect.SuppressHaptic); }); break;
            case TriggerEffectAction effect when effect.EffectType == EffectTypes.Bubble: BubbleBurst(effect.DurationMs, ct); break;
            case TriggerEffectAction effect when effect.EffectType == EffectTypes.Subliminal && effect.Phase != EffectPhase.Stop && !string.IsNullOrWhiteSpace(effect.Text):
                Views.Overlays.SubliminalWhisperShow.Custom(effect.Text, durationMs: effect.DurationMs, suppressHaptic: effect.SuppressHaptic); break;
            case TriggerEffectAction effect when effect.EffectType == EffectTypes.Overlay: OnUi(() => Overlay(effect, ct)); break;
        }
    }

    private static void OnUi(Action action) { if (Dispatcher.UIThread.CheckAccess()) action(); else Dispatcher.UIThread.Post(action); }
    private static void Sustain(global::Avalonia.Visual host, string kind, double? opacity)
    {
        if (kind == OverlayKinds.PinkFilter) Views.Overlays.PinkFilterOverlay.SetSustained(host, opacity);
        else if (kind == OverlayKinds.Spiral) Views.Overlays.SpiralOverlay.SetSustained(host, opacity);
        else if (IsDrain(kind))
        {
            // WPF OverlayService.cs:1213-1251 (show) and :1291-1296 (hide): both kinds are one drain.
            if (opacity is { } o) Views.Overlays.BubblePayloadHost.DeeperDrainHold(host, o, kind);
            else Views.Overlays.BubblePayloadHost.DeeperDrainRelease();
        }
    }
    private static bool IsDrain(string kind) => kind is OverlayKinds.BrainDrain or OverlayKinds.BrainDrainMelt;

    // WPF RealActionDispatcher.cs:222-273 -> OverlayService.cs:924 (timed), :1129 (show), :1189 (hide), :1247 (ramp).
    internal global::Avalonia.Visual? OverlayHost;
    internal void Overlay(TriggerEffectAction effect, CancellationToken ct)
    {
        var kind = effect.OverlayKind ?? OverlayKinds.PinkFilter;
        var key = effect.EffectId ?? kind;
        if (effect.Phase == EffectPhase.Stop)
        {
            if (Interlocked.Decrement(ref _liveBands) < 0) Interlocked.Exchange(ref _liveBands, 0); // WPF IActionDispatcher.cs:420
            lock (_overlayBands) { if (_overlayBands.Remove(key, out var remembered)) kind = remembered; }
            if ((OverlayHost ?? Host) is { } h) Sustain(h, kind, null);
            Views.Overlays.SharedOverlayHost.EndDeeperOverlayBand();   // WPF IActionDispatcher.cs:419-420
            return;
        }
        if (_retired || ct.IsCancellationRequested) return;
        if (effect.Phase == EffectPhase.Start) Interlocked.Increment(ref _liveBands); // WPF IActionDispatcher.cs:402
        if ((OverlayHost ?? Host) is not { } host) return;
        switch (effect.Phase)
        {
            case EffectPhase.Start:
                lock (_overlayBands) _overlayBands[key] = kind;
                Views.Overlays.SharedOverlayHost.BeginDeeperOverlayBand();   // WPF IActionDispatcher.cs:402-403
                Sustain(host, kind, effect.Opacity);
                break;
            case EffectPhase.Update:
                // WPF OverlayService.cs:1247,1319-1362: a ramp repaints a live hold, never reopens a stopped one.
                if (kind == OverlayKinds.PinkFilter ? Views.Overlays.PinkFilterOverlay.ApplySessionOpacity(effect.Opacity * 100)
                    : kind == OverlayKinds.Spiral && Views.Overlays.SpiralOverlay.ApplySessionOpacity(effect.Opacity * 100))
                    Sustain(host, kind, effect.Opacity);
                else if (IsDrain(kind)) Views.Overlays.BubblePayloadHost.DeeperDrainRamp(effect.Opacity); // WPF :1340-1346
                break;
            case EffectPhase.Restart: break; // WPF :258 no remaining time to recompute
            default:
                if (kind == OverlayKinds.PinkFilter) Views.Overlays.PinkFilterOverlay.ShowTimed(host, effect.DurationMs, effect.Opacity);
                else if (kind == OverlayKinds.Spiral) Views.Overlays.SpiralOverlay.ShowTimed(host, effect.DurationMs, effect.Opacity);
                else if (IsDrain(kind)) Views.Overlays.BubblePayloadHost.DeeperDrainTimed(host, effect.DurationMs, effect.Opacity, kind); // WPF :1101-1106
                break;
        }
    }
    private static global::Avalonia.Visual? Host => (global::Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    // WPF RealActionDispatcher.cs:345-395: bursts share one claim on the app-wide field; the last one
    // to end stops it only if a burst started it, and the engine's run token releases it early.
    private static int _bubbleHolds;
    private static bool _bubbleOwns;
    private static void BubbleBurst(int durationMs, CancellationToken ct) => Dispatcher.UIThread.Post(() =>
    {
        if (ct.IsCancellationRequested) return;
        if (_bubbleHolds++ == 0) _bubbleOwns = !Views.Overlays.BubbleOverlay.IsRunning;
        ConditioningControlPanel.Services.CoreBubbles.Start();
        var released = false;
        void Release() { if (released) return; released = true; if (--_bubbleHolds == 0 && _bubbleOwns) { _bubbleOwns = false; ConditioningControlPanel.Services.CoreBubbles.Stop(); } }
        var timer = DispatcherTimer.RunOnce(Release, TimeSpan.FromMilliseconds(Math.Max(50, durationMs)));
        if (ct.CanBeCanceled) ct.Register(() => Dispatcher.UIThread.Post(() => { timer.Dispose(); Release(); }));
    });
    private static (double start, double end)? Resolve(EnhancementDispatchContext ctx, string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        var item = ctx.Enhancement.TimelineItems.FirstOrDefault(i => i.Kind == TimelineItemKind.Rule && i.Id == id && i.Duration > 0 && i.Duration < double.MaxValue);
        if (item != null) return (item.Start, item.Start + item.Duration);
        var region = ctx.Enhancement.Regions.FirstOrDefault(r => r.Id == id);
        return region == null ? null : (region.Start, region.End);
    }
    private static async Task Haptic(TriggerHapticAction action)
    {
        var service = CoreHaptics.Service;
        if (service == null) return;
        if (action.Phase == EffectPhase.Stop) { await service.StopAsync(); return; }
        IList<double[]>? frames = action.CustomPattern;
        if ((frames == null || frames.Count == 0) && action.PatternName != null && StockHapticPatterns.TryGet(action.PatternName, out var named)) frames = named;
        if (frames == null || !service.Settings.Enabled || !service.IsConnected) return;
        var samples = StockHapticPatterns.Sample(frames, action.Intensity, action.DurationMs);
        if (samples.Length == 0) return;
        if (action.Phase == EffectPhase.Restart) await service.StopAsync();
        await service.SetSyncPatternAsync(samples, action.DurationMs, action.Target);
    }
}

// WPF webcam events are forwarded only for the lifetime of a bound engine.
internal sealed class BrowserEnhancementWebcam : IEnhancementWebcam, IDisposable
{
    private readonly WebcamTracker _tracker = WebcamTracker.Instance;
    public event Action? OnBlink, OnMouthOpen, OnFaceLost, OnFaceFound;
    public event Action<double, double>? OnGazeMove;
    public BrowserEnhancementWebcam()
    {
        _tracker.OnBlink += Blink; _tracker.OnMouthOpen += Mouth; _tracker.OnFaceLost += Lost;
        _tracker.OnFaceFound += Found; _tracker.OnGazeMove += Gaze;
    }
    private void Blink() => OnBlink?.Invoke();
    private void Mouth() => OnMouthOpen?.Invoke();
    private void Lost() => OnFaceLost?.Invoke();
    private void Found() => OnFaceFound?.Invoke();
    private void Gaze(global::Avalonia.Point p) => OnGazeMove?.Invoke(p.X, p.Y);
    public void Dispose()
    {
        _tracker.OnBlink -= Blink; _tracker.OnMouthOpen -= Mouth; _tracker.OnFaceLost -= Lost;
        _tracker.OnFaceFound -= Found; _tracker.OnGazeMove -= Gaze;
    }
}
