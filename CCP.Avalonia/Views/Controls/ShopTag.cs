using System;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Localization;

namespace ConditioningControlPanel.Avalonia.Views.Controls;

/// <summary>
/// WPF Controls/ShopTag.cs, the gold SHOP tag (owner, 2026-11-17: "write SHOP in bold golden on the launcher, and whenever
/// we can open the shop"). One small sticker that rides inside a door into the shop sheet (here the Studio "More in the
/// shop" chip). It is part of its door, not a button of its own: a click on it is the door's click, and it reads the
/// door's hover and press. Depth law: raised at rest (the house sheen, one lamp top-left), lifts a pixel on hover, sits in
/// a well while pressed or while the sheet it opened is down. Gold comes from the house tier-gold brushes, never a hand
/// pick. Words: <c>shop_door_label</c> (shown and the automation name), <c>shop_door_tip</c> (the tooltip), live-bound.
/// </summary>
public sealed class ShopTag : Border
{
    public enum Look { Rest, Hot, Pressed }

    /// <summary>The tag's face for its door's state: pressed (or held in by an open sheet) wins over hover.</summary>
    public static Look LookOf(bool hot, bool down, bool pressedIn) => down || pressedIn ? Look.Pressed : hot ? Look.Hot : Look.Rest;

    /// <summary>How far the word sits from rest, in DIPs (up is negative): a pixel up on hover, a pixel down in the well.
    /// Gentle visuals keep it still (fades only), so only the brushes change there.</summary>
    public static double FaceDip(Look look, bool gentle) => gentle ? 0 : look switch { Look.Hot => -1, Look.Pressed => 1, _ => 0 };

    private readonly TextBlock _word = new()
    {
        FontWeight = FontWeight.Black,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        TextTrimming = TextTrimming.None,
    };
    private readonly Border _sheen = new() { IsHitTestVisible = false };
    private readonly TranslateTransform _face = new();
    private Button? _door;
    private bool _pressedIn;
    private Look _shown = Look.Rest;

    public ShopTag()
    {
        UseLayoutRounding = true;
        VerticalAlignment = VerticalAlignment.Center;
        HorizontalAlignment = HorizontalAlignment.Left;
        _word.RenderTransform = _face;
        Child = new Grid { Children = { _sheen, _word } };
        _word.Bind(TextBlock.TextProperty, Bound("shop_door_label"));
        Bind(AutomationProperties.NameProperty, Bound("shop_door_label"));
        Bind(ToolTip.TipProperty, Bound("shop_door_tip"));
        ApplySize();
        Paint(Look.Rest, animate: false);
    }

    /// <summary>The small form for a tight door: smaller word, no vertical padding.</summary>
    public bool Compact { get => _compact; set { _compact = value; ApplySize(); } }
    private bool _compact;

    /// <summary>ON IS PRESSED IN: true while the sheet this door opened is down.</summary>
    public bool PressedIn { get => _pressedIn; set { if (_pressedIn == value) return; _pressedIn = value; Refresh(); } }

    private void ApplySize()
    {
        _word.FontSize = _compact ? 8 : 11;
        _word.Margin = _compact ? new Thickness(0) : new Thickness(0, 0, 0, 0.5);
        _word.LineHeight = _compact ? 9 : double.NaN;
        Padding = _compact ? new Thickness(4, 0, 4, 0) : new Thickness(6, 1, 6, 1);
        CornerRadius = new CornerRadius(_compact ? 3.5 : 5);
        _sheen.CornerRadius = new CornerRadius(_compact ? 2.5 : 4);
        _sheen.Margin = new Thickness(-Padding.Left + 1, -Padding.Top, -Padding.Right + 1, -Padding.Bottom);
        BorderThickness = new Thickness(_compact ? 1 : 1.25);
        Margin = _compact ? new Thickness(0, 0, 0, 1) : new Thickness(7, 0, 0, 0);
    }

    // ------------------------------------------------------------------ the door's states

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Detach();
        _door = this.FindAncestorOfType<Button>();
        if (_door == null) return;
        _door.PropertyChanged += OnDoorChanged;
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Detach();
        base.OnDetachedFromVisualTree(e);
    }

    private void Detach()
    {
        if (_door == null) return;
        _door.PropertyChanged -= OnDoorChanged;
        _door = null;
    }

    private void OnDoorChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == InputElement.IsPointerOverProperty || e.Property == Button.IsPressedProperty) Refresh();
    }

    private void Refresh()
    {
        bool hot = _door?.IsPointerOver == true || IsPointerOver;
        var look = LookOf(hot, _door?.IsPressed == true, _pressedIn);
        if (look == _shown) return;
        Paint(look, animate: true);
    }

    /// <summary>Draws one look (also used by offscreen renders): the house gold on the word and rim, sheen at rest and on
    /// hover, the pressed shade and bevel in the well. The word's move eases in and back out; motion Off cuts it.</summary>
    internal void Paint(Look look, bool animate)
    {
        _shown = look;
        _word[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Tier1GoldHoverBrush");
        _word.Opacity = look == Look.Pressed ? 0.88 : 1;
        this[!BorderBrushProperty] = new DynamicResourceExtension(look == Look.Pressed ? "DepthPressedBevel" : look == Look.Hot ? "Tier1GoldHoverBrush" : "Tier1GoldBorderBrush");
        this[!BackgroundProperty] = new DynamicResourceExtension(look == Look.Pressed ? "DepthPressedShade" : "DepthShadeBrush");
        _sheen[!BackgroundProperty] = new DynamicResourceExtension(look == Look.Pressed ? "DepthPressedShade" : look == Look.Hot ? "DepthPlankSheen" : "DepthRaisedSheen");
        bool gentle = false;
        try { gentle = global::ConditioningControlPanel.Services.Safety.GentleVisuals.On; } catch { }
        double to = FaceDip(look, gentle);
        bool move = animate && SafeAllowTransitions();
        _face.Transitions = move
            ? new Transitions { new DoubleTransition { Property = TranslateTransform.YProperty, Duration = TimeSpan.FromMilliseconds(look == Look.Pressed ? 70 : 140), Easing = new QuadraticEaseOut() } }
            : null;
        _face.Y = to;
    }

    private static bool SafeAllowTransitions()
    {
        try { return AmbientFxCanvas.Env.AllowTransitions; } catch { return false; }
    }

    private static Binding Bound(string key) => new($"[{key}]") { Source = LocalizationManager.Instance, Mode = BindingMode.OneWay };
}
