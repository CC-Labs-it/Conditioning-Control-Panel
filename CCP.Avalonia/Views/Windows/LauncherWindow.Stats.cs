// WPF LauncherWindow.xaml.cs:626-645 and Services/MotionFx.cs:151-166,198-214.
// Adapted from fin-win-launcher, using the existing frame clock and motion gate.
using System;
using Env = ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env;
namespace ConditioningControlPanel.Avalonia.Views.Windows;
public partial class LauncherWindow
{
    private Tween _levelTween, _sparkleTween, _xpTween;
    private double _shownLevel, _shownSparkles, _shownXpWidth = -1;
    private void TweenStats(int level, int sparkles, double width)
    {
        // WPF MotionFx.Odometer / BarFill (MotionFx.cs:237, 283): snap with transitions off AND while the show is on
        // screen (PanelQuiet: engine, session or Lockdown); a tween already running finishes.
        bool animate = Env.AllowTransitions && !Env.PanelQuiet;
        if (level != _shownLevel)
        {
            _levelTween.Go(_shownLevel, level, animate ? (_shownLevel == 0 ? 0.9 : 0.5) : 0);
            _shownLevel = level;
        }
        if (sparkles != _shownSparkles)
        {
            _sparkleTween.Go(_shownSparkles, sparkles, animate ? (_shownSparkles == 0 ? 1.1 : 0.5) : 0);
            _shownSparkles = sparkles;
        }
        if (width >= 0 && Math.Abs(width - _shownXpWidth) >= 0.5)
        {
            _xpTween.Go(_shownXpWidth < 0 ? 0 : _shownXpWidth, width, animate ? (_shownXpWidth < 0 ? 1 : 0.5) : 0);
            _shownXpWidth = width;
        }
        PaintStats(0);
        EnsureFxClock();
    }

    private void PaintStats(double dt)
    {
        StatLevel.Text = _levelTween.Step(dt).ToString("0");
        StatSparkles.Text = _sparkleTween.Step(dt).ToString("N0");
        XpFill.Width = Math.Max(0, _xpTween.Step(dt));
    }

    private bool StepStats(double dt)
    {
        if (!Env.AllowTransitions) SettleStats();
        bool busy = _levelTween.On || _sparkleTween.On || _xpTween.On;
        if (busy) PaintStats(dt);
        return busy;
    }

    private void SettleStats()
    {
        _levelTween.On = _sparkleTween.On = _xpTween.On = false;
        PaintStats(0);
    }
}
