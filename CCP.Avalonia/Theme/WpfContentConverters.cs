using Avalonia.Data.Converters;

namespace ConditioningControlPanel.Avalonia.Theme
{
    /// <summary>
    /// WPF's "Content is null" / "Content is empty string" template triggers (Inputs.xaml:262-267, the CheckBox's
    /// 8 px content gap) as one converter. <c>StringConverters.IsNotNullOrEmpty</c> cannot stand in: it returns
    /// UnsetValue for any non-string content (a Panel, a TextBlock), which logged a binding error per checkbox and
    /// left the binding unapplied.
    /// </summary>
    public static class WpfContentConverters
    {
        public static readonly IValueConverter HasContent =
            new FuncValueConverter<object?, bool>(c => c is not null && !(c is string s && s.Length == 0));
    }
}
