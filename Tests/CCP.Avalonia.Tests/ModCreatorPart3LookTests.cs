using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Xunit;
using IconKind = FluentIcons.Common.Symbol;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Audit e11 lane z24, Mod Creator part 3 against WPF 7.4.5: the Portraits panel (ModCreatorWindow.Portraits.cs:63-438)
/// and the Art Framing editor (ModCreatorWindow.ArtFraming.cs:89-646). English is WPF's literal text character for
/// character; the typographic marks stay Fluent icons (decision 2026-10-10). Stills go to CCP_TEST_EVIDENCE_DIR,
/// shot with real pictures from the local Scrolller kit when it is on this machine.
/// </summary>
[Collection(RunsAloneCollection.Name)]
public sealed class ModCreatorPart3LookTests
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string Slot = "features/fyp.png";
    private const string Kit = @"C:\tc-ad\pics\2026-11-26\stills";
    private static object? Call(ModCreatorWindow w, string method, params object?[] args) =>
        typeof(ModCreatorWindow).GetMethod(method, Flags)!.Invoke(w, args);
    private static T Field<T>(ModCreatorWindow w, string name) =>
        (T)typeof(ModCreatorWindow).GetField(name, Flags)!.GetValue(w)!;
    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static Color Rgb(IBrush? b) => ((ISolidColorBrush)b!).Color;
    private static ControlTheme AppTheme(string key) => (ControlTheme)Application.Current!.FindResource(key)!;
    private static string Lines(TextBlock t) =>
        string.Concat(t.Inlines!.Select(i => i switch { Run r => r.Text, LineBreak => "\n", _ => "" }));
    private static IconGlyph Mark(TextBlock t) => (IconGlyph)t.Inlines!.OfType<InlineUIContainer>().Single().Child!;

    private static Task Run(Func<ModCreatorWindow, string, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        LifecycleTestPump.Setup();
        LocalizationManager.Instance.SetLanguage("en");
        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ccp-creator-z24-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var w = new ModCreatorWindow();
        try { await body(w, dir); }
        finally
        {
            foreach (var owned in w.OwnedWindows.ToList()) owned.Close();
            w.Close(); Dispatcher.UIThread.RunJobs(); Directory.Delete(dir, true);
        }
    });

    private static StackPanel Section(ModCreatorWindow w, string key)
    {
        Call(w, "NavigateToSection", key);
        Dispatcher.UIThread.RunJobs();
        return (StackPanel)Field<Dictionary<string, Border>>(w, "_sectionPanels")[key].Child!;
    }

    private static void Save(Window w, string name)
    {
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        for (var i = 0; i < 3; i++) { w.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
        HeadlessRendering.RenderLiveTree(w);
        using var frame = w.CaptureRenderedFrame();
        frame?.Save(System.IO.Path.Combine(dir, name));
    }

    // A PNG for a skin folder: a real kit picture when the kit is here (stills), else a solid tile.
    private static void Png(string path, string? kitFile = null, int width = 48, int height = 64)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var source = kitFile == null ? null : System.IO.Path.Combine(Kit, kitFile);
        using var bitmap = source != null && File.Exists(source)
            ? SkiaSharp.SKBitmap.Decode(source)
            : new SkiaSharp.SKBitmap(width, height);
        if (source == null || !File.Exists(source)) bitmap.Erase(new SkiaSharp.SKColor(120, 80, 160));
        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90);
        File.WriteAllBytes(path, data.ToArray());
    }

    // ── Portraits items 21-24, 30, 31 ───────────────────────────────────────────────────────────
    [Fact]
    public Task PortraitsSectionIsBuiltAsWpf() => Run((w, _) =>
    {
        var secondary = (ControlTheme)w.FindResource("SecondaryButton")!;
        var section = Section(w, "portraits");
        Assert.Equal(
            "Emotive portrait avatar for the companion. When your mod ships an avatar manifest, " +
            "the tube avatar switches to full emotion-driven portraits (one image bucket per " +
            "emotion, per outfit skin) instead of the legacy 4-pose set. Either import a " +
            "hand-written avatar_manifest.json, or build a simple one from folders of PNGs. " +
            "Using one mode disables the other; Clear resets both.",
            section.Children.OfType<TextBlock>().ElementAt(1).Text);

        var groups = section.Children.OfType<Aero2GroupBox>().ToArray();
        Assert.Equal(2, groups.Length);
        Assert.Same(Field<Aero2GroupBox>(w, "_portraitImportGroup"), groups[0]);
        Assert.Same(Field<Aero2GroupBox>(w, "_portraitAuthorGroup"), groups[1]);
        Assert.Equal(new[] { "Import existing manifest", "Simple author" }, groups.Select(g => g.HeaderText.Text));
        foreach (var g in groups)
        {
            Assert.Equal(Color.Parse("#B0B0B0"), Rgb(g.HeaderText.Foreground));
            Assert.Equal(Color.Parse("#353560"), Rgb(g.Frame.BorderBrush));
            Assert.Equal(new Thickness(0, 4, 0, 10), g.Margin);
            Assert.Equal(620, g.MaxWidth);
            Assert.Equal(HorizontalAlignment.Left, g.HorizontalAlignment);
            Assert.Equal(new Thickness(3, 1, 3, 0), g.HeaderHost.Padding);
            var body = g.Children.OfType<StackPanel>().Single();
            Assert.Equal(new Thickness(10), body.Margin);
        }

        var importBody = groups[0].Children.OfType<StackPanel>().Single();
        Assert.Equal(
            "Full control: skins, emotions with multiple portraits each, fx rules, and per-line " +
            "emotion bindings. Portrait folders are resolved relative to the manifest's folder " +
            "and copied into the mod alongside it.",
            ((TextBlock)importBody.Children[0]).Text);
        var import = importBody.Children.OfType<Button>().Single();
        var authorBody = groups[1].Children.OfType<StackPanel>().Single();
        Assert.Equal(
            "Pick a folder of PNGs per outfit skin. The folder name becomes the skin id and each " +
            "PNG's filename becomes an emotion (neutral.png → emotion \"neutral\"). Emotions " +
            "missing from a skin fall back to the first skin at runtime.",
            ((TextBlock)authorBody.Children[0]).Text);
        var add = authorBody.Children.OfType<Button>().Single();
        var clear = section.Children.OfType<Button>().Single();
        Assert.Equal(new object[] { "Import avatar_manifest.json…", "Add skin folder…", "Clear portraits" }, new[] { import.Content!, add.Content!, clear.Content! });
        foreach (var b in new[] { import, add, clear })
        {
            Assert.Same(secondary, b.Theme);
            Assert.Equal(new Thickness(10, 5, 10, 5), b.Padding);
            Assert.Equal(HorizontalAlignment.Left, b.HorizontalAlignment);
        }
        Assert.Equal(new Thickness(0, 6, 0, 6), import.Margin);
        Assert.Equal(new Thickness(0, 6, 0, 6), add.Margin);
        Assert.Equal(new Thickness(0), clear.Margin);

        var combos = authorBody.Children.OfType<StackPanel>().Single(p => p.Orientation == Orientation.Horizontal);
        Assert.Equal(new Thickness(0, 8, 0, 0), combos.Margin);
        var labels = combos.Children.OfType<StackPanel>().Select(p => ((TextBlock)p.Children[0]).Text).ToArray();
        Assert.Equal(new[] { "Idle Emotion", "Default Emotion" }, labels);
        Assert.Equal(new Thickness(0, 0, 16, 0), ((StackPanel)combos.Children[0]).Margin);

        var summary = Field<TextBlock>(w, "_portraitImportSummary");
        Assert.Equal(new Thickness(0, 0, 0, 4), summary.Margin);
        Assert.Equal(Color.Parse("#909090"), Rgb(summary.Foreground));

        // WPF :206-208: the picker's two filters and its filled-in file name.
        Assert.Equal(new[] { "Avatar manifest (avatar_manifest.json)", "JSON files (*.json)" }, ModCreatorWindow.PortraitManifestFilters.Select(f => f.Name));
        Assert.Equal(new[] { "avatar_manifest.json" }, ModCreatorWindow.PortraitManifestFilters[0].Patterns);
        Assert.Equal(new[] { "*.json" }, ModCreatorWindow.PortraitManifestFilters[1].Patterns);
        return Task.CompletedTask;
    });

    // ── Portraits item 22: the stock GroupBox geometry ──────────────────────────────────────────
    [Fact]
    public Task PortraitGroupsSitTheHeaderOnTheFrameLineAsWpfsGroupBox() => Run((w, _) =>
    {
        w.Show();
        Section(w, "portraits");
        w.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var group = Field<Aero2GroupBox>(w, "_portraitImportGroup");
        var header = group.HeaderHost.Bounds;
        Assert.Equal(6, header.X);                                         // column 0 is 6 wide
        // WPF splits the header over the two Auto rows (8.48 each at 16.96); layout rounding here puts the half pixel above.
        Assert.InRange(group.Frame.Bounds.Y, header.Height / 2 - 0.5, header.Height / 2 + 0.5);
        var body = group.Children.OfType<StackPanel>().Single();
        Assert.Equal(16, body.Bounds.X);                                   // 6 + Padding 10
        Assert.Equal(header.Height + 10, body.Bounds.Y, 1);
        Assert.Equal(group.Bounds.Height - 16, body.Bounds.Bottom, 1);     // Padding 10 + the 6 row
        Assert.Equal(new Rect(7, 0, header.Width, group.Frame.Bounds.Height / 2), group.Frame.Gap);
        Assert.Equal(620, group.Bounds.Width);                             // WPF: the unwrapped help label fills the 620 cap
        Assert.Equal(620, Field<Aero2GroupBox>(w, "_portraitAuthorGroup").Bounds.Width);
        return Task.CompletedTask;
    });

    // ── Portraits items 25-27: boxes, summary and the validation lines ──────────────────────────
    [Fact]
    public Task PortraitImportReadsAsWpfAndNeverWritesTheStatusBar() => Run((w, root) =>
    {
        Section(w, "portraits");
        var status = Field<TextBlock>(w, "_txtStatus");
        status.Text = "before";
        var file = System.IO.Path.Combine(root, "avatar_manifest.json");
        File.WriteAllText(file, "{\"skins\":[],\"emotions\":{}}");
        Assert.Equal("That manifest has no skins or no emotions — nothing to import.", Call(w, "ImportPortraitManifest", file));
        File.WriteAllText(file, "{");
        Assert.StartsWith("Could not parse that manifest: ", (string)Call(w, "ImportPortraitManifest", file)!);
        Assert.Equal("before", status.Text);

        Png(System.IO.Path.Combine(root, "base", "happy.png"));
        File.WriteAllText(file, "{\"character\":\"Rin\",\"skins\":[{\"id\":\"base\",\"dir\":\"base\"},{\"id\":\"gone\",\"dir\":\"gone\"}],\"emotions\":{\"happy\":{\"portraits\":[{\"file\":\"happy.png\"},{\"file\":\"lost.png\"}]}},\"lines\":{\"a\":{\"emotion\":\"happy\"}}}");
        Assert.Null(Call(w, "ImportPortraitManifest", file));
        Assert.Equal("before", status.Text);
        Assert.Equal($"Imported \"Rin\" — 2 skins, 1 emotions, 1 line bindings. Folder: {root}", Field<TextBlock>(w, "_portraitImportSummary").Text);

        var lines = Field<StackPanel>(w, "_portraitValidationPanel").Children.OfType<TextBlock>().ToArray();
        Assert.Equal(3, lines.Length);
        Assert.Equal(" 1 portrait file(s) found", Lines(lines[0]));
        Assert.Equal(IconKind.Checkmark, Mark(lines[0]).Kind);
        Assert.Equal(Color.Parse("#7ED87E"), Rgb(lines[0].Foreground));
        Assert.Equal(12, lines[0].FontSize);
        Assert.Equal(new Thickness(0, 2, 0, 2), lines[0].Margin);
        Assert.Equal(" base/happy: lost.png not found", Lines(lines[1]));
        Assert.Equal(" Skin \"gone\": folder missing (gone)", Lines(lines[2]));
        foreach (var warning in lines.Skip(1))
        {
            Assert.Equal(IconKind.Warning, Mark(warning).Kind);
            Assert.Equal(Color.Parse("#FFB347"), Rgb(warning.Foreground));
            Assert.Equal(11, warning.FontSize);
            Assert.Equal(11, Mark(warning).Size);
            Assert.Equal(TextWrapping.Wrap, warning.TextWrapping);
            Assert.Equal(new Thickness(0, 1, 0, 1), warning.Margin);
        }
        return Task.CompletedTask;
    });

    // ── Portraits items 28, 29 and the Unsure sort ──────────────────────────────────────────────
    [Fact]
    public Task PortraitSkinRowsAreBuiltAsWpf() => Run((w, root) =>
    {
        Section(w, "portraits");
        var status = Field<TextBlock>(w, "_txtStatus");
        status.Text = "before";
        Directory.CreateDirectory(System.IO.Path.Combine(root, "empty"));
        Assert.Equal("That folder contains no PNG files.", Call(w, "AddPortraitSkin", System.IO.Path.Combine(root, "empty")));
        Png(System.IO.Path.Combine(root, "outfit", "neutral.png"));
        Png(System.IO.Path.Combine(root, "outfit", "Happy.png"));
        Png(System.IO.Path.Combine(root, "outfit", "angry.png"));
        Assert.Null(Call(w, "AddPortraitSkin", System.IO.Path.Combine(root, "outfit")));
        Assert.Equal("A skin folder named \"outfit\" is already added.", Call(w, "AddPortraitSkin", System.IO.Path.Combine(root, "outfit")));
        Assert.Equal("before", status.Text);

        var row = (Border)Field<StackPanel>(w, "_portraitSkinsPanel").Children.Single();
        var header = ((StackPanel)row.Child!).Children.OfType<Grid>().Single();
        Assert.Equal("Auto,1*,Auto", header.ColumnDefinitions.ToString());
        var id = header.Children.OfType<TextBlock>().Single();
        Assert.Equal(new Thickness(0, 0, 10, 0), id.Margin);
        var title = header.Children.OfType<TextBox>().Single();
        Assert.Equal(1, Grid.GetColumn(title));
        Assert.Equal(12, title.FontSize);
        Assert.Equal(new Thickness(6, 3, 6, 3), title.Padding);
        Assert.Equal(220, title.MaxWidth);
        Assert.True(double.IsNaN(title.Width));
        Assert.Equal(HorizontalAlignment.Left, title.HorizontalAlignment);
        Assert.Equal("Display label for this skin (manifest \"title\")", ToolTip.GetTip(title));
        var remove = header.Children.OfType<Button>().Single();
        Assert.Equal(2, Grid.GetColumn(remove));
        Assert.Same(AppTheme("Aero2Button"), remove.Theme);
        Assert.Equal(IconKind.Dismiss, ((IconGlyph)remove.Content!).Kind);
        Assert.Equal(16, ((IconGlyph)remove.Content!).Size);
        Assert.Equal(Color.Parse("#FF6B6B"), Rgb(remove.Foreground));
        Assert.Equal(new Thickness(6, 0, 6, 0), remove.Padding);
        Assert.Equal(Loc.Get("mod_barks_remove"), AutomationProperties.GetName(remove));

        // WPF :317, 449 OrderBy with the default comparer: the culture order, which puts "Happy" between the others.
        var captions = row.GetLogicalDescendants().OfType<WrapPanel>().Single().Children.OfType<StackPanel>()
            .Select(c => ((TextBlock)c.Children[1]).Text).ToArray();
        Assert.Equal(new[] { "angry", "happy", "neutral" }, captions);
        Assert.Equal(new[] { "angry", "happy", "neutral" }, Field<ComboBox>(w, "_portraitIdleCombo").ItemsSource!.Cast<string>());
        Click(remove);
        Assert.Empty(Field<StackPanel>(w, "_portraitSkinsPanel").Children);
        return Task.CompletedTask;
    });

    // ── Art Framing items 39, 45 (affordance) ───────────────────────────────────────────────────
    [Fact]
    public Task FrameAffordanceWearsWpfsCursorTooltipsAndMargin() => Run(async (w, root) =>
    {
        var path = System.IO.Path.Combine(root, "art.png");
        Png(path, width: 120, height: 80);
        var buttons = Field<Dictionary<string, Button>>(w, "_frameButtons");
        var frame = buttons[Slot];
        Assert.Same(AppTheme("Aero2Button"), frame.Theme);
        Assert.Equal(new Thickness(2, 0, 0, 2), frame.Margin);
        Assert.Equal(new Cursor(StandardCursorType.Hand).ToString(), frame.Cursor?.ToString());
        Assert.Equal("Choose which part of this image each UI surface shows", ToolTip.GetTip(frame));
        await (Task)Call(w, "SetImageSlot", Slot, path, false)!;
        var framings = Field<Dictionary<string, Dictionary<string, ConditioningControlPanel.Services.ModArtFraming>>>(w, "_artFraming");
        framings[Slot] = new() { [ModArtFramingRegistry.SurfaceRailChip] = new() { Zoom = 2 } };
        Call(w, "UpdateFrameButton", Slot);
        Assert.Equal("Framed for 1 surface -- click to adjust", ToolTip.GetTip(frame));
        framings[Slot][ModArtFramingRegistry.SurfacePlayCard] = new() { Zoom = 2 };
        Call(w, "UpdateFrameButton", Slot);
        Assert.Equal("Framed for 2 surfaces -- click to adjust", ToolTip.GetTip(frame));
        Assert.Equal("Framed", frame.Content);
        Call(w, "DropArtFraming", Slot);
        Assert.Equal("Frame", frame.Content);
        Assert.Equal("Choose which part of this image each UI surface shows", ToolTip.GetTip(frame));
    });

    // ── Art Framing items 40-50 (the dialog) ────────────────────────────────────────────────────
    [Fact]
    public Task FramingDialogIsBuiltAsWpf() => Run((w, _) =>
    {
        using var bitmap = new WriteableBitmap(new PixelSize(900, 600), new Vector(96, 96));
        var working = ModCreatorWindow.BeginFramingEdit(Slot, null);
        var dialog = w.CreateFramingDialog(Slot, bitmap, working);
        Assert.Equal("Frame mod art", dialog.Title);
        Assert.Equal(Color.Parse("#1A1A2E"), Rgb(dialog.Background));
        Assert.Equal(SizeToContent.WidthAndHeight, dialog.SizeToContent);
        Assert.False(dialog.CanResize);
        Assert.False(dialog.ShowInTaskbar);
        Assert.Equal(920, dialog.MaxWidth);
        Assert.Equal(840, dialog.MaxHeight);
        var scroll = Assert.IsType<ScrollViewer>(dialog.Content);
        Assert.Equal(ScrollBarVisibility.Disabled, scroll.HorizontalScrollBarVisibility);
        Assert.Equal(ScrollBarVisibility.Auto, scroll.VerticalScrollBarVisibility);

        var body = (StackPanel)scroll.Content!;
        Assert.Equal(new Thickness(16), body.Margin);
        var texts = body.Children.OfType<TextBlock>().ToArray();
        Assert.Equal("Framing fyp.png", texts[0].Text);
        Assert.Equal(Color.Parse("#FF69B4"), Rgb(texts[0].Foreground));
        Assert.Equal(16, texts[0].FontSize);
        Assert.Equal(FontWeight.Bold, texts[0].FontWeight);
        Assert.Equal(new Thickness(0, 0, 0, 8), texts[0].Margin);
        Assert.Equal(
            "This one file paints 2 differently-shaped surfaces, so each gets its own crop. " +
            "Frame them one at a time -- what you choose here is stored per surface, which is why you do " +
            "not have to pre-crop the PNG and lose your original." +
            "\n\nDrag to move  ·  mouse wheel to zoom  ·  double-click to go back to the automatic crop.", texts[1].Text);
        Assert.Equal(Color.Parse("#909090"), Rgb(texts[1].Foreground));
        Assert.Equal(18, texts[1].LineHeight);
        Assert.Equal(780, texts[1].MaxWidth);
        Assert.Equal(new Thickness(0, 0, 0, 14), texts[1].Margin);
        Assert.Equal(
            "Source image: 900x600 (1.50:1). The numbers under each preview are what lands in mod.json " +
            "under artFraming, if you ever want to nudge them by hand.", texts[2].Text);
        Assert.Equal(Color.Parse("#707080"), Rgb(texts[2].Foreground));
        Assert.Equal(11, texts[2].FontSize);
        Assert.Equal(new Thickness(0, 14, 0, 0), texts[2].Margin);
        Assert.Equal(840, body.Children.OfType<WrapPanel>().Single().MaxWidth);

        // Item 44: Reset all / Cancel / Done, stock Aero2 template, pink accent on Done.
        var row = body.Children.OfType<StackPanel>().Single(p => p.Orientation == Orientation.Horizontal);
        Assert.Equal(new Thickness(0, 16, 0, 0), row.Margin);
        var buttons = row.Children.OfType<Button>().ToArray();
        Assert.Equal(new object[] { "Reset all", "Cancel", "Done" }, buttons.Select(b => b.Content!));
        foreach (var b in buttons)
        {
            Assert.Same(AppTheme("Aero2Button"), b.Theme);
            Assert.Equal(84, b.MinWidth);
            Assert.Equal(new Thickness(12, 5, 12, 5), b.Padding);
            Assert.Equal(new Thickness(8, 0, 0, 0), b.Margin);
            Assert.Equal(12, b.FontSize);
            Assert.Equal(Colors.White, Rgb(b.Foreground));
        }
        Assert.Equal(Color.Parse("#252542"), Rgb(buttons[0].Background));
        Assert.Equal(Color.Parse("#505070"), Rgb(buttons[0].BorderBrush));
        Assert.Equal(Color.Parse("#FF1493"), Rgb(buttons[2].Background));
        Assert.Equal(Color.Parse("#FF69B4"), Rgb(buttons[2].BorderBrush));

        // Items 45-50: the cards.
        var cards = body.GetLogicalDescendants().OfType<StackPanel>().Where(c => c.Tag is string).ToDictionary(c => (string)c.Tag!);
        Assert.Equal(new[] { ModArtFramingRegistry.SurfaceRailChip, ModArtFramingRegistry.SurfacePlayCard }, cards.Keys);
        foreach (var card in cards.Values)
        {
            Assert.Empty(card.Children.OfType<Button>());   // no per-card Reset on WPF
            Assert.Equal(new Thickness(0, 0, 14, 14), card.Margin);
            var title = (TextBlock)card.Children[0];
            Assert.Equal(Color.Parse("#FFB6C1"), Rgb(title.Foreground));
            Assert.Equal(12, title.FontSize);
            Assert.Equal(FontWeight.SemiBold, title.FontWeight);
            Assert.Equal(new Thickness(0, 0, 0, 4), title.Margin);
            var holder = card.Children.OfType<Grid>().Single();
            Assert.Equal(new Cursor(StandardCursorType.SizeAll).ToString(), holder.Cursor?.ToString());
            var readout = (TextBlock)card.Children[^1];
            Assert.Equal(Color.Parse("#808090"), Rgb(readout.Foreground));
            Assert.Equal(holder.Width + 20, readout.MaxWidth);
        }
        var rail = cards[ModArtFramingRegistry.SurfaceRailChip].Children.OfType<Grid>().Single();
        Assert.Equal(260, rail.Width, 6);                      // min(260, 170 * 69/36)
        Assert.Equal(260 / (69.0 / 36.0), rail.Height, 6);
        var railCaption = rail.Children.OfType<TextBlock>().Single();
        Assert.Equal(13, railCaption.FontSize);                // max(9, min(13, h / 9))
        Assert.Equal(FontWeight.SemiBold, railCaption.FontWeight);
        Assert.Equal(TextTrimming.CharacterEllipsis, railCaption.TextTrimming);
        Assert.Equal(new Thickness(4, 0, 4, 3), railCaption.Margin);
        Assert.Empty(rail.Children.OfType<Rectangle>());

        var playCard = cards[ModArtFramingRegistry.SurfacePlayCard];
        var play = playCard.Children.OfType<Grid>().Single();
        var playHeight = 260 / (394.0 / 138.0);
        Assert.Equal(playHeight, play.Height, 6);
        Assert.Equal(playHeight / 9, play.Children.OfType<TextBlock>().Single().FontSize, 6);
        var band = play.Children.OfType<Rectangle>().Single();
        Assert.Equal(new Thickness(0, Math.Round(playHeight * 0.15), 0, Math.Round(playHeight * 0.15)), band.Margin);
        Assert.Equal(Color.FromArgb(150, 0xE8, 0xD8, 0xB0), Rgb(band.Stroke));
        var note = (TextBlock)playCard.Children[2];
        Assert.Equal(
            "Width follows the window, so this shape is representative. The app centre-crops " +
            "the difference; the dashed band is roughly how much of the top and bottom can go " +
            "at the extremes. Keep the subject inside it and every window width reads right.", note.Text);
        Assert.Equal(Color.Parse("#C8B08A"), Rgb(note.Foreground));
        Assert.Equal(14, note.LineHeight);
        Assert.Equal(10, note.FontSize);
        Assert.Equal(new Thickness(0, 4, 0, 0), note.Margin);
        Assert.Equal(play.Width + 20, note.MaxWidth);
        dialog.Close();
        return Task.CompletedTask;
    });

    // Item 41: the single-surface blurbs, and item 48's full-face stepper.
    [Fact]
    public Task FramingBlurbFollowsTheSurfaceCountAndWidth() => Run((w, _) =>
    {
        using var bitmap = new WriteableBitmap(new PixelSize(400, 400), new Vector(96, 96));
        string Blurb(string slot)
        {
            var d = w.CreateFramingDialog(slot, bitmap, ModCreatorWindow.BeginFramingEdit(slot, null));
            var text = ((StackPanel)((ScrollViewer)d.Content!).Content!).Children.OfType<TextBlock>().ElementAt(1).Text!;
            d.Close();
            return text;
        }
        string SlotWith(Func<IReadOnlyList<ArtSurface>, bool> match) => ModArtFramingRegistry.Bindings.Select(b => b.ResourcePath).Distinct()
            .First(p => match(ModArtFramingRegistry.FramableBindingsFor(p).Select(b => ModArtFramingRegistry.FindSurface(b.SurfaceId)!).Distinct().ToList()));
        const string gestures = "\n\nDrag to move  ·  mouse wheel to zoom  ·  double-click to go back to the automatic crop.";
        Assert.Equal("This is a mock of the real surface, at its real shape, with the same darkening the app lays " +
                     "over the art. What you see is what ships." + gestures, Blurb(SlotWith(s => s.Count == 1 && !s[0].FluidWidth)));
        Assert.Equal("This is a mock of the real surface, with the same darkening the app lays over the art. Its " +
                     "height is fixed but its width follows the window, so the shape here is representative rather " +
                     "than exact -- see the note under the preview." + gestures, Blurb(SlotWith(s => s.Count == 1 && s[0].FluidWidth)));

        // lab_quiz_hero paints a chip, a card and the intake strip. Measured on WPF (Segoe UI): the card's fluid note is
        // 278.26 wide, so the row needs 274 + 292.26 + 274 = 840.26 against the WrapPanel's 840 and the strip wraps
        // to a second row. The same here.
        var hero = w.CreateFramingDialog("features/lab_quiz_hero.png", bitmap, ModCreatorWindow.BeginFramingEdit("features/lab_quiz_hero.png", null));
        var heroBody = (StackPanel)((ScrollViewer)hero.Content!).Content!;
        heroBody.Measure(Size.Infinity);
        heroBody.Arrange(new Rect(heroBody.DesiredSize));
        var heroCards = heroBody.Children.OfType<WrapPanel>().Single().Children;
        Assert.Equal(heroCards[0].Bounds.Y, heroCards[1].Bounds.Y);
        Assert.True(heroCards[2].Bounds.Y > heroCards[1].Bounds.Y);
        hero.Close();

        var fullFace = ModArtFramingRegistry.FindSurface(ModArtFramingRegistry.SurfaceRailCard)!;
        var caption = Assert.IsType<StackPanel>(ModCreatorWindow.BuildScrimCaption(fullFace, "Spiral", 100));
        Assert.Equal(VerticalAlignment.Top, caption.VerticalAlignment);
        Assert.Equal(new Thickness(3, 2, 3, 3), caption.Margin);
        var stepper = (TextBlock)caption.Children[1];
        Assert.Equal("−   15m   +", stepper.Text);
        Assert.Equal(Math.Max(8, 100.0 / 9 - 2), stepper.FontSize, 6);
        Assert.Equal(new Thickness(0, 4, 0, 0), stepper.Margin);
        Assert.Equal(9, ((TextBlock)Assert.IsType<StackPanel>(ModCreatorWindow.BuildScrimCaption(fullFace, "x", 40)).Children[0]).FontSize);

        Assert.Equal("\"art.png\" could not be decoded, so it cannot be previewed.\n\n" +
                     "The file may be corrupt, may not be the format its extension claims, or may be too " +
                     "large to decode. Re-save it and pick it again.", Loc.GetF("mod_art_frame_decode", "art.png"));
        return Task.CompletedTask;
    });

    // ── Stills ──────────────────────────────────────────────────────────────────────────────────
    [Fact]
    public Task StillsOfPortraitsAndTheFramingEditor() => Run(async (w, dir) =>
    {
        w.Width = 1100; w.Height = 860;
        w.Show();
        Section(w, "portraits");
        Png(System.IO.Path.Combine(dir, "manifest", "base", "happy.png"), "bikinis_40822845.webp");
        var manifest = System.IO.Path.Combine(dir, "manifest", "avatar_manifest.json");
        File.WriteAllText(manifest, "{\"character\":\"Rin\",\"skins\":[{\"id\":\"base\",\"dir\":\"base\"},{\"id\":\"beach\",\"dir\":\"beach\"}],\"emotions\":{\"happy\":{\"portraits\":[{\"file\":\"happy.png\"},{\"file\":\"wink.png\"}]}},\"lines\":{}}");
        Call(w, "ImportPortraitManifest", manifest);
        Save(w, "z24-portraits-import.png");

        Call(w, "ClearPortraitsSection");
        Png(System.IO.Path.Combine(dir, "pool day", "neutral.png"), "bikini_24706251.webp");
        Png(System.IO.Path.Combine(dir, "pool day", "happy.png"), "bikinis_23837425.webp");
        Png(System.IO.Path.Combine(dir, "pool day", "flirty.png"), "OnePieceSwimsuits_2412738.webp");
        Png(System.IO.Path.Combine(dir, "one piece", "neutral.png"), "OnePieceSwimsuits_2412693.webp");
        Call(w, "AddPortraitSkin", System.IO.Path.Combine(dir, "pool day"));
        Call(w, "AddPortraitSkin", System.IO.Path.Combine(dir, "one piece"));
        Save(w, "z24-portraits-author.png");

        // The framing editor over a real kit picture, one card panned and zoomed.
        var art = System.IO.Path.Combine(dir, "fyp.png");
        Png(art, "bikini_24706251.webp", 1124, 1089);
        using var bitmap = ModCreatorWindow.DecodeFramingPreview(art);
        var working = ModCreatorWindow.BeginFramingEdit(Slot, null);
        working[ModArtFramingRegistry.SurfaceRailChip].Zoom = 1.6;
        working[ModArtFramingRegistry.SurfaceRailChip].CenterY = 0.4;
        var dialog = w.CreateFramingDialog(Slot, bitmap, working);
        dialog.Show();
        Save(dialog, "z24-framing.png");
        dialog.Close();

        // A full-face surface and a fluid one side by side (lab_quiz_hero paints a fixed chip beside fluid surfaces).
        var hero = "features/lab_quiz_hero.png";
        var heroDialog = w.CreateFramingDialog(hero, bitmap, ModCreatorWindow.BeginFramingEdit(hero, null));
        heroDialog.Show();
        Save(heroDialog, "z24-framing-hero.png");
        heroDialog.Close();
        await Task.CompletedTask;
    });
}
