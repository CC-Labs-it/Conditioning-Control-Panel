using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Transformation;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Season;
using ConditioningControlPanel.Services.Super.Draw;
using ConditioningControlPanel.SuperCore;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

/// <summary>PORTED from ConditioningControlPanel/Windows/PromoCardWindow.YearOne.cs: Year One face of the
/// holiday card (Sparkles, Prime pass, Year One set preview, and "Wear them" when the set came with it).</summary>
public partial class PromoCardWindow
{
    private const double FrameBox = 98, AvatarShare = 0.78, DeckW = 84, DeckH = 110;
    private const int DeckScale = 3;
    private DeckLookDraw? _yearOneDeck; private SKBitmap? _yearOneSk; private WriteableBitmap? _yearOneBmp; private Image? _yearOneDeckImg; private double _yearOneDrawn = -1;
    private SKImage? _yearOneFace; private bool _yearOneCredit;
    private YearOnePresent? SafePresent() { try { return _holiday?.Present(); } catch { return null; } }
    internal static string ShortDay(DateTime day) => Loc.Culture is { TwoLetterISOLanguageName: "ja" or "ko" or "zh" } c
        ? day.ToString(c.DateTimeFormat.MonthDayPattern, c) : Loc.Date(day, "d MMM");

    private void DrawYearOne(YearOnePresent p)
    {
        TagText.Text = Loc.Get("year_one_card_tag");
        // Keep the stamp and close button above the date range in every language.
        (TagStamp.VerticalAlignment, TagStamp.Margin) = (VerticalAlignment.Top, new Thickness(16, 13, 0, 0));
        HookText.Inlines?.Clear();
        (HookText.Text, HookText.FontSize, HookText.LineHeight, HookText.Margin) = (Loc.Get("year_one_card_dates"), 25, 30, new Thickness(8, 30, 8, 0));
        MessageText.Text = string.Empty;
        MessageText.Inlines = new InlineCollection { new Run(Loc.Get("year_one_card_line1")), new LineBreak(), new Run(Loc.Get("year_one_card_line2")), new LineBreak(), new Run(Loc.Get("year_one_card_signed")) { FontStyle = FontStyle.Italic } };
        // LayoutTransformControl shrinks through its child's RenderTransform, the same property her entrance pop writes. The plain
        // grid between them keeps the two apart: without it she came back full size and the smaller box cut her off.
        if (_emi != null && _emi.Parent == HeroBox) { HeroBox.Children.Remove(_emi); HeroBox.Children.Add(new LayoutTransformControl { LayoutTransform = new ScaleTransform(0.58, 0.58), Child = new Grid { Children = { _emi } } }); (HeroBox.Width, HeroBox.Height) = (EmiWidth * 0.58, EmiWidth * 869 / 859 * 0.58); }
        HeroRow.Margin = new Thickness(0, 2, 0, 0);
        MenuStack.Children.Clear();
        MenuStack.Children.Add(WrappedLine());
        if (p.Sparkles > 0)
            MenuStack.Children.Add(Tilted(Reward(new Views.Controls.SparkleStar { Width = 26, Height = 26 },
                string.Format(CultureInfo.CurrentCulture, Loc.Get("year_one_card_sparkles"), p.Sparkles.ToString("N0", Loc.Culture)), Loc.Get("year_one_card_in_wallet"), Gold, Ink), -1.2, -10, 0));
        if (p.PrimeUntil is { } until)
            MenuStack.Children.Add(Tilted(Reward(TicketIcon(), Loc.Get("year_one_card_pass"),
                string.Format(CultureInfo.CurrentCulture, Loc.Get("year_one_card_until"), ShortDay(until.ToLocalTime())), Violet, Colors.White), 1.1, 12, 12));
        MenuStack.Children.Add(Tilted(SetPlate(p), -0.7, 0, 16));
        if (p.Set && _holiday!.Wear != null)
        {
            // WPF PromoCardWindow.YearOne.cs:98-107: the two buttons share a row, the card has to fit a small laptop screen
            var wearLabel = Loc.Get("year_one_card_wear");
            var wear = Clickable(Pill(wearLabel, null, Pink, Plum, 46, 20, 11.5, new Thickness(24, 0, 24, 0)).Visual, 1.2, 0, OnYearOneWear, wearLabel, 0);
            var later = Clickable(NotNowPill(), -0.6, 0, () => Leave(record: true), Loc.Get("promo_not_now"), 0);
            (later.Margin, later.VerticalAlignment) = (new Thickness(14, 0, 0, 0), VerticalAlignment.Center);
            MenuStack.Children.Add(new StackPanel { Name = "YearOneButtons", Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 0), Children = { wear, later } });
        }
        else
        {
            var close = Loc.Get("holiday_card_close");
            MenuStack.Children.Add(Clickable(Pill(close, null, Pink, Plum, 46, 20, 11.5, new Thickness(26, 0, 26, 0)).Visual, 1.0, 0, () => Leave(record: true), close, 16));
        }
    }

    private void OnYearOneWear()
    {
        try { _holiday?.Wear?.Invoke(); }
        catch (Exception ex) { Serilog.Log.Debug("Year One wear: {E}", ex.Message); }
        Leave(record: false);
    }

    private static Control WrappedLine()
    {
        var pts = new List<Point>(61);
        for (var i = 0; i <= 60; i++) { double a = i / 60.0 * 5 * Math.PI, r = 1.2 + 8.3 * i / 60.0; pts.Add(new Point(10.5 + r * Math.Cos(a), 10.5 + r * Math.Sin(a))); }
        return new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 14), Children = {
            Text(Loc.Get("year_one_card_wrapped"), Round, 18, FontWeight.SemiBold, Ink, new Thickness(0, 0, 7, 1)),
            new global::Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M 10,18 C 4,13 0,9.5 0,5.5 C 0,2.3 2.4,0 5.3,0 C 7.3,0 9,1.1 10,2.8 C 11,1.1 12.7,0 14.7,0 C 17.6,0 20,2.3 20,5.5 C 20,9.5 16,13 10,18 Z"), Fill = new SolidColorBrush(Color.FromRgb(0xE8, 0x34, 0x4E)), Width = 20, Height = 18, Stretch = Stretch.Fill, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 5, 0) },
            new Polyline { Points = pts, Stroke = new SolidColorBrush(Violet), StrokeThickness = 2.6, Width = 21, Height = 21, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, VerticalAlignment = VerticalAlignment.Center },
        } };
    }

    private static Control Reward(Control icon, string label, string meta, Color fill, Color on)
    {
        (icon.Margin, icon.VerticalAlignment) = (new Thickness(0, 0, 9, 0), VerticalAlignment.Center);
        var line = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { icon, Text(label, Round, 19, FontWeight.SemiBold, on, new Thickness(0, 0, 0, 1)), new Border { Margin = new Thickness(10, 0, 0, 0), Padding = new Thickness(9, 2, 9, 3), CornerRadius = new CornerRadius(99), VerticalAlignment = VerticalAlignment.Center, Background = new SolidColorBrush(Color.FromArgb(0x2E, on.R, on.G, on.B)), Child = Text(meta, Round, 11.5, FontWeight.SemiBold, on, default) } } };
        var r = new CornerRadius(26);
        return new Grid { Height = 52, Children = { new Border { CornerRadius = r, Background = HardShadow, RenderTransform = TransformOperations.Parse("translate(2px, 4px)") }, new Border { CornerRadius = r, Background = new SolidColorBrush(fill), BorderBrush = Brushes.White, BorderThickness = new Thickness(3), Padding = new Thickness(14, 0, 12, 0), Child = line } } };
    }

    private static Control TicketIcon() => new Canvas { Width = 30, Height = 20, Children = {
        new global::Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M 3,0 L 27,0 Q 30,0 30,3 L 30,6 A 4,4 0 0 0 30,14 L 30,17 Q 30,20 27,20 L 3,20 Q 0,20 0,17 L 0,14 A 4,4 0 0 0 0,6 L 0,3 Q 0,0 3,0 Z"), Fill = Brushes.White },
        new Line { StartPoint = new Point(20, 3), EndPoint = new Point(20, 17), Stroke = new SolidColorBrush(Violet), StrokeThickness = 1.6, StrokeDashArray = new AvaloniaList<double> { 1.6, 1.4 } },
        new global::Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M 10,4.5 L 11.6,8.2 15.4,8.5 12.5,11 13.5,14.8 10,12.7 6.5,14.8 7.5,11 4.6,8.5 8.4,8.2 Z"), Fill = new SolidColorBrush(Violet) },
    } };

    private Control SetPlate(YearOnePresent p)
    {
        var pictures = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Opacity = p.Set ? 1 : 0.62, Children = { FramePreview(), DeckPreview() } };
        var name = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0), Children = { Text(Loc.Get("year_one_card_set"), Round, 19, FontWeight.SemiBold, Ink, default), new Border { Margin = new Thickness(9, 1, 0, 0), Padding = new Thickness(7, 2, 7, 1), CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Center, BorderBrush = new SolidColorBrush(Stamp), BorderThickness = new Thickness(1.6), RenderTransform = TransformOperations.Parse("rotate(-3deg)"), Child = Text(Loc.Get("year_one_card_never_sold"), Mono, 10.5, FontWeight.Bold, Stamp, default) } } };
        var line = new TextBlock { Text = p.Set ? Loc.Get("year_one_card_set_owned") : string.Format(CultureInfo.CurrentCulture, Loc.Get("year_one_card_set_later"), ShortDay(p.SetBy.ToUniversalTime())), FontFamily = Round, FontSize = 13, Foreground = new SolidColorBrush(Slate), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(4, 4, 4, 0), MaxWidth = 300 };
        var stack = new StackPanel { Children = { pictures, name, line } };
        var g = new Grid { Width = 340 };
        if (p.Set) { g.Children.Add(new Border { CornerRadius = new CornerRadius(20), Background = HardShadow, RenderTransform = TransformOperations.Parse("translate(3px, 5px)") }); g.Children.Add(new Border { CornerRadius = new CornerRadius(20), Background = Brushes.White, BorderBrush = new SolidColorBrush(Ink), BorderThickness = new Thickness(3), Padding = new Thickness(12, 10, 12, 12), Child = stack }); }
        else { g.Children.Add(new Rectangle { RadiusX = 20, RadiusY = 20, Fill = new SolidColorBrush(Color.FromArgb(0xD1, Paper.R, Paper.G, Paper.B)), Stroke = new SolidColorBrush(Slate), StrokeThickness = 2.5, StrokeDashArray = new AvaloniaList<double> { 2.4, 1.6 } }); g.Children.Add(new Border { Padding = new Thickness(14, 12, 14, 14), Child = stack }); }
        return g;
    }

    private Control FramePreview()
    {
        IBrush face = AvatarFace(_holiday!);
        double avatar = FrameBox * AvatarShare;
        return new Grid { Width = FrameBox, Height = FrameBox, Margin = new Thickness(0, 0, 14, 0), Children = { new Ellipse { Width = avatar, Height = avatar, Fill = face, Stroke = new SolidColorBrush(Color.FromRgb(0xFF, 0x69, 0xB4)), StrokeThickness = Math.Max(1, avatar * 0.0288), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }, YearOneFrame() } };
    }

    /// <summary>WPF FramePreview (PromoCardWindow.YearOne.cs:276-298): the player's face inside the Year One frame, the picture
    /// already in memory first, else the avatar file (decoded 256 wide), else a plum disc.</summary>
    internal static IBrush AvatarFace(Platform.HolidayCardModel model)
    {
        IBrush face = new SolidColorBrush(Color.FromRgb(0x3A, 0x23, 0x50));
        try
        {
            if (model.AvatarImage() is { } image) return new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            if (model.Avatar() is { Length: > 0 } path)
            {
                using var file = System.IO.File.OpenRead(path);
                return new ImageBrush(Bitmap.DecodeToWidth(file, 256)) { Stretch = Stretch.UniformToFill };
            }
        }
        catch (Exception ex) { Serilog.Log.Debug("Year One avatar: {E}", ex.Message); }
        return face;
    }

    /// <summary>WPF PromoCardWindow.YearOne.cs:307-310: the Year One frame lives on the preview (ProfileFrameArt).</summary>
    private Image YearOneFrame()
    {
        var frame = new Image { Width = FrameBox, Height = FrameBox, Stretch = Stretch.Fill, IsHitTestVisible = false };
        try { Helpers.ProfileFrameArt.Attach(frame, FrameCore.ProfileFrames.YearOne, FrameBox); }
        catch (Exception ex) { Serilog.Log.Debug("Year One frame: {E}", ex.Message); }
        return frame;
    }

    private Control DeckPreview()
    {
        var img = _yearOneDeckImg = new Image { Width = DeckW, Height = DeckH, Stretch = Stretch.Fill, VerticalAlignment = VerticalAlignment.Center };
        try
        {
            _yearOneDeck ??= new DeckLookDraw();
            int w = (int)(DeckW * DeckScale), h = (int)(DeckH * DeckScale);
            _yearOneSk ??= new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
            _yearOneBmp ??= new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), global::Avalonia.Platform.PixelFormat.Bgra8888, global::Avalonia.Platform.AlphaFormat.Premul);
            if (_yearOneFace == null && _holiday!.DeckFace() is { Length: > 0 } path)
            {
                // WPF PromoCardWindow.YearOne.cs:325-338: the picture, decoded once, Bgra8888.
                using var decoded = SKBitmap.Decode(path);
                if (decoded != null)
                {
                    using var bgra = decoded.Copy(SKColorType.Bgra8888);
                    _yearOneFace = SKImage.FromBitmap(bgra);
                    _yearOneCredit = _holiday.DeckFaceCredit;
                }
            }
            RenderDeckCorner(0.8); img.Source = _yearOneBmp;
        }
        catch (Exception ex) { Serilog.Log.Debug("Year One deck: {E}", ex.Message); }
        return img;
    }

    private void RenderDeckCorner(double t)
    {
        if (_yearOneSk == null || _yearOneBmp == null || _yearOneDeck == null) return;
        const float radius = 16, margin = 30;
        var card = new SKRect(margin, margin, _yearOneSk.Width - margin, _yearOneSk.Height - margin);
        using (var canvas = new SKCanvas(_yearOneSk)) using (var paint = new SKPaint { IsAntialias = true, Color = new SKColor(DeckLooks.Pink) })
        {
            canvas.Clear(SKColors.Transparent);
            int clip = canvas.Save();
            using (var rr = new SKRoundRect(card, radius)) canvas.ClipRoundRect(rr, antialias: true);
            if (_yearOneFace != null)
            {
                // WPF PromoCardWindow.YearOne.cs:356-362: the picture fills the card (uniform to fill, centred).
                float scale = Math.Max(card.Width / _yearOneFace.Width, card.Height / _yearOneFace.Height);
                float sw = card.Width / scale, sh = card.Height / scale;
                var src = new SKRect((_yearOneFace.Width - sw) / 2f, (_yearOneFace.Height - sh) / 2f, (_yearOneFace.Width + sw) / 2f, (_yearOneFace.Height + sh) / 2f);
                using var image = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.Medium };
                canvas.DrawImage(_yearOneFace, src, card, image);
            }
            else canvas.DrawRect(card, paint);
            float band = _yearOneDeck.DrawFrame(canvas, card, radius, DeckBack.YearOne, 255, t, Services.Safety.GentleVisuals.On);
            if (_yearOneCredit && _yearOneFace != null)
            {
                // WPF :368-377, the Deck's own mark in the same corner, inside the band (FlashLayer.DrawCredit).
                using var mark = new SKPaint { IsAntialias = true, TextAlign = SKTextAlign.Right, TextSize = 24, Typeface = SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default };
                float x = card.Right - band - 10, y = card.Bottom - band - 9;
                mark.Color = new SKColor(0, 0, 0, 153);
                canvas.DrawText(global::ConditioningControlPanel.Services.Fyp.Online.ScrolllerCreditRules.Mark, x + 2, y + 2, mark);
                mark.Color = new SKColor(255, 255, 255, 191);
                canvas.DrawText(global::ConditioningControlPanel.Services.Fyp.Online.ScrolllerCreditRules.Mark, x, y, mark);
            }
            canvas.RestoreToCount(clip);
            _yearOneDeck.DrawGiltSparks(canvas, card, 255, t);
        }
        using (var fb = _yearOneBmp.Lock()) using (var px = _yearOneSk.PeekPixels()) px.ReadPixels(_yearOneSk.Info, fb.Address, fb.RowBytes);
        _yearOneDeckImg?.InvalidateVisual(); _yearOneDrawn = t;
    }

    private void StepYearOne(double seconds) { if (_holidayFace == HolidayFace.YearOne && _yearOneBmp != null && seconds - _yearOneDrawn >= 1 / 15.0) { try { RenderDeckCorner(seconds); } catch { } } }
    private void StopYearOne()
    {
        if (_yearOneDeckImg != null) _yearOneDeckImg.Source = null;
        _yearOneDeck?.Dispose(); _yearOneSk?.Dispose(); _yearOneBmp?.Dispose();
        _yearOneFace?.Dispose(); _yearOneFace = null;
        (_yearOneDeck, _yearOneSk, _yearOneBmp, _yearOneDeckImg) = (null, null, null, null);
    }
}
