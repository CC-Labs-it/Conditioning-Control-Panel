using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using ConditioningControlPanel.Services.Billboard;
using ConditioningControlPanel.Services.Billboard.Promo;

namespace ConditioningControlPanel.Controls.Billboard
{
    /// <summary>
    /// The partner offer's art: the picture over the card when there is one, a dark pool of the
    /// card's hue when there is not, and the code on a paper ticket bottom right. Still on purpose,
    /// so the card reads as a notice and never competes with the live ones.
    /// </summary>
    public sealed class PromoArtView : Grid, IBillboardArtView, IAccentedArt
    {
        private readonly Image _image = new() { Stretch = Stretch.UniformToFill };

        public PromoArtView(PromoArt? art)
        {
            IsHitTestVisible = false;
            ClipToBounds = true;
            Accent = Color.FromRgb(0xff, 0x4f, 0xa8);

            _image.Source = Load(art?.ImagePath);
            Children.Add(_image);
            if (!string.IsNullOrEmpty(art?.Code)) Children.Add(Ticket(art!.Code!));
        }

        /// <summary>True when a picture is up (tests).</summary>
        internal bool HasPicture => _image.Source != null;

        public Color Accent
        {
            set => Background = new RadialGradientBrush(
                Color.FromRgb((byte)(value.R * 0.38), (byte)(value.G * 0.38), (byte)(value.B * 0.38)), Color.FromRgb(0x0c, 0x0d, 0x1a))
            {
                Center = new Point(0.74, 0.42), GradientOrigin = new Point(0.74, 0.42), RadiusX = 0.7, RadiusY = 0.9,
            };
        }

        public void Play() { }

        public void Pause() { }

        public void Release() => _image.Source = null;

        public void Touch(Point normalized) { }

        private static UIElement Ticket(string code)
        {
            var ink = new SolidColorBrush(Color.FromRgb(0x1d, 0x1b, 0x24));
            var paper = new Grid();
            paper.Children.Add(new Rectangle
            {
                Fill = new SolidColorBrush(Color.FromRgb(0xf7, 0xf5, 0xef)),
                Stroke = ink, StrokeThickness = 2, StrokeDashArray = new DoubleCollection { 4, 3 }, RadiusX = 8, RadiusY = 8,
            });
            paper.Children.Add(new TextBlock
            {
                Text = code,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New"),
                FontSize = 24,
                FontWeight = FontWeights.Bold,
                Foreground = ink,
                Margin = new Thickness(18, 9, 18, 10),
            });
            return new Viewbox
            {
                Child = paper,
                StretchDirection = StretchDirection.DownOnly,
                MaxWidth = 300,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 28, 28),
                RenderTransform = new RotateTransform(-3),
                RenderTransformOrigin = new Point(0.5, 0.5),
            };
        }

        private static BitmapImage? Load(string? path)
        {
            if (path == null) return null;
            try
            {
                using var file = new MemoryStream(File.ReadAllBytes(path));
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.StreamSource = file;
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 1280;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch (Exception ex)
            {
                App.Logger?.Debug("Promo spot picture did not load: {E}", ex.Message);
                return null;
            }
        }
    }
}
