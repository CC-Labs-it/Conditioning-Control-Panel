// PORTED from WPF LauncherWindow.Fx.cs:302-372 (OnFxMouseMove, SpawnSpark) and LauncherWindow.Choreo.cs:500-556 (SpawnStar):
// the cursor's sparkle trail. WPF runs one storyboard per spark; here the launcher's one frame clock steps them.
using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Serilog;
using Env = ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

public partial class LauncherWindow
{
    // WPF Fx.cs:34-36 and :44 (TransitionGuardMs), Choreo.cs:55-56
    private const int TrailMinGapMs = 30, TrailMaxLive = 48, TrailQuietAfterShowMs = 650, StarEvery = 8;
    private const double SparkLifeSeconds = 0.46, StarLifeSeconds = 0.52;

    private static readonly Geometry TrailStar =
        Geometry.Parse("M 0,-6 L 1.6,-1.6 L 6,0 L 1.6,1.6 L 0,6 L -1.6,1.6 L -6,0 L -1.6,-1.6 Z");

    private sealed class Spark
    {
        public Control Dot = null!;
        public TranslateTransform Drift = new();
        public ScaleTransform? Bloom;
        public RotateTransform? Turn;
        public double T, Dx, Dy;
    }

    private readonly List<Spark> _trail = new();
    private DateTime _lastTrail = DateTime.MinValue, _trailQuietUntil = DateTime.MinValue;
    private Color? _trailTint;   // the hovered tile's or door's hue (set with BleedGlow, cleared with RestoreGlow)
    private int _sparkSerial;

    internal int TrailLive => _trail.Count;
    internal int TrailSpawned => _sparkSerial;

    /// <summary>WPF OnFxMouseMove: three to five sparks under the cursor, one spawn per 30 ms, at most 48 live,
    /// every eighth a star. Not on the Performance tier, below full motion, while parked, under the Lockdown veil
    /// or in the 650 ms after a show (WPF MarkTransition).</summary>
    internal void TrailAt(Point at)
    {
        try
        {
            if (!_fxActive || !FxLive || !Env.ParticlesAllowedByLevel || LockdownVeil.IsVisible) return;
            var now = LauncherSfx.Clock.GetUtcNow().UtcDateTime;
            if (now < _trailQuietUntil || (now - _lastTrail).TotalMilliseconds < TrailMinGapMs) return;
            _lastTrail = now;
            var tint = _trailTint ?? Env.ParticleColor;
            int n = 3 + Random.Shared.Next(3);
            for (int i = 0; i < n && _trail.Count < TrailMaxLive; i++)
                _trail.Add(++_sparkSerial % StarEvery == 0 ? MakeStar(at, tint) : MakeSpark(at, tint));
            EnsureFxClock();
        }
        catch (Exception ex) { Log.Debug(ex, "[Launcher] trail failed"); }
    }

    private Spark MakeSpark(Point at, Color tint)
    {
        var rng = Random.Shared;
        double size = 2.5 + rng.NextDouble() * 3.5;
        var s = new Spark { Dx = (rng.NextDouble() - 0.5) * 28, Dy = -8 - rng.NextDouble() * 22 };
        s.Dot = new Ellipse
        {
            Width = size, Height = size, Fill = new SolidColorBrush(tint), Opacity = 0.9,
            IsHitTestVisible = false, RenderTransform = s.Drift,
        };
        Canvas.SetLeft(s.Dot, at.X - size / 2 + (rng.NextDouble() - 0.5) * 12);
        Canvas.SetTop(s.Dot, at.Y - size / 2 + (rng.NextDouble() - 0.5) * 12);
        TrailCanvas.Children.Add(s.Dot);
        return s;
    }

    /// <summary>Choreo.cs SpawnStar: a pale four-point star that blooms, turns a quarter and is gone.</summary>
    private Spark MakeStar(Point at, Color tint)
    {
        var s = new Spark { Bloom = new ScaleTransform(0.3, 0.3), Turn = new RotateTransform(0) };
        s.Dot = new Path
        {
            Data = TrailStar, Width = 13, Height = 13, Stretch = Stretch.Uniform, Opacity = 0, IsHitTestVisible = false,
            Fill = new SolidColorBrush(Color.FromRgb((byte)((tint.R + 255) / 2), (byte)((tint.G + 255) / 2), (byte)((tint.B + 255) / 2))),
            RenderTransformOrigin = RelativePoint.Center,
            RenderTransform = new TransformGroup { Children = { s.Bloom, s.Turn } },
        };
        Canvas.SetLeft(s.Dot, at.X - 6.5 + (Random.Shared.NextDouble() - 0.5) * 16);
        Canvas.SetTop(s.Dot, at.Y - 6.5 + (Random.Shared.NextDouble() - 0.5) * 16);
        TrailCanvas.Children.Add(s.Dot);
        return s;
    }

    /// <summary>One frame of every live spark; true while any is left.</summary>
    private bool StepTrail(double dt)
    {
        for (int i = _trail.Count - 1; i >= 0; i--)
        {
            var s = _trail[i];
            s.T += dt;
            if (s.Bloom == null)
            {
                // SpawnSpark: 0.9 -> 0 (quadratic in), drift linear.
                double u = Math.Min(1, s.T / SparkLifeSeconds);
                s.Dot.Opacity = 0.9 * (1 - u * u);
                s.Drift.X = s.Dx * u;
                s.Drift.Y = s.Dy * u;
                if (u >= 1) { TrailCanvas.Children.Remove(s.Dot); _trail.RemoveAt(i); }
            }
            else
            {
                // SpawnStar: glow 0 -> 1 at 30 % -> 0; bloom 0.3 -> 1.15 at 40 % -> 0.5; turn 0 -> 90 (quadratic out).
                double u = Math.Min(1, s.T / StarLifeSeconds);
                s.Dot.Opacity = u < 0.3 ? u / 0.3 : 1 - (u - 0.3) / 0.7;
                s.Bloom.ScaleX = s.Bloom.ScaleY = u < 0.4 ? 0.3 + 0.85 * u / 0.4 : 1.15 - 0.65 * (u - 0.4) / 0.6;
                s.Turn!.Angle = 90 * (1 - (1 - u) * (1 - u));
                if (u >= 1) { TrailCanvas.Children.Remove(s.Dot); _trail.RemoveAt(i); }
            }
        }
        return _trail.Count > 0;
    }

    /// <summary>WPF ParkFx: TrailCanvas.Children.Clear(), tint dropped (ChoreoPark).</summary>
    private void ClearTrail()
    {
        _trail.Clear();
        TrailCanvas.Children.Clear();
        _trailTint = null;
    }
}
