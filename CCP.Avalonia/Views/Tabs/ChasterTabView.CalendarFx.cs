// WPF ChasterTabView.Fx.cs:418-471: staggered marker strokes and splat.
using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Avalonia.Helpers;

namespace ConditioningControlPanel.Avalonia.Views.Tabs;

public partial class ChasterTabView
{
    // The marker strokes ride the calendar row's shared beat (BeatLoop), not an own frame timer.
    private BeatLoop? _calendarDrawBeat;
    private Canvas[] _calendarCrosses = Array.Empty<Canvas>();

    private readonly DispatcherTimer _calendarCometTimer = new() { Interval = TimeSpan.FromMilliseconds(6500) };
    private readonly Canvas _calendarCometCanvas = new() { IsHitTestVisible = false };
    private BeatLoop? _calendarBeat;
    private Border? _calendarTonight, _calendarKeyCell;
    private Ellipse? _calendarRing;
    private Border? _calendarComet;
    private double _calendarNow, _swingStart = -1, _swingTo, _swingDuration, _cometStart = -1, _popFrom = double.NaN;
    private Point _cometFrom, _cometTo;
    private Visual[] _calendarAncestors = Array.Empty<Visual>();
    internal bool CalendarCometRunning => _calendarCometTimer.IsEnabled;
    internal bool CalendarCometVisible => _calendarComet != null;
    internal double CalendarSheetAngle => ((RotateTransform)Sheet.RenderTransform!).Angle;
    internal double CalendarRingScale => (_calendarRing?.RenderTransform as ScaleTransform)?.ScaleX ?? 1;

    private void InitializeCalendarFx()
    {
        Sheet.RenderTransformOrigin = new RelativePoint(0.5, 0, RelativeUnit.Relative);
        Sheet.RenderTransform = new RotateTransform(-1.5);
        CalendarRow.Children.Add(_calendarCometCanvas);
        Sheet.PointerEntered += (_, _) => FlutterCalendarSheet();
        _calendarCometTimer.Tick += (_, _) => CalendarComet();
        AttachedToVisualTree += (_, _) =>
        {
            AmbientFxCanvas.Env.MotionGateChanged += RefreshCalendarLoops;
            _calendarAncestors = this.GetVisualAncestors().ToArray();
            foreach (var ancestor in _calendarAncestors) ancestor.PropertyChanged += CalendarAncestorChanged;
        };
        DetachedFromVisualTree += (_, _) =>
        {
            AmbientFxCanvas.Env.MotionGateChanged -= RefreshCalendarLoops;
            foreach (var ancestor in _calendarAncestors) ancestor.PropertyChanged -= CalendarAncestorChanged;
            _calendarAncestors = Array.Empty<Visual>();
        };
    }

    private void CalendarAncestorChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsVisibleProperty) return;
        if (!IsEffectivelyVisible) StopCalendarFx();
        else RefreshCalendarLoops();
    }

    private void RefreshCalendarLoops()
    {
        if (_calendarRing != null) { _scales.Remove(_calendarRing); MaybeStopFxBeat(); }
        StopCalendarFx();
        _calendarTonight = _calendarCells.FirstOrDefault(c => c.Day.Today && !c.Day.IsKey).Square;
        _calendarKeyCell = _calendarCells.FirstOrDefault(c => c.Day.IsKey).Square;
        _calendarRing = (_calendarTonight?.Child as Panel)?.Children.OfType<Ellipse>()
            .FirstOrDefault(e => Equals(e.Tag, "tonight-ring"));
        if (!_attached || !IsEffectivelyVisible || !CalendarRow.IsVisible || !AmbientFxCanvas.Env.AllowAmbientLoops || _calendarRing == null) return;
        _calendarBeat ??= new BeatLoop(CalendarRow, AdvanceCalendarMotion);
        _calendarBeat.Start();
        if (_calendarKeyCell != null) _calendarCometTimer.Start();
    }

    private void StopCalendarSheetSwing()
    {
        _swingStart = -1;
        if (Sheet.RenderTransform is RotateTransform tilt) tilt.Angle = -1.5;
        if (_calendarRing == null || !AmbientFxCanvas.Env.AllowAmbientLoops) _calendarBeat?.Stop();
    }

    private void StopCalendarFx()
    {
        StopCalendarDraw();
        _calendarCometTimer.Stop();
        _calendarBeat?.Stop();
        _calendarCometCanvas.Children.Clear();
        _calendarComet = null;
        _cometStart = -1;
        StopCalendarSheetSwing();
        if (_calendarRing?.RenderTransform is ScaleTransform ring) ring.ScaleX = ring.ScaleY = 1;
    }

    internal void FlutterCalendarSheet() => SwingCalendarSheet(-0.5, 0.3);
    internal void NudgeCalendarSheet() => SwingCalendarSheet(-2.7, 0.32);
    private void SwingCalendarSheet(double to, double duration)
    {
        if (!_attached || !IsEffectivelyVisible || !CalendarRow.IsVisible || AmbientFxCanvas.Env.Level != MotionLevel.Full) return;
        _calendarBeat ??= new BeatLoop(CalendarRow, AdvanceCalendarMotion);
        _swingTo = to; _swingDuration = duration; _swingStart = _calendarBeat.IsRunning ? _calendarNow : 0;
        _calendarBeat.Start();
    }

    internal void CalendarComet()
    {
        if (!CalendarCometRunning || _calendarTonight == null || _calendarKeyCell == null) return;
        var from = _calendarKeyCell.TranslatePoint(new Point(_calendarKeyCell.Bounds.Width / 2, _calendarKeyCell.Bounds.Height / 2), CalendarRow);
        var to = _calendarTonight.TranslatePoint(new Point(_calendarTonight.Bounds.Width * 0.3, _calendarTonight.Bounds.Height * 0.25), CalendarRow);
        if (from == null || to == null) return;
        _cometFrom = from.Value; _cometTo = to.Value; _cometStart = _calendarNow; _popFrom = double.NaN;
        _calendarCometCanvas.Children.Clear();
        // WPF Fx.cs:556-562: a white 8 px dot, and where the tier allows glow, a CostColour halo (blur 12, 0.9). The
        // halo is the dot's BoxShadow, never an Effect on a moving element.
        _calendarComet = new Border
        {
            Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = Brushes.White, IsHitTestVisible = false, Opacity = 0,
            BoxShadow = AmbientFxCanvas.Env.AllowGlow(AmbientFxCanvas.Env.CurrentTier)
                ? new BoxShadows(new BoxShadow { Blur = 12, Color = Color.FromArgb(0xE6, CostColour.R, CostColour.G, CostColour.B) })
                : default,
        };
        _calendarCometCanvas.Children.Add(_calendarComet);
    }

    internal void AdvanceCalendarMotion(double seconds)
    {
        _calendarNow = seconds;
        if (_swingStart >= 0 && Sheet.RenderTransform is RotateTransform tilt)
        {
            // WPF Fx.cs:525-542: -1.5 to the swing by 45 % on a quadratic ease-out, back on a sine ease-in-out
            var t = Math.Clamp((seconds - _swingStart) / _swingDuration, 0, 1);
            if (t < 0.45) { var v = t / 0.45; tilt.Angle = -1.5 + (_swingTo + 1.5) * (1 - (1 - v) * (1 - v)); }
            else { var v = (t - 0.45) / 0.55; tilt.Angle = _swingTo + (-1.5 - _swingTo) * (1 - Math.Cos(Math.PI * v)) / 2; }
            if (t >= 1) _swingStart = -1;
        }
        var pulse = 1 + 0.02 * (1 - Math.Cos(Math.PI * seconds / 2.2));   // WPF RingPulseTo 1.04 over RingPulseSeconds 2.2, sine
        double? pop = null;
        if (_calendarComet != null && _cometStart >= 0)
        {
            // WPF Fx.cs:565-572: 1.6 s on a quadratic ease-in-out; in over the first 10 %, out over the last 8 %
            var t = Math.Clamp((seconds - _cometStart) / 1.6, 0, 1);
            var e = t < 0.5 ? 2 * t * t : 1 - 2 * (1 - t) * (1 - t);
            Canvas.SetLeft(_calendarComet, _cometFrom.X + (_cometTo.X - _cometFrom.X) * e - 4);
            Canvas.SetTop(_calendarComet, _cometFrom.Y + (_cometTo.Y - _cometFrom.Y) * e - 4);
            _calendarComet.Opacity = Math.Min(1, Math.Min(t * 10, (1 - t) * 12.5));
            if (t >= 1) { _calendarCometCanvas.Children.Clear(); _calendarComet = null; }
        }
        if (_cometStart >= 0 && seconds >= _cometStart + 1.6)
        {
            // WPF FxPop(ring, 1.25) (Fx.cs:899-911, PopMs 380): from where the ring stands up to 1.25 by 35 % on a quadratic
            // ease-out, down to 1 on a quadratic ease-in-out; the pop holds the ring while it runs, then the pulse goes on.
            var u = (seconds - _cometStart - 1.6) / 0.38;
            if (double.IsNaN(_popFrom)) _popFrom = pulse;   // the pop starts where the pulse stands as the comet lands
            if (u >= 1 || !AmbientFxCanvas.Env.AllowTransitions) _cometStart = -1;
            else if (u < 0.35) { var v = u / 0.35; pop = _popFrom + (1.25 - _popFrom) * (1 - (1 - v) * (1 - v)); }
            else { var v = (u - 0.35) / 0.65; pop = 1.25 + (1 - 1.25) * (v < 0.5 ? 2 * v * v : 1 - 2 * (1 - v) * (1 - v)); }
        }
        if (_calendarRing?.RenderTransform is ScaleTransform ring && AmbientFxCanvas.Env.AllowAmbientLoops && !IsScalePopActive(_calendarRing))
            ring.ScaleX = ring.ScaleY = pop ?? pulse;
        if (_swingStart < 0 && (_calendarRing == null || !AmbientFxCanvas.Env.AllowAmbientLoops)) _calendarBeat?.Stop();
    }

    private void StartCalendarDraw()
    {
        if (!_attached || !IsEffectivelyVisible || AmbientFxCanvas.Env.Level != MotionLevel.Full) return;
        _calendarCrosses = _calendarCells.Select(c => c.Square.Child).OfType<Panel>()
            .SelectMany(p => p.Children.OfType<Canvas>()).ToArray();
        if (_calendarCrosses.Length == 0) return;
        foreach (var cross in _calendarCrosses)
            foreach (var line in cross.Children.OfType<Line>())
            {
                var length = StrokeLength(line) / line.StrokeThickness;   // WPF Fx.cs:434-436: the stroke's own (bent) length
                line.StrokeDashArray = new global::Avalonia.Collections.AvaloniaList<double> { length, length };
                line.StrokeDashOffset = length;
            }
        _calendarDrawBeat?.Stop();
        _calendarDrawBeat = new BeatLoop(CalendarRow, seconds => AdvanceCalendarDraw(seconds * 1000));
        _calendarDrawBeat.Start();   // steps 0 at once, as the old AdvanceCalendarDraw(0)
    }

    internal void AdvanceCalendarDraw(double ms)
    {
        for (var i = 0; i < _calendarCrosses.Length; i++)
        {
            var cross = _calendarCrosses[i];
            var strokes = cross.Children.OfType<Line>().ToArray();
            for (var j = 0; j < strokes.Length; j++)
            {
                var line = strokes[j];
                var length = StrokeLength(line) / line.StrokeThickness;
                var t =Math.Clamp((ms - 45 * i - 180 * j) / 200, 0, 1);
                line.StrokeDashOffset = length * (1 - t) * (1 - t);
            }
            if (cross.Children.OfType<Ellipse>().FirstOrDefault() is { } splat)
                splat.Opacity = 0.9 * Math.Clamp((ms - 45 * i - 340) / 90, 0, 1);
        }
        if (_calendarCrosses.Length > 0 && ms >= 45 * (_calendarCrosses.Length - 1) + 430) StopCalendarDraw();
    }

    private void StopCalendarDraw()
    {
        _calendarDrawBeat?.Stop();
        _calendarDrawBeat = null;
        foreach (var cross in _calendarCrosses)
        {
            foreach (var line in cross.Children.OfType<Line>()) { line.StrokeDashArray = null; line.StrokeDashOffset = 0; }
            foreach (var splat in cross.Children.OfType<Ellipse>()) splat.Opacity = 0.9;
        }
        _calendarCrosses = Array.Empty<Canvas>();
    }
}
