using System;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Announcements;
using ConditioningControlPanel.Services.Season;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>
    /// PORTED from ConditioningControlPanel/Windows/PromoCardWindow.Holiday.cs (f568111bcb, 79d52de34b): the paper promo
    /// card in winter clothes. EMI is the hero, the menu is one button that opens today's gift, and after the 31st (or
    /// whenever there is no gift to open) the card only says thanks. It answers no announcement; Escape and panic close
    /// it at once. Rules and the once-per-winter stamp: CCP.Core HolidayCardRules, <see cref="HolidayCardHead"/>.
    /// EMI wears the pixel Santa hat, the promo spiral turns behind her and the sparkles move to the narrower card
    /// (WPF Holiday.cs:91-96), and she blinks on the card's ambient clock (<see cref="StepHoliday"/>).
    /// </summary>
    public partial class PromoCardWindow
    {
        internal const string HolidayId = "holiday_card";
        private const double HolidayCardWidth = 420, EmiWidth = 176, ThanksMinSize = 12.5;

        /// <summary>What the card shows right now.</summary>
        internal enum HolidayFace { Gift, Opened, Thanks, YearOne }

        private readonly HolidayCardModel? _holiday;
        private HolidayFace _holidayFace = HolidayFace.Thanks;
        private YearOnePresent? _yearOneHeld;
        private bool _holidayClaimed, _holidayFailed, _holidayWired, _presentShown;
        private Grid? _emi;
        private Bitmap? _emiBody;
        private EmiFace? _emiFace;
        private double _lastBlink;

        /// <summary>WPF StepHoliday's idle blink interval (PromoCardWindow.Holiday.cs:342).</summary>
        internal const double HolidayBlinkSeconds = 4.2;
        private DispatcherTimer? _holidayLeave;
        private double _messageSize = 15;

        /// <summary>The state on the card (tests).</summary>
        internal HolidayFace HolidayState => _holidayFace;

        /// <summary>Opens the holiday card. One at a time: an open one is replaced.</summary>
        internal static void ShowHoliday(HolidayCardModel model)
        {
            foreach (var open in OpenCards.Where(c => c._holiday != null).ToList()) open.Leave(record: false, quick: true);
            NewHoliday(model).Show();
        }

        internal static PromoCardWindow NewHoliday(HolidayCardModel model) => new(HolidayId, "", "",
            new PromoCard(PromoCardRules.Layout, Loc.Get("holiday_card_tag"), Loc.Get("holiday_card_title"), null,
                Array.Empty<PromoRow>(), Array.Empty<Uri>(), null, null), null, null, model);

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
            TitleText.IsVisible = false;
            MessageScroll.Margin = new Thickness(0);
            MessageScroll.IsVisible = true;
            MessageScroll.MaxHeight = 176;
            CountdownPanel.IsVisible = false;

            double emiH = EmiWidth * 869 / 859;
            HeroBox.Width = EmiWidth;
            HeroBox.Height = emiH;
            HeroBox.Children.Clear();
            _emi = BuildEmi(EmiWidth, emiH);
            HeroBox.IsVisible = _emi != null;
            if (_emi != null) HeroBox.Children.Add(_emi);
            HeroLayout();

            // the spiral turns behind her, the sparkles sit where the narrower card has room (WPF Holiday.cs:91-96)
            double mid = (HolidayCardWidth - 6) / 2;
            Canvas.SetLeft(SpiralImage, mid - 543);
            Canvas.SetTop(SpiralImage, 24 + emiH * 0.52 - 543);
            SparkleLayer.Children.Clear();
            Sparkle(mid + 118, 58, 18, Gold); Sparkle(30, 132, 13, Violet); Sparkle(mid + 150, 214, 12, Pink);

            // TERMS: NONE, a red rubber stamp instead of the promo's ink tag
            TagStamp.Background = new SolidColorBrush(Color.FromArgb(0xE6, Paper.R, Paper.G, Paper.B));
            TagStamp.BorderBrush = new SolidColorBrush(Stamp);
            TagStamp.BorderThickness = new Thickness(2);
            TagText.Foreground = new SolidColorBrush(Stamp);
            TagStamp.RenderTransformOrigin = RelativePoint.Center;

            _holidayFace = HolidayCardRules.Kind(_holiday!.Today(), SafeStatus()) == HolidayCardKind.Gift ? HolidayFace.Gift : HolidayFace.Thanks;
            if (_holiday.StartOnPresent && SafePresent() is { } owed) { _yearOneHeld = owed; _holidayFace = HolidayFace.YearOne; }
            DrawHoliday();
            if (_holidayFace == HolidayFace.YearOne && _emiFace != null) _emiFace.Face = Services.EmiDesk.EmiChains.SettleFace;
        }

        /// <summary>EMI as the desk draws her: the shipped body sprite and her face on the glass by the desk's own
        /// fractions (emi.css .emi-glass) and the pixel Santa hat from the winter hats (WPF BuildEmi :138-145). Null when
        /// the sprite is not on disk; the card then stands without a hero.</summary>
        private Grid? BuildEmi(double w, double h)
        {
            try
            {
                var path = _holiday!.Body();
                if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path)) return null;
                var emi = new Grid { Width = w, Height = h, RenderTransformOrigin = new RelativePoint(0.5, 0.85, RelativeUnit.Relative) };
                var body = new Image { Source = _emiBody = new Bitmap(path), Stretch = Stretch.Fill };
                RenderOptions.SetBitmapInterpolationMode(body, BitmapInterpolationMode.None);
                emi.Children.Add(body);
                _emiFace = new EmiFace
                {
                    Face = "^_^", HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(w * 0.3446, h * 0.2946, 0, 0), Width = w * 0.4168, Height = h * 0.3763,
                };
                emi.Children.Add(_emiFace);
                var hat = new SantaHat
                {
                    // the desk's anchor: the brim's middle on her CRT box (WinterHats.Dress); the pixel map carries size and tilt
                    AnchorX = 575.0 / 859, AnchorY = 176.0 / 869, Pixel = true, Always = true,
                    HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                };
                hat.Refresh(animate: false);
                emi.Children.Add(hat);
                return emi;
            }
            catch (Exception ex)
            {
                Log.Debug("Holiday card EMI: {E}", ex.Message);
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
                    MenuStack.Children.Add(Clickable(NotNowPill(), -0.6, 0, () => Leave(record: true), Loc.Get("promo_not_now"), 14));
                    break;
                }
                case HolidayFace.Opened:
                    MenuStack.Children.Add(Tilted(Pill(Loc.Get(SafeStatus() is { IsLastDay: true } ? "winter_gift_tip_last" : "winter_gift_tip_done"),
                        null, Gold, Ink, 42, 15, 11.5, pad).Visual, -1.0, 0, 0));
                    break;
                default:
                {
                    var label = Loc.Get("holiday_card_close");
                    MenuStack.Children.Add(Clickable(Pill(label, null, Pink, Plum, 46, 20, 11.5, pad).Visual, 1.0, 0, () => Leave(record: true), label, 0));
                    break;
                }
            }
        }

        /// <summary>WPF FitHolidayLines: the thanks body is two lines (owner 2026-12-01). When a line is a little wider than
        /// the plate, the text steps down toward <see cref="ThanksMinSize"/> so no word is left alone; a language whose line
        /// does not fit even there keeps the card's size and wraps. The gift body keeps the card's size.</summary>
        private void FitHolidayLines()
        {
            try
            {
                var size = _messageSize;
                var width = MessageText.Bounds.Width;
                var text = MessageText.Text ?? "";
                if (_holidayFace == HolidayFace.Thanks && width > 0 && text.Contains('\n'))
                {
                    var face = new Typeface(MessageText.FontFamily, MessageText.FontStyle, MessageText.FontWeight, MessageText.FontStretch);
                    bool Fits(double s) => text.Split('\n').All(line => new FormattedText(line, CultureInfo.CurrentUICulture,
                        FlowDirection.LeftToRight, face, s, Brushes.Black).WidthIncludingTrailingWhitespace <= width);
                    for (var s = _messageSize; s >= ThanksMinSize; s -= 0.5)
                        if (Fits(s)) { size = s; break; }
                }
                if (Math.Abs(MessageText.FontSize - size) > 0.01) MessageText.FontSize = size;
            }
            catch (Exception ex) { Log.Debug("Holiday card fit: {E}", ex.Message); }
        }

        /// <summary>Re-reads the gift and moves the card to the matching state. Never shows an error: a gift that went
        /// away (claimed elsewhere, the server switch, signed out, offline) is simply the thanks card.</summary>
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
            if (IsVisible && Moves)
                foreach (var row in MenuStack.Children) PopIn(row, 0, 0.8);
            if (next == HolidayFace.YearOne) { if (_emiFace != null) _emiFace.Face = Services.EmiDesk.EmiChains.SettleFace; NotePresentShown(); return; }
            if (next != HolidayFace.Opened) return;

            // opened: she is pleased, the stars are on their way to the wallet, and the card lets itself out
            if (_emiFace != null) _emiFace.Face = "^o^";
            if (_holidayLeave == null)
            {
                _holidayLeave = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(2.2) };
                _holidayLeave.Tick += (_, _) => { _holidayLeave?.Stop(); Leave(record: false); };
            }
            _holidayLeave.Start();
        }

        private void OnHolidayGift()
        {
            if (_holiday == null || _holidayClaimed || _leaving) return;
            if (SafeStatus() is { On: true, Open: true })
            {
                _holidayClaimed = true;
                // the claim is the title bar present's own: the server books it, the wallet takes the receipt (WinterGiftHead.Claim)
                try { _holiday.Claim(); }
                catch (Exception ex) { Log.Debug("Holiday card claim: {E}", ex.Message); _holidayFailed = true; }
            }
            // no gift to open after all: the re-read below turns the card into the thanks card
            SyncHoliday();
        }

        private void OnGiftChanged()
        {
            if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(OnGiftChanged); return; }
            SyncHoliday();
        }

        private void OnGiftFailed(string reason)
        {
            if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => OnGiftFailed(reason)); return; }
            // every refusal is quietly the thanks card
            _holidayFailed = true;
            SyncHoliday();
        }

        /// <summary>On Opened: listen to the gift, and let the winter layer put its cap on the card.</summary>
        private void StartHoliday()
        {
            if (_holiday == null || _holidayWired) return;
            _holidayWired = true;
            WinterGiftHead.Changed += OnGiftChanged;
            WinterGiftHead.ClaimFailed += OnGiftFailed;
            try
            {
                if (_holiday.Snow && WinterSeason.IsOn) WinterLayer.Attach(this, Frame, WinterWindowKind.Card); // WPF Holiday.cs:294: the whole window, not the card
            }
            catch (Exception ex) { Log.Debug("Holiday card snow: {E}", ex.Message); }
            SyncHoliday();
            if (_holidayFace == HolidayFace.YearOne) NotePresentShown();
        }

        private void NotePresentShown()
        {
            if (_presentShown || !IsVisible) return;
            _presentShown = true;
            try { _holiday?.PresentShown?.Invoke(); } catch (Exception ex) { Log.Debug("Year One shown: {E}", ex.Message); }
        }

        private void StopHoliday()
        {
            _holidayLeave?.Stop();
            StopYearOne();
            _emiBody?.Dispose();   // one sprite per card, freed when the card closes
            _emiBody = null;
            if (!_holidayWired) return;
            _holidayWired = false;
            WinterGiftHead.Changed -= OnGiftChanged;
            WinterGiftHead.ClaimFailed -= OnGiftFailed;
        }

        /// <summary>The IN beats after the drop (only when the card moves at all): EMI pops up, then the stamp lands.</summary>
        /// <summary>WPF StepHoliday (PromoCardWindow.Holiday.cs:338-345), on the card's ambient clock so it holds still
        /// whenever ambient loops are off: the Year One deck steps, and EMI blinks every 4.2 s while she idles.</summary>
        internal void StepHoliday(double seconds)
        {
            StepYearOne(seconds);
            if (_emiFace == null || _holidayFace is HolidayFace.Opened or HolidayFace.YearOne || seconds - _lastBlink < HolidayBlinkSeconds) return;
            _lastBlink = seconds;
            try { _emiFace.Blink(); } catch { }
        }

        private void PlayHolidayIn()
        {
            if (_emi != null) PopIn(_emi, 240, 0.7);
            TagStamp.Transitions = null;
            TagStamp.Opacity = 0;
            TagStamp.RenderTransform = TransformOperations.Parse("rotate(-4deg) scale(1.9)");
            DispatcherTimer.RunOnce(() =>
            {
                if (_leaving) return;
                TagStamp.Transitions = Fade(StampLandMs, new QuadraticEaseIn(), StampFadeMs);
                TagStamp.RenderTransform = TransformOperations.Parse("rotate(-4deg) scale(1)");
                TagStamp.Opacity = 1;
            }, TimeSpan.FromMilliseconds(StampAtMs));
        }
    }
}
