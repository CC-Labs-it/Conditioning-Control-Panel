using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;

namespace ConditioningControlPanel.Avalonia.Platform;

// The options panel and ring already own and dispose their dismissal listener.
// Only presses routed through a CCP window reach this handler, including windows
// opened later. Leave the event intact for the control under the pointer.
internal static class MacEmiDismiss
{
    internal static bool NativeSurface(string? descriptor, nint handle) =>
        handle != 0 && descriptor?.ToUpperInvariant() is "NSWINDOW" or "NSVIEW";

    internal static IDisposable? ForSurface(Window owner, Action<PixelPoint?, bool> press)
    {
        // A headless window has no native listener. Keep its existing polling
        // fallback, including suppression of the press that opened the menu.
        var surface = owner.TryGetPlatformHandle();
        return NativeSurface(surface?.HandleDescriptor, surface?.Handle ?? 0) ? Listen(press) : null;
    }

    internal static IDisposable Listen(Action<PixelPoint?, bool> press) =>
        InputElement.PointerPressedEvent.AddClassHandler<Window>((window, e) =>
        {
            if (!window.IsVisible || e.Pointer.Type != PointerType.Mouse) return;
            var point = e.GetCurrentPoint(window);
            if (point.Properties.PointerUpdateKind is not
                (PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.RightButtonPressed)) return;

            // Convert on the press, before the target handles it and can move.
            // The panel's existing callback posts the hot-rectangle check.
            var at = window.PointToScreen(point.Position);
            press(at, false);
        }, RoutingStrategies.Tunnel, true);
}
