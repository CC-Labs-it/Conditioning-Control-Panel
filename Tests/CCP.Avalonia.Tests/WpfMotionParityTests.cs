using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using ConditioningControlPanel.Avalonia.Theme;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Windows;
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

    // ---- item 8: promo / holiday card --------------------------------------------------------------

    [Fact]
    public void PromoCardTweensCarryWpfsNumbers()
    {
        var playIn = Wpf("Windows/PromoCardWindow.xaml.cs").Replace("\r\n", "\n");
        Assert.Contains($"new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds({PromoCardWindow.EntranceFadeMs}))", playIn);
        Assert.Contains($"new BackEase {{ Amplitude = {Inv(PromoCardWindow.SettleAmplitude)}, EasingMode = EasingMode.EaseOut }};\n        var d = TimeSpan.FromMilliseconds({PromoCardWindow.SettleMs});", playIn);
        var parts = Wpf("Windows/PromoCardWindow.Parts.cs").Replace("\r\n", "\n");
        Assert.Contains($"var d = TimeSpan.FromMilliseconds({PromoCardWindow.HoverMs});\n        var ease = new BackEase {{ Amplitude = {Inv(PromoCardWindow.HoverAmplitude)}, EasingMode = EasingMode.EaseOut }};", parts);
        Assert.Contains($"var d = TimeSpan.FromMilliseconds({PromoCardWindow.RowPopMs});", parts);
        Assert.Contains($"EasingFunction = new BackEase {{ Amplitude = {Inv(PromoCardWindow.RowPopAmplitude)}, EasingMode = EasingMode.EaseOut }}", parts);
        Assert.Contains($"var show = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds({PromoCardWindow.RowFadeMs}))", parts);
        var holiday = Wpf("Windows/PromoCardWindow.Holiday.cs").Replace("\r\n", "\n");
        Assert.Contains($"var d = TimeSpan.FromMilliseconds({PromoCardWindow.StampLandMs});\n        var at = TimeSpan.FromMilliseconds({PromoCardWindow.StampAtMs});", holiday);
        Assert.Contains($"var show = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds({PromoCardWindow.StampFadeMs}))", holiday);

        var head = Head("Views/Windows/PromoCardWindow.axaml.cs");
        Assert.DoesNotContain("new BackEaseOut()", head);
        Assert.Contains("Fade(SettleMs, Back(SettleAmplitude))", head);
        Assert.Contains("Fade(HoverMs, Back(HoverAmplitude))", head);
        Assert.Contains("Fade(RowPopMs, Back(RowPopAmplitude), RowFadeMs)", head);
        Assert.Contains("Fade(StampLandMs, new QuadraticEaseIn(), StampFadeMs)", Head("Views/Windows/PromoCardWindow.Holiday.cs"));
    }

    // ---- items 3 and 4: popup open motion -----------------------------------------------------------

    [Fact]
    public void EveryComboDropdownSlidesAsWpfsDo()
    {
        Assert.Contains("PopupAnimation=\"Slide\"", Wpf("Resources/Theme/Inputs.xaml"));
        Assert.Equal(2, Regex.Matches(Wpf("MainWindow/MainWindow.xaml"), "PopupAnimation=\"Slide\"").Count);
        Assert.Contains("PopupAnimation=\"Slide\"", Wpf("Resources/Theme/MainWindow.xaml"));
        var styles = Head("Theme/Styles.xaml");
        Assert.Matches("<Popup x:Name=\"PART_Popup\"[^>]*fx:PopupOpenFx.Animation=\"Slide\"[^>]*IsDropDownOpen", styles.Replace("\r\n", " ").Replace("\n", " "));
        var shell = Head("Views/Windows/MainShellWindow.axaml").Replace("\r\n", " ").Replace("\n", " ");
        var combos = Regex.Matches(shell, "<Popup x:Name=\"PART_Popup\" IsOpen=\"\\{TemplateBinding IsDropDownOpen\\}\"[^>]*>");
        Assert.Equal(3, combos.Count);
        Assert.All(combos, m => Assert.Contains("fx:PopupOpenFx.Animation=\"Slide\"", m.Value));
    }

    [Fact]
    public void HelpCardAndAccountMenuFadeAsWpfsDo()
    {
        Assert.Contains("PopupAnimation = PopupAnimation.Fade", Wpf("Controls/HelpPopover.cs"));
        Assert.Matches("x:Name=\"ProfileBubblePopup\"[^>]*PopupAnimation=\"Fade\"",
            Wpf("MainWindow/MainWindow.xaml").Replace("\r\n", " ").Replace("\n", " "));
        Assert.Contains("PopupOpenFx.SetAnimation(_popup, PopupOpenFx.Motion.Fade)", Head("Controls/HelpPopover.cs"));
        Assert.Matches("<Popup x:Name=\"ProfileBubblePopup\"[^>]*fx:PopupOpenFx.Animation=\"Fade\"",
            Head("Views/Windows/MainShellWindow.axaml"));
        // WPF Popup.AnimationDelayTime.
        Assert.Equal(150, ConditioningControlPanel.Avalonia.Controls.PopupOpenFx.DurationMs);
    }

    // ---- item 6: Chaos hub menu art glow (never constructs ChaosHubWindow: it starts menu music) ------------

    [Fact]
    public void HubMenuGlowPulsesOnWpfsNumbers()
    {
        var wpf = Wpf("Chaos/ChaosHubWindow.xaml.cs");
        Assert.Contains($"Loop({Inv(ChaosHubWindow.MenuGlowBlurFrom)}, {Inv(ChaosHubWindow.MenuGlowBlurTo)}, {Inv(ChaosHubWindow.MenuGlowHalfPeriodS)})", wpf);
        Assert.Contains($"Loop({Inv(ChaosHubWindow.MenuGlowOpacityFrom)}, {Inv(ChaosHubWindow.MenuGlowOpacityTo)}, {Inv(ChaosHubWindow.MenuGlowHalfPeriodS)})", wpf);
        Assert.Contains($"<DropShadowEffect Color=\"#FFE84393\" ShadowDepth=\"0\" BlurRadius=\"{Inv(ChaosHubWindow.MenuGlowRestBlur)}\" Opacity=\"{Inv(ChaosHubWindow.MenuGlowRestOpacity)}\"/>",
            Wpf("Chaos/ChaosHubWindow.xaml"));

        // SineEase EaseInOut, AutoReverse: the low end at 0, the high end at 2.4 s, back at 4.8 s, the middle at 1.2 s.
        Assert.Equal((16d, 0.55), Round(ChaosHubWindow.MenuGlowAt(0, still: false)));
        Assert.Equal((34d, 0.95), Round(ChaosHubWindow.MenuGlowAt(2.4, still: false)));
        Assert.Equal((16d, 0.55), Round(ChaosHubWindow.MenuGlowAt(4.8, still: false)));
        Assert.Equal((25d, 0.75), Round(ChaosHubWindow.MenuGlowAt(1.2, still: false)));
        Assert.Equal((20d, 0.7), Round(ChaosHubWindow.MenuGlowAt(3.3, still: true)));

        var axaml = Head("Views/Chaos/ChaosHubWindow.axaml").Replace("\r\n", "\n");
        var panel = Regex.Match(axaml, "<Border x:Name=\"MenuArtPanel\".*?<Grid x:Name=\"MenuArtClip\"", RegexOptions.Singleline).Value;
        Assert.NotEmpty(panel);
        Assert.DoesNotContain("Effect", panel);   // no blur over the breathing art
        Assert.Contains("<Border x:Name=\"MenuArtGlow\"", axaml);
        Assert.Contains("_menuArtGlow.BoxShadow = MenuGlowShadow(MenuGlowAt(seconds, still));", Head("Views/Chaos/ChaosHubWindow.Menu.cs"));

        static (double, double) Round((double Blur, double Opacity) g) => (Math.Round(g.Blur, 6), Math.Round(g.Opacity, 6));
    }

    internal static string Inv(double v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);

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

    // ---- item 12: the sweep (stock BackEaseOut / spring curves, dropped fades and glows) -----------

    /// <summary>Each row: a head file and the exact easing it now carries, then the WPF file and the
    /// literal it was taken from. A row failing on the WPF side means WPF moved and the head must follow.</summary>
    [Theory]
    [InlineData("Controls/CirceSays.cs", "BackEaseOutAmplitude { Amplitude = 0.5 }", "Controls/CirceSays.cs", "Amplitude = 0.5, EasingMode = EasingMode.EaseOut")]
    [InlineData("Controls/CircesMoodMeter.cs", "BackEaseOutAmplitude { Amplitude = 0.4 }", "Controls/CircesMoodMeter.cs", "Amplitude = 0.4, EasingMode = EasingMode.EaseOut")]
    [InlineData("Controls/CircesMoodMeter.cs", "ElasticEaseOutWpf { Oscillations = 1, Springiness = 4 }", "Controls/CircesMoodMeter.cs", "Oscillations = 1, Springiness = 4")]
    [InlineData("Controls/ChasterRailChip.cs", "ElasticEaseOutWpf { Oscillations = 1, Springiness = 5 }", "Controls/ChasterRailChip.cs", "Oscillations = 1, Springiness = 5")]
    [InlineData("Controls/ChasterRailChip.cs", "ElasticEaseOutWpf { Oscillations = 1, Springiness = 4 }", "Controls/ChasterRailChip.cs", "Oscillations = 1, Springiness = 4")]
    [InlineData("Controls/TierBadge.cs", "BackEaseOutAmplitude { Amplitude = 0.6 }", "Controls/TierBadge.cs", "EasingMode = EasingMode.EaseOut, Amplitude = 0.6")]
    [InlineData("Views/Tabs/BlinkTrainerTabView.axaml.cs", "BackEaseOutAmplitude { Amplitude = 0.6 }", "MainWindow/MainWindow.BlinkTrainer.cs", "EasingMode = EasingMode.EaseOut, Amplitude = 0.6")]
    [InlineData("Views/Tabs/ChasterTabView.BillFx.cs", "BackEaseOutAmplitude { Amplitude = 0.4 }", "Views/Tabs/ChasterTabView.Fx.cs", "Amplitude = 0.4, EasingMode = EasingMode.EaseOut")]
    [InlineData("Views/Tabs/ChasterTabView.TagFx.cs", "BackEaseOutAmplitude.Out(q, 0.6)", "Views/Tabs/ChasterTabView.Fx.cs", "new BackEase { Amplitude = 0.6, EasingMode = EasingMode.EaseOut }")]
    [InlineData("Views/Tabs/EnhancementsTabView.axaml.cs", "BackEaseOutAmplitude { Amplitude = 0.4 }", "MainWindow/MainWindow.EnhancementsFx.cs", "EasingMode = EasingMode.EaseOut, Amplitude = 0.4")]
    [InlineData("Views/Tabs/SettingsTabView.FavoritesDrawer.cs", "BackEaseOutAmplitude { Amplitude = 0.6 }", "Views/Tabs/SettingsTabView.xaml.cs", "EasingMode.EaseOut, Amplitude = 0.6")]
    [InlineData("Views/Tabs/SettingsTabView.FavoritesDrawer.cs", "ReversedEasing(ease)", "Views/Tabs/SettingsTabView.xaml.cs", "AutoReverse = true")]
    public void SweptEasesCarryWpfsNumbers(string head, string headEase, string wpf, string wpfEase)
    {
        Assert.Contains(headEase, Head(head));
        Assert.Contains(wpfEase, Wpf(wpf));
    }

    [Theory]
    [InlineData("Views/Deeper/DeeperEditorWindow.axaml", "EditorHelpPopup", "Views/Deeper/DeeperEditorWindow.xaml")]
    [InlineData("Views/Deeper/DeeperEditorWindow.axaml", "ValidationDetailsPopup", "Views/Deeper/DeeperEditorWindow.xaml")]
    [InlineData("Views/Deeper/EnhancementPlayerWindow.axaml", "ChangePopup", "Views/Deeper/EnhancementPlayerWindow.xaml")]
    [InlineData("Views/Tabs/RemoteControlTabView.axaml", "EmoteEditPopup", "Views/Tabs/RemoteControlTabView.xaml")]
    [InlineData("Views/Windows/SessionEditorWindow.axaml", "SettingsPopup", "Windows/SessionEditorWindow.xaml")]
    public void NamedPopupsFadeAsWpfsDo(string head, string name, string wpf)
    {
        static string Tag(string xaml, string name) =>
            Regex.Match(xaml, $"<Popup\\b[^>]*x:Name=\"{name}\"[^>]*>", RegexOptions.Singleline).Value;
        Assert.Contains("PopupAnimation=\"Fade\"", Tag(Wpf(wpf), name));
        Assert.Contains("fx:PopupOpenFx.Animation=\"Fade\"", Tag(Head(head), name));
    }

    [Fact]
    public void VatSurfaceAndPourGlowWithWpfsDropShadow()
    {
        Assert.Contains("SKImageFilter.CreateDropShadow(0, 0, 4, 4, _liquidEdge)", Wpf("Controls/VatGlassCanvas.cs"));
        var vat = Head("Controls/VatGlassCanvas.cs");
        Assert.Contains("SKImageFilter.CreateDropShadow(0, 0, 4, 4,", vat);
        Assert.Contains("GlowLine(context, new Rect(0, 0, w, h), surfacePts.ToArray(), _liquidEdge, 2);", vat);
        Assert.Contains("WithA(_liquidEdge, 230), 3.2f, _liquidEdge);", vat);
    }

    [Fact]
    public void HubCheckboxesPopAsTheHouseCheckDoes()
    {
        var wpf = Wpf("Resources/Theme/Inputs.xaml");
        Assert.Contains("<EasingDoubleKeyFrame KeyTime=\"0:0:0.07\" Value=\"1.18\"/>", wpf);
        Assert.Contains("<EasingDoubleKeyFrame KeyTime=\"0:0:0.14\" Value=\"1\"/>", wpf);
        var hub = Head("Views/Chaos/ChaosHubWindow.axaml");
        Assert.Contains("<Style Selector=\"^:checked /template/ Grid#DotHost\">", hub);
        Assert.Contains("<Animation Duration=\"0:0:0.14\">", hub);
        Assert.Contains("<KeyFrame Cue=\"50%\"><Setter Property=\"ScaleTransform.ScaleX\" Value=\"1.18\"/>", hub);
        Assert.Contains("^:indeterminate /template/ Border#Dot", hub);
    }

    [Theory]
    [InlineData("Views/Dialogs/ProfileCustomizeDialog.axaml", "Dialogs/ProfileCustomizeDialog.xaml", "#FF69B4")]
    [InlineData("Views/Dialogs/WardrobeEditorDialog.axaml", "Dialogs/WardrobeEditorDialog.xaml", "#5EC8F2")]
    public void DialogTitlesGlowAsWpfsDo(string head, string wpf, string colour)
    {
        Assert.Contains($"<DropShadowEffect Color=\"{colour}\" BlurRadius=\"16\" ShadowDepth=\"0\" Opacity=\"0.6\"/>", Wpf(wpf));
        Assert.Contains($"GlowColor=\"{colour}\" GlowRadius=\"16\" GlowOpacity=\"0.6\"/>", Head(head));
    }
}
