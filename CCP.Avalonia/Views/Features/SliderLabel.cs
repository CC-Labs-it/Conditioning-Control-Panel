using System;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace ConditioningControlPanel.Avalonia.Views.Features
{
    /// <summary>
    /// The one view-side thing every feature panel's slider handler does: repaint the value beside it. The
    /// settings write that WPF's handlers do in the same breath stays with each caller (each adds its own
    /// ValueChanged that writes CoreSettings.Current and saves), so this is only the repaint half.
    /// </summary>
    internal static class SliderLabel
    {
        public static Slider Wire(Control host, string slider, string label, Func<double, string> format)
        {
            var s = host.FindControl<Slider>(slider)!;
            // Every caller's value is a Readable Rows RowValue (7.4), as on WPF; a plain TextBlock is still painted
            // so a page that labels a slider with one keeps working.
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
