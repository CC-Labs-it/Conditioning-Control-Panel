namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// WPF App.CompositorEnabled (App.xaml.cs:1140-1141): the "Unified overlay renderer" switch in Settings &gt;
/// Performance. On WPF the compositor engine always exists, so the effective decision is the setting alone. This
/// is the one gate the effects WPF draws only on the compositor are meant to ask: the Flicker Deck asks it now,
/// Brain Drain and Undertow move onto it next, and Steam, Froth and the Afterglow line still read the setting
/// inline. A new compositor-only effect asks this, never a per-feature copy that can drift.
/// </summary>
internal static class UnifiedRenderer
{
    /// <summary>True while effects go to the shared overlay host (WPF UsesLayer / UseCompositor).</summary>
    internal static bool On => CoreSettings.Current.UnifiedOverlayHost;
}
