using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;

namespace ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;

// No defaults. The caller supplies every row, action and possible status in the current locale.
internal sealed record MacPermissionsText(
    string Heading, string Summary, string OpenSettings,
    IReadOnlyDictionary<MacAccess, (string Title, string Detail)> Rows,
    IReadOnlyDictionary<MacGrant, string> States);

internal sealed class MacPermissionsPanel : Border
{
    private const string Hue = "SectionHueDevicesBrush";
    private readonly Dictionary<MacGrant, string> _states = new();
    private readonly Dictionary<MacAccess, TextBlock> _status = new();
    private readonly List<(StackPanel Details, Button Action)> _actions = new();
    private readonly Func<MacAccess, MacGrant> _read;
    private Window? _owner;
    private bool _compact;

    // The full view render constructs every panel, including on Linux. Only
    // reflection can reach this sample. It cannot query or change a permission.
    private MacPermissionsPanel()
        : this(RenderSample(), access => access == MacAccess.Bluetooth ? MacGrant.Companion : MacGrant.Unknown,
            _ => false) { }

    private static MacPermissionsText RenderSample()
    {
        var rows = new Dictionary<MacAccess, (string, string)>();
        var states = new Dictionary<MacGrant, string>();
        foreach (var item in Enum.GetValues<MacAccess>()) rows.Add(item, (item.ToString(), "Sample"));
        foreach (var state in Enum.GetValues<MacGrant>()) states.Add(state, state.ToString());
        return new MacPermissionsText("Permissions", "Render sample", "Settings", rows, states);
    }

    internal MacPermissionsPanel(MacPermissionsText text)
        : this(text, MacPermissionStatus.Read, MacPermissionStatus.OpenSettings) { }

    internal MacPermissionsPanel(MacPermissionsText text, Func<MacAccess, MacGrant> read, Func<MacAccess, bool> openSettings)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(text.Rows);
        ArgumentNullException.ThrowIfNull(text.States);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(openSettings);
        ArgumentException.ThrowIfNullOrWhiteSpace(text.OpenSettings);
        _read = read;
        foreach (var grant in Enum.GetValues<MacGrant>())
        {
            text.States.TryGetValue(grant, out var label);
            ArgumentException.ThrowIfNullOrWhiteSpace(label);
            _states.Add(grant, label);
        }

        CornerRadius = new CornerRadius(12);
        BorderThickness = new Thickness(1);
        this[!BackgroundProperty] = new DynamicResourceExtension("ElevatedSurfaceBrush");
        this[!BorderBrushProperty] = new DynamicResourceExtension("SectionHueDevicesBorderBrush");
        var body = new StackPanel { Margin = new Thickness(18, 0) };
        Child = new Border
        {
            CornerRadius = new CornerRadius(11),
            [!BackgroundProperty] = new DynamicResourceExtension("SectionHueDevicesWashBrush"),
            Child = body
        };

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("52,*"), Margin = new Thickness(0, 18) };
        header.Children.Add(Emblem(IconKind.Shield, 40));
        var heading = Label(text.Heading, 22, FontWeight.SemiBold, Hue);
        if (Application.Current?.TryFindResource("SettingsCardTitle", out var resource) == true && resource is ControlTheme theme)
            heading.Theme = theme;
        var intro = new StackPanel { Spacing = 3, Children = { heading, Label(text.Summary, 14) } };
        Grid.SetColumn(intro, 1);
        header.Children.Add(intro);
        body.Children.Add(header);

        foreach (var access in Enum.GetValues<MacAccess>())
        {
            text.Rows.TryGetValue(access, out var words);
            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("44,*,Auto"),
                RowDefinitions = new RowDefinitions("Auto,Auto")
            };
            row.Children.Add(Emblem(Icon(access), 32));
            var status = Label(_states[MacGrant.Unknown], 12, FontWeight.SemiBold);
            status.Tag = access;
            _status.Add(access, status);

            var title = Label(words.Title, 16, FontWeight.Bold, "TextLightBrush");
            title.Margin = new Thickness(0, 0, 10, 4);
            var names = new WrapPanel { Orientation = Orientation.Horizontal };
            names.Children.Add(title);
            names.Children.Add(new Border
            {
                [!BackgroundProperty] = new DynamicResourceExtension("PanelBgBrush"),
                Padding = new Thickness(9, 3), CornerRadius = new CornerRadius(12),
                Margin = new Thickness(0, 0, 0, 4), Child = status
            });
            var details = new StackPanel { Children = { names, Label(words.Detail, 13) } };
            Grid.SetColumn(details, 1);
            row.Children.Add(details);

            if (access != MacAccess.Bluetooth)
            {
                var action = SettingsButton(text.OpenSettings, words.Title);
                action.Tag = access;
                action.Click += (_, _) => openSettings(access);
                Grid.SetColumn(action, 2);
                row.Children.Add(action);
                _actions.Add((details, action));
            }
            body.Children.Add(new Border
            {
                [!BorderBrushProperty] = new DynamicResourceExtension("GlassBorderBrush"),
                BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 14), Child = row
            });
        }
        SizeChanged += (_, e) => ArrangeActions(e.NewSize.Width < 600);
    }

    private void ArrangeActions(bool compact)
    {
        if (_compact == compact) return;
        _compact = compact;
        foreach (var (details, action) in _actions)
        {
            Grid.SetColumnSpan(details, compact ? 2 : 1);
            Grid.SetColumn(action, compact ? 1 : 2);
            Grid.SetRow(action, compact ? 1 : 0);
            action.Margin = compact ? new Thickness(0, 10, 0, 0) : new Thickness(16, 0, 0, 0);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _owner = TopLevel.GetTopLevel(this) as Window;
        if (_owner != null) _owner.Activated += OwnerActivated;
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_owner != null) _owner.Activated -= OwnerActivated;
        _owner = null;
        base.OnDetachedFromVisualTree(e);
    }

    internal void OwnerActivated(object? sender, EventArgs e)
    {
        if (_owner != null && ReferenceEquals(sender, _owner)) Refresh();
    }

    internal void Refresh()
    {
        foreach (var (access, status) in _status)
        {
            var grant = _read(access);
            if (!_states.ContainsKey(grant)) grant = MacGrant.Unknown;
            status.Text = _states[grant];
            var key = grant switch
            {
                MacGrant.Granted => IconBrushes.Success,
                MacGrant.Denied => IconBrushes.Danger,
                MacGrant.Restricted => IconBrushes.Warn,
                MacGrant.Companion => Hue,
                _ => "TextSecondaryBrush"
            };
            if (this.TryFindResource(key, out var resource) && resource is IBrush ink) status.Foreground = ink;
        }
    }

    private static IconKind Icon(MacAccess access) => access switch
    {
        MacAccess.InputMonitoring => IconKind.Keyboard,
        MacAccess.ScreenCapture => IconKind.Desktop,
        MacAccess.Microphone => IconKind.Mic,
        MacAccess.Camera => IconKind.Camera,
        MacAccess.Bluetooth => IconKind.Phone,
        MacAccess.LocalNetwork => IconKind.Globe,
        _ => throw new ArgumentOutOfRangeException(nameof(access))
    };

    private static Border Emblem(IconKind icon, int side) => new()
    {
        Width = side, Height = side, CornerRadius = new CornerRadius(10),
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        [!BackgroundProperty] = new DynamicResourceExtension("PanelBgBrush"),
        Child = IconGlyph.Of(icon, brush: Hue, size: side * 0.57)
    };

    private static TextBlock Label(string text, double size, FontWeight? weight = null, string ink = "TextSecondaryBrush")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        return new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size, FontWeight = weight ?? FontWeight.Normal,
            [!TextBlock.ForegroundProperty] = new DynamicResourceExtension(ink)
        };
    }

    private static Button SettingsButton(string caption, string title)
    {
        var face = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        face.Children.Add(Label(caption, 12, FontWeight.SemiBold, "TextLightBrush"));
        var arrow = IconGlyph.Of(IconKind.Open, brush: Hue, size: 15);
        arrow.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(arrow, 1);
        face.Children.Add(arrow);
        var button = new Button
        {
            Content = face, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 0, 0, 0), Padding = new Thickness(12, 8), MaxWidth = 196,
            CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
            [!Button.BackgroundProperty] = new DynamicResourceExtension("PanelBgBrush"),
            [!Button.BorderBrushProperty] = new DynamicResourceExtension("SectionHueDevicesBorderBrush")
        };
        AutomationProperties.SetName(button, $"{title} {caption}");
        return button;
    }
}
