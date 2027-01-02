using System;
using System.Runtime.InteropServices;
using System.Threading;
using ConditioningControlPanel.Services.Awareness;

namespace ConditioningControlPanel.Avalonia.Platform;

// Use only a Quartz activity counter. No event tap, key identities, text,
// pointer positions or per-event timestamps enter this observer.
internal sealed class MacAwarenessInputProbe : IInputProbe
{
    private readonly object _gate = new();
    private readonly Func<int?> _idle;
    private readonly Func<bool> _enabled;
    private readonly Func<bool> _available;
    private readonly Func<uint> _count;
    private readonly bool _automatic;
    private Timer? _timer;
    private int _generation;
    private bool _running, _disposed;
    private uint? _previous;
    private ushort _samples;

    internal MacAwarenessInputProbe() : this(MacDesktopActivity.IdleSeconds, CanSample, ReadCounter, true,
        () => AwarenessObserver.IsEnabled && !X11ActiveWindow.Disabled) { }

    internal MacAwarenessInputProbe(Func<int?> idle, Func<bool> available, Func<uint> count, bool automatic = false,
        Func<bool>? enabled = null)
        => (_idle, _available, _count, _automatic, _enabled) = (idle, available, count, automatic, enabled ?? (() => true));

    private static bool CanSample() =>
        MacPermissionStatus.Read(MacAccess.InputMonitoring) == MacGrant.Granted &&
        IsSecureEventInputEnabled() == 0;

    // https://developer.apple.com/documentation/coregraphics/cgeventsource/counterforeventtype(_:eventtype:)
    private static uint ReadCounter() => CGEventSourceCounterForEventType(0, 10); // combined session, key down
    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    private static extern uint CGEventSourceCounterForEventType(int state, uint type);
    [DllImport("/System/Library/Frameworks/Carbon.framework/Carbon")]
    private static extern byte IsSecureEventInputEnabled();

    public int IdleSeconds
    {
        get
        {
            lock (_gate)
            {
                if (!Enabled()) return -1;
                try
                {
                    var age = _idle();
                    return Enabled() ? age ?? -1 : -1;
                }
                catch { return -1; }
            }
        }
    }

    private void Clear()
    {
        _previous = null;
        _samples = 0;
    }

    private bool Enabled()
    {
        if (!_running) return false;
        try { if (_enabled()) return true; }
        catch { }
        Clear();
        return false;
    }

    private bool Available()
    {
        if (!Enabled()) return false;
        try { if (_available()) return true; }
        catch { }
        Clear();
        return false;
    }

    // The existing burst definition requires eight active quarters in four
    // seconds. One busy interval counts once, regardless of key repeat.
    public bool IsTypingBurst
    {
        get
        {
            lock (_gate)
                return Available() && System.Numerics.BitOperations.PopCount((uint)_samples) >= 8;
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _running) return;
            _running = true;
            int current = ++_generation;
            Sample(current);
            if (_automatic) _timer = new Timer(_ => Sample(current), null, 250, 250);
        }
    }

    internal void Sample(int? generation = null)
    {
        lock (_gate)
        {
            if ((generation.HasValue && generation != _generation) || !Available()) return;
            try
            {
                var value = _count();
                if (!Available()) return;
                if (_previous is { } last)
                    _samples = (ushort)((_samples << 1) | (value > last ? 1 : 0));
                _previous = value;
            }
            catch { Clear(); }
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _running = false;
            _timer?.Dispose();
            _timer = null;
            Clear();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            Stop();
        }
    }
}
