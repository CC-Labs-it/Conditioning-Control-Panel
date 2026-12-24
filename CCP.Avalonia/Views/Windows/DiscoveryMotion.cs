using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Services.Safety;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

/// <summary>Whether the tutorials may move: the panel's own motion switch, and never with Gentle Visuals on.</summary>
internal static class DiscoveryMotion
{
    internal static bool Allowed => AmbientFxCanvas.Env.AllowAmbientLoops && !GentleVisuals.On;
}
