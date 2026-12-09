using Avalonia.Animation.Easings;

namespace ConditioningControlPanel.Avalonia.Theme;

/// <summary>
/// WPF <c>BackEase { EasingMode = EaseOut, Amplitude = a }</c>. Avalonia's <c>BackEaseOut</c> has no
/// amplitude (it is WPF's default 1.0), which overshoots a button press release about three times
/// harder than WPF's 0.3 (Controls.xaml:77). Same arithmetic as WPF: f(t) = t^3 - a*t*sin(pi*t), mirrored.
/// </summary>
public sealed class BackEaseOutAmplitude : Easing
{
    public double Amplitude { get; set; } = 1.0;

    public override double Ease(double progress) => Out(progress, Amplitude);

    /// <summary>The same curve as a function, for a hand-stepped beat.</summary>
    public static double Out(double progress, double amplitude)
    {
        double t = 1 - progress;
        return 1 - (t * t * t - amplitude * t * System.Math.Sin(System.Math.PI * t));
    }
}

/// <summary>
/// An easing played backwards in time, as WPF's <c>AutoReverse</c> plays the return half of a timeline:
/// value(p) = 1 - inner(1 - p) on the way back.
/// </summary>
public sealed class ReversedEasing : Easing
{
    private readonly Easing _inner;
    public ReversedEasing(Easing inner) => _inner = inner;
    public override double Ease(double progress) => 1 - _inner.Ease(1 - progress);
}
