using System;
using System.Collections.Specialized;
using System.Globalization;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ConditioningControlPanel.Localization;

namespace ConditioningControlPanel.Avalonia.Controls.Rows
{
    /// <summary>
    /// Readable Rows (7.4 review, wave 6), the Avalonia twin of WPF <c>Controls/Rows/RowComboFit.cs</c>:
    /// a combo on a rows-look row shows its longest value whole. <c>RowComboBoxStyle</c> draws values in
    /// 14 Bold Nunito, so one rule instead of hand widths:
    /// <list type="bullet">
    /// <item>The box grows (MinWidth, which beats a fixed Width) to its widest item, measured in its own
    /// face, whatever filled the items (XAML, code, monitor or device lists) and in whatever language.</item>
    /// <item>It never takes more than <see cref="RowShare"/> of its row (nor <see cref="HardCap"/>), so the
    /// label column keeps its room; the authored MinWidth stays the floor.</item>
    /// <item>Only past that cap the value ends in an ellipsis and the box's tool tip carries the whole
    /// value above the box's own tip.</item>
    /// </list>
    /// A box that stretches across its column (device pickers) is never widened; it only trims.
    /// <para>Avalonia: the attached <c>rows:RowComboFit.Fit</c> is set by the <c>RowComboBoxStyle</c>
    /// theme (a ControlTheme setter), as WPF's style does. The tip uses <c>ToolTip.Tip</c>.</para>
    /// </summary>
    public static class RowComboFit
    {
        /// <summary>Presenter padding 8+2, arrow column 18, border 1+1 and one pixel of rounding (the
        /// RowComboBoxStyle chrome). <see cref="ChromeOf"/> reads the box's real chrome once templated.</summary>
        public const double Chrome = 8 + 2 + 18 + 2 + 1;

        /// <summary>Most of its row a box may take, so the label keeps at least the rest.</summary>
        public const double RowShare = 0.6;

        /// <summary>Most a box may take on any row.</summary>
        public const double HardCap = 360;

        public static readonly AttachedProperty<bool> FitProperty =
            AvaloniaProperty.RegisterAttached<ComboBox, bool>("Fit", typeof(RowComboFit));

        public static bool GetFit(AvaloniaObject d) => d.GetValue(FitProperty);
        public static void SetFit(AvaloniaObject d, bool value) => d.SetValue(FitProperty, value);

        private static readonly AttachedProperty<FitState?> StateProperty =
            AvaloniaProperty.RegisterAttached<ComboBox, FitState?>("FitState", typeof(RowComboFit));

        /// <summary>A list this long (the font pickers) keeps its widest-item width until its items, face
        /// or language change, so a resize does not re-measure hundreds of names.</summary>
        internal const int CacheFromItems = 40;

        static RowComboFit()
        {
            FitProperty.Changed.AddClassHandler<ComboBox>((c, e) => OnFitChanged(c, e.GetNewValue<bool>()));
        }

        private sealed class FitState
        {
            public ComboBox Box = null!;
            public double OriginalMinWidth;
            public Control? Row;
            public bool OwnTip;
            public object? AuthoredTip;           // the tip the box wore before ours (re-read on every pass)
            public bool Queued;
            public EventHandler? OnLanguage;
            public int ItemsVersion;
            public string? NeedKey;
            public double NeedValue;
        }

        private static void OnFitChanged(ComboBox c, bool on)
        {
            if (!on || c.GetValue(StateProperty) != null) return;
            var st = new FitState { Box = c, OriginalMinWidth = c.MinWidth };
            c.SetValue(StateProperty, st);
            c.Items.CollectionChanged += (_, _) => { st.ItemsVersion++; Queue(st); };
            c.SelectionChanged += (_, _) => Queue(st);
            c.SizeChanged += (_, _) => Apply(st);
            c.TemplateApplied += (_, _) => Queue(st);
            c.PropertyChanged += (_, e) =>
            {
                if (e.Property == ItemsControl.ItemsSourceProperty) { st.ItemsVersion++; Queue(st); }
                else if (e.Property == global::Avalonia.Controls.Primitives.TemplatedControl.FontSizeProperty || e.Property == global::Avalonia.Controls.Primitives.TemplatedControl.FontFamilyProperty
                         || e.Property == global::Avalonia.Controls.Primitives.TemplatedControl.FontWeightProperty) Queue(st);
            };
            c.Loaded += (_, _) =>
            {
                // The page re-reads its {loc:Str} item bindings on a language switch without touching
                // the item list, so the box re-measures then too. Subscribed while loaded only.
                if (st.OnLanguage == null)
                {
                    st.OnLanguage = (_, _) => Queue(st);
                    LocalizationManager.Instance.LanguageChanged += st.OnLanguage;
                }
                Apply(st);
            };
            c.Unloaded += (_, _) =>
            {
                if (st.OnLanguage != null) LocalizationManager.Instance.LanguageChanged -= st.OnLanguage;
                st.OnLanguage = null;
            };
            if (c.IsLoaded) Queue(st);
        }

        private static void Queue(FitState st)
        {
            if (st.Queued) return;
            st.Queued = true;
            Dispatcher.UIThread.Post(() =>
            {
                st.Queued = false;
                Apply(st);
            }, DispatcherPriority.Normal);
        }

        /// <summary>Re-measures now (tests, and every size change).</summary>
        public static void Refresh(ComboBox c)
        {
            if (c.GetValue(StateProperty) is { } st) Apply(st);
        }

        private static void Apply(FitState st)
        {
            var c = st.Box;
            try
            {
                if (!GetFit(c)) return;
                HookRow(st);
                double need = CachedNeed(st);
                bool stretches = double.IsNaN(c.Width) && c.HorizontalAlignment == HorizontalAlignment.Stretch;
                if (!stretches)
                {
                    double min = Math.Max(st.OriginalMinWidth, Math.Min(need, Cap(c)));
                    if (Math.Abs(c.MinWidth - min) > 0.5) c.MinWidth = min;
                }
                Trim(c);
                Tip(st);
            }
            catch (Exception ex) { Serilog.Log.Debug("RowComboFit: {E}", ex.Message); }
        }

        /// <summary>The row's width bounds the box, so a row that changes width re-measures it.</summary>
        private static void HookRow(FitState st)
        {
            var row = st.Box.GetVisualParent() as Control ?? st.Box.Parent as Control;
            if (ReferenceEquals(row, st.Row)) return;
            if (st.Row != null) st.Row.SizeChanged -= RowSizeChanged;
            st.Row = row;
            if (row != null) row.SizeChanged += RowSizeChanged;
        }

        private static void RowSizeChanged(object? sender, SizeChangedEventArgs e)
        {
            if (!e.WidthChanged || sender is not Panel p) return;
            foreach (var child in p.Children.OfType<ComboBox>())
                if (child.GetValue(StateProperty) is { } st && ReferenceEquals(st.Row, p)) Queue(st);
        }

        /// <summary>
        /// The widest the box may grow: <see cref="RowShare"/> of a Grid row it sits in (the label keeps
        /// the rest), and never past <see cref="HardCap"/>. A box in a StackPanel line only meets the hard cap.
        /// </summary>
        internal static double Cap(ComboBox c)
        {
            double cap = HardCap;
            if (c.GetVisualParent() is Grid g && g.Bounds.Width > 0)
            {
                double gw = g.Bounds.Width;
                cap = Math.Min(cap, gw * RowShare);
                // ...and never so wide that the rest of the row loses what it needs: a label in a star
                // column can wrap down to its longest word, one in an Auto column keeps its width, and
                // every other part of the row (a refresh button, a value) keeps its own.
                double others = c.Margin.Left + c.Margin.Right;
                bool measured = true;
                foreach (var child in g.Children)
                {
                    if (ReferenceEquals(child, c) || child is not Control fe || !fe.IsVisible) continue;
                    if (Grid.GetRow(fe) != Grid.GetRow(c)) continue;
                    double margins = fe.Margin.Left + fe.Margin.Right;
                    if (fe is RowLabel label && InStarColumn(g, label) && !string.IsNullOrEmpty(label.TextPart.Text))
                    {
                        var tb = label.TextPart;
                        if (tb.Bounds.Width <= 0) { measured = false; continue; }
                        others += label.Bounds.Width - tb.Bounds.Width + LongestWord(tb) + 2 + margins;
                    }
                    else others += fe.Bounds.Width + margins;
                }
                if (measured) cap = Math.Min(cap, gw - others);
            }
            return cap;
        }

        private static bool InStarColumn(Grid g, Control el)
        {
            int col = Grid.GetColumn(el);
            return col < g.ColumnDefinitions.Count ? g.ColumnDefinitions[col].Width.IsStar : g.ColumnDefinitions.Count == 0;
        }

        internal static double LongestWord(TextBlock tb)
        {
            double word = 0;
            var face = new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch);
            foreach (var w in (tb.Text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries))
                word = Math.Max(word, new FormattedText(w, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    face, tb.FontSize, Brushes.White).Width);
            return word;
        }

        private static double CachedNeed(FitState st)
        {
            var c = st.Box;
            if (c.ItemCount < CacheFromItems) return Need(c);
            string key = string.Join("|", st.ItemsVersion, c.ItemCount, c.FontFamily?.ToString(), c.FontStyle, c.FontWeight,
                c.FontStretch, c.FontSize.ToString(CultureInfo.InvariantCulture), LocalizationManager.Instance.CurrentLanguage);
            if (key != st.NeedKey)
            {
                st.NeedValue = Need(c);
                st.NeedKey = key;
            }
            return st.NeedValue;
        }

        /// <summary>The width the widest item needs, box chrome included.</summary>
        internal static double Need(ComboBox c)
        {
            double widest = 0;
            foreach (var item in c.Items) widest = Math.Max(widest, ItemWidth(c, item));
            return widest <= 0 ? 0 : Math.Ceiling(widest + ChromeOf(c));
        }

        /// <summary>The box's chrome: padding, the arrow column, the border and one pixel of rounding.
        /// <see cref="Chrome"/> until the template is applied.</summary>
        public static double ChromeOf(ComboBox c)
        {
            var arrow = c.GetVisualDescendants().OfType<Panel>().FirstOrDefault(p => p.Name == "ArrowHost");
            if (arrow == null) return Chrome;
            double arrowW = !double.IsNaN(arrow.Width) ? arrow.Width : arrow.Bounds.Width;
            return c.Padding.Left + c.Padding.Right + arrowW + c.BorderThickness.Left + c.BorderThickness.Right + 1;
        }

        /// <summary>What an item shows as text (ComboBoxItem content, a TextBlock, a row of them, a string,
        /// the DisplayMemberBinding's value), or null when it shows none.</summary>
        public static string? TextOf(ComboBox c, object? item)
        {
            object? content = item is ComboBoxItem ci ? ci.Content : item;
            switch (content)
            {
                case null: return null;
                case string s: return s;
                case TextBlock tb: return tb.Text;
                case Panel p:
                    var sb = new StringBuilder();
                    foreach (var t in p.Children.OfType<TextBlock>())
                    {
                        if (sb.Length > 0) sb.Append(' ');
                        sb.Append(t.Text);
                    }
                    return sb.ToString();
                case Control: return null;
            }
            if (c.DisplayMemberBinding is global::Avalonia.Data.Binding b && !string.IsNullOrEmpty(b.Path))
            {
                var prop = content.GetType().GetProperty(b.Path);
                if (prop != null) return prop.GetValue(content)?.ToString();
            }
            return content.ToString();
        }

        /// <summary>The width of an item's value in the box's face, plus any non-text part beside it.</summary>
        public static double ItemWidth(ComboBox c, object? item)
        {
            string? text = TextOf(c, item);
            double w = string.IsNullOrEmpty(text) ? 0 : TextWidth(c, text);
            if ((item is ComboBoxItem ci ? ci.Content : item) is Panel p)
            {
                foreach (var child in p.Children)
                {
                    if (child is TextBlock) continue;
                    child.Measure(Size.Infinity);
                    w += child.DesiredSize.Width;
                }
            }
            return w;
        }

        public static double TextWidth(ComboBox c, string text)
        {
            var face = new Typeface(c.FontFamily, c.FontStyle, c.FontWeight, c.FontStretch);
            var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face,
                c.FontSize, Brushes.White);
            return ft.WidthIncludingTrailingWhitespace;
        }

        /// <summary>The room the box gives its value: its width less the chrome.</summary>
        public static double Room(ComboBox c) => c.Bounds.Width - ChromeOf(c);

        /// <summary>The selection box's own TextBlock (the presenter's), so a value past the cap ends in an
        /// ellipsis instead of being cut at the arrow.</summary>
        internal static TextBlock? ValueText(ComboBox c)
        {
            var cp = c.GetVisualDescendants().OfType<ContentPresenter>().FirstOrDefault(x => x.Name == "ContentPresenter");
            return cp?.Child as TextBlock ?? cp?.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault();
        }

        private static void Trim(ComboBox c)
        {
            if (ValueText(c) is { } tb && tb.TextTrimming != TextTrimming.CharacterEllipsis)
                tb.TextTrimming = TextTrimming.CharacterEllipsis;
        }

        /// <summary>True when the shown value does not fit the box (so it is trimmed).</summary>
        public static bool SelectionCut(ComboBox c)
        {
            if (c.SelectedItem == null || c.Bounds.Width <= 0) return false;
            return ItemWidth(c, c.SelectedItem) > Room(c) + 0.5;
        }

        /// <summary>A trimmed value puts the whole value in the box's tool tip, above the box's own tip.
        /// While a session lock has borrowed the tip (<see cref="Views.Features.SessionLock.HoldsToolTip"/>)
        /// the lock's reason wins and nothing here runs.</summary>
        private static void Tip(FitState st)
        {
            var c = st.Box;
            if (Views.Features.SessionLock.HoldsToolTip(c)) return;
            // Give the box its own tip back first, so a {loc:Str} tip (a below-local binding) is read
            // in the current language and a code-set tip is read as it is now.
            if (st.OwnTip) Restore(st);
            if (!SelectionCut(c)) return;
            string value = TextOf(c, c.SelectedItem) ?? "";
            st.AuthoredTip = ToolTip.GetTip(c);
            var tip = new StackPanel { MaxWidth = 420 };
            tip.Children.Add(new TextBlock { Text = value, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap });
            if (st.AuthoredTip is string a && a.Length > 0)
                tip.Children.Add(new TextBlock { Text = a, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
            st.OwnTip = true;
            ToolTip.SetTip(c, tip);
        }

        /// <summary>Puts the box's own tip back before a lock saves it, so the lock never saves our
        /// full-value tip (which would come back stale after the session).</summary>
        internal static void ReleaseTip(ComboBox c)
        {
            if (c.GetValue(StateProperty) is { OwnTip: true } st) Restore(st);
        }

        private static void Restore(FitState st)
        {
            var c = st.Box;
            st.OwnTip = false;
            // A {loc:Str} tip is a Template-priority binding under our local value: clearing hands it back.
            // A tip code set locally is gone with the clear, so it is put back as it was.
            c.ClearValue(ToolTip.TipProperty);
            if (st.AuthoredTip != null && ToolTip.GetTip(c) == null) ToolTip.SetTip(c, st.AuthoredTip);
            st.AuthoredTip = null;
        }
    }
}
