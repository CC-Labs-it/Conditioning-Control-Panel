using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Announcements;
using ConditioningControlPanel.Services.EmiDesk;
using ConditioningControlPanel.Services.Season;

namespace ConditioningControlPanel;

/// <summary>
/// The holiday card (owner 2026-12-01, mockup concept 1): the paper promo card in winter clothes. EMI in
/// her pixel Santa hat is the hero, the menu is one button that opens today's gift, and after the 31st (or
/// whenever there is no gift to open) the card only says thanks. It answers no announcement, Escape and
/// panic close it at once, and the only sound is the gift jingle the claim itself plays through the winter
/// mute. Rules and the "once per winter" stamp: Services/Season/HolidayCard.cs.
/// </summary>
public partial class PromoCardWindow
{
    internal const string HolidayId = "holiday_card";
    private const double HolidayCardWidth = 420, EmiWidth = 176;

    /// <summary>What the card shows right now.</summary>
    internal enum HolidayFace { Gift, Opened, Thanks, YearOne }

    private readonly HolidayCardModel? _holiday;
    private HolidayFace _holidayFace = HolidayFace.Thanks;
    private YearOnePresent? _yearOneHeld;
    private bool _presentShown;
    private bool _holidayClaimed, _holidayFailed, _holidayWired;
    private Grid? _emi;
    private EmiFace? _emiFace;
    private ScaleTransform? _stampPop;
    private DispatcherTimer? _holidayLeave;
    private double _lastBlink;

    /// <summary>The state on the card (tests).</summary>
    internal HolidayFace HolidayState => _holidayFace;

    /// <summary>Opens the holiday card. One at a time: an open one is replaced.</summary>
    internal static void ShowHoliday(HolidayCardModel model)
    {
        foreach (var open in OpenCards.ToList())
            if (open._holiday != null) open.Leave(record: false, quick: true);
        NewHoliday(model).Show();
    }

    internal static PromoCardWindow NewHoliday(HolidayCardModel model)
    {
        var promo = new PromoCard(PromoCardRules.Layout, Loc.Get("holiday_card_tag"), Loc.Get("holiday_card_title"), null,
            Array.Empty<PromoRow>(), Array.Empty<Uri>(), null, null);
        return new PromoCardWindow(HolidayId, "", "", promo, null, null, model);
    }

    /// <summary>Turns the freshly built promo sheet into the holiday card. Runs once, from the constructor.</summary>
    private void BuildHoliday()
    {
        Card.Width = HolidayCardWidth;
        // room above the card for the snow cap on its top edge
        Root.Margin = new Thickness(14, 38, 24, 26);
        // settled snow belongs on the card's own edge, never on the pills inside it
        SnowEdges.SetLedge(Sheet, false);
        _messageSize = MessageText.FontSize;
        MessageText.SizeChanged += (_, e) => { if (e.WidthChanged) FitHolidayLines(); };

        // EMI first, then the title, then the plate
        Body.Children.Remove(HeroRow);
        Body.Children.Insert(0, HeroRow);
        HeroRow.Margin = new Thickness(0, 6, 0, 0);
        HookText.Margin = new Thickness(20, 4, 20, 0);
        TitleText.Visibility = Visibility.Collapsed;
        MessageScroll.Margin = new Thickness(0);
        MessageScroll.Visibility = Visibility.Visible;
        MessageScroll.MaxHeight = 176;
        CountdownPanel.Visibility = Visibility.Collapsed;

        double emiH = EmiWidth * 869 / 859;
        HeroBox.Width = EmiWidth;
        HeroBox.Height = emiH;
        HeroBox.Children.Clear();
        _emi = BuildEmi(EmiWidth, emiH);
        HeroBox.Visibility = _emi != null ? Visibility.Visible : Visibility.Collapsed;
        if (_emi != null) HeroBox.Children.Add(_emi);
        HeroLayout();

        // the spiral turns behind her, the sparkles sit where the narrower card has room
        double mid = (HolidayCardWidth - 6) / 2;
        Canvas.SetLeft(SpiralImage, mid - 543);
        Canvas.SetTop(SpiralImage, 24 + emiH * 0.52 - 543);
        SparkleLayer.Children.Clear();
        Sparkle(mid + 118, 58, 18, Gold); Sparkle(30, 132, 13, Violet); Sparkle(mid + 150, 214, 12, Pink);

        // TERMS: NONE, a red rubber stamp instead of the promo's ink tag
        TagStamp.Background = Frozen(new SolidColorBrush(Color.FromArgb(0xE6, Paper.R, Paper.G, Paper.B)));
        TagStamp.BorderBrush = Frozen(new SolidColorBrush(Stamp));
        TagStamp.BorderThickness = new Thickness(2);
        TagText.Foreground = Frozen(new SolidColorBrush(Stamp));
        _stampPop = new ScaleTransform();
        TagStamp.RenderTransformOrigin = new Point(0.5, 0.5);
        TagStamp.RenderTransform = new TransformGroup { Children = { _stampPop, new RotateTransform(-4) } };

        _holidayFace = HolidayCardRules.Kind(_holiday!.Today(), SafeStatus()) == HolidayCardKind.Gift ? HolidayFace.Gift : HolidayFace.Thanks;
        // a Year One card owed from a claim made elsewhere opens on its own face
        if (_holiday.StartOnPresent && SafePresent() is { } owed) { _yearOneHeld = owed; _holidayFace = HolidayFace.YearOne; }
        DrawHoliday();
        if (_holidayFace == HolidayFace.YearOne) { try { _emiFace?.Draw(Services.EmiDesk.EmiChains.SettleFace); } catch { } }
    }

    /// <summary>EMI as the desk draws her: the shipped body sprite, her face on the glass by the desk's own
    /// fractions (emi.css .emi-glass) and the pixel Santa hat from the winter hats. Null when the sprite is
    /// not on disk; the card then stands without a hero.</summary>
    private Grid? BuildEmi(double w, double h)
    {
        try
        {
            var path = _holiday!.Body();
            if (string.IsNullOrEmpty(path)) return null;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();

            var emi = new Grid { Width = w, Height = h, RenderTransformOrigin = new Point(0.5, 0.85), RenderTransform = new ScaleTransform() };
            var body = new Image { Source = bmp, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(body, BitmapScalingMode.NearestNeighbor);
            emi.Children.Add(body);
            _emiFace = new EmiFace
            {
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(w * 0.3446, h * 0.2946, 0, 0), Width = w * 0.4168, Height = h * 0.3763,
            };
            _emiFace.Draw("^_^");
            emi.Children.Add(_emiFace);
            var hat = new SantaHat
            {
                // the desk's anchor: the brim's middle on her CRT box (WinterHats.Dress)
                AnchorX = 575.0 / 859, AnchorY = 176.0 / 869, Pixel = true, Always = true,
                HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            };
            hat.Refresh(animate: false);
            emi.Children.Add(hat);
            Canvas.SetLeft(emi, 0);
            Canvas.SetTop(emi, 0);
            return emi;
        }
        catch (Exception ex)
        {
            App.Logger?.Debug("Holiday card EMI: {E}", ex.Message);
            _emiFace = null;
            return null;
        }
    }

    private WinterGiftStatus? SafeStatus()
    {
        try { return _holiday!.Status(); } catch { return null; }
    }

    /// <summary>Draws the plate and the menu for the current state.</summary>
    private void DrawHoliday()
    {
        if (_holidayFace == HolidayFace.YearOne && (_yearOneHeld ?? SafePresent()) is { } present) { DrawYearOne(present); return; }
        MessageText.Text = Loc.Get(_holidayFace == HolidayFace.Thanks ? "holiday_card_thanks_body" : "holiday_card_gift_body");
        FitHolidayLines();
        MenuStack.Children.Clear();
        var pad = new Thickness(24, 0, 24, 0);
        switch (_holidayFace)
        {
            case HolidayFace.Gift:
            {
                var label = Loc.Get("holiday_card_open_gift");
                MenuStack.Children.Add(Clickable(Pill(label, null, Pink, Plum, 50, 20, 11.5, pad).Visual, 1.3, 0, OnHolidayGift, label, 0));
                MenuStack.Children.Add(Clickable(NotNowPill(), -0.6, 0, OnNotNow, Loc.Get("promo_not_now"), 14));
                break;
            }
            case HolidayFace.Opened:
                MenuStack.Children.Add(Tilted(Pill(Loc.Get(SafeStatus() is { IsLastDay: true } ? "winter_gift_tip_last" : "winter_gift_tip_done"), null, Gold, Ink, 42, 15, 11.5, pad).Visual, -1.0, 0, 0));
                break;
            default:
            {
                var label = Loc.Get("holiday_card_close");
                MenuStack.Children.Add(Clickable(Pill(label, null, Pink, Plum, 46, 20, 11.5, pad).Visual, 1.0, 0, OnNotNow, label, 0));
                break;
            }
        }
    }

    private double _messageSize = 15;
    private const double ThanksMinSize = 12.5;

    /// <summary>The thanks body is two lines by the owner's call (2026-12-01). When its first line is a little
    /// wider than the plate, the text steps down from the card's size toward <see cref="ThanksMinSize"/> so it
    /// does not leave one word alone on a line; a language whose line does not fit even there keeps the card's
    /// size and wraps.
    /// The gift body keeps the card's size.</summary>
    private void FitHolidayLines()
    {
        try
        {
            var size = _messageSize;
            var width = MessageText.ActualWidth;
            if (_holidayFace == HolidayFace.Thanks && width > 0 && MessageText.Text.Contains('\n'))
            {
                var face = new Typeface(MessageText.FontFamily, MessageText.FontStyle, MessageText.FontWeight, MessageText.FontStretch);
                var dip = VisualTreeHelper.GetDpi(MessageText).PixelsPerDip;
                bool Fits(double s) => MessageText.Text.Split('\n').All(line => new FormattedText(line, System.Globalization.CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight, face, s, Brushes.Black, dip).WidthIncludingTrailingWhitespace <= width);
                for (var s = _messageSize; s >= ThanksMinSize; s -= 0.5)
                    if (Fits(s)) { size = s; break; }
            }
            if (Math.Abs(MessageText.FontSize - size) > 0.01) MessageText.FontSize = size;
        }
        catch (Exception ex) { App.Logger?.Debug("Holiday card fit: {E}", ex.Message); }
    }

    /// <summary>Re-reads the gift and moves the card to the matching state. Never shows an error: a gift that
    /// went away (claimed elsewhere, the server switch, signed out, offline) is simply the thanks card.</summary>
    private void SyncHoliday()
    {
        if (_holiday == null || _leaving) return;
        var s = SafeStatus();
        var next = _holidayFace == HolidayFace.YearOne ? HolidayFace.YearOne
            : _holidayClaimed && s is { Claimed: true } ? (SafePresent() != null ? HolidayFace.YearOne : HolidayFace.Opened)
            : !_holidayFailed && HolidayCardRules.Kind(_holiday.Today(), s) == HolidayCardKind.Gift ? HolidayFace.Gift
            : _holidayFace == HolidayFace.Opened ? HolidayFace.Opened
            : HolidayFace.Thanks;
        if (next == _holidayFace) return;
        _holidayFace = next;
        if (next == HolidayFace.YearOne) _yearOneHeld ??= SafePresent();
        DrawHoliday();
        if (IsLoaded && Moves)
            foreach (var row in MenuStack.Children.OfType<FrameworkElement>()) PopIn(row, 0, 0.8);
        if (next == HolidayFace.YearOne)
        {
            // the anniversary gift: she keeps her usual face (owner 2026-12-02), and the card stays until the player closes it
            try { _emiFace?.Draw(Services.EmiDesk.EmiChains.SettleFace); } catch { }
            NotePresentShown();
            return;
        }
        if (next != HolidayFace.Opened) return;

        // opened: she is pleased, the stars are on their way to the wallet, and the card lets itself out
        try { _emiFace?.Draw("^o^"); } catch { }
        _holidayLeave ??= new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = TimeSpan.FromSeconds(2.2) };
        _holidayLeave.Tick += (_, _) => { _holidayLeave?.Stop(); Leave(record: false); };
        _holidayLeave.Start();
    }

    private void OnHolidayGift(object sender, RoutedEventArgs e)
    {
        if (_holiday == null || _holidayClaimed || _leaving) return;
        if (SafeStatus() is { On: true, Open: true })
        {
            _holidayClaimed = true;
            // the claim is the title bar present's own: the server books it, the jingle plays through the
            // winter mute, the wallet takes the receipt and the stars fly (WinterGiftService.Claim)
            try { _holiday.Claim(); }
            catch (Exception ex) { App.Logger?.Debug("Holiday card claim: {E}", ex.Message); _holidayFailed = true; }
        }
        // no gift to open after all: the re-read below turns the card into the thanks card
        SyncHoliday();
    }

    private void OnGiftChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(OnGiftChanged)); return; }
        SyncHoliday();
    }

    private void OnGiftFailed(string reason)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => OnGiftFailed(reason))); return; }
        // "taken" = already opened today somewhere else; every other refusal is quietly the thanks card
        _holidayFailed = true;
        SyncHoliday();
    }

    /// <summary>On Loaded: listen to the gift, and let the winter layer put its cap on the card.</summary>
    private void StartHoliday()
    {
        if (_holiday == null || _holidayWired) return;
        _holidayWired = true;
        WinterGiftService.Changed += OnGiftChanged;
        WinterGiftService.ClaimFailed += OnGiftFailed;
        try
        {
            if (_holiday.Snow && WinterSeason.IsOn) WinterLayer.Attach(this, Frame, WinterWindowKind.Card);
        }
        catch (Exception ex) { App.Logger?.Debug("Holiday card snow: {E}", ex.Message); }
        SyncHoliday();
        if (_holidayFace == HolidayFace.YearOne) NotePresentShown();
    }

    /// <summary>The Year One face is on screen: say so once (the model stamps it and tells the server). Never from a
    /// card that was only built, such as a render test's.</summary>
    private void NotePresentShown()
    {
        if (_presentShown || !IsLoaded) return;
        _presentShown = true;
        try { _holiday?.PresentShown?.Invoke(); }
        catch (Exception ex) { App.Logger?.Debug("Year One shown: {E}", ex.Message); }
    }

    private void StopHoliday()
    {
        _holidayLeave?.Stop();
        StopYearOne();
        if (!_holidayWired) return;
        _holidayWired = false;
        WinterGiftService.Changed -= OnGiftChanged;
        WinterGiftService.ClaimFailed -= OnGiftFailed;
    }

    /// <summary>The IN beats after the drop (only when motion is allowed and Gentle visuals is off; otherwise
    /// the whole card just fades in): EMI pops up, then the stamp lands.</summary>
    private void PlayHolidayIn()
    {
        if (_emi != null) PopIn(_emi, 240, 0.7);
        if (_stampPop == null) return;
        var d = TimeSpan.FromMilliseconds(260);
        var at = TimeSpan.FromMilliseconds(620);
        var land = new DoubleAnimation(1.9, 1, d) { BeginTime = at, EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }, FillBehavior = FillBehavior.Stop };
        _stampPop.BeginAnimation(ScaleTransform.ScaleXProperty, land);
        _stampPop.BeginAnimation(ScaleTransform.ScaleYProperty, land);
        TagStamp.Opacity = 0;
        var show = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)) { BeginTime = at, FillBehavior = FillBehavior.Stop };
        show.Completed += (_, _) => TagStamp.Opacity = 1;
        TagStamp.BeginAnimation(OpacityProperty, show);
    }

    /// <summary>Idle, on the card's ambient clock (so it holds still whenever ambient loops are off): she blinks.</summary>
    private void StepHoliday(double seconds)
    {
        StepYearOne(seconds);
        if (_emiFace == null || _holidayFace is HolidayFace.Opened or HolidayFace.YearOne || seconds - _lastBlink < 4.2) return;
        _lastBlink = seconds;
        try { _emiFace.Blink(); } catch { }
    }
}
