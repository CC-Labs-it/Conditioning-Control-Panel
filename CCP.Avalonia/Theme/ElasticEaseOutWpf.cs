using Avalonia.Animation.Easings;

namespace ConditioningControlPanel.Avalonia.Theme;

/// <summary>
/// WPF <c>ElasticEase { EasingMode = EaseOut, Oscillations = n, Springiness = s }</c>. Avalonia's
/// <c>ElasticEaseOut</c> is a fixed curve with no oscillation or springiness knobs, so a WPF call site that
/// set them (Chaos pick burst: Oscillations 2, Springiness 5) read looser here. Same arithmetic as WPF's
/// ElasticEase.EaseInCore, mirrored for EaseOut: f(t) = e(t) * sin((2 pi n + pi/2) t),
/// e(t) = (exp(s t) - 1) / (exp(s) - 1).
/// </summary>
public sealed class ElasticEaseOutWpf : Easing
{
    public int Oscillations { get; set; } = 3;
    public double Springiness { get; set; } = 3.0;

    public override double Ease(double progress) => 1 - EaseIn(1 - progress);

    private double EaseIn(double t)
    {
        double n = System.Math.Max(0.0, Oscillations);
        double s = System.Math.Max(0.0, Springiness);
        double expo = s == 0 ? t : (System.Math.Exp(s * t) - 1.0) / (System.Math.Exp(s) - 1.0);
        return expo * System.Math.Sin((System.Math.PI * 2.0 * n + System.Math.PI * 0.5) * t);
    }
}
