namespace ConditioningControlPanel.Avalonia.Views.Overlays;

// Sample actual tick spacing before the physics delta is clamped. Ignore isolated
// stalls and long pauses. Recovery needs several smooth seconds at the lower rate.
internal sealed class SnowPacing
{
    private double _last = double.NaN, _window, _slow;
    private int _samples;
    internal int Rate { get; private set; } = 30;
    internal float Scale => Rate == 30 ? 1f : .5f;

    internal bool Step(double now, bool enabled, bool idle = false)
    {
        double gap = now - _last;
        _last = enabled ? now : double.NaN;
        if (!enabled || !(gap > 0) || gap > 1)
        {
            _samples = 0;
            _window = _slow = 0;
            if (enabled || Rate == 30) return false;
            Rate = 30;
            return true;
        }

        _samples++;
        _window += gap;
        if (gap > 1.5 / (idle ? 15 : Rate)) _slow++;
        if (_window < (Rate == 30 ? 2 : 8) || _samples < 6) return false;
        int next = Rate;
        if (Rate == 30 && _slow / _samples >= .35) next = 15;
        if (Rate == 15 && _slow / _samples < .05 && _window / _samples < .078) next = 30;
        _samples = 0;
        _window = _slow = 0;
        if (next == Rate) return false;
        Rate = next;
        return true;
    }
}
