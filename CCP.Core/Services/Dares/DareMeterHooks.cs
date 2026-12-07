using System;
using ConditioningControlPanel.Services.Friends;
using Serilog;

namespace ConditioningControlPanel.Services.Dares;

/// <summary>What the meter hooks read and watch on a head (WPF or Avalonia). Tests hand in a fake.</summary>
public interface IDareMeterHost
{
    DareLive ReadLive();
    IUiTimer CreateTimer();
    IDisposable Subscribe(Action<int> onFlash, Action onBubble);
}

/// <summary>
/// The app's hook points into the meter (CONTRACT.md "Counting"): flash images on screen
/// (one per image of the batch), bubbles popped, a finished session (<see cref="DareTaps.SessionFinished"/>),
/// and a 1 s sampler for the clocks (engine or session minutes, video minutes) plus the 500 ms camera
/// check. Both timers run only while a bet is inside its window; nothing here costs anything while no
/// bet is counting. Lives on the UI thread.
/// </summary>
public sealed class DareMeterHooks : IDisposable
{
    private readonly DareMeter _meter;
    private readonly IDareMeterHost _host;
    private readonly Func<DateTimeOffset> _now;
    private readonly DareCameraCheck _camera;
    private IUiTimer? _sampler;
    private IUiTimer? _cameraTimer;
    private IDisposable? _sub;
    private DateTimeOffset _lastSample;
    private bool _attached;
    private bool _stopped;
    private bool _disposed;

    public DareMeterHooks(DareMeter meter, IDareMeterHost host, IDareCameraProbe camera, Func<DateTimeOffset>? now = null)
    {
        _meter = meter;
        _host = host;
        _now = now ?? (() => ServerClock.UtcNow);
        _camera = new DareCameraCheck(camera);
    }

    public DareCameraState CameraState => _camera.State;

    public void Attach()
    {
        if (_attached) return;
        _attached = true;
        try { _sub = _host.Subscribe(OnFlash, OnPop); }
        catch (Exception ex) { Log.Debug("Dares host hooks failed: {E}", ex.Message); }
        DareTaps.SessionFinished += OnSession;
    }

    /// <summary>The bets changed: start the timers if anything is inside its window.</summary>
    public void Wake()
    {
        if (_disposed) return;
        _stopped = false;
        if (!_meter.AnyInWindow(_now())) return;
        if (_sampler == null)
        {
            _lastSample = _now();
            _sampler = _host.CreateTimer();
            _sampler.Interval = TimeSpan.FromSeconds(1);
            _sampler.Tick += (_, _) => SampleTick();
            _sampler.Start();
        }
    }

    /// <summary>Safety stop (panic or Lockdown end): halt timers, release any camera we opened, ignore late events until next <see cref="Wake"/>.</summary>
    public void StopCounting()
    {
        _stopped = true;
        _sampler?.Stop();
        _sampler = null;
        StopCamera();
        _meter.Save();
    }

    private void SampleTick()
    {
        if (_stopped || _disposed) return;
        var now = _now();
        if (!_meter.AnyInWindow(now))
        {
            _sampler?.Stop();
            _sampler = null;
            StopCamera();
            _meter.Save();
            return;
        }
        var live = SafeLive();
        _meter.Sample((now - _lastSample).TotalSeconds, live, now);
        _lastSample = now;
        if (_cameraTimer == null && _meter.CameraWanted(now, live))
        {
            _cameraTimer = _host.CreateTimer();
            _cameraTimer.Interval = TimeSpan.FromMilliseconds(DareGrammar.CameraSampleMs);
            _cameraTimer.Tick += (_, _) =>
            {
                if (_stopped || _disposed || !_camera.Step(_meter, SafeLive(), _now())) StopCamera();
            };
            _cameraTimer.Start();
        }
    }

    private DareLive SafeLive()
    {
        try { return _host.ReadLive(); }
        catch { return default; }
    }

    private void StopCamera()
    {
        _cameraTimer?.Stop();
        _cameraTimer = null;
        try { _camera.Step(_meter, default, _now()); } catch { }
    }

    private void OnFlash(int count)
    {
        if (_stopped || _disposed) return;
        try { _meter.NotePics(Math.Max(1, count), _now()); }
        catch (Exception ex) { Log.Debug("Dares flash count failed: {E}", ex.Message); }
    }

    private void OnPop()
    {
        if (_stopped || _disposed) return;
        try { _meter.NoteBubbles(1, _now()); }
        catch (Exception ex) { Log.Debug("Dares bubble count failed: {E}", ex.Message); }
    }

    private void OnSession(Models.SessionDifficulty d)
    {
        if (_stopped || _disposed) return;
        _meter.NoteSession(d, _now());
        _meter.Save();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopCounting();
        try { _sub?.Dispose(); } catch { }
        _sub = null;
        DareTaps.SessionFinished -= OnSession;
    }
}
