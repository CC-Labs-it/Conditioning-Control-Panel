using System;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Safety;
using Env = ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env;

namespace ConditioningControlPanel.Avalonia.Views.Features;

internal sealed partial class NeonTile
{
    private static readonly IBrush Glass = new LinearGradientBrush
    {
        StartPoint = RelativePoint.TopLeft, EndPoint = RelativePoint.BottomRight,
        GradientStops = { new(Color.Parse("#201932"),0), new(Color.Parse("#0C0C1C"),.55), new(Color.Parse("#141129"),1) }
    }.ToImmutable();
    private static readonly IPen Glint = new Pen(Brushes.White,1.3).ToImmutable();
    private LinearGradientBrush? _edge;
    private RadialGradientBrush? _pool;
    private double _phase;
    internal bool IsLit { get; private set; }
    internal Color Hue { get; private set; }

    internal void Light(bool on)
    {
        if (IsLit == on) return;
        IsLit = on;
        _phase = 0;
        _light.InvalidateVisual();
    }

    // Share the enclosing card's existing 30 Hz ring clock. The glass itself only moves on hover.
    internal void IlluminateAt(double seconds)
    {
        if (!IsLit) return;
        double phase = GentleVisuals.On || !Env.AllowAmbientLoops ? 0 : seconds * Math.Tau / 7;
        if (_phase == phase) return;
        _phase = phase;
        _light.InvalidateVisual();
    }

    private void PaletteChanged(object? sender, ModPackage mod)
    {
        if (Dispatcher.UIThread.CheckAccess()) Retint();
        else Dispatcher.UIThread.Post(Retint);
    }

    internal void Retint()
    {
        var c = Env.GlowColor;
        if (Hue == c && _edge != null) return;
        Hue = c;
        // A dark palette can supply a very dim glow. Keep its hue and lift its brightest channel.
        double gain = Math.Max(1,205d / Math.Max(1d,Math.Max(c.R,Math.Max(c.G,c.B))));
        Color Tint(byte a) => Color.FromArgb(a,(byte)(c.R*gain),(byte)(c.G*gain),(byte)(c.B*gain));
        _edge = new LinearGradientBrush
        {
            StartPoint = RelativePoint.TopLeft, EndPoint = RelativePoint.BottomRight,
            GradientStops = { new(Tint(211),0), new(Tint(78),.32), new(Tint(49),.59), new(Tint(185),1) }
        };
        _pool = new RadialGradientBrush
        {
            Center = RelativePoint.Center, GradientOrigin = RelativePoint.Center,
            RadiusX = new RelativeScalar(.5,RelativeUnit.Relative),
            RadiusY = new RelativeScalar(.5,RelativeUnit.Relative),
            GradientStops = { new(Tint(245),0), new(Tint(146),.36), new(Tint(0),1) }
        };
        _light.InvalidateVisual();
    }

    private void Backlight(DrawingContext dc, double w, double h, double x, double y)
    {
        var plate = new Rect(0,0,w,h);
        dc.DrawRectangle(Glass,null,plate);
        if (!IsLit || _pool == null) return;
        dc.DrawRectangle(_edge,null,plate);
        double turn = _phase + .36 * Key.Length;
        double rx = w * .52 * Math.Cos(turn), ry = h * .49 * Math.Sin(turn);
        dc.DrawEllipse(_pool,null,new Point(x+rx,y+ry),w*.68,h*.61);
        dc.DrawEllipse(_pool,null,new Point(x-rx,y-ry),w*.49,h*.51);
        // Keep a dark patch behind the tubes, especially when both halves are switched on.
        double radius = Math.Min(w,h) * (_half == 0 ? .43 : .25 + .16 * Math.Max(_opening,0));
        using (dc.PushOpacity(.40)) dc.DrawEllipse(Shade,null,new Point(x,y),radius*1.25,radius);
        if (!Env.AllowParticles || GentleVisuals.On) return;
        for (int i=0; i<10; i++)
        {
            double a = i * 2.4 + _half;
            double pulse = .5 + .5 * Math.Cos(2 * _phase + a);
            double px = x + radius * Math.Cos(a);
            double py = y + radius * Math.Sin(a) - 5*pulse;
            double r = .65 + 1.05 * pulse;
            using var alpha = dc.PushOpacity(.18+.64*pulse);
            if (i%3 != 0) dc.DrawEllipse(Brushes.White,null,new Point(px,py),r,r);
            else
            {
                dc.DrawLine(Glint,new Point(px-2*r,py),new Point(px+2*r,py));
                dc.DrawLine(Glint,new Point(px,py-2.6*r),new Point(px,py+2.6*r));
            }
        }
    }

    private static readonly IBrush Shade = new RadialGradientBrush
    {
        Center=RelativePoint.Center, GradientOrigin=RelativePoint.Center,
        RadiusX=new RelativeScalar(.5,RelativeUnit.Relative), RadiusY=new RelativeScalar(.5,RelativeUnit.Relative),
        GradientStops={ new(Colors.Black,0), new(Colors.Black,.58), new(Color.FromArgb(0,0,0,0),1) }
    }.ToImmutable();
}
