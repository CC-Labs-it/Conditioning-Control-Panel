using System;
using System.Collections.Generic;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Services.Prizes;
using ConditioningControlPanel.Services.Safety;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Controls
{
    /// <summary>
    /// The surface the Sparkles flight is drawn on (WPF Controls/SparkleFlightLayer.cs): a click-through overlay that
    /// fills its host and draws every star, ring and mote in one <see cref="Render"/>, off a 30 fps
    /// <see cref="FrameClock"/> that runs only while something is alive. No effect, no layout per frame, nothing held
    /// between flights. IN and OUT: stars fade in out of the spot and shrink into the wallet (or fade on the way out of
    /// it); a landing ring grows and fades, motes spray and fade. Under Gentle Visuals nothing rises faster than
    /// <see cref="GentleVisuals.RiseFloorMs"/>.
    /// </summary>
    public sealed class SparkleFlightLayer : Control
    {
        private static readonly IBrush Gold = new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0xD5, 0x80));
        private static readonly IPen RingPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0xD5, 0x80)), 2);
        private static readonly IPen BigRingPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0xE8, 0xA9)), 2.5);

        /// <summary>A star in the air: where it is at a moment (ms since its flight started), when it leaves and lands.</summary>
        private sealed record Star(Func<double, SparkleStarPose?> PoseAt, double StartMs, double EndMs, double FlightStart,
            Action<int>? Left, Action<int>? Landed, int Index) { public bool Gone, Done; }
        private readonly record struct Ring(double X, double Y, double T0, bool Big);
        private readonly record struct Mote(double X, double Y, double Dx, double Dy, double T0, double Life, double R);

        private readonly FrameClock _clock;
        private readonly Stopwatch _time = Stopwatch.StartNew();
        private readonly List<Star> _stars = new();
        private readonly List<Ring> _rings = new();
        private readonly List<Mote> _motes = new();
        private readonly Random _rng = new();
        private double _flyAt;
        private double? _pinned;

        public SparkleFlightLayer()
        {
            IsHitTestVisible = false;
            Focusable = false;
            _clock = new FrameClock(this) { Interval = TimeSpan.FromMilliseconds(33) };
            _clock.Tick += (_, _) => Frame();
            DetachedFromVisualTree += (_, _) => Clear();
        }

        public bool IsBusy => _stars.Count > 0;

        /// <summary>Stars still in the air (tests).</summary>
        internal int StarsInAir => _stars.Count;

        private double Now => _pinned ?? _time.Elapsed.TotalMilliseconds;

        /// <summary>Flies <paramref name="paths"/>; <paramref name="landed"/> runs per star as it arrives (its index).</summary>
        public void Fly(IReadOnlyList<SparkleStarPath> paths, Action<int> landed)
        {
            var t0 = _flyAt = Now;
            for (var i = 0; i < paths.Count; i++)
            {
                var path = paths[i];
                _stars.Add(new Star(ms => SparkleFlightPlan.Pose(path, ms), path.DelayMs, path.DelayMs + path.DurMs, t0, null, landed, i));
            }
            Wake();
        }

        /// <summary>Flies a sheet page's own star paths (<see cref="SheetStarPlan"/>): <paramref name="left"/> runs per
        /// star as it leaves, <paramref name="landed"/> as it lands (either may be null).</summary>
        public void Fly(SheetStarFlight flight, Action<int>? left, Action<int>? landed)
        {
            var t0 = _flyAt = Now;
            for (var i = 0; i < flight.Stars.Count; i++)
            {
                var s = flight.Stars[i];
                _stars.Add(new Star(ms => SheetStarPlan.Pose(flight, s, ms), s.DelayMs, s.EndMs, t0, left, landed, i));
            }
            Wake();
        }

        /// <summary>Pins the layer's clock <paramref name="msAfterFly"/> ms after the last flight started (tests and
        /// offscreen stills: a slow headless render must not land the stars). It only ever moves forward.</summary>
        internal void FrameAt(double msAfterFly) { _pinned = Math.Max(Now, _flyAt + msAfterFly); Frame(); }

        /// <summary>A landing: a gold ring and a few motes (a dozen for the last one).</summary>
        public void Ping(Point at, bool big)
        {
            var t = Now;
            _rings.Add(new Ring(at.X, at.Y, t, big));
            for (int k = big ? 12 : 4, i = 0; i < k; i++)
            {
                var a = _rng.NextDouble() * Math.PI * 2;
                var d = (big ? 26 : 12) + _rng.NextDouble() * (big ? 30 : 14);
                _motes.Add(new Mote(at.X, at.Y, Math.Cos(a) * d, Math.Sin(a) * d + 6, t, 360 + _rng.NextDouble() * 300,
                    1.2 + _rng.NextDouble() * 1.3));
            }
            Wake();
        }

        /// <summary>Drops everything at once without running a landing. The caller puts the number right.</summary>
        public void Clear()
        {
            _stars.Clear(); _rings.Clear(); _motes.Clear();
            _clock.Stop();
            InvalidateVisual();
        }

        private void Wake()
        {
            if (!_clock.IsEnabled) _clock.Start();
            Frame();
        }

        /// <summary>Landings and leavings run their callbacks; the dead go; the frame repaints.</summary>
        private void Frame()
        {
            var now = Now;
            foreach (var s in _stars.ToArray())
            {
                var age = now - s.FlightStart;
                if (!s.Gone && age >= s.StartMs)
                {
                    s.Gone = true;
                    if (s.Left != null) try { s.Left(s.Index); } catch (Exception ex) { Log.Debug("Sparkle leaving: {E}", ex.Message); }
                }
                if (s.Done || age < s.EndMs) continue;
                s.Done = true;
                if (s.Landed != null) try { s.Landed(s.Index); } catch (Exception ex) { Log.Debug("Sparkle landing: {E}", ex.Message); }
            }
            _stars.RemoveAll(s => s.Done);
            _rings.RemoveAll(r => now - r.T0 > 800);
            _motes.RemoveAll(m => now - m.T0 > m.Life);
            if (_stars.Count == 0 && _rings.Count == 0 && _motes.Count == 0) _clock.Stop();
            InvalidateVisual();
        }

        public override void Render(DrawingContext dc)
        {
            var now = Now;
            var gentle = GentleVisuals.On;
            var picture = SparkleStar.Shared;
            foreach (var s in _stars)
            {
                if (picture == null || s.PoseAt(now - s.FlightStart) is not { } p) continue;
                var alpha = gentle ? Math.Min(p.Alpha, (now - s.FlightStart - s.StartMs) / GentleVisuals.RiseFloorMs) : p.Alpha;
                if (alpha <= 0.01) continue;
                var half = SparkleFlightPlan.StarPx * p.Scale / 2;
                var m = Matrix.CreateRotation(p.Angle * Math.PI / 180) * Matrix.CreateTranslation(p.X, p.Y);
                using (dc.PushTransform(m))
                using (dc.PushOpacity(Math.Clamp(alpha, 0, 1)))
                    dc.DrawImage(picture, new Rect(picture.Size), new Rect(-half, -half, half * 2, half * 2));
            }
            foreach (var r in _rings)
            {
                var k = (now - r.T0) / 800;
                var e = 1 - Math.Pow(1 - k, 3);
                var rad = 4 + e * (r.Big ? 30 : 16);
                using (dc.PushOpacity(Math.Clamp(0.9 * (1 - k) * Rise(now - r.T0, gentle), 0, 1)))
                    dc.DrawEllipse(null, r.Big ? BigRingPen : RingPen, new Point(r.X, r.Y), rad, rad);
            }
            foreach (var m in _motes)
            {
                var k = (now - m.T0) / m.Life;
                var e = SparkleFlightPlan.Ease(k, 0.1, 0.7, 0.3, 1);
                var rad = m.R * (1 - 0.8 * e);
                using (dc.PushOpacity(Math.Clamp((1 - k) * Rise(now - m.T0, gentle), 0, 1)))
                    dc.DrawEllipse(Gold, null, new Point(m.X + m.Dx * e, m.Y + m.Dy * e), rad, rad);
            }
        }

        private static double Rise(double ageMs, bool gentle) => gentle ? Math.Min(1, ageMs / GentleVisuals.RiseFloorMs) : 1;
    }
}
