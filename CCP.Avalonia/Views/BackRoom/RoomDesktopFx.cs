using System;
using System.Collections.Generic;
using System.Threading;
using Avalonia;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.BackRoom;
using ConditioningControlPanel.Services.BackRoom.Overlays;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.BackRoom;

/// <summary>
/// The desktop half of WPF BackRoomFxServices (Services/BackRoom/BackRoomFxServices.cs:125-134, 262-349): the room's
/// flash-burst with its authored look, the Brain Drain haze and melt, the wash, gif-from, the Loom spiral and the
/// tunnel. Every seam is a field so tests can watch what a room asks for without a desktop. UI thread only.
/// </summary>
internal sealed class RoomDesktopFx
{
    /// <summary>A room's one-shot flash: amount, duration ms (null keeps the player's), size %, the look, its owner.</summary>
    internal Action<int, int?, int, BurstLook, CancellationTokenSource> Burst;
    internal Action<CancellationTokenSource> StopBurst = FlashOverlay.StopOwned;
    /// <summary>The drain: hold at a strength with its kind ("braindrain" or "braindrain_melt", WPF ShowOverlaySustained),
    /// repaint a live hold, let go.</summary>
    internal Action<double, string> DrainHold;
    internal Action<double> DrainRamp = o => BubblePayloadHost.DeeperDrainRamp(o);
    internal Action DrainRelease = BubblePayloadHost.DeeperDrainRelease;
    internal Action<FxRgb, double, string?, PxRect?, Action> WashShow = (c, p, path, px, shown) => RoomWashOverlay.Show(c, p, path, px, shown);
    internal Action StopWash = RoomWashOverlay.Stop;
    internal Action<string, double, FxFromTarget, int, double, double, Action> GifFromShow =
        (path, aspect, target, ms, scale, dim, shown) => RoomGifFromOverlay.Show(path, aspect, target, ms, scale, dim, shown);
    internal Action StopGifFrom = RoomGifFromOverlay.Stop;
    internal Action<string, int, double, bool> Spiral = RoomLoomSpiralOverlay.Show;
    internal Action ReleaseSpiral = RoomLoomSpiralOverlay.Release;
    internal Action StopSpiral = RoomLoomSpiralOverlay.Stop;
    internal Action<double> TunnelSet = RoomTunnelOverlay.Set;
    internal Action TunnelCancel = RoomTunnelOverlay.Cancel;
    internal Func<IReadOnlyList<FxScreenInfo>> Screens = () => RoomOverlayWindow.Screens();

    private readonly Func<BackRoomGif?, string?> _picture;
    private readonly Func<RoomViewport?> _viewport;
    private readonly IFxScheduler _clock;
    private CancellationTokenSource? _flashOwner;
    private long _flashAt = long.MinValue / 2;
    private string? _drainKind;
    private long _drainUntil;
    private IDisposable? _drainTimer, _meltTimer;
    private double _meltPeak;
    private long _meltStart;
    private int _meltMs;

    /// <summary>WPF BackRoomFxServices.MeltRampStepMs: the melt's alpha steps every 100 ms.</summary>
    internal const int MeltRampStepMs = 100;
    /// <summary>WPF BackRoomFxServices.OwnershipMs: StopAll takes back a one-shot only if this room fired it lately.</summary>
    internal const int OwnershipMs = 12000;

    internal RoomDesktopFx(Visual host, Func<BackRoomGif?, string?> picture, Func<RoomViewport?> viewport, IFxScheduler clock)
    {
        _picture = picture;
        _viewport = viewport;
        _clock = clock;
        Burst = (amount, ms, size, look, owner) => FlashOverlay.TriggerOwned(host, amount, ms, size, ambient: false, owner,
            suppressHaptic: true, delivery: null, look: look);
        DrainHold = (o, kind) => BubblePayloadHost.DeeperDrainHold(host, o, kind);
    }

    private long Now => _clock.NowMs;
    private bool Recent(long at) => Now - at < OwnershipMs;
    internal string? DrainKind => _drainKind;

    /// <summary>WPF :125-134: medium images at the authored opacity and gap, peripheral, a Flashes v2 preview,
    /// whatever the player's own Flash sliders say (FlashDuration is seconds; the burst takes milliseconds).</summary>
    public void FlashBurst(int amount, double opacity, int gapMs)
    {
        var s = CoreSettings.Current;
        int? duration = s.FlashDuration > 0 ? s.FlashDuration * 1000 : null;
        _flashAt = Now;
        _flashOwner ??= new CancellationTokenSource();
        Burst(amount, duration, BackRoomFxPlan.FlashSize, new BurstLook(opacity, gapMs, Peripheral: true, PreviewV2: true), _flashOwner);
    }

    /// <summary>The page's rect mapped onto the desktop (WPF Target): the room window's screen, else the primary.</summary>
    internal FxFromTarget Target(FxCssRect? from)
    {
        RoomViewport? vp = null;
        try { vp = _viewport(); } catch (Exception ex) { Log.Debug("[BackRoom] room viewport read: {E}", ex.Message); }
        return BackRoomOverlayMath.MapFrom(from, vp, Screens());
    }

    public void Wash(FxRgb color, double peak, BackRoomGif? picture, Action shown)
        => WashShow(color, peak, _picture(picture), picture == null ? null : Target(null).ScreenPx, shown);

    public bool GifFrom(BackRoomGif gif, FxCssRect? from, int durationMs, double scale, double dim, Action shown)
    {
        if (_picture(gif) is not { } path) return false;
        double aspect = gif.W > 0 && gif.H > 0 ? (double)gif.W / gif.H : 4.0 / 3;
        GifFromShow(path, aspect, Target(from), durationMs, scale, dim, shown);
        return true;
    }

    public void SpiralLoom(string gifPath, int durationMs, double alpha, bool hold, bool slow) => Spiral(gifPath, durationMs, alpha, slow);
    public void ReleaseSpiralLoom() => ReleaseSpiral();
    public void ReleaseBrainDrain() => StopDrain();
    public void Tunnel(double level) => TunnelSet(level);
    public void CancelTunnel() => TunnelCancel();

    /// <summary>WPF :280-311. The haze is the player's own Brain Drain strength at the recipe's fraction, held flat;
    /// the melt ramps from nothing to <paramref name="level"/> over the step. Both let go at the step's end.</summary>
    public void BrainDrain(int durationMs, double level, bool melt)
    {
        var kind = melt ? "braindrain_melt" : "braindrain";
        // WPF :287: a step of the other kind lets the held one go first, so the melt never rides the haze still up.
        if (_drainKind != null && _drainKind != kind) DrainRelease();
        _drainKind = kind;
        StopMeltRamp();
        if (melt)
        {
            _meltPeak = Math.Clamp(level, 0.01, 1.0);
            _meltStart = Now;
            _meltMs = Math.Max(1, durationMs);
            DrainHold(0.01, kind);
            _meltTimer = _clock.After(MeltRampStepMs, MeltTick);
        }
        else
        {
            double strength = Math.Clamp(CoreSettings.Current.BrainDrainIntensity / 100.0 * level, 0.01, 1.0);
            DrainHold(strength, kind);
        }
        _drainUntil = Math.Max(_drainUntil, Now + durationMs);
        _drainTimer?.Dispose();
        _drainTimer = _clock.After((int)Math.Max(50, _drainUntil - Now), StopDrain);
    }

    private void MeltTick()
    {
        _meltTimer = null;
        if (_drainKind == null) return;
        double t = Math.Clamp((Now - _meltStart) / (double)_meltMs, 0, 1);
        try { DrainRamp(Math.Max(0.01, t * _meltPeak)); }
        catch (Exception ex) { Log.Warning(ex, "[BackRoom] melt ramp failed"); }
        if (t < 1) _meltTimer = _clock.After(MeltRampStepMs, MeltTick);
    }

    private void StopMeltRamp()
    {
        _meltTimer?.Dispose();
        _meltTimer = null;
    }

    private void StopDrain()
    {
        _drainTimer?.Dispose();
        _drainTimer = null;
        StopMeltRamp();
        if (_drainKind == null) return;
        _drainKind = null;
        _drainUntil = 0;
        DrainRelease();
    }

    /// <summary>WPF :333-349: every desktop overlay goes now; the room's one-shot flashes only if it fired them in
    /// the last 12 s (the rest of StopAll, rain, words and the glitch, is the sink's).</summary>
    public void StopAll()
    {
        StopDrain();
        StopWash();
        StopGifFrom();
        StopSpiral();
        TunnelCancel();
        if (Recent(_flashAt) && _flashOwner is { } owner) { StopBurst(owner); _flashOwner = null; }
        _flashAt = long.MinValue / 2;
    }
}
