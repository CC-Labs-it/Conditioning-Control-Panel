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

    internal static string Head(string rel) => File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", rel));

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
    public void PromoCardTweensUseCustomCurves()
    {
        var head = Head("Views/Windows/PromoCardWindow.axaml.cs");
        Assert.DoesNotContain("new BackEaseOut()", head);
        Assert.Contains("Fade(SettleMs, Back(SettleAmplitude))", head);
        Assert.Contains("Fade(HoverMs, Back(HoverAmplitude))", head);
        Assert.Contains("Fade(RowPopMs, Back(RowPopAmplitude), RowFadeMs)", head);
        Assert.Contains("Fade(StampLandMs, new QuadraticEaseIn(), StampFadeMs)", Head("Views/Windows/PromoCardWindow.Holiday.cs"));
    }

    [Fact]
    public void EveryComboDropdownOpensStillSquareAndShadowless()
    {
        static string Flat(string s) => s.Replace("\r\n", " ").Replace("\n", " ");
        var sources = new[] { Flat(Head("Theme/Styles.xaml")), Flat(Head("Views/Windows/MainShellWindow.axaml")) };
        int combos = 0;
        foreach (var src in sources)
            foreach (Match m in Regex.Matches(src, "<Popup x:Name=\"PART_Popup\"[^>]*IsDropDownOpen[^>]*>\\s*(?:<!--.*?-->\\s*)?<Border\\b[^>]*>"))
            {
                combos++;
                Assert.DoesNotContain("PopupOpenFx.Animation", m.Value);
                Assert.Contains("WindowManagerAddShadowHint=\"False\"", m.Value);
                Assert.Contains("CornerRadius=\"0\"", m.Value);
                Assert.DoesNotContain("BoxShadow", m.Value);
            }
        Assert.Equal(4, combos);
        Assert.DoesNotContain("PopupOpenFx.Animation=\"Slide\"", string.Concat(sources));
    }

    [Fact]
    public void HelpCardAndAccountMenuFade()
    {
        Assert.Contains("PopupOpenFx.SetAnimation(_popup, PopupOpenFx.Motion.Fade)", Head("Controls/HelpPopover.cs"));
        Assert.Contains("_popup = new FadePopup", Head("Controls/HelpPopover.cs"));
        Assert.Matches("<fx:FadePopup x:Name=\"ProfileBubblePopup\"[^>]*fx:PopupOpenFx.Animation=\"Fade\"",
            Head("Views/Windows/MainShellWindow.axaml"));
        Assert.Equal(150, ConditioningControlPanel.Avalonia.Controls.PopupOpenFx.DurationMs);
    }

    [Fact]
    public void HubMenuGlowPulsesOnExpectedNumbers()
    {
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
    [InlineData("Controls/CirceSays.cs", "BackEaseOutAmplitude { Amplitude = 0.5 }")]
    [InlineData("Controls/CircesMoodMeter.cs", "BackEaseOutAmplitude { Amplitude = 0.4 }")]
    [InlineData("Controls/CircesMoodMeter.cs", "ElasticEaseOutWpf { Oscillations = 1, Springiness = 4 }")]
    [InlineData("Controls/ChasterRailChip.cs", "ElasticEaseOutWpf { Oscillations = 1, Springiness = 5 }")]
    [InlineData("Controls/ChasterRailChip.cs", "ElasticEaseOutWpf { Oscillations = 1, Springiness = 4 }")]
    [InlineData("Controls/TierBadge.cs", "BackEaseOutAmplitude { Amplitude = 0.6 }")]
    [InlineData("Views/Tabs/BlinkTrainerTabView.axaml.cs", "BackEaseOutAmplitude { Amplitude = 0.6 }")]
    [InlineData("Views/Tabs/ChasterTabView.BillFx.cs", "BackEaseOutAmplitude { Amplitude = 0.4 }")]
    [InlineData("Views/Tabs/ChasterTabView.TagFx.cs", "BackEaseOutAmplitude.Out(q, 0.6)")]
    [InlineData("Views/Tabs/EnhancementsTabView.axaml.cs", "BackEaseOutAmplitude { Amplitude = 0.4 }")]
    [InlineData("Views/Tabs/SettingsTabView.FavoritesDrawer.cs", "BackEaseOutAmplitude { Amplitude = 0.6 }")]
    [InlineData("Views/Tabs/SettingsTabView.FavoritesDrawer.cs", "ReversedEasing(ease)")]
    public void SweptEasesCarryExpectedCurves(string head, string headEase)
    {
        Assert.Contains(headEase, Head(head));
    }

    [Theory]
    [InlineData("Views/Deeper/DeeperEditorWindow.axaml", "EditorHelpPopup")]
    [InlineData("Views/Deeper/DeeperEditorWindow.axaml", "ValidationDetailsPopup")]
    [InlineData("Views/Deeper/EnhancementPlayerWindow.axaml", "ChangePopup")]
    [InlineData("Views/Tabs/RemoteControlTabView.axaml", "EmoteEditPopup")]
    [InlineData("Views/Windows/SessionEditorWindow.axaml", "SettingsPopup")]
    public void NamedPopupsFade(string head, string name)
    {
        Assert.Contains("fx:PopupOpenFx.Animation=\"Fade\"", PopupTag(Head(head), name));
        Assert.StartsWith("<fx:FadePopup", PopupTag(Head(head), name));
    }

    /// <summary>The opening tag of the popup named <paramref name="name"/>.</summary>
    private static string PopupTag(string xaml, string name) =>
        Regex.Match(xaml, $"<(?:fx:Fade)?Popup\\b[^>]*x:Name=\"{name}\"[^>]*>", RegexOptions.Singleline).Value;

    [Fact]
    public void VatSurfaceAndPourGlowWithDropShadow()
    {
        var vat = Head("Controls/VatGlassCanvas.cs");
        Assert.Contains("SKImageFilter.CreateDropShadow(0, 0, 4, 4,", vat);
        Assert.Contains("GlowLine(context, new Rect(0, 0, w, h), surfacePts.ToArray(), _liquidEdge, 2);", vat);
        Assert.Contains("WithA(_liquidEdge, 230), 3.2f, _liquidEdge);", vat);
    }

    [Fact]
    public void HubCheckboxesPop()
    {
        var hub = Head("Views/Chaos/ChaosHubWindow.axaml");
        Assert.Contains("<Style Selector=\"^:checked /template/ Grid#DotHost\">", hub);
        Assert.Contains("<Animation Duration=\"0:0:0.14\">", hub);
        Assert.Contains("<KeyFrame Cue=\"50%\"><Setter Property=\"ScaleTransform.ScaleX\" Value=\"1.18\"/>", hub);
        Assert.Contains("^:indeterminate /template/ Border#Dot", hub);
    }

    [Theory]
    [InlineData("Views/Dialogs/ProfileCustomizeDialog.axaml", "#FF69B4")]
    [InlineData("Views/Dialogs/WardrobeEditorDialog.axaml", "#5EC8F2")]
    public void DialogTitlesGlow(string head, string colour)
    {
        Assert.Contains($"GlowColor=\"{colour}\" GlowRadius=\"16\" GlowOpacity=\"0.6\"/>", Head(head));
    }
}
