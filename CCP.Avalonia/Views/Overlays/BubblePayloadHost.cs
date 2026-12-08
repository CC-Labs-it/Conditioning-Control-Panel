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

    // WPF EffectPayloadFiring.cs:71-102: the Brain Drain bubble's timed drain. On X11 this head has no capture
    // that leaves out its own overlay windows, so the drain is the milky veil FirstShowEffects.cs:89-99 uses
    // (docs/avalonia-decisions.html#2026-11-24-bubble-brain-drain-veil).
    private static readonly List<TintOverlayWindow> MeltWindows = new();
    private static IDisposable? _meltTimer;
    private static int _meltGeneration;
    internal static bool MeltActive { get; private set; }
    internal static IReadOnlyList<TintOverlayWindow> Melt => MeltWindows;
    internal static Func<bool> UserDrainUp = () => Platform.BrainDrainPlayer.Instance?.IsRunning == true;
    internal static bool SkipPlatformChecksForTests;

    internal static void BrainDrainMelt(Visual host)
    {
        if (!BrainDrainBubble.ShouldPlayOverlay(MeltActive, UserDrainUp()))
        { Log.Information("Bubble: brain drain pop paid XP only - a drain is already up"); return; }
        var strength = CoreSettings.Current.BrainDrainBlurStrength;
        if (BrainDrainVisualPolicy.IsSilent(strength))
        { Log.Information("Bubble: brain drain pop paid XP only - the blur dial is at 0"); return; }
        if (!SkipPlatformChecksForTests && !Platform.X11Overlay.IsAvailable) return;
        MeltActive = true;
        var generation = ++_meltGeneration;
        // FirstShowEffects.cs:89: 70/255 at the dial's 70, so the veil scales the same way.
        var alpha = BrainDrainBubble.OverlayOpacity(strength) * 0.4;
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
                || w.ActualTransparencyLevel == WindowTransparencyLevel.None)) { StopMelt(); return; }
        }
        Log.Debug("Bubble: brain drain {Kind} veil for {Ms} ms", BrainDrainBubble.OverlayKindFor(CoreSettings.Current.MotionLevel), BrainDrainBubble.OverlayMs);
        _meltTimer?.Dispose();
        _meltTimer = DispatcherTimer.RunOnce(() => { if (generation == _meltGeneration) StopMelt(); }, TimeSpan.FromMilliseconds(BrainDrainBubble.OverlayMs));
    }

    private static void StopMelt()
    {
        _meltGeneration++;
        _meltTimer?.Dispose();
        _meltTimer = null;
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

    internal static void Run(EffectPayload payload) => BubbleOverlay.Payloads.Run(payload,
        () => BubbleOverlay.IsRunning, () => CoreEngine.Video?.IsPlaying == true,
        () => Chaos.ChaosGifCascadeOverlay.IsRaining,
        a => Dispatcher.UIThread.Post(a, DispatcherPriority.Background),
        a => WaitForRain(a, $"bubble {payload.Kind} payload"), p => Fire(p));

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
            case SubliminalPayload:
                if (CoreSubliminal.PickPhrase() is { } phrase) CoreSubliminal.ShowProvider?.Invoke(phrase);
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
