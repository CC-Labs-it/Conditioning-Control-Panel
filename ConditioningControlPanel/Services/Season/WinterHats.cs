using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>
    /// Lane DRESS of the winter build (brief handoff-1201/WINTER-BRIEF.md): a small Santa hat drawn IN CODE over three
    /// shipped pictures while <see cref="WinterSeason.IsOn"/>, never by editing them: EMI's desk sprite, the croupier
    /// EMI on the panel's Sparkles wallet and the launcher's wordmark logo. The shape is the winter mockup's drawHat.
    ///
    /// <para>How it finds them: one class handler on every Window's Loaded (<see cref="Wire"/>, at startup), which
    /// looks for the three by name. EMI's hat is a child of her <c>BodyRoot</c>, so it rides every squash, wobble
    /// and move she makes; it sits after the desk item layers (THE SKIN LAW: nothing of her face covers it) and
    /// steps aside while she wears a Prize Counter hat. The croupier's hat is a child of her sprite grid (it scales
    /// with the wallet), drawn over the visor in her picture. The launcher logo gets an adorner (no layout moves, no clip).
    /// Nothing here takes a click. The hats fade in and out on <see cref="WinterSeason.Changed"/>.</para>
    /// </summary>
    public static class WinterHats
    {
        private static bool _wired;
        private static readonly List<WeakReference<SantaHat>> _hats = new();
        private static readonly ConditionalWeakTable<Window, object> _done = new();

        /// <summary>Startup (App): watch windows load, dress the ones already up, follow the season switch.</summary>
        public static void Wire()
        {
            if (_wired) return;
            _wired = true;
            try
            {
                EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnWindowLoaded));
                WinterSeason.Changed += OnSeasonChanged;
                foreach (Window w in Application.Current?.Windows.Cast<Window>() ?? Enumerable.Empty<Window>())
                    if (w.IsLoaded) Dress(w);
            }
            catch (Exception ex) { Diag.Swallowed(ex, "winter hats wire"); }
        }

        private static void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is Window w && ReferenceEquals(e.OriginalSource, w)) Dress(w);
        }

        private static void Dress(Window w)
        {
            try
            {
                if (_done.TryGetValue(w, out _)) return;
                _done.Add(w, new object());

                // EMI: inside her body, so the hat moves with her.
                if (w.FindName("BodyRoot") is Grid body && w.FindName("DeskHatOverImage") is UIElement deskHat)
                {
                    var hat = new SantaHat
                    {
                        // Her CRT box's top edge, right of the antenna (859 x 869 body canvas).
                        // She is pixel art, so she wears the pixel hat (same anchor: the brim's middle at 575,176).
                        AnchorX = 575.0 / 859, AnchorY = 176.0 / 869, UnitOfWidth = 6.4 / 859, Tilt = .18, Pixel = true,
                        HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                    };
                    int at = body.Children.IndexOf(deskHat);
                    if (w.FindName("DeskToyOverImage") is UIElement toy && body.Children.IndexOf(toy) > at) at = body.Children.IndexOf(toy);
                    body.Children.Insert(at + 1, hat);
                    // A Prize Counter hat she wears wins: one hat at a time.
                    hat.Blocked = () => deskHat.Visibility == Visibility.Visible;
                    DependencyPropertyDescriptor.FromProperty(UIElement.VisibilityProperty, typeof(UIElement))
                        ?.AddValueChanged(deskHat, (_, _) => hat.Refresh());
                    Track(hat);
                }

                // The panel: the croupier EMI on the Sparkles wallet wears it (owner 2026-12-01: the hat on the
                // title-bar heart was cut by the window's top edge and "quite bad"; "put it on top of the croupier
                // emi"). The heart stays bare.
                if (w.FindName("HeaderSparkleWallet") is Controls.SparkleWallet wallet
                    && wallet.FindName("CroupierBody") is Grid croupier)
                    Track(DressCroupier(croupier));

                // The launcher: the square CCP logo before the wordmark. The brim sits on the square's top edge a
                // little right of the middle, and the hat is sized so its crown fits in the 10 DIP between the logo
                // and the window's top edge (owner 2026-12-01: the first, bigger hat was cut by that edge).
                if (w.FindName("WordmarkImage") is Image mark)
                    Adorn(mark, anchorX: .6, anchorY: .16, unit: .42 / 28, tilt: .12);
            }
            catch (Exception ex) { Diag.Swallowed(ex, "winter hats dress"); }
        }

        /// <summary>The croupier sprite's canvas (SparkleWallet.xaml: a 512 x 534 picture stretched over 954 x 995).</summary>
        internal static readonly Size CroupierCanvas = new(954, 995);
        /// <summary>
        /// The croupier's pixel hat on that canvas, measured off wallet_croupier_body.png: her own pixel is about 6.8
        /// px of the 512 px picture (12.67 canvas units), and the map's top-left sits at picture (273,5) = canvas
        /// (508.7,9.3). That puts the hat over the green visor she wears (one hat at a time, the desk's rule), the
        /// brim on her box's top edge right of the antenna, the pompom over the visor's bill, no cell over her face
        /// (MascotFace, canvas 320,297 389x349) and the crown's top inside the picture (WinterCroupierHatTests).
        /// </summary>
        internal static readonly Point CroupierHatOrigin = new(508.7, 9.3);
        internal const double CroupierHatCell = 12.67;

        /// <summary>Put the pixel hat on the croupier EMI (the grid that holds her body, arm and face), after her
        /// waving arm and before her face. Returns the hat (shown while the season is on, or always for a still).</summary>
        internal static SantaHat DressCroupier(Grid croupier, bool always = false)
        {
            var hat = new SantaHat
            {
                Pixel = true, Always = always,
                PixelCanvas = CroupierCanvas, PixelCell = CroupierHatCell, PixelOrigin = CroupierHatOrigin,
                HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            };
            // At wallet size one hat cell is under half a screen pixel, and aliased edges drop sub-pixel
            // rectangles entirely (owner saw no hat at all): draw it smoothed, like her own downscaled sprite.
            RenderOptions.SetEdgeMode(hat, EdgeMode.Unspecified);
            int at = croupier.Children.Count;
            if (croupier.FindName("MascotFace") is UIElement face && croupier.Children.IndexOf(face) >= 0)
                at = croupier.Children.IndexOf(face);
            croupier.Children.Insert(at, hat);
            hat.Refresh(animate: false);
            return hat;
        }

        private static void Adorn(FrameworkElement target, double anchorX, double anchorY, double unit, double tilt)
        {
            void Attach()
            {
                var layer = AdornerLayer.GetAdornerLayer(target);
                if (layer == null) return;   // no adorner layer = no hat, never an error
                var hat = new SantaHat { AnchorX = anchorX, AnchorY = anchorY, UnitOfWidth = unit, Tilt = tilt };
                layer.Add(new HatAdorner(target, hat));
                Track(hat);
            }
            if (target.IsLoaded) Attach();
            else target.Loaded += (_, _) => Attach();
        }

        private static void Track(SantaHat hat)
        {
            _hats.RemoveAll(r => !r.TryGetTarget(out _));
            _hats.Add(new WeakReference<SantaHat>(hat));
            hat.Refresh(animate: false);
        }

        private static void OnSeasonChanged()
        {
            var d = Application.Current?.Dispatcher;
            if (d == null) return;
            if (!d.CheckAccess()) { d.BeginInvoke(new Action(OnSeasonChanged)); return; }
            foreach (var r in _hats)
                if (r.TryGetTarget(out var h)) h.Refresh();
        }

        /// <summary>An adorner that hosts one hat over its element, the element's own size, outside any clip.</summary>
        private sealed class HatAdorner : Adorner
        {
            private readonly SantaHat _hat;
            public HatAdorner(UIElement el, SantaHat hat) : base(el)
            {
                _hat = hat;
                IsHitTestVisible = false;
                AddVisualChild(hat);
            }
            protected override int VisualChildrenCount => 1;
            protected override Visual GetVisualChild(int index) => _hat;
            protected override Size MeasureOverride(Size constraint) { _hat.Measure(AdornedElement.RenderSize); return AdornedElement.RenderSize; }
            protected override Size ArrangeOverride(Size finalSize) { _hat.Arrange(new Rect(finalSize)); return finalSize; }
        }
    }

    /// <summary>
    /// The Santa hat of the winter mockup (drawHat), drawn in code over its box: a red crown that bends into a
    /// drooping tip, a white brim with a cool shade line and a white pompom. In mockup units the brim is 36 wide;
    /// <see cref="UnitOfWidth"/> says how much of this element's width one unit is, the brim's middle sits at
    /// (<see cref="AnchorX"/>, <see cref="AnchorY"/>) of the box and <see cref="Tilt"/> turns it (radians).
    /// Shown only while the winter look is on; it fades in and out (Gentle visuals only lengthen the fade).
    /// </summary>
    public sealed class SantaHat : FrameworkElement
    {
        public double AnchorX { get; init; } = .5;
        public double AnchorY { get; init; } = .2;
        public double UnitOfWidth { get; init; } = .03;
        public double Tilt { get; init; }
        /// <summary>True while something else wears the hat's place (EMI's own Prize Counter hat).</summary>
        public Func<bool>? Blocked { get; set; }

        private static readonly Geometry Crown = Geometry.Parse("M -15,0 Q -7,-27 10,-31 Q 24,-33 26,-19 Q 15,-22 15,0 Z");
        private static readonly Brush CrownFill = Frozen(new LinearGradientBrush(
            Color.FromRgb(0xFF, 0x4A, 0x64), Color.FromRgb(0xB3, 0x12, 0x2F), new Point(0, 0), new Point(1, 1)) { MappingMode = BrushMappingMode.RelativeToBoundingBox });
        private static readonly Brush White = Frozen(new SolidColorBrush(Colors.White));
        private static readonly Brush Shade = Frozen(new SolidColorBrush(Color.FromRgb(0xDF, 0xE8, 0xF7)));
        private static readonly Pen Edge = FrozenPen(new Pen(Frozen(new SolidColorBrush(Color.FromArgb(0x66, 0x2A, 0x0A, 0x18))), .9));

        private static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }
        private static Pen FrozenPen(Pen p) { p.Freeze(); return p; }

        // ---- EMI's hat: pixel art on her own pixel grid (owner 2026-12-01: the smooth vector hat read as "a red
        // beret stuck on top" of a chunky pixel sprite). One of her sprite pixels is 10.1 px of the 859 x 869 body
        // canvas; the map below is in those cells, dark outline, three flat reds, white fur with a cool shade row,
        // and the slight tilt is drawn into the map so every cell stays on her grid. The same map draws the hat in
        // the holiday card mockup (C:/wt-winter/holiday-card/src/pxhat.py made both).
        private bool _pixel;
        /// <summary>Draw the pixel-art hat in the body's 859 x 869 coordinates (EMI) instead of the vector one.
        /// <see cref="UnitOfWidth"/> and <see cref="Tilt"/> are not used then: size and tilt are in the map.</summary>
        public bool Pixel
        {
            get => _pixel;
            init { _pixel = value; if (value) RenderOptions.SetEdgeMode(this, EdgeMode.Aliased); }
        }

        /// <summary>The canvas the pixel map is placed on (this element's box stands for it). Default: the desk
        /// body, 859 x 869.</summary>
        public Size PixelCanvas { get; init; } = new(859, 869);
        /// <summary>One map cell in canvas units (the sprite's own pixel). Default: the desk sprite's 10.1.</summary>
        public double PixelCell { get; init; } = 10.1;
        /// <summary>The map's top-left on the canvas. Default (desk): the brim's middle (cell 13,17) on (575,176),
        /// moved by less than half a cell onto her pixel grid.</summary>
        public Point PixelOrigin { get; init; } = new(439.15, -3.48);
        internal static readonly string[] PixelMap =
        {
            "...............oo............",
            "...........ooooLLooo.........",
            "..........oLRLLLLLLLoo.......",
            ".........oLLRRRRRLLLLLo......",
            "........oLLLRRRRRRRRRRRo.....",
            ".......oLLLRRRRRRRRRRRRRo....",
            "......oLLLLRRRRRRRRRDRRRo....",
            "......oLLLRRRRRRDDoooDDRRo...",
            ".....oLLLRRRRRRRRDDoooDDRo...",
            ".....oLLLRRRRRRRRDDoooDDDo...",
            "....oLLLRRRRRRRRRDDDoooDDo...",
            "....oLLLRRRRRRRRRRDDoooDWRo..",
            "...oLLLLRRRRRRRRRRDDDooWWWo..",
            "...oLLLRRRRRRRRRRRDDDoWWWWWo.",
            ".ooWWLLWWRRRRRRRRRDDDDWWWWWWo",
            "oWWWWWWWWWRWWRRWWRRDDDoWWWSSo",
            "oWWWWWWWWWWWWWWWWRRWWDDWSWSo.",
            ".oWWWWWWWWWWWWWWWWWWWWWWoSo..",
            ".oWSSWWSSWWWWWWWWWWWWWWWWo...",
            ".oSooSSooSWSSWWSSWWWWWWWSo...",
            "..o..oo..oSooSSooWWSSWWSo....",
            "..........o..oo.oSSooSSo.....",
            ".................oo..oo......",
        };
        private static Brush PixelBrush(char c) => Frozen(new SolidColorBrush(c switch
        {
            'o' => Color.FromRgb(0x10, 0x13, 0x30),   // her own outline ink
            'L' => Color.FromRgb(0xFF, 0x5F, 0x73),
            'D' => Color.FromRgb(0xA1, 0x14, 0x2F),
            'W' => Colors.White,
            'S' => Color.FromRgb(0xC9, 0xD8, 0xF2),
            _ => Color.FromRgb(0xD9, 0x2B, 0x45),      // 'R'
        }));

        /// <summary>The pixel hat in map cells (one cell = 1), built once: one rectangle per run of equal cells in a row.</summary>
        private static readonly Lazy<DrawingGroup> PixelHat = new(() =>
        {
            var brushes = new Dictionary<char, Brush>();
            var g = new DrawingGroup();
            using (var dc = g.Open())
            {
                for (int y = 0; y < PixelMap.Length; y++)
                {
                    string row = PixelMap[y];
                    for (int x = 0; x < row.Length;)
                    {
                        char c = row[x];
                        int x2 = x;
                        while (x2 < row.Length && row[x2] == c) x2++;
                        if (c != '.')
                        {
                            if (!brushes.TryGetValue(c, out var b)) brushes[c] = b = PixelBrush(c);
                            // a hair of overlap, so no seam opens between cells at odd scales
                            dc.DrawRectangle(b, null, new Rect(x, y, (x2 - x) + .005, 1.005));
                        }
                        x = x2;
                    }
                }
            }
            g.Freeze();
            return g;
        });

        public SantaHat()
        {
            IsHitTestVisible = false;
            Focusable = false;
            Opacity = 0;
            Visibility = Visibility.Collapsed;
        }

        /// <summary>Worn whatever the season says: the holiday card draws EMI in her hat even on a forced preview.</summary>
        public bool Always { get; init; }

        private bool Wanted => Always || (WinterSeason.IsOn && !(Blocked?.Invoke() ?? false));

        /// <summary>Re-read the season (and the blocker) and fade to match.</summary>
        public void Refresh(bool animate = true)
        {
            try
            {
                bool on = Wanted;
                double to = on ? 1 : 0;
                if (on) Visibility = Visibility.Visible;
                if (!animate || MotionFx.Level == Models.MotionLevel.Off)
                {
                    BeginAnimation(OpacityProperty, null);
                    Opacity = to;
                    if (!on) Visibility = Visibility.Collapsed;
                    return;
                }
                var fade = new DoubleAnimation(to, TimeSpan.FromSeconds(Safety.GentleVisuals.Fade(.45)))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut },
                };
                if (!on) fade.Completed += (_, _) => { if (!Wanted) Visibility = Visibility.Collapsed; };
                BeginAnimation(OpacityProperty, fade);
            }
            catch (Exception ex) { Diag.Swallowed(ex, "santa hat refresh"); }
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0 || h <= 0) return;
            if (_pixel)
            {
                // the cached map is in cells: the canvas onto this element's box, the map's place, the cell size
                dc.PushTransform(new ScaleTransform(w / PixelCanvas.Width, h / PixelCanvas.Height));
                dc.PushTransform(new TranslateTransform(PixelOrigin.X, PixelOrigin.Y));
                dc.PushTransform(new ScaleTransform(PixelCell, PixelCell));
                dc.DrawDrawing(PixelHat.Value);
                dc.Pop(); dc.Pop(); dc.Pop();
                return;
            }
            double s = UnitOfWidth * w;
            dc.PushTransform(new TranslateTransform(AnchorX * w, AnchorY * h));
            dc.PushTransform(new RotateTransform(Tilt * 180 / Math.PI));
            dc.PushTransform(new ScaleTransform(s, s));
            dc.DrawGeometry(CrownFill, Edge, Crown);
            dc.DrawRoundedRectangle(White, Edge, new Rect(-18, -5, 36, 10), 5, 5);
            dc.DrawRectangle(Shade, null, new Rect(-16, 2, 32, 2));
            dc.DrawEllipse(White, Edge, new Point(26, -18), 5.5, 5.5);
            dc.Pop(); dc.Pop(); dc.Pop();
        }
    }
}
