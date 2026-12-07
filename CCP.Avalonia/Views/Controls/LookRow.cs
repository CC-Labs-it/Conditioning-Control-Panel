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

namespace ConditioningControlPanel.Avalonia.Views.Controls;

/// <summary>
/// WPF Controls/LookRow.cs: a Studio "Look" row, the looks one effect can wear as chips. Owned chips wear on click,
/// the worn one pressed in with a tick. Code-only, talks only to <see cref="LookWardrobe"/>. This head lists the free
/// rows only (see LookWardrobe's shortcut), so there are no locked chips and no "More in the shop" door yet.
/// </summary>
public class LookRow : StackPanel
{
    public static readonly StyledProperty<string?> SlotProperty = AvaloniaProperty.Register<LookRow, string?>(nameof(Slot));

    /// <summary>The wardrobe slot: bubble.</summary>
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
}
