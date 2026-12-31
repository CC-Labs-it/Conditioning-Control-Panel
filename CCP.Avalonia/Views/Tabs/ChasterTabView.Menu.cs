// PORTED from ConditioningControlPanel/Views/Tabs/ChasterTabView.xaml.cs: 5. the menu (BuildMenu, Row,
// PaintRowLit, PriceToggle_Changed :1176-1290), ApplyPriceToggles (:1149) and the red flash switch
// (ChkFlashDodge_Changed :1168), the Natasha trigger weight (:1225-1243), on Core TabPrices / TabPageText / TabMenuCopy.
// Row burst and FxKeyTurned are ChasterTabView.Bursts.cs.
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Chaster;

namespace ConditioningControlPanel.Avalonia.Views.Tabs
{
    public partial class ChasterTabView
    {
        private static readonly FontFamily Mono = new("Consolas, Courier New");
        private readonly Dictionary<string, ToggleButton> _priceToggles = new();
        private readonly Dictionary<string, Border> _rowDims = new();
        private bool _menuBuilt;
        internal static TimeProvider RowPopTime = TimeProvider.System;
        private readonly Dictionary<ToggleButton, (BeatLoop Beat, DateTimeOffset Start, double From)> _rowPops = new();

        private void PopRow(ToggleButton row)
        {
            if (!Motion) return;
            if (_rowPops.Remove(row, out var old)) old.Beat.Stop();
            if (row.RenderTransform is not ScaleTransform scale)
            {
                scale = new ScaleTransform(1, 1);
                row.RenderTransform = scale;
                row.RenderTransformOrigin = RelativePoint.Center;
            }
            var beat = new BeatLoop(row, _ => TickRowPop(row)) { OnParked = () => CancelRowPop(row) };
            _rowPops[row] = (beat, RowPopTime.GetUtcNow(), scale.ScaleX);
            beat.Start();
        }

        internal void TickRowPop(ToggleButton row)
        {
            if (!_rowPops.TryGetValue(row, out var pop) || row.RenderTransform is not ScaleTransform scale) return;
            var t = Math.Clamp((RowPopTime.GetUtcNow() - pop.Start).TotalMilliseconds / 380, 0, 1);
            double value;
            if (t < 0.35)
            {
                var u = t / 0.35;
                value = pop.From + (1.06 - pop.From) * (1 - (1 - u) * (1 - u));
            }
            else
            {
                var u = (t - 0.35) / 0.65;
                var eased = u < 0.5 ? 2 * u * u : 1 - Math.Pow(-2 * u + 2, 2) / 2;
                value = 1.06 + (1 - 1.06) * eased;
            }
            scale.ScaleX = scale.ScaleY = value;
            if (t >= 1) CancelRowPop(row);
        }

        private void CancelRowPop(ToggleButton row)
        {
            if (!_rowPops.Remove(row, out var pop)) return;
            pop.Beat.Stop();
            if (row.RenderTransform is ScaleTransform scale) scale.ScaleX = scale.ScaleY = 1;
        }

        internal IReadOnlyDictionary<string, ToggleButton> PriceRows => _priceToggles;

        private void MenuInit()
        {
            DetachedFromVisualTree += (_, _) => LocalizationManager.Instance.LanguageChanged -= MenuLanguageChanged;
            AttachedToVisualTree += (_, _) =>
            {
                LocalizationManager.Instance.LanguageChanged -= MenuLanguageChanged;
                LocalizationManager.Instance.LanguageChanged += MenuLanguageChanged;
            };
        }

        // Row names, stamps and limit figures are set from code, so a language switch repaints them.
        private void MenuLanguageChanged(object? sender, EventArgs e)
        {
            foreach (var (id, row) in _priceToggles)
                ((Grid)row.Content!).Children.OfType<StackPanel>().Single().Children.OfType<TextBlock>().First().Text = TabMenuCopy.ShortName(id, Loc.Get);
            PaintStamps();
            PaintLimits(ChasterHead.Service?.Caps ?? TabLimits.Default);
        }

        internal void BuildMenu()
        {
            if (_menuBuilt) return;
            _menuBuilt = true;
            var (costs, earnBacks) = TabPageText.Split(TabPrices.All);
            foreach (var price in costs) CostRows.Children.Add(Row(price, CostColour));
            foreach (var price in earnBacks) EarnRows.Children.Add(Row(price, EarnColour));
            JackpotArt.Source = Helpers.ModArt.TryLoad(TabMenuCopy.ArtFor(TabMenuCopy.JackpotId), 88);
        }

        /// <summary>Push the saved set onto the rows. Never the other way round: the settings list
        /// is the truth and the rows are a view of it.</summary>
        internal void ApplyPriceToggles()
        {
            BuildMenu();
            var on = new HashSet<string>(CoreSettings.Current.ChasterPrices ?? new List<string>(), StringComparer.Ordinal);
            _loading = true;
            try
            {
                foreach (var (id, row) in _priceToggles)
                {
                    row.IsChecked = on.Contains(id);
                    PaintRowLit(id, on.Contains(id));
                }
                ChkFlashDodge.IsChecked = CoreSettings.Current.ChasterFlashDodge;
                var weight = CoreSettings.Current.ChasterNatashaTriggerWeight;
                SliderNatashaTriggerWeight.Value = weight;
                TxtNatashaTriggerWeight.Text = $"{weight}x";
                if (weight != 1) NatashaFold.IsOpen = true;
            }
            finally { _loading = false; }
            PaintStamps();
        }

        /// <summary>A picture, a short name, where it happens with the tier sign, and the price on a
        /// stamp. The row that charges for staying away says how in its tooltip.</summary>
        private ToggleButton Row(TabPrice price, Color colour)
        {
            var brush = new SolidColorBrush(colour);
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };

            // the picture, dimmed to a shade while the row is off
            var thumb = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(8), ClipToBounds = true, Margin = new Thickness(0, 0, 10, 0) };
            var plate = new Panel();
            if (Helpers.ModArt.TryLoad(TabMenuCopy.ArtFor(price.Id), 80) is { } art)
                plate.Children.Add(new Image { Source = art, Stretch = Stretch.UniformToFill });
            else plate.Background = new SolidColorBrush(Color.FromArgb(0x30, colour.R, colour.G, colour.B));
            var dim = new Border { CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.FromRgb(0x1A, 0x12, 0x30)), Opacity = 0.62, IsHitTestVisible = false };
            plate.Children.Add(dim);
            thumb.Child = plate;
            grid.Children.Add(thumb);
            _rowDims[price.Id] = dim;

            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(new TextBlock
            {
                Text = TabMenuCopy.ShortName(price.Id, Loc.Get), FontFamily = Display, FontSize = 13.5, FontWeight = FontWeight.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Brush("TextLightBrush"),
            });
            var whereRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 0) };
            var where = new TextBlock { FontSize = 10.5, Opacity = 0.85, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Brush("TextMutedBrush") };
            where.Bind(TextBlock.TextProperty, Bound(TabMenuCopy.WhereKey(price.Id)));
            where.Bind(ToolTip.TipProperty, Bound(TabMenuCopy.WhereKey(price.Id)));
            whereRow.Children.Add(where);
            var tier = TabMenuCopy.BadgeTier(price.Gate);
            if (tier > 0)
                whereRow.Children.Add(new TierBadge { Tier = tier, MaxWidthOverride = 46, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            words.Children.Add(whereRow);
            // WPF TAB-13: the horizontal row measures at unlimited width, so cap the line at the column less the sign.
            var signRoom = tier > 0 ? 52.0 : 0.0;
            words.SizeChanged += (_, e) => where.MaxWidth = Math.Max(0, e.NewSize.Width - signRoom);
            if (TabPriceEdit.Editable(price.Id))
            {
                var warn = new TextBlock
                {
                    FontSize = 10.5, Margin = new Thickness(0, 1, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = new SolidColorBrush(Color.FromRgb(0xE0, 0xB0, 0x52)), IsVisible = false,
                };
                words.Children.Add(warn);
                _warnings[price.Id] = (whereRow, warn);
            }
            Grid.SetColumn(words, 1);
            grid.Children.Add(words);

            var stamp = new TextBlock
            {
                Text = TabPageText.Price(price, Loc.Get("chaster_each")),
                FontFamily = Mono, FontSize = 12.5, FontWeight = FontWeight.Bold,
                Foreground = brush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
            };
            Grid.SetColumn(stamp, 2);
            grid.Children.Add(stamp);
            WireStamp(price, stamp);

            var row = new ToggleButton
            {
                Theme = (ControlTheme)this.FindResource("CirceRow")!,
                Tag = price.Id,
                Background = brush,
                BorderBrush = brush,
                Content = grid,
            };
            if (price.Id == CircesMisses.EventId)
            {
                var tip = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 320 };
                tip.Bind(TextBlock.TextProperty, Bound("chaster_misses_hint"));
                ToolTip.SetTip(row, tip);
            }
            row.Click += PriceToggle_Changed;
            row.DetachedFromVisualTree += (_, _) => CancelRowPop(row);
            row.PointerEntered += Row_PointerEntered;
            row.PointerExited += Row_PointerExited;
            _priceToggles[price.Id] = row;
            return row;
        }

        private void PaintRowLit(string id, bool on)
        {
            if (_rowDims.TryGetValue(id, out var dim)) dim.Opacity = on ? 0 : 0.62;
        }

        private static Binding Bound(string key) =>
            new($"[{key}]") { Source = LocalizationManager.Instance, Mode = BindingMode.OneWay };

        private void PriceToggle_Changed(object? sender, RoutedEventArgs e)
        {
            if (_loading || sender is not ToggleButton { Tag: string id } row) return;
            var settings = CoreSettings.Current;
            var on = row.IsChecked == true;
            // A new list every time: the service reads the setting from another thread.
            var next = new List<string>(settings.ChasterPrices ?? new List<string>());
            next.Remove(id);
            if (on) next.Add(id);
            settings.ChasterPrices = next;
            CoreSettings.Save();
            PaintRowLit(id, on);
            PopRow(row);
            FxRow(row, on);
            // One hand-flipped row can land exactly on a preset, or step off one.
            RefreshPresets();
            RefreshSetupHint(); // WPF RefreshPresets also refreshes the empty-menu hint.
        }

        /// <summary>ccp-bugs #1566 (WPF ChasterTabView.xaml.cs:1235): 1 = a trigger bubble is red as often as a
        /// plain one (one in ten); 5 = five times as often. Read at each bubble's spawn, so it applies at once.</summary>
        private void SliderNatashaTriggerWeight_Changed(object? sender, RangeBaseValueChangedEventArgs e)
        {
            var weight = NatashasFavourite.ClampTriggerWeight((int)Math.Round(e.NewValue));
            if (TxtNatashaTriggerWeight != null) TxtNatashaTriggerWeight.Text = $"{weight}x";
            if (_loading || CoreSettings.Current is not { } settings) return;
            settings.ChasterNatashaTriggerWeight = weight;
            CoreSettings.Save();
        }

        /// <summary>Red flashes with a 4 s ring to dodge them, or none at all (the default).</summary>
        private void ChkFlashDodge_Changed(object? sender, RoutedEventArgs e)
        {
            if (_loading) return;
            CoreSettings.Current.ChasterFlashDodge = ChkFlashDodge.IsChecked == true;
            CoreSettings.Save();
        }
    }
}
