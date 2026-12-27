using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls.Rows;
using ConditioningControlPanel.Emblems;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Super;

namespace ConditioningControlPanel.Avalonia.Controls.Super;

/// <summary>
/// WPF Controls/Super/AfterglowOptionsBox (.xaml + .xaml.cs), built in code: the October option box under
/// the Subliminal page's gold box. WPF 7.4.5 places it with <c>Visibility="Collapsed"</c>
/// (Features/SubliminalFeatureControl.xaml:270), but its Loaded handler (AfterglowOptionsBox.xaml.cs:25-30)
/// runs <c>RefreshVisibility</c> (:52-56), which shows it whenever Afterglow is switched on or unlocked
/// (BASIC and up, or this week's try), and again on every <see cref="SuperAccess.Changed"/> for Afterglow.
/// So a player sees the "Afterglow options" fold, closed behind its header; opened, it holds Frequency, How
/// many, Size, Duration, Opacity and Tilt and the two glow colours with a preview and Reset, writing the
/// <c>Afterglow*</c> settings and saving. Same rows, same settings, same gate here.
/// </summary>
public sealed class AfterglowOptionsBox : Border
{
    private static readonly IBrush Pink = new global::Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse("#FF4FA3"));

    private bool _loading = true;   // no writes while the values load
    private readonly StackPanel _body;
    private readonly RotateTransform _chevronTurn = new();
    private readonly Slider _frequency, _count, _size, _duration, _opacity, _tilt;
    private readonly RowValue _txtFrequency, _txtCount, _txtSize, _txtDuration, _txtOpacity, _txtTilt;
    private readonly RowLabel _lblFrequency, _lblCount;
    private readonly Border _swatchA, _swatchB, _preview;

    public AfterglowOptionsBox()
    {
        Name = "AfterglowOptionsBox";
        // WPF Frame border.
        CornerRadius = new CornerRadius(12);
        Padding = new Thickness(14, 6, 14, 6);
        Margin = new Thickness(0, 0, 0, 10);
        Background = new SolidColorBrush(Color.Parse("#B3140C26"));
        BorderBrush = new SolidColorBrush(Color.Parse("#4DFF4FA3"));
        BorderThickness = new Thickness(1);
        IsVisible = false;   // the XAML default; RefreshVisibility decides once attached

        var chevron = new TextBlock
        {
            Text = "›", FontSize = 16, FontWeight = FontWeight.Bold, Width = 12,
            Foreground = Pink, VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = RelativePoint.Center, RenderTransform = _chevronTurn,
        };
        var title = new TextBlock
        {
            FontSize = 12.5, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0), Tag = "super_afterglow_options",
        };
        title.Bind(TextBlock.TextProperty, new global::Avalonia.Data.Binding("[super_afterglow_options]") { Source = LocalizationManager.Instance });
        if (Application.Current?.TryFindResource("TextLightBrush", out var light) == true && light is IBrush lb) title.Foreground = lb;
        var header = new Button
        {
            Name = "BtnAfterglowOptionsHeader",
            Cursor = new Cursor(StandardCursorType.Hand),
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0, 4),
            Template = new FuncControlTemplate<Button>((b, _) => new Border
            {
                Background = Brushes.Transparent, Padding = new Thickness(0, 4),
                Child = new global::Avalonia.Controls.Presenters.ContentPresenter { [!global::Avalonia.Controls.Presenters.ContentPresenter.ContentProperty] = b[!ContentControl.ContentProperty] },
            }),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { chevron, title } },
        };
        global::Avalonia.Automation.AutomationProperties.SetAutomationId(header, "AfterglowOptionsHeader");
        header.Click += (_, _) => SetOpen(!IsOpen);

        _body = new StackPanel { Name = "AfterglowOptionsBody", IsVisible = false, Margin = new Thickness(0, 2, 0, 4) };
        Grid.SetIsSharedSizeScope(_body, true);

        _frequency = Slider(AfterglowOptions.FrequencyMin, AfterglowOptions.FrequencyMax, 1, AfterglowOptions.FrequencyDefault);
        _count = Slider(AfterglowOptions.CountMin, AfterglowOptions.CountMax, 1, AfterglowOptions.CountDefault);
        _size = Slider(AfterglowOptions.SizeMin, AfterglowOptions.SizeMax, 1, AfterglowOptions.SizeDefault);
        _duration = Slider(AfterglowOptions.DurationMin, AfterglowOptions.DurationMax, 1, AfterglowOptions.DurationDefault);
        _opacity = Slider(AfterglowOptions.OpacityMin, AfterglowOptions.OpacityMax, 5, AfterglowOptions.OpacityDefault);
        _tilt = Slider(AfterglowOptions.TiltSliderMin, AfterglowOptions.TiltSliderMax, 1, AfterglowOptions.TiltSliderDefault);

        _lblFrequency = Row("super_afterglow_frequency", EmblemKind.Often, null, _frequency, out _txtFrequency);
        _lblCount = Row("super_afterglow_count", EmblemKind.Many, EmblemSubject.Word, _count, out _txtCount);
        Row("super_afterglow_size", EmblemKind.Big, null, _size, out _txtSize);
        Row("super_afterglow_duration", EmblemKind.Long, null, _duration, out _txtDuration);
        Row("super_afterglow_opacity", EmblemKind.Clear, null, _opacity, out _txtOpacity);
        Row("super_afterglow_tilt", EmblemKind.Colour, null, _tilt, out _txtTilt);

        // The dose of this box: a running session holds it, as it holds the V2 rows above (ccp-bugs #2025).
        // The two glow colours and their Reset are looks and stay the player's.
        foreach (var dose in new[] { _frequency, _count, _size, _duration, _opacity, _tilt })
            ConditioningControlPanel.Avalonia.Views.Features.SessionLock.SetOwned(dose, true);

        _frequency.ValueChanged += (_, e) => { var v = (int)e.NewValue; _txtFrequency.Text = v.ToString(); LabelValues(); Write(s => s.AfterglowFrequency = v); };
        _count.ValueChanged += (_, e) => { var v = (int)e.NewValue; _txtCount.Text = v.ToString(); LabelValues(); Write(s => s.AfterglowCount = v); };
        _size.ValueChanged += (_, e) => { var v = (int)e.NewValue; _txtSize.Text = v.ToString(); Write(s => s.AfterglowSize = v); };
        _duration.ValueChanged += (_, _) => { _txtDuration.Text = ((int)_duration.Value).ToString(); Write(s => s.AfterglowDuration = (int)_duration.Value); };
        _opacity.ValueChanged += (_, _) => { _txtOpacity.Text = ((int)_opacity.Value) + "%"; Write(s => s.AfterglowOpacity = (int)_opacity.Value); };
        _tilt.ValueChanged += (_, _) => { _txtTilt.Text = ((int)_tilt.Value).ToString(); Write(s => s.AfterglowTilt = (int)_tilt.Value); };

        // Colours: two swatch buttons (the app's own colour dialog), a live preview of the pair and Reset.
        _swatchA = Swatch("#FF5FB0");
        _swatchB = Swatch("#5FFFD0");
        var btnA = ColourButton("AfterglowColorA", _swatchA, "super_afterglow_color_1", new Thickness(0, 0, 6, 4));
        var btnB = ColourButton("AfterglowColorB", _swatchB, "super_afterglow_color_2", new Thickness(0, 0, 10, 4));
        btnA.Click += async (_, _) => await PickColour(s => s.AfterglowColorA, (s, v) => s.AfterglowColorA = v, AfterglowOptions.ColorADefault);
        btnB.Click += async (_, _) => await PickColour(s => s.AfterglowColorB, (s, v) => s.AfterglowColorB = v, AfterglowOptions.ColorBDefault);
        _preview = new Border
        {
            Width = 64, Height = 22, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 10, 4),
            BorderBrush = new SolidColorBrush(Color.Parse("#33FFFFFF")), BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center, Name = "AfterglowColorPreview",
        };
        var reset = new Button { Name = "BtnResetAfterglowColors", Margin = new Thickness(0, 0, 0, 4), VerticalAlignment = VerticalAlignment.Center };
        reset.Bind(ContentControl.ContentProperty, new global::Avalonia.Data.Binding("[btn_reset]") { Source = LocalizationManager.Instance });
        WearSmallPink(reset);
        reset.Click += (_, _) => ResetColours();
        var colours = new WrapPanel { Margin = new Thickness(0, 6, 0, 0), Children = { btnA, btnB, _preview, reset } };
        colours.Bind(ToolTip.TipProperty, new global::Avalonia.Data.Binding("[super_afterglow_colors_tip]") { Source = LocalizationManager.Instance });
        _body.Children.Add(colours);

        Child = new StackPanel { Children = { header, _body } };
        _loading = false;
        UpdateSwatches();
    }

    /// <summary>True while the body is open.</summary>
    public bool IsOpen => _body.IsVisible;

    /// <summary>Open or close the body (the header click does this).</summary>
    public void SetOpen(bool open)
    {
        _body.IsVisible = open;
        _chevronTurn.Angle = open ? 90 : 0;
        if (open) LoadValues();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // WPF Loaded: subscribe, show or hide, load.
        SuperAccess.Changed += OnSuperChanged;
        RefreshVisibility();
        LoadValues();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        SuperAccess.Changed -= OnSuperChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnSuperChanged(SuperEffect effect)
    {
        if (effect != SuperEffect.Afterglow) return;
        if (Dispatcher.UIThread.CheckAccess()) RefreshVisibility();
        else Dispatcher.UIThread.Post(RefreshVisibility);
    }

    /// <summary>WPF :52-56: visible while switched on or unlocked; the same gate the strip draws.</summary>
    public void RefreshVisibility()
    {
        bool show;
        try { show = SuperAccess.IsSwitchedOn(SuperEffect.Afterglow) || SuperAccess.IsUnlocked(SuperEffect.Afterglow); }
        catch { show = false; }
        IsVisible = show;
    }

    private void LoadValues()
    {
        var s = CoreSettings.HasProvider ? CoreSettings.Current : null;
        _loading = true;
        try
        {
            _frequency.Value = s?.AfterglowFrequency ?? AfterglowOptions.FrequencyDefault;
            _count.Value = s?.AfterglowCount ?? AfterglowOptions.CountDefault;
            _size.Value = s?.AfterglowSize ?? AfterglowOptions.SizeDefault;
            _duration.Value = s?.AfterglowDuration ?? AfterglowOptions.DurationDefault;
            _opacity.Value = s?.AfterglowOpacity ?? AfterglowOptions.OpacityDefault;
            _tilt.Value = s?.AfterglowTilt ?? AfterglowOptions.TiltSliderDefault;
            _txtTilt.Text = ((int)_tilt.Value).ToString();
            _txtDuration.Text = ((int)_duration.Value).ToString();
            _txtOpacity.Text = ((int)_opacity.Value) + "%";
            _txtFrequency.Text = ((int)_frequency.Value).ToString();
            _txtCount.Text = ((int)_count.Value).ToString();
            _txtSize.Text = ((int)_size.Value).ToString();
            LabelValues();
        }
        finally { _loading = false; }
        UpdateSwatches();
    }

    /// <summary>The emblem stacks read their slider: Frequency as Value / Maximum (RowFraction), How many raw.</summary>
    private void LabelValues()
    {
        _lblFrequency.Value = RowFraction.Instance.Fraction(new object?[] { _frequency.Value, _frequency.Maximum });
        _lblCount.Value = _count.Value;
    }

    private void Write(Action<AppSettings> set)
    {
        if (_loading || !CoreSettings.HasProvider) return;
        set(CoreSettings.Current);
        CoreSettings.Save();
    }

    /// <summary>WPF PickColour: the app's colour dialog (ColorPickerDialog on this head), seeded with the stored colour.</summary>
    private async Task PickColour(Func<AppSettings, string> get, Action<AppSettings, string> set, string fallback)
    {
        if (!CoreSettings.HasProvider || TopLevel.GetTopLevel(this) is not Window owner) return;
        var s = CoreSettings.Current;
        var (r, g, b) = AfterglowOptions.ParseColor(get(s), fallback);
        var picked = await ConditioningControlPanel.Avalonia.Views.Dialogs.ColorPickerDialog.PickAsync(owner, Color.FromRgb(r, g, b));
        if (picked is not { } c) return;
        set(s, $"#{c.R:X2}{c.G:X2}{c.B:X2}");
        CoreSettings.Save();
        UpdateSwatches();
    }

    /// <summary>WPF BtnResetColors_Click.</summary>
    internal void ResetColours()
    {
        if (!CoreSettings.HasProvider) return;
        var s = CoreSettings.Current;
        s.AfterglowColorA = AfterglowOptions.ColorADefault;
        s.AfterglowColorB = AfterglowOptions.ColorBDefault;
        CoreSettings.Save();
        UpdateSwatches();
    }

    private void UpdateSwatches()
    {
        var s = CoreSettings.HasProvider ? CoreSettings.Current : null;
        var a = ToColor(AfterglowOptions.ParseColor(s?.AfterglowColorA, AfterglowOptions.ColorADefault));
        var b = ToColor(AfterglowOptions.ParseColor(s?.AfterglowColorB, AfterglowOptions.ColorBDefault));
        _swatchA.Background = new SolidColorBrush(a);
        _swatchB.Background = new SolidColorBrush(b);
        _preview.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops = { new GradientStop(a, 0.2), new GradientStop(b, 0.8) },
        };
    }

    private static Color ToColor((byte R, byte G, byte B) c) => Color.FromRgb(c.R, c.G, c.B);

    private static Slider Slider(double min, double max, double tick, double value) => new()
    {
        Minimum = min, Maximum = max, Value = value, IsSnapToTickEnabled = true, TickFrequency = tick,
        SmallChange = tick, LargeChange = tick, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0),
    };

    /// <summary>One WPF option row: label (min 110, shared "RowLabel") | slider | value (min 40), tooltip <c>key_tip</c>.</summary>
    private RowLabel Row(string key, EmblemKind emblem, EmblemSubject? subject, Slider slider, out RowValue value)
    {
        var row = new Grid { Tag = key, Background = Brushes.Transparent };
        if (Application.Current?.TryFindResource("OptionRow", out var theme) == true && theme is ControlTheme ct) row.Theme = ct;
        row.MinHeight = RowFonts.RowMinHeight;
        row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto) { MinWidth = 110, SharedSizeGroup = "RowLabel" });
        row.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
        row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto) { MinWidth = 40 });
        var label = new RowLabel { Emblem = emblem };
        if (subject is { } sub) label.Subject = sub;
        label.Bind(RowLabel.TextProperty, new global::Avalonia.Data.Binding($"[{key}]") { Source = LocalizationManager.Instance });
        row.Bind(ToolTip.TipProperty, new global::Avalonia.Data.Binding($"[{key}_tip]") { Source = LocalizationManager.Instance });
        value = new RowValue();
        Grid.SetColumn(slider, 1);
        Grid.SetColumn(value, 2);
        row.Children.Add(label);
        row.Children.Add(slider);
        row.Children.Add(value);
        _body.Children.Add(row);
        return label;
    }

    private static Border Swatch(string hex) => new()
    {
        Width = 14, Height = 14, CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(Color.Parse(hex)),
        BorderBrush = new SolidColorBrush(Color.Parse("#66FFFFFF")), BorderThickness = new Thickness(1),
        Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
    };

    private static Button ColourButton(string automationId, Border swatch, string key, Thickness margin)
    {
        var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        text.Bind(TextBlock.TextProperty, new global::Avalonia.Data.Binding($"[{key}]") { Source = LocalizationManager.Instance });
        var b = new Button { Name = "Btn" + automationId, Margin = margin, Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { swatch, text } } };
        global::Avalonia.Automation.AutomationProperties.SetAutomationId(b, automationId);
        WearSmallPink(b);
        return b;
    }

    private static void WearSmallPink(Button b)
    {
        if (Application.Current?.TryFindResource("SmallPinkButton", out var theme) == true && theme is ControlTheme ct) b.Theme = ct;
    }
}
