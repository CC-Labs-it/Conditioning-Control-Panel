using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia.Data.Converters;

namespace ConditioningControlPanel.Avalonia.Controls.Rows
{
    /// <summary>
    /// Readable Rows, the Avalonia twin of WPF <c>Controls/Rows/RowFraction.cs</c>: a slider's value as
    /// a 0..1 fraction of its Maximum, for the emblems that want one (Often's clock hand). XAML: a
    /// MultiBinding of the slider's Value then its Maximum, <c>Converter="{x:Static rows:RowFraction.Instance}"</c>.
    /// <see cref="Inverse"/> is for "every N seconds" / interval / cooldown sliders, where a bigger
    /// number means LESS often: a MultiBinding of Value, Maximum then Minimum, giving 1 at the
    /// Minimum (most often) and 0 at the Maximum.
    /// </summary>
    public sealed class RowFraction : IMultiValueConverter
    {
        public static readonly RowFraction Instance = new();

        /// <summary>The period form: 1 - (value - min) / (max - min). Min defaults to 0 when not bound.</summary>
        public static readonly RowFraction Inverse = new() { IsInverse = true };

        public bool IsInverse { get; private init; }

        public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
            => Fraction(values);

        /// <summary>The fraction for a list of bound values (value, max[, min]); 0 for anything unusable.</summary>
        public double Fraction(IList<object?> values)
        {
            if (values.Count < 2 || values[0] is not double v || values[1] is not double max || max <= 0) return 0.0;
            if (!IsInverse) return Math.Clamp(v / max, 0.0, 1.0);
            double min = values.Count > 2 && values[2] is double m ? m : 0.0;
            if (max <= min) return 0.0;
            return Math.Clamp(1.0 - (v - min) / (max - min), 0.0, 1.0);
        }
    }
}
