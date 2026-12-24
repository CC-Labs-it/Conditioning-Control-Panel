using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Services.Safety;

namespace ConditioningControlPanel.Avalonia.Controls.Fx;

/// <summary>The bubble of both calibrations. It comes up big and closes in on the little dot in its middle, so that the
/// eyes end up on one point; then it pops. CCP's own bubble picture, or the mod's, in the light of the mod's colour.</summary>
internal sealed class GazeBubbles : Control
{
    /// <summary>How long a bubble takes to close in.</summary>
    internal const int CloseMs = 500;
    private const int SplashMs = 550, LeaveMs = 250, GlideMs = 70;
    private const double Tall = 1050, Big = 190, Small = 84;   // all sizes are for a window this tall
    private const int Drops = 11, Wake = 7, WakeMs = 620;      // little bubbles that fly off a pop, and that a floating one leaves behind
    private static readonly IBrush Rim = new ImmutableSolidColorBrush(Color.FromRgb(30, 10, 40));
    private readonly IBrush _ring, _halo, _plain;              // the last one when there is no picture at all

    private readonly FrameClock _frames;
    private readonly Bitmap? _art = ModArt.TryLoad("bubble.png", 320);
    private (Point At, long Since)? _bubble, _splash;
    private long? _left;
    private Func<double, Point>? _way;
    private (Func<double, Point> Way, long Since, long? Ended)? _wake;
    private double? _closed;
    private double _glided;
    private long _frameAt;

    public GazeBubbles()
    {
        IsHitTestVisible = false;
        var glow = AmbientFxCanvas.Env.GlowColor;
        (_ring, _halo, _plain) = (new ImmutableSolidColorBrush(glow), GazeBackdrop.Light(glow, .5), new ImmutableSolidColorBrush(glow, .55));
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        _frames = new FrameClock(this);
        _frames.Tick += (_, _) =>
        {
            if (_closed is { } goal) _glided += (goal - _glided) * (1 - Math.Exp(-Ms(_frameAt) / GlideMs));
            _frameAt = Time.GetTimestamp();
            InvalidateVisual();
            if (!Moving) _frames.Stop();
        };
    }

    /// <summary>The window's clock.</summary>
    internal TimeProvider Time { get; set; } = TimeProvider.System;
    internal Point? At => _left == null && _bubble is { } b ? Where(b.At) : null;
    private Point Where(Point stands) => _way?.Invoke(0) ?? stands;

    /// <summary>How far the bubble shall have closed in, 0 to 1; it glides there. Null: it closes in by itself.</summary>
    internal double? Closed { set => _closed = value; }

    internal void Rise(Point at, double? closed = null) => Change(() => (_bubble, _way, _left, _closed, _glided, _frameAt) = ((at, Time.GetTimestamp()), null, null, closed, closed ?? 0, Time.GetTimestamp()));
    /// <summary>The bubble that is up sets off: from now on it is where <paramref name="way"/> says, which
    /// also knows where it was so many ms ago.</summary>
    internal void Go(Func<double, Point> way) => Change(() => (_way, _wake) = (way, Still ? null : (way, Time.GetTimestamp(), null)));
    private void EndWake() => _wake = _wake is { Ended: null } w ? w with { Ended = Time.GetTimestamp() } : _wake;
    /// <summary>It stays where it is.</summary>
    internal void Stop()
    {
        EndWake();
        if (_way != null) Change(() => (_bubble, _way) = (_bubble is { } b ? (Where(b.At), b.Since) : null, null));
    }
    internal void Pop()
    {
        EndWake();
        Change(() => (_splash, _bubble, _way) = (_bubble is { } b && !Still ? (Where(b.At), Time.GetTimestamp()) : null, null, null));
    }
    /// <summary>It goes without a pop.</summary>
    internal void Leave() => Change(() => _left = Time.GetTimestamp());

    private void Change(Action change) { change(); InvalidateVisual(); _frames.Start(); }

    private double Ms(long since) => Time.GetElapsedTime(since).TotalMilliseconds;
    /// <summary>Animations are off: a bubble is small from the start, and goes without a splash.</summary>
    private static bool Still => !AmbientFxCanvas.Env.AllowTransitions;
    private bool Moving => _wake is { Ended: { } e } && Ms(e) < GentleVisuals.FadeMs(LeaveMs) || _splash is { } s && Ms(s.Since) < GentleVisuals.FadeMs(SplashMs)
        || _bubble is { } b && (_left is { } l ? Ms(l) < GentleVisuals.FadeMs(LeaveMs) : _way != null || _closed != null || Ms(b.Since) < CloseMs + 50);

    public override void Render(DrawingContext dc)
    {
        double u = Bounds.Height / Tall;
        void Disc(Point at, double radius, IBrush fill) => dc.DrawEllipse(fill, null, at, radius * u, radius * u);
        void Bubble(Point at, double wide)
        {
            if (_art != null) dc.DrawImage(_art, new Rect(at.X - wide / 2, at.Y - wide / 2, wide, wide));
            else dc.DrawEllipse(_plain, null, at, wide * .36, wide * .36);
        }

        if (_splash is { } s && Ms(s.Since) / GentleVisuals.FadeMs(SplashMs) is var k and < 1)
            using (dc.PushOpacity((1 - k) * (GentleVisuals.On ? Math.Min(1, Ms(s.Since) / GentleVisuals.RiseMs(0)) : 1)))
            {
                double far = 1 - (1 - k) * (1 - k), ring = (30 + 40 * far) * u;
                Disc(s.At, 60 + 50 * far, _halo);
                dc.DrawEllipse(null, new Pen(_ring, (1 - k) * 4 * u), s.At, ring, ring);
                for (int i = 0; i < Drops; i++)
                {
                    double way = i * Math.Tau / Drops + .4 * (i % 3), off = (26 + (52 + 34 * (i % 3)) * far) * u;
                    Bubble(new Point(s.At.X + Math.Cos(way) * off, s.At.Y + Math.Sin(way) * off), (15 + 7 * (i % 3)) * u);
                }
            }

        if (_wake is { } wake)                                 // each of them comes and goes gently
        {
            double gone = wake.Ended is { } end ? Ms(end) : 0, fade = Math.Max(0, 1 - gone / GentleVisuals.FadeMs(LeaveMs));
            if (GentleVisuals.On) fade *= Math.Min(1, Ms(wake.Since) / GentleVisuals.RiseMs(0));
            var from = wake.Way(gone);
            for (int i = Wake; i > 0 && fade > 0; i--)
            {
                var was = wake.Way(gone + (double)i / Wake * WakeMs);
                double off = Math.Sqrt((was.X - from.X) * (was.X - from.X) + (was.Y - from.Y) * (was.Y - from.Y)) / (Small * u);
                using (dc.PushOpacity(.9 * (1 - (i - 1.0) / Wake) * fade * Math.Clamp((off - .4) / .8, 0, 1)))
                    Bubble(new Point(was.X + (i % 2 * 2 - 1) * 7 * u, was.Y + (i % 3 - 1) * 9 * u), (40 - 3.5 * i) * u);
            }
        }

        if (_bubble is not { } b) return;
        double age = Ms(b.Since), seen = Math.Clamp(GentleVisuals.On ? age / GentleVisuals.RiseMs(100) : .5 + age / 200, 0, 1);
        if (_left is { } left) seen *= Math.Max(0, 1 - Ms(left) / GentleVisuals.FadeMs(LeaveMs));
        double open = 1 - Math.Clamp(_closed != null ? _glided : Still ? 1 : age / CloseMs, 0, 1), size = (Small + (Big - Small) * open * open) * u;
        var at = Where(b.At);
        using (dc.PushOpacity(seen))
        {
            dc.DrawEllipse(_halo, null, at, size * .95, size * .95);
            Bubble(at, size);
            Disc(at, 8, Rim);
            Disc(at, 5, Brushes.White);
        }
    }
}
