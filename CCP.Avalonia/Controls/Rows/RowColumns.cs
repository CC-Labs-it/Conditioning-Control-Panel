using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using ConditioningControlPanel.Emblems;

namespace ConditioningControlPanel.Avalonia.Controls.Rows
{
    /// <summary>
    /// Roomy rows (owner 2026-12-24): options side by side in two columns, one column when the box is too
    /// narrow. Children fill left to right, then down, so reading order and tab order stay the written order.
    /// <c>rows:RowColumns.Wide="True"</c> on a child gives it the whole width. Hidden children take no place.
    /// </summary>
    public class RowColumns : Panel
    {
        /// <summary>The least width of one column; under two of these the options stack.</summary>
        public const double MinColumn = 224;
        public const double Gap = 18;

        public static readonly AttachedProperty<bool> WideProperty =
            AvaloniaProperty.RegisterAttached<RowColumns, Control, bool>("Wide");

        public static bool GetWide(AvaloniaObject d) => d.GetValue(WideProperty);
        public static void SetWide(AvaloniaObject d, bool value) => d.SetValue(WideProperty, value);

        static RowColumns() => AffectsParentMeasure<RowColumns>(WideProperty);

        /// <summary>Two columns when <paramref name="width"/> has room for both.</summary>
        public static int ColumnsFor(double width) => width >= 2 * MinColumn + Gap ? 2 : 1;

        protected override Size MeasureOverride(Size availableSize)
        {
            double width = double.IsInfinity(availableSize.Width) ? 2 * MinColumn + Gap : availableSize.Width;
            double height = Walk(width, (child, slot) => child.Measure(new Size(slot.Width, double.PositiveInfinity)));
            return new Size(width, height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            Walk(finalSize.Width, (child, slot) => child.Arrange(slot));
            return finalSize;
        }

        private double Walk(double width, Action<Control, Rect> place)
        {
            int columns = ColumnsFor(width);
            double one = columns == 2 ? (width - Gap) / 2 : width;
            double y = 0, line = 0;
            int at = 0;
            foreach (var child in Children)
            {
                if (!child.IsVisible) continue;
                bool wide = columns == 1 || GetWide(child);
                if (at == columns || (wide && at > 0)) { y += line; line = 0; at = 0; }
                double w = wide ? width : one;
                place(child, new Rect(at * (one + Gap), y, w, child.DesiredSize.Height));
                line = Math.Max(line, child.DesiredSize.Height);
                at = wide ? columns : at + 1;
            }
            return y + line;
        }
    }

    /// <summary>
    /// One option of a <see cref="RowColumns"/>: a <see cref="RowLabel"/>, its control and, for a slider, its
    /// <see cref="RowValue"/>. The control sits right beside the name, never at the far edge. A slider goes
    /// under its name and number. A picker drops under its name when the two do not fit on one line. A long
    /// name takes two lines, then smaller letters, and is never cut.
    /// <para>It stays a <see cref="Grid"/>, so pages and tests that look their row up as one still find it.</para>
    /// </summary>
    public class RowCell : Grid
    {
        /// <summary>The longest a slider gets: a short thick track reads better than a long thin one.</summary>
        public const double SliderWidth = 236;
        private const double Lead = 6, Beside = 12, MinLabel = 13, SmallLabel = 14;

        private static readonly IValueConverter NameOnly =
            new FuncValueConverter<string?, string?>(text => LeadingEmoji.Strip(text));

        private Rect _labelAt, _valueAt, _controlAt;

        /// <summary>A click on a switch's name flips the switch, as it did while the name was the switch's own content.
        /// It goes through the switch's own click, so its handlers run and a locked switch stays put.</summary>
        public RowCell() => AddHandler(TappedEvent, (_, e) =>
        {
            if (e.Handled || Parts() is not ({ } label, _, ToggleButton { IsEffectivelyEnabled: true, IsHitTestVisible: true } toggle)) return;
            if (e.Source is not Visual hit || (hit != label && !label.IsVisualAncestorOf(hit))) return;
            if (ControlAutomationPeer.CreatePeerForElement(toggle) is IToggleProvider click) { click.Toggle(); e.Handled = true; }
        });

        private (RowLabel? Label, RowValue? Value, Control? Control) Parts()
        {
            RowLabel? label = null; RowValue? value = null; Control? control = null;
            foreach (var child in Children)
            {
                if (child is RowLabel l) label = l;
                else if (child is RowValue v) value = v;
                else control ??= child;
            }
            return (label, value, control);
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            // The option's name is the control's name for a screen reader, unless the page gave it one.
            if (Parts() is ({ } label, _, { } control) && !control.IsSet(AutomationProperties.NameProperty))
                control.Bind(AutomationProperties.NameProperty, new Binding(nameof(RowLabel.Text)) { Source = label, Converter = NameOnly });
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var (label, value, control) = Parts();
            double width = double.IsInfinity(availableSize.Width) ? 2 * RowColumns.MinColumn : availableSize.Width;
            if (label == null || control == null) return base.MeasureOverride(availableSize);
            double indent = label.Emblem.HasValue ? RowFonts.EmblemSize + 10 : 0;
            if (control is Slider)
            {
                double block = Math.Min(width - indent, SliderWidth);
                double room = block;
                Size number = default;
                if (value != null)
                {
                    value.Measure(Size.Infinity);
                    // A long name beside a long unit: the unit goes under its number, which leaves the name more room.
                    bool inline = Name(label, indent, block - value.WidthWhen(inline: true) - 8);
                    if (value.Inline != inline) { value.Inline = inline; value.Measure(Size.Infinity); }
                    number = value.DesiredSize;
                    room -= number.Width + 8;
                }
                Name(label, indent, room);
                control.Measure(new Size(block, double.PositiveInfinity));
                double line = Math.Max(Math.Max(label.DesiredSize.Height, number.Height), RowFonts.EmblemSize);
                _labelAt = new Rect(0, Lead + (line - label.DesiredSize.Height) / 2, indent + room, label.DesiredSize.Height);
                _valueAt = new Rect(indent + block - number.Width, Lead + (line - number.Height) / 2, number.Width, number.Height);
                _controlAt = new Rect(indent, Lead + line - 3, block, control.DesiredSize.Height);
                return new Size(width, _controlAt.Bottom + 3);
            }

            control.Measure(new Size(width, double.PositiveInfinity));
            var part = control.DesiredSize;
            double name = width - indent - Beside - part.Width;
            bool fits = Name(label, indent, name);
            if (!fits && control is not ToggleButton)
            {
                Name(label, indent, width - indent);
                double line = Math.Max(label.DesiredSize.Height, RowFonts.EmblemSize);
                _labelAt = new Rect(0, Lead, label.DesiredSize.Width, line);
                _controlAt = new Rect(indent, Lead + line + 1, Math.Min(part.Width, width - indent), part.Height);
                return new Size(width, _controlAt.Bottom + 6);
            }
            double tall = Math.Max(RowFonts.RowMinHeight, Math.Max(label.DesiredSize.Height, part.Height) + 4);
            _labelAt = new Rect(0, (tall - label.DesiredSize.Height) / 2, label.DesiredSize.Width, label.DesiredSize.Height);
            _controlAt = new Rect(_labelAt.Right + Beside, (tall - part.Height) / 2, part.Width, part.Height);
            return new Size(width, tall);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var (label, value, control) = Parts();
            if (label == null || control == null) return base.ArrangeOverride(finalSize);
            label.Arrange(_labelAt);
            value?.Arrange(_valueAt);
            control.Arrange(_controlAt);
            return finalSize;
        }

        /// <summary>
        /// Measures the name in <paramref name="room"/> (its icon apart). It shrinks for a word wider than the
        /// room or a third line, never under 13. True when it then stands on two lines or fewer, words whole.
        /// </summary>
        private static bool Name(RowLabel label, double indent, double room)
        {
            var text = label.TextPart;
            room = Math.Max(room, 1);
            double word = RowComboFit.LongestWord(text) * RowFonts.LabelSize / text.FontSize;
            double size = word <= room ? RowFonts.LabelSize
                : Math.Max(MinLabel, Math.Floor(RowFonts.LabelSize * room / word * 2) / 2);
            bool Try(double at)
            {
                if (text.FontSize != at) text.FontSize = at;
                label.Measure(new Size(indent + room, double.PositiveInfinity));
                return text.DesiredSize.Height < 2.5 * 1.4 * at;
            }
            if (word * size / RowFonts.LabelSize > room + 0.5) { Try(size); return false; }
            if (Try(size) || (size > SmallLabel && Try(SmallLabel))) return true;
            Try(size);
            return false;
        }
    }

    /// <summary>
    /// Everything inside is drawn a quarter bigger: names, numbers, icons, switches, pickers, buttons. Sliders
    /// inside wear the short, thick <c>RoomySlider</c> (Theme/RoomyRows.axaml). A page adopts the look by
    /// wrapping its boxes in this and laying its options in a <see cref="RowColumns"/>.
    /// </summary>
    public class RoomyRows : LayoutTransformControl
    {
        public const double Bigger = 1.25;
        public RoomyRows() => LayoutTransform = new ScaleTransform(Bigger, Bigger);
    }

    /// <summary>
    /// The preview of a roomy page. Its child is laid out <see cref="DesignWidth"/> wide and as tall as the room it gets,
    /// then drawn at the real width, so icons and pictures keep their proportions while the desktop grows taller.
    /// </summary>
    public class RoomyPreview : Decorator
    {
        public const double DesignWidth = 576;
        private readonly ScaleTransform _scale = new();

        protected override Size MeasureOverride(Size availableSize)
        {
            double k = availableSize.Width / DesignWidth;
            if (Child != null) Child.Measure(k > 0 ? new Size(DesignWidth, availableSize.Height / k) : default);
            return default;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (Child == null) return finalSize;
            double k = finalSize.Width / DesignWidth;
            _scale.ScaleX = _scale.ScaleY = k;
            Child.RenderTransformOrigin = RelativePoint.TopLeft;
            Child.RenderTransform = _scale;
            Child.Arrange(k > 0 ? new Rect(0, 0, DesignWidth, finalSize.Height / k) : default);
            return finalSize;
        }
    }

    /// <summary>
    /// A Studio page in the roomy look: the options scroll on the left, the title card and a landscape preview
    /// stand still on the right. Under <see cref="PreviewFrom"/> the preview goes and the title sits on top
    /// (the pages' own 700 rule). Any other child, such as the session lock banner a running session inserts
    /// first, is a strip across the top. The page's host must not scroll it (the options do).
    /// </summary>
    public class RoomyPage : Panel
    {
        public enum Slot { Strip, Title, Preview, Options }

        /// <summary>Same rule as EffectPreview.HideBelowPageWidth.</summary>
        public const double PreviewFrom = 700;
        private const double Gap = 12, Side = 0.42, SideMost = 660;

        public static readonly AttachedProperty<Slot> PlaceProperty =
            AvaloniaProperty.RegisterAttached<RoomyPage, Control, Slot>("Place");

        public static Slot GetPlace(AvaloniaObject d) => d.GetValue(PlaceProperty);
        public static void SetPlace(AvaloniaObject d, Slot value) => d.SetValue(PlaceProperty, value);

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (Parent is UserControl page) page.ClipToBounds = false;   // the big button's glow falls past its edge
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double width = double.IsInfinity(availableSize.Width) ? 1100 : availableSize.Width;
            double tall = Walk(new Size(width, availableSize.Height), measure: true);
            return new Size(width, double.IsInfinity(availableSize.Height) ? tall : Math.Min(tall, availableSize.Height));
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            Walk(finalSize, measure: false);
            return finalSize;
        }

        /// <summary>The wheel over the still half scrolls the options too, as it did when the whole page moved.</summary>
        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            if (e.Handled) return;
            foreach (var child in Children)
                if (GetPlace(child) == Slot.Options && child is ScrollViewer options)
                {
                    var was = options.Offset;
                    options.Offset = was.WithY(was.Y - e.Delta.Y * 50);
                    e.Handled = options.Offset != was;
                }
        }

        /// <summary>Down to the end of the options: at most square, and never past the page while a third of its width is left.</summary>
        public static double PreviewHeight(double side, double room) =>
            double.IsInfinity(room) ? side * 9 / 16 : Math.Clamp(room, side / 3, side);

        private double Walk(Size size, bool measure)
        {
            bool wide = size.Width >= PreviewFrom;
            double side = wide ? Math.Min(SideMost, Math.Round(size.Width * Side)) : size.Width;
            double left = wide ? size.Width - side : 0, top = 0, end = 0;
            void Put(Control child, double x, double y, double w, double h)
            {
                if (measure) child.Measure(new Size(w, h)); else child.Arrange(new Rect(x, y, w, h));
                end = Math.Max(end, y + (double.IsInfinity(h) ? child.DesiredSize.Height : h));
            }
            // The strips and the title are as tall as they wish.
            double Tall(Control child, double x, double y, double w)
            {
                Put(child, x, y, w, measure ? double.PositiveInfinity : child.DesiredSize.Height);
                return child.DesiredSize.Height;
            }
            foreach (var child in Children)
                if (GetPlace(child) == Slot.Strip && child.IsVisible) top += Tall(child, 0, top, size.Width);
            double y = top;
            foreach (var child in Children)
                if (GetPlace(child) == Slot.Title && child.IsVisible) y += Tall(child, left, y, side) + 10;
            foreach (var child in Children)
                if (GetPlace(child) == Slot.Preview) Put(child, left, y, wide ? side : 0, wide ? PreviewHeight(side, size.Height - y) : 0);
            double from = wide ? top : y;
            foreach (var child in Children)
                if (GetPlace(child) == Slot.Options) Put(child, 0, from, wide ? left - Gap : size.Width, Math.Max(0, size.Height - from));
            return end;
        }
    }
}
