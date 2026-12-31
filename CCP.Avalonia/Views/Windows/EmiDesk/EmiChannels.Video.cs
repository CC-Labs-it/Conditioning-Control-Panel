using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;

namespace ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;

public partial class EmiDeskWindow
{
    // WPF Services/EmiDesk/EmiChannels.cs:468-567: film strip with sprockets, play glyph, the file's name and scanlines.
    internal sealed class VideoPainter
    {
        private static readonly FontFamily PixelFont = ConditioningControlPanel.Avalonia.Platform.FontGuard.Startup.Family("avares://CCP.Avalonia/Resources/emi/fonts#Press Start 2P, Consolas, monospace");
        private readonly double _w, _h;
        private readonly List<Rectangle> _scan = new(6);

        private VideoPainter(double w, double h, string path) { _w = w; _h = h; Path = path; }

        // The tap plays THIS file (WPF EmiChannels.cs:236-243).
        internal string Path { get; }

        internal static VideoPainter? FromPath(double w, double h, string? path) =>
            path == null ? null : new VideoPainter(w, h, path);

        internal static VideoPainter? TryBuild(double w, double h) =>
            EmiOffers.RandomVideo() is { } path ? new VideoPainter(w, h, path) : null;

        internal void Attach(Canvas host)
        {
            host.Children.Add(new Rectangle
            {
                Width = _w, Height = _h, IsHitTestVisible = false,
                Fill = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    // WPF LinearGradientBrush(c1, c2, 45): the end point is (cos 45, sin 45), so the far
                    // corner sits in the full plum instead of the run ending exactly there.
                    EndPoint = new RelativePoint(Math.Cos(Math.PI / 4), Math.Sin(Math.PI / 4), RelativeUnit.Relative),
                    GradientStops = { new(Color.FromRgb(0x3A, 0x24, 0x50), 0), new(Color.FromRgb(0x8B, 0x2C, 0x6A), 1) }
                }
            });

            double hole = Math.Max(2, _h * 0.055);
            for (double x = hole; x < _w - hole; x += hole * 2.2)
            {
                AddGlassBox(host, x, hole * 0.5, hole, hole, "#F5F0E1", 0.35);
                AddGlassBox(host, x, _h - hole * 1.5, hole, hole, "#F5F0E1", 0.35);
            }

            double r = Math.Min(_w, _h) * 0.20;
            var disc = new Ellipse { Width = r * 2, Height = r * 2, Fill = new SolidColorBrush(Color.FromArgb(0x8C, 0, 0, 0)), IsHitTestVisible = false };
            Canvas.SetLeft(disc, _w / 2 - r); Canvas.SetTop(disc, _h / 2 - r);
            host.Children.Add(disc);

            host.Children.Add(new Polygon
            {
                Fill = Brush.Parse("#FF69B4"), IsHitTestVisible = false,
                Points = new List<Point>
                {
                    new(_w / 2 - r * 0.35, _h / 2 - r * 0.55),
                    new(_w / 2 + r * 0.60, _h / 2),
                    new(_w / 2 - r * 0.35, _h / 2 + r * 0.55)
                }
            });

            var name = new TextBlock
            {
                Text = EmiOffers.DisplayName(Path), FontFamily = PixelFont, FontSize = Math.Max(5, _h * 0.075),
                Foreground = Brush.Parse("#F5F0E1"), MaxWidth = Math.Max(1, _w - 6),
                TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false
            };
            Canvas.SetLeft(name, 3); Canvas.SetTop(name, _h - Math.Max(9, _h * 0.16));
            host.Children.Add(name);

            for (int i = 0; i < 6; i++)
                _scan.Add(AddGlassBox(host, 0, 0, _w, Math.Max(1.5, _h * 0.04), "#F5F0E1", 0.06));
        }

        internal void Tick(double ms)
        {
            double step = _h / _scan.Count, drift = (ms / 40.0) % step;
            for (int i = 0; i < _scan.Count; i++)
            {
                Canvas.SetTop(_scan[i], i * step + drift - step);
                _scan[i].Opacity = 0.04 + 0.03 * Math.Sin(ms / 300.0 + i);
            }
        }
    }
}
