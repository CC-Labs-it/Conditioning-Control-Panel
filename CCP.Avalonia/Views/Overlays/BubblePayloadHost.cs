using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.Notifications;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

/// <summary>Ambient bubble effects only; chaos payout owns the run path.</summary>
internal static class BubblePayloadHost
{
    private static readonly List<IDisposable> Waiting = new();
    private static readonly object BouncingTextOwner = new();
    private static int _htLinkSessionGeneration;
    private static Windows.MainShellWindow? _htLinkShell;
    private static Window? _whisperHost;

    internal static Func<Window?> HostProvider = () =>
        (global::Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    internal static bool HtLinkOwnedActive =>
        _htLinkSessionGeneration != 0
        && Services.Browser.BrowserMediaSession.Shared.SessionGeneration == _htLinkSessionGeneration
        && Services.Browser.BrowserMediaSession.Shared.Owner == Services.Browser.BrowserMediaSession.MediaOwner.Chaos;

    internal static void Stop()
    {
        BubbleOverlay.Payloads.Stop();
        foreach (var timer in Waiting) timer.Dispose();
        Waiting.Clear();
        StopMelt();
        StopHtLink();
        StopBouncingText();
        StopWhisper();
    }

    // WPF EffectPayloadFiring.cs:71-102: the Brain Drain bubble's timed drain is ten seconds of the real drain
    // (OverlayService.ShowOverlayTimed -> StartBrainDrainBlur, melt at Full motion). It goes through BrainDrainOverlay
    // wherever this desktop can show one (frames on Windows, KWin's own blur on Linux); only a desktop with neither
    // keeps the milky veil FirstShowEffects.cs:89-99 uses (docs/avalonia-decisions.html#2026-11-24-bubble-brain-drain-veil).
    private static readonly List<TintOverlayWindow> MeltWindows = new();
    private static readonly List<IDisposable> _meltTimers = new();
    private static int _meltGeneration;
    // WPF OverlayService.cs:34,42: timed holds and one sustained (Deeper band) hold share the one drain;
    // it closes when the last of them lets go, or at once on panic (Stop -> StopMelt).
    private static int _drainTimedHolds;
    private static bool _drainSustained;
    internal static bool MeltActive { get; private set; }
    internal static bool DrainSustained => _drainSustained;
    internal static IReadOnlyList<TintOverlayWindow> Melt => MeltWindows;
    // WPF EffectPayloadFiring.cs:80: the player's own drain loop, or any drain visual already up (BrainDrainVisualUp).
    internal static Func<bool> UserDrainUp = () => Platform.BrainDrainPlayer.Instance?.IsRunning == true || BrainDrainOverlay.IsShowing;
    /// <summary>True where the real drain can come up (BrainDrainOverlay); false falls back to the veil.</summary>
    internal static Func<bool> DrainBlur = () => BrainDrainOverlay.CanShow;
    /// <summary>A drain of either kind can run here (Deeper's Supports gate).</summary>
    internal static bool DrainCanRun => DrainBlur() || DrainVeilCanRun;
    /// <summary>WPF TimedBrainDrainActive across both routes.</summary>
    internal static bool TimedDrainActive => MeltActive || BrainDrainOverlay.TimedActive;
    internal static bool SkipPlatformChecksForTests;
    /// <summary>The veil's own platform gate (OpenVeil below): Windows always, Linux only with an X display.</summary>
    internal static bool DrainVeilCanRun => SkipPlatformChecksForTests || DrainVeilPlatform();
    internal static Func<bool> DrainVeilPlatform = () => Platform.X11Overlay.IsAvailable;

    internal static void BrainDrainMelt(Visual host)
    {
        if (!BrainDrainBubble.ShouldPlayOverlay(TimedDrainActive, UserDrainUp()))
        { Log.Information("Bubble: brain drain pop paid XP only - a drain is already up"); return; }
        var strength = CoreSettings.Current.BrainDrainBlurStrength;
        if (CoreSettings.Current.BrainDrainDisableVisualBlur)
        { Log.Information("Bubble: brain drain pop paid XP only - screen blur is disabled"); return; }
        if (BrainDrainVisualPolicy.IsSilent(strength))
        { Log.Information("Bubble: brain drain pop paid XP only - the blur dial is at 0"); return; }
        // WPF: ShowOverlayTimed(OverlayKindFor(MotionFx.Level), 10 s, OverlayOpacity(dial)) -> StartBrainDrainBlur(max(1, %)).
        var kind = BrainDrainBubble.OverlayKindFor(MotionLevelNow());
        if (DrainBlur() && BrainDrainOverlay.ShowTimed(host, DrainPercent(BrainDrainBubble.OverlayOpacity(strength)),
                kind == BrainDrainBubble.MeltKind, BrainDrainBubble.OverlayMs))
        { Log.Debug("Bubble: brain drain {Kind} for {Ms} ms", kind, BrainDrainBubble.OverlayMs); return; }
        // FirstShowEffects.cs:89: 70/255 at the dial's 70, so the veil scales the same way.
        if (!OpenVeil(host, BrainDrainBubble.OverlayOpacity(strength) * 0.4)) return;
        BrainDrainOverlay.NoteEmiOn(DrainPercent(BrainDrainBubble.OverlayOpacity(strength)), kind == BrainDrainBubble.MeltKind);
        Log.Debug("Bubble: brain drain {Kind} veil for {Ms} ms", BrainDrainBubble.OverlayKindFor(CoreSettings.Current.MotionLevel), BrainDrainBubble.OverlayMs);
        AddTimedHold(BrainDrainBubble.OverlayMs);
    }

    // WPF RealActionDispatcher.cs:226-273 -> OverlayService.cs:1009-1010,1101-1106 (timed), :1213-1251 (sustained),
    // :1291-1296 (hide), :1340-1346 (ramp): a Deeper "braindrain" / "braindrain_melt" band. WPF hands the band's
    // 0..1 opacity to StartBrainDrainBlur as its strength; the veil takes it the way the bubble's
    // OverlayOpacity does (x 0.4). A drain the user already runs wins, as StartBrainDrainBlur early-returns.
    private static double DeeperAlpha(double opacity) => Math.Clamp(opacity, 0.01, 1) * 0.4;
    /// <summary>WPF ShowOverlayTimed: opacityPercent = (int)Clamp(opacity x 100, 0, 100), then StartBrainDrainBlur(max(1, %)).</summary>
    internal static int DrainPercent(double opacity) => Math.Max(1, (int)Math.Clamp(opacity * 100.0, 0, 100));
    private static bool IsMelt(string? kind) => kind == ConditioningControlPanel.Models.Deeper.OverlayKinds.BrainDrainMelt;
    /// <summary>WPF ShowOverlayTimed "braindrain" / "braindrain_melt": the real drain where there is one (it rides a drain
    /// already up); the veil otherwise, where the player's own drain wins as before.</summary>
    internal static void DeeperDrainTimed(Visual host, int durationMs, double opacity, string? kind = null)
    {
        if (CoreSettings.Current.BrainDrainDisableVisualBlur) return;
        if (DrainBlur() && BrainDrainOverlay.ShowTimed(host, DrainPercent(opacity), IsMelt(kind), durationMs)) return;
        if (UserDrainUp() || !OpenVeil(host, DeeperAlpha(opacity))) return;
        BrainDrainOverlay.NoteEmiOn(DrainPercent(opacity), IsMelt(kind));
        AddTimedHold(durationMs);
    }
    internal static void DeeperDrainHold(Visual host, double opacity, string? kind = null)
    {
        if (CoreSettings.Current.BrainDrainDisableVisualBlur) return;
        if (DrainBlur() && BrainDrainOverlay.HoldSustained(host, DrainPercent(opacity), IsMelt(kind))) return;
        if (UserDrainUp() || !OpenVeil(host, DeeperAlpha(opacity))) return;
        BrainDrainOverlay.NoteEmiOn(DrainPercent(opacity), IsMelt(kind));
        _drainSustained = true;
    }
    /// <summary>A ramp repaints a live hold and never reopens a released one (WPF OverlayService.cs:1247,1319-1362):
    /// on the real drain WPF maps it to max(1, round(opacity x 100)).</summary>
    internal static bool DeeperDrainRamp(double opacity)
    {
        if (CoreSettings.Current.BrainDrainDisableVisualBlur) return false;
        if (BrainDrainOverlay.SustainedHeld)
            return BrainDrainOverlay.RampSustained(Math.Max(1, (int)Math.Round(Math.Clamp(opacity, 0, 1) * 100)));
        if (!_drainSustained || !MeltActive) return false;
        foreach (var w in MeltWindows) w.SetTint(236, 228, 244, DeeperAlpha(opacity));
        return true;
    }
    internal static void DeeperDrainRelease()
    {
        if (BrainDrainOverlay.SustainedHeld) BrainDrainOverlay.ReleaseSustained();
        _drainSustained = false;
        if (MeltActive && _drainTimedHolds <= 0) StopMelt();
    }

    /// <summary>WPF MotionFx.Level: the motion setting capped by the OS preference and Gentle Visuals.</summary>
    internal static Func<ConditioningControlPanel.Models.MotionLevel> MotionLevelNow = () => global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.Level;

    private static void AddTimedHold(int ms)
    {
        var generation = _meltGeneration;
        _drainTimedHolds++;
        IDisposable? timer = null;
        timer = DispatcherTimer.RunOnce(() =>
        {
            if (timer != null) _meltTimers.Remove(timer);
            if (generation != _meltGeneration) return;
            if (--_drainTimedHolds <= 0 && !_drainSustained) StopMelt();
        }, TimeSpan.FromMilliseconds(Math.Max(50, ms)));
        _meltTimers.Add(timer);
    }

    /// <summary>Opens the veil on the content screens, or retints the open one. False when it cannot show.</summary>
    private static bool OpenVeil(Visual host, double alpha)
    {
        if (MeltActive) { foreach (var w in MeltWindows) w.SetTint(236, 228, 244, alpha); return true; }
        if (!DrainVeilCanRun || CoreSettings.Current.BrainDrainDisableVisualBlur) return false;
        MeltActive = true;
        ++_meltGeneration;
        _veilSettings = CoreSettings.Current;
        _veilSettings.PropertyChanged += VeilPreferenceChanged;
        _veilService = CoreSettings.Service;
        if (_veilService != null) _veilService.CurrentReplaced += VeilSettingsReplaced;
        // WPF Compositor/BrainDrainLayer.cs:397-403 / Notifications/OverlayService.cs:2407-2414: only the "Show content on" screens.
        var screens = Features.ScreenList.Enumerate(host);
        var s = CoreSettings.Current;
        var primary = Math.Max(0, screens.ToList().FindIndex(x => x.IsPrimary));
        foreach (var i in PinkFilterOverlay.ResolveScreenIndices(Services.UI.MonitorTarget.FollowGlobal, s.GlobalTargetMonitor, s.DualMonitorEnabled, screens.Count, primary))
        {
            var w = new TintOverlayWindow();
            w.PlaceOn(screens[i]);
            w.SetTint(236, 228, 244, alpha);
            // Gentle visuals: the veil rises over the Gentle fade instead of appearing at once (PinkFilterOverlay's rule).
            var gentle = ConditioningControlPanel.Services.Safety.GentleVisuals.On;
            if (gentle) w.Opacity = 0;
            w.Show();
            MeltWindows.Add(w);
            if (gentle)
            {
                w.Transitions = new global::Avalonia.Animation.Transitions { new global::Avalonia.Animation.DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromSeconds(ConditioningControlPanel.Services.Safety.GentleVisuals.FadeSeconds) } };
                Dispatcher.UIThread.Post(() => { if (MeltWindows.Contains(w)) w.Opacity = 1; });
            }
            if (!SkipPlatformChecksForTests && (!Platform.X11Overlay.SetClickThrough(w, true)
                || w.ActualTransparencyLevel == WindowTransparencyLevel.None)) { StopMelt(); return false; }
        }
        return true;
    }

    // A standalone veil can outlive the engine or run without a blur host.
    private static global::ConditioningControlPanel.Models.AppSettings? _veilSettings;
    private static SettingsService? _veilService;
    private static void VeilPreferenceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(global::ConditioningControlPanel.Models.AppSettings.BrainDrainDisableVisualBlur))
            VeilSettingsReplaced();
    }

    private static void VeilSettingsReplaced()
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(VeilSettingsReplaced); return; }
        if (!MeltActive) return;
        var current = CoreSettings.Current;
        if (current.BrainDrainDisableVisualBlur) { StopMelt(); return; }
        if (ReferenceEquals(current, _veilSettings)) return;
        if (_veilSettings != null) _veilSettings.PropertyChanged -= VeilPreferenceChanged;
        _veilSettings = current;
        current.PropertyChanged += VeilPreferenceChanged;
    }

    internal static void StopMelt()
    {
        if (_veilSettings != null) _veilSettings.PropertyChanged -= VeilPreferenceChanged;
        if (_veilService != null) _veilService.CurrentReplaced -= VeilSettingsReplaced;
        _veilSettings = null;
        _veilService = null;
        _meltGeneration++;
        foreach (var t in _meltTimers) t.Dispose();
        _meltTimers.Clear();
        _drainTimedHolds = 0;
        _drainSustained = false;
        if (MeltActive) BrainDrainOverlay.NoteEmiOff();   // the veil stands in for the drain: WPF StopBrainDrainBlur
        MeltActive = false;
        foreach (var w in MeltWindows)
        {
            try { w.Close(); } catch (Exception ex) { Log.Debug("Bubble: melt close failed: {E}", ex.Message); }
        }
        MeltWindows.Clear();
    }

    // WPF Services/Chaos/EffectPayload.cs:262-294: one-shot HypnoTube takeover in the embedded browser,
    // respecting browser media deferral, offline mode, lock-card occupancy and engine availability.
    private static void OnHtLinkShellClosed(object? sender, EventArgs e) => StopHtLink(shellClosed: true);

    private static void FireHtLink()
    {
        var media = Services.Browser.BrowserMediaSession.Shared;
        if (media.ShouldDeferNewVideo)
        {
            Log.Debug("HtLinkPayload: browser media active (or in cool-off) - skipping");
            return;
        }
        var url = Chaos.HtLinkPool.PickRandom();
        if (CoreSettings.Current.OfflineMode || string.IsNullOrWhiteSpace(url)
            || Windows.MainShellWindow.Current is not { HasBrowserEngine: true, PlatformImpl: not null } shell)
            return;
        if (!media.BeginTakeover(Services.Browser.BrowserMediaSession.MediaOwner.Chaos,
                () => Windows.LockCardWindow.InteractionBusy))
            return;
        var sessionGen = media.SessionGeneration;
        ClearHtLinkTracking();
        _htLinkSessionGeneration = sessionGen;
        _htLinkShell = shell;
        shell.Closed += OnHtLinkShellClosed;
        bool opened = false;
        try { opened = shell.NavigateToUrlInBrowser(url, autoPlayFullscreen: true, userInitiated: false); }
        catch (Exception ex) { Log.Debug("HtLinkPayload: {E}", ex.Message); }
        if (!opened)
        {
            if (_htLinkSessionGeneration == sessionGen) ClearHtLinkTracking();
            if (media.SessionGeneration == sessionGen && media.Owner == Services.Browser.BrowserMediaSession.MediaOwner.Chaos)
                media.OnMediaStopped("bubble-browser-unavailable");
        }
    }

    private static void ClearHtLinkTracking()
    {
        if (_htLinkShell != null)
        {
            _htLinkShell.Closed -= OnHtLinkShellClosed;
            _htLinkShell = null;
        }
        _htLinkSessionGeneration = 0;
    }

    private static void StopHtLink(bool shellClosed = false)
    {
        var shell = _htLinkShell;
        var gen = _htLinkSessionGeneration;
        ClearHtLinkTracking();
        if (gen == 0) return;
        var media = Services.Browser.BrowserMediaSession.Shared;
        if (media.SessionGeneration != gen) return;
        // MainShellWindow.OnClosing runs ChaosRunHost.ForceShutdown() -> media.ForceEnd() before Closed fires,
        // clearing media.Owner while deferring TearDownTakeover; still tear down the closing shell synchronously.
        if (media.Owner != Services.Browser.BrowserMediaSession.MediaOwner.Chaos
            && !(shellClosed && media.Owner == null))
            return;
        if (shell != null && Dispatcher.UIThread.CheckAccess())
        {
            try { shell.EndWebVideoTakeover(); }
            catch (Exception ex) { Log.Debug("Bubble: HT link teardown failed: {E}", ex.Message); }
            finally { media.OnMediaStopped("bubble-stop"); }
        }
        else
        {
            media.ForceEnd("bubble-stop");
        }
    }

    // WPF Services/Chaos/EffectPayload.cs:330-389: one-shot bouncing affirmation reusing BouncingTextOverlay
    // under a bubble owner token so Stop/panic tears it down without hijacking a user-started bouncer.
    private static void StopBouncingText() => Chaos.ChaosBouncingTextEffect.StopOwned(BouncingTextOwner);

    // WPF Services/Chaos/EffectPayload.cs:296-308: one-shot subliminal whisper reusing the subliminal audio/card
    // path under its own owner so Stop/close/panic tears it down without mutating SubliminalEnabled.
    private static void OnWhisperHostClosed(object? sender, EventArgs e) => StopWhisper();

    private static void FireWhisper(Window? host)
    {
        if (host is { PlatformImpl: null }) return;
        if (CoreSubliminal.PickPhrase() is not { } phrase) return;
        StopWhisper();
        if (host != null) { _whisperHost = host; host.Closed += OnWhisperHostClosed; }
        SubliminalWhisperShow.BubbleWhisper(phrase, host);
    }

    private static void StopWhisper()
    {
        if (_whisperHost != null) { _whisperHost.Closed -= OnWhisperHostClosed; _whisperHost = null; }
        SubliminalWhisperShow.StopBubbleWhisper();
    }

    // WPF FireAmbientPayload: fires whether or not the bubble service runs; only a payload held through gif rain
    // rechecks _isRunning || _chaosActive. Nothing fires in the post-panic quiet (stricter here, kept).
    internal static void Run(EffectPayload payload) => BubbleOverlay.Payloads.Run(payload,
        () => BubbleOverlay.IsRunning || Chaos.ChaosRunHost.IsActive, () => CoreEngine.Video?.IsPlaying == true,
        () => Chaos.ChaosGifCascadeOverlay.IsRaining,
        a => Dispatcher.UIThread.Post(a, DispatcherPriority.Background),
        a => WaitForRain(a, $"bubble {payload.Kind} payload"), p => Fire(p),
        ConditioningControlPanel.Services.Safety.PanicAftermath.TriggersSilenced);

    private static void WaitForRain(Action action, string tag)
    {
        IDisposable? handle = null;
        handle = Chaos.ChaosGifCascadeOverlay.RunWhenClearHandle(
            () => { if (handle != null) Waiting.Remove(handle); action(); },
            TimeSpan.FromSeconds(90),
            tag,
            onExpired: () => { if (handle != null) Waiting.Remove(handle); });
        if (handle != null) Waiting.Add(handle);
    }

    internal static void Fire(EffectPayload payload)
    {
        var host = HostProvider();
        if (host == null && payload is FlashPayload or OverlayPayload or BrainDrainMeltPayload or BouncingTextPayload) return;
        switch (payload)
        {
            case FlashPayload p:
                var (amount, duration, size) = p.ResolveBurst(CoreSettings.Current);
                // WPF EffectPayload.cs:104-108: a bubble that showed a picture delivers that picture.
                FlashOverlay.TriggerOwned(host!, amount, duration, size, p.Ambient, null, delivery: FlashOverlay.DeliveryOf(p));
                break;
            // WPF EffectPayloadFiring.cs:46 FlashSubliminal(): the card always shows, even under Afterglow alone.
            case SubliminalPayload:
                SubliminalWhisperShow.FlashOneShot();
                break;
            case AudioPayload:
                FireWhisper(host);
                break;
            case BambiFreezePayload: CoreSubliminal.TriggerBambiFreeze(); break;
            case OverlayPayload p when p.OverlayKind == "braindrain":
                if (p.BraindrainOpacity is { } opacity)
                    ChaosFlashOverlay.Show(host!, (int)(p.Scale(1500, 4500) * EffectPayload.GlobalDurationMult * p.DurationMult), opacity);
                else ChaosFlashOverlay.Show(host!);
                break;
            case OverlayPayload p:
                var ms = (int)(p.Scale(1500, 4500) * EffectPayload.GlobalDurationMult * p.DurationMult);
                if (p.OverlayKind == "pink_filter") PinkFilterOverlay.ShowTimed(host!, ms, p.ScaleD(0.25, 0.70));
                else if (p.OverlayKind == "spiral") SpiralOverlay.ShowTimed(host!, ms, p.ScaleD(0.25, 0.70));
                break;
            // WPF EffectPayload.cs:250 / VideoService.cs:2311: a popped bubble is user-earned, so a
            // visible For You feed does not hold it (only scheduled and other non-earned videos wait).
            case BrainDrainMeltPayload: BrainDrainMelt(host!); break;
            case VideoPayload: CoreEngine.Video?.Trigger(silentIfEmpty: true, userEarned: true); break;
            case HtLinkPayload:
                FireHtLink();
                break;
            case BouncingTextPayload:
                Chaos.ChaosBouncingTextEffect.Start(host!, BouncingTextOwner);
                break;
            case GifCascadePayload:
                Chaos.ChaosGifCascadeOverlay.Show(GifCascadePayload.SPAWN_RATE_PER_SEC,
                    GifCascadePayload.DURATION_SEC * EffectPayload.GlobalDurationMult,
                    GifCascadePayload.GIF_SIZE, GifCascadePayload.FALL_SPEED, GifCascadePayload.OPACITY, GifCascadePayload.START_SCALE);
                break;
            default:
                Log.Warning("Bubble: unknown payload {Payload}", payload.DisplayName);
                break;
        }
    }
}
