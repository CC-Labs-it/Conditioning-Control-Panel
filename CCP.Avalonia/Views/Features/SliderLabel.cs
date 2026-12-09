using System;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace ConditioningControlPanel.Avalonia.Views.Features
{
    /// <summary>
    /// The one view-side thing every feature panel's slider handler does: repaint the value
    /// (a RowValue, or a TextBlock) beside it. On WPF each handler also writes App.Settings; that half is not
    /// portable yet, so this is what remains of ~40 near-identical handlers across the panels.
    /// </summary>
    internal static class SliderLabel
    {
        public static Slider Wire(Control host, string slider, string label, Func<double, string> format)
        {
            var s = host.FindControl<Slider>(slider)!;
            // The value beside a slider is a Readable Rows RowValue (7.4) or, on pages not ported yet, a TextBlock.
            var t = host.FindControl<Control>(label)!;
            void Show(double v)
            {
                if (t is global::ConditioningControlPanel.Avalonia.Controls.Rows.RowValue rv) rv.Text = format(v);
                else if (t is TextBlock tb) tb.Text = format(v);
            }
            Show(s.Value);
            s.ValueChanged += (_, e) => Show(e.NewValue);
            return s;
        }
    }
}
