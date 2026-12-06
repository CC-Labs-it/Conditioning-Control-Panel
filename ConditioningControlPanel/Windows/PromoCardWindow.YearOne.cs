using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using ConditioningControlPanel.FrameCore;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Season;
using ConditioningControlPanel.Services.Super.Draw;
using ConditioningControlPanel.SuperCore;
using SkiaSharp;

namespace ConditioningControlPanel;

/// <summary>
/// The Year One face of the holiday card (owner 2026-12-02): what the anniversary gift held, shown on the same
/// paper card the gift was opened from. A row per thing: the Sparkles, the Prime pass, and the Year One set (the
/// profile frame alive round the player's own avatar, a corner of a Deck card wearing the band). A paying account
/// owns the set and may wear it at once; a free account sees it dimmed with the date it can still be earned by.
/// The card stays until the player closes it. Its words live in the ten language files (<see cref="YearOneCopy"/>).
/// </summary>
public partial class PromoCardWindow
{
    /// <summary>The card's words, from the ten language files (keys <c>year_one_card_*</c>). The top five lines are
    /// the owner's own (2026-12-02); the rest he approved as drafted the same day.</summary>
    internal static class YearOneCopy
    {
        public static string Tag => Loc.Get("year_one_card_tag");
        public static string Dates => Loc.Get("year_one_card_dates");
        public static string Line1 => Loc.Get("year_one_card_line1");
        public static string Line2 => Loc.Get("year_one_card_line2");
        public static string Signed => Loc.Get("year_one_card_signed");
        public static string Wrapped => Loc.Get("year_one_card_wrapped");
        public static string Sparkles => Loc.Get("year_one_card_sparkles");
        public static string InWallet => Loc.Get("year_one_card_in_wallet");
        public static string Pass => Loc.Get("year_one_card_pass");
        public static string Until => Loc.Get("year_one_card_until");
        public static string Set => Loc.Get("year_one_card_set");
        public static string NeverSold => Loc.Get("year_one_card_never_sold");
        public static string SetOwned => Loc.Get("year_one_card_set_owned");
        public static string SetLater => Loc.Get("year_one_card_set_later");
        public static string Wear => Loc.Get("year_one_card_wear");
    }

    private const double FrameBox = 98, AvatarShare = 0.78, DeckW = 84, DeckH = 110;
    private const int DeckScale = 3;
    private ProfileFrameArt.Live? _yearOneFrame;
    private DeckLookDraw? _yearOneDeck;
    private SKBitmap? _yearOneSk;
    private SKImage? _yearOneFace;
    private WriteableBitmap? _yearOneBmp;
    private bool _yearOneCredit;
    private double _yearOneDrawn = -1;

    private YearOnePresent? SafePresent()
    {
        try { return _holiday?.Present(); } catch { return null; }
    }

    /// <summary>Draws the Year One face: the stamp, the title, one line, then a row per thing in the gift.</summary>
    private void DrawYearOne(YearOnePresent p)
    {
        TagText.Text = YearOneCopy.Tag;
        // the stamp moves to the top left on this face: the bottom row belongs to the two buttons
        TagStamp.VerticalAlignment = VerticalAlignment.Top;
        TagStamp.Margin = new Thickness(16, 22, 0, 0);
        // the year on one line, then the note with its signature in italics
        HookText.Text = YearOneCopy.Dates;
        HookText.FontSize = 25;
        HookText.LineHeight = 30;
        HookText.Margin = new Thickness(8, 4, 8, 0);
        MessageText.Text = string.Empty;
        MessageText.Inlines.Clear();
        MessageText.Inlines.Add(new Run(YearOneCopy.Line1));
        MessageText.Inlines.Add(new LineBreak());
        MessageText.Inlines.Add(new Run(YearOneCopy.Line2));
        MessageText.Inlines.Add(new LineBreak());
        MessageText.Inlines.Add(new Run(YearOneCopy.Signed) { FontStyle = FontStyles.Italic });
        // EMI steps back a little: the rows are the point of this face
        HeroBox.LayoutTransform = new ScaleTransform(0.58, 0.58);
        HeroRow.Margin = new Thickness(0, 2, 0, 0);

        MenuStack.Children.Clear();
        MenuStack.Children.Add(WrappedLine());
        var amount = p.Sparkles.ToString("N0", Loc.Culture);
        // a card for the set alone (earned by a later subscription) holds no Sparkles
        if (p.Sparkles > 0)
            MenuStack.Children.Add(Tilted(Reward(StarIcon(26), string.Format(CultureInfo.CurrentCulture, YearOneCopy.Sparkles, amount), YearOneCopy.InWallet, Gold, Ink), -1.2, -10, 0));
        if (p.PrimeUntil is { } until)
            MenuStack.Children.Add(Tilted(Reward(TicketIcon(), YearOneCopy.Pass,
                string.Format(CultureInfo.CurrentCulture, YearOneCopy.Until, ShortDay(until.ToLocalTime())), Violet, Colors.White), 1.1, 12, 12));
        MenuStack.Children.Add(Tilted(SetPlate(p), -0.7, 0, 16));

        if (p.Set && _holiday!.Wear != null)
        {
            // the two buttons share a row: the card has to fit a small laptop screen
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 0) };
            var wear = Clickable(Pill(YearOneCopy.Wear, null, Pink, Plum, 46, 20, 11.5, new Thickness(24, 0, 24, 0)).Visual, 1.2, 0, OnYearOneWear, YearOneCopy.Wear, 0);
            var later = Clickable(NotNowPill(), -0.6, 0, OnNotNow, Loc.Get("promo_not_now"), 0);
            later.Margin = new Thickness(14, 0, 0, 0);
            later.VerticalAlignment = VerticalAlignment.Center;
            buttons.Children.Add(wear);
            buttons.Children.Add(later);
            MenuStack.Children.Add(buttons);
        }
        else
        {
            var label = Loc.Get("holiday_card_close");
            MenuStack.Children.Add(Clickable(Pill(label, null, Pink, Plum, 46, 20, 11.5, new Thickness(26, 0, 26, 0)).Visual, 1.0, 0, OnNotNow, label, 16));
        }
    }

    /// <summary>"We wrapped a little gift for you", a red heart and a spiral after it (WPF text has no colour
    /// emoji, so the two are drawn at the text's size).</summary>
    private FrameworkElement WrappedLine()
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 14) };
        line.Children.Add(Text(YearOneCopy.Wrapped, Round, 18, FontWeights.SemiBold, Ink, new Thickness(0, 0, 7, 1)));
        line.Children.Add(new Path
        {
            Data = Geometry.Parse("M 10,18 C 4,13 0,9.5 0,5.5 C 0,2.3 2.4,0 5.3,0 C 7.3,0 9,1.1 10,2.8 C 11,1.1 12.7,0 14.7,0 C 17.6,0 20,2.3 20,5.5 C 20,9.5 16,13 10,18 Z"),
            Fill = Frozen(new SolidColorBrush(Rgb(0xE8, 0x34, 0x4E))), Width = 20, Height = 18, Stretch = Stretch.Fill,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 5, 0),
        });
        // the spiral: two and a half turns, opening outward
        var points = new PointCollection();
        for (var i = 0; i <= 60; i++)
        {
            double a = i / 60.0 * 2.5 * 2 * Math.PI, r = 1.2 + 8.3 * i / 60.0;
            points.Add(new Point(10.5 + r * Math.Cos(a), 10.5 + r * Math.Sin(a)));
        }
        line.Children.Add(new Polyline
        {
            Points = points, Stroke = Frozen(new SolidColorBrush(Violet)), StrokeThickness = 2.6, Width = 21, Height = 21,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return line;
    }

    /// <summary>"5 Jan" in the app's language. Japanese, Korean and Chinese write the month first and take their
    /// own month-day pattern, where "d MMM" would read "5 1月".</summary>
    internal static string ShortDay(DateTime day)
    {
        var culture = Loc.Culture;
        return culture.TwoLetterISOLanguageName is "ja" or "ko" or "zh"
            ? day.ToString(culture.DateTimeFormat.MonthDayPattern, culture)
            : Loc.Date(day, "d MMM");
    }

    private void OnYearOneWear(object sender, RoutedEventArgs e)
    {
        try { _holiday?.Wear?.Invoke(); }
        catch (Exception ex) { App.Logger?.Debug("Year One wear: {E}", ex.Message); }
        Leave(record: false);
    }

    /// <summary>A reward row in the menu's hand: a pill in a white ring with a hard shadow, a picture, the thing,
    /// and a small tag saying where it went.</summary>
    private FrameworkElement Reward(FrameworkElement icon, string label, string meta, Color fill, Color on)
    {
        const double height = 46;
        var line = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        icon.Margin = new Thickness(0, 0, 9, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(icon);
        line.Children.Add(Text(label, Round, 19, FontWeights.SemiBold, on, new Thickness(0, 0, 0, 1)));
        line.Children.Add(new Border
        {
            Margin = new Thickness(10, 0, 0, 0), Padding = new Thickness(9, 2, 9, 3), CornerRadius = new CornerRadius(99),
            VerticalAlignment = VerticalAlignment.Center, Background = Frozen(new SolidColorBrush(Color.FromArgb(0x2E, on.R, on.G, on.B))),
            Child = Text(meta, Round, 11.5, FontWeights.SemiBold, on, new Thickness(0)),
        });
        var r = (height + 6) / 2;
        var g = new Grid { Height = height + 6 };
        g.Children.Add(new Border { CornerRadius = new CornerRadius(r), Background = HardShadow, RenderTransform = new TranslateTransform(2, 4) });
        g.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(r), Background = Frozen(new SolidColorBrush(fill)), BorderBrush = Brushes.White,
            BorderThickness = new Thickness(3), Padding = new Thickness(14, 0, 12, 0), Child = line,
        });
        return g;
    }

    /// <summary>The one Sparkles star, the wallet's own picture.</summary>
    private static FrameworkElement StarIcon(double size)
    {
        var img = new Image { Width = size, Height = size, Stretch = Stretch.Uniform };
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri("pack://application:,,,/Resources/features/sparkle_star.png", UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            img.Source = bmp;
        }
        catch (Exception ex) { App.Logger?.Debug("Year One star: {E}", ex.Message); }
        return img;
    }

    /// <summary>A small admission ticket: a rounded slip with a bite out of each short side and a tear line.</summary>
    private static FrameworkElement TicketIcon()
    {
        var c = new Canvas { Width = 30, Height = 20 };
        c.Children.Add(new Path
        {
            Data = Geometry.Parse("M 3,0 L 27,0 Q 30,0 30,3 L 30,6 A 4,4 0 0 0 30,14 L 30,17 Q 30,20 27,20 L 3,20 Q 0,20 0,17 L 0,14 A 4,4 0 0 0 0,6 L 0,3 Q 0,0 3,0 Z"),
            Fill = Brushes.White,
        });
        c.Children.Add(new Line { X1 = 20, Y1 = 3, X2 = 20, Y2 = 17, Stroke = Frozen(new SolidColorBrush(Violet)), StrokeThickness = 1.6, StrokeDashArray = new DoubleCollection { 1.6, 1.4 } });
        c.Children.Add(new Path { Data = Geometry.Parse("M 10,4.5 L 11.6,8.2 15.4,8.5 12.5,11 13.5,14.8 10,12.7 6.5,14.8 7.5,11 4.6,8.5 8.4,8.2 Z"), Fill = Frozen(new SolidColorBrush(Violet)) });
        return c;
    }

    /// <summary>The set's plate: the frame alive round the player's avatar, a corner of a Deck card wearing the
    /// band, the name and one line. Owned = an ink card; not yet = the same card dimmed inside a dashed outline.</summary>
    private FrameworkElement SetPlate(YearOnePresent p)
    {
        var pictures = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        pictures.Children.Add(FramePreview());
        pictures.Children.Add(DeckPreview());
        if (!p.Set) pictures.Opacity = 0.62;

        var name = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        name.Children.Add(Text(YearOneCopy.Set, Round, 19, FontWeights.SemiBold, Ink, new Thickness(0)));
        name.Children.Add(new Border
        {
            Margin = new Thickness(9, 1, 0, 0), Padding = new Thickness(7, 2, 7, 1), CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Center,
            BorderBrush = Frozen(new SolidColorBrush(Stamp)), BorderThickness = new Thickness(1.6), RenderTransform = new RotateTransform(-3),
            Child = Text(YearOneCopy.NeverSold, Mono, 10.5, FontWeights.Bold, Stamp, new Thickness(0)),
        });

        var line = new TextBlock
        {
            Text = p.Set ? YearOneCopy.SetOwned : string.Format(CultureInfo.CurrentCulture, YearOneCopy.SetLater, ShortDay(p.SetBy.ToUniversalTime())),
            FontFamily = Round, FontSize = 13, Foreground = Frozen(new SolidColorBrush(Slate)), TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center, Margin = new Thickness(4, 4, 4, 0), MaxWidth = 300,
        };

        var stack = new StackPanel();
        stack.Children.Add(pictures);
        stack.Children.Add(name);
        stack.Children.Add(line);

        var g = new Grid { Width = 340 };
        if (p.Set)
        {
            g.Children.Add(new Border { CornerRadius = new CornerRadius(20), Background = HardShadow, RenderTransform = new TranslateTransform(3, 5) });
            g.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(20), Background = Brushes.White, BorderBrush = Frozen(new SolidColorBrush(Ink)),
                BorderThickness = new Thickness(3), Padding = new Thickness(12, 10, 12, 12), Child = stack,
            });
        }
        else
        {
            g.Children.Add(new Rectangle
            {
                RadiusX = 20, RadiusY = 20, Fill = Frozen(new SolidColorBrush(Color.FromArgb(0xD1, Paper.R, Paper.G, Paper.B))),
                Stroke = Frozen(new SolidColorBrush(Slate)), StrokeThickness = 2.5, StrokeDashArray = new DoubleCollection { 2.4, 1.6 },
            });
            g.Children.Add(new Border { Padding = new Thickness(14, 12, 14, 14), Child = stack });
        }
        return g;
    }

    /// <summary>The Year One frame, alive, round the player's avatar (a plum disc when there is no picture).</summary>
    private FrameworkElement FramePreview()
    {
        var box = new Grid { Width = FrameBox, Height = FrameBox, Margin = new Thickness(0, 0, 14, 0) };
        Brush face = Frozen(new SolidColorBrush(Color.FromRgb(0x3A, 0x23, 0x50)));
        try
        {
            var image = _holiday!.AvatarImage();
            var path = image == null ? _holiday.Avatar() : null;
            if (image != null)
            {
                var own = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
                if (own.CanFreeze) own.Freeze();
                face = own;
            }
            if (!string.IsNullOrEmpty(path))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 256;
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                face = Frozen(new ImageBrush(bmp) { Stretch = Stretch.UniformToFill });
            }
        }
        catch (Exception ex) { App.Logger?.Debug("Year One avatar: {E}", ex.Message); }
        double avatar = FrameBox * AvatarShare;
        box.Children.Add(new Ellipse
        {
            Width = avatar, Height = avatar, Fill = face, Stroke = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0x69, 0xB4))),
            StrokeThickness = Math.Max(1, avatar * 0.0288), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        });
        var frame = new Image { Width = FrameBox, Height = FrameBox, Stretch = Stretch.Fill, IsHitTestVisible = false };
        try { _yearOneFrame = new ProfileFrameArt.Live(frame, ProfileFrames.YearOne, FrameBox); }
        catch (Exception ex) { App.Logger?.Debug("Year One frame: {E}", ex.Message); }
        box.Children.Add(frame);
        return box;
    }

    /// <summary>A small Deck card wearing the band, drawn by the Deck's own band renderer at three times the size.</summary>
    private FrameworkElement DeckPreview()
    {
        var img = new Image { Width = DeckW, Height = DeckH, Stretch = Stretch.Fill, VerticalAlignment = VerticalAlignment.Center };
        try
        {
            _yearOneDeck ??= new DeckLookDraw();
            int w = (int)(DeckW * DeckScale), h = (int)(DeckH * DeckScale);
            _yearOneSk ??= new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
            _yearOneBmp ??= new WriteableBitmap(w, h, 96 * DeckScale, 96 * DeckScale, PixelFormats.Pbgra32, null);
            if (_yearOneFace == null)
            {
                var path = _holiday!.DeckFace();
                if (!string.IsNullOrEmpty(path))
                {
                    using var decoded = SKBitmap.Decode(path);
                    if (decoded != null)
                    {
                        using var bgra = decoded.Copy(SKColorType.Bgra8888);
                        _yearOneFace = SKImage.FromBitmap(bgra);
                        _yearOneCredit = _holiday.DeckFaceCredit;
                    }
                }
            }
            RenderDeckCorner(0.8);
            img.Source = _yearOneBmp;
        }
        catch (Exception ex) { App.Logger?.Debug("Year One deck: {E}", ex.Message); }
        return img;
    }

    private void RenderDeckCorner(double t)
    {
        if (_yearOneSk == null || _yearOneBmp == null || _yearOneDeck == null) return;
        int w = _yearOneSk.Width, h = _yearOneSk.Height;
        // the whole card, with room round it for the sparkles that leave it
        const float radius = 16, margin = 30;
        var card = new SKRect(margin, margin, w - margin, h - margin);
        using (var canvas = new SKCanvas(_yearOneSk))
        using (var paint = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.Medium })
        {
            canvas.Clear(SKColors.Transparent);
            int clip = canvas.Save();
            using (var rr = new SKRoundRect(card, radius)) canvas.ClipRoundRect(rr, antialias: true);
            if (_yearOneFace != null)
            {
                float scale = Math.Max(card.Width / _yearOneFace.Width, card.Height / _yearOneFace.Height);
                float sw = card.Width / scale, sh = card.Height / scale;
                var src = new SKRect((_yearOneFace.Width - sw) / 2f, (_yearOneFace.Height - sh) / 2f, (_yearOneFace.Width + sw) / 2f, (_yearOneFace.Height + sh) / 2f);
                canvas.DrawImage(_yearOneFace, src, card, paint);
            }
            else
            {
                paint.Color = new SKColor(DeckLooks.Pink);
                canvas.DrawRect(card, paint);
            }
            float band = _yearOneDeck.DrawFrame(canvas, card, radius, DeckBack.YearOne, 255, t, Services.Safety.GentleVisuals.On);
            if (_yearOneCredit && _yearOneFace != null)
            {
                // the Deck's own mark, in the same corner, inside the band (FlashLayer.DrawCredit)
                using var mark = new SKPaint { IsAntialias = true, TextAlign = SKTextAlign.Right, TextSize = 24, Typeface = SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default };
                float x = card.Right - band - 10, y = card.Bottom - band - 9;
                mark.Color = new SKColor(0, 0, 0, 153);
                canvas.DrawText(Services.Video.ScrolllerCredit.Mark, x + 2, y + 2, mark);
                mark.Color = new SKColor(255, 255, 255, 191);
                canvas.DrawText(Services.Video.ScrolllerCredit.Mark, x, y, mark);
            }
            canvas.RestoreToCount(clip);
            _yearOneDeck.DrawGiltSparks(canvas, card, 255, t);
        }
        _yearOneBmp.WritePixels(new Int32Rect(0, 0, w, h), _yearOneSk.GetPixels(), _yearOneSk.ByteCount, _yearOneSk.RowBytes);
        _yearOneDrawn = t;
    }

    /// <summary>On the card's ambient clock: the band moves (15 pictures a second is plenty at this size). The frame
    /// keeps its own time.</summary>
    private void StepYearOne(double seconds)
    {
        if (_holidayFace != HolidayFace.YearOne || _yearOneBmp == null) return;
        if (seconds - _yearOneDrawn < 1 / 15.0) return;
        try { RenderDeckCorner(seconds); } catch { }
    }

    private void StopYearOne()
    {
        try { _yearOneFrame?.Detach(); } catch { }
        _yearOneFrame = null;
        _yearOneDeck?.Dispose(); _yearOneDeck = null;
        _yearOneFace?.Dispose(); _yearOneFace = null;
        _yearOneSk?.Dispose(); _yearOneSk = null;
        _yearOneBmp = null;
    }
}
