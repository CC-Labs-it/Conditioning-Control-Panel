using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using ConditioningControlPanel.Emblems;

namespace ConditioningControlPanel.Avalonia.Views.Controls.Companion.V2;

/// <summary>
/// A big button of the Companion page: a lit sign, a name and one short line. The look lives in
/// ConversationPage.axaml. <see cref="Lit"/> is the on state, <see cref="Locked"/> shows the tier sign.
/// </summary>
public sealed class SignButton : Button
{
    public static readonly StyledProperty<IconKind> KindProperty = AvaloniaProperty.Register<SignButton, IconKind>(nameof(Kind), IconKind.Chat);
    public static readonly StyledProperty<global::ConditioningControlPanel.Avalonia.Controls.IconBrand> BrandProperty =
        AvaloniaProperty.Register<SignButton, global::ConditioningControlPanel.Avalonia.Controls.IconBrand>(nameof(Brand));
    public static readonly StyledProperty<IBrush?> HueProperty = AvaloniaProperty.Register<SignButton, IBrush?>(nameof(Hue));
    public static readonly StyledProperty<string?> LabelProperty =
        AvaloniaProperty.Register<SignButton, string?>(nameof(Label), coerce: (_, text) => LeadingEmoji.Strip(text));
    public static readonly StyledProperty<string?> LineProperty = AvaloniaProperty.Register<SignButton, string?>(nameof(Line));
    public static readonly StyledProperty<bool> LitProperty = AvaloniaProperty.Register<SignButton, bool>(nameof(Lit));
    public static readonly StyledProperty<bool> LockedProperty = AvaloniaProperty.Register<SignButton, bool>(nameof(Locked));

    public IconKind Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public global::ConditioningControlPanel.Avalonia.Controls.IconBrand Brand { get => GetValue(BrandProperty); set => SetValue(BrandProperty, value); }
    public IBrush? Hue { get => GetValue(HueProperty); set => SetValue(HueProperty, value); }
    public string? Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public string? Line { get => GetValue(LineProperty); set => SetValue(LineProperty, value); }
    public bool Lit { get => GetValue(LitProperty); set => SetValue(LitProperty, value); }
    public bool Locked { get => GetValue(LockedProperty); set => SetValue(LockedProperty, value); }

    protected override Type StyleKeyOverride => typeof(SignButton);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LitProperty) PseudoClasses.Set(":lit", Lit);
        if (change.Property == LockedProperty) PseudoClasses.Set(":locked", Locked);
        if (change.Property == LabelProperty || change.Property == LineProperty)
        {
            PseudoClasses.Set(":line", !string.IsNullOrEmpty(Line));
            AutomationProperties.SetName(this, string.IsNullOrEmpty(Line) ? Label : $"{Label}, {Line}");
        }
    }
}
