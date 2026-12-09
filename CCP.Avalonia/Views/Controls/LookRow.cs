using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Prizes;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using SuperCore = ConditioningControlPanel.SuperCore;

namespace ConditioningControlPanel.Avalonia.Views.Controls;

/// <summary>
/// WPF Controls/LookRow.cs: a Studio "Look" row, the looks one effect can wear as chips (slots bubble, card, behind,
/// word). Owned chips wear on click, the worn one pressed in with a tick; a card chip shows its band. Code-only, talks
/// only to <see cref="LookWardrobe"/>. This head lists the free and owned rows only (see LookWardrobe's shortcut), so
/// there are no locked chips and no "More in the shop" door yet.
/// </summary>
public class LookRow : StackPanel
{
    public static readonly StyledProperty<string?> SlotProperty = AvaloniaProperty.Register<LookRow, string?>(nameof(Slot));

    /// <summary>The wardrobe slot: bubble, card, behind, word.</summary>
    public string? Slot { get => GetValue(SlotProperty); set => SetValue(SlotProperty, value); }

    private static readonly FuncControlTemplate<Button> Bare = new((b, _) => new ContentPresenter
    {
        Name = "PART_ContentPresenter",
        [!ContentPresenter.ContentProperty] = b[!ContentControl.ContentProperty],
    });

    private readonly TextBlock _label;
    private readonly WrapPanel _chips = new();

    public LookRow()
    {
        Margin = new Thickness(0, 4, 0, 2);
        _label = new TextBlock
        {
            FontSize = 13, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 5),
            [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextLightBrush"),
        };
        Children.Add(_label);
        Children.Add(_chips);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SlotProperty) Rebuild();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        WornLooks.Changed += OnChanged;
        Rebuild();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        WornLooks.Changed -= OnChanged;
        base.OnDetachedFromVisualTree(e);
    }

    // WornLooks raises on any thread.
    private void OnChanged(string slot)
    {
        if (slot != Slot) return;
        if (Dispatcher.UIThread.CheckAccess()) Rebuild(); else Dispatcher.UIThread.Post(Rebuild);
    }

    /// <summary>The chips again from the wardrobe.</summary>
    public void Rebuild()
    {
        _chips.Children.Clear();
        if (string.IsNullOrEmpty(Slot)) return;
        _label.Text = Loc.Get("shop_sheet_sec_" + Slot);
        AutomationProperties.SetName(_chips, _label.Text);
        foreach (var c in LookWardrobe.Choices(Slot)) _chips.Children.Add(Chip(c));
    }

    private Button Chip(LookChoice c)
    {
        var name = Loc.Get(c.NameKey);
        var face = new Border
        {
            CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 2), MinHeight = 30,
            BorderThickness = new Thickness(c.Worn ? 1.5 : 1),
            // ON IS PRESSED IN: the worn chip sits in the well with the section hue round it; owned ones stand up.
            [!Border.BackgroundProperty] = new DynamicResourceExtension(c.Worn ? "DepthWellFloorBrush" : "DepthRaisedSheen"),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension(c.Worn ? "PinkBrush" : "DepthRaisedBevel"),
        };
        var inner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (Picture(c) is { } pic)
        {
            face.Padding = new Thickness(4, 2, 8, 2);
            pic.Margin = new Thickness(0, 0, 6, 0);
            pic.VerticalAlignment = VerticalAlignment.Center;
            inner.Children.Add(pic);
        }
        inner.Children.Add(new TextBlock
        {
            Text = name, FontSize = 12, FontWeight = c.Worn ? FontWeight.Bold : FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextLightBrush"),
        });
        if (c.Worn)
            inner.Children.Add(new IconGlyph
            {
                Kind = IconKind.Checkmark, Size = 12, Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                [!IconGlyph.ForegroundProperty] = new DynamicResourceExtension("PinkBrush"),
            });
        face.Child = inner;
        var b = new Button
        {
            Content = face, Template = Bare, Margin = new Thickness(0, 0, 5, 5), Cursor = new Cursor(StandardCursorType.Hand),
            Tag = c.Worn, Background = Brushes.Transparent,
        };
        ToolTip.SetTip(b, Loc.Get(c.TipKey));
        AutomationProperties.SetName(b, c.Worn ? Loc.GetF("studio_look_worn", name) : name);
        b.Click += (_, _) => LookWardrobe.Wear(c.Slot, c.Id);
        return b;
    }

    /// <summary>WPF LookRow.Picture for a card: the band's ground and mark colours on a small card; Plain reads as
    /// "no frame" (WPF LookThumbs.PlainCard: a dim picture card with a ring and a slash), never a pink card.</summary>
    internal static Control? Picture(LookChoice c)
    {
        if (c.Slot != WornLooks.Card) return null;
        var back = SuperCore.DeckLooks.BackOf(c.Id);
        if (back == SuperCore.DeckBack.Plain) return PlainCard(16, 22);
        return new Border
        {
            Width = 16, Height = 22, CornerRadius = new CornerRadius(3),
            Background = Solid(SuperCore.DeckLooks.Ground(back)),
            BorderBrush = Solid(SuperCore.DeckLooks.Mark(back)),
            BorderThickness = new Thickness(3),
        };
    }

    private static Control PlainCard(double w, double h)
    {
        var sky = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.FromRgb(0x6A, 0x86, 0xB0), 0), new GradientStop(Color.FromRgb(0x2E, 0x3A, 0x55), 1) },
        };
        var card = new Border { Width = w, Height = h, CornerRadius = new CornerRadius(3), Background = sky, BorderBrush = Solid(0x99FFFFFF), BorderThickness = new Thickness(1) };
        double d = Math.Min(w, h) * 0.75, r = d / 2 - 0.9, k = r * 0.7071;
        var mark = new GeometryGroup
        {
            Children =
            {
                new EllipseGeometry(new Rect(d / 2 - r, d / 2 - r, 2 * r, 2 * r)),
                new LineGeometry(new Point(d / 2 - k, d / 2 + k), new Point(d / 2 + k, d / 2 - k)),
            },
        };
        var none = new global::Avalonia.Controls.Shapes.Path
        {
            Data = mark, Width = d, Height = d, Stroke = Solid(0xF2FFFFFF), StrokeThickness = 1.6, Fill = Solid(0x661D0C26),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        return new Grid { Width = w, Height = h, Children = { card, none } };
    }

    internal static IBrush Solid(uint argb) => new ImmutableSolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
}

/// <summary>
/// WPF Controls/LookRow.cs FogTwoToneBlock: Two-tone fog beside the pink filter's own colour. Owned: a "Two-tone" switch
/// and, while it is on, the palette swatches (the pick ringed, the shop's line when the pick sits too close to the user's
/// colour) and the user's own colour on this PC. Code-only, talks only to <see cref="LookWardrobe"/>.
/// shortcut: not owned, it shows nothing (WPF shows one locked chip that opens the shop on it); this head has no shop door
/// on a Studio row yet (LookWardrobe's shortcut).
/// </summary>
public class FogTwoToneBlock : StackPanel
{
    /// <summary>The user's own filter colour, asked at build time (the control's host knows it).</summary>
    public Func<(byte R, byte G, byte B)> OwnColour { get; set; } = () => (255, 105, 180);

    public FogTwoToneBlock() => Margin = new Thickness(0, 2, 0, 4);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        WornLooks.Changed += OnChanged;
        Rebuild();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        WornLooks.Changed -= OnChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnChanged(string slot)
    {
        if (slot is not (WornLooks.Mix or WornLooks.Fog2 or WornLooks.Fog)) return;
        if (Dispatcher.UIThread.CheckAccess()) Rebuild(); else Dispatcher.UIThread.Post(Rebuild);
    }

    private static TextBlock Label(string text) => new()
    {
        Text = text, FontSize = 13, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center,
        [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextLightBrush"),
    };

    public void Rebuild()
    {
        Children.Clear();
        if (!LookWardrobe.TwoToneOwned) return;
        var grid = new Grid { Height = 34, Background = Brushes.Transparent, ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        ToolTip.SetTip(grid, Loc.Get("shop_sheet_tip_fog"));
        var on = LookWardrobe.TwoToneOn;
        var toggle = new CheckBox { IsChecked = on, VerticalAlignment = VerticalAlignment.Center };
        if (Application.Current?.TryFindResource("ToggleStyle", out var theme) == true && theme is ControlTheme t) toggle.Theme = t;
        AutomationProperties.SetName(toggle, Loc.Get("shop_item_fx_fog_twotone_name"));
        toggle.IsCheckedChanged += (_, _) => LookWardrobe.TwoToneOn = toggle.IsChecked == true;
        Grid.SetColumn(toggle, 1);
        grid.Children.Add(Label(Loc.Get("shop_item_fx_fog_twotone_name")));
        grid.Children.Add(toggle);
        Children.Add(grid);
        if (!on) return;

        var row = new Grid { Margin = new Thickness(0, 2, 0, 2), ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var swatches = new StackPanel { Orientation = Orientation.Horizontal };
        AutomationProperties.SetName(swatches, Loc.Get("shop_sheet_second_colour"));
        var picked = LookWardrobe.SecondFogColour;
        var own = SuperCore.FogLooks.TryHex(OwnSecond);
        foreach (var (id, rgb) in SuperCore.FogLooks.Palette)
        {
            var pick = id;
            swatches.Children.Add(Swatch(Loc.Get(NameKey(id)), Color.FromRgb(rgb.R, rgb.G, rgb.B), own == null && id == picked,
                () => { bool had = OwnSecond.Length > 0; OwnSecond = ""; LookWardrobe.SecondFogColour = pick; if (had) Rebuild(); }));
        }
        if (own is { } o) swatches.Children.Add(Swatch(Loc.Get("fog_second_own"), Color.FromRgb(o.R, o.G, o.B), true, () => _ = ChooseOwn()));
        var choose = new Button { Content = Loc.Get("btn_choose_color"), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        if (Application.Current?.TryFindResource("SmallPinkButton", out var bt) == true && bt is ControlTheme btn) choose.Theme = btn;
        ToolTip.SetTip(choose, Loc.Get("fog_second_own"));
        AutomationProperties.SetName(choose, Loc.Get("fog_second_own"));
        choose.Click += (_, _) => _ = ChooseOwn();
        swatches.Children.Add(choose);
        Grid.SetColumn(swatches, 1);
        row.Children.Add(Label(Loc.Get("shop_sheet_second_colour")));
        row.Children.Add(swatches);
        Children.Add(row);

        var shown = SuperCore.FogLooks.SecondRow(picked, OwnColour());
        if (own == null && shown != picked)
            Children.Add(new TextBlock
            {
                Text = Loc.GetF("shop_sheet_fog2_close", Loc.Get(NameKey(picked)), Loc.Get(NameKey(shown))), FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0),
                [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextMutedBrush"),
            });
    }

    private static string NameKey(string fogRow) => "shop_item_" + fogRow.Replace('.', '_') + "_name";

    /// <summary>WPF LookChips.Swatch: one round fog swatch; the picked one ringed in the section hue.</summary>
    private static Button Swatch(string name, Color colour, bool picked, Action click)
    {
        var dot = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = new SolidColorBrush(colour), BorderThickness = new Thickness(1),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension("DepthRaisedBevel"),
        };
        var ring = new Border
        {
            Width = 30, Height = 30, CornerRadius = new CornerRadius(15), BorderThickness = new Thickness(picked ? 2 : 0), Child = dot, Background = Brushes.Transparent,
            [!Border.BorderBrushProperty] = new DynamicResourceExtension("PinkBrush"),
        };
        var b = new Button
        {
            Content = ring, Template = SwatchTemplate, Margin = new Thickness(2, 0, 0, 0), Cursor = new Cursor(StandardCursorType.Hand),
            Tag = picked, Background = Brushes.Transparent,
        };
        ToolTip.SetTip(b, name);
        AutomationProperties.SetName(b, picked ? Loc.GetF("studio_look_worn", name) : name);
        b.Click += (_, _) => click();
        return b;
    }

    private static readonly FuncControlTemplate<Button> SwatchTemplate = new((b, _) => new ContentPresenter
    {
        Name = "PART_ContentPresenter",
        [!ContentPresenter.ContentProperty] = b[!ContentControl.ContentProperty],
    });

    /// <summary>The user's own second colour (#RRGGBB, empty = the palette pick), this PC only. Saved, and the fog follows at once.</summary>
    private static string OwnSecond
    {
        get { try { return CoreSettings.Current.FogSecondOwnColor ?? ""; } catch { return ""; } }
        set
        {
            try
            {
                var s = CoreSettings.Current;
                if (s.FogSecondOwnColor == value) return;
                s.FogSecondOwnColor = value;
                App.Settings?.Save();
                WornFog.Retarget();
            }
            catch (Exception ex) { Serilog.Log.Debug("FogTwoTone own colour: {E}", ex.Message); }
        }
    }

    private async System.Threading.Tasks.Task ChooseOwn()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var start = SuperCore.FogLooks.TryHex(OwnSecond) ?? SuperCore.FogLooks.SecondColour(LookWardrobe.SecondFogColour, OwnColour());
        var picked = await ConditioningControlPanel.Avalonia.Views.Dialogs.ColorPickerDialog.PickAsync(owner, Color.FromRgb(start.R, start.G, start.B));
        if (picked is not { } c) return;
        OwnSecond = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        Rebuild();
    }
}
