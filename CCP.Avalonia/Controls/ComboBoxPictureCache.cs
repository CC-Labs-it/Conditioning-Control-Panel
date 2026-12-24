using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;

namespace ConditioningControlPanel.Avalonia.Controls
{
    /// <summary>
    /// Keeps a drop-down's closed box from filling the memory. When the chosen item is a control and not plain text,
    /// Avalonia shows it as a Rectangle filled with a VisualBrush, and Skia records that brush as a new picture on every
    /// draw: under anything that moves (snow, a preview) that is one new GPU texture a frame which is never used again,
    /// tens of MB a second in the graphics driver's upload memory (seen 2026-12-24 on Studio, Flash Images: 34 GB in two hours).
    /// A cached layer paints the brush once and again only when the item changes. It follows the screen's scale.
    /// </summary>
    internal static class ComboBoxPictureCache
    {
        private static bool _hooked;

        /// <summary>Once per app; every ComboBox after it is covered.</summary>
        internal static void Hook()
        {
            if (_hooked) return;
            _hooked = true;
            ComboBox.SelectionBoxItemProperty.Changed.AddClassHandler<ComboBox>((_, e) => Keep(e.NewValue));
        }

        internal static void Keep(object? selectionBoxItem)
        {
            if (selectionBoxItem is Rectangle { Fill: VisualBrush, CacheMode: null } box) box.CacheMode = new BitmapCache();
        }
    }
}
