using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.Media.Immutable;
using ConditioningControlPanel.Services.EmiDesk;
using Serilog;
namespace ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk
{
    // WPF EmiDeskWindow.Bubble.cs:40-493; the book dodge is WPF :346-361.
    public partial class EmiDeskWindow
    {
        private static readonly IBrush BubbleFill = new ImmutableSolidColorBrush(Color.FromRgb(0x18, 0x18, 0x32));
        private static readonly IBrush BubbleInk = new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0x69, 0xB4));
        private const double BubbleLeftFrac = 0.58, BubbleBottomFrac = 0.96;
        private const double BubbleFontAtDefaultWidth = 11.0, BubbleFontFloor = 10.0, BubbleFontRefWidth = 220.0;
        private const double BubbleMinWidth = 220.0, BubbleMaxWidth = 380.0, BubbleWidthOfBody = 1.5;
        /// <summary>WPF EmiFace.PixelFont: Press Start 2P (shipped), then the mono chain.</summary>
        private static readonly FontFamily PixelFont = new(
            "avares://CCP.Avalonia/Resources/emi/fonts#Press Start 2P, Noto Sans Mono, Cascadia Mono, Consolas, Courier New, monospace");
        private Border? _bubble;
        private TextBlock? _bubbleText;
        private Polygon? _bubbleTail;
        private StackPanel? _askChips;
        private AskDraw? _ask;
        private EmiLineEngine? _askEngine;
        internal bool AskLive => _ask != null;
        private DispatcherTimer? _askTimer;
        internal TimeSpan? AskPendingHold => AskLive ? _askTimer?.Interval : null;
        internal void AdvanceAsk() { if (AskLive) AdvanceAskTimer(); }
        private Action? _askTimerStep;
        private int _askStage;
        // The same one-shot timer is stepped by the headless tests.
        internal int AskDelayMs => _askTimer == null ? 0 : (int)_askTimer.Interval.TotalMilliseconds;
        internal void AdvanceAskTimer()
        {
            var step = _askTimerStep;
            StopAskTimer();
            step?.Invoke();
        }
        private void StartAskTimer(int ms, Action step)
        {
            StopAskTimer();
            _askTimerStep = step;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            _askTimer = timer;
            timer.Tick += (_, _) => { if (ReferenceEquals(_askTimer, timer)) AdvanceAskTimer(); };
            timer.Start();
        }
        private void StopAskTimer()
        {
            _askTimer?.Stop();
            _askTimer = null;
            _askTimerStep = null;
        }

        internal void ShowAsk(AskDraw ask, EmiLineEngine engine)
        {
            if (!IsVisible || PresentationActive) return;
            if (PropUp) HideProp();
            // WPF Bubble.cs:603: a question takes the face from a live channel as a decline. First, so the
            // CancelHold below drops the effectDeclined hold's timer before the dots start.
            CloseChannel(declined: true);
            StopAskTimer();
            CancelChain();
            CancelHold();
            ClearAsk();
            StopIdleBeats();
            EnsureBubble();
            _askFromRain = _glassOffering && _rainGlass;
            _ask = ask;
            _askEngine = engine;
            engine.Ack(ask.Id);
            EmiDeskService.Instance.NoteEmiSpoke();
            _askStage = 0;
            DrawFace(EmiChains.RestFace);
            ShowBubble(".");
            StartAskTimer(420, AskCadenceStep);
        }
        private void AskCadenceStep()
        {
            var ask = _ask;
            if (ask == null) return;
            switch (++_askStage)
            {
                case 1: ShowBubble(".."); StartAskTimer(420, AskCadenceStep); return;
                case 2: ShowBubble("..."); StartAskTimer(520, AskCadenceStep); return;
            }
            _voxMood = EmiChains.FrameForFace(string.IsNullOrEmpty(ask.Face) ? "^_^" : ask.Face);
            DrawFace(string.IsNullOrEmpty(ask.Face) ? "^_^" : ask.Face);
            ShowBubble(ask.Question);
            BuildChips(ask);
        }

        // WPF Bubble.cs:652-680 BuildChips: the two chips sit in their OWN row on the bubble layer, 12 DIP under
        // the bubble (LayoutChips), never inside it. The layer opens for hit-testing for exactly as long as there
        // are chips to click; the bubble and tail stay opted out, so the two buttons are its only clickable pixels.
        private void BuildChips(AskDraw ask)
        {
            if (_askChips == null) return;
            _askChips.Children.Clear();
            System.Collections.Generic.IReadOnlyList<string> labels = ask.Chips != null && ask.Chips.Count >= 2
                ? ask.Chips : new[] { "yes", "no" };
            for (int i = 0; i < 2; i++)
            {
                int answer = i;
                var chip = MakeChip(labels[i]);
                chip.Click += (_, e) => { e.Handled = true; AnswerAsk(answer); };
                _askChips.Children.Add(chip);
            }
            _askChips.IsVisible = true;
            _bubbleCanvas.IsHitTestVisible = true;
            LayoutBubble();
            try { (_askChips.Children[0] as Button)?.Focus(); }
            catch { /* focus is a nicety; Esc still works once a chip is clicked */ }
        }

        /// <summary>The chip row while a question is up (test seam).</summary>
        internal StackPanel? AskChipRow => _askChips;

        // WPF Bubble.cs:42 ChipHoverFill, :63-64 ChipFontAtDefaultWidth.
        private static readonly IBrush ChipHoverFill = new ImmutableSolidColorBrush(Color.FromArgb(0x33, 0xFF, 0x69, 0xB4));
        private const double ChipFontAtDefaultWidth = 9.0;

        // WPF Bubble.cs:682-730 MakeChip: pixel font in the bubble's ink on the bubble's fill, a 1 px pink edge,
        // 7,4,7,4 around the word, 5 DIP between chips, a hand cursor, and a button that draws nothing of its own
        // (no theme chrome, no pressed look): the hover tint is the only state it shows.
        private Button MakeChip(string? label)
        {
            double fs = Math.Max(ChipFontAtDefaultWidth, Math.Round(ChipFontAtDefaultWidth * BodyWidth / BubbleFontRefWidth));
            var text = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(label) ? "ok" : label!.Trim(),
                FontFamily = PixelFont,
                FontSize = fs,
                Foreground = BubbleInk,
                Margin = new Thickness(7, 4, 7, 4)
            };
            var shell = new Border
            {
                Background = BubbleFill,
                BorderBrush = BubbleInk,
                BorderThickness = new Thickness(1),
                Child = text
            };
            var chip = new Button
            {
                Content = shell,
                Margin = new Thickness(0, 0, 5, 0),
                Padding = new Thickness(0),
                Cursor = new Cursor(StandardCursorType.Hand),
                Focusable = true,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                // A bare presenter, deliberately NOT named PART_ContentPresenter, so no theme style can reach in
                // and paint a hover or pressed background over the chip (WPF BareButtonTemplate).
                Template = new global::Avalonia.Controls.Templates.FuncControlTemplate<Button>((b, _) =>
                    new global::Avalonia.Controls.Presenters.ContentPresenter
                    {
                        [!global::Avalonia.Controls.Presenters.ContentPresenter.ContentProperty] = b[!ContentControl.ContentProperty]
                    })
            };
            chip.PointerEntered += (_, _) => shell.Background = ChipHoverFill;
            chip.PointerExited += (_, _) => shell.Background = BubbleFill;
            return chip;
        }

        // WPF Bubble.cs:91-96, 405-411: the horizontal window the bubble was last clamped into, so the chip row
        // is clamped into exactly the same one.
        private double _bubbleClampLo = 2.0;
        private double _bubbleClampRight = double.PositiveInfinity;

        // WPF Bubble.cs:732-755 LayoutChips: hang the row 12 DIP under the bubble, left-aligned normally and
        // right-aligned when the bubble flipped, clamped into the bubble's own window so the "no" is never lost.
        private void LayoutChips(double bubbleLeft, double bubbleBottom, double bubbleWidth, bool flip)
        {
            if (_askChips == null || !_askChips.IsVisible) return;
            _askChips.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double w = _askChips.DesiredSize.Width;
            double x = flip ? bubbleLeft + bubbleWidth - w : bubbleLeft;
            double lo = _bubbleClampLo;
            double hi = double.IsInfinity(_bubbleClampRight) ? x : Math.Max(lo, _bubbleClampRight - w);
            x = hi < lo ? lo : Math.Max(lo, Math.Min(hi, x));
            Canvas.SetLeft(_askChips, Math.Round(x));
            Canvas.SetTop(_askChips, Math.Round(bubbleBottom + 12));
        }
        internal void AnswerAsk(int index)
        {
            var ask = _ask;
            var engine = _askEngine;
            if (ask == null || engine == null || _askStage < 3) return;
            if (DropUnsafeRainOffer()) return;
            ClearAsk();
            engine.NoteAskAnswered();
            EmiDeskService.Instance.Fire("askAnswered", new { answer = index == 0 ? "yes" : "no" });
            SpeakLine(index == 0 ? ask.Yes : ask.No, engine);
            EmiOffers.Run(index == 0 ? ask.Effect : ask.EffectNo, fromAsk: true);
            ReleaseParked();   // WPF Bubble.cs:796
        }

        // WPF Bubble.cs:99,518-523,857-864: a line that arrives while a question waits PARKS (one slot, newest
        // wins) and gets its turn 900 ms after the question resolves; she does not talk over her own offer.
        private (LineDraw Line, EmiLineEngine Engine)? _parked;
        private DispatcherTimer? _parkTimer;
        private Action? _parkStep;
        internal LineDraw? ParkedLine => _parked?.Line;
        internal bool ParkReleasePending => _parkTimer != null;
        internal void ParkLine(LineDraw line, EmiLineEngine engine) => _parked = (line, engine);
        private void ReleaseParked()
        {
            var parked = _parked;
            _parked = null;
            if (parked is not { } p) return;
            StopParkTimer();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
            _parkTimer = timer;
            _parkStep = () => SpeakParked(p.Line, p.Engine);
            timer.Tick += (_, _) => { if (ReferenceEquals(_parkTimer, timer)) AdvanceParkRelease(); };
            timer.Start();
        }
        /// <summary>The release beat (the timer's, and the headless tests').</summary>
        internal void AdvanceParkRelease()
        {
            var step = _parkStep;
            StopParkTimer();
            step?.Invoke();
        }
        private void SpeakParked(LineDraw line, EmiLineEngine engine)
        {
            // Stricter than WPF: a hold armed meanwhile (panic's silence, the avatar talking) drops the line
            // instead of letting it speak through the hold.
            if (engine.HoldActive || AskLive || PresentationActive || !IsVisible) return;
            SpeakLine(line, engine);
        }
        private void StopParkTimer()
        {
            _parkTimer?.Stop();
            _parkTimer = null;
            _parkStep = null;
        }
        /// <summary>Panic and tear-down: the parked line never speaks.</summary>
        internal void DropParked()
        {
            _parked = null;
            StopParkTimer();
        }
        internal void CancelAsk(bool visual = true)
        {
            if (_ask == null)
            {
                if (!visual) { StopAskTimer(); HideBubble(); }
                return;
            }
            var engine = _askEngine;
            ClearAsk();
            engine?.NoteAskIgnored();
            EmiDeskService.Instance.Fire("askIgnored", new { });
            if (!visual) return;
            CancelChain();
            CancelHold();
            StopIdleBeats();
            DrawFace("-_-");
            StartAskTimer(1400, () =>
            {
                ShowBubble("...");
                StartAskTimer(700, () =>
                {
                    HideBubble();
                    DrawFace(EmiChains.RestFace);
                    RestartIdleBeats();
                    ReleaseParked();   // WPF Bubble.cs:844
                });
            });
        }
        private void ClearAsk()
        {
            StopAskTimer();
            _ask = null;
            _askEngine = null;
            _askFromRain = false;
            if (_askChips != null) { _askChips.Children.Clear(); _askChips.IsVisible = false; }
            _bubbleCanvas.IsHitTestVisible = false;
            HideBubble();
        }
        /// <summary>The bubble's text while it is up, else null (test seam).</summary>
        internal string? BubbleText => _bubble is { IsVisible: true } ? _bubbleText?.Text : null;
        partial void OnBubbleTextCore(string? text)
        {
            try
            {
                // WPF Bubble.cs:140: an open offer owns the bubble, including during its dots.
                if (AskLive) return;
                if (string.IsNullOrEmpty(text)) { HideBubble(); return; }
                ShowBubble(text!);
            }
            catch (Exception ex) { Log.Debug(ex, "[EmiDesk] bubble paint failed"); }
        }
        private void EnsureBubble()
        {
            if (_bubble != null) return;
            KeyDown += (_, e) => { if (e.Key == Key.Escape && AskLive) { CancelAsk(); e.Handled = true; } };
            _bubbleText = new TextBlock
            {
                Foreground = BubbleInk,
                FontFamily = PixelFont,
                TextWrapping = TextWrapping.Wrap,
                IsHitTestVisible = false
            };
            _askChips = new StackPanel { Orientation = global::Avalonia.Layout.Orientation.Horizontal, IsVisible = false };
            _bubble = new Border
            {
                Background = BubbleFill,
                BorderBrush = BubbleInk,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 8, 10, 8),
                IsHitTestVisible = false,
                Child = _bubbleText,
                IsVisible = false
            };
            _bubbleTail = new Polygon
            {
                Fill = BubbleFill,
                Stroke = BubbleInk,
                StrokeThickness = 1,
                IsHitTestVisible = false,
                IsVisible = false
            };
            _bubbleCanvas.Children.Add(_bubbleTail);
            _bubbleCanvas.Children.Add(_bubble);
            _bubbleCanvas.Children.Add(_askChips);
            _bubble.SizeChanged += (_, _) => LayoutBubble();
            _askChips.SizeChanged += (_, _) => LayoutBubble();
            Resized += (_, _) => LayoutBubble();
            Moved += (_, _) => LayoutBubble();
        }
        private void ShowBubble(string text)
        {
            Vox(text);
            EnsureBubble();
            if (_bubble == null || _bubbleText == null) return;
            _bubbleText.Text = text;
            _bubble.IsVisible = true;
            if (_bubbleTail != null) _bubbleTail.IsVisible = true;
            LayoutBubble();
        }
        /// <summary>WPF EmiBook.SideChanged subscriber: the book opened, closed or changed side.</summary>
        internal void OnBookSideChanged() => LayoutBubble();

        private void HideBubble()
        {
            try { _vox?.Stop(); } catch { }
            if (_bubble != null) _bubble.IsVisible = false;
            if (_bubbleTail != null) _bubbleTail.IsVisible = false;
        }
        private void LayoutBubble()
        {
            try
            {
                if (_bubble == null || _bubbleText == null || !_bubble.IsVisible) return;
                double bw = BodyWidth;
                double bh = bw * BodyAspect;
                double fs = Math.Max(BubbleFontFloor, Math.Round(BubbleFontAtDefaultWidth * bw / BubbleFontRefWidth));
                _bubbleText.FontSize = fs;
                _bubbleText.LineHeight = Math.Round(fs * 1.4);
                _bubble.MaxWidth = Math.Max(BubbleMinWidth, Math.Min(BubbleMaxWidth, bw * BubbleWidthOfBody));
                _bubble.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                var size = new Size(Math.Max(_bubble.DesiredSize.Width, _bubble.Bounds.Width),
                                    Math.Max(_bubble.DesiredSize.Height, _bubble.Bounds.Height));
                double bodyX = OverlayPadX, bodyY = OverlayPad;
                double left = bodyX + bw * BubbleLeftFrac;
                double bottom = bodyY + bh - bh * BubbleBottomFrac;
                double top = bottom - size.Height;
                double winW = double.IsNaN(Width) ? Bounds.Width : Width;
                double workLeft = double.NegativeInfinity, workRight = double.PositiveInfinity;
                if (Screens.ScreenFromWindow(this) is { } screen)
                {
                    workLeft = this.PointToClient(screen.WorkingArea.TopLeft).X;
                    workRight = this.PointToClient(screen.WorkingArea.TopRight).X;
                }
                // WPF :355-361 THE BOOK DODGE: the book on her right (+1) sends the bubble to her left;
                // the screen-edge arbitration still has the final word.
                int bookSide = 0;
                try { bookSide = _book?.SideOfHer ?? 0; }
                catch (Exception ex) { Log.Debug(ex, "[EmiDesk] book side unreadable, bubble keeps its default"); }
                var placement = EmiBubblePlacement.Resolve(
                    left, bodyX + bw * (1.0 - BubbleLeftFrac) - size.Width, size.Width,
                    bookSide > 0, winW, workLeft, workRight);
                left = placement.Left;
                bool flip = placement.Flip;
                // WPF :405-411: remember the window the bubble was clamped into, for the chip row.
                double lo = EmiBubblePlacement.EdgeGap;
                if (!double.IsInfinity(workLeft)) lo = Math.Max(lo, workLeft + EmiBubblePlacement.EdgeGap);
                _bubbleClampLo = lo;
                _bubbleClampRight = Math.Max(lo, winW - 2.0);
                if (!double.IsInfinity(workRight)) _bubbleClampRight = Math.Max(lo, Math.Min(_bubbleClampRight, workRight));
                if (top < 2) top = 2;
                Canvas.SetLeft(_bubble, Math.Round(left));
                Canvas.SetTop(_bubble, Math.Round(top));
                LayoutTail(left, top + size.Height, size.Width, flip);
                LayoutChips(left, top + size.Height, size.Width, flip);
            }
            catch (Exception ex) { Log.Debug(ex, "[EmiDesk] bubble layout failed"); }
        }
        private void LayoutTail(double left, double bubbleBottom, double bubbleWidth, bool flip)
        {
            if (_bubbleTail == null) return;
            const double w = 10, h = 10;
            double x = flip ? left + bubbleWidth - w : left;
            double y = bubbleBottom - 1;
            _bubbleTail.Points = flip
                ? new Point[] { new(0, 0), new(w, 0), new(w, h) }
                : new Point[] { new(w, 0), new(0, 0), new(0, h) };
            Canvas.SetLeft(_bubbleTail, Math.Round(x));
            Canvas.SetTop(_bubbleTail, Math.Round(y));
        }
    }
}
