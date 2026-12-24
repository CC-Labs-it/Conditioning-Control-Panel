using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Serilog;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Views.Tabs;

/// <summary>Cards side by side in even columns, every card of a row as tall as its tallest.</summary>
public sealed class CatalogueWall : Panel
{
    internal const double Narrowest = 250, Gap = 16;
    internal static int ColumnsFor(double width) => Math.Max(1, (int)((width + Gap) / (Narrowest + Gap)));

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width) ? 1000 : availableSize.Width, tall = 0;
        int columns = ColumnsFor(width);
        double each = (width - Gap * (columns - 1)) / columns;
        for (int i = 0; i < Children.Count; i += columns)
        {
            double row = 0;
            for (int c = i; c < Math.Min(i + columns, Children.Count); c++)
            {
                Children[c].Measure(new Size(each, double.PositiveInfinity));
                row = Math.Max(row, Children[c].DesiredSize.Height);
            }
            tall += row + (i > 0 ? Gap : 0);
        }
        return new Size(width, tall);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        int columns = ColumnsFor(finalSize.Width);
        double each = (finalSize.Width - Gap * (columns - 1)) / columns, y = 0;
        for (int i = 0; i < Children.Count; i += columns)
        {
            int end = Math.Min(i + columns, Children.Count);
            double row = 0;
            for (int c = i; c < end; c++) row = Math.Max(row, Children[c].DesiredSize.Height);
            for (int c = i; c < end; c++) Children[c].Arrange(new Rect((c - i) * (each + Gap), y, each, row));
            y += row + Gap;
        }
        return finalSize;
    }
}

/// <summary>One shared thing: picture or sign, title, who made it, tags, facts and one big button.</summary>
internal sealed class CatalogueCard : Border
{
    /// <summary>Gone: withdrawn from the website since the list was read, so there is nothing left to press.</summary>
    internal enum Look { Offer, Working, Added, Gone }

    private readonly TextBlock _by, _facts, _note, _action;
    private readonly TextBlock? _minutes;
    private readonly IconGlyph _icon;
    private readonly StackPanel _added;
    private readonly TextBlock _addedText;
    private readonly Image _picture = new() { Stretch = Stretch.UniformToFill, IsVisible = false };
    private Bitmap? _bitmap;
    private Look _look;
    private string? _noteKey;

    internal CatalogueItem Item { get; }
    internal Button Action { get; }
    internal Look State => _look;
    internal string? NoteKey => _noteKey;
    internal string FactsText => _facts.Text ?? "";
    internal bool HasPicture => _bitmap != null;

    internal CatalogueCard(CatalogueItem item, Action<CatalogueCard> pressed)
    {
        Item = item;
        CornerRadius = new CornerRadius(16);
        BorderThickness = new Thickness(1.5);
        ClipToBounds = true;
        this[!BackgroundProperty] = new DynamicResourceExtension("SurfaceBgBrush");
        this[!BorderBrushProperty] = new DynamicResourceExtension("GlassBorderBrush");

        // Presets and sessions never carry a picture, so theirs is a lower strip.
        bool pictures = item.Kind is CatalogueKind.Enhancements or CatalogueKind.Mods;
        var sign = new FeatureSign(FeatureScenes.For("cat." + CatalogueBrowse.KeyOf(item.Kind)).Sign) { Lit = true };
        var top = new Grid { Height = pictures ? 132 : 92, Background = Wash(item), ClipToBounds = true };
        if (item is { Kind: CatalogueKind.Sessions, Minutes: not null })
        {
            _minutes = Text(30, FontWeight.SemiBold, null, AppFonts.Fredoka);
            _minutes.Foreground = Brushes.White;
            _minutes.VerticalAlignment = VerticalAlignment.Center;
            sign.Width = sign.Height = 70;
            top.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, Children = { sign, _minutes } });
        }
        else
        {
            sign.Width = sign.Height = pictures ? 90 : 74;
            sign.HorizontalAlignment = HorizontalAlignment.Center;
            sign.VerticalAlignment = VerticalAlignment.Center;
            top.Children.Add(sign);
        }
        top.Children.Add(_picture);

        var title = Text(19, FontWeight.SemiBold, "TextLightBrush", AppFonts.Fredoka);
        title.Text = item.Title;
        title.TextWrapping = TextWrapping.Wrap;
        title.MaxLines = 2;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(title, new TextBlock { MaxWidth = 420, TextWrapping = TextWrapping.Wrap, Text = string.IsNullOrEmpty(item.Description) ? item.Title : item.Title + "\n\n" + item.Description });

        _by = Text(14, FontWeight.Normal, "TextSecondaryBrush");
        _by.TextTrimming = TextTrimming.CharacterEllipsis;
        _facts = Text(14, FontWeight.SemiBold, "TextLightBrush");
        _facts.TextWrapping = TextWrapping.Wrap;
        _note = Text(14, FontWeight.Normal, "TextLightBrush");
        _note.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(_note, AutomationLiveSetting.Polite);

        var words = new StackPanel { Spacing = 5, Children = { title, _by } };
        if (item.Tags.Count > 0)
        {
            var tags = new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Margin = new Thickness(0, 3, 0, 1) };
            foreach (var tag in item.Tags.Take(3)) tags.Children.Add(TagChip(tag));
            words.Children.Add(tags);
        }
        words.Children.Add(_facts);

        _icon = new IconGlyph { Size = 18, VerticalAlignment = VerticalAlignment.Center };
        _action = new TextBlock { FontSize = 16, FontWeight = FontWeight.Bold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        Action = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(12, 11),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, Children = { _icon, _action } },
        };
        Action.Click += (_, _) => pressed(this);

        _addedText = Text(15, FontWeight.Bold, "TextLightBrush");
        var tick = new IconGlyph { Kind = IconKind.CheckmarkCircle, Size = 19, VerticalAlignment = VerticalAlignment.Center };
        tick[!IconGlyph.ForegroundProperty] = new DynamicResourceExtension(IconBrushes.Success);
        _added = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, IsVisible = false, Children = { tick, _addedText } };

        var foot = new StackPanel { Spacing = 8, Margin = new Thickness(0, 10, 0, 0), Children = { _note, _added, Action } };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(foot, Dock.Bottom);
        Child = new DockPanel
        {
            Children = { top, new DockPanel { Margin = new Thickness(15, 12, 15, 17), Children = { foot, words } } },
        };
        Relabel();
    }

    private static TextBlock Text(double size, FontWeight weight, string? brush, string? font = null)
    {
        var t = new TextBlock { FontSize = size, FontWeight = weight };
        if (font != null) t.FontFamily = new FontFamily(font);
        if (brush != null) t[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(brush);
        return t;
    }

    private static Border TagChip(string tag)
    {
        var word = Text(13, FontWeight.SemiBold, "TextSecondaryBrush");
        word.Text = tag;
        word.TextTrimming = TextTrimming.CharacterEllipsis;
        word.MaxWidth = 150;
        var chip = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 2, 9, 3), Child = word };
        chip[!BackgroundProperty] = new DynamicResourceExtension("ElevatedSurfaceBrush");
        Overlays.SnowEdges.SetLedge(chip, false);
        return chip;
    }

    /// <summary>The ground behind the sign: the kind's own two colours, turned a little per item so a wall is not one tile repeated.</summary>
    private static IBrush Wash(CatalogueItem item)
    {
        var look = FeatureScenes.For("cat." + CatalogueBrowse.KeyOf(item.Kind));
        uint seed = 2166136261;
        foreach (var ch in item.Id) seed = (seed ^ ch) * 16777619;
        double turn = seed % 60 - 30d, lean = (seed >> 8) % 100 / 100d;
        Color Turn(string hex)
        {
            var c = Color.Parse(hex).ToHsl();
            return new HslColor(1, (c.H + turn + 360) % 360, c.S, Math.Min(.34, c.L * 1.25)).ToRgb();
        }
        return new ImmutableLinearGradientBrush(
            [new ImmutableGradientStop(0, Turn(look.WashLeft)), new ImmutableGradientStop(1, Turn(look.WashRight))],
            startPoint: new RelativePoint(0, lean, RelativeUnit.Relative), endPoint: new RelativePoint(1, 1 - lean, RelativeUnit.Relative));
    }

    /// <summary>Paint the button and the line above it. <paramref name="noteKey"/> is a language key, or null for no line.</summary>
    internal void Show(Look look, string? noteKey = null)
    {
        _look = look;
        _noteKey = noteKey;
        Relabel();
    }

    /// <summary>Every word that depends on the language or the state.</summary>
    internal void Relabel()
    {
        _by.IsVisible = Item.Creator.Length > 0;
        _by.Text = Loc.GetF("dialog_catalogue_picker_by_fmt", Item.Creator)
            + (string.IsNullOrEmpty(Item.Remixer) ? "" : ", " + Loc.GetF("dialog_catalogue_picker_remix_by_fmt", Item.Remixer));
        if (_minutes != null) _minutes.Text = Loc.GetF("rack_duration", Item.Minutes!.Value);
        _facts.Text = string.Join("  ·  ", Facts());
        _facts.IsVisible = _facts.Text.Length > 0;

        bool mod = Item.External, added = _look == Look.Added, working = _look == Look.Working;
        _note.IsVisible = _noteKey != null;
        _note.Text = _noteKey == null ? "" : Loc.Get(_noteKey);
        _added.IsVisible = added;
        _addedText.Text = Loc.Get("catpage_added");
        bool play = Item.Kind == CatalogueKind.Enhancements;
        _action.Text = Loc.Get(working ? "catpage_adding" : mod ? "catpage_open_mod"
            : added ? play ? "vr_btn_play" : "whatmoved_show" : play ? "catpage_add_play" : "btn_add");
        _icon.Kind = working ? IconKind.HourglassHalf : mod ? IconKind.Globe : added ? play ? IconKind.Play : IconKind.Eye : IconKind.Add;
        Action.IsVisible = _look != Look.Gone;
        Action.IsEnabled = !working;
        Action[!ThemeProperty] = new DynamicResourceExtension(added ? "OutlineButton" : "PinkButton");
        AutomationProperties.SetName(Action, _action.Text + ": " + Item.Title);
    }

    private IEnumerable<string> Facts()
    {
        if (Item.Minutes is { } minutes && _minutes == null) yield return Loc.GetF("rack_duration", minutes);
        if (Item.Difficulty is "easy" or "medium" or "hard" or "extreme") yield return Loc.Get("rack_diff_" + Item.Difficulty);
        if (Item.ModVersion is { Length: > 0 } version) yield return "v" + version.TrimStart('v', 'V');
        if (Item.Count > 0) yield return Loc.GetF(Item.Kind == CatalogueKind.Enhancements ? "catpage_views_fmt" : "catpage_downloads_fmt", Item.Count.ToString("N0"));
        if (Item.License is { Length: > 0 } license) yield return license;
    }

    private bool _asked;

    // Four at a time: a page of thirty would otherwise open thirty connections at once.
    private static readonly SemaphoreSlim Few = new(4);

    internal async Task LoadPictureAsync(CatalogueBrowse from, CancellationToken ct)
    {
        if (Item.ThumbUrl == null || _bitmap != null || _asked) return;
        _asked = true;   // one try at a time, and a picture that failed is not asked for on every scroll
        Bitmap? made = null;
        try
        {
            await Few.WaitAsync(ct);
            try
            {
                if (await from.PictureAsync(Item.ThumbUrl, ct) is { } bytes) made = await Task.Run(() => Decode(bytes), ct);
            }
            finally { Few.Release(); }
        }
        catch (OperationCanceledException) { }
        if (made == null) return;
        if (ct.IsCancellationRequested) { made.Dispose(); return; }
        _picture.Source = _bitmap = made;
        _picture.IsVisible = true;
    }

    /// <summary>Card-sized, off the UI thread. A small file can unfold to an enormous picture, so its size is read first.</summary>
    internal static Bitmap? Decode(byte[] bytes)
    {
        try
        {
            using (var peek = SKCodec.Create(new SKMemoryStream(bytes)))
                if (peek == null || peek.Info.Width < 2 || peek.Info.Height < 2 || (long)peek.Info.Width * peek.Info.Height > 40_000_000
                    || peek.Info.Height > 4L * peek.Info.Width) return null;   // a thin strip would unfold to hundreds of MB at card width
            using var stream = new MemoryStream(bytes);
            return Bitmap.DecodeToWidth(stream, 560);
        }
        catch (Exception ex)
        {
            Log.Debug("[Catalogue] A picture could not be read: {Error}", ex.Message);
            return null;
        }
    }

    /// <summary>The card left the wall: its picture goes with it.</summary>
    internal void Drop()
    {
        _picture.Source = null;
        _picture.IsVisible = false;
        if (_bitmap == null) return;   // still on its way, or it failed
        _bitmap.Dispose();
        _bitmap = null;
        _asked = false;
    }
}
