using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.BubbleCore;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Prizes;
using SkiaSharp;
using SuperCore = ConditioningControlPanel.SuperCore;

namespace ConditioningControlPanel.Avalonia.Views.Controls;

/// <summary>
/// WPF Controls/LookRow.cs: a Studio "Look" row (owner 2026-11-17), the looks one effect can wear, as chips in the shop's
/// order. Owned chips wear on click (the worn one pressed in, with a tick; the wear lands at once and the server answer
/// settles it); unowned ones stay VISIBLE but locked (dimmed, the star and price) and open the shop on that item; a gift
/// look shows only to an account that owns it. Not-out-yet looks are not shown. Code-only, talks only to
/// <see cref="LookWardrobe"/>.
/// </summary>
public class LookRow : StackPanel
{
    /// <summary>At most this many chips are built; the panel shows two lines of them and "More in the shop" for the rest.</summary>
    public const int MaxChips = 10;

    public static readonly StyledProperty<string?> SlotProperty = AvaloniaProperty.Register<LookRow, string?>(nameof(Slot));

    /// <summary>The wardrobe slot: bubble, card, behind, word.</summary>
    public string? Slot { get => GetValue(SlotProperty); set => SetValue(SlotProperty, value); }

    /// <summary>A door for the shop on one item (tests swap it). Default: the counter opens on that item (WPF
    /// PrizeCounterHostService.LaunchOn).</summary>
    internal static Action<string> OpenShopOn = id => Games.GameWindow.LaunchPrizeCounterOn(id);

    private readonly TextBlock _label;
    private readonly TwoLinePanel _chips = new();

    public LookRow()
    {
        Margin = new Thickness(0, 4, 0, 2);
        _label = LookChips.Label();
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

    // WornLooks raises on any thread (WPF LookWardrobe.Changed hops to the UI thread).
    private void OnChanged(string slot)
    {
        if (slot != Slot) return;
        if (Dispatcher.UIThread.CheckAccess()) Rebuild(); else Dispatcher.UIThread.Post(Rebuild);
    }

    /// <summary>The chips again from the wardrobe (a wear here, in the shop, or a new language).</summary>
    public void Rebuild()
    {
        var slot = Slot;
        _chips.Children.Clear();
        if (string.IsNullOrEmpty(slot)) return;
        _label.Bind(TextBlock.TextProperty, new Binding($"[shop_sheet_sec_{slot}]") { Source = LocalizationManager.Instance, Mode = BindingMode.OneWay });
        AutomationProperties.SetName(_chips, Loc.Get("shop_sheet_sec_" + slot));
        var all = LookWardrobe.Choices(slot);
        if (all.Count == 0) return;
        var shown = all.Count > MaxChips ? all.Take(MaxChips).ToList() : all.ToList();
        foreach (var c in shown) _chips.Children.Add(Chip(c));
        // the last child: "More in the shop", shown by the panel only when the chips would need a third line;
        // the shop door never opens on a gift: the counter does not list one
        var firstLocked = all.FirstOrDefault(c => !c.Owned) ?? all.LastOrDefault(c => !c.Gift) ?? all[^1];
        _chips.Children.Add(LookChips.Make(new ShopTag(), Loc.Get("studio_look_more"), LookChips.State.Locked, null, Loc.Get("studio_look_more"),
            () => OpenShopOn(firstLocked.Id)));
    }

    private static Button Chip(LookChoice c)
    {
        var name = Loc.Get(c.NameKey);
        var tip = Loc.Get(c.TipKey);
        var state = c.Worn ? LookChips.State.Worn : c.Owned ? LookChips.State.Owned : LookChips.State.Locked;
        string auto = state switch
        {
            LookChips.State.Worn => Loc.GetF("studio_look_worn", name),
            LookChips.State.Locked => Loc.GetF("studio_look_locked", name, c.Price),
            _ => name,
        };
        if (state == LookChips.State.Locked) tip = tip + "\n" + Loc.GetF("studio_look_locked", name, c.Price);
        return LookChips.Make(Picture(c), name, state, state == LookChips.State.Locked ? c.Price : null, auto, () =>
        {
            if (c.Owned) LookWardrobe.Wear(c.Slot, c.Id);
            else OpenShopOn(c.Id);
        }, tip);
    }

    /// <summary>WPF LookRow.Picture: the look's small picture, a bubble still, a card band, "Aa" in the word face.</summary>
    internal static Control? Picture(LookChoice c)
    {
        switch (c.Slot)
        {
            case WornLooks.Bubble:
                var img = LookThumbs.Bubble(WornLooks.SkinOf(c.Id));
                return img == null ? null : new Image { Source = img, Width = 22, Height = 22, Stretch = Stretch.Uniform };
            case WornLooks.Card:
                var back = SuperCore.DeckLooks.BackOf(c.Id);
                if (back == SuperCore.DeckBack.Plain) return LookThumbs.PlainCard(16, 22);   // "no frame", never a pink card
                return new Border
                {
                    Width = 16, Height = 22, CornerRadius = new CornerRadius(3),
                    Background = LookThumbs.Solid(0xFF000000 | SuperCore.DeckLooks.Ground(back)),
                    BorderBrush = LookThumbs.Solid(0xFF000000 | SuperCore.DeckLooks.Mark(back)),
                    BorderThickness = new Thickness(3),
                };
            case WornLooks.Word:
                var style = global::ConditioningControlPanel.Looks.WordStyles.Of(c.Id);
                var aa = new TextBlock { Text = "Aa", FontSize = 14, FontWeight = FontWeight.Bold, FontFamily = LookThumbs.WordFont(style), VerticalAlignment = VerticalAlignment.Center };
                if (LookThumbs.WordInk(style) is { } ink) aa.Foreground = ink;
                else aa[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextLightBrush");
                return aa;
            default:
                return null;
        }
    }

    internal static IBrush Solid(uint argb) => LookThumbs.Solid(argb);
}

/// <summary>
/// WPF FogTwoToneBlock (owner 2026-11-17): Two-tone fog beside the pink filter's own colour. Owned: a "Two-tone" switch
/// and, while it is on, the palette swatches (the pick ringed, the shop's line when the pick sits too close to the user's
/// colour) and the user's own colour on this PC. Not owned: one locked chip that opens the shop on it. Code-only, talks
/// only to <see cref="LookWardrobe"/>.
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

    private static TextBlock Label(string key)
    {
        var t = LookChips.Label();
        t.Margin = new Thickness(0);
        t.Bind(TextBlock.TextProperty, new Binding($"[{key}]") { Source = LocalizationManager.Instance, Mode = BindingMode.OneWay });
        return t;
    }

    public void Rebuild()
    {
        Children.Clear();
        if (!LookWardrobe.TwoToneOwned)
        {
            var label = LookChips.Label();
            label.Bind(TextBlock.TextProperty, new Binding("[shop_sheet_sec_fog]") { Source = LocalizationManager.Instance, Mode = BindingMode.OneWay });
            var name = Loc.Get("shop_sheet_sec_fog");
            var price = LookWardrobe.PriceOf(SuperCore.FogLooks.Twotone);
            var wrap = new WrapPanel();
            wrap.Children.Add(LookChips.Make(null, Loc.Get("shop_item_fx_fog_twotone_name"), LookChips.State.Locked, price, Loc.GetF("studio_look_locked", name, price),
                () => LookRow.OpenShopOn(SuperCore.FogLooks.Twotone), Loc.Get("shop_sheet_tip_fog") + "\n" + Loc.GetF("studio_look_locked", name, price)));
            Children.Add(label);
            Children.Add(wrap);
            return;
        }
        // the switch, as every other switch on the page (a ToggleStyle CheckBox on the right)
        var grid = new Grid { Height = 34, Background = Brushes.Transparent, ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        ToolTip.SetTip(grid, Loc.Get("shop_sheet_tip_fog"));
        var on = LookWardrobe.TwoToneOn;
        var toggle = new CheckBox { IsChecked = on, VerticalAlignment = VerticalAlignment.Center };
        if (Application.Current?.TryFindResource("ToggleStyle", out var theme) == true && theme is ControlTheme t) toggle.Theme = t;
        AutomationProperties.SetName(toggle, Loc.Get("shop_item_fx_fog_twotone_name"));
        toggle.IsCheckedChanged += (_, _) => LookWardrobe.TwoToneOn = toggle.IsChecked == true;
        Grid.SetColumn(toggle, 1);
        grid.Children.Add(Label("shop_item_fx_fog_twotone_name"));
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
            swatches.Children.Add(LookChips.Swatch(Loc.Get(NameKey(id)), Color.FromRgb(rgb.R, rgb.G, rgb.B), own == null && id == picked,
                () => { bool had = OwnSecond.Length > 0; OwnSecond = ""; LookWardrobe.SecondFogColour = pick; if (had) Rebuild(); }));
        }
        // your own colour (owner, 2026-11-17: "with the color picker"): this PC only, the account keeps the palette pick
        if (own is { } o) swatches.Children.Add(LookChips.Swatch(Loc.Get("fog_second_own"), Color.FromRgb(o.R, o.G, o.B), true, () => _ = ChooseOwn()));
        var choose = new Button { Content = Loc.Get("btn_choose_color"), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        if (Application.Current?.TryFindResource("SmallPinkButton", out var bt) == true && bt is ControlTheme btn) choose.Theme = btn;
        ToolTip.SetTip(choose, Loc.Get("fog_second_own"));
        AutomationProperties.SetName(choose, Loc.Get("fog_second_own"));
        choose.Click += (_, _) => _ = ChooseOwn();
        swatches.Children.Add(choose);
        Grid.SetColumn(swatches, 1);
        var second = LookChips.Label();
        second.Margin = new Thickness(0);
        second.Text = Loc.Get("shop_sheet_second_colour");
        row.Children.Add(second);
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

/// <summary>
/// WPF TwoLinePanel: chips in wrapped lines, two at most. When they would need a third, the chips that do not fit give way
/// to the panel's LAST child ("More in the shop"), which is otherwise not shown. Hidden children are arranged to nothing,
/// drawn at no opacity and skipped by Tab.
/// </summary>
public sealed class TwoLinePanel : Panel
{
    public const int MaxLines = 2;
    private int _shown = -1;   // children shown before the last one; -1 = all of them, no "more"

    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsInfinity(available.Width) ? double.MaxValue : available.Width;
        int n = Children.Count;
        foreach (var c in Children) c.Measure(new Size(width, double.PositiveInfinity));
        if (n == 0) return new Size();
        var (lines, w, h) = Flow(n - 1, null, width);
        _shown = -1;
        if (lines <= MaxLines) return new Size(Math.Min(w, width), h);
        var more = Children[n - 1].DesiredSize;
        int k = n - 1;
        while (k > 0 && Flow(k, more, width).Lines > MaxLines) k--;
        _shown = k;
        var fit = Flow(k, more, width);
        return new Size(Math.Min(fit.Width, width), fit.Height);
    }

    /// <summary>Lines, width and height for the first <paramref name="count"/> children plus, if given, the "more" chip.</summary>
    private (int Lines, double Width, double Height) Flow(int count, Size? more, double width)
    {
        int lines = 1; double x = 0, lineH = 0, h = 0, w = 0;
        void Put(Size s)
        {
            if (x > 0 && x + s.Width > width) { lines++; h += lineH; x = 0; lineH = 0; }
            x += s.Width; lineH = Math.Max(lineH, s.Height); w = Math.Max(w, x);
        }
        for (int i = 0; i < count; i++) Put(Children[i].DesiredSize);
        if (more is { } m) Put(m);
        return (lines, w, h + lineH);
    }

    protected override Size ArrangeOverride(Size final)
    {
        int n = Children.Count;
        double x = 0, y = 0, lineH = 0;
        for (int i = 0; i < n; i++)
        {
            var c = Children[i];
            bool show = Shows(i, n);
            c.Opacity = show ? 1 : 0;
            c.IsHitTestVisible = show;
            KeyboardNavigation.SetIsTabStop(c, show);
            if (!show) { c.Arrange(new Rect(0, 0, 0, 0)); continue; }
            var s = c.DesiredSize;
            if (x > 0 && x + s.Width > final.Width) { y += lineH; x = 0; lineH = 0; }
            c.Arrange(new Rect(x, y, s.Width, s.Height));
            x += s.Width; lineH = Math.Max(lineH, s.Height);
        }
        return final;
    }

    private bool Shows(int i, int n) => _shown < 0 ? i < n - 1 : (i < _shown || i == n - 1);

    /// <summary>Whether a child is on screen (tests, automation).</summary>
    public bool Shows(Control child)
    {
        int i = Children.IndexOf(child);
        return i >= 0 && Shows(i, Children.Count);
    }
}

/// <summary>WPF LookChips: the chip and swatch pieces the look rows share (Depth law: owned chips sit up, the worn one is
/// pressed in with the section hue round it, a locked one stays visible, dimmed, with the star and its price).</summary>
internal static class LookChips
{
    public enum State { Owned, Worn, Locked }

    private static readonly FuncControlTemplate<Button> Bare = new((b, _) => new ContentPresenter
    {
        Name = "PART_ContentPresenter",
        [!ContentPresenter.ContentProperty] = b[!ContentControl.ContentProperty],
    });

    public static TextBlock Label() => new()
    {
        FontSize = 13, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 5), VerticalAlignment = VerticalAlignment.Center,
        [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextLightBrush"),
    };

    public static Button Make(Control? picture, string name, State state, int? price, string automation, Action click, string? tip = null)
    {
        var face = new Border
        {
            CornerRadius = new CornerRadius(9), Padding = new Thickness(picture == null ? 8 : 4, 2, 8, 2), MinHeight = 30,
            BorderThickness = new Thickness(state == State.Worn ? 1.5 : 1),
            // ON IS PRESSED IN: the worn chip sits in the well with the section hue round it; owned ones stand up.
            [!Border.BackgroundProperty] = new DynamicResourceExtension(state == State.Worn ? "DepthWellFloorBrush" : "DepthRaisedSheen"),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension(state == State.Worn ? "PinkBrush" : "DepthRaisedBevel"),
        };
        var inner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (picture != null) { picture.Margin = new Thickness(0, 0, 6, 0); picture.VerticalAlignment = VerticalAlignment.Center; inner.Children.Add(picture); }
        inner.Children.Add(new TextBlock
        {
            Text = name, FontSize = 12, FontWeight = state == State.Worn ? FontWeight.Bold : FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            [!TextBlock.ForegroundProperty] = new DynamicResourceExtension(state == State.Locked ? "TextMutedBrush" : "TextLightBrush"),
        });
        if (state == State.Worn)
            inner.Children.Add(new IconGlyph
            {
                Kind = IconKind.Checkmark, Size = 12, Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                [!IconGlyph.ForegroundProperty] = new DynamicResourceExtension("PinkBrush"),
            });
        if (state == State.Locked)
        {
            if (picture != null && picture is not ShopTag) picture.Opacity = 0.45;   // the gold SHOP door never dims
            if (price is int p)
            {
                inner.Children.Add(new SparkleStar { Width = 12, Height = 12, Margin = new Thickness(5, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center });
                inner.Children.Add(new TextBlock
                {
                    Text = p.ToString(CultureInfo.CurrentCulture), FontSize = 11.5, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center,
                    [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextMutedBrush"),
                });
            }
        }
        face.Child = inner;
        var b = new Button
        {
            Content = face, Template = Bare, Margin = new Thickness(0, 0, 5, 5), Cursor = new Cursor(StandardCursorType.Hand),
            Tag = state, Background = Brushes.Transparent, Focusable = true,
        };
        if (tip != null) ToolTip.SetTip(b, tip);
        AutomationProperties.SetName(b, automation);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>One round fog swatch; the picked one ringed in the section hue.</summary>
    public static Button Swatch(string name, Color colour, bool picked, Action click)
    {
        var dot = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = new ImmutableSolidColorBrush(colour), BorderThickness = new Thickness(1),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension("DepthRaisedBevel"),
        };
        var ring = new Border
        {
            Width = 30, Height = 30, CornerRadius = new CornerRadius(15), BorderThickness = new Thickness(picked ? 2 : 0), Child = dot, Background = Brushes.Transparent,
            [!Border.BorderBrushProperty] = new DynamicResourceExtension("PinkBrush"),
        };
        var b = new Button
        {
            Content = ring, Template = Bare, Margin = new Thickness(2, 0, 0, 0), Cursor = new Cursor(StandardCursorType.Hand),
            Tag = picked, Background = Brushes.Transparent,
        };
        ToolTip.SetTip(b, name);
        AutomationProperties.SetName(b, picked ? Loc.GetF("studio_look_worn", name) : name);
        b.Click += (_, _) => click();
        return b;
    }
}

/// <summary>
/// WPF Controls/LookThumbs.cs: the small pictures on the Studio look chips. A bubble skin is one still frame of the real
/// skin painter (the same code the screen draws), rendered once and cached; a card frame is its ground and mark colours;
/// a word style is "Aa" in the style's face. Immutable brushes, made on first use only.
/// </summary>
internal static class LookThumbs
{
    public const int Px = 44;
    private static readonly Dictionary<string, Bitmap?> s_bubbles = new(StringComparer.Ordinal);

    /// <summary>A still of one bubble skin, <see cref="Px"/> square. Null when Skia is unavailable.</summary>
    public static Bitmap? Bubble(string skin)
    {
        lock (s_bubbles)
        {
            if (s_bubbles.TryGetValue(skin, out var hit)) return hit;
            Bitmap? made = null;
            try { made = RenderBubble(skin); }
            catch (Exception ex) { Serilog.Log.Debug("LookThumbs: bubble {Skin} failed: {E}", skin, ex.Message); }
            s_bubbles[skin] = made;
            return made;
        }
    }

    private static Bitmap RenderBubble(string skin)
    {
        const int seed = 20261117;
        using var bmp = new SKBitmap(new SKImageInfo(Px, Px, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(SKColors.Transparent);
            float cx = Px / 2f, cy = Px / 2f, half = Px / 2f - 1, glass = half * BubbleOverlay.GlassOfHalf;
            using var art = skin == BubbleSkinIds.Spiral ? BubbleOverlay.SkinPainter.SpiralArt(seed, glass) : null;
            var paint = new BubbleOverlay.SkinPainter();
            bool drawn = BubbleSkinIds.IsDrawn(skin);
            if (drawn && BubbleSkins.UnderShell(skin)) paint.DrawInterior(c, skin, seed, 1.3, 1, cx, cy, glass, 1f, art);
            if (!drawn || !BubbleSkins.OwnsBody(skin)) Shell(c, cx, cy, glass, skin);
            if (drawn && !BubbleSkins.UnderShell(skin)) paint.DrawInterior(c, skin, seed, 1.3, 1, cx, cy, glass, 1f, null);
        }
        var wb = new WriteableBitmap(new PixelSize(Px, Px), new Vector(96, 96), global::Avalonia.Platform.PixelFormat.Bgra8888, global::Avalonia.Platform.AlphaFormat.Premul);
        using (var fb = wb.Lock())
        using (var px = bmp.PeekPixels())
            px.ReadPixels(bmp.Info, fb.Address, fb.RowBytes);
        return wb;
    }

    /// <summary>A soap shell: a faint fill, a bright rim and a highlight (the shipped sprite may be an LFS pointer here).</summary>
    private static void Shell(SKCanvas c, float cx, float cy, float r, string skin)
    {
        var tint = skin == BubbleSkinIds.Champagne ? new SKColor(255, 212, 140) : skin == BubbleSkinIds.Frost ? new SKColor(190, 225, 255) : new SKColor(220, 230, 255);
        using var fill = new SKPaint { IsAntialias = true };
        using (fill.Shader = SKShader.CreateRadialGradient(new SKPoint(cx, cy), r,
                   new[] { tint.WithAlpha(14), tint.WithAlpha(46), SKColors.White.WithAlpha(180) }, new[] { 0f, .82f, 1f }, SKShaderTileMode.Clamp))
            c.DrawCircle(cx, cy, r, fill);
        fill.Shader = null;
        fill.Color = SKColors.White.WithAlpha(150);
        c.DrawOval(cx - r * .38f, cy - r * .42f, r * .2f, r * .12f, fill);
    }

    /// <summary>The Plain chip, so it reads as "no frame" rather than a pink card: a dim picture card with a thin neutral
    /// edge and a small "none" mark (a ring with a slash) over it.</summary>
    public static Control PlainCard(double w, double h)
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

    /// <summary>The font of a word style's "Aa", with the face's own fallbacks (a face missing here, as on Linux, falls
    /// to the app's own).</summary>
    public static FontFamily WordFont(global::ConditioningControlPanel.Looks.WordStyle style)
    {
        var f = global::ConditioningControlPanel.Looks.WordStyles.FaceOf(style).Families;
        return f == null ? FontFamily.Default : new FontFamily(string.Join(", ", f) + ", $Default");
    }

    public static IBrush? WordInk(global::ConditioningControlPanel.Looks.WordStyle style)
        => global::ConditioningControlPanel.Looks.WordStyles.FaceOf(style).Colour is uint c ? Solid(0xFF000000 | c) : null;

    public static IBrush Solid(uint argb) => new ImmutableSolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
}
