using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Services.Safety;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

// Only the one active discovery can own a pulse. A click stops motion even on a miss,
// while the solid cue stays until the user actually completes or leaves the step.
internal sealed class DiscoveryMotion : IDisposable
{
    private readonly Control _target;
    private readonly Border _glow;
    private readonly FrameClock _beat;
    private readonly Stopwatch _time = Stopwatch.StartNew();
    private readonly bool _adorner;
    private bool _ended;
    internal bool Ended => _ended;
    internal bool IsPulsing => _beat.IsEnabled;

    internal static bool Allowed => AmbientFxCanvas.Env.AllowAmbientLoops && !GentleVisuals.On;
    internal static double Pulse(double seconds) => .48 - .43 * Math.Cos(Math.Tau * seconds / 2.1);
    internal static double Wobble(double seconds) => seconds >= .88 ? 0 :
        Math.Sin(seconds * Math.Tau * 3.2) * Math.Pow(1 - seconds / .88, 2);

    internal static Border Glow(CornerRadius corner) => new()
    {
        CornerRadius = corner, BorderThickness = new Thickness(3),
        BorderBrush = ExploreArt.Ink("#FFEC9D"), BoxShadow = BoxShadows.Parse("0 0 16 3 #FFE99236, 0 0 5 1 #DDFFAD41"),
        IsHitTestVisible = false, Opacity = 0
    };

    internal static DiscoveryMotion? Mark(Control target)
    {
        if (AdornerLayer.GetAdornerLayer(target) is not { } layer) return null;
        var halo = Glow(new CornerRadius(10));
        AdornerLayer.SetAdornedElement(halo,target);
        AdornerLayer.SetIsClipEnabled(halo,true);
        layer.Children.Add(halo);
        return new DiscoveryMotion(target,halo,true);
    }

    internal DiscoveryMotion(Control target, Border glow, bool adorner=false)
    {
        _target = target;
        _glow = glow;
        _adorner = adorner;
        _beat = new FrameClock(glow) { Interval = TimeSpan.FromSeconds(1d/30), PauseWhenInactive = true };
        _beat.Tick += Tick;
        target.AddHandler(InputElement.PointerPressedEvent, Press, RoutingStrategies.Tunnel, true);
        target.DetachedFromVisualTree += Detached;
        AmbientFxCanvas.Env.MotionGateChanged += Update;
        Update();
    }

    private void Press(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(_target).Properties.IsLeftButtonPressed) Dispose();
    }

    private void Tick(object? sender, EventArgs args)
    {
        if (_ended) return;
        if (!Allowed) { Update(); return; }
        if (_glow.IsEffectivelyVisible) _glow.Opacity = Pulse(_time.Elapsed.TotalSeconds);
    }

    private void Update()
    {
        if (_ended) return;
        if (Allowed) _beat.Start();
        else { _beat.Stop(); _glow.Opacity = _adorner ? .76 : 0; }
    }

    private void Detached(object? sender, VisualTreeAttachmentEventArgs e) => Dispose();
    public void Dispose()
    {
        if (_ended) return;
        _ended = true;
        _beat.Stop();
        AmbientFxCanvas.Env.MotionGateChanged -= Update;
        _target.RemoveHandler(InputElement.PointerPressedEvent, Press);
        _target.DetachedFromVisualTree -= Detached;
        if (_adorner) (_glow.Parent as Panel)?.Children.Remove(_glow);
        else _glow.Opacity = 0;
    }

    // One small overshoot as the message arrives. Transform only the art, never a button.
    internal static void Greet(Control face, double angle)
    {
        face.AttachedToVisualTree += Start;
        void Start(object? sender, VisualTreeAttachmentEventArgs args)
        {
            face.AttachedToVisualTree -= Start;
            if (!Allowed) return;
            var tilt = new RotateTransform();
            var rise = new TranslateTransform();
            face.RenderTransform = new TransformGroup { Children = { tilt, rise } };
            face.RenderTransformOrigin = RelativePoint.Center;
            var clock = new FrameClock(face) { Interval = TimeSpan.FromSeconds(1d/60) };
            var time = Stopwatch.StartNew();
            void Stop()
            {
                clock.Stop();
                face.DetachedFromVisualTree -= Gone;
                face.RenderTransform = null;
            }
            void Gone(object? s,VisualTreeAttachmentEventArgs e) => Stop();
            face.DetachedFromVisualTree += Gone;
            clock.Tick += (_,_) =>
            {
                double seconds = time.Elapsed.TotalSeconds;
                if (seconds >= .88 || !Allowed) { Stop(); return; }
                double wave = Wobble(seconds);
                tilt.Angle = wave * angle;
                rise.Y = wave * -4;
            };
            clock.Start();
        }
    }
}
