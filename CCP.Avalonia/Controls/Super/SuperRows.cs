using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls.Rows;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Super;

namespace ConditioningControlPanel.Avalonia.Controls.Super;

/// <summary>
/// WPF Controls/SuperRows: how a gold box's option rows show (owner rule: what Basic buys stays
/// visible, locked). Lit: live. Free account: shown faded, no input. Unlocked but switched off:
/// folded away. One head-only addition (owner call 2026-11-25): an effect this head does not host
/// (see <see cref="SuperBox.HostedOnThisHead"/>: Undertow on a Linux desktop that gives Brain Drain no frames to cut)
/// keeps its rows folded while its box says "coming soon", so nobody tunes an effect that cannot
/// draw here.
/// </summary>
public static class SuperRows
{
    public const double LockedOpacity = 0.45;

    public static void Apply(Control rows, SuperEffect effect)
    {
        bool lit = false, unlocked = true;
        bool hosted = SuperBox.HostedOnThisHead.Contains(effect);
        try
        {
            lit = hosted && SuperAccess.IsSelected(effect);
            unlocked = SuperAccess.IsUnlocked(effect);
        }
        catch { /* a row must never take the page down */ }
        rows.IsVisible = hosted && (lit || !unlocked);
        rows.Opacity = lit ? 1 : LockedOpacity;
        rows.IsHitTestVisible = lit;
        KeyboardNavigation.SetTabNavigation(rows, lit ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.None);
    }
}

/// <summary>
/// The option rows inside one gold box, built in code from the Core <c>*Options</c> clamps (the
/// twin of the WPF XAML rows). Each row reads its value back from the settings on every refresh,
/// so a clamp shows at once; titles and tips re-read on a language change. The rows listen only
/// while attached, and <see cref="SuperRows.Apply"/> runs on every refresh.
/// <para>Readable Rows (WPF 7.4.5): every row is an <c>OptionRow</c> grid with a <see cref="RowLabel"/>
/// (emblem from <see cref="SuperRowLooks"/>, off = grey) and, for a slider, a <see cref="RowValue"/>
/// in the box's gold hue (<c>rows:RowHue.Hue="#FFE08A"</c> on the rows panel, as every WPF gold box
/// sets it). Slider rows share the page's label column (<c>SharedSizeGroup="RowLabel"</c>).</para>
/// </summary>
public sealed class SuperOptionRows : StackPanel
{
    /// <summary>The gold box hue every WPF Super rows panel sets (<c>rows:RowHue.Hue="#FFE08A"</c>).</summary>
    public static readonly Color GoldHue = Color.Parse("#FFE08A");

    public SuperEffect Kind { get; }

    /// <summary>The slider's side margin. 14 in six WPF gold boxes; the Brain Drain page and the
    /// Bouncing Text page give their Undertow and Scrawl sliders the page's own 10
    /// (BrainDrainFeatureControl.xaml:417-441, BouncingTextFeatureControl.xaml Scrawl rows).</summary>
    public double SliderSide { get; init; } = 14;
    /// <summary>Roomy pages: the rows are <see cref="RowCell"/>s in two columns, the control beside or under its name.</summary>
    public bool Cells { get; init; }
    private RowColumns? _columns;
    private readonly List<Action> _refresh = new();
    private readonly List<(Action<Action> Add, Action<Action> Remove)> _sources = new();
    private Action? _onSource;
    private bool _loading;

    /// <summary>One more signal that re-reads these rows while they are on screen. WPF hooks the Whirlpool's
    /// spiral list to <c>DtrhLoomStore.Changed</c> (SpiralFeatureControl.Pool.cs PoolSpiralRow_Loaded), so a
    /// spiral the Loom just saved is in the list at once.</summary>
    public void RefreshOn(Action<Action> add, Action<Action> remove) => _sources.Add((add, remove));

    /// <summary>Runs after the rows re-read (a page dims a dependent row here).</summary>
    public event Action? Refreshed;
    internal event Action? SliderEdited;

    public SuperOptionRows(SuperEffect effect, string name)
    {
        Kind = effect;
        Name = name;
        IsVisible = false;
        RowHue.SetHue(this, GoldHue);
        Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.Parse("#33FFE08A")), Margin = new Thickness(0, 2, 0, 6) });
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        SuperAccess.Changed += OnAccessChanged;
        LocalizationManager.Instance.LanguageChanged += OnLanguageChanged;
        if (CoreSettings.Service is { } svc) svc.CurrentReplaced += OnReplaced;
        _onSource ??= () => Ui(Refresh);
        foreach (var (add, _) in _sources) add(_onSource);
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        SuperAccess.Changed -= OnAccessChanged;
        LocalizationManager.Instance.LanguageChanged -= OnLanguageChanged;
        if (CoreSettings.Service is { } svc) svc.CurrentReplaced -= OnReplaced;
        if (_onSource != null) foreach (var (_, remove) in _sources) remove(_onSource);
        base.OnDetachedFromVisualTree(e);
    }

    private void OnAccessChanged(SuperEffect effect) { if (effect == Kind) Ui(Refresh); }
    private void OnLanguageChanged(object? sender, EventArgs e) => Ui(Refresh);
    private void OnReplaced() => Ui(Refresh);

    private static void Ui(Action a)
    {
        if (Dispatcher.UIThread.CheckAccess()) a();
        else Dispatcher.UIThread.Post(a);
    }

    /// <summary>Show state, every value and every string, read again.</summary>
    public void Refresh()
    {
        SuperRows.Apply(this, Kind);
        _loading = true;
        try { foreach (var r in _refresh) r(); }
        catch { /* see SuperRows.Apply */ }
        finally { _loading = false; }
        Refreshed?.Invoke();
    }

    /// <summary>A "More options" fold under the rows (WPF feat:MoreFold); rows go in with <c>into</c>.</summary>
    public ConditioningControlPanel.Avalonia.Views.Features.MoreFold Fold(Func<AppSettings, bool> openWhen)
    {
        var fold = new ConditioningControlPanel.Avalonia.Views.Features.MoreFold();
        Children.Add(fold);
        // It opens on its own when a row inside is off its default and never closes itself.
        _refresh.Add(() => { if (openWhen(CoreSettings.Current)) fold.IsOpen = true; });
        return fold;
    }

    /// <summary>
    /// A titled group of switches laid out as two tidy columns of chips (WPF SpiralFeatureControl
    /// PoolDragsRow: an OptionRow with the title's RowLabel, then a two-column UniformGrid). Chips go
    /// in with <see cref="Chip"/>. Returns the chip grid.
    /// </summary>
    public UniformGrid ChipGroup(string key, Panel? into = null)
    {
        var group = new StackPanel { Background = Brushes.Transparent, Tag = key + "_group" };
        var head = new Grid { Tag = key, Background = Brushes.Transparent };
        WearOptionRow(head);
        var title = Label(key);
        head.Children.Add(title);
        var chips = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 6) };
        group.Children.Add(head);
        group.Children.Add(chips);
        _refresh.Add(() =>
        {
            title.Text = Loc.Get(key);
            ToolTip.SetTip(group, Loc.Get("tooltip_" + key));
        });
        (into ?? this).Children.Add(group);
        return chips;
    }

    /// <summary>One switch chip in a <see cref="ChipGroup"/>: its emblem label, then the toggle.</summary>
    public Grid Chip(string key, Func<AppSettings, bool> get, Action<AppSettings, bool> set, UniformGrid into)
    {
        var box = Switch();
        var chip = new Grid { Tag = key, Background = Brushes.Transparent, Margin = new Thickness(0, 4, 22, 4), ColumnDefinitions = new ColumnDefinitions("Auto,Auto") };
        var label = Label(key);
        label.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumn(box, 1);
        chip.Children.Add(label);
        chip.Children.Add(box);
        WireSwitch(box, get, set);
        _refresh.Add(() =>
        {
            label.Text = Loc.Get(key);
            label.IsOn = box.IsChecked == true;
            AutomationPropertiesName(box, label.Text ?? key);
        });
        into.Children.Add(chip);
        return chip;
    }

    /// <summary>A slider row; <paramref name="set"/> gets the raw value and clamps it in Core. <paramref name="owned"/>
    /// marks the slider as a dose a running session owns (WPF <c>feat:SessionLock.Owned="True"</c> on the same row).
    /// <paramref name="smooth"/>: a WPF slider with no <c>IsSnapToTickEnabled</c> (Deck reach, Steam, Whirlpool size, Lights
    /// Down, Undertow): the thumb drags smoothly and only the stored and shown value snaps; the thumb is set back to the
    /// stored value on the next load, never under the player's own drag. The arrow keys keep <paramref name="step"/>.</summary>
    public Grid Slider(string key, double min, double max, double step, Func<AppSettings, double> get,
        Action<AppSettings, double> set, Func<AppSettings, string> text, bool tip = true, Panel? into = null, double large = 0, bool owned = false,
        bool smooth = false)
    {
        var slider = new global::Avalonia.Controls.Slider
        {
            Minimum = min, Maximum = max, SmallChange = step, LargeChange = large > 0 ? large : step,
            TickFrequency = step, IsSnapToTickEnabled = !smooth, Margin = new Thickness(Cells ? 0 : SliderSide, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        var value = new RowValue { Inline = Cells };
        var look = SuperRowLooks.For(key);
        var row = Row(key, tip, slider, value, into, out var label);
        if (owned) SessionLock.SetOwned(slider, true);
        var dragging = false;
        slider.ValueChanged += (_, e) =>
        {
            if (_loading) return;
            var before = SliderEdited == null ? (double?)null : get(CoreSettings.Current);
            set(CoreSettings.Current, e.NewValue);
            CoreSettings.Save();
            dragging = smooth;
            try { Refresh(); }
            finally { dragging = false; }
            if (before.HasValue && get(CoreSettings.Current) != before.Value) SliderEdited?.Invoke();
        };
        _refresh.Add(() =>
        {
            var s = CoreSettings.Current;
            if (!dragging) slider.Value = get(s);
            value.Text = text(s);
            value.Unit = look?.UnitKey is { } unit ? Loc.Get(unit) : string.Empty;
            label.Value = (look?.Value ?? SuperRowValue.None) switch
            {
                SuperRowValue.Raw => slider.Value,
                SuperRowValue.Inverse => RowFraction.Inverse.Fraction(new object?[] { slider.Value, slider.Maximum, slider.Minimum }),
                _ => 0,
            };
        });
        return row;
    }

    /// <summary>An on/off row in the page's ToggleStyle; the label goes grey while it is off. <paramref name="owned"/> as for
    /// <see cref="Slider"/>.</summary>
    public Grid Toggle(string key, Func<AppSettings, bool> get, Action<AppSettings, bool> set, bool tip = true, Panel? into = null, bool owned = false)
    {
        var box = Switch();
        box.HorizontalAlignment = HorizontalAlignment.Right;
        var row = Row(key, tip, box, null, into, out var label);
        if (owned) SessionLock.SetOwned(box, true);
        if (!Cells) label.Margin = new Thickness(0, 0, 12, 0);   // a cell keeps its own gap
        WireSwitch(box, get, set);
        _refresh.Add(() => label.IsOn = box.IsChecked == true);
        return row;
    }

    /// <summary>A drop-down row (RowComboBoxStyle); items are rebuilt on every refresh (names follow the language).
    /// <paramref name="owned"/> as for <see cref="Slider"/>.</summary>
    public Grid Combo(string key, Func<IEnumerable<(string Label, string Tag)>> items, Func<AppSettings, string> get,
        Action<AppSettings, string> set, bool tip = true, Panel? into = null, bool owned = false)
    {
        var combo = new ComboBox { Width = 180, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        if (Application.Current?.TryFindResource("RowComboBoxStyle", out var theme) == true && theme is ControlTheme ct) combo.Theme = ct;
        var row = Row(key, tip, combo, null, into, out _);
        if (owned) SessionLock.SetOwned(combo, true);
        combo.SelectionChanged += (_, _) =>
        {
            if (_loading || combo.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
            set(CoreSettings.Current, tag);
            CoreSettings.Save();
            Refresh();
        };
        _refresh.Add(() =>
        {
            string current = get(CoreSettings.Current);
            combo.Items.Clear();
            // WPF PinkFilterFeatureControl.Creep.cs:57-64 and SpiralFeatureControl.Pool.cs:53-61 give every row a
            // local TextLight Foreground, which outranks the DarkComboBoxStyle row's TextSecondary at rest.
            var fg = Application.Current?.TryFindResource("TextLightBrush", out var b) == true ? b as IBrush : null;
            foreach (var (label, tag) in items())
            {
                var item = new ComboBoxItem { Content = label, Tag = tag };
                if (fg != null) item.Foreground = fg;
                combo.Items.Add(item);
                if (tag == current || combo.SelectedItem == null) combo.SelectedItem = item;
            }
        });
        return row;
    }

    private static CheckBox Switch()
    {
        var box = new CheckBox { VerticalAlignment = VerticalAlignment.Center };
        if (Application.Current?.TryFindResource("ToggleStyle", out var theme) == true && theme is ControlTheme ct) box.Theme = ct;
        return box;
    }

    private void WireSwitch(CheckBox box, Func<AppSettings, bool> get, Action<AppSettings, bool> set)
    {
        box.IsCheckedChanged += (_, _) =>
        {
            if (_loading) return;
            set(CoreSettings.Current, box.IsChecked == true);
            CoreSettings.Save();
            Refresh();
        };
        _refresh.Add(() => box.IsChecked = get(CoreSettings.Current));
    }

    /// <summary>The emblem label for <paramref name="key"/> (no emblem for a key WPF draws without one).</summary>
    private static RowLabel Label(string key)
    {
        var label = new RowLabel();
        if (SuperRowLooks.For(key) is { } look)
        {
            label.Emblem = look.Emblem;
            label.Subject = look.Subject;
        }
        return label;
    }

    /// <summary>The OptionRow theme (MinHeight 46) on a row grid, and the same floor set locally.</summary>
    private static void WearOptionRow(Grid row)
    {
        if (Application.Current?.TryFindResource("OptionRow", out var theme) == true && theme is ControlTheme ct) row.Theme = ct;
        row.MinHeight = RowFonts.RowMinHeight;   // the theme's own floor, also before the row is styled
    }

    /// <summary>
    /// One option row as WPF 7.4.5 writes it: a slider row is <c>Auto (min 120, shared "RowLabel") | * | Auto (min 56)</c>
    /// with the RowValue last; a switch or drop-down row is <c>* | Auto</c>.
    /// </summary>
    private Grid Row(string key, bool tip, Control input, RowValue? value, Panel? into, out RowLabel label)
    {
        var row = Cells ? new RowCell { Tag = key, Background = Brushes.Transparent } : new Grid { Tag = key, Background = Brushes.Transparent };
        WearOptionRow(row);
        if (Cells)
        {
            if (into == null && _columns == null) Children.Add(_columns = new RowColumns());
            into ??= _columns;
        }
        else if (value != null)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto) { MinWidth = 120, SharedSizeGroup = "RowLabel" });
            row.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto) { MinWidth = 56 });
        }
        else
        {
            row.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        }
        var title = Label(key);
        Grid.SetColumn(input, 1);
        row.Children.Add(title);
        row.Children.Add(input);
        if (value != null) { Grid.SetColumn(value, 2); row.Children.Add(value); }
        _refresh.Add(() =>
        {
            title.Text = Loc.Get(key);
            AutomationPropertiesName(input, title.Text ?? key);
            if (tip) ToolTip.SetTip(row, Loc.Get("tooltip_" + key));
        });
        (into ?? this).Children.Add(row);
        label = title;
        return row;
    }

    private static void AutomationPropertiesName(Control c, string name)
        => global::Avalonia.Automation.AutomationProperties.SetName(c, name);
}
