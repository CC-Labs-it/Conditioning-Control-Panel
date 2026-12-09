using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using CCP.Avalonia.Tests.Proof;
using ConditioningControlPanel.Avalonia.Controls.Rows;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Controls.Preview;
using ConditioningControlPanel.Controls.Preview.Scenes;
using ConditioningControlPanel.Models;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Lane R0 of the parity push (2026-12-09), parts 2 and 3: OptionSection carries the section hue into its rows
/// (and its sliders on an opted-in page) as WPF does, folds with the closed summary, MoreFold keeps working,
/// and EffectPreview finds a scene by class name, draws an empty framed slice for a name with no class yet,
/// wakes when touched, never ticks with ambient loops off or while the show runs, and hides on a narrow page.
/// The proof renders (1100 px wide) go to C:/Projects/ccp-p9-proof/r0/ when that folder's parent exists.
/// </summary>
public sealed class R0FoundationHostTests
{
    private static readonly string ProofDir = "C:/Projects/ccp-p9-proof/r0";

    private static void EnsureApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static Window Show(Control content, double width = 1100, double height = 900)
    {
        var w = new Window { Width = width, Height = height, Content = content };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        return w;
    }

    private static T Res<T>(string key) where T : class
    {
        Assert.True(Application.Current!.TryGetResource(key, ThemeVariant.Dark, out var v), "missing resource " + key);
        return Assert.IsAssignableFrom<T>(v);
    }

    private static void Save(Window w, string name)
    {
        if (!Directory.Exists("C:/Projects")) return;
        Directory.CreateDirectory(ProofDir);
        var size = new PixelSize((int)Math.Ceiling(w.Bounds.Width), (int)Math.Ceiling(w.Bounds.Height));
        using var rtb = new RenderTargetBitmap(size, new Vector(96, 96));
        rtb.Render(w);
        rtb.Save(Path.Combine(ProofDir, name));
    }

    [Fact]
    public Task A_section_dresses_its_rows_in_its_hue_and_folds_with_a_summary() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var label = new RowLabel { Text = "Per hour" };
        var slider = new Slider { Minimum = 0, Maximum = 10, Value = 4 };
        var sw = new CheckBox { IsChecked = true, Theme = Res<ControlTheme>("ToggleStyle") };
        var section = new OptionSection { Title = "Sound", Theme = SectionTheme.Sound };
        section.Rows.Add(label);
        section.Rows.Add(slider);
        section.Rows.Add(sw);
        var page = new StackPanel { Children = { section } };
        RowHue.SetTintSliders(page, true);
        var w = Show(page, 600, 400);
        try
        {
            var audio = Res<ISolidColorBrush>("SectionHueAudioBrush").Color;
            Assert.Equal(audio, section.SectionHue);
            Assert.Equal(audio, label.EffectiveHue);
            Assert.Equal(audio, Assert.IsAssignableFrom<ISolidColorBrush>(RowHue.GetSliderFill(slider)).Color);
            Assert.Equal(RowFonts.SectionTitleSize, section.TitlePart.FontSize);
            Assert.Equal(FontWeight.SemiBold, section.TitlePart.FontWeight);
            Assert.StartsWith("Fredoka", section.TitlePart.FontFamily.Name, StringComparison.Ordinal);
            // The bundled Fredoka resolves to its own SemiBold cut (Assets/fonts/fredoka), never a fallback face.
            Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(RowFonts.Fredoka, FontStyle.Normal, FontWeight.SemiBold), out var fredoka));
            Assert.StartsWith("Fredoka", fredoka!.FamilyName, StringComparison.Ordinal);
            Assert.Equal(FontWeight.SemiBold, fredoka.Weight);
            Assert.Equal("Sound", section.TitlePart.Text);

            // The theme table is WPF's: Look wears the Data hue.
            section.Theme = SectionTheme.Look;
            Assert.Equal(Res<ISolidColorBrush>("SectionHueDataBrush").Color, label.EffectiveHue);

            // Closed: the body hides (Motion snaps when not animated here) and the summary counts the switch.
            section.IsOpen = false;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, section.SwitchesOn);
            Assert.Contains("1", section.SummaryShown);
            section.IsOpen = true;
            Assert.Equal(string.Empty, section.SummaryShown);

            // The page opts out: the slider fill goes back to pink.
            RowHue.SetTintSliders(page, false);
            Assert.Null(RowHue.GetSliderFill(slider));

            // The rows sit in the section's logical tree (SessionLock sweeps and FindControl keep working).
            Assert.Contains(label, section.Body.Children);
            Assert.Equal("1 on", OptionSection.SummaryText(1, 0, "{0} on", "{0} changed"));
            Assert.Equal("2 on · 1 changed", OptionSection.SummaryText(2, 1, null, null));
            Assert.Equal(0, OptionSection.DurationMs(220, MotionLevel.Off, false));
            Assert.Equal(110, OptionSection.DurationMs(220, MotionLevel.Reduced, false));
            Assert.Equal(300, OptionSection.DurationMs(170, MotionLevel.Full, true));
        }
        finally { w.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public void A_scene_is_found_by_class_name_and_an_unknown_name_is_null()
    {
        Assert.IsType<LockCardPreviewScene>(EffectPreview.Create("lockcard"));
        Assert.IsType<LockCardPreviewScene>(EffectPreview.Create("LOCKCARD"));
        Assert.IsType<MandatoryVideoPreviewScene>(EffectPreview.Create("mandatoryvideo"));
        Assert.Null(EffectPreview.Create("bubbles-not-yet"));
        Assert.Null(EffectPreview.Create(""));
        Assert.Null(EffectPreview.Create(null));
    }

    [Fact]
    public Task An_unknown_scene_draws_an_empty_framed_slice_and_never_throws() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var preview = new EffectPreview { Scene = "flash" };   // no Flash scene on this head yet (lane P1)
        var card = new Border { Width = 400, Height = 500, Child = preview };
        var w = Show(card, 800, 600);
        try
        {
            Assert.Null(preview.SceneInstance);
            Assert.Null(preview.Driver);
            preview.Click(new Point(50, 50));
            preview.Poke();
            preview.NotifySetting("FlashFrequency");
            Dispatcher.UIThread.RunJobs();
            Assert.True(preview.ScreenRect.Width > 300);
            using var rtb = new RenderTargetBitmap(new PixelSize(800, 600), new Vector(96, 96));
            rtb.Render(w);   // the bezel and the desktop draw with no scene
            Assert.False(preview.IsTicking);
        }
        finally { w.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_preview_wakes_when_touched_and_holds_while_ambient_loops_are_off_or_the_show_runs() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var gate = (Level: MotionLevel.Full, Quiet: false, Ambient: true, Tier: true);
        EffectPreview.GateOverride = () => gate;
        try
        {
            var preview = new EffectPreview { Scene = "lockcard" };
            var page = new UserControl { Content = new Border { Width = 400, Height = 600, Child = preview }, Width = 1000 };
            var w = Show(page, 1100, 700);
            try
            {
                var d = Assert.IsType<PreviewDriver>(preview.Driver);
                Assert.True(d.IsAwake, "the page opening wakes it");
                Assert.True(d.WantsClock);
                Assert.True(preview.IsTicking);

                // Ambient loops off (Full motion): a change jumps to the still and the clock never runs.
                gate = (MotionLevel.Full, false, false, true);
                preview.NotifySetting(nameof(AppSettings.LockCardRepeats));
                Assert.Equal(PreviewPace.Still, d.Pace);
                Assert.False(preview.IsTicking);

                // The engine or a session runs: it holds, a click does nothing.
                gate = (MotionLevel.Full, true, true, true);
                preview.Poke();
                Assert.Equal(PreviewPace.Hold, d.Pace);
                Assert.False(preview.IsTicking);

                // Back to live: a watched setting wakes it, an unwatched one does not.
                gate = (MotionLevel.Full, false, true, true);
                preview.NotifySetting("NotARealSetting");
                preview.NotifySetting(nameof(AppSettings.LockCardStrict));
                Assert.True(preview.IsTicking);
                Assert.Equal(PreviewDriver.WakeSeconds, 10.0);

                // A narrow page hides it: nothing ticks.
                page.Width = 600;
                Dispatcher.UIThread.RunJobs();
                Assert.False(preview.PageWideEnough);
                preview.Poke();
                Assert.False(preview.IsTicking);
            }
            finally { w.Close(); }
        }
        finally { EffectPreview.GateOverride = null; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_scene_rasters_only_the_band_the_page_scroll_shows() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var preview = new EffectPreview { Scene = "lockcard" };
        var scroll = new ScrollViewer { Height = 300, Content = new Border { Height = 1000, Child = preview } };
        var w = Show(new UserControl { Width = 1000, Content = scroll }, 1100, 400);
        try
        {
            Assert.True(preview.ScreenRect.Height > 900);
            Assert.InRange(preview.RasterBand.Height, 1, 300);
            scroll.Offset = new Vector(0, 500);
            Dispatcher.UIThread.RunJobs();
            Assert.InRange(preview.RasterBand.Y, 490, 510);
            Assert.InRange(preview.RasterBand.Height, 1, 300);
        }
        finally { w.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task WakeOnPageInput_wakes_on_any_slider_switch_or_dropdown_of_its_page() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        EffectPreview.GateOverride = () => (MotionLevel.Full, false, true, true);
        try
        {
            double now = 0;
            var preview = new EffectPreview { WakeOnPageInput = true };
            var slider = new Slider { Minimum = 0, Maximum = 10, Value = 1 };
            var sw = new CheckBox();
            var combo = new ComboBox { ItemsSource = new[] { "a", "b" } };
            var page = new UserControl
            {
                Width = 1000,
                Content = new StackPanel { Children = { slider, sw, combo, new Border { Height = 400, Child = preview } } },
            };
            var w = Show(page, 1100, 700);
            try
            {
                preview.UseScene(new LockCardPreviewScene(), () => now);
                var d = preview.Driver!;
                Assert.False(d.IsAwake);
                slider.Value = 5;
                Assert.True(d.IsAwake, "a slider of the page wakes it");
                now = 30;
                Assert.False(d.IsAwake);
                sw.IsChecked = true;
                Assert.True(d.IsAwake, "a switch of the page wakes it");
                now = 60;
                combo.SelectedIndex = 1;
                Assert.True(d.IsAwake, "a dropdown of the page wakes it");
            }
            finally { w.Close(); }
        }
        finally { EffectPreview.GateOverride = null; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Proof_renders_the_presets_page_and_the_row_names_page_with_a_live_lockcard() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        EffectPreview.GateOverride = () => (MotionLevel.Full, false, true, true);
        try
        {
            var proof = new R0ProofPage();
            var w = Show(proof, 1100, 760);
            try
            {
                var preview = proof.FindControl<EffectPreview>("Preview")!;
                var scene = Assert.IsType<LockCardPreviewScene>(preview.SceneInstance);
                for (int i = 0; i < 40; i++) scene.Tick(0.05);   // the card is up and typing
                Assert.True(scene.CardUp);
                preview.InvalidateVisual();
                Dispatcher.UIThread.RunJobs();

                var basics = proof.FindControl<OptionSection>("SecBasics")!;
                var look = proof.FindControl<OptionSection>("SecLook")!;
                Assert.Equal(Res<ISolidColorBrush>("SectionHueStudioBrush").Color, basics.SectionHue);
                Assert.Equal(Res<ISolidColorBrush>("SectionHueDataBrush").Color, look.SectionHue);
                Assert.NotNull(proof.FindControl<Slider>("SliderFreq"));   // names inside a section resolve
                var combo = proof.FindControl<ComboBox>("CmbMonitor")!;
                Assert.True(RowComboFit.GetFit(combo));
                Assert.True(combo.MinWidth > 120, "the row combo grew to its longest value");
                Save(w, "R0ProofPage-lockcard.png");
            }
            finally { w.Close(); }

            var presets = new global::ConditioningControlPanel.Avalonia.Views.Tabs.PresetsTabView();
            var pw = Show(presets, 1100, 900);
            try { Save(pw, "PresetsTabView.png"); }
            finally { pw.Close(); }
        }
        finally { EffectPreview.GateOverride = null; }
        return Task.CompletedTask;
    });
}
