using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Localization;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows.Street;
using ConditioningControlPanel.Emblems;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Views.Features;

/// <summary>Draws one <see cref="FeatureScenes"/> scene: moving while lit and in view, one dim still pose otherwise.</summary>
internal sealed class FeatureScene : Control
{
    private readonly StreetClock _clock;
    private readonly double _round;
    private readonly bool _row;
    private IDisposable? _watch;
    private bool _lit;
    private double _on, _clicked = double.NaN;

    internal string Key { get; }
    internal bool IsMoving { get; private set; }
    internal StreetClock Clock => _clock;

    internal FeatureScene(string key, double round, bool row = false)
    {
        Key = key;
        _round = round;
        _row = row;
        IsHitTestVisible = false;
        _clock = new StreetClock(this);
        _clock.Frame += Step;
    }

    internal bool Lit
    {
        get => _lit;
        set
        {
            if (_lit == value) return;
            _lit = value;
            if (!value) _clicked = double.NaN;
            Refresh();
        }
    }

    /// <summary>Where the words on the face end: the art starts behind them. 0 leaves the scene its whole width.</summary>
    internal double Words
    {
        get => _words;
        set { if (Math.Abs(_words - value) > .5) { _words = value; InvalidateVisual(); } }
    }
    private double _words;

    /// <summary>The click itself: everything rushes for a moment.</summary>
    internal void Kick()
    {
        if (StreetClock.Calm || !_lit) return;
        _clicked = _clock.Now;
        _clock.Warm(1100);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _on = _lit ? 1 : 0;   // a page that opens is already in its state
        _watch = EffectiveVisibility.Watch(this, Refresh);
        AmbientFxCanvas.Env.MotionGateChanged += Refresh;
        Services.UI.NeonIcons.Changed += OnIconsChanged;
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _watch?.Dispose();
        _watch = null;
        AmbientFxCanvas.Env.MotionGateChanged -= Refresh;
        Services.UI.NeonIcons.Changed -= OnIconsChanged;
        Rest();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnIconsChanged() => global::Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);

    private void Rest()
    {
        IsMoving = false;
        _clicked = double.NaN;
        _clock.Dispose();
    }

    /// <summary>Runs the clock only for a scene somebody can see move.</summary>
    internal void Refresh()
    {
        bool seen = _watch != null && IsEffectivelyVisible, calm = StreetClock.Calm || FeaturePictures.Wears(Key);   // a picture stands still
        if (calm || !seen) _on = _lit ? 1 : 0;
        if (seen && !calm && (_lit || _on > 0))
        {
            IsMoving = true;
            _clock.Open();
        }
        else if (IsMoving) Rest();
        InvalidateVisual();
    }

    private void Step(double dt)
    {
        if (!IsMoving) return;
        if (!IsEffectivelyVisible) { Refresh(); return; }
        _on = Math.Clamp(_on + (_lit ? dt : -dt) / .28, 0, 1);
        InvalidateVisual();
        if (!_lit && _on <= 0) Rest();
    }

    /// <summary>Grey violet, darker, nothing shines.</summary>
    private static readonly SKColorFilter Dim = SKColorFilter.CreateColorMatrix(
    [
        .13f, .25f, .07f, 0, .02f,
        .12f, .23f, .07f, 0, .015f,
        .16f, .30f, .10f, 0, .045f,
        0, 0, 0, .85f, 0,
    ]);

    public override void Render(DrawingContext context)
    {
        float w = (float)Bounds.Width, h = (float)Bounds.Height, on = (float)_on;
        if (w < 1 || h < 1) return;
        if (FeaturePictures.Wears(Key)) { DrawPicture(context); return; }
        var look = FeatureScenes.For(Key);
        using var recorder = new SKPictureRecorder();
        var c = recorder.BeginRecording(new SKRect(0, 0, w, h));
        using var clip = new SKRoundRect(new SKRect(0, 0, w, h), (float)_round);
        c.ClipRoundRect(clip, antialias: true);
        Wash(c, w, h, "#1b1730", "#15122a", 1);
        if (on > 0) Wash(c, w, h, look.WashLeft, look.WashRight, on);

        float x = w * (_row ? look.RowLeft : look.ButtonLeft), t = (float)_clock.Now + 2;
        float words = (float)_words;
        if (words > 0)
        {
            x = Math.Max(x, words + 14);
            c.SaveLayer();
        }
        float kick = double.IsNaN(_clicked) ? -1 : (float)(_clock.Now - _clicked);
        void Draw(bool lit, float alpha)
        {
            if (alpha <= 0) return;
            using var layer = new SKPaint { Color = SKColors.White.WithAlpha((byte)(255 * alpha)), ColorFilter = lit ? null : Dim };
            bool whole = lit && alpha >= 1;
            if (!whole) c.SaveLayer(layer);
            look.Draw(new FeatureScenes.Stage(c, x, w, h, t, lit ? kick : -1, lit, _row));
            if (!whole) c.Restore();
        }
        Draw(false, on < 1 ? 1 - on * on : 0);
        Draw(true, on);
        if (words > 0)
        {
            using (var edge = SKShader.CreateLinearGradient(new SKPoint(words + 4, 0), new SKPoint(words + 26, 0), [SKColors.Transparent, SKColors.White], SKShaderTileMode.Clamp))
            using (var keep = new SKPaint { Shader = edge, BlendMode = SKBlendMode.DstIn })
                c.DrawRect(0, 0, w, h, keep);
            c.Restore();
        }

        // The name reads on calm ground whatever plays beside it.
        float left = _row ? .94f : .9f - .15f * on, mid = _row ? .62f : .72f - .2f * on, end = _row ? w : w * .66f;
        using (var shade = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(end, 0),
                   [Ground(left), Ground(mid), Ground(0)], [0, _row ? .62f : .55f, 1], SKShaderTileMode.Clamp))
        using (var p = new SKPaint { Shader = shade })
            c.DrawRect(0, 0, w, h, p);
        context.Custom(new Chaos.ChaosHubLogoFx.PictureOp(recorder.EndRecording(), new Rect(Bounds.Size)));
    }

    private static readonly IBrush Still = new ImmutableLinearGradientBrush(
        [new ImmutableGradientStop(0, Color.Parse("#1B1730")), new ImmutableGradientStop(1, Color.Parse("#15122A"))], startPoint: RelativePoint.TopLeft, endPoint: new RelativePoint(1, 0, RelativeUnit.Relative));

    /// <summary>The picture comes out of the dark on its left, so no edge stands beside the name.</summary>
    private static readonly IBrush FadeIn = new ImmutableLinearGradientBrush(
        [new ImmutableGradientStop(0, Colors.Transparent), new ImmutableGradientStop(.38, Colors.White)],
        startPoint: RelativePoint.TopLeft, endPoint: new RelativePoint(1, 0, RelativeUnit.Relative));

    /// <summary>The face from before the scenes: the feature's picture, from the mod if it has one. It never moves.</summary>
    private void DrawPicture(DrawingContext context)
    {
        var box = new Rect(Bounds.Size);
        using var corners = context.PushClip(new RoundedRect(box, _round));
        context.DrawRectangle(Still, null, box);
        if (FeaturePictures.For(Key) is { } picture)
        {
            using var smooth = context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = global::Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality });
            using var fade = context.PushOpacity(_lit ? 1 : .4);
            // Filling the whole width would show a thin slice of it: it takes the right side and keeps its subject.
            double w = Math.Max(box.Width * .6, box.Height * picture.Size.AspectRatio), h = w / picture.Size.AspectRatio;
            var place = new Rect(box.Width - w, (box.Height - h) * .4, w, h);
            using var mask = context.PushOpacityMask(FadeIn, place);
            context.DrawImage(picture, new Rect(picture.Size), place);
        }
    }

    private static SKColor Ground(float a) => new(16, 12, 34, (byte)(255 * a));

    private static void Wash(SKCanvas c, float w, float h, string from, string to, float alpha)
    {
        using var shade = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(w, h * .4f), [SKColor.Parse(from), SKColor.Parse(to)], SKShaderTileMode.Clamp);
        using var p = new SKPaint { Shader = shade, Color = SKColors.White.WithAlpha((byte)(255 * alpha)) };
        c.DrawRect(0, 0, w, h, p);
    }
}

/// <summary>The face shared by the big button and the plain title: scene, sign, name and, for a switch, On or Off.</summary>
internal sealed class FeatureFace : Panel
{
    internal const double FaceHeight = 132, ChoiceHeight = 104, Round = 20;
    private static readonly IBrush Quiet = new ImmutableSolidColorBrush(Color.Parse("#A29BBE"));
    private static TextBlock Letters() => new() { FontFamily = new FontFamily(AppFonts.Fredoka), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _title = Letters();
    /// <summary>The name once more, dark and a little lower. A blurred shadow would be painted again on every frame.</summary>
    private readonly TextBlock _shade = Letters();
    private readonly TextBlock _on = new() { FontSize = 18, FontWeight = FontWeight.Bold }, _off = new() { FontSize = 18, FontWeight = FontWeight.Bold };
    /// <summary>What the page says there instead of On or Off, such as how much is on.</summary>
    private readonly TextBlock _line = new() { FontSize = 17, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, IsVisible = false };
    private readonly Ellipse _dot = new() { Width = 13, Height = 13, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel? _state;
    private readonly FeatureSign _sign;
    private readonly Border _rim;
    private readonly IBrush _hue;
    private readonly bool _narrow;
    private readonly string _key;
    internal FeatureScene Scene { get; }
    internal TextBlock Title => _title;

    internal FeatureFace(string key, bool switches, double height = FaceHeight)
    {
        var look = FeatureScenes.For(key);
        var hue = Color.Parse(look.Hue);
        _hue = new ImmutableSolidColorBrush(hue);
        Height = height;
        _narrow = height < FaceHeight;
        _key = key;
        Children.Add(Scene = new FeatureScene(key, Round));
        Children.Add(_sign = new FeatureSign(look.Sign));
        _shade.Foreground = new ImmutableSolidColorBrush(Color.Parse("#B0100C22"));
        AutomationProperties.SetAccessibilityView(_shade, AccessibilityView.Raw);
        Children.Add(_shade);
        Children.Add(_title);
        if (switches)
        {
            _on.Bind(TextBlock.TextProperty, Word("set2_chip_on"));
            _off.Bind(TextBlock.TextProperty, Word("set2_chip_off"));
            Children.Add(_state = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, Children = { _dot, _on, _off, _line } });
        }
        Children.Add(_rim = new Border { CornerRadius = new CornerRadius(Round), IsHitTestVisible = false });
        foreach (var part in Children) Overlays.SnowEdges.SetPlate(part, true);
        Paint(false, false);
    }

    private static global::Avalonia.Data.Binding Word(string key) => (global::Avalonia.Data.Binding)new StrExtension(key).ProvideValue(null!);

    internal void Name(object? label) => _title.Text = _shade.Text = LeadingEmoji.Strip(label as string);

    internal string? Line
    {
        get => _line.Text;
        set { _line.Text = value; _line.IsVisible = !string.IsNullOrEmpty(value); }
    }

    internal void Paint(bool lit, bool hover)
    {
        Scene.Lit = lit;
        _sign.Lit = lit;
        _title.Foreground = lit ? Brushes.White : Quiet;
        _shade.IsVisible = lit;
        _on.Foreground = Brushes.White;
        _off.Foreground = Quiet;
        _on.IsVisible = lit && !_line.IsVisible;
        _off.IsVisible = !lit && !_line.IsVisible;
        _line.Foreground = lit ? Brushes.White : Quiet;
        _dot.Fill = lit ? _hue : null;
        _dot.Stroke = lit ? Brushes.White : Quiet;
        _dot.StrokeThickness = lit ? 2 : 2.5;
        _rim.BorderBrush = lit ? _hue : hover ? Quiet : new ImmutableSolidColorBrush(Color.Parse("#4A4468"));
        _rim.BorderThickness = new Thickness(lit ? 3 : 2);
    }

    /// <summary>With the pictures on there is no sign: the words move into its place.</summary>
    private void Dress()
    {
        _sign.IsVisible = !FeaturePictures.Wears(_key);
        InvalidateMeasure();
        InvalidateArrange();
    }

    private void OnIconsChanged() => global::Avalonia.Threading.Dispatcher.UIThread.Post(Dress);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Services.UI.NeonIcons.Changed += OnIconsChanged;
        Dress();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Services.UI.NeonIcons.Changed -= OnIconsChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private (double Sign, double Text) Sides(double width) => !_sign.IsVisible ? (0, 30) : width < 400 ? (76, 98) : (96, 134);

    /// <summary>What the name may use. Four choices share a row, so there it keeps to the middle and leaves the scene its corner.</summary>
    private double Room(double width) => Math.Max(60, _narrow ? width * .4 : width - Sides(width).Text - 14);

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width) ? 519 : availableSize.Width;
        double room = Room(width);
        // One line while it stays big, then two lines, then smaller.
        void Try(double size, bool wrap) { _title.FontSize = size; _title.Measure(new Size(wrap ? room : double.PositiveInfinity, double.PositiveInfinity)); }
        double one = _narrow ? 27 : 30;
        Try(one, false);
        if (_title.DesiredSize.Width > room) one = Math.Floor(one * room / _title.DesiredSize.Width);
        if (one >= 21) Try(one, false);
        else for (double size = 25; size >= 14; size--)
        {
            Try(size, true);
            double word = global::ConditioningControlPanel.Avalonia.Controls.Rows.RowComboFit.LongestWord(_title);
            if (word <= room && _title.DesiredSize.Height <= size * 2.7) break;
        }
        _title.Measure(new Size(room, double.PositiveInfinity));
        _shade.FontSize = _title.FontSize;
        _shade.Measure(new Size(room, double.PositiveInfinity));
        _line.MaxWidth = room - 22;   // the dot and its gap
        _state?.Measure(new Size(room, double.PositiveInfinity));
        return new Size(width, Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var all = new Rect(finalSize);
        var (sign, text) = Sides(finalSize.Width);
        Scene.Arrange(all);
        _rim.Arrange(all);
        _sign.Arrange(new Rect((text - sign) / 2 + 4, (finalSize.Height - sign) / 2, sign, sign));
        double room = Room(finalSize.Width), gap = _state == null ? 0 : 6, state = _state?.DesiredSize.Height ?? 0;
        double y = (finalSize.Height - _title.DesiredSize.Height - gap - state) / 2;
        _title.Arrange(new Rect(text, y, room, _title.DesiredSize.Height));
        _shade.Arrange(new Rect(text + 1, y + 2, room, _title.DesiredSize.Height));
        _state?.Arrange(new Rect(text + 1, y + _title.DesiredSize.Height + gap, room, state));
        // A live line is longer than On or Off: the art keeps clear of it.
        Scene.Words = _line.IsVisible ? text + 1 + Math.Min(room, Math.Max(_title.DesiredSize.Width, _state!.DesiredSize.Width)) : 0;
        return finalSize;
    }
}

/// <summary>A feature's neon sign without a plate, sharp at any scale, lit or dead.</summary>
internal sealed class FeatureSign : Control
{
    private readonly string _key;
    private bool _lit;
    internal FeatureSign(string key) { _key = key; IsHitTestVisible = false; }
    internal bool Lit { get => _lit; set { if (_lit != value) { _lit = value; InvalidateVisual(); } } }

    public override void Render(DrawingContext context)
    {
        var box = new Rect(Bounds.Size);
        if (box.Width <= 0) return;
        using var fade = context.PushOpacity(_lit ? 1 : .42);
        using var smooth = context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = global::Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality });
        context.DrawImage(NeonTile.Big(_key), box);
    }
}

/// <summary>
/// The page's one big on and off button (owner 2026-12-24): dimmed and still while off, lit with the feature's own scene
/// while on. It is the page's check box, so its handler, session lock, keyboard and screen reader behaviour are untouched.
/// </summary>
public sealed class FeatureButton : CheckBox
{
    private const double Lip = 8;
    public static readonly StyledProperty<string> FeatureProperty = AvaloniaProperty.Register<FeatureButton, string>(nameof(Feature), "");
    private readonly TranslateTransform _down = new();
    private FeatureFace? _face;
    private Border? _lip, _focus;
    private bool _choice;

    /// <summary>The rack key of the feature, set once in the page.</summary>
    public string Feature { get => GetValue(FeatureProperty); set => SetValue(FeatureProperty, value); }
    /// <summary>One live line in the place of On or Off; null brings those back.</summary>
    public static readonly StyledProperty<string?> LineProperty = AvaloniaProperty.Register<FeatureButton, string?>(nameof(Line));
    public string? Line { get => GetValue(LineProperty); set => SetValue(LineProperty, value); }
    /// <summary>One of several instead of a switch: lower, without On or Off, and a click picks it but never unpicks it.
    /// The page clears the others. Set once in the page.</summary>
    public bool Choice
    {
        get => _choice;
        set
        {
            _choice = value;
            Height = (value ? FeatureFace.ChoiceHeight : FeatureFace.FaceHeight) + Lip;
            AutomationProperties.SetControlTypeOverride(this, value ? global::Avalonia.Automation.Peers.AutomationControlType.RadioButton : null);
        }
    }
    internal FeatureScene? Scene => _face?.Scene;
    protected override Type StyleKeyOverride => typeof(FeatureButton);

    public FeatureButton()
    {
        Height = FeatureFace.FaceHeight + Lip;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        Cursor = new Cursor(StandardCursorType.Hand);
        FocusAdorner = null;
        ClipToBounds = false;   // the glow falls outside
        Template = new FuncControlTemplate<FeatureButton>((b, _) => b.Build());
    }

    private Control Build()
    {
        _face = new FeatureFace(Feature, !_choice, Height - Lip) { VerticalAlignment = VerticalAlignment.Top, RenderTransform = _down };
        _lip = new Border { CornerRadius = new CornerRadius(FeatureFace.Round), Margin = new Thickness(0, Lip, 0, 0) };
        _focus = new Border { CornerRadius = new CornerRadius(FeatureFace.Round + 1), BorderBrush = Brushes.White, BorderThickness = new Thickness(2.5), IsHitTestVisible = false, IsVisible = false };
        Paint();
        return new Panel { Background = Brushes.Transparent, Children = { _lip, _face, _focus } };
    }

    protected override void Toggle()
    {
        if (_choice) SetCurrentValue(IsCheckedProperty, true);
        else base.Toggle();
    }

    protected override void OnClick()
    {
        base.OnClick();
        if (IsChecked == true) _face?.Scene.Kick();   // the page's own handler may have turned it back
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ContentProperty)
        {
            _face?.Name(Content);
            AutomationProperties.SetName(this, LeadingEmoji.Strip(Content as string));
        }
        if (change.Property == LineProperty) AutomationProperties.SetHelpText(this, Line);
        if (change.Property == LineProperty || change.Property == IsCheckedProperty || change.Property == IsPressedProperty || change.Property == IsPointerOverProperty
            || change.Property == IsEffectivelyEnabledProperty || change.Property == ContentProperty) Paint();   // IsEnabled speaks before the effective value is set
    }

    protected override void OnGotFocus(FocusChangedEventArgs e) { base.OnGotFocus(e); Paint(); }
    protected override void OnLostFocus(FocusChangedEventArgs e) { base.OnLostFocus(e); Paint(); }

    private void Paint()
    {
        if (_face == null || _lip == null || _focus == null) return;
        bool lit = IsChecked == true;
        var hue = Color.Parse(FeatureScenes.For(Feature).Hue);
        _face.Name(Content);
        _face.Line = Line;
        _face.Paint(lit, IsPointerOver);
        _down.Y = IsPressed ? 6 : lit ? 4 : 0;
        _lip.Background = new ImmutableSolidColorBrush(lit ? Mix(hue, Color.Parse("#0B0818"), .45) : Color.Parse("#0B0818"));
        _lip.BoxShadow = lit ? new BoxShadows(new BoxShadow { Blur = 14, OffsetY = 2, Color = Color.FromArgb(0x7A, hue.R, hue.G, hue.B) }) : default;
        _focus.IsVisible = IsFocused && Classes.Contains(":focus-visible");
        Opacity = IsEffectivelyEnabled ? 1 : .6;
    }

    private static Color Mix(Color a, Color b, double share) =>
        Color.FromRgb((byte)(a.R * share + b.R * (1 - share)), (byte)(a.G * share + b.G * (1 - share)), (byte)(a.B * share + b.B * (1 - share)));
}

/// <summary>The same face for a page that has nothing to switch on: always lit, never a button.</summary>
public sealed class FeatureTitle : Decorator
{
    public static readonly StyledProperty<string> FeatureProperty = AvaloniaProperty.Register<FeatureTitle, string>(nameof(Feature), "");
    public static readonly StyledProperty<object?> TextProperty = AvaloniaProperty.Register<FeatureTitle, object?>(nameof(Text));
    public string Feature { get => GetValue(FeatureProperty); set => SetValue(FeatureProperty, value); }
    public object? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FeatureProperty && Feature.Length > 0)
        {
            var face = new FeatureFace(Feature, switches: false);
            face.Paint(true, false);
            Child = face;
        }
        if (change.Property == TextProperty || change.Property == FeatureProperty) (Child as FeatureFace)?.Name(Text);
    }
}
