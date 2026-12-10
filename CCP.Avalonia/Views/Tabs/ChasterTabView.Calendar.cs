// PORTED from ConditioningControlPanel/Views/Tabs/ChasterTabView.xaml.cs: the calendar (:434-560),
// CalendarSpan (:484), BuildCalendar (:499), Cell (:577), Cross and Stroke (:653-685), Sticker and its foil (:704-738),
// the padlock stamp through the padlock art (:616-621, PadlockMask :740), tonight's two-pass ring (Ring :687-702), on Core
// LockCalendar. No Effect on a tile: the sticker's DropShadowEffect is a BoxShadow. Tonight's tag and its bob live in Tag.cs
// and TagFx.cs.
using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Avalonia.Platform;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Chaster;

namespace ConditioningControlPanel.Avalonia.Views.Tabs
{
    public partial class ChasterTabView
    {
        internal const double CellSize = 44;
        private const double CrossInset = 10;
        private static readonly IBrush CalInk = new ImmutableSolidColorBrush(Color.FromRgb(0x24, 0x1A, 0x2E));
        private static readonly IBrush CalMarker = new ImmutableSolidColorBrush(Color.FromRgb(0xC8, 0x24, 0x4A));
        private static readonly IBrush CalRule = new ImmutableSolidColorBrush(Color.FromArgb(0x38, 0x24, 0x1A, 0x2E));
        private static readonly FontFamily CalMono = new("Consolas, Courier New, monospace");
        private Border? _tonightCell;
        private (DateTime Start, DateTime End, DateTime Today)? _calendarKey;

        private readonly List<(LockDay Day, Border Square, int Number)> _calendarCells = new();
        internal const string RaffleDotTag = "raffle-day";

        /// <summary>WPF CalendarSpan: the lock's days in local time; nothing without an end or with a hidden timer.</summary>
        internal static (DateTime Start, DateTime End)? CalendarSpan(LockSnapshot? snapshot, DateTime localToday)
        {
            if (snapshot is not { TimerHidden: false, EndsAtUtc: { } endUtc }) return null;
            var start = snapshot.StartedAtUtc is { } startUtc ? startUtc.ToLocalTime() : localToday;
            return (start, endUtc.ToLocalTime());
        }

        internal void BuildCalendar(LockSnapshot? snapshot) => BuildCalendar(CalendarSpan(snapshot, DateTime.Now), DateTime.Now);

        internal void BuildCalendar((DateTime Start, DateTime End)? span, DateTime today)
        {
            if (span is not { } lockSpan)
            {
                _tonightCell = null;
                CalendarTag.IsVisible = false;
                _calendarKey = null;
                _calendarCells.Clear();
                RefreshCalendarLoops();
                CalendarRaffleKey.IsVisible = false;
                Calendar.Children.Clear();
                CalendarRow.IsVisible = false;
                return;
            }
            var key = (lockSpan.Start.Date, lockSpan.End.Date, today.Date);
            if (_calendarKey == key && CalendarRow.IsVisible) { RefreshCalendarRaffle(); RefreshTag(ChasterHead.Service?.BalanceSeconds ?? 0); return; }   // a tick that changes nothing redraws nothing
            StopCalendarFx();
            _calendarKey = key;
            Calendar.Children.Clear();
            _calendarCells.Clear();
            _tonightCell = null;
            var elided = LockCalendar.ElidedDays(lockSpan.Start, lockSpan.End);
            foreach (var day in LockCalendar.CellsFor(lockSpan.Start, lockSpan.End, today))
            {
                var number = (day.Date - lockSpan.Start.Date).Days + 1;
                var square = Cell(day, number, elided);
                Calendar.Children.Add(square);
                _calendarCells.Add((day, square, number));
                if (day.Today) _tonightCell = square;
            }
            RefreshCalendarRaffle();
            CalendarRow.IsVisible = true;
            RefreshTag(ChasterHead.Service?.BalanceSeconds ?? 0);
            RefreshCalendarLoops();
            StartCalendarDraw();
        }

        // Re-dot in place: a new card must not redraw crosses or replace the sheet's cells.
        internal void RefreshCalendarRaffle()
        {
            var days = ChasterRaffle.CountedDates(ChasterHead.Service?.LastRaffleCard ?? PageRaffleCard);
            var utcNow = DateTime.UtcNow;
            var any = false;
            foreach (var (day, square, number) in _calendarCells)
            {
                if (day.IsKey || square.Child is not Panel plate) continue;
                var counted = LockCalendar.CountsForRaffle(day.Date, days, utcNow);
                any |= counted;
                var dot = plate.Children.OfType<Ellipse>().FirstOrDefault(e => Equals(e.Tag, RaffleDotTag));
                if (counted && dot == null) plate.Children.Add(new Ellipse
                {
                    Width = 6, Height = 6, Fill = PipCounted, Tag = RaffleDotTag, IsHitTestVisible = false,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, 3),
                });
                else if (!counted && dot != null) plate.Children.Remove(dot);
                if (day.Elided) continue;
                if (day.Served) ToolTip.SetTip(square, Loc.GetF(counted ? "chaster_cal_served_raffle" : "chaster_cal_served", number));
                else if (day.Today) ToolTip.SetTip(square, Loc.Get("chaster_chain_tonight")
                    + (counted ? Environment.NewLine + Loc.Get("chaster_cal_raffle_key") : ""));
            }
            CalendarRaffleKey.IsVisible = any;
        }

        /// <summary>A ruled square with its number; a cross (served), padlock (to serve), red ring (tonight) or the key.</summary>
        private static Border Cell(LockDay day, int dayNumber, int elided)
        {
            var plate = new Panel { Width = CellSize, Height = CellSize };
            var square = new Border { BorderBrush = CalRule, BorderThickness = new Thickness(0, 0, 1, 1), Child = plate, Background = Brushes.Transparent };
            if (!day.IsKey)
                plate.Children.Add(new TextBlock
                {
                    Text = day.DayOfMonth.ToString(), FontSize = 10.5, FontWeight = FontWeight.Bold, FontFamily = CalMono,
                    Foreground = CalInk, Opacity = day.Served ? 0.5 : 0.8, Margin = new Thickness(4, 2, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                });

            string tip;
            if (day.IsKey)
            {
                plate.Children.Add(Sticker());
                tip = Loc.Get("chaster_chain_open");
            }
            else if (day.Served)
            {
                plate.Children.Add(Cross(dayNumber));
                tip = Loc.GetF("chaster_cal_served", dayNumber);
            }
            else if (day.Today)
            {
                foreach (var pass in Ring(dayNumber)) plate.Children.Add(pass);
                tip = Loc.Get("chaster_chain_tonight");
            }
            else
            {
                // WPF :616-621: the padlock art stamped in ink through an opacity mask
                plate.Children.Add(new Rectangle
                {
                    Width = 8, Height = 11, Fill = CalInk, Opacity = 0.5, OpacityMask = PadlockMask(),
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 5, 4),
                });
                tip = Loc.GetF("chaster_cal_locked", dayNumber);
            }

            if (day.Elided)
            {
                // the first square shown stands for every day before it
                plate.Children.Add(new TextBlock
                {
                    Text = "...", FontSize = 11, FontWeight = FontWeight.Bold, FontFamily = CalMono, Foreground = CalInk, Opacity = 0.7,
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 4, 0),
                    IsHitTestVisible = false,
                });
                tip = Loc.GetF("chaster_cal_elided", elided);
            }
            ToolTip.SetTip(square, tip);
            return square;
        }

        /// <summary>WPF Cross (:653-669): a crossed-out day in red marker, two strokes that bend a little and do not
        /// quite meet, different from one day to the next, with a splat where the pen lifted.</summary>
        private static Canvas Cross(int seed)
        {
            var wobble = (seed % 3) - 1;          // -1, 0, 1
            var lean = ((seed * 7) % 5) - 2;      // -2 .. 2
            double a = CrossInset + lean * 0.5, b = CellSize - CrossInset - lean * 0.5, mid = CellSize / 2;
            var canvas = new Canvas { Width = CellSize, Height = CellSize, IsHitTestVisible = false };
            canvas.Children.Add(new MarkerStroke(new Point(a, a + wobble), new Point(mid + wobble * 0.8, mid - 0.6), new Point(b, b - wobble)));
            var end = new Point(a + lean * 0.4, b);
            canvas.Children.Add(new MarkerStroke(new Point(b - lean * 0.4, a), new Point(mid - wobble * 0.7, mid + 0.8), end));
            // the splat where the second stroke ends
            var splat = new Ellipse { Width = 4.6, Height = 4.2, Fill = CalMarker, Opacity = 0.9 };
            Canvas.SetLeft(splat, end.X - 2.3 + lean * 0.3);
            Canvas.SetTop(splat, end.Y - 2.1 + wobble * 0.4);
            canvas.Children.Add(splat);
            return canvas;
        }

        /// <summary>WPF Stroke (:671-685): a marker stroke through a middle point, round caps and joins, at 0.9. It stays a
        /// Line underneath (Start and End are the stroke's ends), so the draw-in in CalendarFx dashes it as before; the bend
        /// adds under a tenth of a pixel to the straight length it dashes.</summary>
        private sealed class MarkerStroke : Line
        {
            private readonly Point _mid;

            /// <summary>WPF Stroke's Tag (:677-678): the length of the bent stroke, start to middle to end, the dash
            /// the draw-in pulls to nothing.</summary>
            public double Length { get; }

            public MarkerStroke(Point start, Point mid, Point end)
            {
                _mid = mid;
                Length = Distance(start, mid) + Distance(mid, end);
                StartPoint = start;
                EndPoint = end;
                Stroke = CalMarker;
                StrokeThickness = 3;
                StrokeLineCap = PenLineCap.Round;
                StrokeJoin = PenLineJoin.Round;
                Opacity = 0.9;
            }

            protected override Geometry CreateDefiningGeometry()
            {
                var geometry = new StreamGeometry();
                using (var ctx = geometry.Open())
                {
                    ctx.BeginFigure(StartPoint, false);
                    ctx.LineTo(_mid);
                    ctx.LineTo(EndPoint);
                    ctx.EndFigure(false);
                }
                return geometry;
            }
        }

        private static double Distance(Point a, Point b) => Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));

        /// <summary>The length the draw-in dashes: a marker stroke's bent length (WPF's Tag), a plain line's own.</summary>
        internal static double StrokeLength(Line line) => line is MarkerStroke marker ? marker.Length : Distance(line.StartPoint, line.EndPoint);

        internal const string TonightRingTag = "tonight-ring";

        /// <summary>WPF Ring (:687-702): tonight's number ringed in red ink, two passes of a slightly lopsided ellipse
        /// round the number, the second lighter, the way a pen goes round twice; the tilt moves with the day. WPF scales
        /// the one canvas that holds both passes about the number (12.5, 9.5); here the first pass is the ring the pulse
        /// and the comet's pop find by its tag, and the second shares its scale and its origin, so both move as one.</summary>
        private static Control[] Ring(int seed)
        {
            var tilt = -9 + (seed % 4) * 2;
            var scale = new ScaleTransform(1, 1);
            var origin = new RelativePoint(12.5 / CellSize, 9.5 / CellSize, RelativeUnit.Relative);
            var first = new RingPass(new Point(12.5, 9.5), 11.5, 8.2, tilt)
            {
                Width = CellSize, Height = CellSize, Stroke = CalMarker, StrokeThickness = 1.9, Opacity = 0.9,
                Tag = TonightRingTag, IsHitTestVisible = false, RenderTransformOrigin = origin, RenderTransform = scale,
            };
            var second = new Path
            {
                Data = RingPass.Pass(new Point(13.2, 10), 12, 7.6, tilt + 11), Width = CellSize, Height = CellSize,
                Stroke = CalMarker, StrokeThickness = 1.2, Opacity = 0.5,
                IsHitTestVisible = false, RenderTransformOrigin = origin, RenderTransform = scale,
            };
            return new Control[] { first, second };
        }

        /// <summary>One pen pass of tonight's ring: an ellipse about a centre, turned by the tilt. It stays an Ellipse
        /// so the calendar's pulse and pop find it as before; its geometry is WPF's EllipseGeometry, not the bounds.</summary>
        private sealed class RingPass : Ellipse
        {
            private readonly Point _centre;
            private readonly double _rx, _ry, _tilt;

            public RingPass(Point centre, double rx, double ry, double tilt)
            {
                (_centre, _rx, _ry, _tilt) = (centre, rx, ry, tilt);
                Stretch = Stretch.None;
            }

            internal static Geometry Pass(Point centre, double rx, double ry, double tilt) => new EllipseGeometry
            {
                Center = centre, RadiusX = rx, RadiusY = ry,
                Transform = new MatrixTransform(Matrix.CreateTranslation(-centre.X, -centre.Y)
                    * Matrix.CreateRotation(tilt * Math.PI / 180) * Matrix.CreateTranslation(centre.X, centre.Y)),
            };

            protected override Geometry CreateDefiningGeometry() => Pass(_centre, _rx, _ry, _tilt);
        }

        /// <summary>WPF KeyGlyph (:477): the key's bow and bit, pressed into the sticker.</summary>
        private const string KeyGlyph =
            "M 8,0 A 8,8 0 1 0 8,16 A 8,8 0 1 0 8,0 Z M 8,4.5 A 3.5,3.5 0 1 0 8,11.5 A 3.5,3.5 0 1 0 8,4.5 Z M 15,5.5 H 42 V 11 H 38.5 V 8.5 H 34.5 V 12.5 H 30.5 V 8.5 H 15 Z";

        /// <summary>WPF Sticker (:704-721): the day it opens, a gold foil sticker tilted -7 degrees with the key pressed
        /// into it. WPF's DropShadowEffect (black, blur 4, depth 1 at 315 degrees, 0.4) is the BoxShadow it draws.
        /// Its brushes are made per sticker (one a sheet), never static.</summary>
        private static Border Sticker() => new()
        {
            Width = 30, Height = 19, CornerRadius = new CornerRadius(4), Background = Foil(),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x80, 0xFF, 0xF4, 0xC0)), BorderThickness = new Thickness(0.8),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = RelativePoint.Center, RenderTransform = new RotateTransform(-7),
            BoxShadow = new BoxShadows(new BoxShadow
            {
                OffsetX = Math.Cos(Math.PI / 4), OffsetY = Math.Sin(Math.PI / 4), Blur = 4, Color = Color.FromArgb(0x66, 0, 0, 0),
            }),
            Child = new Path
            {
                Data = Geometry.Parse(KeyGlyph), Fill = new SolidColorBrush(Color.FromRgb(0x4A, 0x32, 0x10)), Stretch = Stretch.Uniform,
                Width = 20, Height = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0.85,
            },
        };

        /// <summary>WPF MakeFoil (:723-738).</summary>
        private static LinearGradientBrush Foil() => new()
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromRgb(0xFF, 0xF0, 0xB0), 0),
                new GradientStop(Color.FromRgb(0xE0, 0xB0, 0x52), 0.45),
                new GradientStop(Color.FromRgb(0xB8, 0x86, 0x2E), 0.8),
                new GradientStop(Color.FromRgb(0xF3, 0xD2, 0x7A), 1),
            },
        };

        private static global::Avalonia.Media.Imaging.Bitmap? _calendarPadlock;
        private static bool _calendarPadlockTried;

        /// <summary>WPF PadlockMask (:740-749): the shipped padlock art (LockTitle.PadlockArt, loose under Resources/), read
        /// once; a brush per stamp. Missing art leaves the stamp empty, as WPF's failed load does.</summary>
        private static ImageBrush PadlockMask()
        {
            if (!_calendarPadlockTried)
            {
                _calendarPadlockTried = true;
                try
                {
                    using var art = Helpers.ShippedAsset.TryOpen(LockTitle.PadlockArt);
                    if (art != null) _calendarPadlock = new global::Avalonia.Media.Imaging.Bitmap(art);
                }
                catch (Exception ex) { Serilog.Log.Debug(ex, "calendar padlock art"); }
            }
            return new ImageBrush(_calendarPadlock) { Stretch = Stretch.Uniform };
        }
    }
}
