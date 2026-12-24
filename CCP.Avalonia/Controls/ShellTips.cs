using System.Linq;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Views.Windows;

namespace ConditioningControlPanel.Avalonia.Controls;

/// <summary>
/// Hover lines in the main window are drawn inside that window. Avalonia gives every one a Windows window of its own, and
/// making, showing and closing it took 40 to 100 ms on the thread that moves the mouse: running the pointer over Home
/// stuttered at each tile (2026-12-24). A native browser lies over whatever the window itself draws, so while one is on
/// screen the lines keep a window of their own, as they do in every other, smaller window.
/// </summary>
internal static class ShellTips
{
    private static bool _hooked;

    internal static void Hook()
    {
        if (_hooked) return;
        _hooked = true;
        // Drawn in the window a line would catch the pointer it slid under, close, and open again.
        Control.LoadedEvent.AddClassHandler<ToolTip>((tip, _) => { if (TopLevel.GetTopLevel(tip) is MainShellWindow) tip.IsHitTestVisible = false; });
        ToolTip.ToolTipOpeningEvent.AddClassHandler<Control>((control, _) => ToolTip.SetShouldUseOverlayLayer(control, Inside(control)));
    }

    internal static bool Inside(Control control) =>
        TopLevel.GetTopLevel(control) is MainShellWindow { Bounds.Height: >= 600 } shell   // a low window has no room for a tall one
        && !shell.GetVisualDescendants().OfType<NativeControlHost>().Any(view => view.IsEffectivelyVisible);
}
