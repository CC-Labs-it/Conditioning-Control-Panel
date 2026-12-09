using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using ConditioningControlPanel.Avalonia.Theme;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Motion parity with WPF 7.4.5 (lane j9): each duration and overshoot the head carries is pinned to the
/// number WPF's own source holds, read from the WPF tree in the same checkout where the number is a literal.
/// </summary>
public sealed class WpfMotionParityTests
{
    internal static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    internal static string Wpf(string rel) => File.ReadAllText(Path.Combine(RepoRoot(), "ConditioningControlPanel", rel));
    internal static string Head(string rel) => File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", rel));

    private static double[] Amplitudes(string code) =>
        Regex.Matches(code, @"Amplitude = (?:punch \? )?([0-9.]+)(?: : ([0-9.]+))?")
            .SelectMany(m => m.Groups[2].Success
                ? new[] { double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture),
                          double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) }
                : new[] { double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) })
            .ToArray();

    // ---- item 7: Chaos overlay and HUD pops --------------------------------------------------------

    [Fact]
    public void ChaosOverlayPopsCarryWpfsAmplitudes() =>
        Assert.Equal(Amplitudes(Wpf("Chaos/ChaosOverlayWindow.xaml.cs")),
            new[] { ChaosPopEase.Countdown, ChaosPopEase.DraftReveal, ChaosPopEase.PickBounce,
                    ChaosPopEase.RewardChip, ChaosPopEase.PortraitSlide, ChaosPopEase.LineBox });

    [Fact]
    public void ChaosHudPopsCarryWpfsAmplitudes() =>
        Assert.Equal(Amplitudes(Wpf("Chaos/ChaosHudWindow.xaml.cs")),
            new[] { ChaosPopEase.StreakPunch, ChaosPopEase.ScorePop, ChaosPopEase.MeterPunch, ChaosPopEase.MeterSettle });

    [Fact]
    public void ChaosElasticPopsCarryWpfsOscillationsAndSpringiness()
    {
        foreach (var file in new[] { "Chaos/ChaosOverlayWindow.xaml.cs", "Chaos/ChaosHudWindow.xaml.cs" })
        {
            var code = Wpf(file);
            Assert.Contains($"Oscillations = {ChaosPopEase.ElasticOscillations}", code);
            Assert.Contains($"Springiness = {ChaosPopEase.ElasticSpringiness}", code);
        }
    }

    [Fact]
    public void ChaosPopsNoLongerUseTheStockCurves()
    {
        var overlay = Head("Views/Chaos/ChaosOverlayWindow.axaml.cs");
        Assert.DoesNotContain("new BackEaseOut()", overlay);
        Assert.DoesNotContain("new ElasticEaseOut()", overlay);
        var hud = Head("Views/Chaos/ChaosHudWindow.axaml.cs");
        Assert.DoesNotContain("new ElasticEaseOut()", hud);
        // The streak drop's dip is WPF's default BackEase (Amplitude 1, ChaosHudWindow.xaml.cs:782): the one stock curve left.
        Assert.Single(Regex.Matches(hud, @"new BackEaseOut\(\)"));
        Assert.Equal(6, Regex.Matches(overlay, @"ChaosPopEase\.Back\(").Count);
        Assert.Equal(3, Regex.Matches(hud, @"ChaosPopEase\.Back\(").Count);
    }

    /// <summary>WPF BackEase.EaseInCore: t^3 - a t sin(pi t), mirrored for EaseOut.</summary>
    [Theory]
    [InlineData(0.4)]
    [InlineData(0.6)]
    [InlineData(1.0)]
    public void BackEaseOutAmplitudeIsWpfsCurve(double a)
    {
        var ease = new BackEaseOutAmplitude { Amplitude = a };
        for (double p = 0; p <= 1.0001; p += 0.05)
        {
            double u = 1 - p;
            Assert.Equal(1 - (u * u * u - a * u * Math.Sin(Math.PI * u)), ease.Ease(p), 9);
        }
        Assert.Equal(0, ease.Ease(0), 9);
        Assert.Equal(1, ease.Ease(1), 9);
    }

    /// <summary>WPF ElasticEase.EaseInCore with Oscillations 2, Springiness 5, mirrored for EaseOut.</summary>
    [Fact]
    public void ElasticEaseOutWpfIsWpfsCurve()
    {
        var ease = new ElasticEaseOutWpf { Oscillations = 2, Springiness = 5 };
        for (double p = 0; p <= 1.0001; p += 0.05)
        {
            double t = 1 - p;
            double expo = (Math.Exp(5 * t) - 1) / (Math.Exp(5) - 1);
            Assert.Equal(1 - expo * Math.Sin((Math.PI * 2 * 2 + Math.PI / 2) * t), ease.Ease(p), 9);
        }
        Assert.Equal(1, ease.Ease(1), 9);
    }
}
