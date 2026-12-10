using System;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Compositor;
using ConditioningControlPanel.Services.Safety;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

/// <summary>WPF OverlayService.PulseOverlays: double active overlays for one second, then
/// restore current settings/session opacity (#535). No settings writes and no new windows.
/// An active Brain Drain blur doubles too (strength x2, capped 200; WPF OverlayService.cs:675-688).</summary>
internal static class OverlayPulse
{
    internal static TimeProvider Clock = TimeProvider.System;
    private static BeatLoop? _timer;   // rides an overlay window's shared beat; parks (and cancels) when it hides
    private static DateTimeOffset _started;
    private static global::Avalonia.Controls.Window? _owner;
    private static EventHandler? _closed;
    private static bool _pink, _spiral, _drain, _gentle;
    private static double _riseMs, _fadeMs;
    internal static bool IsPulsing => _timer != null;
    // WPF OverlayService.cs:674 _isRunning: AI (SpiralCommand.cs:30-34) and remote starts count, a remote stop ends it.
    private static bool ServiceRunning => PinkFilterOverlay.PulseHold || (!RemoteCommands.OverlaysStopped
        && (PinkFilterOverlay.AiHold || RemoteCommands.OverlayRunning || CoreSession.IsEngineRunning
            || App.Sessions is { IsRunning: true, IsPaused: false }));

    internal static void PulseOverlays()
    {
        if (!ServiceRunning) return;
        var s = CoreSettings.Current;
        var pink = s.PinkFilterEnabled && PinkFilterOverlay.IsShowing;
        var spiral = s.SpiralEnabled && SpiralOverlay.IsShowing;
        var drain = s.BrainDrainEnabled && BrainDrainOverlay.IsShowing;
        if (!pink && !spiral && !drain) return;
        global::Avalonia.Controls.Window? owner = pink ? PinkFilterOverlay.Shown[0] : spiral ? SpiralOverlay.PulseOwner : BrainDrainOverlay.Active[0];
        if (owner == null) return;
        Cancel();
        (_pink, _spiral, _drain) = (pink, spiral, drain);
        _gentle = GentleVisuals.On;
        _fadeMs = GentleVisuals.FadeMs(0);
        _riseMs = GentleVisuals.RiseMs((int)_fadeMs);
        _started = Clock.GetUtcNow();
        var loop = _timer = new BeatLoop(owner, _ => Tick()) { OnParked = Cancel };
        _owner = owner;
        _closed = (_, _) => { if (_timer == loop) Cancel(); };
        owner.Closed += _closed;   // a closed owner beats no more: restore the other overlay now
        Apply(_gentle ? 0 : 1);
        _timer.Start();
    }

    internal static void Tick()
    {
        if (_timer == null) return;
        var ms = (Clock.GetUtcNow() - _started).TotalMilliseconds;
        var total = _gentle ? GentleFade.PulseTotalMs(_riseMs, 1000, _fadeMs) : 1000;
        if (ms >= total || !ServiceRunning) { Cancel(); return; }
        Apply(_gentle ? GentleFade.PulseEnvelope(ms, _riseMs, 1000, _fadeMs) : 1);
    }

    private static void Apply(double? weight)
    {
        if (_pink) PinkFilterOverlay.SetPulse(CoreSettings.Current.PinkFilterEnabled && PinkFilterOverlay.IsShowing ? weight : null);
        if (_spiral) SpiralOverlay.SetPulse(CoreSettings.Current.SpiralEnabled && SpiralOverlay.IsShowing ? weight : null);
        if (_drain) BrainDrainOverlay.SetPulse(CoreSettings.Current.BrainDrainEnabled && BrainDrainOverlay.IsShowing ? weight : null, slam: !_gentle);
    }

    internal static void Cancel()
    {
        if (_owner != null) _owner.Closed -= _closed;
        _owner = null;
        _closed = null;
        _timer?.Stop();
        _timer = null;
        Apply(null);
        _pink = _spiral = _drain = false;
    }
}
