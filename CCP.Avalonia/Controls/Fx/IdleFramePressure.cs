using System;

namespace ConditioningControlPanel.Avalonia.Controls.Fx;

// If the idle panel consistently misses fast beats, park decorative work until
// the next input or activation. One-shots and the marquee keep their normal beat.
internal sealed class IdleFramePressure
{
    private TimeSpan? _previous;
    private int _slow;
    private bool _parked;

    internal bool Sample(TimeSpan now, bool idle)
    {
        if (_parked) return false;
        var gap = (now - (_previous ?? now)).TotalMilliseconds;
        _previous = idle ? now : null;
        _slow = idle && gap is > 110 and < 1000 ? _slow + 1 : 0;
        if (_slow < 6) return false;
        _parked = true;
        return true;
    }

    internal bool Reset()
    {
        var wasParked = _parked;
        _parked = false;
        _previous = null;
        _slow = 0;
        return wasParked;
    }
}
