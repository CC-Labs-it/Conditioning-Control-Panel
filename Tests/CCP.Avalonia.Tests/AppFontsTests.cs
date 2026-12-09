using System;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class AppFontsTests
{
    [Fact]
    public Task SharedMonoResourceMatchesWpfApplication() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApplication();
        var app = Application.Current!;
        Assert.True(app.TryFindResource("Font.Mono", out var value));
        Assert.Equal(new[] { "Cascadia Mono", "Consolas", "Courier New" }, Assert.IsType<FontFamily>(value).FamilyNames);
        // A real consumer: the exception detail of the update-failed dialog (WPF UpdateFailedDialog.xaml).
        var window = new UpdateFailedDialog("t", "m", "System.IO.IOException: detail");
        var label = window.FindControl<TextBlock>("TxtDetail")!;
        // Second consumer: the Companion context-wire chip (WPF CompanionTheme.xaml:1280).
        var companion = (ResourceDictionary)AvaloniaXamlLoader.Load(
            new Uri("avares://CCP.Avalonia/Views/Controls/Companion/Themes/CompanionTheme.axaml"));
        var wire = new TextBlock { Theme = (ControlTheme)companion["CmpWireTextStyle"]! };
        var wireHost = new Window { Content = wire };
        try
        {
            // Attach to a resource host without measuring text through another suite's font setup.
            window.ApplyStyling();
            label.ApplyStyling();
            wireHost.ApplyStyling();
            wire.ApplyStyling();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(value, label.FontFamily);
            Assert.Equal(value, wire.FontFamily);
            var replacement = new FontFamily(AppFonts.Mono);
            app.Resources["Font.Mono"] = replacement;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(replacement, label.FontFamily);
            Assert.Equal(replacement, wire.FontFamily);
        }
        finally
        {
            window.Close();
            wireHost.Close();
            app.Resources["Font.Mono"] = value;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task EveryWpfMonoFamilyResolvesToBundledFixedWidthFaceOffWindows() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApplication();
        if (OperatingSystem.IsWindows()) return Task.CompletedTask;
        // The names a consumer actually writes: the shared composite chain and each link. Avalonia
        // walks a composite's FamilyNames in order and applies FontFamilyMappings per name, so the
        // chain's FIRST link must be mapped or an installed face could win before the bundled one.
        var mappings = AppFonts.Options(systemEmoji: false).FontFamilyMappings!;
        // Other suites in the same testhost build the app without AppFonts.Options; only resolve the
        // raw names through the live FontManager when it carries our options (Selawik default off Windows).
        var live = FontManager.Current.DefaultFontFamily.Name == new FontFamily(AppFonts.Default).Name;
        foreach (var name in new[] { "Cascadia Mono, Consolas, Courier New", "Cascadia Mono", "Consolas", "Courier New", "monospace" })
        {
            var first = new FontFamily(name).FamilyNames[0];
            Assert.True(mappings.TryGetValue(first, out var mapped), name);
            var typeface = new Typeface(live ? new FontFamily(name) : mapped!);
            Assert.True(FontManager.Current.TryGetGlyphTypeface(typeface, out var glyphs), name);
            Assert.True(glyphs!.FamilyName == "Noto Sans Mono", $"{name} -> {glyphs.FamilyName}");
            Assert.True(glyphs.CharacterToGlyphMap.TryGetGlyph('i', out var narrow));
            Assert.True(glyphs.CharacterToGlyphMap.TryGetGlyph('W', out var wide));
            Assert.True(glyphs.TryGetHorizontalGlyphAdvance(narrow, out var narrowAdvance));
            Assert.True(glyphs.TryGetHorizontalGlyphAdvance(wide, out var wideAdvance));
            Assert.True(narrowAdvance > 0);
            Assert.Equal(narrowAdvance, wideAdvance);
        }
        return Task.CompletedTask;
    });

    /// <summary>2026-11-06: off Windows every WPF display face draws its bundled look-alike, at the asked weight
    /// (the marquee's "Impact, Arial Black, Segoe UI" drew a fallback face on the Linux beta).</summary>
    [Fact]
    public Task EveryWpfDisplayFamilyResolvesToBundledLookAlikeOffWindows() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApplication();
        if (OperatingSystem.IsWindows()) return Task.CompletedTask;
        var fonts = FontManager.Current;
        if (fonts.DefaultFontFamily.Name != new FontFamily(AppFonts.Default).Name) return Task.CompletedTask; // foreign font setup
        foreach (var (chain, weight, family, minWeight) in new[]
        {
            ("Impact, Arial Black, Segoe UI", FontWeight.Bold, "Anton", 400),
            ("Segoe UI", FontWeight.Normal, "CCP Sans", 400),
            // WPF draws Medium from Segoe UI Semibold (lane-q6.log); Avalonia's own nearest match would draw Regular.
            ("Segoe UI", FontWeight.Medium, "CCP Sans", 600),
            ("Segoe UI", FontWeight.SemiBold, "CCP Sans", 600),
            ("Segoe UI", FontWeight.Bold, "CCP Sans", 700),
            ("Comic Sans MS, Segoe UI", FontWeight.Normal, "Comic Neue", 400),
            ("Comic Sans MS", FontWeight.Bold, "Comic Neue", 700),
            // Segoe UI Black is a Segoe UI face in WPF, so its stand-in is CCP Sans too (Bold, emboldened: no Black cut).
            ("Segoe UI Black, Segoe UI", FontWeight.Black, "CCP Sans", 700),
            ("$Default", FontWeight.Normal, "CCP Sans", 400),
        })
        {
            Assert.True(fonts.TryGetGlyphTypeface(new Typeface(new FontFamily(chain), FontStyle.Normal, weight), out var face), chain);
            Assert.True(face!.FamilyName.StartsWith(family, StringComparison.Ordinal), $"{chain} {weight} -> {face.FamilyName}");
            Assert.True((int)face.Weight >= minWeight, $"{chain} {weight} -> {face.FamilyName} weight {face.Weight}");
        }
        // Fredoka (both OSes): each weight draws its own instance, as WPF's DirectWrite does, not the
        // variable font's Light default (every "Fredoka, Segoe UI" label drew thin; 2026-11-06).
        foreach (var (weight, expected) in new[] { (FontWeight.Normal, 400), (FontWeight.SemiBold, 600), (FontWeight.Bold, 700) })
        {
            Assert.True(fonts.TryGetGlyphTypeface(new Typeface(new FontFamily("Fredoka, Segoe UI"), FontStyle.Normal, weight), out var fredoka));
            Assert.StartsWith("Fredoka", fredoka!.FamilyName);
            Assert.Equal(expected, (int)fredoka.Weight);
        }
        // SemiBold is its own face (WPF Segoe UI Semibold), not Bold.
        Assert.True(fonts.TryGetGlyphTypeface(new Typeface(new FontFamily("Segoe UI"), FontStyle.Normal, FontWeight.SemiBold), out var semi));
        Assert.Equal(600, (int)semi!.Weight);
        // CCP Sans keeps Segoe UI's line height (2210+514 / 2048 em), which WPF lays text out on.
        Assert.InRange(semi.Metrics.LineSpacing / (double)semi.Metrics.DesignEmHeight, 1.32, 1.34);
        // Selawik is Latin-only: Cyrillic (ru UI) and Greek go to the bundled Inter, not a fontconfig pick.
        foreach (var cp in new[] { 0x0416, 0x03A9 })
        {
            Assert.True(fonts.TryMatchCharacter(cp, FontStyle.Normal, FontWeight.Normal, FontStretch.Normal,
                new FontFamily(AppFonts.UiSans), null, out var match), $"U+{cp:X4}");
            Assert.Contains("Inter", match.FontFamily.Name);
        }
        return Task.CompletedTask;
    });

    /// <summary>The default face must reach controls, not only FontManager: a theme resource
    /// (Fluent ContentControlThemeFontFamily) naming Inter would keep every unstyled label in Inter.
    /// Type faces 2026-12-09: Segoe UI on Windows (what WPF 7.4.5 draws), CCP Sans elsewhere.</summary>
    [Fact]
    public Task UnstyledTextDrawsTheDefaultFace() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApplication();
        if (FontManager.Current.DefaultFontFamily.Name != new FontFamily(AppFonts.Default).Name) return Task.CompletedTask;
        var expected = OperatingSystem.IsWindows() ? "Segoe UI" : "CCP Sans";
        var text = new TextBlock { Text = "Settings" };
        var button = new Button { Content = "Start" };
        var host = new Window { Content = new StackPanel { Children = { text, button } } };
        host.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.True(Application.Current!.TryFindResource("ContentControlThemeFontFamily", out var theme));
            Assert.Equal(new FontFamily(AppFonts.Default).Name, Assert.IsType<FontFamily>(theme).Name);
            foreach (var family in new[] { text.FontFamily, button.FontFamily, host.FontFamily })
            {
                Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(family), out var face), family.ToString());
                Assert.True(face!.FamilyName == expected, $"{family} -> {face.FamilyName}");
            }
        }
        finally { host.Close(); }
        return Task.CompletedTask;
    });

    /// <summary>Type faces 2026-12-09: the per-system rule. Windows draws the system Segoe UI and maps nothing but
    /// Fredoka; every other system draws the bundled CCP Sans for every Segoe UI name WPF writes.</summary>
    [Fact]
    public void TheDefaultFaceIsWpfsSegoeUiOnWindowsAndItsStandInElsewhere()
    {
        Assert.Equal("Segoe UI", AppFonts.DefaultFor(windows: true));
        Assert.Equal(AppFonts.UiSans, AppFonts.DefaultFor(windows: false));
        var win = AppFonts.Options(systemEmoji: false, windows: true);
        Assert.Equal("Segoe UI", win.DefaultFamilyName);
        Assert.Equal(new[] { "Fredoka" }, win.FontFamilyMappings!.Keys);
        var linux = AppFonts.Options(systemEmoji: false, windows: false);
        Assert.Equal(AppFonts.UiSans, linux.DefaultFamilyName);
        foreach (var (name, family) in new[]
        {
            ("Segoe UI", "CCP Sans"), ("Segoe UI Semibold", "CCP Sans Semibold"), ("Segoe UI Light", "CCP Sans Light"),
            ("Segoe UI Black", "CCP Sans Black"), ("Impact", "Anton"), ("Comic Sans MS", "Comic Neue"), ("Consolas", "Noto Sans Mono"),
        })
            Assert.Equal(family, linux.FontFamilyMappings![name].Name);
    }

    /// <summary>On Windows "Segoe UI" draws, weight by weight, the face WPF 7.4.5 draws (measured with WPF's own
    /// Typeface.TryGetGlyphTypeface, lane-q6.log): Medium is Semibold and ExtraBold is Black, never a synthetic bold.</summary>
    [Fact]
    public Task OnWindowsSegoeUiDrawsWpfsFaceForEachWeight() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApplication();
        if (!OperatingSystem.IsWindows()) return Task.CompletedTask;
        foreach (var (weight, family, face) in WpfSegoeUi)
        {
            Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(new FontFamily("Segoe UI"), FontStyle.Normal, weight), out var g), weight.ToString());
            Assert.True(g!.FamilyName == family && (int)g.Weight == face && g.FontSimulations == FontSimulations.None,
                $"{weight} -> {g.FamilyName} {(int)g.Weight} {g.FontSimulations}");
        }
        return Task.CompletedTask;
    });

    /// <summary>The bundled stand-in answers each weight with the Segoe UI face WPF would draw, on any host (the
    /// collection is registered on every system): Medium -> Semibold, ExtraBold/Black -> its heaviest (Bold, emboldened).</summary>
    [Fact]
    public Task TheSegoeUiStandInDrawsWpfsWeightForEachAskedWeight() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApplication();
        AppFonts.EnsureUiSans(FontManager.Current);
        foreach (var (weight, _, face) in WpfSegoeUi)
        {
            Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(new FontFamily(AppFonts.UiSans), FontStyle.Normal, weight), out var g), weight.ToString());
            Assert.StartsWith("CCP Sans", g!.FamilyName);
            if (face < 900)
                Assert.True((int)g.Weight == face && g.FontSimulations == FontSimulations.None, $"{weight} -> {g.FamilyName} {(int)g.Weight} {g.FontSimulations}");
            else
                Assert.True(g.FontSimulations.HasFlag(FontSimulations.Bold), $"{weight} -> {g.FamilyName} {(int)g.Weight} {g.FontSimulations}");
        }
        Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(new FontFamily(AppFonts.UiSansBlack)), out var black));
        Assert.True(black!.FontSimulations.HasFlag(FontSimulations.Bold), $"{black.FamilyName} {black.FontSimulations}");
        Assert.Equal(FontWeight.SemiBold, ConditioningControlPanel.Avalonia.Platform.UiSansFontCollection.SegoeUiWeight(FontWeight.Medium));
        Assert.Equal(FontWeight.Black, ConditioningControlPanel.Avalonia.Platform.UiSansFontCollection.SegoeUiWeight(FontWeight.ExtraBold));
        return Task.CompletedTask;
    });

    // WPF 7.4.5 on Segoe UI (Windows 11, measured 2026-12-09): asked weight -> the face's family and weight.
    private static readonly (FontWeight Weight, string Family, int Face)[] WpfSegoeUi =
    {
        (FontWeight.Light, "Segoe UI Light", 300), (FontWeight.Normal, "Segoe UI", 400), (FontWeight.Medium, "Segoe UI Semibold", 600),
        (FontWeight.SemiBold, "Segoe UI Semibold", 600), (FontWeight.Bold, "Segoe UI", 700),
        (FontWeight.ExtraBold, "Segoe UI Black", 900), (FontWeight.Black, "Segoe UI Black", 900),
    };

    // Deliberately bypass Program.BuildAvaloniaApp, as the headless hosts and designer do.
    [Fact]
    public Task HeadlessSystemFallbackBuildsTextGeometry() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();

        foreach (var family in new[] { "$Default", "Segoe UI Black, Segoe UI", "fonts:Inter#Inter, $Default", "CCP Missing Font, $Default" })
        {
            var typeface = new Typeface(new FontFamily(family), FontStyle.Normal, FontWeight.Black);
            var text = new FormattedText("PREMIUM", CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, typeface, 18, Brushes.Black);
            Assert.True(text.Width > 0, family);
            Assert.True(text.BuildGeometry(default)!.Bounds.Width > 0, family);
        }
        return Task.CompletedTask;
    });

    private static void EnsureApplication()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }
}
