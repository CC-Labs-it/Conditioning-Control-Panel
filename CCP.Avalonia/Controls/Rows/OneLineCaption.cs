using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace ConditioningControlPanel.Avalonia.Controls.Rows
{
    /// <summary>Keeps a row's name on one line: the label steps down from its own size until it fits. A name
    /// that is still too long wraps, at the largest size that breaks no word.</summary>
    internal sealed class OneLineCaption : Decorator
    {
        /// <summary>The smallest one-line size, the size a wrapped name takes, and the floor for one very long word.</summary>
        internal const double SmallestLine = 13, WrappedSize = 14, SmallestWord = 11;
        private readonly TextBlock _label;
        private readonly double _full;

        internal OneLineCaption(TextBlock label)
        {
            _label = label;
            _full = label.FontSize;
            Child = label;
            label.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBlock.TextProperty || e.Property == MarginProperty) InvalidateMeasure();
            };
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double room = availableSize.Width - _label.Margin.Left - _label.Margin.Right;
            if (!string.IsNullOrEmpty(_label.Text) && !double.IsInfinity(room) && room > 0) _label.FontSize = Fit(_label.Text, room);
            return base.MeasureOverride(availableSize);
        }

        private double Fit(string text, double room)
        {
            double line = _full * room / Width(text);
            if (line >= _full) return _full;
            line = Math.Floor(line * 2) / 2;
            if (line >= SmallestLine) return line;
            double word = 0;
            foreach (var part in text.Split(' ', '-')) word = Math.Max(word, Width(part + "-"));
            return Math.Clamp(Math.Floor(_full * room / word * 2) / 2, SmallestWord, WrappedSize);
        }

        /// <summary>The text's width at the label's full size, with a pixel spare for layout rounding.</summary>
        private double Width(string text) => 1 + new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(_label.FontFamily, _label.FontStyle, _label.FontWeight, _label.FontStretch), _full, Brushes.White).WidthIncludingTrailingWhitespace;
    }
}
