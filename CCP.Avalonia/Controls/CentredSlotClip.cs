using System;
using Avalonia;
using Avalonia.Controls;

namespace ConditioningControlPanel.Avalonia.Controls
{
    /// <summary>
    /// WPF layout clipping for one child that may be taller than its slot. WPF arranges an element whose
    /// desired height exceeds the slot at its full desired height, offsets it by the alignment
    /// (FrameworkElement.ComputeAlignmentOffset: Center keeps centring and overhangs both edges) and clips
    /// it to the slot (GetLayoutClip). Avalonia instead squeezes the child into the slot, so a StackPanel
    /// lays its rows on past its bottom edge and draws them over whatever sits below. This decorator
    /// does what WPF does: the child is measured unbounded in height, arranged at its desired height
    /// centred in the slot, and clipped to the slot. When the child fits, it is plainly centred.
    /// Put the WPF element's Margin on this decorator, since WPF clips to the slot less the margin.
    /// </summary>
    public sealed class CentredSlotClip : Decorator
    {
        public CentredSlotClip() => ClipToBounds = true;

        protected override Size MeasureOverride(Size availableSize)
        {
            if (Child is not { } child) return default;
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            var d = child.DesiredSize;
            return new Size(Math.Min(d.Width, availableSize.Width), Math.Min(d.Height, availableSize.Height));
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (Child is not { } child) return finalSize;
            // A child that fits gets the whole slot (its own alignment centres it); one that does not
            // keeps its full height and overhangs both edges equally.
            double h = Math.Max(child.DesiredSize.Height, finalSize.Height);
            child.Arrange(new Rect(0, (finalSize.Height - h) / 2, finalSize.Width, h));
            return finalSize;
        }
    }
}
