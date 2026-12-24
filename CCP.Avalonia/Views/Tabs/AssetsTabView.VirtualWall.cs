using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace ConditioningControlPanel.Avalonia.Views.Tabs
{
    /// <summary>
    /// A wall of equal tiles inside a scrolling page that only ever builds the tiles near the window: a folder with
    /// thousands of pictures costs a few rows of controls. Tiles share the width evenly, are reused while scrolling and
    /// stay in reading order for Tab; the arrow keys walk from tile to tile.
    /// </summary>
    public sealed class VirtualWall : Panel
    {
        public static readonly StyledProperty<IDataTemplate?> ItemTemplateProperty = AvaloniaProperty.Register<VirtualWall, IDataTemplate?>(nameof(ItemTemplate));
        public static readonly StyledProperty<double> MinTileProperty = AvaloniaProperty.Register<VirtualWall, double>(nameof(MinTile), 180);
        public static readonly StyledProperty<double> GapProperty = AvaloniaProperty.Register<VirtualWall, double>(nameof(Gap), 12);
        public static readonly StyledProperty<double> ShapeProperty = AvaloniaProperty.Register<VirtualWall, double>(nameof(Shape), 1);
        public static readonly StyledProperty<double> BelowProperty = AvaloniaProperty.Register<VirtualWall, double>(nameof(Below), 28);

        public IDataTemplate? ItemTemplate { get => GetValue(ItemTemplateProperty); set => SetValue(ItemTemplateProperty, value); }
        /// <summary>The narrowest a tile gets; the rest of a row is shared out.</summary>
        public double MinTile { get => GetValue(MinTileProperty); set => SetValue(MinTileProperty, value); }
        public double Gap { get => GetValue(GapProperty); set => SetValue(GapProperty, value); }
        /// <summary>The picture's height for a width of one.</summary>
        public double Shape { get => GetValue(ShapeProperty); set => SetValue(ShapeProperty, value); }
        /// <summary>The words under the picture.</summary>
        public double Below { get => GetValue(BelowProperty); set => SetValue(BelowProperty, value); }

        private IReadOnlyList<object> _items = Array.Empty<object>();
        private readonly List<(int Index, Control Tile)> _tiles = new();
        private readonly List<Control> _spare = new();
        private Rect _view;
        private bool _seen;

        /// <summary>An item came near the window, or left it.</summary>
        internal event Action<object>? Shown, Gone;

        internal IReadOnlyList<object> Items
        {
            get => _items;
            set
            {
                foreach (var (index, _) in _tiles) Gone?.Invoke(_items[index]);
                _spare.AddRange(_tiles.Select(t => t.Tile));
                _tiles.Clear();
                _items = value;
                Realize();
                foreach (var tile in _spare) tile.IsVisible = false;
                InvalidateMeasure();
            }
        }

        /// <summary>The tiles that exist now, in order.</summary>
        internal IEnumerable<Control> Tiles => _tiles.Select(t => t.Tile);

        public VirtualWall()
        {
            EffectiveViewportChanged += (_, e) =>
            {
                _view = e.EffectiveViewport;
                _seen = true;
                Realize();
            };
        }

        protected override void OnSizeChanged(SizeChangedEventArgs e)
        {
            base.OnSizeChanged(e);
            if (e.WidthChanged) Realize();
        }

        private (int Columns, double Wide, double Tall) Cells(double width)
        {
            int columns = Math.Max(1, (int)((width + Gap) / (MinTile + Gap)));
            double wide = Math.Floor((width - Gap * (columns - 1)) / columns);
            return (columns, wide, Math.Round(wide * Shape) + Below);
        }

        private Rect Cell(int index, double width)
        {
            var (columns, wide, tall) = Cells(width);
            return new Rect(index % columns * (wide + Gap), index / columns * (tall + Gap), wide, tall);
        }

        /// <summary>Gives every item near the window a tile, and every tile that left it to another item.</summary>
        private void Realize()
        {
            if (!_seen || Bounds.Width <= 0) return;
            var (columns, _, tall) = Cells(Bounds.Width);
            double row = tall + Gap, spare = row * 1.5;
            int from = 0, to = 0;
            if (_view.Height > 0 && _view.Bottom > -spare)
            {
                from = Math.Clamp((int)Math.Floor((_view.Top - spare) / row), 0, int.MaxValue / columns) * columns;
                to = (int)Math.Min(_items.Count, Math.Ceiling((_view.Bottom + spare) / row) * columns);
            }
            bool changed = false;
            for (int i = _tiles.Count - 1; i >= 0; i--)
            {
                var (index, tile) = _tiles[i];
                // The tile with the keyboard keeps its item, wherever the wheel went.
                if (index >= from && index < to || tile.IsKeyboardFocusWithin) continue;
                _tiles.RemoveAt(i);
                _spare.Add(tile);
                Gone?.Invoke(_items[index]);
                changed = true;
            }
            var have = _tiles.Select(t => t.Index).ToHashSet();
            for (int i = from; i < to; i++)
            {
                if (have.Contains(i)) continue;
                var tile = Tile(_items[i]);
                if (tile == null) return;
                _tiles.Add((i, tile));
                Shown?.Invoke(_items[i]);
                changed = true;
            }
            if (!changed) return;
            _tiles.Sort((a, b) => a.Index.CompareTo(b.Index));
            for (int i = 0; i < _tiles.Count; i++)
            {
                int at = Children.IndexOf(_tiles[i].Tile);
                if (at != i) Children.Move(at, i);
            }
            foreach (var tile in _spare) tile.IsVisible = false;
            while (_spare.Count > columns * 3)
            {
                Children.Remove(_spare[^1]);
                _spare.RemoveAt(_spare.Count - 1);
            }
            InvalidateMeasure();
        }

        private Control? Tile(object item)
        {
            if (_spare.Count > 0)
            {
                var again = _spare[^1];
                _spare.RemoveAt(_spare.Count - 1);
                again.DataContext = item;
                again.IsVisible = true;
                return again;
            }
            if (ItemTemplate?.Build(item) is not { } made) return null;
            made.DataContext = item;
            Children.Add(made);
            return made;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double width = double.IsInfinity(availableSize.Width) ? 900 : availableSize.Width;
            var (columns, wide, tall) = Cells(width);
            foreach (var (_, tile) in _tiles) tile.Measure(new Size(wide, tall));
            int rows = (_items.Count + columns - 1) / columns;
            return new Size(width, Math.Max(0, rows * (tall + Gap) - Gap));
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            foreach (var (index, tile) in _tiles) tile.Arrange(Cell(index, finalSize.Width));
            return finalSize;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled || e.KeyModifiers != KeyModifiers.None) return;
            int at = _tiles.FindIndex(t => t.Tile.IsKeyboardFocusWithin);
            if (at < 0) return;
            int columns = Cells(Bounds.Width).Columns, from = _tiles[at].Index;
            int to = e.Key switch
            {
                Key.Left => from - 1,
                Key.Right => from + 1,
                Key.Up => from - columns,
                Key.Down => from / columns == (_items.Count - 1) / columns ? -1 : Math.Min(from + columns, _items.Count - 1),
                _ => -1,
            };
            if (to < 0 || to >= _items.Count) return;
            var stops = Stops(_tiles[at].Tile);
            FocusItem(to, Math.Max(0, stops.FindIndex(s => s.IsKeyboardFocusWithin)), NavigationMethod.Directional);
            e.Handled = true;
        }

        private static List<Control> Stops(Control tile) =>
            tile.GetSelfAndVisualDescendants().OfType<Control>().Where(c => c.Focusable && c.IsEffectivelyVisible).ToList();

        /// <summary>Scrolls to an item and puts the keyboard on it.</summary>
        internal bool FocusItem(int index, int stop = 0, NavigationMethod method = NavigationMethod.Unspecified)
        {
            if (index < 0 || index >= _items.Count || Bounds.Width <= 0) return false;
            this.BringIntoView(Cell(index, Bounds.Width).Inflate(new Thickness(0, 60, 0, 12)));
            TopLevel.GetTopLevel(this)?.UpdateLayout();
            if (_tiles.FirstOrDefault(t => t.Index == index).Tile is not { } tile) return false;
            var stops = Stops(tile);
            return stops.Count > 0 && stops[Math.Min(stop, stops.Count - 1)].Focus(method);
        }
    }

    /// <summary>A folder's cover: one to four of its pictures, cut to fill and laid out for tall and wide ones alike.</summary>
    public sealed class CoverMosaic : Control
    {
        public static readonly StyledProperty<IReadOnlyList<IImage>?> PicturesProperty = AvaloniaProperty.Register<CoverMosaic, IReadOnlyList<IImage>?>(nameof(Pictures));
        public IReadOnlyList<IImage>? Pictures { get => GetValue(PicturesProperty); set => SetValue(PicturesProperty, value); }
        static CoverMosaic() => AffectsRender<CoverMosaic>(PicturesProperty);
        private const double Seam = 3;

        internal static Rect[] Cells(int count, Size size)
        {
            double w = size.Width, h = size.Height, half = (h - Seam) / 2;
            double Part(double share) => Math.Round((w - Seam * (count == 4 ? 2 : 1)) * share);
            switch (count)
            {
                case 0: return Array.Empty<Rect>();
                case 1: return new[] { new Rect(size) };
                case 2: { double a = Part(.5); return new[] { new Rect(0, 0, a, h), new Rect(a + Seam, 0, w - a - Seam, h) }; }
                case 3:
                {
                    double a = Part(.6), x = a + Seam;
                    return new[] { new Rect(0, 0, a, h), new Rect(x, 0, w - x, half), new Rect(x, half + Seam, w - x, half) };
                }
                default:
                {
                    double a = Part(.4), b = Part(.29), x = a + b + 2 * Seam;
                    return new[] { new Rect(0, 0, a, h), new Rect(a + Seam, 0, b, h), new Rect(x, 0, w - x, half), new Rect(x, half + Seam, w - x, half) };
                }
            }
        }

        /// <summary>The part of a picture that fills a cell. What is cut off a tall one comes more from its foot than its head.</summary>
        internal static Rect Fill(Size picture, Size cell)
        {
            double k = Math.Max(cell.Width / picture.Width, cell.Height / picture.Height), w = cell.Width / k, h = cell.Height / k;
            return new Rect((picture.Width - w) / 2, (picture.Height - h) * .25, w, h);
        }

        public override void Render(DrawingContext context)
        {
            if (Pictures is not { Count: > 0 } pictures || Bounds.Width <= 0) return;
            var cells = Cells(Math.Min(4, pictures.Count), Bounds.Size);
            for (int i = 0; i < cells.Length; i++)
                if (pictures[i].Size is { Width: > 0, Height: > 0 } size) context.DrawImage(pictures[i], Fill(size, cells[i].Size), cells[i]);
        }
    }

    /// <summary>How much of a folder is on, as a thin bar.</summary>
    public sealed class ShareBar : Control
    {
        public static readonly StyledProperty<double> ShareProperty = AvaloniaProperty.Register<ShareBar, double>(nameof(Share));
        public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<ShareBar, IBrush?>(nameof(Fill));
        public static readonly StyledProperty<IBrush?> TrackProperty = AvaloniaProperty.Register<ShareBar, IBrush?>(nameof(Track));
        public double Share { get => GetValue(ShareProperty); set => SetValue(ShareProperty, value); }
        public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }
        public IBrush? Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
        static ShareBar() => AffectsRender<ShareBar>(ShareProperty, FillProperty, TrackProperty);

        public override void Render(DrawingContext context)
        {
            double w = Bounds.Width, h = Bounds.Height;
            context.DrawRectangle(Track, null, new Rect(0, 0, w, h), h / 2, h / 2);
            if (Share > 0) context.DrawRectangle(Fill, null, new Rect(0, 0, Math.Max(h, w * Math.Min(1, Share)), h), h / 2, h / 2);
        }
    }
}
