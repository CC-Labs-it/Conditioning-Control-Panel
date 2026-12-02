using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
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
/// The card stays until the player closes it. DRAFT COPY: <see cref="YearOneCopy"/> is English only and waits for
/// the owner's words; it moves to the ten language files when he has approved them.
/// </summary>
public partial class PromoCardWindow
{
    /// <summary>Draft words, English only (see the class note).</summary>
    internal static class YearOneCopy
    {
        public const string Tag = "YEAR ONE";
        public const string Title = "We turned one";
        public const string BodyFree = "A whole year of this, and you showed up for the birthday. Today's gift is a bigger one.";
        public const string BodyPaying = "A whole year of this, and you paid for some of it. Today's gift is a bigger one.";
        public const string Sparkles = "+{0} Sparkles";
        public const string InWallet = "in your wallet";
        public const string Pass = "Prime for 14 days";
        public const string Until = "until {0}";
        public const string Set = "The Year One set";
        public const string NeverSold = "NEVER SOLD";
        public const string SetOwned = "A frame for your card and a band for your Deck. Yours for good.";
        public const string SetLater = "A frame for your card and a band for your Deck. Subscribe by {0} and it stays with you.";
        public const string Wear = "Wear them";
    }

    private const double FrameBox = 112, AvatarShare = 0.78, DeckW = 96, DeckH = 126;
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
        HookText.Text = YearOneCopy.Title;
        MessageText.Text = p.Set ? YearOneCopy.BodyPaying : YearOneCopy.BodyFree;
        // EMI steps back a little: the rows are the point of this face
        HeroBox.LayoutTransform = new ScaleTransform(0.7, 0.7);
        HeroRow.Margin = new Thickness(0, 2, 0, 0);

        MenuStack.Children.Clear();
        var amount = p.Sparkles.ToString("N0", Loc.Culture);
        MenuStack.Children.Add(Tilted(Reward(StarIcon(26), string.Format(CultureInfo.CurrentCulture, YearOneCopy.Sparkles, amount), YearOneCopy.InWallet, Gold, Ink), -1.2, -10, 0));
        if (p.PrimeUntil is { } until)
            MenuStack.Children.Add(Tilted(Reward(TicketIcon(), YearOneCopy.Pass,
                string.Format(CultureInfo.CurrentCulture, YearOneCopy.Until, Loc.Date(until.ToLocalTime(), "d MMM")), Violet, Colors.White), 1.1, 12, 12));
        MenuStack.Children.Add(Tilted(SetPlate(p), -0.7, 0, 16));

        if (p.Set && _holiday!.Wear != null)
        {
            MenuStack.Children.Add(Clickable(Pill(YearOneCopy.Wear, null, Pink, Plum, 48, 20, 11.5, new Thickness(26, 0, 26, 0)).Visual, 1.2, 0, OnYearOneWear, YearOneCopy.Wear, 16));
            MenuStack.Children.Add(Clickable(NotNowPill(), -0.6, 0, OnNotNow, Loc.Get("promo_not_now"), 12));
        }
        else
        {
            var label = Loc.Get("holiday_card_close");
            MenuStack.Children.Add(Clickable(Pill(label, null, Pink, Plum, 46, 20, 11.5, new Thickness(26, 0, 26, 0)).Visual, 1.0, 0, OnNotNow, label, 16));
        }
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
            Text = p.Set ? YearOneCopy.SetOwned : string.Format(CultureInfo.CurrentCulture, YearOneCopy.SetLater, Loc.Date(p.SetBy.ToLocalTime(), "d MMM")),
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
            var path = _holiday!.Avatar();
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
