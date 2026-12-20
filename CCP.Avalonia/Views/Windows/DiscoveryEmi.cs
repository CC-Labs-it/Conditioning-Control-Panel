using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using Env = ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

// Keep the chip and its buttons still. Only classic EMI and her little spray of stars travel.
internal sealed class DiscoveryEmi : Grid
{
    private readonly BeatLoop _beat;
    private readonly RotateTransform _tilt = new();
    private readonly TranslateTransform _hop = new();
    private readonly (IconGlyph Glyph, TranslateTransform Move)[] _stars;
    private bool _canCelebrate;
    internal bool Celebrating { get; private set; }

    internal DiscoveryEmi(int size, bool celebrate = false)
    {
        Width = Height = size;
        IsHitTestVisible = false;
        _canCelebrate = celebrate;
        _beat = new BeatLoop(this, Animate);
        var emi = ExploreArt.Emi(size);
        emi.RenderTransformOrigin = new RelativePoint(.5,.8,RelativeUnit.Relative);
        emi.RenderTransform = new TransformGroup { Children = { _tilt, _hop } };
        Children.Add(emi);
        _stars = new (IconGlyph,TranslateTransform)[celebrate ? 8 : 0];
        for (int i=0; i<_stars.Length; i++)
        {
            var star = DiscoveryStrip.Symbol(i%3==0 ? IconKind.Star : IconKind.Sparkle,
                10 + i%3*3, i%2==0 ? "#FFE373" : "#FFF4C7",true);
            star.Opacity = 0;
            var move = new TranslateTransform();
            star.RenderTransform = move;
            _stars[i] = (star,move);
            Children.Add(star);
        }
        AttachedToVisualTree += (_,_) =>
        {
            Env.MotionGateChanged += Update;
            Update();
        };
        DetachedFromVisualTree += (_,_) =>
        {
            Env.MotionGateChanged -= Update;
            _beat.Stop();
            ResetPose();
        };
    }

    private void Update()
    {
        if (DiscoveryMotion.Allowed)
        {
            if (_beat.IsRunning) return;
            Celebrating = _canCelebrate;
            _beat.Start();
        }
        else
        {
            _beat.Stop();
            ResetPose();
        }
        _canCelebrate = false;
    }

    private void ResetPose()
    {
        Celebrating = false;
        _hop.X = _hop.Y = _tilt.Angle = 0;
        foreach (var (glyph,_) in _stars) glyph.Opacity = 0;
    }

    internal static double Jump(double t)
    {
        static double Arc(double p) => p is <=0 or >=1 ? 0 : 4*p*(1-p);
        return t >= 1.13 ? 0 : 14*Arc(t/.47) + 10*Arc((t-.47)/.37) + 5*Arc((t-.84)/.29);
    }

    internal void Animate(double t)
    {
        if (!DiscoveryMotion.Allowed) { Update(); return; }
        if (Celebrating && t >= 1.15) ResetPose();
        if (Celebrating)
        {
            double up = Jump(t);
            _hop.Y = -up;
            _hop.X = .28 * up * Math.Sin(t*10);
            _tilt.Angle = (t<.47 || t>.84 ? -1 : 1)*up;
            for (int i=0; i<_stars.Length; i++)
            {
                var (glyph,move) = _stars[i];
                double p = Math.Clamp((t-i*.045)/.8,0,1);
                double side = i%2==0 ? -1 : 1;
                move.X = side*(13+p*(26+i%3*6));
                move.Y = (i%4-1.5)*9 - 60*p*(1-p) + 13*p;
                glyph.Opacity = Env.AllowParticles ? Math.Sin(Math.PI*p) : 0;
            }
            return;
        }
        double phase = t*Math.Tau/3.6;
        _hop.Y = 1.8 * Math.Sin(phase);
        _tilt.Angle = 3.8 * Math.Sin(.5*phase);
    }
}
